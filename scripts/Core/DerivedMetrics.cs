using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WeatherVisGodot.Core;

/// <summary>
/// Derived value kinds (SPEC DataSelectorPanel). MeanSquaredError is the
/// ensemble-mean squared error from Optimization Policy 2; it is computed
/// and cached but not offered in the selector.
/// </summary>
public enum DerivedKind
{
    Raw,
    SquaredError,
    Mean,
    Variance,
    CRPS,
    MeanSquaredError,
}

/// <summary>
/// Pure per-cell math for derived values. Grids are H*W float arrays
/// (lat-major, matching the cache extract order). NaN propagates per cell.
/// Variance is the population variance (divide by N), i.e. ensemble spread.
/// CRPS is the empirical form with no Gaussian assumption:
/// mean|x_m - y| - 0.5 * mean|x_m - x_n|.
/// </summary>
public static class DerivedMetrics
{
    public static float MeanOf(float[] members)
    {
        double s = 0;
        foreach (float x in members)
        {
            if (float.IsNaN(x)) return float.NaN;
            s += x;
        }
        return (float)(s / members.Length);
    }

    public static float VarianceOf(float[] members)
    {
        float mean = MeanOf(members);
        if (float.IsNaN(mean)) return float.NaN;
        double s = 0;
        foreach (float x in members)
        {
            double d = x - mean;
            s += d * d;
        }
        return (float)(s / members.Length);
    }

    public static float SquaredError(float forecast, float truth) =>
        float.IsNaN(forecast) || float.IsNaN(truth)
            ? float.NaN
            : (forecast - truth) * (forecast - truth);

    public static float CRPSValue(float[] members, float obs)
    {
        if (float.IsNaN(obs)) return float.NaN;
        foreach (float x in members)
            if (float.IsNaN(x)) return float.NaN;
        int m = members.Length;
        double t1 = 0;
        foreach (float x in members) t1 += Math.Abs(x - obs);
        t1 /= m;
        double t2 = 0;
        foreach (float a in members)
            foreach (float b in members)
                t2 += Math.Abs(a - b);
        t2 /= 2.0 * m * m;
        return (float)(t1 - t2);
    }

    public static float[] MeanGrid(IReadOnlyList<float[]> members)
    {
        int n = members[0].Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = MeanOf(cell);
        }
        return out_;
    }

    public static float[] VarianceGrid(IReadOnlyList<float[]> members)
    {
        int n = members[0].Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = VarianceOf(cell);
        }
        return out_;
    }

    public static float[] SquaredErrorGrid(float[] forecast, float[] truth)
    {
        if (forecast.Length != truth.Length)
            throw new InvalidOperationException("Grid size mismatch.");
        var out_ = new float[forecast.Length];
        for (int i = 0; i < out_.Length; i++) out_[i] = SquaredError(forecast[i], truth[i]);
        return out_;
    }

    public static float[] CRPSGrid(IReadOnlyList<float[]> members, float[] obs)
    {
        int n = obs.Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = CRPSValue(cell, obs[i]);
        }
        return out_;
    }
}

/// <summary>
/// Load-finalize precompute + file cache for derived grids (SPEC Optimization
/// Policy 2: precompute at load finalize, stored to cache files).
/// Keyed by (dataset, variable, level, lead-axis, time-axis, metric, member).
/// Raw values stay in <see cref="DataCache"/> and are resolved live.
/// </summary>
public sealed class DerivedStore
{
    private const string Magic = "WVD1";

    private sealed record Key(
        string Ds, string Var, int Level, int Lead, int Time,
        DerivedKind Metric, int Member);

    private readonly Dictionary<Key, float[]> _grids = new();

    /// <summary>Cache directory for .bin files. Null = in-memory only.</summary>
    public string? CacheDir { get; set; }

    public string? LastCacheError { get; private set; }

    public int Count => _grids.Count;

    public void Clear() => _grids.Clear();

