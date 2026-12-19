using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using ChineseChess.Core;

namespace ChineseChess.App.Views;

/// <summary>棋盘两套配色（浅色 / 深色）。集中定义，避免散落在 Render 里。</summary>
internal sealed record BoardPalette(
    Color Grid, Color Muted, Color Text, Color Red, Color Black, Color Accent,
    Color LastMoveFrom, Color LastMoveTo, Color Hint, Color PieceBackground, Color CheckOverlay,
    Color Inspect)
{
    public static readonly BoardPalette Light = new(
        Color.Parse("#8A7A66"), Color.Parse("#F0E6D2"), Color.Parse("#5C4A38"),
        Color.Parse("#C62828"), Color.Parse("#212121"), Color.Parse("#1976D2"),
        Color.Parse("#9E9E9E"), Color.Parse("#EF6C00"), Color.Parse("#2E7D32"),
        Colors.White, Color.Parse("#33C62828"),
        Color.Parse("#8E24AA"));

    public static readonly BoardPalette Dark = new(
        Color.Parse("#6B5F52"), Color.Parse("#2B2622"), Color.Parse("#CBBFAF"),
        Color.Parse("#EF5350"), Color.Parse("#E0DCD6"), Color.Parse("#64B5F6"),
        Color.Parse("#757575"), Color.Parse("#FFB74D"), Color.Parse("#81C784"),
        Color.Parse("#3A332D"), Color.Parse("#66EF5350"),
        Color.Parse("#CE93D8"));
}

/// <summary>
/// 矢量棋盘控件：BoardView : Control，Render(DrawingContext) 分层绘制。
/// 100–200% DPI 清晰；对局/复盘/闯关/自由摆棋四处复用。
/// </summary>
public sealed class BoardView : Control
{
    public static readonly StyledProperty<BoardRenderState?> StateProperty =
        AvaloniaProperty.Register<BoardView, BoardRenderState?>(nameof(State));

    public static readonly StyledProperty<Action<int>?> CellClickedProperty =
        AvaloniaProperty.Register<BoardView, Action<int>?>(nameof(CellClicked));

    /// <summary>拖拽落子回调（起点, 终点）。只在 <see cref="AllowDrag"/> 为 true 时触发。
    /// 用元组而不是两个参数：Avalonia 编译绑定要求回调方法只能有 0 或 1 个参数。</summary>
    public static readonly StyledProperty<Action<(int From, int To)>?> DragDroppedProperty =
        AvaloniaProperty.Register<BoardView, Action<(int From, int To)>?>(nameof(DragDropped));

    /// <summary>是否允许按住拖动（推演模式用）。真实对局保持点选，不开拖拽。</summary>
    public static readonly StyledProperty<bool> AllowDragProperty =
        AvaloniaProperty.Register<BoardView, bool>(nameof(AllowDrag));

    public BoardRenderState? State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public Action<int>? CellClicked
    {
        get => GetValue(CellClickedProperty);
        set => SetValue(CellClickedProperty, value);
    }

    public Action<(int From, int To)>? DragDropped
    {
        get => GetValue(DragDroppedProperty);
        set => SetValue(DragDroppedProperty, value);
    }

    public bool AllowDrag
    {
        get => GetValue(AllowDragProperty);
        set => SetValue(AllowDragProperty, value);
    }

    // 拖拽状态：按下时的格与像素位置；位移超过阈值才算拖拽，否则松手仍按点击处理。
    private int _pressIndex = -1;
    private Point _pressPoint;
    private bool _dragging;
    private int _dragTarget = -1;

    /// <summary>拖拽阈值（像素）：小于它视为点击，避免手抖把点选变成拖拽。</summary>
    private const double DragThreshold = 6;

