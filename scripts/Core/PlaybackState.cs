using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>예보 재생 모드(A-23, A-27).</summary>
public enum PlaybackMode
{
    /// <summary>리드 고정: 각 시각을 "N시간 전에 시작한 예보"로 본다. 두 바가 함께 움직인다.</summary>
    LeadFixed,

    /// <summary>예보 고정: 예보 하나를 첫 리드부터 재생한다. 관측 바는 멈춘다.</summary>
    InitFixed,
}

/// <summary>
/// Load 결과로 정해지는 재생 재료(A-27). 시각은 공통 시간축(hours since 1959-01-01)이다.
/// </summary>
/// <param name="Frames">현재 바의 프레임.</param>
/// <param name="InitTimes">관측 바에서 고를 수 있는 예보 시작 시각. 비면 GT만 있는 것.</param>
/// <param name="Mode">재생 모드.</param>
/// <param name="Init">예보 고정의 예보 시작 시각.</param>
/// <param name="LeadHours">리드 고정의 리드.</param>
/// <param name="Focus">현재 바를 둘 시각(NaN이면 첫 프레임).</param>
public sealed record PlaybackTimeline(
    IReadOnlyList<double> Frames,
    IReadOnlyList<double> InitTimes,
    PlaybackMode Mode = PlaybackMode.InitFixed,
    double Init = double.NaN,
    long LeadHours = 0,
    double Focus = double.NaN)
{
    public static readonly PlaybackTimeline Empty = new(Array.Empty<double>(), Array.Empty<double>());

    public static PlaybackTimeline From(LoadOutcome o) =>
        new(o.Frames ?? Array.Empty<double>(), o.InitCandidates ?? Array.Empty<double>(),
            o.Mode, o.Init, o.LeadHours, o.Request?.Focus ?? double.NaN);
}

/// <summary>다시 올려야 하는 재생 변경(A-27): 모드, 예보 고정의 예보, 리드 고정의 리드, 현재 바 위치.</summary>
public sealed record PlaybackChange(PlaybackMode Mode, double? Init, long LeadHours, double Focus);

/// <summary>
/// 재생 상태(순수 C#, 회귀 하니스가 직접 구동). 시간 바가 두 개다(A-23).
/// <list type="bullet">
/// <item>현재 바: GT와 예보장 자체의 시각(<see cref="Frames"/>, <see cref="CurrentIndex"/>).</item>
/// <item>관측 바: 예보가 시작한 시각(<see cref="ObsTime"/>).</item>
/// </list>
/// 리드 = 현재 − 관측. 모드마다 메모리에 올리는 데이터가 달라서(A-27), 모드 전환과 예보 고정의
/// 예보 변경은 <see cref="ReloadRequested"/>로 다시 올리기를 요청하고, 상태는 그 결과가
/// <see cref="SetTimeline"/>으로 들어올 때 바뀐다. 리드 고정에서 관측 바를 옮기면 현재 바가 같은
/// 간격으로 따라간다(다시 올리지 않음). GT만 있으면 관측 바 없이 단순 재생한다. 프레임 진행은
/// TopBar가 <c>_Process</c>에서 <see cref="Update"/>로 구동하고, 모든 변경은 <see cref="Changed"/>로 알린다.
/// </summary>
public sealed class PlaybackState
{
    private PlaybackTimeline _timeline = PlaybackTimeline.Empty;
    private double[] _frames = Array.Empty<double>();
    private int _current;
    private double _accumSec;

    /// <summary>프레임·재생·반복·모드·관측 시각이 바뀌면 발생.</summary>
    public event EventHandler? Changed;

    /// <summary>모드 전환이나 예보 변경으로 데이터를 다시 올려야 할 때 발생(A-27).</summary>
    public event EventHandler<PlaybackChange>? ReloadRequested;

    public PlaybackTimeline Timeline => _timeline;
    public IReadOnlyList<double> Frames => _frames;
    public int FrameCount => _frames.Length;
    public int CurrentIndex => _current;

    /// <summary>현재 바의 시각(아무것도 없으면 NaN).</summary>
    public double CurrentTime => _frames.Length == 0 ? double.NaN : _frames[_current];

    public bool IsPlaying { get; private set; }
    public bool Repeat { get; private set; }

    /// <summary>재생 중 프레임당 초. 기본 0.5초(2 fps).</summary>
    public double StepIntervalSec { get; set; } = 0.5;

    /// <summary>예보가 Load돼 있어 모드와 관측 바가 의미 있는지.</summary>
    public bool HasForecast => _timeline.InitTimes.Count > 0;

    public PlaybackMode Mode => _timeline.Mode;

    /// <summary>관측 바 시각(= 예보 시작 시각). 예보가 없거나 프레임이 없으면 NaN.</summary>
    public double ObsTime =>
        !HasForecast || _frames.Length == 0 ? double.NaN
        : Mode == PlaybackMode.InitFixed ? _timeline.Init
        : CurrentTime - _timeline.LeadHours;

    /// <summary>현재 프레임의 리드(시간, 현재 − 관측). 예보가 없으면 0.</summary>
    public long CurrentLeadHours => LeadAt(_current);

    /// <summary>프레임 i에서 예보가 보여 줄 리드(시간).</summary>
    public long LeadAt(int index)
    {
        if (!HasForecast || index < 0 || index >= _frames.Length) return 0;
        return Mode == PlaybackMode.InitFixed
            ? (long)Math.Round(_frames[index] - _timeline.Init)
            : _timeline.LeadHours;
    }

    /// <summary>모든 프레임의 리드(텍스처 한 장에 담길 범위).</summary>
    public IReadOnlyList<long> FrameLeads => Enumerable.Range(0, _frames.Length).Select(LeadAt).ToArray();

