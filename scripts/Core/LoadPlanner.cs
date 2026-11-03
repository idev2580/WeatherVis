using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>Requested valid-time window plus prediction lead-time cap (hours).</summary>
public sealed record LoadRequest(double StartValid, double EndValid, double LeadCapHours);

/// <summary>Per-dataset index ranges selected by <see cref="LoadPlanner"/>.</summary>
public sealed record DatasetLoadPlan(
    WeatherDataset Dataset,
    int TimeStartIndex,
    int TimeEndIndexExclusive,
    int LeadStartIndex,
    int LeadEndIndexExclusive,
    double[] Frames);

/// <summary>Result of planning a load. A warning (SPEC: empty-coverage alert)
/// does not block loading; uncovered cells read back as NaN.</summary>
public sealed record LoadOutcome(IReadOnlyList<DatasetLoadPlan> Plans, string? Warning);

/// <summary>
/// Pure-C# load planner (no Godot dependency).
/// SPEC rules: max lead time 720h; loadable when ANY dataset covers the range;
/// warn when NOTHING covers it.
/// </summary>
public static class LoadPlanner
{
    public const double MaxLeadHours = 720;

    public static LoadOutcome Plan(IEnumerable<WeatherDataset> datasets, LoadRequest request)
    {
        double start = Math.Min(request.StartValid, request.EndValid);
        double end = Math.Max(request.StartValid, request.EndValid);
        double leadCap = Math.Clamp(request.LeadCapHours, 0, MaxLeadHours);

        var list = datasets.ToList();
        var plans = new List<DatasetLoadPlan>();
        bool anyCovered = false;

        foreach (var ds in list)
        {
            bool covered = ds.ValidEnd >= start && ds.ValidStart <= end;
            anyCovered |= covered;

            int t0 = LowerBound(ds.ValidTimes, start);
            int t1 = UpperBound(ds.ValidTimes, end);

            int l0 = 0, l1 = 0;
            double[] frames;
            if (!ds.IsForecast)
            {
                frames = covered
                    ? ds.ValidTimes.Skip(t0).Take(Math.Max(0, t1 - t0)).ToArray()
                    : Array.Empty<double>();
            }
            else if (ds.Convention == TimeConvention.ValidTime)
            {
                l1 = UpperBound(ds.LeadHours.Select(h => (double)h).ToArray(), leadCap);
                frames = covered
                    ? ds.ValidTimes.Skip(t0).Take(Math.Max(0, t1 - t0)).ToArray()
                    : Array.Empty<double>();
            }
            else // Init-time: frames are init+lead combos inside the window.
            {
                l1 = UpperBound(ds.LeadHours.Select(h => (double)h).ToArray(), leadCap);
                var set = new SortedSet<double>();
                double[] inits = ds.InitTimes;
                for (int ti = 0; ti < inits.Length; ti++)
                    for (int li = 0; li < l1; li++)
                    {
                        double valid = inits[ti] + ds.LeadHours[li];
                        if (valid >= start && valid <= end) set.Add(valid);
                    }
                // Load init times whose [init, init+cap] window touches the request.
                t0 = LowerBound(inits, start - leadCap);
                t1 = UpperBound(inits, end);
                frames = set.ToArray();
            }

            plans.Add(new DatasetLoadPlan(ds, t0, Math.Max(t0, t1), l0, Math.Max(l0, l1), frames));
        }

        string? warning = anyCovered
            ? null
            : "No dataset has data in the requested range. Missing cells will show as gray (NaN).";
        return new LoadOutcome(plans, warning);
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
