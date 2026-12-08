using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Top playback bar (SPEC §Screen layout / TopBar), laid out like a video
/// player (A-20): icon buttons First/Prev/Play-Pause/Next/Last/Repeat, the
/// forecast playback mode toggle and current lead (A-23, SPEC ControlButtons'
/// lead time), the frame number "n / N", the frame datetime and the init time
/// (SPEC ControlInfo), a speed selector, and two time bars on one time axis
/// (SPEC TimeSlider): Valid = current time, Init = forecast init time. Both
/// snap to their ticks and show the hovered time. Keyboard: Space
/// play/pause, ←/→ one frame, Home/End first/last, R repeat (ignored while a
/// text field has focus).
/// Owns no state: everything renders from the bound <see cref="AppState"/>
/// and every gesture forwards to <see cref="PlaybackState"/>.
/// </summary>
public partial class TopBar : VBoxContainer
{
    /// <summary>Raised after the current frame changes.</summary>
    [Signal]
    public delegate void FrameSelectedEventHandler(int index);

    /// <summary>Playback speeds offered (frames per second); default 2 fps.</summary>
    public static readonly double[] SpeedsFps = { 0.5, 1, 2, 4, 8 };
    private const int DefaultSpeedIndex = 2;

    private static readonly PackedScene SettingsScene =
        GD.Load<PackedScene>("res://scenes/SettingsDialog.tscn");
    private static readonly PackedScene HelpScene =
        GD.Load<PackedScene>("res://scenes/HelpDialog.tscn");
    private static readonly Texture2D PlayIcon = GD.Load<Texture2D>("res://assets/icons/play.svg");
    private static readonly Texture2D PauseIcon = GD.Load<Texture2D>("res://assets/icons/pause.svg");

    private AppState? _state;
    private bool _updating;

    private Button _firstButton = null!;
    private Button _prevButton = null!;
    private Button _playButton = null!;
    private Button _nextButton = null!;
    private Button _lastButton = null!;
    private Button _repeatButton = null!;
    private Button _modeButton = null!;
    private Label _leadValueLabel = null!;
    private Label _initTimeLabel = null!;
    private Control _initRow = null!;
    private TimeAxisBar _initBar = null!;
    private LineEdit _frameEdit = null!;
    private Label _frameCountLabel = null!;
    private Label _frameTimeLabel = null!;
    private OptionButton _speedOption = null!;
    private TimeAxisBar _validBar = null!;

    /// <summary>현재 바(유효시각). 스모크 테스트가 구동한다.</summary>
    public TimeAxisBar ValidBar => _validBar;

    /// <summary>관측 바(초기화 시각). 스모크 테스트가 구동한다.</summary>
    public TimeAxisBar InitBar => _initBar;

    public override void _Ready()
    {
        const string buttons = "Player/Box/PlayerRow/ControlButtons/";
        const string info = "Player/Box/PlayerRow/ControlInfo/";
        _firstButton = GetNode<Button>(buttons + "FirstButton");
        _prevButton = GetNode<Button>(buttons + "PrevButton");
        _playButton = GetNode<Button>(buttons + "PlayButton");
        _nextButton = GetNode<Button>(buttons + "NextButton");
        _lastButton = GetNode<Button>(buttons + "LastButton");
        _repeatButton = GetNode<Button>(buttons + "RepeatButton");
        _modeButton = GetNode<Button>(buttons + "ModeButton");
        _leadValueLabel = GetNode<Label>(buttons + "LeadValueLabel");
        _initTimeLabel = GetNode<Label>(info + "InitTimeLabel");
        _frameEdit = GetNode<LineEdit>(info + "FrameEdit");
        _frameCountLabel = GetNode<Label>(info + "FrameCountLabel");
        _frameTimeLabel = GetNode<Label>(info + "FrameTimeLabel");
        _speedOption = GetNode<OptionButton>("Player/Box/PlayerRow/SpeedOption");
        _validBar = GetNode<TimeAxisBar>("Player/Box/ValidRow/ValidBar");
        _initBar = GetNode<TimeAxisBar>("Player/Box/InitRow/InitBar");
        _initRow = GetNode<Control>("Player/Box/InitRow");

        // Buttons never keep keyboard focus, so Space/arrows reach the shortcuts.
        foreach (var b in new[] { _firstButton, _prevButton, _playButton, _nextButton, _lastButton, _repeatButton, _modeButton })
            b.FocusMode = FocusModeEnum.None;

        _firstButton.Pressed += () => _state?.Playback.GoFirst();
        _prevButton.Pressed += () => _state?.Playback.StepPrev();
        _playButton.Pressed += () => _state?.Playback.TogglePlay();
        _nextButton.Pressed += () => _state?.Playback.StepNext();
        _lastButton.Pressed += () => _state?.Playback.GoLast();
        _repeatButton.Toggled += pressed => _state?.Playback.SetRepeat(pressed);
        // 눌림 = 리드 고정.
        _modeButton.Toggled += pressed => _state?.Playback.SetMode(
            pressed ? PlaybackMode.LeadFixed : PlaybackMode.InitFixed);

        for (int i = 0; i < SpeedsFps.Length; i++)
            _speedOption.AddItem($"{SpeedsFps[i]:0.#} fps", i);
        _speedOption.Selected = DefaultSpeedIndex;
        _speedOption.ItemSelected += index => ApplySpeed((int)index);

        _validBar.Picked += time => _state?.Playback.SetCurrentTime(time);
        _initBar.Picked += time => _state?.Playback.SetObsTime(time);
        _validBar.TimeText = time => "Valid " + FormatTime(time);
        _initBar.TimeText = time => "Init " + FormatTime(time);
        _initBar.Accent = new Color(1f, 0.72f, 0.35f);
        _frameEdit.TextSubmitted += OnFrameTextSubmitted;
        _frameEdit.FocusExited += Refresh; // drop half-typed numbers

        GetNode<Button>("MenuRow/SettingsButton").Pressed += OnSettingsPressed;
        GetNode<Button>("MenuRow/HelpButton").Pressed += OnHelpPressed;

        Refresh();
    }