    /// <summary>
    /// Precomputes every derived grid for every forecast plan in
    /// <see cref="AppState.LastOutcome"/> (GT truth matched by valid time).
    /// </summary>
    public void Precompute(AppState state)
    {
        Clear();
        var outcome = state.LastOutcome;
        if (outcome is null) return;
        var plans = outcome.Plans.ToDictionary(p => p.Dataset.Id);
        foreach (var plan in outcome.Plans)
        {
            var ds = plan.Dataset;
            if (!ds.IsForecast) continue;
            PrecomputeDataset(state, plans, ds, plan);
        }
        if (CacheDir is not null)
            SaveCache();
    }

    private void PrecomputeDataset(AppState state,
        Dictionary<string, DatasetLoadPlan> plans, WeatherDataset ds, DatasetLoadPlan plan)
    {
        foreach (var variable in ds.Variables)
        {
            int h, w;
            try
            {
                (h, w) = GridSize(state.Cache, ds.Id, variable.Name);
            }
            catch (InvalidOperationException)
            {
                continue; // not loaded (e.g. empty range): nothing to derive
            }
            if (h == 0 || w == 0) continue;
            bool ens = ds.Kind == DatasetKind.EnsembleForecast;
            int members = ens ? ds.MemberIds.Length : 1;
            int levels;
            try { levels = LevelCount(state.Cache, ds.Id, variable.Name); }
            catch (InvalidOperationException) { continue; }

            for (int li = 0; li < levels; li++)
            {
                int levelPos = levels == 1 && !HasAxis(state.Cache, ds.Id, variable.Name, StandardDim.Level)
                    ? ChannelSelection.NoLevel : li;
                for (int lj = plan.LeadStartIndex; lj < plan.LeadEndIndexExclusive; lj++)
                {
                    for (int ti = plan.TimeStartIndex; ti < plan.TimeEndIndexExclusive; ti++)
                    {
                        double valid = ds.Convention == TimeConvention.InitTime
                            ? ds.InitTimes[ti] + ds.LeadHours[lj]
                            : ds.InitTimes[ti];
                        var memberGrids = new List<float[]>();
                        for (int mi = 0; mi < members; mi++)
                            memberGrids.Add(Extract(state.Cache, ds.Id, variable.Name,
                                ti, lj, levelPos, ens ? mi : ChannelSelection.NoMember, h, w));
                        float[]? truth = TruthGrid(state, plans, ds, variable.Name,
                            levelPos, valid, h, w);

                        if (ens)
                        {
                            float[] mean = DerivedMetrics.MeanGrid(memberGrids);
                            Store(ds.Id, variable.Name, levelPos, lj, ti,
                                DerivedKind.Mean, ChannelSelection.NoMember, mean);
                            Store(ds.Id, variable.Name, levelPos, lj, ti,
                                DerivedKind.Variance, ChannelSelection.NoMember,
                                DerivedMetrics.VarianceGrid(memberGrids));
                            if (truth is not null)
                            {
                                Store(ds.Id, variable.Name, levelPos, lj, ti,
                                    DerivedKind.CRPS, ChannelSelection.NoMember,
                                    DerivedMetrics.CRPSGrid(memberGrids, truth));
                                Store(ds.Id, variable.Name, levelPos, lj, ti,
                                    DerivedKind.MeanSquaredError, ChannelSelection.NoMember,
                                    DerivedMetrics.SquaredErrorGrid(mean, truth));
                                for (int mi = 0; mi < members; mi++)
                                    Store(ds.Id, variable.Name, levelPos, lj, ti,
                                        DerivedKind.SquaredError, mi,
                                        DerivedMetrics.SquaredErrorGrid(memberGrids[mi], truth));
                            }
                        }
                        else if (truth is not null)
                        {
                            Store(ds.Id, variable.Name, levelPos, lj, ti,
                                DerivedKind.SquaredError, ChannelSelection.NoMember,
                                DerivedMetrics.SquaredErrorGrid(memberGrids[0], truth));
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Resolves a display grid for a validated selection at a valid time and
    /// lead. Raw grids come from the cache; derived grids from this store.
    /// Returns false when the combination is not loaded/covered (gray cell).
    /// </summary>
    public bool TryResolveGrid(AppState state, ChannelSelection sel,
        double validTime, long leadHours, out float[] grid, out int h, out int w)
    {
        grid = Array.Empty<float>();
        h = w = 0;
        if (sel.IsGroundTruth)
            return TryResolveGt(state, sel, validTime, out grid, out h, out w);

        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == sel.DatasetId);
        var plan = state.LastOutcome?.Plans.FirstOrDefault(p => p.Dataset.Id == sel.DatasetId);
        if (ds is null || plan is null || !ds.HasVariable(sel.VarName)) return false;
        (h, w) = GridSize(state.Cache, ds.Id, sel.VarName);
        if (!TryResolveAxes(ds, plan, validTime, leadHours, out int ti, out int lj))
            return false;
        int levelPos = sel.LevelIndex;
        int memberPos = sel.MemberIndex;

        switch (sel.Derived)
        {
            case DerivedKind.Raw:
                grid = Extract(state.Cache, ds.Id, sel.VarName, ti, lj, levelPos,
                    ds.Kind == DatasetKind.EnsembleForecast ? memberPos : ChannelSelection.NoMember,
                    h, w);
                return true;
            case DerivedKind.SquaredError when ds.Kind != DatasetKind.EnsembleForecast:
            case DerivedKind.Mean:
            case DerivedKind.Variance:
            case DerivedKind.CRPS:
                memberPos = ChannelSelection.NoMember;
                break;
        }
        return _grids.TryGetValue(
            new Key(ds.Id, sel.VarName, levelPos, lj, ti, sel.Derived, memberPos),
            out grid!);
    }

    private bool TryResolveGt(AppState state, ChannelSelection sel,
        double validTime, out float[] grid, out int h, out int w)
    {
        grid = Array.Empty<float>();
        h = w = 0;
        if (sel.Derived != DerivedKind.Raw) return false;
        var gts = state.Registry.GroundTruths.ToList();
        foreach (var gt in gts)
        {
            int idx = Array.BinarySearch(gt.ValidTimes, validTime);
            if (idx < 0 || !gt.HasVariable(sel.VarName)) continue;
            var plan = state.LastOutcome?.Plans.FirstOrDefault(p => p.Dataset.Id == gt.Id);
            if (plan is null) continue;
            int ti = idx - plan.TimeStartIndex;
            if (ti < 0 || ti >= plan.TimeEndIndexExclusive - plan.TimeStartIndex)
                continue;
            (h, w) = GridSize(state.Cache, gt.Id, sel.VarName);
            int levelPos = ResolveGtLevel(state, gt, sel, out bool ok);
            if (!ok) continue;
            grid = Extract(state.Cache, gt.Id, sel.VarName, ti, 0, levelPos,
                ChannelSelection.NoMember, h, w);
            return true;
        }
        return false;
    }

    private static bool TryResolveAxes(WeatherDataset ds, DatasetLoadPlan plan,
        double validTime, long leadHours, out int ti, out int lj)
    {
        ti = lj = -1;
        int li = Array.IndexOf(ds.LeadHours, leadHours);
        if (ds.IsForecast && li < 0) return false;
        int timeIdx;
        if (!ds.IsForecast || ds.Convention == TimeConvention.ValidTime)
        {
            timeIdx = Array.BinarySearch(ds.InitTimes, validTime);
            if (timeIdx < 0) return false;
        }
        else
        {
            timeIdx = Array.BinarySearch(ds.InitTimes, validTime - leadHours);
            if (timeIdx < 0) return false;
        }
        ti = timeIdx;
        lj = ds.IsForecast ? li : 0;
        if (ti < plan.TimeStartIndex || ti >= plan.TimeEndIndexExclusive) return false;
        if (ds.IsForecast &&
            (lj < plan.LeadStartIndex || lj >= plan.LeadEndIndexExclusive)) return false;
        return true;
    }

    private float[]? TruthGrid(AppState state, Dictionary<string, DatasetLoadPlan> plans,
        WeatherDataset ds, string varName, int levelPos, double valid, int h, int w)
    {
        foreach (var gt in state.Registry.GroundTruths)
        {
            int idx = Array.BinarySearch(gt.ValidTimes, valid);
            if (idx < 0 || !gt.HasVariable(varName)) continue;
            if (!plans.TryGetValue(gt.Id, out var gplan)) continue;
            int ti = idx - gplan.TimeStartIndex;
            if (ti < 0 || ti >= gplan.TimeEndIndexExclusive - gplan.TimeStartIndex)
                continue;
            int gLevel = levelPos;
            if (levelPos != ChannelSelection.NoLevel)
            {
                double lv = ds.Levels[levelPos];
                gLevel = Array.IndexOf(gt.Levels, lv);
                if (gLevel < 0) continue;
            }
            return Extract(state.Cache, gt.Id, varName, ti, 0, gLevel,
                ChannelSelection.NoMember, h, w);
        }
        return null;
    }

    private static int ResolveGtLevel(AppState state, WeatherDataset gt,
        ChannelSelection sel, out bool ok)
    {
        var levels = ChannelOptions.BuildLevelItems(state, ChannelSelection.GroundTruthId, sel.VarName)
            .Where(l => l.Value.HasValue).Select(l => l.Value!.Value).ToList();
        if (sel.LevelIndex == ChannelSelection.NoLevel)
        {
            ok = levels.Count == 0 ||
                !gt.Variables.Any(v => v.Name == sel.VarName &&
                    v.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Level));
            // NoLevel is fine when this dataset's variable is unleveled;
            // if it IS leveled, resolution still needs a level -> fail.
            if (ok && levels.Count > 0)
            {
                bool leveled = gt.Variables.Any(v => v.Name == sel.VarName &&
                    v.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Level));
                ok = !leveled;
            }
            return ChannelSelection.NoLevel;
        }
        if (sel.LevelIndex < 0 || sel.LevelIndex >= levels.Count) { ok = false; return -1; }
        int pos = Array.IndexOf(gt.Levels, levels[sel.LevelIndex]);
        ok = pos >= 0;
        return pos;
    }

    private void Store(string ds, string var, int level, int lead, int time,
        DerivedKind metric, int member, float[] grid) =>
        _grids[new Key(ds, var, level, lead, time, metric, member)] = grid;

    private static (int H, int W) GridSize(DataCache cache, string dsId, string var)
    {
        var axes = cache.AxesOf(dsId, var);
        var shape = cache.ShapeOf(dsId, var);
        int h = -1, w = -1;
        for (int i = 0; i < axes.Length; i++)
        {
            if (axes[i] == StandardDim.Latitude) h = (int)shape[i];
            if (axes[i] == StandardDim.Longitude) w = (int)shape[i];
        }
        if (h < 0 || w < 0) throw new InvalidOperationException($"'{var}' has no lat/lon axes.");
        return (h, w);
    }

    private static bool HasAxis(DataCache cache, string dsId, string var, StandardDim role)
    {
        try { return cache.AxesOf(dsId, var).Contains(role); }
        catch (InvalidOperationException) { return false; }
    }

    private static int LevelCount(DataCache cache, string dsId, string var) =>
        HasAxis(cache, dsId, var, StandardDim.Level)
            ? (int)cache.ShapeOf(dsId, var)[Array.IndexOf(cache.AxesOf(dsId, var), StandardDim.Level)]
            : 1;

    private static float[] Extract(DataCache cache, string dsId, string var,
        int time, int lead, int level, int member, int h, int w)
    {
        var axes = cache.AxesOf(dsId, var);
        var q = new Dictionary<StandardDim, int>();
        foreach (var a in axes)
        {
            q[a] = a switch
            {
                StandardDim.Time => time,
                StandardDim.PredictionTimedelta => lead,
                StandardDim.Level => level,
                StandardDim.Ensemble => member,
                _ => 0,
            };
        }
        var grid = new float[h * w];
        for (int la = 0; la < h; la++)
        {
            q[StandardDim.Latitude] = la;
            for (int lo = 0; lo < w; lo++)
            {
                q[StandardDim.Longitude] = lo;
                grid[la * w + lo] = cache.GetValue(dsId, var, q);
            }
        }
        return grid;
    }

    private static string Escape(string s) =>
        Uri.EscapeDataString(s).Replace("%", "_");

    private static string Unescape(string s) =>
        Uri.UnescapeDataString(s.Replace("_", "%"));

    private string FileName(Key k) =>
        $"{k.Ds}__{Escape(k.Var)}__L{k.Level}_ld{k.Lead}_t{k.Time}_{k.Metric}_m{k.Member}.bin";

    private static Key? ParseFileName(string name)
    {
        if (!name.EndsWith(".bin", StringComparison.Ordinal)) return null;
        string stem = name[..^4];
        string[] parts = stem.Split("__");
        if (parts.Length != 3) return null;
        string[] tail = parts[2].Split('_');
        if (tail.Length != 5) return null;
        if (!tail[0].StartsWith("L") || !tail[1].StartsWith("ld") ||
            !tail[2].StartsWith("t") || !tail[4].StartsWith("m")) return null;
        if (!int.TryParse(tail[0][1..], out int level) ||
            !int.TryParse(tail[1][2..], out int lead) ||
            !int.TryParse(tail[2][1..], out int time) ||
            !Enum.TryParse(tail[3], out DerivedKind metric) ||
            !int.TryParse(tail[4][1..], out int member)) return null;
        return new Key(parts[0], Unescape(parts[1]), level, lead, time, metric, member);
    }

    /// <summary>Writes every cached grid to CacheDir. Returns files written.</summary>
    public int SaveCache()
    {
        if (CacheDir is null) return 0;
        LastCacheError = null;
        try
        {
            Directory.CreateDirectory(CacheDir);
            int n = 0;
            foreach (var (k, grid) in _grids)
            {
                // Layout: magic + cell count + float32 cells. H/W are recovered
                // from the dataset coordinates on load (shapes are stable).
                using var fs = File.Create(Path.Combine(CacheDir, FileName(k)));
                using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true);
                bw.Write(Encoding.ASCII.GetBytes(Magic));
                bw.Write(grid.Length);
                foreach (float v in grid) bw.Write(v);
                n++;
            }
            return n;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            LastCacheError = e.Message;
            return 0;
        }
    }

    /// <summary>
    /// Loads grids saved by <see cref="SaveCache"/>. Widths are resolved from
    /// the currently loaded datasets (same names/shapes required).
    /// Returns grids loaded.
    /// </summary>
    public int LoadCache(AppState state)
    {
        if (CacheDir is null || !Directory.Exists(CacheDir)) return 0;
        var widths = new Dictionary<string, int>();
        foreach (var ds in state.Registry.Datasets)
            widths[ds.Id] = ds.Longitudes.Length;
        int n = 0;
        foreach (string path in Directory.GetFiles(CacheDir, "*.bin"))
        {
            var key = ParseFileName(Path.GetFileName(path));
            if (key is null) continue;
            try
            {
                using var fs = File.OpenRead(path);
                using var br = new BinaryReader(fs, Encoding.ASCII);
                byte[] magic = br.ReadBytes(4);
                if (Encoding.ASCII.GetString(magic) != Magic) continue;
                int count = br.ReadInt32();
                if (count < 0 || (long)count * 4 != fs.Length - 8) continue;
                var grid = new float[count];
                for (int i = 0; i < count; i++) grid[i] = br.ReadSingle();
                if (!widths.TryGetValue(key.Ds, out int w) || w <= 0 || count % w != 0)
                    continue;
                _grids[key] = grid;
                n++;
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException)
            {
                continue;
            }
        }
        return n;
    }
}
