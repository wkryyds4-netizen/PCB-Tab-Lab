using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Router.Core;

namespace Router.Desktop;

/// <summary>Board-space view. Tool paths come directly from Planner, never from the decorative PCB artwork.</summary>
public sealed class PanelPreview : FrameworkElement
{
    private RunPlan? _plan;
    private MachineSnapshot? _state;
    private double _zoom = 1, _scale;
    private Vector _pan;
    private Point _origin, _startPan;
    private bool _panning;
    internal int Selected = -1;
    internal XY? TeachStart;
    internal XY? TeachSecond;
    private XY? _pointer;
    private readonly List<(Rect Box, int Index)> _badges = [];
    internal bool Teaching;
    internal bool RouteOverlay { get; set; }
    internal bool DrawLinks { get; set; }
    internal event Action<XY?>? Moved;
    internal event Action<XY>? Clicked;
    internal event Action<double>? ZoomChanged;
    private readonly Dictionary<string, SolidColorBrush> _palette = new();
    private readonly Typeface _font = new("Consolas");
    public PanelPreview()
    {
        Cursor = Cursors.Cross;
        MouseLeave += (_, _) =>
        {
            _pointer = null;
            Moved?.Invoke(null);
            if (Teaching) InvalidateVisual();
        };
        LostMouseCapture += (_, _) => _panning = false;
    }
    internal void Display(RunPlan plan, MachineSnapshot? state)
    {
        if (!ReferenceEquals(_plan, plan)) _badges.Clear();
        _plan = plan;
        _state = state;
        InvalidateVisual();
    }
    private SolidColorBrush B(string color)
    {
        if (_palette.TryGetValue(color, out var b)) return b;
        b = new((Color)ColorConverter.ConvertFromString(color));
        b.Freeze(); _palette[color] = b;
        return b;
    }
    internal void Zoom(double factor, Point? local = null)
    {
        var old = _zoom;
        _zoom = factor == 0 ? 1 : Math.Clamp(_zoom * factor, 0.7, 6);
        var center = new Point(ActualWidth / 2 + 9, ActualHeight / 2 + 9);
        var offset = (local ?? center) - center;
        _pan = factor == 0 ? new Vector() : offset + (_pan - offset) * (_zoom / old);
        ZoomChanged?.Invoke(_zoom);
        InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 1.18 : 1/1.18, e.GetPosition(this)); e.Handled = true;
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _panning = true; CaptureMouse(); _startPan = e.GetPosition(this);
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            var screen = e.GetPosition(this);
            // In teaching mode the exact board point always wins, even on a label.
            if (!Teaching && _plan != null)
            {
                foreach (var (box, index) in _badges)
                    if (box.Contains(screen))
                    {
                        Clicked?.Invoke(_plan.Blocks[index].BoardPath[0]);
                        return;
                    }
            }
            if (ToBoard(screen) is XY p) Clicked?.Invoke(p);
        }
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_panning) ReleaseMouseCapture();
        _panning = false;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var cursor = e.GetPosition(this);
        if (_panning)
        {
            _pan += cursor - _startPan;
            _startPan = cursor;
            InvalidateVisual();
        }
        _pointer = ToBoard(cursor);
        if (Teaching && TeachStart.HasValue) InvalidateVisual();
        Moved?.Invoke(_pointer);
    }
    private XY? ToBoard(Point screen)
    {
        if (_plan == null || _scale <= 0 || screen.X < RulerWidth || screen.Y < RulerHeight) return null;
        var x = (screen.X-_origin.X)/_scale;
        var y = (_origin.Y-screen.Y)/_scale;
        return x>=0 && x<=_plan.Recipe.Width && y>=0 && y<=_plan.Recipe.Height ? new XY(Math.Round(x,2),Math.Round(y,2)) : null;
    }
    internal int Hit(XY p)
    {
        if (_plan == null || _scale <= 0) return -1;
        var best = Math.Max(14 / _scale, _plan.Recipe.ToolDiameter / 2); var found = -1;
        for (int i=0;i<_plan.Blocks.Length;i++)
        {
            var path = _plan.Blocks[i].BoardPath;
            for (int j=1;j<path.Length;j++)
            {
                var a=path[j-1];var b=path[j];
                var u=b.X-a.X;var v=b.Y-a.Y;
                var f=Math.Clamp(((p.X-a.X)*u+(p.Y-a.Y)*v)/Math.Max(1e-15,u*u+v*v),0,1);
                double d=Math.Sqrt(Math.Pow(a.X+f*u-p.X,2)+Math.Pow(a.Y+f*v-p.Y,2));
                if(d<best){best=d;found=i;}
            }
        }
        return found;
    }

    private const string Cobalt = "#1557EB";
    private const double RulerWidth = 39, RulerHeight = 26;
    private const string Teal = "#5DFFC4", Amber = "#FFB63E", Coral = "#FF705A", Sky = "#9AF4F2";
    private static readonly Recipe Demo = RecipeStore.Demo();
    private DrawingGroup? _artwork;
    private (RunPlan? Plan, Point Origin, double Scale) _traceKey;
    private StreamGeometry[] _traces = [];
    private double _pixelsPerDip;
    private Point Map(double x, double y) => new(_origin.X + x * _scale, _origin.Y - y * _scale);
    private Point Map(XY p) => Map(p.X, p.Y);

    private Pen Stroke(string color, double width = 1) => new(B(color), width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    private void Label(DrawingContext dc, Point at, string text, string color, double size = 12)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _font, size, B(color), _pixelsPerDip);
        dc.DrawText(ft, new(at.X - ft.Width / 2, at.Y - ft.Height / 2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(B("#F6F9FC"), null, new Rect(0, 0, w, h));
        if (_plan == null || w <= 120 || h <= 66) return;
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var recipe = _plan.Recipe;
        _scale = Math.Min((w - 100) / recipe.Width, (h - 66) / recipe.Height) * _zoom;
        double width = recipe.Width * _scale, height = recipe.Height * _scale;
        _pan.X = Math.Clamp(_pan.X, -width * .49, width * .49);
        _pan.Y = Math.Clamp(_pan.Y, -height * .49, height * .49);
        _origin = new((w - width) / 2 + _pan.X + 9, (h + height) / 2 + _pan.Y + 9);

        DrawGrid(dc, w, h);
        var viewport = new Rect(RulerWidth, RulerHeight, w - RulerWidth, h - RulerHeight);
        dc.PushClip(new RectangleGeometry(viewport));
        var panel = new Rect(Map(0, recipe.Height), Map(recipe.Width, 0));
        var edge = panel;
        edge.Offset(0, 4);
        dc.DrawRoundedRectangle(B("#183D43"), null, edge, 7, 7);
        dc.DrawRoundedRectangle(B("#075444"), Stroke("#1E7160", 1.3), panel, 7, 7);
        // Only the bundled panel layout has an illustration. Never use it as planning or hit geometry.
        if (recipe.Width == Demo.Width && recipe.Height == Demo.Height &&
            recipe.Marks.SequenceEqual(Demo.Marks) &&
            (recipe.Features.Take(8).SequenceEqual(Demo.Features) ||
             recipe.Name == Demo.Name && recipe.Features.Any(f => Demo.Features.Contains(f))))
        {
            dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, panel.Left, panel.Top));
            dc.DrawDrawing(_artwork ??= MakeArtwork());
            dc.Pop();
        }
        var occupied = new List<Rect>();
        foreach (var obstacle in recipe.Obstacles) DrawKeepOut(dc, obstacle, viewport, occupied);
        DrawMarks(dc, recipe, occupied);
        DrawPaths(dc, _plan, viewport, occupied);
        if (Teaching && TeachStart is XY start) DrawTeachGuide(dc, start);
        dc.Pop();
        if (panel.Left >= 119 && panel.Bottom <= h && _zoom <= 1.1)
        {
            dc.DrawLine(Stroke("#436384", 1.6), new(62, h - 30), new(62, h - 59));
            dc.DrawLine(Stroke("#436384", 1.6), new(62, h - 30), new(91, h - 30));
            dc.DrawEllipse(B("#436384"), null, new(62, h - 30), 2.6, 2.6);
            Label(dc, new(62, h - 69), "Y", "#436384");
            Label(dc, new(101, h - 30), "X", "#436384");
        }
    }

    private void DrawTeachGuide(DrawingContext dc, XY start)
    {
        var a = Map(start);
        var guide = new Pen(B("#F2FFFFFF"), 1.7) { DashStyle = new DashStyle([4, 3], 0) };
        void Marker(Point at, string number)
        {
            dc.DrawEllipse(B(Cobalt), Stroke("#FFFFFF", 2), at, 11, 11);
            Label(dc, at, number, "#FFFFFF", 15);
        }
        if (TeachSecond is XY second)
        {
            var b = Map(second);
            dc.DrawLine(guide, a, b);
            if (_pointer is XY cursor)
            {
                var mid = a + (b - a) * .5;
                var normal = new Vector(a.Y - b.Y, b.X - a.X);
                if (normal.Length > 1e-8)
                {
                    normal.Normalize();
                    var projection = mid + normal * ((Map(cursor) - mid) * normal);
                    dc.DrawLine(guide, mid, projection);
                    dc.DrawLine(guide, projection, Map(cursor));
                    dc.DrawEllipse(B("#FFFFFF"), Stroke(Cobalt, 2), projection, 5, 5);
                }
            }
            Marker(b, "2");
        }
        else if (_pointer is XY end) dc.DrawLine(guide, a, Map(end));
        Marker(a, "1");
    }

    private void DrawGrid(DrawingContext dc, double w, double h)
    {
        dc.DrawRectangle(B("#EDF2F8"), null, new Rect(0, 0, w, RulerHeight));
        dc.DrawRectangle(B("#EDF2F8"), null, new Rect(0, 0, RulerWidth, h));
        dc.DrawLine(Stroke("#CFD9E7"), new(0, RulerHeight), new(w, RulerHeight));
        dc.DrawLine(Stroke("#CFD9E7"), new(RulerWidth, 0), new(RulerWidth, h));
        // Board-space tick interval, kept readable throughout the zoom range.
        double step = 20;
        while (step * _scale < 46) step *= 2;
        while (step * _scale > 104) step /= 2;
        var major = Stroke("#DAE4F0", .9);
        var minor = Stroke("#E6EDF5", .8);
        var tick = Stroke("#93A8BF");
        string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        for (int i = (int)Math.Ceiling((39 - _origin.X) / _scale * 2 / step); ; i++)
        {
            double mm = i * step / 2, x = Map(mm, 0).X;
            if (x > w) break;
            dc.DrawLine(i % 2 == 0 ? major : minor, new(x, 26), new(x, h));
            if (i % 2 != 0 || x > w - 13) continue;
            dc.DrawLine(tick, new(x, 22), new(x, 26));
            Label(dc, new(x, 13), Number(mm), "#526A86", 11.5);
        }
        for (int i = (int)Math.Ceiling((_origin.Y - h) / _scale * 2 / step); ; i++)
        {
            double mm = i * step / 2, y = Map(0, mm).Y;
            if (y < 26) break;
            dc.DrawLine(i % 2 == 0 ? major : minor, new(39, y), new(w, y));
            if (i % 2 != 0 || y > h - 7) continue;
            dc.DrawLine(tick, new(34, y), new(39, y));
            Label(dc, new(16, y), Number(mm), "#526A86", 11.5);
        }
        Label(dc, new(16, 13), "mm", "#526A86");
    }

    private void DrawKeepOut(DrawingContext dc, KeepOut obstacle, Rect viewport, List<Rect> occupied)
    {
        var box = new Rect(Map(obstacle.X, obstacle.Y), Map(obstacle.X + obstacle.Width, obstacle.Y + obstacle.Height));
        var visible = Rect.Intersect(box, viewport);
        if (visible.IsEmpty) return;
        occupied.Add(visible);
        dc.DrawRectangle(B("#AA632D39"), Stroke("#FF817C", 1.5), box);
        dc.PushClip(new RectangleGeometry(visible));
        var hatch = Stroke("#A6FF817C");
        for (double x = visible.Left - visible.Height; x < visible.Right; x += 9)
            dc.DrawLine(hatch, new(x, visible.Bottom), new(x + visible.Height, visible.Top));
        dc.Pop();
        if (visible.Width > 32 && visible.Height > 22)
        {
            var center = new Point(visible.Left + visible.Width / 2, visible.Top + visible.Height / 2);
            dc.DrawRoundedRectangle(B("#582833"), null, new Rect(center.X - 15, center.Y - 10, 30, 20), 3, 3);
            Label(dc, center, "禁区", "#FFBCB4");
        }
    }

    private void DrawMarks(DrawingContext dc, Recipe recipe, List<Rect> occupied)
    {
        for (int i = 0; i < recipe.Marks.Length; i++)
        {
            var m = recipe.Marks[i];
            var t = Map(m);
            var color = i == 2 && _state?.FaultCode == "V101" ? "#FF817C" : Sky;
            var pen = Stroke(color);
            dc.DrawEllipse(B("#0A4F43"), Stroke(color, 1.4), t, 8, 8);
            dc.DrawLine(pen, new(t.X - 12, t.Y), new(t.X + 12, t.Y));
            dc.DrawLine(pen, new(t.X, t.Y - 12), new(t.X, t.Y + 12));
            var side = m.X > recipe.Width * .8 ? -1 : 1;
            Label(dc, new(t.X + side * 20, t.Y), "ABC"[i].ToString(), color, 14);
            occupied.Add(new Rect(t.X - (side < 0 ? 27 : 12), t.Y - 12, 39, 24));
        }
    }

    private StreamGeometry Trace(XY[] path, double fraction = 1)
    {
        var geometry = new StreamGeometry();
        using var graph = geometry.Open();
        graph.BeginFigure(Map(path[0]), false, false);
        double left = double.PositiveInfinity;
        if (fraction < 1)
        {
            double total = 0;
            for (int j = 1; j < path.Length; j++)
                total += (Map(path[j]) - Map(path[j - 1])).Length;
            left = total * fraction;
        }
        for (int j = 1; j < path.Length; j++)
        {
            var p = Map(path[j]);
            if (fraction < 1)
            {
                var prev = Map(path[j - 1]);
                var v = p - prev;
                if (v.Length > left)
                {
                    graph.LineTo(prev + v * (left / v.Length), true, false);
                    break;
                }
                left -= v.Length;
            }
            graph.LineTo(p, true, false);
        }
        return geometry;
    }

    private void DrawPaths(DrawingContext dc, RunPlan plan, Rect viewport, List<Rect> occupied)
    {
        _badges.Clear();
        var blocks = plan.Blocks;
        int active = _state?.ActiveIndex ?? -1, completed = _state?.Completed ?? 0;
        double width = Math.Max(4.5, plan.Recipe.ToolDiameter * _scale);
        // Reuse immutable paths across playback frames. Partial progress is redrawn separately.
        if (!ReferenceEquals(plan, _traceKey.Plan) || _origin != _traceKey.Origin || _scale != _traceKey.Scale)
        {
            _traces = new StreamGeometry[blocks.Length];
            for (int i = 0; i < blocks.Length; i++)
            {
                var shape = Trace(blocks[i].BoardPath);
                shape.Freeze();
                _traces[i] = shape;
            }
            _traceKey = (plan, _origin, _scale);
        }
        if (RouteOverlay && DrawLinks)
        {
            var links = new Pen(B("#D7E5EB"), 1.35) { DashStyle = new DashStyle([4, 4], 0) };
            for (int i = 1; i < blocks.Length; i++)
                dc.DrawLine(links, Map(blocks[i - 1].BoardPath[^1]), Map(blocks[i].BoardPath[0]));
        }
        var outline = Stroke("#173938", width + 2.5);
        var current = Stroke(Coral, width);
        var chosen = Stroke(Cobalt, width);
        var selectionEdge = Stroke("#FFFFFF", width + 4);
        var done = Stroke(Teal, width);
        var pending = Stroke(Amber, width);
        Pen PenAt(int i) => i == active ? current : i == Selected ? chosen : i < completed ? done : pending;
        // Prioritize selected and active strokes even where paths coincide.
        void PathAt(int i)
        {
            var path = blocks[i].BoardPath;
            var line = _traces[i];
            var bounds = line.Bounds;
            bounds.Inflate(width / 2 + 2, width / 2 + 2);
            if (!bounds.IntersectsWith(viewport)) return;
            bool picked = i == Selected && i != active;
            dc.DrawGeometry(null, picked ? selectionEdge : outline, line);
            dc.DrawGeometry(null, PenAt(i), line);
            if (i == active && _state is { Connected: true, BlockProgress: > 0 } run)
            {
                var part = Trace(path, Math.Min(1, run.BlockProgress));
                dc.DrawGeometry(null, Stroke("#FFDBBC", Math.Max(1.5, width * .36)), part);
            }
            if (picked)
            {
                dc.DrawEllipse(B(Cobalt), Stroke("#FFFFFF", 2), Map(path[0]), 5, 5);
                dc.DrawEllipse(B(Cobalt), Stroke("#FFFFFF", 2), Map(path[^1]), 5, 5);
            }
            if (RouteOverlay || picked) Direction(dc, path, width, picked);
            if (blocks.Length <= 40 || i == active || i == Selected) occupied.Add(bounds);
        }
        for (int i = 0; i < blocks.Length; i++)
            if (i != active && i != Selected) PathAt(i);
        if (Selected >= 0 && Selected < blocks.Length && Selected != active) PathAt(Selected);
        if (active >= 0 && active < blocks.Length) PathAt(active);

        Point? tool = null;
        if (_state is { Connected: true, Plan: not null } snapshot &&
            (snapshot.Phase is Phase.Cutting or Phase.Retracting || RouteOverlay && snapshot.Phase == Phase.Preparing))
        {
            tool = Map(Registration.ToBoard(new(snapshot.Position.X, snapshot.Position.Y), snapshot.Plan.Alignment));
            occupied.Add(new Rect(tool.Value.X - 13, tool.Value.Y - 13, 26, 26));
        }
        void Annotate(int i)
        {
            if (i < 0 || i >= blocks.Length) return;
            var path = blocks[i].BoardPath;
            var label = RouteOverlay ? (i + 1).ToString("00") :
                blocks[i].Id.Length <= 6 ? blocks[i].Id : "#" + (i + 1);
            var start = Map(path[0]);
            var end = Map(path[^1]);
            var pad = Math.Max(width / 2 + 5, i == active ? 18 : 12);
            var tagWidth = Math.Max(36, label.Length * 8 + 16);
            var important = i == active || i == Selected;
            if (!viewport.Contains(start))
            {
                if (!important || !_traces[i].Bounds.IntersectsWith(viewport)) return;
                // Do not pin a label to a blank corner when zooming past the start point.
                var center = new Point(viewport.Left + viewport.Width / 2, viewport.Top + viewport.Height / 2);
                for (int j = 1; j < path.Length; j++)
                {
                    var a = Map(path[j - 1]);
                    var delta = Map(path[j]) - a;
                    var nearest = a + delta * Math.Clamp((center - a) * delta / Math.Max(delta.LengthSquared, 1e-15), 0, 1);
                    if (viewport.Contains(nearest)) { start = nearest; break; }
                }
                if (!viewport.Contains(start)) return;
            }
            var candidates = new Rect[]
            {
                new(start.X - tagWidth - pad, start.Y - 11, tagWidth, 22),
                new(start.X + pad, start.Y - 11, tagWidth, 22),
                new(start.X - tagWidth / 2, start.Y - 22 - pad, tagWidth, 22),
                new(start.X - tagWidth / 2, start.Y + pad, tagWidth, 22),
                new(end.X + pad, end.Y - 11, tagWidth, 22),
                new(end.X - tagWidth - pad, end.Y - 11, tagWidth, 22)
            };
            var box = candidates.FirstOrDefault(r => viewport.Contains(r) && !occupied.Any(r.IntersectsWith));
            if (box.Width <= 0 && important)
                box = candidates.FirstOrDefault(r => viewport.Contains(r));
            if (box.Width <= 0) return;
            string color = i == active ? Coral : i == Selected ? "#FFFFFF" : i < completed ? Teal : Amber;
            dc.DrawRoundedRectangle(B(i == Selected && i != active ? Cobalt : "#123F3B"),
                Stroke(color, important ? 1.5 : 1), box, 5, 5);
            Label(dc, new(box.X + box.Width / 2, box.Y + 11), label, color, 14);
            occupied.Add(box);
            _badges.Add((box, i));
        }
        Annotate(active);
        if (Selected != active) Annotate(Selected);
        if (blocks.Length <= 40)
            for (int i = 0; i < blocks.Length; i++)
                if (i != active && i != Selected) Annotate(i);

        if (tool is Point t)
        {
            var color = _state!.Phase == Phase.Preparing ? Sky : Coral;
            dc.DrawEllipse(B("#A6081724"), Stroke("#FFFFFF", 1.6), t, 11, 11);
            dc.DrawEllipse(B(color), Stroke("#152130", 1.2), t, 4.4, 4.4);
            var pen = Stroke(color, 1.6);
            foreach (var d in new Vector[] { new(1, 0), new(0, 1), new(-1, 0), new(0, -1) })
                dc.DrawLine(pen, t + d * 8, t + d * 15);
        }
    }

    private void Direction(DrawingContext dc, XY[] path, double width, bool picked)
    {
        int j = path.Length / 2;
        var a = Map(path[j - 1]);
        var b = Map(path[j]);
        var v = b - a;
        if (v.Length < 1e-6 || (path.Length == 2 && v.Length < 9)) return;
        var c = a + v * .5;
        v.Normalize();
        var n = new Vector(-v.Y, v.X);
        var size = Math.Clamp(width * .53, 3.1, 6);
        var tip = c + v * size;
        var tail = c - v * size;
        var pen = Stroke(picked ? "#FFFFFF" : "#0B1A2A", 2);
        dc.DrawLine(pen, tail + n * size, tip);
        dc.DrawLine(pen, tail - n * size, tip);
    }

    // Frozen, top-left local coordinates in mm. Shared by all frames of this view.
    internal DrawingGroup MakeArtwork()
    {
        var art = new DrawingGroup();
        using (var dc = art.Open())
        {
            void Box(double x, double y, double w, double h, string? color, double r = 0,
                     string? border = null, double edge = .22)
            {
                dc.DrawRoundedRectangle(color == null ? null : B(color),
                    border == null ? null : Stroke(border, edge), new Rect(x, y, w, h), r, r);
            }
            void Track(double x, double y, double u, double v, string color = "#39A080", double thickness = .29) =>
                dc.DrawLine(Stroke(color, thickness), new(x, y), new(u, v));
            void Circle(double x, double y, double r, string fill, string? border = null, double edge = .22) =>
                dc.DrawEllipse(B(fill), border == null ? null : Stroke(border, edge), new(x, y), r, r);
            void Print(double x, double y, string text, double size = 1.7)
            {
                // Build at a legible em size, then scale the outlines into the drawing.
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    _font, 16, B("#A2CCBC"), 1);
                var glyphs = ft.BuildGeometry(new(-ft.Width / 2, -ft.Height / 2));
                dc.PushTransform(new MatrixTransform(size / 16, 0, 0, size / 16, x, y));
                dc.DrawGeometry(B("#A2CCBC"), null, glyphs);
                dc.Pop();
            }
            void Part(double x, double y, bool dark)
            {
                Box(x, y, 3.2, 1.5, "#B9C8B9", .2);
                Box(x + .6, y, 2, 1.5, dark ? "#182B34" : "#9C7351", .05);
            }
            void Chip(double x, double y, double w, double h, int count, bool quad, string id)
            {
                const string pin = "#AFBCAF";
                Box(x - 1.8, y - 1.8, w + 3.6, h + 3.6, null, .5, "#85AEA2", .17);
                for (int i = 0; i < count; i++)
                {
                    var u = x + w / count * (i + .5) - .31;
                    var v = y + h / count * (i + .5) - .31;
                    Box(u, y - 1.5, .62, 1.8, pin, .1);
                    Box(u, y + h - .3, .62, 1.8, pin, .1);
                    if (!quad) continue;
                    Box(x - 1.5, v, 1.8, .62, pin, .1);
                    Box(x + w - .3, v, 1.8, .62, pin, .1);
                }
                Box(x, y, w, h, "#192934", .6, "#071B25");
                Box(x + .65, y + .65, w - 1.3, h - 1.3, "#16222D", .4, "#2E424A");
                Circle(x + 1.6, y + 1.6, .4, "#A2CCBC");
                Print(x + w / 2, y + h / 2, id, quad ? 2.8 : 1.6);
            }

            Box(.85, .85, 198.3, 118.3, null, 1.6, "#225F58");
            foreach (int x in new[] { 5, 195 })
            {
                foreach (int y in new[] { 5, 115 })
                {
                    Circle(x, y, 2.45, "#EDF2FA", "#C69342", .7);
                    Circle(x, y, 1.95, "#EDF2FA", "#FFE8AC", .39);
                }
                for (int i = 0; i < 9; i++)
                    Circle(x < 100 ? 7 : 193, 40 + i * 5, .82, "#091F2A", "#598979", .25);
            }
            foreach (int y in new[] { 7, 113 })
            {
                for (int i = 0; i < 17; i++) Box(80 + 2.4 * i, y - 1.4, 1.2, 2.8, "#9CC7AD", .18);
                Track(26, y, 76, y, "#6BAA8F", .2);
                Track(124, y, 174, y, "#6BAA8F", .2);
            }
            Print(100, 60, "4-UP", 2.15);
            var mask = new LinearGradientBrush(B("#11816A").Color, B("#045545").Color, 60);
            for (int index = 0; index < 4; index++)
            {
                dc.PushTransform(new TranslateTransform(22 + 82 * (index % 2), 20 + 44 * (index / 2)));
                const string gold = "#EEC16A";
                Box(-.85, -.85, 75.7, 37.7, "#E4EAED", 2.3);
                dc.DrawRoundedRectangle(mask, Stroke("#509B88", .22), new Rect(0, 0, 74, 36), 1.6, 1.6);
                Box(.9, .9, 72.2, 34.2, null, 1, "#508578", .13);
                for (int i = 0; i < 9; i++)
                {
                    var v = 12 + i * 1.45;
                    var end = v + (i - 4) * 1.6;
                    Track(34, v, 22, v); Track(22, v, 17, end); Track(17, end, 6, end);
                    Track(38, v, 47, v); Track(47, v, 52, end); Track(52, end, 68, end);
                }
                for (int i = 0; i < 12; i++)
                {
                    var x = 27 + i * 1.1;
                    var end = x + (i - 6) * .85;
                    Track(x, 14, x, 8); Track(x, 8, end, 4); Track(end, 4, end, 2);
                    Track(x, 22, x, 28); Track(x, 28, end, 32); Track(end, 32, end, 34);
                }
                for (int i = 0; i < 8; i++)
                {
                    Box(2, 4 + 3.6 * i, 4.5, 2.1, gold, .38);
                    Circle(68.8, 5 + 3.7 * i, 1.26, "#0C1C26", gold, .62);
                    Circle(65.1, 5 + 3.7 * i, 1.26, "#0C1C26", gold, .62);
                }
                Box(62.7, 2.7, 8.5, 30.5, null, .5, "#A2CCBC");
                Box(63.1, 3.1, 4, 4, null, .2, "#A2CCBC");
                for (int i = 0; i < 6; i++)
                {
                    Part(9, 4 + i * 4.95, i % 2 == 1); Part(14, 4 + i * 4.95, i % 2 == 0);
                    Part(43.7, 6 + i * 4.5, i % 3 != 0); Part(57.5, 5 + i * 4.8, true);
                    Part(21 + i * 5.7, 3, true); Part(21 + i * 5.7, 31.5, false);
                }
                for (int i = 0; i < 10; i++)
                {
                    Circle(19.2, 4 + i * 3, .37, "#11383C", "#5A9E85");
                    Circle(41.5, 4 + i * 3, .37, "#11383C", "#5A9E85");
                }
                Chip(23.5, 10, 16, 16, 13, true, $"U{index + 1:00}");
                Chip(49.2, 9, 6, 4.8, 5, false, "U2");
                Chip(49.2, 21, 6, 4.8, 5, false, "U3");
                Box(8, 13.1, 9.7, 8.3, "#A4B7AE", 1, "#08262B", .4);
                Box(8.8, 14, 8, 6.5, "#607B77", 1);
                Print(12.8, 17.3, "16M"); Print(10, 2.3, "J1");
                Print(52, 5.8, "C12"); Print(52, 29.5, "R16");
                dc.Pop();
            }
        }
        art.Freeze();
        return art;
    }
}