    public override void _Process(double delta)
    {
        // PlaybackState.Update raises Changed only on real movement/stop,
        // and the handler repaints, so nothing else is needed here.
        _state?.Playback.Update(delta);
    }

    /// <summary>
    /// Player shortcuts (A-20). Unhandled input only reaches here when no
    /// control consumed the key; text fields are excluded explicitly too.
    /// </summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } key || key.IsCommandOrControlPressed() ||
            key.AltPressed || key.ShiftPressed)
            return;
        if (_state?.Playback is not { FrameCount: > 0 } playback) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;
        switch (key.Keycode)
        {
            case Key.Space: playback.TogglePlay(); break;
            case Key.Left: playback.StepPrev(); break;
            case Key.Right: playback.StepNext(); break;
            case Key.Home: playback.GoFirst(); break;
            case Key.End: playback.GoLast(); break;
            case Key.R: playback.SetRepeat(!playback.Repeat); break;
            default: return;
        }
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Binds shared state. Safe to call once from Main.</summary>
    public void Bind(AppState state)
    {
        if (_state is not null)
        {
            _state.Playback.Changed -= OnPlaybackChanged;
            _state.LoadChanged -= OnLoadChanged;
        }
        _state = state;
        _state.Playback.Changed += OnPlaybackChanged;
        _state.LoadChanged += OnLoadChanged;
        ApplySpeed(_speedOption.Selected);
        Refresh();
    }

    /// <summary>Selects a speed (index into <see cref="SpeedsFps"/>).</summary>
    public void ApplySpeed(int index)
    {
        if (index < 0 || index >= SpeedsFps.Length) return;
        if (_speedOption.Selected != index) _speedOption.Selected = index;
        if (_state is not null) _state.Playback.StepIntervalSec = 1.0 / SpeedsFps[index];
    }

    /// <summary>Rebuilds ranges/options and repaints labels from current state.</summary>
    public void Refresh()
    {
        if (_validBar == null) return; // _Ready has not run yet.
        var playback = _state?.Playback;
        int count = playback?.FrameCount ?? 0;
        bool hasFrames = count > 0;
        int current = playback?.CurrentIndex ?? 0;

        _updating = true;
        try
        {
            if (!_frameEdit.HasFocus())
                _frameEdit.Text = hasFrames ? (current + 1).ToString() : "";
            _frameEdit.Editable = hasFrames;
            _frameCountLabel.Text = hasFrames ? $"/ {count}" : "/ -";

            foreach (var b in new[] { _firstButton, _prevButton, _playButton, _nextButton, _lastButton, _repeatButton })
                b.Disabled = !hasFrames;
            if (playback is not null)
            {
                _repeatButton.SetPressedNoSignal(playback.Repeat);
                _playButton.Icon = playback.IsPlaying ? PauseIcon : PlayIcon;
            }

            // 두 바는 같은 시간축: 손잡이 사이 거리가 곧 리드(A-23).
            double axisMin = playback?.AxisMin ?? 0, axisMax = playback?.AxisMax ?? 0;
            _validBar.Configure(axisMin, axisMax, playback?.Frames ?? Array.Empty<double>(),
                hasFrames ? playback!.CurrentTime : double.NaN);
            _validBar.Editable = hasFrames;

            bool forecast = (playback?.HasForecast ?? false) && hasFrames;
            _initRow.Visible = forecast;
            _modeButton.Visible = forecast;
            _leadValueLabel.Visible = forecast;
            _initTimeLabel.Visible = forecast;
            if (forecast)
            {
                bool leadFixed = playback!.Mode == PlaybackMode.LeadFixed;
                _modeButton.SetPressedNoSignal(leadFixed);
                _modeButton.Text = leadFixed ? "Lead fixed" : "Forecast fixed";
                _leadValueLabel.Text = $"+{playback.CurrentLeadHours}h";
                _initTimeLabel.Text = "init " + FormatTime(playback.ObsTime);
                _initBar.Configure(axisMin, axisMax, playback.Timeline.InitTimes, playback.ObsTime);
            }

            _frameTimeLabel.Text = _state?.FormatCurrentTime() ?? "-";
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>공통 시간축 값을 날짜·시각 문자열로.</summary>
    private string FormatTime(double time) =>
        double.IsNaN(time) || _state is null ? "-" : TimeUtils.Format(time, _state.TimeUnit);

    private void OnPlaybackChanged(object? sender, EventArgs e)
    {
        Refresh();
        if (_state is not null && _state.Playback.FrameCount > 0)
            EmitSignal(SignalName.FrameSelected, _state.Playback.CurrentIndex);
    }

    private void OnLoadChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>Frame numbers are 1-based on screen ("3 / 61").</summary>
    private void OnFrameTextSubmitted(string text)
    {
        if (_state?.Playback is { FrameCount: > 0 } playback && int.TryParse(text.Trim(), out int n))
            playback.SetFrame(Math.Clamp(n, 1, playback.FrameCount) - 1);
        _frameEdit.ReleaseFocus();
        Refresh(); // also restores the real number after garbage input
    }

    private void OnSettingsPressed()
    {
        var dialog = SettingsScene.Instantiate<SettingsDialog>();
        AddChild(dialog);
        if (_state is not null)
            dialog.Bind(_state);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private void OnHelpPressed()
    {
        var dialog = HelpScene.Instantiate<HelpDialog>();
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
