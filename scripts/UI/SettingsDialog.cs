using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Settings dialog (SPEC TopBar MenuBar): derived-cache directory path,
/// cache stats + clear, the memory limit for unused channel data (A-14),
/// and the fixed nearest-sampler display (SPEC Optimization Policy 1).
/// Owns no state: everything renders from the bound <see cref="AppState"/>.
/// </summary>
public partial class SettingsDialog : AcceptDialog
{
    private AppState? _state;

    private LineEdit _pathEdit = null!;
    private Label _statsLabel = null!;
    private Label _errorLabel = null!;
    private CheckBox _nearestCheck = null!;
    private SpinBox _memorySpin = null!;
    private Label _memoryStats = null!;
    private bool _refreshing;
    private FileDialog _fileDialog = null!;

    /// <summary>Shares one <see cref="AppState"/>. Safe to call once after instantiate.</summary>
    public void Bind(AppState state)
    {
        _state = state;
        Refresh();
    }

    public override void _Ready()
    {
        _pathEdit = GetNode<LineEdit>("Main/PathRow/PathEdit");
        _statsLabel = GetNode<Label>("Main/StatsLabel");
        _errorLabel = GetNode<Label>("Main/ErrorLabel");
        _nearestCheck = GetNode<CheckBox>("Main/NearestCheck");
        _memorySpin = GetNode<SpinBox>("Main/MemoryRow/MemorySpin");
        _memoryStats = GetNode<Label>("Main/MemoryStats");
        _memorySpin.ValueChanged += OnMemoryChanged;
        _fileDialog = GetNode<FileDialog>("FileDialog");

        // Fixed display (SPEC Optimization Policy 1): enforce in code since
        // the tscn `pressed` value does not round-trip to ButtonPressed.
        _nearestCheck.ButtonPressed = true;

        GetNode<Button>("Main/PathRow/BrowseButton").Pressed += () => _fileDialog.PopupCentered();
        _fileDialog.DirSelected += dir => _pathEdit.Text = dir;
        GetNode<Button>("Main/CacheButtons/ApplyButton").Pressed += OnApplyPressed;
        GetNode<Button>("Main/CacheButtons/ClearButton").Pressed += OnClearPressed;

        Refresh();
    }

    private void Refresh()
    {
        if (_pathEdit == null) return; // _Ready has not run yet.
        _errorLabel.Text = "";
        if (_state is null)
        {
            _pathEdit.Text = CacheStore.DefaultDir;
            _statsLabel.Text = "Cache: — (no state bound)";
            return;
        }
        _pathEdit.Text = _state.CacheStore.Dir;
        _refreshing = true;
        _memorySpin.Value = _state.Channels.BudgetBytes / Gb;
        _refreshing = false;
        RefreshStats();
    }

    private const double Gb = 1024.0 * 1024 * 1024;

    private void OnMemoryChanged(double gb)
    {
        if (_refreshing || _state is null) return;
        _state.Channels.BudgetBytes = (long)(gb * Gb);
        RefreshStats();
    }

    private void RefreshStats()
    {
        if (_state is null || _statsLabel == null) return;
        var (files, bytes) = _state.CacheStore.Stats();
        _statsLabel.Text = $"Cache: {files} files, {FormatBytes(bytes)} in '{_state.CacheStore.Dir}'";
        _memoryStats.Text = $"In memory: {_state.Channels.Count} blocks, " +
            $"{FormatBytes(_state.Channels.TotalBytes)}";
    }

    private void OnApplyPressed()
    {
        if (_state is null)
        {
            _errorLabel.Text = "No state bound.";
            return;
        }
        string path = _pathEdit.Text.Trim();
        if (!_state.CacheStore.TrySetDir(path))
        {
            _errorLabel.Text = "Enter a cache directory path first.";
            return;
        }
        // Ensure the new directory exists.
        if (!_state.CacheStore.Ensure())
            _errorLabel.Text = $"Cannot create directory: {_state.CacheStore.LastError}";
        else
            RefreshStats();
    }

    private void OnClearPressed()
    {
        if (_state is null)
        {
            _errorLabel.Text = "No state bound.";
            return;
        }
        int deleted = _state.CacheStore.Clear();
        if (_state.CacheStore.LastError is string err)
            _errorLabel.Text = $"Clear finished with an error: {err}";
        RefreshStats();
        _statsLabel.Text += $" (cleared {deleted})";
    }

    private static string FormatBytes(long bytes) =>
        bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
            < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            _ => $"{bytes / Gb:F2} GB",
        };
}
