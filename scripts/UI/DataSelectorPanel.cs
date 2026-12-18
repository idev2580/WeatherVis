using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Left-panel data selector (SPEC DataSelectorPanel): one selector block per
/// split cell (block count always equals the split rows × cols). Each block
/// holds the dataset / variable / level / derived / member dropdowns for that
/// cell's channel. GT datasets appear as one "GT" entry.
///
/// Nothing is selected automatically (A-17): every dropdown starts on a
/// "— select —" placeholder, and a cell gets a channel only once the user
/// has picked every field. Fields with exactly one option (NoLevel, GT raw)
/// fill themselves because there is no choice to make. The partial picks
/// live in a per-cell <see cref="ChannelDraft"/> held here; the complete
/// selection goes to <see cref="AppState"/>, which stays the single owner of
/// what each cell shows. Derived and Member are separate (A-22): Member is
/// shown for ensemble datasets and enabled only for raw / squared_error.
///
/// Clicking a block selects its cell; the selected block is highlighted,
/// mirroring the cell border highlight through <see cref="AppState.SelectedCell"/>.
/// Activated after a load (SPEC: selector enabled post-load).
/// </summary>
public partial class DataSelectorPanel : VBoxContainer
{
    private const string Placeholder = "— select —";

    /// <summary>Widgets of one per-cell selector block.</summary>
    private sealed class CellRow
    {
        public int Cell;
        public PanelContainer Root = null!;
        public Button Header = null!;
        public OptionButton Dataset = null!;
        public OptionButton Var = null!;
        public OptionButton Level = null!;
        public OptionButton Derived = null!;
        public HBoxContainer MemberRow = null!;
        public OptionButton Member = null!;
    }

    private static readonly StyleBoxFlat HighlightStyle = new()
    {
        BgColor = new Color(0.16f, 0.20f, 0.28f),
        BorderColor = new Color(0.35f, 0.65f, 1.0f),
        BorderWidthLeft = 2,
        BorderWidthRight = 2,
        BorderWidthTop = 2,
        BorderWidthBottom = 2,
        CornerRadiusTopLeft = 4,
        CornerRadiusTopRight = 4,
        CornerRadiusBottomLeft = 4,
        CornerRadiusBottomRight = 4,
    };

    private static readonly PackedScene RowScene =
        GD.Load<PackedScene>("res://scenes/DataSelectorRow.tscn");

    private AppState? _appState;
    private bool _rebuilding;
    private bool _refreshQueued;

    private VBoxContainer _cellList = null!;
    private Label _statusLabel = null!;
    private CheckBox _unifyCheck = null!;
    private CheckBox _unifyDerivedCheck = null!;
    private readonly List<CellRow> _rows = new();
    private readonly List<ChannelDraft> _drafts = new();

    public override void _Ready()
    {
        _cellList = GetNode<VBoxContainer>("CellList");
        _statusLabel = GetNode<Label>("StatusLabel");
        // A-33/A-34: panel-wide switches; cells of the same variable + level share a
        // color scale (raw/mean together; each derived kind on its own).
        _unifyCheck = GetNode<CheckBox>("UnifyColorCheck");
        _unifyCheck.Toggled += on => _appState?.SetUnifyColorScale(on);
        _unifyDerivedCheck = GetNode<CheckBox>("UnifyDerivedColorCheck");
        _unifyDerivedCheck.Toggled += on => _appState?.SetUnifyDerivedColorScale(on);
        SyncUnifyCheck();
        RefreshAll();
    }

    /// <summary>Shares one <see cref="AppState"/>.</summary>
    public void Bind(AppState state)
    {
        if (_appState is not null)
        {
            _appState.DatasetsChanged -= OnListsChanged;
            _appState.LoadChanged -= OnListsChanged;
            _appState.CellSelectionsChanged -= OnListsChanged;
            _appState.SplitChanged -= OnListsChanged;
            _appState.SelectedCellChanged -= OnSelectedCellChanged;
            _appState.UnifyColorScaleChanged -= OnUnifyChanged;
        }
        _appState = state;
        _appState.UnifyColorScaleChanged += OnUnifyChanged;
        SyncUnifyCheck();
        _appState.DatasetsChanged += OnListsChanged;
        _appState.LoadChanged += OnListsChanged;
        _appState.CellSelectionsChanged += OnListsChanged;
        _appState.SplitChanged += OnListsChanged;
        _appState.SelectedCellChanged += OnSelectedCellChanged;
        RefreshAll();
    }

