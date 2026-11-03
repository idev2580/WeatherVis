using Godot;
using WeatherVisGodot.Core;
using WeatherVisGodot.UI;

namespace WeatherVisGodot;

/// <summary>
/// Application bootstrap: owns the single <see cref="AppState"/> and binds
/// the TopBar / left panels to it. Panels and TopBar talk only through
/// AppState events, so playback stays a one-way flow
/// (PlaybackState → TopBar labels → Plan 6 Visualization).
/// </summary>
public partial class Main : Control
{
    private readonly AppState _state = new();

    /// <summary>Shared state (test harnesses and the Plan 6 host use this).</summary>
    public AppState State => _state;

    private TopBar _topBar = null!;
    private DatasetListPanel _listPanel = null!;
    private DatasetLoadPanel _loadPanel = null!;
    private DataSelectorPanel _selectorPanel = null!;

    public override void _Ready()
    {
        _topBar = GetNode<TopBar>("Layout/TopBar");
        _listPanel = GetNode<DatasetListPanel>("Layout/MainView/LeftPanel/DatasetList");
        _loadPanel = GetNode<DatasetLoadPanel>("Layout/MainView/LeftPanel/DatasetLoad");
        _selectorPanel = GetNode<DataSelectorPanel>(
            "Layout/MainView/LeftPanel/VisualizationConfigurationPanel/DataSelector");

        _listPanel.Bind(_state);
        _loadPanel.Bind(_state);
        _selectorPanel.Bind(_state);
        _topBar.Bind(_state);

        // Legacy-signal path (mirrors the AppState events the panels already use).
        _listPanel.DatasetsChanged += OnDatasetsChanged;
        _loadPanel.LoadCompleted += () => _topBar.Refresh();

        GD.Print("WeatherVisGodot bootstrap ready.");
    }

    private void OnDatasetsChanged()
    {
        _loadPanel.RefreshCoverage();
        _topBar.Refresh();
    }
}
