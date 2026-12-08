using System;
using System.Collections.Generic;
using Godot;

namespace WeatherVisGodot.UI;

/// <summary>
/// 시각 기반 시간 바(A-23). 현재 바와 관측 바가 같은 시간축(<see cref="AxisMin"/>~
/// <see cref="AxisMax"/>)을 쓰므로 두 손잡이 사이 거리가 곧 리드다. 눈금은
/// <see cref="Ticks"/>(현재 바 = 프레임 시각, 관측 바 = 초기화 시각)에만 찍고, 드래그하면
/// 가장 가까운 눈금으로 스냅해 <see cref="Picked"/>를 낸다. hover하면 그 눈금의 시각을
/// 툴팁으로 보여 준다. 상태는 갖지 않는다(TopBar가 PlaybackState에 전달).
/// </summary>
public partial class TimeAxisBar : Control
{
    /// <summary>눈금이 이보다 많으면 서로 붙어 보이므로 그리지 않는다.</summary>
    public const int MaxTicks = 400;

    private const float Pad = 9f;        // 손잡이 반지름만큼 양끝 여백
    private const float TrackHeight = 6f;
    private const float HandleRadius = 7f;

    private double[] _ticks = Array.Empty<double>();
    private double _value = double.NaN;
    private bool _dragging;

    /// <summary>눈금 시각을 사용자에게 보여 줄 문자열로 바꾼다(툴팁).</summary>
    public Func<double, string>? TimeText { get; set; }

    /// <summary>드래그·클릭으로 눈금 시각을 골랐을 때.</summary>
    public event Action<double>? Picked;

    public double AxisMin { get; private set; }
    public double AxisMax { get; private set; }
    public IReadOnlyList<double> Ticks => _ticks;
    public double Value => _value;

    public Color Accent { get; set; } = new(0.36f, 0.62f, 1f);
    public bool Editable { get; set; } = true;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(0, 22);
        MouseDefaultCursorShape = CursorShape.PointingHand;
        TooltipText = " "; // 실제 내용은 _GetTooltip
    }

    /// <summary>축 범위·눈금·손잡이 위치를 한 번에 설정한다.</summary>
    public void Configure(double axisMin, double axisMax, IReadOnlyList<double> ticks, double value)
    {
        AxisMin = axisMin;
        AxisMax = axisMax;
        _ticks = new double[ticks.Count];
        for (int i = 0; i < ticks.Count; i++) _ticks[i] = ticks[i];
        _value = value;
        QueueRedraw();
    }

    /// <summary>시각 → 로컬 x.</summary>
    public float XOf(double time)
    {
        double span = AxisMax - AxisMin;
        double r = span <= 0 || double.IsNaN(span) ? 0 : (time - AxisMin) / span;
        return Pad + (float)Math.Clamp(r, 0, 1) * Math.Max(1f, Size.X - 2 * Pad);
    }

    /// <summary>로컬 x에 가장 가까운 눈금 시각(눈금이 없으면 NaN).</summary>
    public double NearestTick(float x)
    {
        if (_ticks.Length == 0) return double.NaN;
        double best = _ticks[0];
        float bestDist = float.PositiveInfinity;
        foreach (double t in _ticks)
        {
            float d = Math.Abs(XOf(t) - x);
            if (d < bestDist) { bestDist = d; best = t; }
        }
        return best;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (!Editable) return;
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                _dragging = b.Pressed;
                if (b.Pressed) PickAt(b.Position.X);
                AcceptEvent();
                break;
            case InputEventMouseMotion m when _dragging:
                PickAt(m.Position.X);
                AcceptEvent();
                break;
        }
    }

    private void PickAt(float x)
    {
        double t = NearestTick(x);
        if (double.IsNaN(t) || t == _value) return;
        Picked?.Invoke(t);
    }

    public override string _GetTooltip(Vector2 atPosition)
    {
        double t = NearestTick(atPosition.X);
        return double.IsNaN(t) || TimeText is null ? "" : TimeText(t);
    }

    public override void _Draw()
    {
        float y = Size.Y / 2f;
        float x0 = Pad, x1 = Math.Max(Pad + 1, Size.X - Pad);
        DrawRect(new Rect2(x0, y - TrackHeight / 2, x1 - x0, TrackHeight), new Color(0.26f, 0.3f, 0.37f));
        if (_ticks.Length is > 0 and <= MaxTicks)
            foreach (double t in _ticks)
            {
                float x = XOf(t);
                DrawLine(new Vector2(x, y + TrackHeight / 2 + 1), new Vector2(x, y + TrackHeight / 2 + 5),
                    new Color(0.55f, 0.6f, 0.68f), 1f);
            }
        if (double.IsNaN(_value)) return;
        float hx = XOf(_value);
        DrawRect(new Rect2(x0, y - TrackHeight / 2, hx - x0, TrackHeight), Accent with { A = 0.75f });
        var fill = Editable ? Accent : Accent.Darkened(0.4f);
        DrawCircle(new Vector2(hx, y), HandleRadius, fill);
        DrawArc(new Vector2(hx, y), HandleRadius, 0, MathF.Tau, 24, new Color(0.9f, 0.95f, 1f), 1.5f);
    }
}