    // State 变化必须触发 Render()，否则走子/悔棋/复盘高亮后棋盘图像静止不动。
    // ActualThemeVariant 也要触发：深色 / 浅色切换后棋盘配色必须立刻跟随。
    public BoardView()
    {
        // 主题切换后棋盘配色必须立刻跟随。Avalonia 12 的 ActualThemeVariant 是只读派生属性，
        // 变更通过 ActualThemeVariantChanged 事件通知，这里订阅它来触发重绘。
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    static BoardView() => AffectsRender<BoardView>(StateProperty);

    private double CellSize => Math.Min(Bounds.Width / 9.0, Bounds.Height / 10.0);
    private double OriginX => (Bounds.Width - CellSize * 8) / 2;
    private double OriginY => (Bounds.Height - CellSize * 9) / 2;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = CellSize;
        if (size <= 0) return;

        // 棋盘配色是产品视觉的一部分，不跟 Arc 令牌走；但深色模式下不能仍是亮米色底，所以按主题变体分两套。
        // 色值集中在 BoardPalette，避免深色主题新增/调整时漏改某处。
        var palette = ActualThemeVariant == ThemeVariant.Dark ? BoardPalette.Dark : BoardPalette.Light;
        var gridBrush = new SolidColorBrush(palette.Grid);
        var mutedBrush = new SolidColorBrush(palette.Muted);
        var textBrush = new SolidColorBrush(palette.Text);
        var redBrush = new SolidColorBrush(palette.Red);
        var blackBrush = new SolidColorBrush(palette.Black);
        var accentBrush = new SolidColorBrush(palette.Accent);
        var lastMoveFromBrush = new SolidColorBrush(palette.LastMoveFrom);
        var lastMoveToBrush = new SolidColorBrush(palette.LastMoveTo);
        var hintBrush = new SolidColorBrush(palette.Hint);
        // 查看对方走法用独立紫色：既不是己方选中的蓝，也不是可吃目标的蓝环，孩子一眼能分清「这是他能走的」。
        // 色值归 BoardPalette 统一管理，深色主题用更亮的浅紫以保证对比度。
        var inspectBrush = new SolidColorBrush(palette.Inspect);
        var pieceBg = new SolidColorBrush(palette.PieceBackground);
        var checkOverlay = new SolidColorBrush(palette.CheckOverlay);

        var state = State;
        if (state is null) return;

        // 1. 棋盘底。推演模式用醒目的浅蓝底 + 外框，和真实对局一眼区分。
        var boardBrush = state.IsTrialMode
            ? new SolidColorBrush(Color.Parse("#DCEBF7"))
            : mutedBrush;
        context.FillRectangle(boardBrush, new Rect(OriginX - size * 0.5, OriginY - size * 0.5, size * 9, size * 10));
        if (state.IsTrialMode)
        {
            // 外边框：提示「现在是在试走」。
            context.DrawRectangle(null, new Pen(accentBrush, 3),
                new Rect(OriginX - size * 0.5 + 1.5, OriginY - size * 0.5 + 1.5, size * 9 - 3, size * 10 - 3));
        }

        // 2. 格线
        var pen = new Pen(gridBrush, 1);
        for (var r = 0; r < 10; r++)
            context.DrawLine(pen, new Point(OriginX, OriginY + r * size), new Point(OriginX + 8 * size, OriginY + r * size));
        for (var c = 0; c < 9; c++)
        {
            if (c == 0 || c == 8)
            {
                context.DrawLine(pen, new Point(OriginX + c * size, OriginY), new Point(OriginX + c * size, OriginY + 9 * size));
            }
            else
            {
                context.DrawLine(pen, new Point(OriginX + c * size, OriginY), new Point(OriginX + c * size, OriginY + 4 * size));
                context.DrawLine(pen, new Point(OriginX + c * size, OriginY + 5 * size), new Point(OriginX + c * size, OriginY + 9 * size));
            }
        }

        // 九宫斜线
        foreach (var (top, side) in new[] { (0, 3), (7, 3) })
        {
            context.DrawLine(pen, new Point(OriginX + side * size, OriginY + top * size), new Point(OriginX + (side + 2) * size, OriginY + (top + 2) * size));
            context.DrawLine(pen, new Point(OriginX + (side + 2) * size, OriginY + top * size), new Point(OriginX + side * size, OriginY + (top + 2) * size));
        }

        // 楚河汉界
        var riverType = new Typeface("Microsoft YaHei UI, Microsoft YaHei, SimHei, Segoe UI");
        DrawCenteredText(context, "楚  河", new Point(OriginX + 2 * size, OriginY + 4.5 * size), size * 0.5, textBrush, riverType);
        DrawCenteredText(context, "汉  界", new Point(OriginX + 6 * size, OriginY + 4.5 * size), size * 0.5, textBrush, riverType);

        // 3. 高亮层：选中 / 合法点 / 上一步 / 将军 / 复盘三层
        if (state.LastMove is { } last)
        {
            // 刚走过的棋子：起点灰色、终点醒目橙色，让「对方走了哪一步」一眼可见。
            DrawSquare(context, last.From, size, new Pen(lastMoveFromBrush, 2));
            DrawSquare(context, last.To, size, new Pen(lastMoveToBrush, 3));
        }
        // 推演模式：最近一手试走用虚线框，和真实对局的实线 LastMove 区分。
        if (state.IsTrialMode && state.TrialLastMove is { } trial)
        {
            var p = Position(trial.To, size);
            context.DrawRectangle(null, new Pen(lastMoveToBrush, 2, DashStyle.Dash),
                new Rect(p.X - size * 0.45, p.Y - size * 0.45, size * 0.9, size * 0.9));
        }
        // 提示着法的方框画在高亮层；圆环在棋子之后叠加（见下方），避免被棋子盖住。
        if (state.HintMove is { } hint)
            DrawSquare(context, hint.To, size, new Pen(hintBrush, 3));
        if (state.Selected >= 0) DrawSquare(context, state.Selected, size, new Pen(accentBrush, 3));
        foreach (var t in state.LegalTargets)
        {
            // 空格画落点圆点；可吃目标的圆环必须等棋子画完再叠加，否则会被棋子盖住看不见。
            if (t < 0 || t >= state.Cells.Length || state.Cells[t] != 0) continue;
            var pos = Position(t, size);
            context.DrawEllipse(accentBrush, null, pos, size * 0.13, size * 0.13);
        }
        // 拖拽中的目标格：半透明高亮，松手前就能看到会落到哪。
        if (_dragging && _dragTarget >= 0)
        {
            var dp = Position(_dragTarget, size);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#551976D2")),
                new Rect(dp.X - size * 0.45, dp.Y - size * 0.45, size * 0.9, size * 0.9));
        }
        // 查看对方走法：虚线圆环 + 虚线选中框，和己方选中的蓝色实线明显区分。
        // 落点是空格画小虚线圆，有子（对方自己的子或玩家的子）画包住棋子的虚线环。
        if (state.Inspected >= 0)
        {
            DrawSquare(context, state.Inspected, size, new Pen(inspectBrush, 3, DashStyle.Dash));
            foreach (var t in state.InspectTargets)
            {
                if (t < 0 || t >= state.Cells.Length) continue;
                var ip = Position(t, size);
                var ir = state.Cells[t] == 0 ? size * 0.13 : size * 0.48;
                context.DrawEllipse(null, new Pen(inspectBrush, 2, DashStyle.Dash), ip, ir, ir);
            }
        }
        foreach (var s in state.ThreatSquares) DrawSquare(context, s, size, new Pen(lastMoveToBrush, 2));
        foreach (var s in state.SuggestedSquares) DrawEllipseOutline(context, s, size, hintBrush);
        if (state.CheckedKing >= 0)
        {
            var p = Position(state.CheckedKing, size);
            context.FillRectangle(checkOverlay, new Rect(p.X - size * 0.5, p.Y - size * 0.5, size, size));
        }

