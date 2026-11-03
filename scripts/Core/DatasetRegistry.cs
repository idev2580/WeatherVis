using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>Thrown when an import violates SPEC rules (e.g. overlapping GT coverage).</summary>
public sealed class ImportRejectedException(string message) : Exception(message);

/// <summary>Caller-supplied answers for the import dialog.</summary>
public sealed record ImportOptions(TimeConvention Convention, string? EnsembleDim = null);

/// <summary>
/// Builds <see cref="WeatherDataset"/> from a zarr store and owns the
/// multi-dataset rules (SPEC: at most one GT per time range).
/// Pure C# (no Godot dependency) so it is unit-testable.
/// </summary>
public sealed class DatasetRegistry
{
    private static readonly string[] PreferredEnsembleDims = { "number", "realization", "member" };

    private readonly List<WeatherDataset> _datasets = new();

    public IReadOnlyList<WeatherDataset> Datasets => _datasets;
    public IEnumerable<WeatherDataset> GroundTruths =>
        _datasets.Where(d => d.Kind == DatasetKind.GroundTruth);

    /// <summary>
    /// Candidate ensemble member dims: dims of data variables that are NOT
    /// reserved (time/lat/lon/prediction_timedelta/level aliases).
    /// </summary>
    public static IReadOnlyList<string> FindEnsembleCandidates(ZarrStoreSchema schema)
    {
        var found = new List<string>();
        foreach (var a in schema.Arrays)
        {
            if (a.Shape.Length < 2) continue; // coordinates are not candidates
            foreach (var dim in a.DimNames)
            {
                if (!DimNames.IsReserved(dim) && !found.Contains(dim))
                    found.Add(dim);
            }
        }
        return found;
    }

    /// <summary>Auto-suggestion when the dialog opens (SPEC: prefer number/realization/member).</summary>
    public static string? SuggestEnsembleDim(IEnumerable<string> candidates)
    {
        var list = candidates.ToList();
        foreach (var pref in PreferredEnsembleDims)
        {
            var hit = list.FirstOrDefault(c =>
                string.Equals(c, pref, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return list.Count > 0 ? list[0] : null;
    }

    public WeatherDataset Import(IZarrReader reader, string path, ImportOptions options)
    {
        var schema = reader.Open(path);
        var byName = schema.Arrays.ToDictionary(a => a.Name);

        double[] time = ReadCoord1D(reader, byName, "time");
        double[] lat = ReadCoord1D(reader, byName, "latitude", "lat");
        double[] lon = ReadCoord1D(reader, byName, "longitude", "lon");

        bool isForecast = byName.ContainsKey("prediction_timedelta") ||
            schema.Arrays.Any(a => a.Shape.Length >= 2 &&
                a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.PredictionTimedelta));

        long[] leads = isForecast ? ReadCoord1DInt(reader, byName, "prediction_timedelta") : Array.Empty<long>();
        double[] levels = ReadCoord1D(reader, byName, "level", "pressure_level");

        DatasetKind kind;
        string? ensembleDim = null;
        long[] members = Array.Empty<long>();
        if (!isForecast)
        {
            kind = DatasetKind.GroundTruth;
        }
        else
        {
            var candidates = FindEnsembleCandidates(schema);
            if (candidates.Count == 0)
            {
                kind = DatasetKind.DeterministicForecast;
            }
            else
            {
                kind = DatasetKind.EnsembleForecast;
                ensembleDim = !string.IsNullOrEmpty(options.EnsembleDim)
                    ? options.EnsembleDim
                    : throw new ImportRejectedException(
                        $"Ensemble member dim required. Candidates: {string.Join(", ", candidates)}.");
                if (!candidates.Contains(ensembleDim))
                    throw new ImportRejectedException($"'{ensembleDim}' is not an ensemble candidate.");
                members = ReadCoord1DInt(reader, byName, ensembleDim);
            }
        }

        double[] validTimes = isForecast && options.Convention == TimeConvention.InitTime
            ? ExpandInitTimes(time, leads)
            : time.ToArray();
        Array.Sort(validTimes);

        var dataset = new WeatherDataset
        {
            Name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Path = path,
            Kind = kind,
            Convention = options.Convention,
            ValidTimes = validTimes,
            InitTimes = time.ToArray(),
            Latitudes = lat,
            Longitudes = lon,
            Levels = levels,
            LeadHours = leads,
            MemberIds = members,
            EnsembleDim = ensembleDim,
            TimeUnit = schema.TimeUnits ?? string.Empty,
            Variables = schema.Arrays
                .Where(a => a.Shape.Length >= 2)
                .Select(a => new VariableInfo(a.Name, a.Dtype, a.Shape, a.DimNames))
                .ToList(),
        };

        if (kind == DatasetKind.GroundTruth)
            RejectOverlappingGroundTruth(dataset);

        _datasets.Add(dataset);
        return dataset;
    }

    public bool Remove(string id) =>
        _datasets.RemoveAll(d => d.Id == id) > 0;

    private void RejectOverlappingGroundTruth(WeatherDataset candidate)
    {
        foreach (var gt in GroundTruths)
        {
            if (RangesOverlap(gt.ValidStart, gt.ValidEnd, candidate.ValidStart, candidate.ValidEnd))
                throw new ImportRejectedException(
                    $"GroundTruth time range [{candidate.ValidStart}, {candidate.ValidEnd}] " +
                    $"overlaps existing '{gt.Name}' [{gt.ValidStart}, {gt.ValidEnd}].");
        }
    }

    private static bool RangesOverlap(double a0, double a1, double b0, double b1) =>
        a0 <= b1 && b0 <= a1;

    private static double[] ExpandInitTimes(double[] initTimes, long[] leads)
    {
        if (initTimes.Length == 0) return Array.Empty<double>();
        if (leads.Length == 0) return initTimes.ToArray();
        var set = new SortedSet<double>();
        foreach (double t in initTimes)
            foreach (long l in leads)
                set.Add(t + l);
        return set.ToArray();
    }

    private static double[] ReadCoord1D(IZarrReader reader,
        Dictionary<string, ZarrArraySchema> byName, params string[] names)
    {
        foreach (var n in names)
        {
            if (!byName.TryGetValue(n, out var a)) continue;
            if (a.Shape.Length != 1) continue;
            long len = a.Shape[0];
            var dst = new double[len];
            reader.ReadF64(a.Name, new long[] { 0 }, new long[] { len }, dst);
            return dst;
        }
        return Array.Empty<double>();
    }

    private static long[] ReadCoord1DInt(IZarrReader reader,
        Dictionary<string, ZarrArraySchema> byName, params string[] names)
    {
        double[] raw = ReadCoord1D(reader, byName, names);
        return raw.Select(v => (long)v).ToArray();
    }
}
