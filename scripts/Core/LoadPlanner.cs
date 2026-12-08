using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Load 요청(A-27). 입력은 Start와 End(= Start + Duration) 두 개이고, 재생 모드가 리드를 정한다.
/// <list type="bullet">
/// <item>예보 고정: 예보 하나. <paramref name="Init"/>(없으면 Start 직전에 시작한 예보)의 첫 리드(&gt; 0)부터
/// Duration까지.</item>
/// <item>리드 고정: [Start, End]의 각 시각을 <paramref name="LeadHours"/>시간 전에 시작한 예보로 본다
/// (0 이하이면 첫 리드).</item>
/// </list>
/// 재생 모드를 바꿀 때 Start·End는 그대로 두고 모드·예보·리드만 바꿔 다시 계획한다.
/// <paramref name="Focus"/>는 다시 올린 뒤 현재 바를 둘 시각(NaN이면 첫 프레임).
/// </summary>
public sealed record LoadRequest(
    double StartValid,
    double EndValid,
    PlaybackMode Mode = PlaybackMode.InitFixed,
    double? Init = null,
    long LeadHours = 0,
    double Focus = double.NaN)
{
    public double Duration => Math.Abs(EndValid - StartValid);
}

/// <summary>Per-dataset index ranges selected by <see cref="LoadPlanner"/>.</summary>
public sealed record DatasetLoadPlan(
    WeatherDataset Dataset,
    int TimeStartIndex,
    int TimeEndIndexExclusive,
    int LeadStartIndex,
    int LeadEndIndexExclusive,
    double[] Frames);

/// <summary>
/// Result of planning a load. A warning (SPEC: empty-coverage alert) does not block loading;
/// uncovered cells read back as NaN (gray).
/// </summary>
/// <param name="Frames">현재 바의 프레임: 예보 결과 시각의 합집합(예보가 없으면 GT 시각).</param>
/// <param name="InitCandidates">관측 바에서 고를 수 있는 예보 시작 시각. 비면 GT만 있는 것.</param>
/// <param name="Mode">이 계획의 재생 모드.</param>
/// <param name="Init">예보 고정일 때 고른 예보의 시작 시각(아니면 NaN).</param>
/// <param name="LeadHours">리드 고정일 때 고정한 리드(아니면 0).</param>
public sealed record LoadOutcome(IReadOnlyList<DatasetLoadPlan> Plans, string? Warning,
    LoadRequest? Request = null,
    IReadOnlyList<double>? Frames = null,
    IReadOnlyList<double>? InitCandidates = null,
    PlaybackMode Mode = PlaybackMode.InitFixed,
    double Init = double.NaN,
    long LeadHours = 0);

/// <summary>
/// Pure-C# load planner (no Godot dependency). SPEC: loadable when ANY dataset covers the
/// range, warn when NOTHING covers it, 720h lead limit. A-27: the plan depends on the
/// playback mode; lead 0h (the starting state, not a forecast) is never loaded.
/// </summary>
public static class LoadPlanner
{
    public const double MaxLeadHours = 720;
    private const double Eps = 1e-6;

    public static LoadOutcome Plan(IEnumerable<WeatherDataset> datasets, LoadRequest request)
    {
        double start = Math.Min(request.StartValid, request.EndValid);
        double end = Math.Max(request.StartValid, request.EndValid);
        var list = datasets.ToList();
        var forecasts = list.Where(d => d.IsForecast).ToList();
        request = request with { StartValid = start, EndValid = end };

        if (forecasts.Count == 0)
            return GroundTruthOnly(list, request, start, end);
        return request.Mode == PlaybackMode.LeadFixed
            ? LeadFixed(list, forecasts, request, start, end)
            : InitFixed(list, forecasts, request, start, end);
    }

    /// <summary>예보 시작 시각(모든 예보 데이터셋의 합집합).</summary>
    public static double[] AllInits(IEnumerable<WeatherDataset> forecasts)
    {
        var set = new SortedSet<double>();
        foreach (var ds in forecasts)
        {
            if (ds.Convention == TimeConvention.InitTime)
                foreach (double t in ds.InitTimes) set.Add(t);
            else
                foreach (double t in ds.InitTimes)
                    foreach (long l in ds.LeadHours)
                        if (l > 0) set.Add(t - l);
        }
        return set.ToArray();
    }

