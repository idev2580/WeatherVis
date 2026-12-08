using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WeatherVisGodot.Core;

/// <summary>
/// The datasets and the confirmed Load range that channel data is read
/// against, plus how derived values are computed (A-21: GPU when available)
/// and where they persist (null = memory only).
/// </summary>
public sealed record LoadContext(DatasetRegistry Registry, LoadOutcome Outcome,
    IDerivedCompute? Compute = null, DerivedDiskCache? DiskCache = null)
{
    public IDerivedCompute Derived => Compute ?? CpuDerivedCompute.Instance;

    public DatasetLoadPlan? PlanOf(string datasetId) =>
        Outcome.Plans.FirstOrDefault(p => p.Dataset.Id == datasetId);
}

/// <summary>
/// Turns a channel selection into the slices it needs and reads or computes
/// them for the whole Load range (A-13):
/// <list type="bullet">
/// <item>raw: the selected (dataset, variable, level) and, for an
///   ensemble, only the selected member;</item>
/// <item>squared_error: computed from that member's raw slice and the GT
///   slices (both kept as ordinary LRU slices, shared with raw cells);</item>
/// <item>mean / variance / crps: all members are read block by block,
///   reduced, and dropped; only the result slice is kept.</item>
/// </list>
/// Derived values go through <see cref="LoadContext.Derived"/> (compute
/// shader or CPU) and the disk cache: a cache hit reads and computes nothing.
/// Pure C#; <see cref="Prepare"/> runs on a worker thread and never mutates
/// the store (the caller commits the returned slices on the main thread).
/// </summary>
public static class ChannelLoader
{
    /// <summary>Peak bytes of member data held at once while reducing an ensemble.</summary>
    public const long MemberBlockBytes = 256L * 1024 * 1024;

    /// <summary>The slices a cell displays for <paramref name="sel"/> (GT: one per GT dataset).</summary>
    public static IReadOnlyList<SliceKey> DisplayKeys(LoadContext ctx, ChannelSelection sel)
    {
        if (sel.IsGroundTruth)
        {
            var keys = new List<SliceKey>();
            foreach (var gt in ctx.Registry.GroundTruths)
            {
                var plan = ctx.PlanOf(gt.Id);
                if (plan is null || plan.TimeEndIndexExclusive <= plan.TimeStartIndex) continue;
                if (GtLevelOfSelection(ctx, gt, sel) is not int pos) continue;
                keys.Add(new SliceKey(gt.Id, sel.VarName, pos, DerivedKind.Raw, ChannelSelection.NoMember));
            }
            return keys;
        }
        var ds = ctx.Registry.Datasets.FirstOrDefault(d => d.Id == sel.DatasetId);
        if (ds is null || ctx.PlanOf(ds.Id) is null) return Array.Empty<SliceKey>();
        bool perMember = ds.Kind == DatasetKind.EnsembleForecast &&
            sel.Derived is DerivedKind.Raw or DerivedKind.SquaredError;
        return new[]
        {
            new SliceKey(ds.Id, sel.VarName, sel.LevelIndex, sel.Derived,
                perMember ? sel.MemberIndex : ChannelSelection.NoMember),
        };
    }

    /// <summary>
    /// Reads/computes every slice the selections need that <paramref name="store"/>
    /// lacks. Returns the new slices (display slices plus raw inputs that
    /// were read for squared_error / crps). Checks <paramref name="ct"/>
    /// between reads.
    /// </summary>
    public static List<Slice> Prepare(LoadContext ctx, IEnumerable<ChannelSelection> selections,
        ChannelStore store, Func<IZarrReader> readerFactory,
        CancellationToken ct = default, IProgress<JobProgress>? progress = null)
    {
        var made = new Dictionary<SliceKey, Slice>();
        var todo = selections.SelectMany(s => DisplayKeys(ctx, s))
            .Distinct().Where(k => !store.Contains(k)).ToList();
        if (todo.Count == 0) return new List<Slice>();
        using var session = new ReaderSession(readerFactory);
        for (int i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var key = todo[i];
            var ds = Dataset(ctx, key.DatasetId);
            string stage = $"{ds.Name} · {key.VarName} · {ChannelOptions.Label(key.Kind)}" +
                (key.Member >= 0 ? $" (member {ds.MemberIds[key.Member]})" : "");
            var step = new StepProgress(progress, i, todo.Count, stage);
            if (!made.ContainsKey(key))
                made[key] = Make(ctx, key, store, made, session, ct, step);
        }
        ct.ThrowIfCancellationRequested();
        return made.Values.ToList();
    }