    /// <summary>프레임별 리드를 정하는 값. 같으면 프레임 이동은 레이어 전환만으로 충분하다.</summary>
    public string ViewKey =>
        !HasForecast ? "gt"
        : Mode == PlaybackMode.InitFixed ? $"init:{_timeline.Init:R}"
        : $"lead:{_timeline.LeadHours}";

    /// <summary>두 바가 함께 쓰는 시간축 범위.</summary>
    public double AxisMin { get; private set; } = double.NaN;
    public double AxisMax { get; private set; } = double.NaN;

    /// <summary>
    /// Load(또는 다시 올리기) 결과를 적용한다. 현재 바는 <see cref="PlaybackTimeline.Focus"/>에 가장
    /// 가까운 프레임(NaN이면 첫 프레임)이다. 재생 중이었으면 계속 재생한다.
    /// </summary>
    public void SetTimeline(PlaybackTimeline timeline)
    {
        _timeline = timeline with
        {
            Frames = Sorted(timeline.Frames),
            InitTimes = Sorted(timeline.InitTimes),
        };
        _frames = _timeline.Frames.ToArray();
        var all = _frames.Concat(_timeline.InitTimes).ToArray();
        AxisMin = all.Length == 0 ? double.NaN : all.Min();
        AxisMax = all.Length == 0 ? double.NaN : all.Max();
        _current = _frames.Length == 0 || double.IsNaN(_timeline.Focus) ? 0 : NearestIndex(_frames, _timeline.Focus);
        _accumSec = 0;
        if (_frames.Length == 0) IsPlaying = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>GT만 있는 단순 타임라인(예보 없음).</summary>
    public void SetFrames(IEnumerable<double> validTimes) =>
        SetTimeline(new PlaybackTimeline(validTimes.ToArray(), Array.Empty<double>(), PlaybackMode.LeadFixed));

    /// <summary>
    /// 모드 전환(토글). 모드마다 올리는 데이터가 달라 다시 올리기를 요청한다(A-27). 현재 시각은 유지한다.
    /// 리드 고정 → 예보 고정: 지금 관측 바의 예보를 고정한다.
    /// 예보 고정 → 리드 고정: 지금 리드(현재 − 관측)를 고정한다.
    /// </summary>
    public bool SetMode(PlaybackMode mode)
    {
        if (!HasForecast || _frames.Length == 0 || Mode == mode) return false;
        var change = mode == PlaybackMode.InitFixed
            ? new PlaybackChange(mode, ObsTime, 0, CurrentTime)
            : new PlaybackChange(mode, null, Math.Max(0, CurrentLeadHours), CurrentTime);
        ReloadRequested?.Invoke(this, change);
        return true;
    }

    public void ToggleMode() =>
        SetMode(Mode == PlaybackMode.InitFixed ? PlaybackMode.LeadFixed : PlaybackMode.InitFixed);

    /// <summary>
    /// 관측 바를 옮긴다(가장 가까운 예보 시작 시각에 스냅). 예보 고정이면 그 예보를 다시 올리고
    /// 현재 바는 그 예보의 첫 리드로 간다(A-26, A-27). 리드 고정이면 현재 바가 같은 간격으로 따라간다.
    /// </summary>
    public bool SetObsTime(double time)
    {
        if (!HasForecast || _frames.Length == 0 || double.IsNaN(time)) return false;
        double init = Nearest(_timeline.InitTimes, time);
        if (Mode == PlaybackMode.InitFixed)
        {
            if (Math.Abs(init - _timeline.Init) < 1e-6) return false;
            ReloadRequested?.Invoke(this, new PlaybackChange(PlaybackMode.InitFixed, init, 0, double.NaN));
            return true;
        }
        return SetFrame(NearestIndex(_frames, init + _timeline.LeadHours));
    }

    /// <summary>다시 올리기를 취소했을 때 UI가 이전 상태를 다시 그리도록 알린다.</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>현재 바를 프레임으로 옮긴다(범위로 고정). 바뀌었으면 true.</summary>
    public bool SetFrame(int index)
    {
        if (_frames.Length == 0) return false;
        int clamped = Math.Clamp(index, 0, _frames.Length - 1);
        if (clamped == _current) return false;
        _current = clamped;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>현재 바를 시각에 가장 가까운 프레임으로 옮긴다.</summary>
    public bool SetCurrentTime(double time) =>
        _frames.Length > 0 && !double.IsNaN(time) && SetFrame(NearestIndex(_frames, time));

    public void GoFirst() => SetFrame(0);
    public void GoLast() => SetFrame(_frames.Length - 1);

    /// <summary>한 프레임 뒤로(반복이면 끝으로 감음). 움직였으면 true.</summary>
    public bool StepPrev()
    {
        if (_frames.Length == 0) return false;
        if (_current > 0) return SetFrame(_current - 1);
        if (Repeat && _frames.Length > 1) return SetFrame(_frames.Length - 1);
        return false;
    }

    /// <summary>한 프레임 앞으로(반복이면 처음으로 감고, 아니면 끝에서 멈춤). 움직였으면 true.</summary>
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

    /// <summary>벽시계 시간만큼 진행(TopBar._Process에서 호출). 프레임이 움직였으면 true.</summary>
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

    private static double[] Sorted(IEnumerable<double> values) =>
        values.Where(v => !double.IsNaN(v)).Distinct().OrderBy(v => v).ToArray();

    private static int NearestIndex(IReadOnlyList<double> sorted, double value)
    {
        int best = 0;
        double bestDist = double.PositiveInfinity;
        for (int i = 0; i < sorted.Count; i++)
        {
            double d = Math.Abs(sorted[i] - value);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private static double Nearest(IReadOnlyList<double> sorted, double value) =>
        sorted[NearestIndex(sorted, value)];
}