    /// <summary>데이터셋들의 0보다 큰 리드(합집합, 720h 이하).</summary>
    public static long[] PositiveLeads(IEnumerable<WeatherDataset> forecasts) =>
        forecasts.SelectMany(d => d.LeadHours).Where(l => l > 0 && l <= MaxLeadHours)
            .Distinct().OrderBy(l => l).ToArray();

    private static LoadOutcome GroundTruthOnly(List<WeatherDataset> list, LoadRequest request, double start, double end)
    {
        var plans = new List<DatasetLoadPlan>();
        var frames = new SortedSet<double>();
        foreach (var ds in list)
        {
            var p = TimeWindow(ds, start, end);
            plans.Add(p);
            foreach (double f in p.Frames) frames.Add(f);
        }
        return new LoadOutcome(plans, Warn(frames.Count == 0), request, frames.ToArray(),
            Array.Empty<double>(), PlaybackMode.LeadFixed);
    }

    /// <summary>예보 고정: 예보 하나의 첫 리드 ~ Duration(A-27).</summary>
    private static LoadOutcome InitFixed(List<WeatherDataset> list, List<WeatherDataset> forecasts,
        LoadRequest request, double start, double end)
    {
        var inits = AllInits(forecasts);
        double maxLead = Math.Min(request.Duration, MaxLeadHours);
        double init = request.Init is double wanted && inits.Length > 0
            ? Nearest(inits, wanted)
            : DefaultInit(inits, start);
        var plans = new List<DatasetLoadPlan>();
        var fcFrames = new SortedSet<double>();
        foreach (var ds in list)
        {
            if (!ds.IsForecast)
            {
                plans.Add(TimeWindow(ds, init, init + maxLead));
                continue;
            }
            var (l0, l1) = LeadWindow(ds, 0, maxLead);
            int t0, t1;
            if (ds.Convention == TimeConvention.InitTime)
            {
                int t = IndexOf(ds.InitTimes, init);
                (t0, t1) = t < 0 ? (0, 0) : (t, t + 1);
            }
            else // Valid-time: 축이 결과 시각. 그 예보의 결과 시각 구간을 읽는다.
            {
                t0 = LowerBound(ds.InitTimes, init + (l1 > l0 ? ds.LeadHours[l0] : 0) - Eps);
                t1 = UpperBound(ds.InitTimes, init + maxLead + Eps);
            }
            if (t1 <= t0 || l1 <= l0) { t0 = t1 = 0; l0 = l1 = 0; }
            var frames = new List<double>();
            for (int l = l0; l < l1; l++)
            {
                double valid = init + ds.LeadHours[l];
                if (ds.Convention == TimeConvention.InitTime || IndexOf(ds.InitTimes, valid) >= 0)
                    frames.Add(valid);
            }
            foreach (double f in frames) fcFrames.Add(f);
            plans.Add(new DatasetLoadPlan(ds, t0, t1, l0, l1, frames.ToArray()));
        }
        var timeline = fcFrames.Count > 0 ? fcFrames.ToArray() : GtFrames(plans);
        // 관측 바 후보: 결과가 [Start − 최대 리드, End]에 걸칠 수 있는 예보 + 고른 예보.
        double dataMaxLead = PositiveLeads(forecasts).DefaultIfEmpty(0).Max();
        var candidates = inits.Where(i => i >= start - dataMaxLead - Eps && i <= end + Eps)
            .Append(init).Where(i => !double.IsNaN(i)).Distinct().OrderBy(i => i).ToArray();
        return new LoadOutcome(plans, Warn(timeline.Length == 0), request with { Mode = PlaybackMode.InitFixed, Init = init },
            timeline, candidates, PlaybackMode.InitFixed, init, 0);
    }