    private static Slice Make(LoadContext ctx, SliceKey key, ChannelStore store,
        Dictionary<SliceKey, Slice> made, ReaderSession session, CancellationToken ct, StepProgress step)
    {
        var ds = Dataset(ctx, key.DatasetId);
        var plan = ctx.PlanOf(ds.Id) ?? throw new InvalidOperationException($"'{ds.Name}' is not loaded.");
        if (key.Kind == DerivedKind.Raw)
        {
            step.Report(0);
            return ReadRaw(ds, plan, key, session);
        }

        // A-21: a derived channel computed before (same data, range, truth) is reused.
        string? cacheKey = ctx.DiskCache is null ? null : DerivedDiskCache.KeyOf(ctx, ds, plan, key);
        if (cacheKey is not null && ctx.DiskCache!.TryLoad(cacheKey, key, ds, out var cached))
            return cached;

        var result = key.Kind switch
        {
            DerivedKind.SquaredError => SquaredError(ctx, ds, plan, key, store, made, session, ct, step),
            DerivedKind.Mean or DerivedKind.Variance or DerivedKind.CRPS =>
                ReduceMembers(ctx, ds, plan, key, store, made, session, ct, step),
            _ => throw new ArgumentException($"Unsupported derived kind {key.Kind}."),
        };
        if (cacheKey is not null) ctx.DiskCache!.Save(cacheKey, result);
        return result;
    }

    private static Slice ReadRaw(WeatherDataset ds, DatasetLoadPlan plan, SliceKey key, ReaderSession session)
    {
        var reader = session.For(ds);
        var data = SliceReader.Read(ds, key.VarName, reader,
            TimeRange(plan), LeadRange(ds, plan), key.Level,
            AxisRange.Single(Math.Max(0, key.Member)), out var shape);
        return new Slice
        {
            Key = key, Data = data, T = shape.T, L = shape.L, H = shape.H, W = shape.W,
            TimeStart = plan.TimeStartIndex, LeadStart = ds.IsForecast ? plan.LeadStartIndex : 0,
            TimeCoord = ds.InitTimes,
        };
    }

    /// <summary>
    /// squared_error over the whole range in one compute call: the member's
    /// raw slice is already <c>[T·L, 1, H, W]</c>; truth is gathered per
    /// (time, lead) at the matching valid time.
    /// </summary>
    private static Slice SquaredError(LoadContext ctx, WeatherDataset ds, DatasetLoadPlan plan,
        SliceKey key, ChannelStore store, Dictionary<SliceKey, Slice> made,
        ReaderSession session, CancellationToken ct, StepProgress step)
    {
        var rawKey = key with { Kind = DerivedKind.Raw };
        var raw = Get(store, made, rawKey) ?? (made[rawKey] = ReadRaw(ds, plan, rawKey, session));
        step.Report(0.4);
        var truthSource = TruthSlices(ctx, ds, key, store, made, session, ct);
        step.Report(0.7);
        int grids = raw.T * raw.L, grid = raw.H * raw.W;
        var truth = new float[(long)grids * grid];
        for (int t = 0; t < raw.T; t++)
            for (int l = 0; l < raw.L; l++)
                truthSource.Copy(ValidTime(ds, raw.TimeStart + t, raw.LeadStart + l),
                    raw.H, raw.W, truth.AsSpan((int)((long)(t * raw.L + l) * grid), grid));
        ct.ThrowIfCancellationRequested();
        var output = new float[(long)grids * grid];
        ctx.Derived.Reduce(DerivedKind.SquaredError, grids, 1, raw.H, raw.W, raw.Data, truth, output);
        return new Slice
        {
            Key = key, Data = output, T = raw.T, L = raw.L, H = raw.H, W = raw.W,
            TimeStart = raw.TimeStart, LeadStart = raw.LeadStart, TimeCoord = ds.InitTimes,
        };
    }

