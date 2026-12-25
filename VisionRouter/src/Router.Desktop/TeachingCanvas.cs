using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Router.Core;
using VisionMotion.Platform;

namespace Router.Desktop;

/// <summary>A fixed exposure is the reference throughout an edit. Pan and zoom are display-only.</summary>
public sealed class TeachingCanvas : FrameworkElement
{
    internal sealed record Reference(BitmapSource Image, TeachingRegistration Map, string Label, string Product,
        double Width, double Height, XY A, XY B, XY C);
    internal Reference? CaptureReference() => _demo || _map==null ? null :
        new(Photo,_map,_source,Job.Name,Job.Width,Job.Height,Job.Marks[0],Job.Marks[1],Job.Marks[2]);
    internal void Reuse(Reference? held)
    {
        if(held==null || held.Product!=Job.Name || Job.Width!=held.Width || Job.Height!=held.Height ||
            !Job.Marks.SequenceEqual([held.A,held.B,held.C]))return;
        _image=held.Image;_map=held.Map;_source=held.Label;_demo=false;
        _picks.Clear();_pointer=null;Zoom(0);Status=MapLabel();
        Changed?.Invoke();
    }

    internal (XY A,XY B)? BoxPreview;
    internal int HighlightBox=-1;
    private Recipe? _recipe;
    private CutBlock[] _blocks = [];
    private HashSet<int> _selected = [];
    private XY[] _points = [];
    private TeachingRegistration? _map;
    private BitmapSource? _image;
    private readonly List<XY> _picks = [];
    private string _source = "";
    private bool _demo;
    private double _zoom = 1;
    private Vector _pan;
    private Point? _drag;
    private XY? _pointer, _loupe;
    public bool Calibrated => _map != null;
    public string Status { get; private set; } = "";
    public event Action? Changed;
    public event Action<XY,int>? Picked;
    public event Action<XY?>? Moved;
    private Recipe Job => _recipe ?? throw new InvalidOperationException("请先选择产品。");
    internal BitmapSource Photo => _image ?? throw new InvalidOperationException("缺少整板图像。");
    private double Scale => Math.Max(.001, Math.Min((ActualWidth-32)/Photo.PixelWidth,(ActualHeight-32)/Photo.PixelHeight)*_zoom);
    private Point Origin => new((ActualWidth-Photo.PixelWidth*Scale)/2+_pan.X, (ActualHeight-Photo.PixelHeight*Scale)/2+_pan.Y);
    internal Point Screen(XY px) => Origin + new Vector(px.X * Scale, px.Y * Scale);
    private Point Map(XY p) => Screen(_map!.ToPixel(p));

