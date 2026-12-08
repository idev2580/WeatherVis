using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Loads channel data when a cell needs it (A-13): whenever the cells'
/// selections change, the channels whose data is not in the store are read
/// (or computed) on a worker behind the loading popup (A-15) and committed
/// on the main thread. On cancel or error, every cell still missing data
/// goes back to the last selection that was fully loaded (A-15: cancel keeps
/// the previous state), or to empty when that data is gone too.
/// </summary>
public sealed class ChannelLoadCoordinator
{
    private readonly AppState _state;
    private readonly JobRunner _jobs;
    private readonly Func<IZarrReader> _readerFactory;
    private readonly Node _host;
    private List<ChannelSelection?> _lastGood = new();
    private bool _running;
    private bool _pending;

    public ChannelLoadCoordinator(AppState state, JobRunner jobs, Func<IZarrReader> readerFactory, Node host)
    {
        _state = state;
        _jobs = jobs;
        _readerFactory = readerFactory;
        _host = host;
        _state.CellSelectionsChanged += (_, _) => Kick();
        _state.LoadChanged += (_, _) => Kick();
    }

    /// <summary>True while a channel load is queued or running (smoke tests wait on it).</summary>
    public bool IsBusy => _running || _pending;

    private async void Kick()
    {
        if (_running)
        {
            _pending = true;
            return;
        }
        _running = true;
        try
        {
            do
            {
                _pending = false;
                // Let a job that is finishing (e.g. Load) release the runner.
                while (_jobs.IsBusy)
                    await _host.ToSignal(_host.GetTree(), SceneTree.SignalName.ProcessFrame);
                await LoadMissing();
            } while (_pending);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task LoadMissing()
    {
        var missing = _state.SelectionsMissingData();
        if (missing.Count == 0)
        {
            _lastGood = _state.CellSelections.ToList();
            return;
        }
        var factory = _readerFactory;
        try
        {
            var slices = await _jobs.RunAsync("Loading channel data", "Preparing",
                (ct, progress) => _state.PrepareChannels(missing, factory, ct, progress));
            _state.CommitChannels(slices);
            if (_state.SelectionsMissingData().Count == 0)
                _lastGood = _state.CellSelections.ToList();
        }
        catch (OperationCanceledException)
        {
            Revert();
        }
        catch (Exception e)
        {
            Revert();
            ShowError(e.Message);
        }
    }

    /// <summary>Puts cells without data back to their last fully loaded selection.</summary>
    private void Revert()
    {
        for (int i = 0; i < _state.CellSelections.Count; i++)
        {
            if (_state.CellSelections[i] is not ChannelSelection sel) continue;
            if (_state.DisplayKeys(sel).All(_state.Channels.Contains)) continue;
            var previous = i < _lastGood.Count ? _lastGood[i] : null;
            if (previous is not null && !_state.DisplayKeys(previous).All(_state.Channels.Contains))
                previous = null;
            _state.TrySetCellSelection(i, previous);
        }
    }

    private void ShowError(string message)
    {
        var dialog = new AcceptDialog { Title = "Channel load failed", DialogText = message };
        _host.AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