    /// <summary>
    /// mean / variance / crps: members are read in blocks of leads sized to
    /// <see cref="MemberBlockBytes"/>, reduced (GPU or CPU), and dropped.
    /// </summary>
    private static Slice ReduceMembers(LoadContext ctx, WeatherDataset ds, DatasetLoadPlan plan,
        SliceKey key, ChannelStore store, Dictionary<SliceKey, Slice> made,
        ReaderSession session, CancellationToken ct, StepProgress step)
    {
        var truthSource = key.Kind == DerivedKind.CRPS
            ? TruthSlices(ctx, ds, key, store, made, session, ct)
            : null;
        var reader = session.For(ds);
        var time = TimeRange(plan);
        var lead = LeadRange(ds, plan);
        int m = Math.Max(1, ds.MemberIds.Length);
        var variable = ds.Variables.First(v => v.Name == key.VarName);
        int h = (int)variable.Shape[Array.FindIndex(variable.DimNames, d => DimNames.Normalize(d) == StandardDim.Latitude)];
        int w = (int)variable.Shape[Array.FindIndex(variable.DimNames, d => DimNames.Normalize(d) == StandardDim.Longitude)];
        long perLead = (long)m * h * w * sizeof(float);
        int leadBlock = (int)Math.Clamp(MemberBlockBytes / Math.Max(1, perLead), 1, Math.Max(1, lead.Count));

        int T = time.Count, L = lead.Count, grid = h * w;
        var outData = new float[(long)T * L * grid];
        int blocks = T * ((L + leadBlock - 1) / Math.Max(1, leadBlock));
        int done = 0;
        for (int t = 0; t < T; t++)
            for (int l0 = 0; l0 < L; l0 += leadBlock)
            {
                ct.ThrowIfCancellationRequested();
                step.Report(blocks == 0 ? 0 : (double)done++ / blocks);
                int lb = Math.Min(leadBlock, L - l0);
                // [1, lb, M, H, W] is exactly the compute input layout [grids, M, H, W].
                var block = SliceReader.Read(ds, key.VarName, reader,
                    AxisRange.Single(time.Start + t), new AxisRange(lead.Start + l0, lb),
                    key.Level, new AxisRange(0, m), out var bs);
                float[]? truth = null;
                if (truthSource is not null)
                {
                    truth = new float[(long)lb * grid];
                    for (int l = 0; l < lb; l++)
                        truthSource.Copy(ValidTime(ds, time.Start + t, lead.Start + l0 + l),
                            h, w, truth.AsSpan(l * grid, grid));
                }
                ctx.Derived.Reduce(key.Kind, lb, bs.M, h, w, block, truth,
                    outData.AsSpan((int)(((long)t * L + l0) * grid), lb * grid));
            }
        return new Slice
        {
            Key = key, Data = outData, T = T, L = L, H = h, W = w,
            TimeStart = time.Start, LeadStart = lead.Start, TimeCoord = ds.InitTimes,
        };
    }

    /// <summary>GT slices at the forecast's level (from the store, or read now).</summary>
    private static TruthSource TruthSlices(LoadContext ctx, WeatherDataset ds, SliceKey key,
        ChannelStore store, Dictionary<SliceKey, Slice> made, ReaderSession session, CancellationToken ct)
    {
        var list = new List<(Slice, WeatherDataset)>();
        foreach (var gt in ctx.Registry.GroundTruths)
        {
            ct.ThrowIfCancellationRequested();
            var gplan = ctx.PlanOf(gt.Id);
            if (gplan is null || !gt.HasVariable(key.VarName)) continue;
            int pos;
            if (key.Level < 0) pos = ChannelSelection.NoLevel;
            else
            {
                pos = Array.IndexOf(gt.Levels, ds.Levels[key.Level]);
                if (pos < 0) continue;
            }
            var gk = new SliceKey(gt.Id, key.VarName, pos, DerivedKind.Raw, ChannelSelection.NoMember);
            list.Add((Get(store, made, gk) ?? (made[gk] = ReadRaw(gt, gplan, gk, session)), gt));
        }
        return new TruthSource(ds, list);
    }

