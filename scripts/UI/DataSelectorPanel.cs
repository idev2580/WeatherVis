using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Left-panel data selector (SPEC DataSelectorPanel): one selector block per
/// split cell (block count always equals the split rows × cols, never edited
/// here). Each block holds the dataset / level / variable / derived dropdowns
/// for that cell's channel and nothing else: projection is shared by all
/// cells, frame number is shared by playback. GT datasets appear as one "GT"
/// entry. Clicking a block selects its cell; the selected block is
/// highlighted, mirroring the Plan 6 cell border highlight through
/// <see cref="AppState.SelectedCell"/> (both directions). Owns no state:
/// every change goes through AppState; the panel only renders.
/// Activated after a load (SPEC: selector enabled post-load).
/// </summary>
public partial class DataSelectorPanel : VBoxContainer
{
    /// <summary>Widgets of one per-cell selector block.</summary>
    private sealed class CellRow
    {
        public int Cell;
        public PanelContainer Root = null!;
        public Button Header = null!;
        public OptionButton Dataset = null!;
        public OptionButton Level = null!;
        public OptionButton Var = null!;
        public OptionButton Derived = null!;
        public IReadOnlyList<DerivedItem> DerivedItems = Array.Empty<DerivedItem>();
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

    private VBoxContainer _cellList = null!;
    private Label _statusLabel = null!;
    private readonly List<CellRow> _rows = new();

    public override void _Ready()
    {
        _cellList = GetNode<VBoxContainer>("CellList");
        _statusLabel = GetNode<Label>("StatusLabel");
        RefreshAll();
    }

    /// <summary>Shares one <see cref="AppState"/> (Plan 5).</summary>
    public void Bind(AppState state)
    {
        if (_appState is not null)
        {
            _appState.DatasetsChanged -= OnListsChanged;
            _appState.LoadChanged -= OnListsChanged;
            _appState.CellSelectionsChanged -= OnListsChanged;
            _appState.SplitChanged -= OnListsChanged;
            _appState.SelectedCellChanged -= OnSelectedCellChanged;
        }
        _appState = state;
        _appState.DatasetsChanged += OnListsChanged;
        _appState.LoadChanged += OnListsChanged;
        _appState.CellSelectionsChanged += OnListsChanged;
        _appState.SplitChanged += OnListsChanged;
        _appState.SelectedCellChanged += OnSelectedCellChanged;
        RefreshAll();
    }

    private void OnListsChanged(object? sender, EventArgs e) => RefreshAll();

    private void OnSelectedCellChanged(object? sender, EventArgs e)
    {
        if (_appState is null) return;
        for (int i = 0; i < _rows.Count; i++)
            ApplyHighlight(_rows[i], i == _appState.SelectedCell);
    }

    /// <summary>Rebuilds one selector block per split cell from state.</summary>
    public void RefreshAll()
    {
        if (_cellList is null) return; // _Ready has not run yet.
        foreach (var row in _rows)
            row.Root.QueueFree();
        _rows.Clear();

        var state = _appState;
        if (state is null || state.Playback.FrameCount == 0 || state.CellSelections.Count == 0)
        {
            _statusLabel.Text = "Load data first.";
            return;
        }

        _rebuilding = true;
        try
        {
            for (int cell = 0; cell < state.CellSelections.Count; cell++)
                _rows.Add(BuildRow(state, cell));
        }
        finally
        {
            _rebuilding = false;
        }
        PushCellSelection(FindRow(state.SelectedCell));
    }