    public TeachingCanvas()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        MouseLeave += (_,_) => { _pointer=null;_loupe=null;Moved?.Invoke(null);InvalidateVisual(); };
        LostMouseCapture += (_,_) => { _drag=null;Cursor=Cursors.Cross; };
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
    }

    public void Display(Recipe recipe, int[] selected, XY[] points)
    {
        bool reset = _recipe is not { } r || r.Width!=recipe.Width || r.Height!=recipe.Height || !r.Marks.SequenceEqual(recipe.Marks);
        if (!ReferenceEquals(recipe,_recipe))
        {
            _blocks = recipe.Features.Length==0 ? [] : Planner.Preview(recipe).Blocks;
            _recipe=recipe;
        }
        _selected=[..selected];
        _points=[..points];
        if(reset) SetDemo();
        InvalidateVisual();
    }

    public void UseDemo() { SetDemo(); Changed?.Invoke(); }

    private void SetDemo()
    {
        var job=Job;
        const int factor=10, margin=26;
        int w=(int)Math.Ceiling(job.Width*factor)+2*margin, h=(int)Math.Ceiling(job.Height*factor)+2*margin;
        XY[] marks=job.Marks.Select(p=>new XY(margin+p.X*factor,margin+(job.Height-p.Y)*factor)).ToArray();
        var map=TeachingRegistration.Fit(job.Marks,marks,w,h);
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen())
        {
            dc.DrawRectangle(Ink("#172C40"),null,new Rect(0,0,w,h));
            dc.PushTransform(new MatrixTransform(factor,0,0,factor,margin,margin));
            dc.DrawRoundedRectangle(Ink("#075444"),Stroke("#22887B",.25),new Rect(0,0,job.Width,job.Height),1.6,1.6);
            var demo=RecipeStore.Demo();
            if(job.Width==demo.Width && job.Height==demo.Height && job.Marks.SequenceEqual(demo.Marks) && job.Name==demo.Name)
                dc.DrawDrawing(new PanelPreview().MakeArtwork());
            else
            {
                for(int x=10;x<job.Width;x+=10)
                    dc.DrawLine(Stroke("#206A5C",.12),new(x,0),new(x,job.Height));
                for(int y=10;y<job.Height;y+=10)
                    dc.DrawLine(Stroke("#206A5C",.12),new(0,y),new(job.Width,y));
            }
            dc.Pop();
            foreach(var p in marks)
            {
                dc.DrawEllipse(Ink("#142B32"),Stroke("#F2C065",2.5),new(p.X,p.Y),15,15);
                dc.DrawEllipse(Brushes.White,null,new(p.X,p.Y),8,8);
            }
        }
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bmp.Render(drawing);bmp.Freeze();
        _image=bmp;_source="演示板图";_demo=true;_map=map;
        _picks.Clear();_pointer=null;Zoom(0);Status=MapLabel();
    }

    internal static GrayFrame PanelTemplate(Recipe r)
    {
        var source=new TeachingCanvas();
        source.Display(r,[],[]);
        var half=new TransformedBitmap(source.Photo,new ScaleTransform(.5,.5));
        var gray=new FormatConvertedBitmap(half,PixelFormats.Gray8,null,0);
        int w=gray.PixelWidth,h=gray.PixelHeight;
        var pixels=new byte[w*h];
        gray.CopyPixels(pixels,w,0);
        return new(SimulatedVideo.PanelSerial,1,DateTimeOffset.UtcNow,w,h,w,pixels);
    }

    internal void UseFrame(GrayFrame frame)
    {
        if((long)frame.Width*frame.Height>32_000_000) throw new InvalidDataException("单帧图像过大。");
        var photo=BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Gray8,null,frame.Pixels.ToArray(),frame.Stride);
        photo.Freeze();
        _image=photo;
        _demo=false;
        _source=(frame.SourceId==SimulatedVideo.PanelSerial?"模拟整板":"相机帧")+" #"+frame.Sequence;
        Zoom(0);Recalibrate();
    }

    public void LoadPhoto(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length is 0 or > 64*1024*1024) throw new InvalidDataException("板图为空或超过 64 MiB。");
        // Read dimensions before allocating a full-size buffer. Detach pixels from the stream.
        var decoder=BitmapDecoder.Create(file,BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
        if(decoder is not (PngBitmapDecoder or JpegBitmapDecoder or BmpBitmapDecoder) || decoder.Frames.Count!=1)
            throw new InvalidDataException("请选择单帧 PNG、JPEG 或 BMP 图像。");
        BitmapSource bitmap=decoder.Frames[0];
        int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
        if(w<80 || h<80 || (long)w*h>32_000_000 || Math.Max(w,h)>16000)
            throw new InvalidDataException("图像需至少 80 × 80，上限 3200 万像素且单边不超过 16000。");
        var data=new byte[checked(w*h*4)];
        new FormatConvertedBitmap(bitmap,PixelFormats.Pbgra32,null,0).CopyPixels(data,w*4,0);
        var copy=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,data,w*4);
        copy.Freeze();
        _image=copy;_source=Path.GetFileName(path);_demo=false;
        Zoom(0);Recalibrate();
    }

    public void Recalibrate()
    {
        _map=null;_picks.Clear();_pointer=null;_loupe=null;
        Prompt();InvalidateVisual();Changed?.Invoke();
    }
    private string MapLabel() => $"{(_demo?"演示板图":_source.StartsWith("模拟整板")?_source:"本地板图")} · {_map!.PixelsPerMm:0.###} px/mm · C 误差 {_map.CheckMm:0.000} mm";
    private void Prompt()
    {
        int i=_picks.Count;
        XY mark=Job.Marks[i];
        Status=$"请点 {"ABC"[i]} 中心  ({mark.X:0.##}, {mark.Y:0.##}) mm   ·   {i+1}/3   {_source}";
    }

    private XY? Pixel(Point point)
    {
        if(_image==null)return null;
        Vector v=(point-Origin)/Scale;
        return v.X>=0 && v.Y>=0 && v.X<Photo.PixelWidth && v.Y<Photo.PixelHeight ? new(v.X,v.Y) : null;
    }
    private XY? Board(XY? pixel)
    {
        if(pixel==null || _map==null)return null;
        var p=_map.ToBoard(pixel.Value);
        return p.X>=0 && p.Y>=0 && p.X<=Job.Width && p.Y<=Job.Height ? new(Math.Round(p.X,4),Math.Round(p.Y,4)) : null;
    }
    internal void SelectPoint(Point point)
    {
        if(Pixel(point) is not XY pixel)return;
        if(_map!=null)
        {
            if(Board(pixel) is XY p)Picked?.Invoke(p,Hit(p));
            return;
        }
        _picks.Add(pixel);
        if(_picks.Count==3)
        {
            try
            {
                _map=TeachingRegistration.Fit(Job.Marks,[.._picks],Photo.PixelWidth,Photo.PixelHeight);
                Status=MapLabel();
            }
            catch(InvalidDataException ex){Status=ex.Message+"  请从 A 重选。";}
            _picks.Clear();
        }
        else Prompt();
        InvalidateVisual();Changed?.Invoke();
    }

    private int Hit(XY p)
    {
        double tolerance=Math.Max(10/(_map!.PixelsPerMm*Scale),Job.ToolDiameter/2);
        double best=tolerance*tolerance;
        int selected=-1;
        for(int i=0;i<_blocks.Length;i++)
        {
            XY[] path=_blocks[i].BoardPath;
            for(int j=1;j<path.Length;j++)
            {
                double dx=path[j].X-path[j-1].X,dy=path[j].Y-path[j-1].Y;
                double x=p.X-path[j-1].X,y=p.Y-path[j-1].Y;
                double k=Math.Clamp((dx*x+dy*y)/(dx*dx+dy*dy),0,1);
                double dd=(x-k*dx)*(x-k*dx)+(y-k*dy)*(y-k*dy);
                if(dd<best){best=dd;selected=i;}
            }
        }
        return selected;
    }

    public void Zoom(double factor) => ZoomAt(factor,new(ActualWidth/2,ActualHeight/2));
    private void ZoomAt(double factor,Point point)
    {
        double old=_zoom;
        _zoom=factor==0?1:Math.Clamp(_zoom*factor,.7,40);
        var rel=point-new Point(ActualWidth/2,ActualHeight/2);
        _pan=factor==0?new Vector():rel+(_pan-rel)*(_zoom/old);
        InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomAt(e.Delta>0?1.25:.8,e.GetPosition(this));e.Handled=true;
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if(e.ChangedButton is MouseButton.Right or MouseButton.Middle)
        {
            _drag=e.GetPosition(this);CaptureMouse();Cursor=Cursors.Hand;
        }
        else if(_drag==null && e.ChangedButton==MouseButton.Left)SelectPoint(e.GetPosition(this));
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos=e.GetPosition(this);
        if(_drag is Point from)
        {
            _pan+=pos-from;_drag=pos;InvalidateVisual();
        }
        Inspect(pos);
        _pointer=Board(Pixel(pos));Moved?.Invoke(_pointer);
        if(_points.Length!=0)InvalidateVisual();
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if(_drag!=null)ReleaseMouseCapture();
    }

    private readonly Dictionary<string,Brush> _inks=new();
    private Brush Ink(string hex)
    {
        if(!_inks.TryGetValue(hex,out var fill))
        {
            fill=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));fill.Freeze();_inks.Add(hex,fill);
        }
        return fill;
    }
    private Pen Stroke(string hex,double size=1) => new(Ink(hex),size)
        { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round };

    private void DrawBadge(DrawingContext dc,Point center,string text,bool chosen)
    {
        var glyph=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface("Consolas"),13,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRoundedRectangle(Ink(chosen?"#165CE8":"#D60B2335"),Stroke(chosen?"#FFFFFF":"#60869D"),
           new Rect(center.X-glyph.Width/2-6,center.Y-10,glyph.Width+12,20),4,4);
        dc.DrawText(glyph,new(center.X-glyph.Width/2,center.Y-glyph.Height/2));
    }

    private void Reticle(DrawingContext dc,Point p,string name)
    {
        var guide=Stroke("#70FFF1",1.6);
        dc.DrawEllipse(null,Stroke("#172737",3.8),p,9,9);
        dc.DrawEllipse(null,guide,p,9,9);
        dc.DrawLine(guide,p-new Vector(13,0),p+new Vector(13,0));
        dc.DrawLine(guide,p-new Vector(0,13),p+new Vector(0,13));
        DrawBadge(dc,p+new Vector(p.X>ActualWidth-56?-26:26,0),name,false);
    }

    internal void Inspect(Point cursor)
    {
        if(_map!=null)return;
        _loupe=_drag==null ? Pixel(cursor) : null;
        InvalidateVisual();
    }

    private void DrawLens(DrawingContext dc, XY pixel)
    {
        if(ActualWidth<300 || ActualHeight<200)return;
        var mouse=Screen(pixel);
        var at=new Point(mouse.X<ActualWidth/2?ActualWidth-86:86,85);
        const double radius=66;
        double factor=Math.Max(6,Scale*2);
        var ring=new EllipseGeometry(at,radius,radius);
        dc.PushClip(ring);
        dc.DrawGeometry(Ink("#11283D"),null,ring);
        dc.DrawImage(Photo,new Rect(at.X-pixel.X*factor,at.Y-pixel.Y*factor,Photo.PixelWidth*factor,Photo.PixelHeight*factor));
        var guide=Stroke("#F44336",1.5);
        dc.DrawLine(guide,at-new Vector(42,0),at+new Vector(42,0));
        dc.DrawLine(guide,at-new Vector(0,42),at+new Vector(0,42));
        dc.Pop();
        dc.DrawGeometry(null,Stroke("#FFFFFF",3),ring);
        DrawBadge(dc,at+new Vector(0,radius+5),$"{"ABC"[_picks.Count]}    {pixel.X:0.0}, {pixel.Y:0.0} px",true);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Ink("#172C40"),null,new Rect(RenderSize));
        if(_image==null || ActualWidth<36 || ActualHeight<36)return;
        var imageArea=new Rect(Origin,new Size(Photo.PixelWidth*Scale,Photo.PixelHeight*Scale));
        dc.DrawImage(Photo,imageArea);
        if(_map==null)
        {
            for(int i=0;i<_picks.Count;i++)Reticle(dc,Screen(_picks[i]),"ABC"[i].ToString());
            if(_loupe is XY lens)DrawLens(dc,lens);
            return;
        }
        var r=Job;
        StreamGeometry Trace(XY[] path,bool closed=false)
        {
            var g=new StreamGeometry();
            using var pen=g.Open();
            pen.BeginFigure(Map(path[0]),closed,closed);
            for(int i=1;i<path.Length;i++)pen.LineTo(Map(path[i]),true,false);
            return g;
        }
        Geometry Box(double x,double y,double w,double h)=>Trace([new(x,y),new(x+w,y),new(x+w,y+h),new(x,y+h)],true);
        dc.DrawGeometry(null,new Pen(Ink("#91DFF8FC"),1.3){DashStyle=DashStyles.Dash},Box(0,0,r.Width,r.Height));
        for(int i=0;i<r.Obstacles.Length;i++)
        {
            var box=r.Obstacles[i];
            dc.DrawGeometry(Ink("#95D1303C"),i==HighlightBox?Stroke("#FFFFFF",2.6):Stroke("#FF948D",1.6),Box(box.X,box.Y,box.Width,box.Height));
            if(i==HighlightBox)DrawBadge(dc,Map(new(box.X+box.Width/2,box.Y+box.Height/2)),box.Id,false);
        }
        if(BoxPreview is { } corners)
        {
            var (p,q)=corners;
            dc.DrawGeometry(Ink("#71FA3641"),new Pen(Ink("#FFAAA5"),2){DashStyle=DashStyles.Dash},Box(p.X,p.Y,q.X-p.X,q.Y-p.Y));
        }
        for(int i=0;i<3;i++)Reticle(dc,Map(r.Marks[i]),"ABC"[i].ToString());

        double width=Math.Max(3.8,r.ToolDiameter*_map.PixelsPerMm*Scale);
        var outline=Stroke("#C7082332",width+3);
        var amber=Stroke("#FFB84C",width);
        var picked=Stroke("#216BFF",width);
        var focus=Stroke("#FFFFFF",width+4);
        var nominal=new Pen(Brushes.White,1.5){DashStyle=DashStyles.Dash};
        var labels=new List<(Rect Bounds,string Id,bool Active)>();
        var occupied=new List<Rect>();
        if(_blocks.Length<=16)
        {
            foreach(var block in _blocks)
            {
                var area=Trace(block.BoardPath).Bounds;
                area.Inflate(width/2+3,width/2+3); occupied.Add(area);
            }
        }
        for(int pass=0;pass<2;pass++)
        for(int i=0;i<_blocks.Length;i++)
        {
            bool active=_selected.Contains(i);
            if(active!=(pass==1))continue;
            var block=_blocks[i];var path=block.BoardPath;
            var g=Trace(path);
            var visible=g.Bounds;visible.Inflate(width/2+4,width/2+4);
            if(!visible.IntersectsWith(new Rect(RenderSize)))continue;
            dc.DrawGeometry(null,active?focus:outline,g);
            dc.DrawGeometry(null,active?picked:amber,g);
            var a=Map(path[0]);var b=Map(path[^1]);
            if(active)
            {
                Feature f=r.Features[i];
                if(f.Side!=OffsetSide.Center)
                {
                    if(f.Kind==GeometryKind.Line)dc.DrawLine(nominal,Map(f.From),Map(f.To));
                    else if(f.Kind==GeometryKind.Arc && f.Center is XY c)
                    {
                        double Radius(XY pt)=>Math.Sqrt(Math.Pow(pt.X-c.X,2)+Math.Pow(pt.Y-c.Y,2));
                        double k=Radius(f.From)/Radius(path[0]);
                        dc.DrawGeometry(null,nominal,Trace(path.Select(p=>new XY(c.X+(p.X-c.X)*k,c.Y+(p.Y-c.Y)*k)).ToArray()));
                    }
                }
                dc.DrawEllipse(Ink("#164DD9"),Stroke("#FFFFFF",2),a,5,5);
                var dir=b-Map(path[^2]);
                if(dir.Length>1e-8)
                {
                    dir.Normalize();var cross=new Vector(dir.Y,-dir.X);
                    dc.DrawLine(Stroke("#FFFFFF",2.6),b-dir*8+cross*5,b);
                    dc.DrawLine(Stroke("#FFFFFF",2.6),b-dir*8-cross*5,b);
                }
            }
            if(_blocks.Length<=16 || active && _selected.Count<=16)
            {
                var id=block.Id.Length<=7?block.Id:"#" + (i+1);
                double dx=(id.Length*8+16)/2, gap=width/2+9;
                Point[] options=[a-new Vector(dx+gap,0),b+new Vector(dx+gap,0),a-new Vector(0,12+gap),a+new Vector(0,12+gap)];
                foreach(var pt in options)
                {
                    var box=new Rect(pt.X-dx,pt.Y-11,2*dx,22);
                    if(!new Rect(RenderSize).Contains(box) || occupied.Any(other=>box.IntersectsWith(other)))continue;
                    occupied.Add(box);
                    labels.Add((box,id,active));break;
                }
            }
        }
        foreach(var label in labels)
            DrawBadge(dc,new(label.Bounds.X+label.Bounds.Width/2,label.Bounds.Y+11),label.Id,label.Active);
        if(_points.Length==0)return;
        for(int i=0;i<_points.Length;i++)
        {
            var pt=Map(_points[i]);
            if(i>0)dc.DrawLine(nominal,Map(_points[i-1]),pt);
            dc.DrawEllipse(Ink("#FFFFFF"),Stroke("#165CE8",3),pt,6,6);
            DrawBadge(dc,pt-new Vector(0,23),(i+1).ToString(),true);
        }
        if(_pointer is XY next)dc.DrawLine(nominal,Map(_points[^1]),Map(next));
    }
}
