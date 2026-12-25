using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Router.Core;

namespace Router.Desktop;

/// <summary>独立的板坐标示意图。已有轨迹取 Planner 的刀心，候选按文件中的方向绘制。</summary>
public sealed class BridgeDiagram : FrameworkElement
{
    private Recipe? _board;
    private StreamGeometry _existing = new();
    private BridgeRow[] _rows = [];
    private BridgeRow? _focus;
    private readonly List<(Rect Box, int Index)> _labels = [];
    private double _zoom = 1, _scale;
    private Vector _pan;
    private Point _origin;
    private readonly Typeface _type = new("Microsoft YaHei UI");
    private static readonly Brush Existing = ColorBrush(98, 123, 150);
    private static readonly Brush Amber = ColorBrush(193, 101, 0);
    private static readonly Brush Blue = ColorBrush(21, 87, 235);
    private static readonly Brush Red = ColorBrush(182, 47, 40);
    private static readonly Brush Ink = ColorBrush(21, 40, 66);
    private static readonly Brush Mask = ColorBrush(227, 245, 240);
    internal event Action<int>? Picked;

    private static SolidColorBrush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal void SetBoard(Recipe board, CutBlock[] blocks)
    {
        if (board.Width is not (> 0 and <= 320) || board.Height is not (> 0 and <= 220) ||
            board.Marks.Length != 3 || board.ToolDiameter is not (>= .1 and <= 10))
            throw new InvalidDataException("请先检查板尺寸、三个 Mark 点和刀径。");
        _board = board;
        _existing = new();
        using (var graph = _existing.Open())
        {
            foreach (var block in blocks)
            {
                var path = block.BoardPath;
                graph.BeginFigure(new(path[0].X, path[0].Y), false, false);
                for (int i = 1; i < path.Length; i++) graph.LineTo(new(path[i].X, path[i].Y), true, false);
            }
        }
        _existing.Freeze();
        Fit();
    }

    internal void SetRows(BridgeRow[] rows)
    {
        _rows = rows;
        _labels.Clear();
        _focus = null;
        Fit();
    }

    internal void FocusCandidate(BridgeRow? row)
    {
        _focus = row;
        if (_zoom > 1 && row != null && _board != null)
        {
            var item = row.Candidate;
            _pan = new((_board.Width - item.From.X - item.To.X) * _scale / 2,
                (item.From.Y + item.To.Y - _board.Height) * _scale / 2);
        }
        InvalidateVisual();
    }