    /// <summary>Current draft of a cell (tests and smoke checks read this).</summary>
    public ChannelDraft DraftOf(int cell) =>
        cell >= 0 && cell < _drafts.Count ? _drafts[cell] : ChannelDraft.Empty;

    private void OnListsChanged(object? sender, EventArgs e)
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Callable.From(() => { _refreshQueued = false; RefreshAll(); }).CallDeferred();
    }

    private void OnUnifyChanged(object? sender, EventArgs e) => SyncUnifyCheck();

    private void SyncUnifyCheck()
    {
        if (_unifyCheck is null || _unifyDerivedCheck is null || _appState is null) return;
        _unifyCheck.SetPressedNoSignal(_appState.UnifyColorScale);
        _unifyDerivedCheck.SetPressedNoSignal(_appState.UnifyDerivedColorScale);
    }

    private void OnSelectedCellChanged(object? sender, EventArgs e)
    {
        if (_appState is null) return;
        for (int i = 0; i < _rows.Count; i++)
            ApplyHighlight(_rows[i], i == _appState.SelectedCell);
    }

    /// <summary>Rebuilds one selector block per split cell from drafts + state.</summary>
    public void RefreshAll()
    {
        if (_cellList is null) return; // _Ready has not run yet.
        foreach (var row in _rows)
        {
            _cellList.RemoveChild(row.Root);
            row.Root.QueueFree();
        }
        _rows.Clear();

        var state = _appState;
        if (state is null || state.Playback.FrameCount == 0)
        {
            _drafts.Clear();
            _statusLabel.Text = "Load data first.";
            return;
        }

        SyncDrafts(state);
        _rebuilding = true;
        try
        {
            for (int cell = 0; cell < state.CellCount; cell++)
                _rows.Add(BuildRow(state, cell));
        }
        finally
        {
            _rebuilding = false;
        }
        int empty = state.CellSelections.Count(s => s is null);
        _statusLabel.Text = empty == 0
            ? "All cells have a channel."
            : $"Pick a channel for each cell ({empty} empty).";
    }

    /// <summary>
    /// Keeps one draft per cell. A cell whose state selection differs from
    /// its draft (set elsewhere, or cleared because a dataset went away)
    /// takes the state's value; an empty cell keeps the user's partial picks.
    /// </summary>
    private void SyncDrafts(AppState state)
    {
        while (_drafts.Count > state.CellCount) _drafts.RemoveAt(_drafts.Count - 1);
        while (_drafts.Count < state.CellCount) _drafts.Add(ChannelDraft.Empty);
        for (int i = 0; i < _drafts.Count; i++)
        {
            var sel = state.CellSelections[i];
            var draft = _drafts[i].Normalize(state);
            if (sel is not null && draft.Build(state) != sel)
                draft = ChannelDraft.From(sel).Normalize(state);
            else if (sel is null && draft.Build(state) is not null)
                draft = ChannelDraft.Empty; // cleared in state: show it cleared.
            _drafts[i] = draft;
        }
    }

    private CellRow BuildRow(AppState state, int cell)
    {
        var row = new CellRow { Cell = cell };

        row.Root = RowScene.Instantiate<PanelContainer>();
        ApplyHighlight(row, cell == state.SelectedCell);

        row.Header = row.Root.GetNode<Button>("Box/Header");
        row.Header.Text = $"Cell {cell + 1}";
        row.Header.Pressed += () => state.SelectCell(cell);

        row.Dataset = row.Root.GetNode<OptionButton>("Box/Fields/DatasetRow/DatasetOption");
        row.Var = row.Root.GetNode<OptionButton>("Box/Fields/VarRow/VarOption");
        row.Level = row.Root.GetNode<OptionButton>("Box/Fields/LevelRow/LevelOption");
        row.Derived = row.Root.GetNode<OptionButton>("Box/Fields/DerivedRow/DerivedOption");
        row.MemberRow = row.Root.GetNode<HBoxContainer>("Box/Fields/MemberRow");
        row.Member = row.Root.GetNode<OptionButton>("Box/Fields/MemberRow/MemberOption");

        Render(state, row, _drafts[cell]);

        int captured = cell;
        row.Dataset.ItemSelected += i => OnPicked(captured, row.Dataset, (int)i,
            (d, s, k) => d.WithDataset(s, k));
        row.Var.ItemSelected += i => OnPicked(captured, row.Var, (int)i,
            (d, s, k) => d.WithVar(s, k));
        row.Level.ItemSelected += i => OnPicked(captured, row.Level, (int)i,
            (d, s, k) => d.WithLevel(s, int.Parse(k)));
        row.Derived.ItemSelected += i => OnPicked(captured, row.Derived, (int)i,
            (d, s, k) => d.WithDerived(s, Enum.Parse<DerivedKind>(k)));
        row.Member.ItemSelected += i => OnPicked(captured, row.Member, (int)i,
            (d, s, k) => d.WithMember(s, int.Parse(k)));

        _cellList.AddChild(row.Root);
        return row;
    }

    private void OnPicked(int cell, OptionButton option, int index,
        Func<ChannelDraft, AppState, string, ChannelDraft> apply)
    {
        if (_rebuilding) return;
        var state = _appState;
        var row = _rows.FirstOrDefault(r => r.Cell == cell);
        if (state is null || row is null || cell >= _drafts.Count) return;
        if (index < 0 || index >= option.ItemCount) return;
        string key = option.GetItemMetadata(index).AsString();
        if (key.Length == 0) return; // placeholder

        var draft = apply(_drafts[cell], state, key);
        _drafts[cell] = draft;
        _rebuilding = true;
        try { Render(state, row, draft); }
        finally { _rebuilding = false; }

        var sel = draft.Build(state);
        // Incomplete draft clears the cell: show only what the user chose.
        if (state.TrySetCellSelection(cell, sel))
            _statusLabel.Text = sel is null
                ? $"Cell {cell + 1}: pick the remaining fields."
                : $"Cell {cell + 1}: {ChannelOptions.Describe(state, sel)}";
        else if (sel is not null)
            _statusLabel.Text =
                $"Cell {cell + 1} rejected: {ChannelOptions.Validate(state, sel).Error}";
    }

    /// <summary>Fills every dropdown of a row from its draft.</summary>
    private static void Render(AppState state, CellRow row, ChannelDraft d)
    {
        Fill(row.Dataset,
            ChannelOptions.BuildDatasetItems(state).Select(i => (i.Label, i.Id)),
            d.DatasetId);

        var vars = d.DatasetId is null
            ? Enumerable.Empty<(string, string)>()
            : ChannelOptions.BuildVarItems(state, d.DatasetId).Select(v => (v, v));
        Fill(row.Var, vars, d.VarName);
        row.Var.Disabled = d.DatasetId is null;

        var levels = d.DatasetId is null || d.VarName is null
            ? new List<LevelItem>()
            : ChannelOptions.BuildLevelItems(state, d.DatasetId, d.VarName).ToList();
        Fill(row.Level, levels.Select(l => (l.Label, l.Index.ToString())),
            d.LevelIndex?.ToString());
        row.Level.Disabled = levels.Count <= 1;

        var derived = d.DatasetId is null
            ? new List<DerivedItem>()
            : ChannelOptions.BuildDerivedItems(state, d.DatasetId).ToList();
        Fill(row.Derived, derived.Select(x => (x.Label, x.Kind.ToString())),
            d.Derived?.ToString());
        row.Derived.Disabled = derived.Count <= 1;

        var members = d.DatasetId is null
            ? new List<MemberItem>()
            : ChannelOptions.BuildMemberItems(state, d.DatasetId).ToList();
        row.MemberRow.Visible = members.Count > 0;
        bool needsMember = d.NeedsMember(state);
        Fill(row.Member, members.Select(m => (m.Label, m.Index.ToString())),
            d.MemberIndex?.ToString(),
            needsMember || d.Derived is null ? Placeholder : "— (aggregate) —");
        row.Member.Disabled = !needsMember;
    }

    /// <summary>
    /// Rebuilds an OptionButton with a leading placeholder (empty key) and
    /// selects the item whose key equals <paramref name="selected"/>.
    /// The placeholder stays when nothing is picked yet.
    /// </summary>
    private static void Fill(OptionButton option, IEnumerable<(string Label, string Key)> items,
        string? selected, string placeholder = Placeholder)
    {
        option.Clear();
        option.AddItem(placeholder);
        option.SetItemMetadata(0, "");
        int pick = 0;
        foreach (var (label, key) in items)
        {
            int idx = option.ItemCount;
            option.AddItem(label);
            option.SetItemMetadata(idx, key);
            if (selected is not null && key == selected) pick = idx;
        }
        option.Selected = pick;
    }

    private void ApplyHighlight(CellRow row, bool selected)
    {
        if (selected)
            row.Root.AddThemeStyleboxOverride("panel", HighlightStyle);
        else if (row.Root.HasThemeStyleboxOverride("panel"))
            row.Root.RemoveThemeStyleboxOverride("panel");
    }
}
