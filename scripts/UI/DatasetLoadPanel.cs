using System;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Left-panel load control (SPEC: slider + text input for start/duration,
/// plus lead-time cap when a forecast dataset exists). The range is the valid
/// times shown on screen for ground truth and forecasts alike (A-26); Load
/// fixes it and channel data is read when the Data Selector picks it (A-13).
/// Coverage, Start and the range end show as dates and Start is typed as a
/// date (A-25); the "?" toggle explains the range.
/// </summary>
public partial class DatasetLoadPanel : VBoxContainer
{
	[Signal]
	public delegate void LoadCompletedEventHandler();

	public Func<IZarrReader> ReaderFactory { get; set; } = () => new ZarrBridgeMock();

	/// <summary>Background runner for the bulk read (A-15); set by Main.</summary>
	public JobRunner? Jobs { get; set; }

	private AppState? _appState;
	private bool _boundSubscribed;
	private DatasetRegistry? ActiveRegistry => _appState?.Registry;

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
	private Button _helpButton = null!;
	private Label _helpText = null!;
	private Label _rangeLabel = null!;
	private HSlider _startSlider = null!;
	private LineEdit _startEdit = null!;
	private HSlider _durationSlider = null!;
	private LineEdit _durationEdit = null!;
	private Button _loadButton = null!;
	private Label _statusLabel = null!;

	public override void _Ready()
	{
		_coverageLabel = GetNode<Label>("HeaderRow/CoverageLabel");
		_helpButton = GetNode<Button>("HeaderRow/HelpButton");
		_helpText = GetNode<Label>("HelpText");
		_rangeLabel = GetNode<Label>("RangeLabel");
		_startSlider = GetNode<HSlider>("StartRow/StartSlider");
		_startEdit = GetNode<LineEdit>("StartRow/StartEdit");
		_durationSlider = GetNode<HSlider>("DurationRow/DurationSlider");
		_durationEdit = GetNode<LineEdit>("DurationRow/DurationEdit");
		_loadButton = GetNode<Button>("LoadButton");
		_statusLabel = GetNode<Label>("StatusLabel");

		_startSlider.ValueChanged += v => { _startEdit.Text = FormatTime(v); UpdateRange(); };
		_durationSlider.ValueChanged += v => { _durationEdit.Text = FormatNumber(v); UpdateRange(); };
		_helpButton.Toggled += on => _helpText.Visible = on;
		_startEdit.TextSubmitted += OnStartSubmitted;
		_startEdit.FocusExited += () => OnStartSubmitted(_startEdit.Text);
		_durationEdit.TextSubmitted += t => SyncSlider(t, _durationSlider, _durationEdit);
		_loadButton.Pressed += OnLoadPressed;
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
		_coverageLabel.Text = $"Coverage: {FormatTime(covMin)} → {FormatTime(covMax)}";

		ConfigureSlider(_startSlider, _startEdit, covMin, covMax, covMin);
		_startEdit.Text = FormatTime(_startSlider.Value);
		ConfigureSlider(_durationSlider, _durationEdit, 0, Math.Max(0, covMax - covMin), Math.Max(0, covMax - covMin));
		_loadButton.Disabled = false;
		_statusLabel.Text = "";
		UpdateRange();
	}

	/// <summary>Unit of the shared time axis (canonical after import).</summary>
	private string Units =>
		ActiveRegistry?.Datasets.Select(d => d.TimeUnit).FirstOrDefault(u => !string.IsNullOrEmpty(u))
		?? TimeUtils.CanonicalUnits;

	private string FormatTime(double v) => TimeUtils.Format(v, Units);

	/// <summary>Start typed as a date (or a raw axis value); invalid text reverts.</summary>
	private void OnStartSubmitted(string text)
	{
		if (TimeUtils.TryParse(text, Units, out double v))
			_startSlider.Value = Math.Clamp(Math.Round(v), _startSlider.MinValue, _startSlider.MaxValue);
		_startEdit.Text = FormatTime(_startSlider.Value);
		UpdateRange();
	}

	/// <summary>What the Load button will play (A-27): one forecast, or the ground-truth range.</summary>
	private void UpdateRange()
	{
		if (_rangeLabel is null) return;
		var datasets = ActiveRegistry?.Datasets;
		if (datasets is null || datasets.Count == 0) { _rangeLabel.Text = ""; return; }
		double start = _startSlider.Value, duration = _durationSlider.Value;
		var forecasts = datasets.Where(d => d.IsForecast).ToList();
		if (forecasts.Count == 0)
		{
			_rangeLabel.Text = $"Plays {FormatTime(start)} → {FormatTime(start + duration)}";
			return;
		}
		double init = LoadPlanner.DefaultInit(LoadPlanner.AllInits(forecasts), start);
		double upTo = Math.Min(duration, LoadPlanner.MaxLeadHours);
		_rangeLabel.Text = double.IsNaN(init)
			? "No forecast start time found."
			: $"Plays the forecast started {FormatTime(init)} up to +{FormatNumber(upTo)}h";
	}

	private async void OnLoadPressed()
	{
		var state = _appState;
		if (state is null || state.Registry.Datasets.Count == 0) return;

		double start = _startSlider.Value;
		double duration = _durationSlider.Value;
		// A-27: Load 직후는 예보 고정. 모드를 바꾸면 상단 바가 같은 Start·Duration으로 다시 올린다.
		var request = new LoadRequest(start, start + duration);

		try
		{
			// Plans the range and re-reads the channels cells already show,
			// on a worker (A-15); commit on the main thread rebuilds the
			// timeline. Cancel or failure keeps the previous load.
			var factory = ReaderFactory;
			var prepared = await JobRunner.Run(Jobs, "Loading data", "Planning load",
				(ct, progress) => state.PrepareLoad(factory, request, ct, progress));
			state.CommitLoad(prepared);
			var outcome = prepared.Outcome;

			if (outcome.Warning is not null)
				ShowWarning(outcome.Warning);

			_statusLabel.Text = $"Loaded. Frames: {state.Playback.FrameCount}.";
			EmitSignal(SignalName.LoadCompleted);
		}
		catch (OperationCanceledException)
		{
			_statusLabel.Text = "Load cancelled. Previous data kept.";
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