    /// <summary>리드 고정: [Start, End]의 각 시각을 N시간 전에 시작한 예보로(A-27).</summary>
    private static LoadOutcome LeadFixed(List<WeatherDataset> list, List<WeatherDataset> forecasts,
        LoadRequest request, double start, double end)
    {
        var leads = PositiveLeads(forecasts);
        long n = request.LeadHours > 0 ? Math.Min(request.LeadHours, (long)MaxLeadHours)
            : (leads.Length > 0 ? leads[0] : 0);
        var plans = new List<DatasetLoadPlan>();
        var fcFrames = new SortedSet<double>();
        foreach (var ds in list)
        {
            if (!ds.IsForecast)
            {
                plans.Add(TimeWindow(ds, start, end));
                continue;
            }
            int l = Array.IndexOf(ds.LeadHours, n);
            int t0, t1;
            if (l < 0 || n <= 0) { t0 = t1 = 0; }
            else if (ds.Convention == TimeConvention.InitTime)
            {
                t0 = LowerBound(ds.InitTimes, start - n - Eps);
                t1 = UpperBound(ds.InitTimes, end - n + Eps);
            }
            else
            {
                t0 = LowerBound(ds.InitTimes, start - Eps);
                t1 = UpperBound(ds.InitTimes, end + Eps);
            }
            if (t1 <= t0) { t0 = t1 = 0; }
            var frames = new double[Math.Max(0, t1 - t0)];
            for (int t = t0; t < t1; t++)
                frames[t - t0] = ds.Convention == TimeConvention.InitTime ? ds.InitTimes[t] + n : ds.InitTimes[t];
            foreach (double f in frames) fcFrames.Add(f);
            plans.Add(t1 > t0
                ? new DatasetLoadPlan(ds, t0, t1, l, l + 1, frames)
                : new DatasetLoadPlan(ds, 0, 0, 0, 0, Array.Empty<double>()));
        }
        var timeline = fcFrames.Count > 0 ? fcFrames.ToArray() : GtFrames(plans);
        var candidates = fcFrames.Select(f => f - n).ToArray();
        return new LoadOutcome(plans, Warn(timeline.Length == 0), request with { Mode = PlaybackMode.LeadFixed, LeadHours = n },
            timeline, candidates, PlaybackMode.LeadFixed, double.NaN, n);
    }

    /// <summary>Start 직전(같은 시각 포함)에 시작한 예보, 없으면 가장 이른 예보(A-26).</summary>
    public static double DefaultInit(double[] inits, double start)
    {
        if (inits.Length == 0) return double.NaN;
        int k = UpperBound(inits, start + Eps) - 1;
        return k >= 0 ? inits[k] : inits[0];
    }

    private static DatasetLoadPlan TimeWindow(WeatherDataset ds, double from, double to)
    {
        int t0 = LowerBound(ds.ValidTimes, from - Eps);
        int t1 = Math.Max(t0, UpperBound(ds.ValidTimes, to + Eps));
        return new DatasetLoadPlan(ds, t0, t1, 0, 0, ds.ValidTimes.Skip(t0).Take(t1 - t0).ToArray());
    }

    private static double[] GtFrames(IEnumerable<DatasetLoadPlan> plans) =>
        plans.Where(p => !p.Dataset.IsForecast).SelectMany(p => p.Frames).Distinct().OrderBy(v => v).ToArray();

    /// <summary>리드 인덱스 구간: from &lt; 리드 ≤ to (리드 0h 제외).</summary>
    private static (int, int) LeadWindow(WeatherDataset ds, double from, double to)
    {
        var leads = ds.LeadHours.Select(h => (double)h).ToArray();
        int l0 = UpperBound(leads, from + Eps);
        int l1 = Math.Max(l0, UpperBound(leads, to + Eps));
        return (l0, l1);
    }

    private static string? Warn(bool empty) => empty
        ? "No dataset has data in the requested range. Missing cells will show as gray (NaN)."
        : null;

    private static int IndexOf(double[] sorted, double value)
    {
        int i = LowerBound(sorted, value - Eps);
        return i < sorted.Length && Math.Abs(sorted[i] - value) < Eps ? i : -1;
    }

    private static double Nearest(double[] sorted, double value)
    {
        double best = sorted[0];
        foreach (double v in sorted)
            if (Math.Abs(v - value) < Math.Abs(best - value)) best = v;
        return best;
    }

    private static int LowerBound(double[] sorted, double value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] < value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static int UpperBound(double[] sorted, double value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] <= value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
