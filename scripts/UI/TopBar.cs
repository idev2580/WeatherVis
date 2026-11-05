using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Top playback bar (SPEC §Screen layout / TopBar): First/Prev/Play-Pause/
/// Next/Last/Repeat buttons, lead-time selector (forecast only), frame index +
/// datetime labels, and a TimeSlider synced with a frame-number text field.
/// Owns no state: everything renders from the bound <see cref="AppState"/> and
/// every gesture forwards to <see cref="PlaybackState"/>, which re-broadcasts
/// <c>Changed</c> so future VisualizationHost cells stay in sync.
/// </summary>
public partial class TopBar : VBoxContainer
{
    /// <summary>Raised after the current frame changes (Plan 5 host subscribes).</summary>
    [Signal]
    public delegate void FrameSelectedEventHandler(int index);

    private static readonly PackedScene SettingsScene =
        GD.Load<PackedScene>("res://scenes/SettingsDialog.tscn");
    private static readonly PackedScene HelpScene =
        GD.Load<PackedScene>("res://scenes/HelpDialog.tscn");

    private AppState? _state;
    private bool _updating;

    private Button _firstButton = null!;
    private Button _prevButton = null!;
    private Button _playButton = null!;
    private Button _nextButton = null!;
    private Button _lastButton = null!;
    private Button _repeatButton = null!;
    private Label _leadLabel = null!;
    private OptionButton _leadOption = null!;
    private Label _frameIndexLabel = null!;
    private Label _frameTimeLabel = null!;
    private HSlider _timeSlider = null!;
    private LineEdit _frameEdit = null!;

    public override void _Ready()
    {
        _firstButton = GetNode<Button>("PlaybackRow/FirstButton");
        _prevButton = GetNode<Button>("PlaybackRow/PrevButton");
        _playButton = GetNode<Button>("PlaybackRow/PlayButton");
        _nextButton = GetNode<Button>("PlaybackRow/NextButton");
        _lastButton = GetNode<Button>("PlaybackRow/LastButton");
        _repeatButton = GetNode<Button>("PlaybackRow/RepeatButton");
        _leadLabel = GetNode<Label>("PlaybackRow/LeadLabel");
        _leadOption = GetNode<OptionButton>("PlaybackRow/LeadOption");
        _frameIndexLabel = GetNode<Label>("InfoRow/FrameIndexLabel");
        _frameTimeLabel = GetNode<Label>("InfoRow/FrameTimeLabel");
        _timeSlider = GetNode<HSlider>("TimeSliderRow/TimeSlider");
        _frameEdit = GetNode<LineEdit>("TimeSliderRow/FrameEdit");

        _firstButton.Pressed += () => _state?.Playback.GoFirst();
        _prevButton.Pressed += () => _state?.Playback.StepPrev();
        _playButton.Pressed += () => _state?.Playback.TogglePlay();
        _nextButton.Pressed += () => _state?.Playback.StepNext();
        _lastButton.Pressed += () => _state?.Playback.GoLast();
        _repeatButton.Toggled += pressed => _state?.Playback.SetRepeat(pressed);

        _timeSlider.ValueChanged += OnSliderChanged;
        _frameEdit.TextSubmitted += OnFrameTextSubmitted;
        _leadOption.ItemSelected += OnLeadItemSelected;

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
        Refresh();
    }

    /// <summary>Rebuilds ranges/options and repaints labels from current state.</summary>
    public void Refresh()
    {
        if (_timeSlider == null) return; // _Ready has not run yet.
        var playback = _state?.Playback;
        int count = playback?.FrameCount ?? 0;
        bool hasFrames = count > 0;
        int current = playback?.CurrentIndex ?? 0;

        _updating = true;
        try
        {
            _timeSlider.MinValue = 0;
            _timeSlider.MaxValue = Math.Max(0, count - 1);
            _timeSlider.Step = 1;
            _timeSlider.Value = hasFrames ? current : 0;
            _timeSlider.Editable = hasFrames;
            _frameEdit.Text = hasFrames ? current.ToString() : "";
            _frameEdit.Editable = hasFrames;

            _firstButton.Disabled = !hasFrames;
            _prevButton.Disabled = !hasFrames;
            _playButton.Disabled = !hasFrames;
            _nextButton.Disabled = !hasFrames;
            _lastButton.Disabled = !hasFrames;
            _repeatButton.Disabled = !hasFrames;
            if (playback is not null)
            {
                _repeatButton.ButtonPressed = playback.Repeat;
                _playButton.Text = playback.IsPlaying ? "Pause" : "Play";
            }

            bool hasLead = (playback?.HasLeadChoice ?? false) && hasFrames;
            _leadLabel.Visible = hasLead;
            _leadOption.Visible = hasLead;
            if (hasLead && playback is not null)
            {
                _leadOption.Clear();
                int selected = 0;
                for (int i = 0; i < playback.LeadOptions.Count; i++)
                {
                    long hours = playback.LeadOptions[i];
                    _leadOption.AddItem($"{hours}h", i);
                    if (hours == playback.SelectedLeadHours) selected = i;
                }
                _leadOption.Selected = selected;
            }

            _frameIndexLabel.Text = hasFrames
                ? $"Frame {current + 1}/{count}"
                : "Frame -/-";
            _frameTimeLabel.Text = _state?.FormatCurrentTime() ?? "-";
        }
        finally
        {
            _updating = false;
        }
    }

    private void OnPlaybackChanged(object? sender, EventArgs e)
    {
        Refresh();
        if (_state is not null && _state.Playback.FrameCount > 0)
            EmitSignal(SignalName.FrameSelected, _state.Playback.CurrentIndex);
    }

    private void OnLoadChanged(object? sender, EventArgs e) => Refresh();

    private void OnSliderChanged(double value)
    {
        if (_updating) return;
        _state?.Playback.SetFrame((int)value);
    }

    private void OnFrameTextSubmitted(string text)
    {
        if (_state?.Playback is not { FrameCount: > 0 } playback) return;
        if (int.TryParse(text.Trim(), out int index))
            playback.SetFrame(index);
        else
            Refresh(); // restore the real index on garbage input.
    }

    private void OnLeadItemSelected(long itemIndex)
    {
        if (_updating) return;
        if (_state?.Playback is not { HasLeadChoice: true } playback) return;
        if (itemIndex < 0 || itemIndex >= playback.LeadOptions.Count) return;
        playback.SelectLead(playback.LeadOptions[(int)itemIndex]);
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
