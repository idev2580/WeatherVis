using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Modal loading popup (A-15): stage text, a progress bar when the total is
/// known, a spinner otherwise, and a Cancel button (the window's close
/// button cancels too). Driven by <see cref="JobRunner"/>; owns no job.
/// </summary>
public partial class LoadingPopup : Window
{
    /// <summary>Raised once when the user asks to cancel.</summary>
    public event Action? CancelRequested;

    private Spinner _spinner = null!;
    private Label _stage = null!;
    private ProgressBar _bar = null!;
    private Button _cancel = null!;
    private bool _cancelling;

    public override void _Ready()
    {
        _spinner = GetNode<Spinner>("Margin/Box/StatusRow/Spinner");
        _stage = GetNode<Label>("Margin/Box/StatusRow/StageLabel");
        _bar = GetNode<ProgressBar>("Margin/Box/ProgressBar");
        _cancel = GetNode<Button>("Margin/Box/ButtonRow/CancelButton");
        _cancel.Pressed += RequestCancel;
        CloseRequested += RequestCancel;
    }

    /// <summary>Resets and shows the popup for a new job.</summary>
    public void Begin(string title, string stage)
    {
        _cancelling = false;
        Title = title;
        _cancel.Disabled = false;
        _cancel.Text = "Cancel";
        SetProgress(JobProgress.Indeterminate(stage));
        PopupCentered();
    }

    /// <summary>Shows a progress report (ignored after cancel was requested).</summary>
    public void SetProgress(JobProgress p)
    {
        if (_cancelling) return;
        _stage.Text = p.Stage;
        _bar.Visible = !p.IsIndeterminate;
        if (!p.IsIndeterminate) _bar.Value = p.Fraction;
    }

    private void RequestCancel()
    {
        if (_cancelling) return;
        _cancelling = true;
        _cancel.Disabled = true;
        _cancel.Text = "Cancelling…";
        _stage.Text = "Cancelling… (finishing the current read)";
        CancelRequested?.Invoke();
    }
}
