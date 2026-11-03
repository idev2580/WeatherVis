namespace WeatherVisGodot.Core;

/// <summary>
/// The single shared channel rule: every split cell shows this channel.
/// DatasetId is <see cref="GroundTruthId"/> for the single combined GT
/// entry (SPEC: GT datasets are selected as one "GT", not individually).
/// LevelIndex is a position in the level list (-1 = NoLevel);
/// MemberIndex is a position in MemberIds (-1 = none/aggregate).
/// Held by <see cref="AppState.Selection"/>.
/// </summary>
public sealed record ChannelSelection(
    string DatasetId,
    int LevelIndex,
    string VarName,
    DerivedKind Derived,
    int MemberIndex)
{
    public const string GroundTruthId = "GT";
    public const int NoLevel = -1;
    public const int NoMember = -1;

    public bool IsGroundTruth => DatasetId == GroundTruthId;
}