    /// <summary>
    /// 예보 격자에 맞춘 GT(A-24). 같은 격자의 GT가 그 시각을 덮으면 그대로 쓰고, 아니면 다른
    /// 격자의 GT를 면적 가중 평균으로 예보 격자에 맞춘다. 덮는 GT가 없으면 NaN이다.
    /// </summary>
    internal sealed class TruthSource(WeatherDataset forecast, List<(Slice Slice, WeatherDataset Gt)> truth)
    {
        private readonly Dictionary<string, ConservativeRegridder> _regrid = new();

        /// <summary>격자 맞춤을 한 번이라도 썼는지.</summary>
        public bool Regridded { get; private set; }

        /// <summary>시각 valid의 GT를 [h, w] 예보 격자로 dst에 쓴다. 덮는 GT가 없으면 NaN, false.</summary>
        public bool Copy(double valid, int h, int w, Span<float> dst)
        {
            foreach (var (s, _) in truth)
            {
                if (s.H != h || s.W != w) continue;
                int off = s.GridOffset(s.TimeIndexOf(valid), 0);
                if (off < 0) continue;
                s.Data.AsSpan(off, h * w).CopyTo(dst);
                return true;
            }
            if (forecast.Latitudes.Length == h && forecast.Longitudes.Length == w)
                foreach (var (s, gt) in truth)
                {
                    if (s.H == h && s.W == w) continue;
                    if (gt.Latitudes.Length != s.H || gt.Longitudes.Length != s.W) continue;
                    int off = s.GridOffset(s.TimeIndexOf(valid), 0);
                    if (off < 0) continue;
                    if (!_regrid.TryGetValue(gt.Id, out var rg))
                        _regrid[gt.Id] = rg = ConservativeRegridder.Build(
                            gt.Latitudes, gt.Longitudes, forecast.Latitudes, forecast.Longitudes);
                    rg.Apply(s.Data.AsSpan(off, s.H * s.W), dst);
                    Regridded = true;
                    return true;
                }
            dst.Fill(float.NaN);
            return false;
        }
    }

    /// <summary>
    /// GT와 비교하는 채널(squared_error, CRPS)에서 GT 격자를 예보 격자에 맞춰 계산하는지 안내하는
    /// 문구(A-24). 같은 격자의 GT가 있거나 GT와 비교하지 않는 채널이면 null.
    /// </summary>
    public static string? TruthRegridNote(LoadContext ctx, ChannelSelection sel)
    {
        if (sel.IsGroundTruth || sel.Derived is not (DerivedKind.SquaredError or DerivedKind.CRPS)) return null;
        var ds = ctx.Registry.Datasets.FirstOrDefault(d => d.Id == sel.DatasetId);
        if (ds is null) return null;
        var gts = ctx.Registry.GroundTruths.Where(g => g.HasVariable(sel.VarName) && ctx.PlanOf(g.Id) is not null).ToList();
        if (gts.Count == 0 || gts.Any(g => g.Latitudes.Length == ds.Latitudes.Length &&
                                           g.Longitudes.Length == ds.Longitudes.Length))
            return null;
        var g0 = gts[0];
        return $"GT regridded {g0.Latitudes.Length}×{g0.Longitudes.Length} → " +
               $"{ds.Latitudes.Length}×{ds.Longitudes.Length} (area-weighted)";
    }

    /// <summary>Valid time of a forecast (time, lead) index pair.</summary>
    public static double ValidTime(WeatherDataset ds, int t, int l) =>
        ds.IsForecast && ds.Convention == TimeConvention.InitTime
            ? ds.InitTimes[t] + ds.LeadHours[l]
            : ds.InitTimes[t];

