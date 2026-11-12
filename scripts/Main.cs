using Godot;
using WeatherVisGodot.Core;
using WeatherVisGodot.UI;
using WeatherVisGodot.Viz;

namespace WeatherVisGodot;

/// <summary>
/// Application bootstrap: owns the single <see cref="AppState"/> and binds
/// every panel to it. Panels talk only through AppState events, so playback
/// stays a one-way flow (PlaybackState → TopBar labels → Visualization).
/// </summary>
public partial class Main : Control
{
    private readonly AppState _state = new();

    /// <summary>Shared state (test harnesses and the visualization host use this).</summary>
    public AppState State => _state;

    private TopBar _topBar = null!;
    private DatasetListPanel _listPanel = null!;
    private DatasetLoadPanel _loadPanel = null!;
    private DataSelectorPanel _selectorPanel = null!;
    private ScreenSplitController _splitController = null!;
    private VisualizationPanel _vizPanel = null!;

    public override void _Ready()
    {
        _topBar = GetNode<TopBar>("Layout/TopBar");
        _listPanel = GetNode<DatasetListPanel>("Layout/MainView/LeftPanel/LeftScroll/LeftContent/ImportSection/Padding/Content/DatasetList");
        _loadPanel = GetNode<DatasetLoadPanel>("Layout/MainView/LeftPanel/LeftScroll/LeftContent/LoadSection/Padding/Content/DatasetLoad");
        _selectorPanel = GetNode<DataSelectorPanel>(
            "Layout/MainView/LeftPanel/LeftScroll/LeftContent/VisualizationConfigurationPanel/SelectorSection/Padding/Content/DataSelector");
        _splitController = GetNode<ScreenSplitController>(
            "Layout/MainView/LeftPanel/LeftScroll/LeftContent/VisualizationConfigurationPanel/SplitSection/Padding/Content/ScreenSplit");
        _vizPanel = GetNode<VisualizationPanel>("Layout/MainView/RightPanel/VisualizationPanel");

        _listPanel.Bind(_state);
        _loadPanel.Bind(_state);
        _loadPanel.ReaderFactory = _listPanel.ReaderFactory;
        _selectorPanel.Bind(_state);
        _splitController.Bind(_state);
        _vizPanel.Bind(_state);
        _topBar.Bind(_state);

        // SPEC Optimization Policy 2: derived grids persist to the cache dir.
        _state.ApplyCacheSettings();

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
