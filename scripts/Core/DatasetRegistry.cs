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
            if (!IsDataVariable(a)) continue; // coordinates are not candidates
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

    /// <summary>Synchronous import: <see cref="Build"/> then <see cref="Add"/>.</summary>
    public WeatherDataset Import(IZarrReader reader, string path, ImportOptions options) =>
        Add(Build(reader, path, options));

    /// <summary>
    /// Reads the store and builds a dataset without registering it. Safe on a
    /// worker thread (A-15): it only reads the dataset list for the GT
    /// overlap pre-check; <see cref="Add"/> checks again on the main thread.
    /// </summary>
    public WeatherDataset Build(IZarrReader reader, string path, ImportOptions options)
    {
        var schema = reader.Open(path);
        var byName = schema.Arrays.ToDictionary(a => a.Name);

        // Coordinates are found by role, so init_time / valid_time /
        // forecast_reference_time stores import like WB2's plain `time`.
        var timeCoord = DimNames.FindCoord(schema, StandardDim.Time);
        double[] time = ReadCoord(reader, timeCoord);
        // Stores count time from different epochs ("hours since 1959-01-01"
        // vs "hours since 2019-12-15"): convert to one axis so frames, Load
        // ranges and GT matching compare the same instants.
        string rawUnits = timeCoord?.Attr("units") is { Length: > 0 } u ? u : schema.TimeUnits ?? string.Empty;
        string timeUnit = rawUnits;
        if (TimeUtils.TryToCanonicalHours(time, rawUnits, out var hours))
        {
            time = hours;
            timeUnit = TimeUtils.CanonicalUnits;
        }
        double[] lat = ReadCoord(reader, DimNames.FindCoord(schema, StandardDim.Latitude));
        double[] lon = ReadCoord(reader, DimNames.FindCoord(schema, StandardDim.Longitude));

        var leadCoord = DimNames.FindCoord(schema, StandardDim.PredictionTimedelta);
        bool isForecast = IsForecastSchema(schema);

        double leadScale = TimeUtils.LeadHoursPerUnit(leadCoord?.Attr("units"));
        long[] leads = isForecast
            ? ReadCoord(reader, leadCoord).Select(v => (long)Math.Round(v * leadScale)).ToArray()
            : Array.Empty<long>();
        double[] levels = ReadCoord(reader, DimNames.FindCoord(schema, StandardDim.Level));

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
            TimeUnit = timeUnit,
            Variables = schema.Arrays
                .Where(IsDataVariable)
                .Select(a => new VariableInfo(a.Name, a.Dtype, a.Shape, a.DimNames))
                .ToList(),
        };

        if (kind == DatasetKind.GroundTruth)
            RejectOverlappingGroundTruth(dataset);
        return dataset;
    }

    /// <summary>Registers a built dataset (main thread). Re-applies the GT overlap rule.</summary>
    public WeatherDataset Add(WeatherDataset dataset)
    {
        if (dataset.Kind == DatasetKind.GroundTruth)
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

    /// <summary>SPEC: a store with a prediction_timedelta (lead) axis is a forecast.</summary>
    public static bool IsForecastSchema(ZarrStoreSchema schema) =>
        DimNames.FindCoord(schema, StandardDim.PredictionTimedelta) is not null ||
        schema.Arrays.Any(a => IsDataVariable(a) &&
            a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.PredictionTimedelta));

    /// <summary>
    /// A data variable is a gridded field: rank >= 2 with both latitude and
    /// longitude axes. 2-D coordinates such as `valid_time(time,
    /// prediction_timedelta)` are not variables.
    /// </summary>
    public static bool IsDataVariable(ZarrArraySchema a) =>
        a.Shape.Length >= 2 &&
        a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Latitude) &&
        a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Longitude);

    private static double[] ReadCoord(IZarrReader reader, ZarrArraySchema? coord)
    {
        if (coord is null) return Array.Empty<double>();
        long len = coord.Shape[0];
        var dst = new double[len];
        reader.ReadF64(coord.Name, new long[] { 0 }, new long[] { len }, dst);
        return dst;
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
