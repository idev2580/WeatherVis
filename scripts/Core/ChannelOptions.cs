using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>One level dropdown entry. Value is null for NoLevel.</summary>
public sealed record LevelItem(int Index, string Label, double? Value);

/// <summary>One derived-kind dropdown entry (A-22: kind only, member is separate).</summary>
public sealed record DerivedItem(DerivedKind Kind, string Label);

/// <summary>One ensemble-member dropdown entry. Index is a position in MemberIds.</summary>
public sealed record MemberItem(int Index, string Label);

/// <summary>
/// Pure-C# option builders + validation for the per-cell dropdowns
/// (dataset / level / variable / derived). Stateless w.r.t. cells:
/// every method takes an explicit dataset id, so each visualization cell
/// builds its own lists. The Godot panel renders these; the regression
/// harness tests them directly.
/// </summary>
public static class ChannelOptions
{
    public static IReadOnlyList<WeatherDataset> ForecastDatasets(AppState state) =>
        state.Registry.Datasets.Where(d => d.IsForecast).ToList();

    public static bool HasGroundTruth(AppState state) =>
        state.Registry.GroundTruths.Any();

    /// <summary>Dataset dropdown: single "GT" entry plus one per forecast.</summary>
    public static IReadOnlyList<(string Id, string Label)> BuildDatasetItems(AppState state)
    {
        var items = new List<(string, string)>();
        if (HasGroundTruth(state))
            items.Add((ChannelSelection.GroundTruthId, "GT"));
        foreach (var ds in ForecastDatasets(state))
            items.Add((ds.Id, ds.Name));
        return items;
    }

