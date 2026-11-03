using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Playback timeline over the union of loaded valid times (pure C#, no Godot
/// dependency so the regression harness can drive it directly).
///
/// Frame advance is caller-driven: the Godot TopBar ticks <see cref="Update"/>
/// from <c>_Process</c> while <see cref="IsPlaying"/>. Every state change
/// (frame, play/pause, repeat, lead, frame list) raises <see cref="Changed"/>
/// so all visualizations stay in sync from a single event.
/// </summary>
public sealed class PlaybackState
{
    private double[] _frames = Array.Empty<double>();
    private int _current;
    private long[] _leadOptions = Array.Empty<long>();
    private long _selectedLead;
    private double _accumSec;

    /// <summary>Raised for any state change (frame, play, repeat, lead, frames).</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<double> Frames => _frames;
    public int FrameCount => _frames.Length;
    public int CurrentIndex => _current;

    /// <summary>Valid time of the current frame (NaN when nothing is loaded).</summary>
    public double CurrentTime => _frames.Length == 0 ? double.NaN : _frames[_current];

    public bool IsPlaying { get; private set; }
    public bool Repeat { get; private set; }

    /// <summary>Seconds per frame while playing. Default 0.5s.</summary>
    public double StepIntervalSec { get; set; } = 0.5;

    /// <summary>Loaded prediction lead options (hours). Empty when no forecast is loaded.</summary>
    public IReadOnlyList<long> LeadOptions => _leadOptions;

    public long SelectedLeadHours => _selectedLead;
    public bool HasLeadChoice => _leadOptions.Length > 0;

    /// <summary>Replaces the timeline (sorted, de-duplicated). Resets the frame and stops.</summary>
    public void SetFrames(IEnumerable<double> validTimes)
    {
        _frames = validTimes.Distinct().OrderBy(v => v).ToArray();
        _current = 0;
        _accumSec = 0;
        if (_frames.Length == 0) IsPlaying = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces the lead options. Keeps the preferred lead when still available.</summary>
    public void SetLeadOptions(IEnumerable<long> leads, long? preferred = null)
    {
        _leadOptions = leads.Distinct().OrderBy(v => v).ToArray();
        if (_leadOptions.Length == 0)
        {
            _selectedLead = 0;
        }
        else if (preferred.HasValue && _leadOptions.Contains(preferred.Value))
        {
            _selectedLead = preferred.Value;
        }
        else if (!_leadOptions.Contains(_selectedLead))
        {
            _selectedLead = _leadOptions[0];
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects a loaded lead. Returns false when the lead is not available.</summary>
    public bool SelectLead(long hours)
    {
        if (_leadOptions.Length == 0 || !_leadOptions.Contains(hours)) return false;
        if (_selectedLead == hours) return true;
        _selectedLead = hours;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Moves to a frame (clamped). Returns true when the frame changed.</summary>
    public bool SetFrame(int index)
    {
        if (_frames.Length == 0) return false;
        int clamped = Math.Clamp(index, 0, _frames.Length - 1);
        if (clamped == _current) return false;
        _current = clamped;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void GoFirst() => SetFrame(0);
    public void GoLast() => SetFrame(_frames.Length - 1);

    /// <summary>Steps one frame back (wraps when repeating). Returns true when moved.</summary>
    public bool StepPrev()
    {
        if (_frames.Length == 0) return false;
        if (_current > 0) return SetFrame(_current - 1);
        if (Repeat && _frames.Length > 1) return SetFrame(_frames.Length - 1);
        return false;
    }

    /// <summary>
    /// Steps one frame forward (wraps when repeating, stops at the end otherwise).
    /// Returns true when the frame moved.
    /// </summary>
    public bool StepNext()
    {
        if (_frames.Length == 0) return false;
        if (_current < _frames.Length - 1) return SetFrame(_current + 1);
        if (Repeat && _frames.Length > 1)
        {
            _current = 0;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        if (IsPlaying)
        {
            IsPlaying = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return false;
    }

    public void SetPlaying(bool playing)
    {
        if (_frames.Length == 0) playing = false;
        if (IsPlaying == playing) return;
        IsPlaying = playing;
        if (playing) _accumSec = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void TogglePlay() => SetPlaying(!IsPlaying);

    public void SetRepeat(bool repeat)
    {
        if (Repeat == repeat) return;
        Repeat = repeat;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Advances the timeline by wall-clock time (called from TopBar._Process).
    /// Returns true when the frame moved this call.
    /// </summary>
    public bool Update(double deltaSec)
    {
        if (!IsPlaying || _frames.Length == 0 || StepIntervalSec <= 0) return false;
        _accumSec += deltaSec;
        int steps = (int)(_accumSec / StepIntervalSec);
        if (steps <= 0) return false;
        _accumSec -= steps * StepIntervalSec;
        bool moved = false;
        bool stopped = false;
        for (int i = 0; i < steps; i++)
        {
            if (_current < _frames.Length - 1) { _current++; moved = true; }
            else if (Repeat) { _current = 0; moved = true; }
            else { IsPlaying = false; _accumSec = 0; stopped = true; break; }
        }
        if (moved || stopped) Changed?.Invoke(this, EventArgs.Empty);
        return moved;
    }
}