    private CellRow BuildRow(AppState state, int cell)
    {
        var sel = state.CellSelections[cell];
        var row = new CellRow { Cell = cell };

        row.Root = RowScene.Instantiate<PanelContainer>();
        ApplyHighlight(row, cell == state.SelectedCell);

        row.Header = row.Root.GetNode<Button>("Box/Header");
        row.Header.Text = HeaderText(cell, sel);
        row.Header.Pressed += () => state.SelectCell(cell);

        row.Dataset = row.Root.GetNode<OptionButton>("Box/DatasetRow/DatasetOption");
        row.Level = row.Root.GetNode<OptionButton>("Box/LevelRow/LevelOption");
        row.Var = row.Root.GetNode<OptionButton>("Box/VarRow/VarOption");
        row.Derived = row.Root.GetNode<OptionButton>("Box/DerivedRow/DerivedOption");

        RebuildDataset(state, row, sel.DatasetId);
        RebuildLevel(state, row, sel.DatasetId, sel.LevelIndex);
        RebuildVar(state, row, sel.DatasetId, sel.VarName);
        RebuildDerived(state, row, sel.DatasetId, sel);

        int captured = cell;
        row.Dataset.ItemSelected += _ => OnDatasetPicked(captured);
        row.Level.ItemSelected += _ => PushCellSelection(FindRow(captured));
        row.Var.ItemSelected += _ => OnVarPicked(captured);
        row.Derived.ItemSelected += _ => PushCellSelection(FindRow(captured));

        _cellList.AddChild(row.Root);
        return row;
    }

    private CellRow? FindRow(int cell) =>
        _rows.FirstOrDefault(r => r.Cell == cell);

    private static string HeaderText(int cell, ChannelSelection sel) =>
        $"Cell {cell + 1}: {sel.VarName}";

    private void ApplyHighlight(CellRow row, bool selected)
    {
        if (selected)
            row.Root.AddThemeStyleboxOverride("panel", HighlightStyle);
        else if (row.Root.HasThemeStyleboxOverride("panel"))
            row.Root.RemoveThemeStyleboxOverride("panel");
    }

    private void OnDatasetPicked(int cell)
    {
        if (_rebuilding) return;
        var state = _appState;
        var row = FindRow(cell);
        if (state is null || row is null) return;
        _rebuilding = true;
        try
        {
            string id = CurrentDatasetId(row);
            RebuildLevel(state, row, id, null);
            RebuildVar(state, row, id, null);
            RebuildDerived(state, row, id, null);
        }
        finally
        {
            _rebuilding = false;
        }
        PushCellSelection(row);
    }

    private void OnVarPicked(int cell)
    {
        if (_rebuilding) return;
        var state = _appState;
        var row = FindRow(cell);
        if (state is null || row is null) return;
        // Keep level consistent with the variable: unleveled variables force
        // NoLevel, leveled variables force a real level.
        string? var = CurrentVarName(row);
        string id = CurrentDatasetId(row);
        if (var is not null)
        {
            bool leveled = VarHasLevel(state, id, var);
            int cur = CurrentLevelIndex(row);
            if (!leveled && cur != ChannelSelection.NoLevel)
                SelectLevel(row, ChannelSelection.NoLevel);
            else if (leveled && cur == ChannelSelection.NoLevel)
                SelectLevel(row, FirstLevelIndex(row));
        }
        PushCellSelection(row);
    }

    private void PushCellSelection(CellRow? row)
    {
        if (_rebuilding || row is null) return;
        var state = _appState;
        if (state is null) return;
        var derived = CurrentDerivedItem(row);
        if (derived is null) return;
        var sel = new ChannelSelection(
            CurrentDatasetId(row), CurrentLevelIndex(row), CurrentVarName(row) ?? "",
            derived.Kind, derived.MemberIndex);
        if (state.TrySetCellSelection(row.Cell, sel))
        {
            row.Header.Text = HeaderText(row.Cell, sel);
            _statusLabel.Text = $"Cell {row.Cell + 1}: {sel.VarName} ({derived.Label}).";
        }
        else
            _statusLabel.Text =
                $"Cell {row.Cell + 1} rejected: {ChannelOptions.Validate(state, sel).Error}";
    }

    private static string CurrentDatasetId(CellRow row) =>
        row.Dataset.ItemCount == 0 || row.Dataset.Selected < 0
            ? ""
            : (string)row.Dataset.GetItemMetadata(row.Dataset.Selected);