    internal void Fit()
    {
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var offset = e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2);
        double old = _zoom;
        _zoom = Math.Clamp(old * (e.Delta > 0 ? 1.25 : .8), 1, 12);
        _pan = _zoom == 1 ? default : offset + (_pan - offset) * (_zoom / old);
        InvalidateVisual();
        e.Handled = true;
    }

    private Point Map(XY p) => new(_origin.X + _scale * p.X, _origin.Y - _scale * p.Y);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var index = Hit(e.GetPosition(this));
        if (index >= 0) Picked?.Invoke(index);
    }

    internal int Hit(Point at)
    {
        foreach (var (box, index) in _labels)
            if (box.Contains(at)) return index;
        int best = -1;
        double distance = 12;
        for (int i = 0; i < _rows.Length; i++)
        {
            var item = _rows[i].Candidate;
            var a = Map(item.From);
            var v = Map(item.To) - a;
            var t = Math.Clamp((at - a) * v / Math.Max(v.LengthSquared, 1e-15), 0, 1);
            var length = (at - (a + t * v)).Length;
            if (length < distance) { distance = length; best = i; }
        }
        return best;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var board = _board;
        if (board == null || ActualWidth <= 80 || ActualHeight <= 60 || !(board.Width > 0 && board.Height > 0)) return;
        _scale = Math.Min((ActualWidth - 74) / board.Width, (ActualHeight - 52) / board.Height) * _zoom;
        double w = board.Width * _scale, h = board.Height * _scale;
        _pan.X = Math.Clamp(_pan.X, -w / 2, w / 2);
        _pan.Y = Math.Clamp(_pan.Y, -h / 2, h / 2);
        _origin = new Point((ActualWidth - w) / 2, (ActualHeight + h) / 2) + _pan;
        var frame = new Rect(Map(new(board.Width, board.Height)), _origin);
        dc.DrawRectangle(Mask, new Pen(ColorBrush(84, 151, 135), 1.4), frame);
        var grid = new Pen(ColorBrush(198, 226, 220), .8);
        for (int x = 20; x < board.Width; x += 20)
            dc.DrawLine(grid, Map(new(x, 0)), Map(new(x, board.Height)));
        for (int y = 20; y < board.Height; y += 20)
            dc.DrawLine(grid, Map(new(0, y)), Map(new(board.Width, y)));
        foreach (var box in board.Obstacles)
            dc.DrawRectangle(Brushes.MistyRose, new Pen(Red, 1.5),
                new Rect(Map(new(box.X, box.Y)), Map(new(box.X + box.Width, box.Y + box.Height))));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Label(string text, Brush brush) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _type, 12, brush, dpi);
        for (int i = 0; i < board.Marks.Length; i++)
        {
            var p = Map(board.Marks[i]);
            dc.DrawEllipse(Brushes.White, new Pen(Existing, 1.4), p, 5, 5);
            dc.DrawEllipse(Existing, null, p, 2, 2);
            dc.DrawText(Label(((char)('A' + i)).ToString(), Ink), p + new Vector(8, -9));
        }
        dc.DrawText(Label("0", Existing), _origin + new Vector(-12, 3));
        dc.DrawText(Label($"{board.Width} mm", Existing), new Point(frame.Right - 37, frame.Bottom + 3));
        dc.DrawText(Label($"{board.Height} mm", Existing), new Point(frame.Left, frame.Top - 21));
        dc.PushTransform(new MatrixTransform(_scale, 0, 0, -_scale, _origin.X, _origin.Y));
        dc.DrawGeometry(null, new Pen(Existing, Math.Max(board.ToolDiameter, 3 / _scale))
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, _existing);
        dc.Pop();

        _labels.Clear();
        void DrawItem(int index, bool active)
        {
            var row = _rows[index];
            var item = row.Candidate;
            var color = !row.Available ? Red : row.Included ? Blue : Amber;
            var a = Map(item.From);
            var b = Map(item.To);
            var direction = b - a;
            var center = a + direction * .5;
            var stroke = new Pen(color, 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (active)
            {
                dc.DrawLine(new Pen(Ink, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
                dc.DrawLine(new Pen(Brushes.White, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
            }
            dc.DrawLine(stroke, a, b);
            if (direction.Length > 14)
            {
                direction.Normalize();
                var normal = new Vector(-direction.Y, direction.X);
                var arrow = new Pen(color, 2.5);
                dc.DrawLine(arrow, b, b - direction * 7 + normal * 6);
                dc.DrawLine(arrow, b, b - direction * 7 - normal * 6);
            }
            if (_rows.Length > 32 && !active) return;
            var text = Label(item.Id.Length <= 9 ? item.Id : $"#{index + 1}", Brushes.White);
            double width = text.Width + 15;
            var rect = new Rect(center.X + (center.X < ActualWidth / 2 ? 14 : -width - 14),
                center.Y - 11, width, 22);
            if (Math.Abs(direction.X) > Math.Abs(direction.Y))
                rect.Location = new(center.X - width / 2, center.Y + (center.Y < ActualHeight / 2 ? 12 : -34));
            if (_labels.Any(label => rect.IntersectsWith(label.Box))) return;
            _labels.Add((rect, index));
            dc.DrawRoundedRectangle(active ? Ink : color, null, rect, 5, 5);
            dc.DrawText(text, new Point(rect.X + 7, rect.Y + (rect.Height - text.Height) / 2));
        }
        int selected = Array.IndexOf(_rows, _focus);
        if (selected >= 0) DrawItem(selected, true);
        for (int i = 0; i < _rows.Length; i++)
            if (i != selected) DrawItem(i, false);
    }
}
