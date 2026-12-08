using System;
using Godot;

namespace WeatherVisGodot.UI;

/// <summary>
/// Word-style table-size picker for the screen split (item 5, A-18): a 4×4
/// grid of cells; hovering highlights the block from the top-left cell to
/// the hovered one and shows "rows × cols"; a click picks it. The current
/// split is outlined in a second color. Arrow keys + Enter work too.
/// The picker owns no state: it only raises <see cref="Picked"/>.
/// </summary>
public partial class SplitGridPicker : PopupPanel
{
    public const int Max = 4;
    private const float CellPx = 26f;
    private const float GapPx = 4f;

    private static readonly Color BaseColor = new(0.22f, 0.25f, 0.30f);
    private static readonly Color CurrentColor = new(0.32f, 0.40f, 0.52f);
    private static readonly Color HoverColor = new(0.36f, 0.62f, 1.00f);
    private static readonly Color HoverBorder = new(0.75f, 0.86f, 1.00f);

    private Control _grid = null!;
    private Label _label = null!;

    /// <summary>Raised with (rows, cols) when the user picks a block.</summary>
    public event Action<int, int>? Picked;

    /// <summary>The split outlined as current.</summary>
    public int CurrentRows { get; private set; } = 1;
    public int CurrentCols { get; private set; } = 1;

    /// <summary>Hovered block (0 = none).</summary>
    public int HoverRows { get; private set; }
    public int HoverCols { get; private set; }

    /// <summary>Text under the grid ("2 × 3").</summary>
    public string LabelText => _label.Text;

    public override void _Ready()
    {
        _grid = GetNode<Control>("Box/Grid");
        _label = GetNode<Label>("Box/SizeLabel");
        float side = Max * CellPx + (Max - 1) * GapPx;
        _grid.CustomMinimumSize = new Vector2(side, side);
        _grid.Draw += DrawGrid;
        _grid.GuiInput += OnGridInput;
        _grid.MouseExited += () => SetHover(0, 0);
        _grid.FocusMode = Control.FocusModeEnum.All;
        UpdateLabel();
    }

    /// <summary>Shows the picker under <paramref name="anchor"/> with the current split outlined.</summary>
    public void Open(Control anchor, int rows, int cols)
    {
        CurrentRows = rows;
        CurrentCols = cols;
        SetHover(rows, cols);
        var pos = anchor.GetScreenTransform() * new Vector2(0, anchor.Size.Y + 2);
        ResetSize();
        Popup(new Rect2I((Vector2I)pos.Round(), Vector2I.Zero));
        _grid.GrabFocus();
    }

    /// <summary>Block under a point in grid-local coordinates (1-based), or (0, 0).</summary>
    public static (int Rows, int Cols) CellAt(Vector2 local)
    {
        float pitch = CellPx + GapPx;
        if (local.X < 0 || local.Y < 0) return (0, 0);
        int c = (int)(local.X / pitch), r = (int)(local.Y / pitch);
        if (r >= Max || c >= Max) return (0, 0);
        return (r + 1, c + 1);
    }

    /// <summary>Center of a cell in grid-local coordinates (tests drive input with it).</summary>
    public static Vector2 CellCenter(int rows, int cols) =>
        new((cols - 1) * (CellPx + GapPx) + CellPx / 2, (rows - 1) * (CellPx + GapPx) + CellPx / 2);

    private void OnGridInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseMotion motion:
            {
                var (r, c) = CellAt(motion.Position);
                SetHover(r, c);
                break;
            }
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } click:
            {
                var (r, c) = CellAt(click.Position);
                if (r > 0) Pick(r, c);
                _grid.AcceptEvent();
                break;
            }
            case InputEventKey { Pressed: true } key:
            {
                int r = Math.Max(1, HoverRows), c = Math.Max(1, HoverCols);
                switch (key.Keycode)
                {
                    case Key.Up: r = Math.Max(1, r - 1); break;
                    case Key.Down: r = Math.Min(Max, r + 1); break;
                    case Key.Left: c = Math.Max(1, c - 1); break;
                    case Key.Right: c = Math.Min(Max, c + 1); break;
                    case Key.Enter or Key.KpEnter or Key.Space:
                        Pick(r, c);
                        _grid.AcceptEvent();
                        return;
                    default: return;
                }
                SetHover(r, c);
                _grid.AcceptEvent();
                break;
            }
        }
    }

    private void Pick(int rows, int cols)
    {
        Hide();
        Picked?.Invoke(rows, cols);
    }

    private void SetHover(int rows, int cols)
    {
        if (rows == HoverRows && cols == HoverCols) return;
        HoverRows = rows;
        HoverCols = cols;
        UpdateLabel();
        _grid.QueueRedraw();
    }

    private void UpdateLabel()
    {
        if (_label is null) return;
        _label.Text = HoverRows > 0
            ? $"{HoverRows} × {HoverCols}"
            : $"{CurrentRows} × {CurrentCols} (current)";
    }

    private void DrawGrid()
    {
        float pitch = CellPx + GapPx;
        for (int r = 0; r < Max; r++)
            for (int c = 0; c < Max; c++)
            {
                var rect = new Rect2(c * pitch, r * pitch, CellPx, CellPx);
                bool hovered = r < HoverRows && c < HoverCols;
                bool current = r < CurrentRows && c < CurrentCols;
                _grid.DrawRect(rect, hovered ? HoverColor : current ? CurrentColor : BaseColor);
                if (hovered) _grid.DrawRect(rect, HoverBorder, filled: false, width: 1f);
            }
        // The current split's outer border, visible even while hovering elsewhere.
        var cur = new Rect2(-2, -2, CurrentCols * pitch - GapPx + 4, CurrentRows * pitch - GapPx + 4);
        _grid.DrawRect(cur, CurrentColor.Lightened(0.35f), filled: false, width: 2f);
    }
}