    private static string? CurrentVarName(CellRow row) =>
        row.Var.ItemCount == 0 || row.Var.Selected < 0
            ? null
            : (string)row.Var.GetItemMetadata(row.Var.Selected);

    private static int CurrentLevelIndex(CellRow row) =>
        row.Level.ItemCount == 0 || row.Level.Selected < 0
            ? ChannelSelection.NoLevel
            : (int)row.Level.GetItemMetadata(row.Level.Selected);

    private static DerivedItem? CurrentDerivedItem(CellRow row) =>
        row.Derived.ItemCount == 0 || row.Derived.Selected < 0
            ? null
            : row.DerivedItems[row.Derived.Selected];

    private static void RebuildDataset(AppState state, CellRow row, string? keepId)
    {
        row.Dataset.Clear();
        int selected = 0;
        var items = ChannelOptions.BuildDatasetItems(state);
        for (int i = 0; i < items.Count; i++)
        {
            row.Dataset.AddItem(items[i].Label);
            row.Dataset.SetItemMetadata(i, items[i].Id);
            if (items[i].Id == keepId) selected = i;
        }
        row.Dataset.Selected = items.Count == 0 ? -1 : selected;
    }

    private static void RebuildLevel(AppState state, CellRow row, string datasetId, int? keepIndex)
    {
        row.Level.Clear();
        int selected = 0;
        var items = ChannelOptions.BuildLevelItems(state, datasetId);
        for (int i = 0; i < items.Count; i++)
        {
            row.Level.AddItem(items[i].Label);
            row.Level.SetItemMetadata(i, items[i].Index);
            if (items[i].Index == keepIndex) selected = i;
        }
        row.Level.Selected = items.Count == 0 ? -1 : selected;
    }

    private static void RebuildVar(AppState state, CellRow row, string datasetId, string? keepName)
    {
        row.Var.Clear();
        int selected = 0;
        var items = ChannelOptions.BuildVarItems(state, datasetId);
        for (int i = 0; i < items.Count; i++)
        {
            row.Var.AddItem(items[i]);
            row.Var.SetItemMetadata(i, items[i]);
            if (items[i] == keepName) selected = i;
        }
        row.Var.Selected = items.Count == 0 ? -1 : selected;
    }

    private static void RebuildDerived(AppState state, CellRow row, string datasetId, ChannelSelection? keep)
    {
        row.Derived.Clear();
        row.DerivedItems = ChannelOptions.BuildDerivedItems(state, datasetId);
        int selected = 0;
        for (int i = 0; i < row.DerivedItems.Count; i++)
        {
            row.Derived.AddItem(row.DerivedItems[i].Label);
            if (keep is not null && row.DerivedItems[i].Kind == keep.Derived &&
                row.DerivedItems[i].MemberIndex == keep.MemberIndex) selected = i;
        }
        row.Derived.Selected = row.DerivedItems.Count == 0 ? -1 : selected;
    }

    private static void SelectLevel(CellRow row, int index)
    {
        for (int i = 0; i < row.Level.ItemCount; i++)
            if ((int)row.Level.GetItemMetadata(i) == index)
            {
                row.Level.Selected = i;
                return;
            }
    }

    private static int FirstLevelIndex(CellRow row) =>
        row.Level.ItemCount == 0
            ? ChannelSelection.NoLevel
            : (int)row.Level.GetItemMetadata(0);

    private static bool VarHasLevel(AppState state, string datasetId, string var)
    {
        if (datasetId == ChannelSelection.GroundTruthId)
            return state.Registry.GroundTruths.Any(gt =>
                gt.Variables.Any(v => v.Name == var &&
                    v.DimNames.Any(d =>
                        DimNames.Normalize(d) == StandardDim.Level)));
        var ds = state.Registry.Datasets.FirstOrDefault(d => d.Id == datasetId);
        var info = ds?.Variables.FirstOrDefault(v => v.Name == var);
        return info?.DimNames.Any(d =>
            DimNames.Normalize(d) == StandardDim.Level) ?? false;
    }
}
