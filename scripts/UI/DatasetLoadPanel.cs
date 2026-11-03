using System;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Left-panel load control (SPEC: slider + text input for start/duration,
/// plus lead-time cap when a forecast dataset exists).
/// Owns the <see cref="DataCache"/> until Plan 4 centralizes state in AppState.
/// </summary>
public partial class DatasetLoadPanel : VBoxContainer
{
    [Signal]
    public delegate void LoadCompletedEventHandler();

    public DataCache Cache { get; } = new();
    public Func<IZarrReader> ReaderFactory { get; set; } = () => new ZarrBridgeMock();

    private AppState? _appState;
    private bool _boundSubscribed;
    private DatasetRegistry? ActiveRegistry => _appState?.Registry ?? _registry;
    private DataCache ActiveCache => _appState?.Cache ?? Cache;

    private DatasetRegistry? _registry;

    /// <summary>Shares one <see cref="AppState"/> (Plan 4). Unbound panels keep local state.</summary>
    public void Bind(AppState state)
    {
        _appState = state;
        if (!_boundSubscribed)
        {
            _boundSubscribed = true;
            _appState.DatasetsChanged += (_, _) => RefreshCoverage();
        }
        RefreshCoverage();
    }

    private Label _coverageLabel = null!;
    private HSlider _startSlider = null!;
    private LineEdit _startEdit = null!;
    private HSlider _durationSlider = null!;
    private LineEdit _durationEdit = null!;
    private HBoxContainer _leadRow = null!;
    private HSlider _leadSlider = null!;
    private LineEdit _leadEdit = null!;
    private Button _loadButton = null!;
    private Label _statusLabel = null!;

    public override void _Ready()
    {
        _coverageLabel = GetNode<Label>("CoverageLabel");
        _startSlider = GetNode<HSlider>("StartRow/StartSlider");
        _startEdit = GetNode<LineEdit>("StartRow/StartEdit");
        _durationSlider = GetNode<HSlider>("DurationRow/DurationSlider");
        _durationEdit = GetNode<LineEdit>("DurationRow/DurationEdit");
        _leadRow = GetNode<HBoxContainer>("LeadRow");
        _leadSlider = GetNode<HSlider>("LeadRow/LeadSlider");
        _leadEdit = GetNode<LineEdit>("LeadRow/LeadEdit");
        _loadButton = GetNode<Button>("LoadButton");
        _statusLabel = GetNode<Label>("StatusLabel");

        _startSlider.ValueChanged += v => _startEdit.Text = FormatNumber(v);
        _durationSlider.ValueChanged += v => _durationEdit.Text = FormatNumber(v);
        _leadSlider.ValueChanged += v => _leadEdit.Text = FormatNumber(v);
        _startEdit.TextSubmitted += t => SyncSlider(t, _startSlider, _startEdit);
        _durationEdit.TextSubmitted += t => SyncSlider(t, _durationSlider, _durationEdit);
        _leadEdit.TextSubmitted += t => SyncSlider(t, _leadSlider, _leadEdit);
        _loadButton.Pressed += OnLoadPressed;
    }

    /// <summary>Call when the dataset list changes.</summary>
    public void Setup(DatasetRegistry registry)
    {
        _registry = registry;
        RefreshCoverage();
    }

    /// <summary>Rebuilds coverage/sliders from the active registry.</summary>
    public void RefreshCoverage()
    {
        var datasets = ActiveRegistry?.Datasets;
        if (datasets is null || _coverageLabel is null) return;
        if (datasets.Count == 0)
        {
            _coverageLabel.Text = "No datasets imported.";
            _loadButton.Disabled = true;
            return;
        }

        double covMin = datasets.Min(d => d.ValidStart);
        double covMax = datasets.Max(d => d.ValidEnd);
        _coverageLabel.Text = $"Coverage: {FormatNumber(covMin)} .. {FormatNumber(covMax)}";

        ConfigureSlider(_startSlider, _startEdit, covMin, covMax, covMin);
        ConfigureSlider(_durationSlider, _durationEdit, 0, Math.Max(0, covMax - covMin), Math.Max(0, covMax - covMin));
        _leadRow.Visible = datasets.Any(d => d.IsForecast);
        ConfigureSlider(_leadSlider, _leadEdit, 0, LoadPlanner.MaxLeadHours, LoadPlanner.MaxLeadHours);
        _loadButton.Disabled = false;
        _statusLabel.Text = "";
    }

    private void OnLoadPressed()
    {
        var registry = ActiveRegistry;
        if (registry is null || registry.Datasets.Count == 0) return;

        double start = _startSlider.Value;
        double duration = _durationSlider.Value;
        double leadCap = _leadRow.Visible ? _leadSlider.Value : 0;
        var request = new LoadRequest(start, start + duration, leadCap);

        try
        {
            LoadOutcome outcome;
            if (_appState is not null)
            {
                // Centralized path: AppState fills the shared cache and
                // rebuilds the playback timeline (TopBar follows via events).
                outcome = _appState.Load(ReaderFactory, request);
            }
            else
            {
                outcome = LoadPlanner.Plan(registry.Datasets, request);
                using var reader = ReaderFactory();
                foreach (var plan in outcome.Plans)
                    foreach (var variable in plan.Dataset.Variables)
                        ActiveCache.LoadDataset(plan.Dataset, plan, variable.Name, reader);
            }

            if (outcome.Warning is not null)
                ShowWarning(outcome.Warning);

            int frames = outcome.Plans.Select(p => p.Frames.Length).DefaultIfEmpty(0).Max();
            _statusLabel.Text = $"Loaded. Frames: {frames}.";
            EmitSignal(SignalName.LoadCompleted);
        }
        catch (Exception e)
        {
            _statusLabel.Text = $"Load failed: {e.Message}";
        }
    }

    private void ShowWarning(string message)
    {
        var dialog = new AcceptDialog
        {
            Title = "Load warning",
            DialogText = message,
        };
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private static void ConfigureSlider(HSlider slider, LineEdit edit,
        double min, double max, double value)
    {
        slider.MinValue = min;
        slider.MaxValue = Math.Max(min, max);
        slider.Step = 1;
        slider.Value = Math.Clamp(value, min, Math.Max(min, max));
        edit.Text = FormatNumber(slider.Value);
    }

    private static void SyncSlider(string text, HSlider slider, LineEdit edit)
    {
        if (double.TryParse(text, out double v))
            slider.Value = Math.Clamp(v, slider.MinValue, slider.MaxValue);
        edit.Text = FormatNumber(slider.Value);
    }

    private static string FormatNumber(double v) => v.ToString("g");
}