    /// <summary>
    /// Forecast (time, lead) indices that show <paramref name="valid"/> at
    /// <paramref name="leadHours"/>, within the plan; false when none.
    /// </summary>
    public static bool TryResolveAxes(WeatherDataset ds, DatasetLoadPlan plan,
        double valid, long leadHours, out int t, out int l)
    {
        t = l = -1;
        if (!ds.IsForecast)
        {
            t = Array.BinarySearch(ds.InitTimes, valid);
            l = 0;
            return t >= plan.TimeStartIndex && t < plan.TimeEndIndexExclusive;
        }
        l = Array.IndexOf(ds.LeadHours, leadHours);
        if (l < 0) return false;
        t = Array.BinarySearch(ds.InitTimes,
            ds.Convention == TimeConvention.InitTime ? valid - leadHours : valid);
        return t >= plan.TimeStartIndex && t < plan.TimeEndIndexExclusive &&
               l >= plan.LeadStartIndex && l < plan.LeadEndIndexExclusive;
    }

    /// <summary>Dataset level index of a GT selection in one GT dataset, or null when absent.</summary>
    public static int? GtLevelOfSelection(LoadContext ctx, WeatherDataset gt, ChannelSelection sel)
    {
        var v = gt.Variables.FirstOrDefault(x => x.Name == sel.VarName);
        if (v is null) return null;
        bool leveled = v.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Level);
        if (sel.LevelIndex == ChannelSelection.NoLevel)
            return leveled ? null : ChannelSelection.NoLevel;
        if (!leveled) return null;
        var union = new SortedSet<double>();
        foreach (var g in ctx.Registry.GroundTruths)
            if (g.Variables.Any(x => x.Name == sel.VarName &&
                    x.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Level)))
                foreach (double lv in g.Levels) union.Add(lv);
        if (sel.LevelIndex < 0 || sel.LevelIndex >= union.Count) return null;
        int pos = Array.IndexOf(gt.Levels, union.ElementAt(sel.LevelIndex));
        return pos < 0 ? null : pos;
    }

    private static Slice? Get(ChannelStore store, Dictionary<SliceKey, Slice> made, SliceKey key) =>
        made.TryGetValue(key, out var s) ? s : store.TryGet(key);

    private static WeatherDataset Dataset(LoadContext ctx, string id) =>
        ctx.Registry.Datasets.FirstOrDefault(d => d.Id == id)
            ?? throw new InvalidOperationException("Dataset was removed.");

    private static AxisRange TimeRange(DatasetLoadPlan p) =>
        new(p.TimeStartIndex, Math.Max(0, p.TimeEndIndexExclusive - p.TimeStartIndex));

    private static AxisRange LeadRange(WeatherDataset ds, DatasetLoadPlan p) =>
        ds.IsForecast
            ? new(p.LeadStartIndex, Math.Max(0, p.LeadEndIndexExclusive - p.LeadStartIndex))
            : new(0, 1);

    /// <summary>Opens each dataset once per prepare (native readers need Open per store).</summary>
    private sealed class ReaderSession(Func<IZarrReader> factory) : IDisposable
    {
        private readonly Dictionary<string, IZarrReader> _readers = new();

        public IZarrReader For(WeatherDataset ds)
        {
            if (_readers.TryGetValue(ds.Id, out var r)) return r;
            r = factory();
            r.Open(ds.Path);
            return _readers[ds.Id] = r;
        }

        public void Dispose()
        {
            foreach (var r in _readers.Values) r.Dispose();
        }
    }

    /// <summary>Maps a sub-step fraction into the overall progress of one key.</summary>
    private readonly struct StepProgress(IProgress<JobProgress>? progress, int index, int count, string stage)
    {
        public void Report(double fraction) =>
            progress?.Report(new JobProgress((index + Math.Clamp(fraction, 0, 1)) / Math.Max(1, count),
                $"Loading {stage}"));
    }
}