        // 4. 棋子
        for (var i = 0; i < 90; i++)
        {
            var value = state.Cells[i];
            if (value == 0) continue;
            var pos = Position(i, size);
            var r = size * 0.43;
            var isRed = value > 0;
            var edge = isRed ? redBrush : blackBrush;
            context.DrawEllipse(pieceBg, new Pen(edge, 2), pos, r, r);
            // 红双圈 / 黑单圈
            if (isRed) context.DrawEllipse(null, new Pen(edge, 1), pos, r - size * 0.08, r - size * 0.08);

            // 可吃目标：在棋子之上叠加醒目的圆环 + 角标，避免被棋子盖住看不见。
            if (state.LegalTargets.Contains(i))
            {
                context.DrawEllipse(null, new Pen(accentBrush, 3), pos, r + size * 0.05, r + size * 0.05);
                // 四角小尖角，进一步强调「这个子能吃」
                var d = r + size * 0.10;
                var tick = new Pen(accentBrush, 3);
                foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                {
                    context.DrawLine(tick,
                        new Point(pos.X + dx * d, pos.Y + dy * d),
                        new Point(pos.X + dx * (d + size * 0.06), pos.Y + dy * (d + size * 0.06)));
                }
            }

            var text = new FormattedText(Piece.NameOf(value), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, riverType, size * 0.56, edge);
            context.DrawText(text, new Point(pos.X - text.Width / 2, pos.Y - text.Height / 2));
        }