    private static bool VarHasLevel(VariableInfo v) =>
        v.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Level);

    /// <summary>Level dropdown for a dataset id ("GT" = union over GT datasets).</summary>
    public static IReadOnlyList<LevelItem> BuildLevelItems(AppState state, string datasetId, string? varName = null)
    {
        if (datasetId == ChannelSelection.GroundTruthId)
        {
            var union = new SortedSet<double>();
            foreach (var gt in state.Registry.GroundTruths)
                if (gt.Variables.Any(v => (varName is null || v.Name == varName) && VarHasLevel(v)))
                    foreach (double l in gt.Levels)
                        union.Add(l);
            if (union.Count == 0)
                return new[] { new LevelItem(ChannelSelection.NoLevel, "NoLevel", null) };
            return union.Select((l, i) =>
                new LevelItem(i, l.ToString("g"), l)).ToList();
        }

        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        if (ds is null || !ds.Variables.Any(v => (varName is null || v.Name == varName) && VarHasLevel(v)))
            return new[] { new LevelItem(ChannelSelection.NoLevel, "NoLevel", null) };
        return ds.Levels.Select((l, i) =>
            new LevelItem(i, l.ToString("g"), l)).ToList();
    }

    /// <summary>Variable dropdown for a dataset id ("GT" = union over GT datasets).</summary>
    public static IReadOnlyList<string> BuildVarItems(AppState state, string datasetId)
    {
        if (datasetId == ChannelSelection.GroundTruthId)
        {
            var seen = new List<string>();
            foreach (var gt in state.Registry.GroundTruths)
                foreach (var v in gt.Variables)
                    if (!seen.Contains(v.Name))
                        seen.Add(v.Name);
            return seen;
        }

        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        return ds is null
            ? Array.Empty<string>()
            : ds.Variables.Select(v => v.Name).ToList();
    }

    /// <summary>
    /// Derived-kind dropdown for a dataset id (A-22). Members are not listed
    /// here; see <see cref="BuildMemberItems"/> and <see cref="RequiresMember"/>.
    /// </summary>
    public static IReadOnlyList<DerivedItem> BuildDerivedItems(AppState state, string datasetId)
    {
        if (datasetId == ChannelSelection.GroundTruthId)
            return HasGroundTruth(state)
                ? new[] { new DerivedItem(DerivedKind.Raw, Label(DerivedKind.Raw)) }
                : Array.Empty<DerivedItem>();

        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        if (ds is null || !ds.IsForecast)
            return Array.Empty<DerivedItem>();

        var kinds = ds.Kind == DatasetKind.EnsembleForecast
            ? new[] { DerivedKind.Raw, DerivedKind.SquaredError, DerivedKind.Mean,
                      DerivedKind.Variance, DerivedKind.CRPS }
            : new[] { DerivedKind.Raw, DerivedKind.SquaredError };
        return kinds.Select(k => new DerivedItem(k, Label(k))).ToList();
    }

    /// <summary>Ensemble member dropdown (empty for GT and deterministic datasets).</summary>
    public static IReadOnlyList<MemberItem> BuildMemberItems(AppState state, string datasetId)
    {
        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        if (ds is null || ds.Kind != DatasetKind.EnsembleForecast)
            return Array.Empty<MemberItem>();
        return ds.MemberIds.Select((id, i) => new MemberItem(i, $"member {id}")).ToList();
    }

    /// <summary>True when the derived kind needs a member (ensemble raw / squared_error only).</summary>
    public static bool RequiresMember(AppState state, string datasetId, DerivedKind kind)
    {
        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        return ds is { Kind: DatasetKind.EnsembleForecast } &&
            kind is DerivedKind.Raw or DerivedKind.SquaredError;
    }

    /// <summary>Dropdown/label text for a derived kind.</summary>
    public static string Label(DerivedKind kind) => kind switch
    {
        DerivedKind.Raw => "raw",
        DerivedKind.SquaredError => "squared_error",
        DerivedKind.Mean => "mean",
        DerivedKind.Variance => "variance",
        DerivedKind.CRPS => "crps",
        _ => kind.ToString(),
    };

    /// <summary>
    /// The selection's level value as text ("850", "NoLevel", or "?" when
    /// unknown). The same physical level gives the same text in every dataset
    /// (A-34 groups color scales by it).
    /// </summary>
    public static string LevelLabel(AppState state, ChannelSelection sel)
    {
        if (sel.LevelIndex == ChannelSelection.NoLevel) return "NoLevel";
        if (sel.IsGroundTruth)
            return BuildLevelItems(state, sel.DatasetId, sel.VarName)
                .FirstOrDefault(l => l.Index == sel.LevelIndex)?.Label ?? "?";
        var d = state.Registry.Datasets.FirstOrDefault(x => x.Id == sel.DatasetId);
        return d is not null && sel.LevelIndex >= 0 && sel.LevelIndex < d.Levels.Length
            ? d.Levels[sel.LevelIndex].ToString("g") : "?";
    }

    /// <summary>
    /// One-line channel label for the visualization cell header (A-8):
    /// "dataset · variable @ level · derived", e.g.
    /// "GT · 2m_temperature @ NoLevel · raw" or
    /// "mini_ensemble · temperature @ 1000 · raw(member 1)".
    /// </summary>
    public static string Describe(AppState state, ChannelSelection sel)
    {
        string ds = sel.IsGroundTruth ? "GT"
            : state.Registry.Datasets.FirstOrDefault(x => x.Id == sel.DatasetId)?.Name ?? "?";
        string level = LevelLabel(state, sel);
        string derived = (sel.Derived, sel.MemberIndex) switch
        {
            (DerivedKind.Raw, >= 0) => $"raw(member {MemberId(state, sel)})",
            (DerivedKind.SquaredError, >= 0) => $"squared_error(member {MemberId(state, sel)})",
            (DerivedKind.Raw, _) => "raw",
            (DerivedKind.SquaredError, _) => "squared_error",
            (DerivedKind.Mean, _) => "mean",
            (DerivedKind.Variance, _) => "variance",
            (DerivedKind.CRPS, _) => "crps",
            _ => sel.Derived.ToString(),
        };
        return $"{ds} · {sel.VarName} @ {level} · {derived}";
    }

    private static string MemberId(AppState state, ChannelSelection sel)
    {
        var d = state.Registry.Datasets.FirstOrDefault(x => x.Id == sel.DatasetId);
        return d is not null && sel.MemberIndex >= 0 && sel.MemberIndex < d.MemberIds.Length
            ? d.MemberIds[sel.MemberIndex].ToString()
            : "?";
    }

    /// <summary>SPEC selection rules (incl. "member required" for ensemble raw/sqerr).</summary>
    public static (bool Ok, string Error) Validate(AppState state, ChannelSelection sel)
    {
        if (sel.IsGroundTruth)
        {
            var gts = state.Registry.GroundTruths.ToList();
            if (gts.Count == 0) return (false, "No ground-truth dataset imported.");
            if (!BuildVarItems(state, sel.DatasetId).Contains(sel.VarName))
                return (false, $"GT has no variable '{sel.VarName}'.");
            if (sel.Derived != DerivedKind.Raw)
                return (false, "GT offers raw only.");
            if (sel.MemberIndex != ChannelSelection.NoMember)
                return (false, "GT has no members.");
            return ValidateGtLevel(gts, sel);
        }

        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == sel.DatasetId);
        if (ds is null) return (false, "Unknown dataset.");
        if (ds.HasVariable(sel.VarName))
        {
            var v = ds.Variables.First(x => x.Name == sel.VarName);
            bool leveled = VarHasLevel(v);
            if (sel.LevelIndex == ChannelSelection.NoLevel)
            {
                if (leveled) return (false, $"'{sel.VarName}' requires a level.");
            }
            else if (!leveled || sel.LevelIndex < 0 || sel.LevelIndex >= ds.Levels.Length)
                return (false, "Bad level index.");
        }
        else return (false, $"Dataset has no variable '{sel.VarName}'.");

        if (ds.Kind == DatasetKind.EnsembleForecast)
        {
            bool needsMember = sel.Derived is DerivedKind.Raw or DerivedKind.SquaredError;
            if (needsMember)
            {
                if (sel.MemberIndex < 0 || sel.MemberIndex >= ds.MemberIds.Length)
                    return (false, "Ensemble member required.");
            }
            else if (sel.Derived is DerivedKind.Mean or DerivedKind.Variance or DerivedKind.CRPS)
            {
                if (sel.MemberIndex != ChannelSelection.NoMember)
                    return (false, "Aggregates take no member.");
            }
            else return (false, "Bad derived kind.");
        }
        else
        {
            if (sel.Derived is not (DerivedKind.Raw or DerivedKind.SquaredError))
                return (false, "Deterministic offers raw and squared_error only.");
            if (sel.MemberIndex != ChannelSelection.NoMember)
                return (false, "Deterministic has no members.");
        }
        return (true, string.Empty);
    }

    private static (bool Ok, string Error) ValidateGtLevel(
        IReadOnlyList<WeatherDataset> gts, ChannelSelection sel)
    {
        var union = new SortedSet<double>();
        foreach (var gt in gts)
            if (gt.Variables.Any(v => v.Name == sel.VarName && VarHasLevel(v)))
                foreach (double l in gt.Levels)
                    union.Add(l);
        var list = union.ToList();
        if (list.Count == 0)
            return sel.LevelIndex == ChannelSelection.NoLevel
                ? (true, string.Empty)
                : (false, $"'{sel.VarName}' has no level.");
        if (sel.LevelIndex < 0 || sel.LevelIndex >= list.Count)
            return (false, "Bad level index.");
        return (true, string.Empty);
    }
}
