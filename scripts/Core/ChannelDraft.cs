using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// A cell's selection while the user is still choosing (A-17). Every field
/// is null until the user picks it, so nothing is shown or read before the
/// user has chosen. A field is filled automatically only when it has exactly
/// one possible value (NoLevel for a surface variable, raw for GT), because
/// then no choice exists.
///
/// UI order: dataset → variable → level → derived → member (A-22).
/// Changing an upstream field keeps the downstream picks that are still
/// valid (same variable name, same level value, same derived kind, same
/// member) and drops the others.
/// </summary>
public sealed record ChannelDraft(
    string? DatasetId = null,
    string? VarName = null,
    int? LevelIndex = null,
    DerivedKind? Derived = null,
    int? MemberIndex = null)
{
    public static ChannelDraft Empty { get; } = new();

    /// <summary>Draft that mirrors a complete selection (or empty for null).</summary>
    public static ChannelDraft From(ChannelSelection? sel) =>
        sel is null
            ? Empty
            : new ChannelDraft(sel.DatasetId, sel.VarName, sel.LevelIndex, sel.Derived,
                sel.MemberIndex == ChannelSelection.NoMember ? null : sel.MemberIndex);

    public ChannelDraft WithDataset(AppState state, string datasetId)
    {
        if (datasetId == DatasetId) return Normalize(state);
        // Carry the level across datasets by value, not by list position.
        string? levelLabel = LevelLabel(state);
        var next = this with { DatasetId = datasetId, LevelIndex = null };
        if (levelLabel is not null && next.VarName is not null &&
            ChannelOptions.BuildVarItems(state, datasetId).Contains(next.VarName))
        {
            var match = ChannelOptions.BuildLevelItems(state, datasetId, next.VarName)
                .FirstOrDefault(l => l.Label == levelLabel);
            if (match is not null) next = next with { LevelIndex = match.Index };
        }
        return next.Normalize(state);
    }

    public ChannelDraft WithVar(AppState state, string varName)
    {
        if (varName == VarName) return Normalize(state);
        string? levelLabel = LevelLabel(state);
        var next = this with { VarName = varName, LevelIndex = null };
        if (levelLabel is not null && DatasetId is not null)
        {
            var match = ChannelOptions.BuildLevelItems(state, DatasetId, varName)
                .FirstOrDefault(l => l.Label == levelLabel);
            if (match is not null) next = next with { LevelIndex = match.Index };
        }
        return next.Normalize(state);
    }

    public ChannelDraft WithLevel(AppState state, int levelIndex) =>
        (this with { LevelIndex = levelIndex }).Normalize(state);

    public ChannelDraft WithDerived(AppState state, DerivedKind kind) =>
        (this with { Derived = kind }).Normalize(state);

    public ChannelDraft WithMember(AppState state, int memberIndex) =>
        (this with { MemberIndex = memberIndex }).Normalize(state);

    /// <summary>True when the derived kind in this draft needs a member pick.</summary>
    public bool NeedsMember(AppState state) =>
        DatasetId is not null && Derived is DerivedKind kind &&
        ChannelOptions.RequiresMember(state, DatasetId, kind);

    /// <summary>
    /// Drops fields that are no longer offered (in UI order) and fills fields
    /// that have exactly one option.
    /// </summary>
    public ChannelDraft Normalize(AppState state)
    {
        var d = this;
        if (d.DatasetId is not null &&
            !ChannelOptions.BuildDatasetItems(state).Any(i => i.Id == d.DatasetId))
            return Empty;
        if (d.DatasetId is null) return Empty;

        if (d.VarName is not null &&
            !ChannelOptions.BuildVarItems(state, d.DatasetId).Contains(d.VarName))
            d = d with { VarName = null };
        if (d.VarName is null)
            d = d with { LevelIndex = null };
        else
        {
            var levels = ChannelOptions.BuildLevelItems(state, d.DatasetId, d.VarName);
            if (d.LevelIndex is int li && !levels.Any(l => l.Index == li))
                d = d with { LevelIndex = null };
            if (d.LevelIndex is null && levels.Count == 1)
                d = d with { LevelIndex = levels[0].Index };
        }

        var derived = ChannelOptions.BuildDerivedItems(state, d.DatasetId);
        if (d.Derived is DerivedKind k && !derived.Any(x => x.Kind == k))
            d = d with { Derived = null };
        if (d.Derived is null && derived.Count == 1)
            d = d with { Derived = derived[0].Kind };

        if (!d.NeedsMember(state))
            d = d with { MemberIndex = null };
        else
        {
            var members = ChannelOptions.BuildMemberItems(state, d.DatasetId);
            if (d.MemberIndex is int mi && !members.Any(m => m.Index == mi))
                d = d with { MemberIndex = null };
            if (d.MemberIndex is null && members.Count == 1)
                d = d with { MemberIndex = members[0].Index };
        }
        return d;
    }

    /// <summary>The complete, valid selection, or null while anything is unpicked.</summary>
    public ChannelSelection? Build(AppState state)
    {
        var d = Normalize(state);
        if (d.DatasetId is null || d.VarName is null || d.LevelIndex is null || d.Derived is null)
            return null;
        if (d.NeedsMember(state) && d.MemberIndex is null) return null;
        var sel = new ChannelSelection(d.DatasetId, d.LevelIndex.Value, d.VarName,
            d.Derived.Value, d.MemberIndex ?? ChannelSelection.NoMember);
        return ChannelOptions.Validate(state, sel).Ok ? sel : null;
    }

    private string? LevelLabel(AppState state)
    {
        if (DatasetId is null || VarName is null || LevelIndex is not int li) return null;
        return ChannelOptions.BuildLevelItems(state, DatasetId, VarName)
            .FirstOrDefault(l => l.Index == li)?.Label;
    }
}