        // 提示起点圆环：棋子画完后叠加，绿色包住要走的棋子。
        if (state.HintMove is { } hintMove)
        {
            var from = Position(hintMove.From, size);
            context.DrawEllipse(null, new Pen(hintBrush, 3), from, size * 0.48, size * 0.48);
        }
    }

    private static void DrawCenteredText(DrawingContext ctx, string text, Point center, double fontSize, IBrush brush, Typeface typeface)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, fontSize, brush);
        ctx.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private Point Position(int index, double size)
        => new(OriginX + Board.ColOf(index) * size, OriginY + Board.RowOf(index) * size);

    private void DrawSquare(DrawingContext ctx, int index, double size, Pen pen)
    {
        var p = Position(index, size);
        ctx.DrawRectangle(null, pen, new Rect(p.X - size * 0.45, p.Y - size * 0.45, size * 0.9, size * 0.9));
    }

    private void DrawEllipseOutline(DrawingContext ctx, int index, double size, IBrush brush)
    {
        var p = Position(index, size);
        ctx.DrawEllipse(null, new Pen(brush, 2), p, size * 0.43, size * 0.43);
    }

    /// <summary>把像素坐标换算成棋盘格下标；不在棋盘上返回 -1。</summary>
    private int IndexAt(Point pos, double size)
    {
        if (size <= 0) return -1;
        var col = (int)Math.Round((pos.X - OriginX) / size);
        var row = (int)Math.Round((pos.Y - OriginY) / size);
        if (!Board.InBoard(row, col)) return -1;
        if (Math.Abs(pos.X - (OriginX + col * size)) > size * 0.5 ||
            Math.Abs(pos.Y - (OriginY + row * size)) > size * 0.5) return -1;
        return Board.Index(row, col);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (State is not { IsInteractive: true }) return;
        var pos = e.GetPosition(this);
        var index = IndexAt(pos, CellSize);
        if (index < 0) return;

        if (AllowDrag)
        {
            // 拖拽模式：先记录按下位置，是否构成拖拽由后续位移决定。
            _pressIndex = index;
            _pressPoint = pos;
            _dragging = false;
            _dragTarget = -1;
            e.Handled = true;
            return;
        }

        CellClicked?.Invoke(index);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!AllowDrag || _pressIndex < 0 || State is not { IsInteractive: true }) return;
        var pos = e.GetPosition(this);
        if (!_dragging)
        {
            var dx = pos.X - _pressPoint.X;
            var dy = pos.Y - _pressPoint.Y;
            if (dx * dx + dy * dy < DragThreshold * DragThreshold) return;
            _dragging = true;
        }
        var target = IndexAt(pos, CellSize);
        if (target != _dragTarget)
        {
            _dragTarget = target;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!AllowDrag || _pressIndex < 0) return;
        var from = _pressIndex;
        var wasDragging = _dragging;
        var to = _dragTarget >= 0 ? _dragTarget : IndexAt(e.GetPosition(this), CellSize);
        _pressIndex = -1;
        _dragging = false;
        _dragTarget = -1;
        InvalidateVisual();

        if (wasDragging && to >= 0)
        {
            DragDropped?.Invoke((from, to));
            e.Handled = true;
            return;
        }
        // 没拖起来（只是点了一下）：仍按点击处理，选中 / 落子逻辑与真实对局一致。
        if (State is { IsInteractive: true }) CellClicked?.Invoke(from);
        e.Handled = true;
    }
}
