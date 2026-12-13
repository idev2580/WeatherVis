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
    private JobRunner _jobs = null!;

    /// <summary>Background loading runner + popup (A-15).</summary>
    public JobRunner Jobs => _jobs;

    /// <summary>Reads channel data when cells select it (A-13).</summary>
    public ChannelLoadCoordinator Channels { get; private set; } = null!;

    /// <summary>Default LRU limit (A-14): 25% of physical RAM (4 GB when unknown).</summary>
    public static long DefaultMemoryBudget()
    {
        var info = OS.GetMemoryInfo();
        long physical = info.ContainsKey("physical") ? info["physical"].AsInt64() : -1;
        return physical > 0 ? physical / 4 : 4L * 1024 * 1024 * 1024;
    }

    private Viz.GpuDerivedCompute? _gpu;

    public override void _ExitTree()
    {
        _state.Compute = CpuDerivedCompute.Instance;
        _gpu?.Dispose();
        _gpu = null;
    }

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
        _jobs = GetNode<JobRunner>("JobRunner");

        _listPanel.Bind(_state);
        _listPanel.Jobs = _jobs;
        _loadPanel.Bind(_state);
        _loadPanel.Jobs = _jobs;
        _loadPanel.ReaderFactory = _listPanel.ReaderFactory;
        _selectorPanel.Bind(_state);
        _splitController.Bind(_state);
        _vizPanel.Bind(_state);
        _topBar.Bind(_state);

        // SPEC Optimization Policy 2: derived grids persist to the cache dir.
        _state.ApplyCacheSettings();
        _state.Channels.BudgetBytes = DefaultMemoryBudget();
        // A-21: derived values on the GPU (compute shader); CPU when headless.
        _gpu = Viz.GpuDerivedCompute.TryCreate();
        if (_gpu is not null) _state.Compute = _gpu;
        GD.Print($"Derived compute: {_state.Compute.Name}");
        Channels = new ChannelLoadCoordinator(_state, _jobs, () => _listPanel.ReaderFactory(), this);

        // Legacy-signal path (mirrors the AppState events the panels already use).
        _listPanel.DatasetsChanged += OnDatasetsChanged;
        _loadPanel.LoadCompleted += () => _topBar.Refresh();
        // A-27: 재생 모드 전환·예보 변경은 데이터를 다시 올린다(로딩 팝업, 취소하면 그대로).
        _state.Playback.ReloadRequested += (_, change) => ReloadPlayback(change);

        string nativeLib = NativeZarrReader.ResolveLibraryPath();
        if (System.IO.File.Exists(nativeLib)) GD.Print($"Native reader library: {nativeLib}");
        else GD.PushWarning($"Native reader library not found ({nativeLib}); imports will use mock data.");
        GD.Print("WeatherVisGodot bootstrap ready.");
    }

    private bool _reloading;

    /// <summary>재생 변경을 백그라운드 Load로 다시 올린다(A-27). 취소·실패 시 이전 상태를 유지한다.</summary>
    private async void ReloadPlayback(PlaybackChange change)
    {
        if (_reloading || _state.RequestFor(change) is not { } request) { _state.Playback.NotifyChanged(); return; }
        _reloading = true;
        bool wasPlaying = _state.Playback.IsPlaying;
        _state.Playback.SetPlaying(false);
        try
        {
            // 채널 읽기 같은 다른 작업이 돌고 있으면 끝날 때까지 기다린다(작업은 한 번에 하나).
            while (_jobs.IsBusy) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            request = _state.RequestFor(change) ?? request; // 기다리는 동안 바뀐 Load 반영
            var factory = _listPanel.ReaderFactory;
            var prepared = await JobRunner.Run(_jobs, "Loading data", "Planning load",
                (ct, progress) => _state.PrepareLoad(factory, request, ct, progress));
            _state.CommitLoad(prepared);
            if (wasPlaying) _state.Playback.SetPlaying(true);
        }
        catch (OperationCanceledException)
        {
            _state.Playback.NotifyChanged();
        }
        catch (Exception e)
        {
            GD.PushError($"Playback reload failed: {e.Message}");
            _state.Playback.NotifyChanged();
        }
        finally
        {
            _reloading = false;
            _topBar.Refresh();
        }
    }

    private void OnDatasetsChanged()
    {
        _loadPanel.RefreshCoverage();
        _topBar.Refresh();
    }
}
