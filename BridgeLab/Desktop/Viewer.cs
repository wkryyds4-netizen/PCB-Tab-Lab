using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;

namespace BridgeLab;

public sealed class Viewer:FrameworkElement
{
    public BitmapSource? Image;
    public Analysis? Result;
    public Bridge? Current;
    public int Layer=4;
    public bool ShowLoose=true,IsDetail;
    public List<Point> References=new();
    public List<Point> Measures=new();
    public Action<Point>? Clicked, Hover;
    public Action<double>? Zoomed;
    public double Zoom {get;private set;}=1;
    Vector Shift;
    Point down,last;
    bool moved;
    static SolidColorBrush ColorOf(string hex){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;b.Freeze();return b;}
    static readonly Brush Mint=ColorOf("#4DF0D3"),Yellow=ColorOf("#FFCF61"),Pink=ColorOf("#FF86CE"),
      Blue=ColorOf("#52D5FF"),Orange=ColorOf("#FF9959"),Ink=ColorOf("#112637"),GridColor=ColorOf("#233342"),
      SelectColor=ColorOf("#FFFFFF"),Dim=ColorOf("#A4ACB8");
    static readonly Typeface Face=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    public Viewer()
    {
        ClipToBounds=true;
        SnapsToDevicePixels=true;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        SizeChanged+=(_,_)=>{Clamp();Refresh();};
    }
    double Fit=>Image==null?1:Math.Max(.001,Math.Min(Math.Max(10,ActualWidth-28)/Image.PixelWidth,Math.Max(10,ActualHeight-28)/Image.PixelHeight));
    Point Origin=>new(ActualWidth/2,ActualHeight/2);
    public (double scale,Point pos) TransformInfo(){
        if(Image==null)return(1,new());
        double s=Fit*Zoom;
        var center=new Point((Image.PixelWidth-1)*.5,(Image.PixelHeight-1)*.5);
        if(IsDetail && Current!=null){
            center=Current.Mid;
            s=Math.Min(ActualWidth,ActualHeight)/Math.Max(10, Math.Max(Current.Width*4,1.65*(Current.Width+Current.Gap)));
        }
        return (s, Origin+Shift-(Vector)center*s);
    }
    public void ResetView(){Zoom=1;Shift=new();Refresh();}
    public void FocusOn(Point center,double span)
    {
        if(Image==null)return;
        Zoom=Math.Clamp(Math.Min(ActualWidth,ActualHeight)/Math.Max(1,span)/Fit,1,64);
        Shift=(new Point((Image.PixelWidth-1)*.5,(Image.PixelHeight-1)*.5)-center)*(Fit*Zoom);
        Clamp();Refresh();
    }
    public void ChangeZoom(double factor,Point? fix=null){
        if(IsDetail || Image==null)return;
        double z=Math.Clamp(Zoom*factor,1,64);
        Shift=z==1?new Vector():Shift*z/Zoom+((fix??Origin)-Origin)*(1-z/Zoom);
        Zoom=z;Clamp();Refresh();
    }
    void Clamp(){
        if(Image==null)return;
        var x=Image.PixelWidth*Fit*Zoom/2;
        var y=Image.PixelHeight*Fit*Zoom/2;
        Shift=new Vector(Math.Clamp(Shift.X,-x,x),Math.Clamp(Shift.Y,-y,y));
    }
    void Refresh(){Zoomed?.Invoke(Zoom);InvalidateVisual();}
    public Point ToSource(Point point){
        var (s,pos)=TransformInfo();
        return (Point)((point-pos)/s);
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e){if(!IsDetail){ChangeZoom(Math.Pow(1.2,e.Delta/120.0),e.GetPosition(this));e.Handled=true;}}
    protected override void OnMouseDown(MouseButtonEventArgs e){
        if(IsDetail || Image==null)return;
        if(e.ChangedButton==MouseButton.Right){ResetView();return;}
        if(e.ChangedButton==MouseButton.Left){down=last=e.GetPosition(this);moved=false;CaptureMouse();}
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(IsDetail || Image==null)return;
        var q=e.GetPosition(this);
        if(IsMouseCaptured && e.LeftButton==MouseButtonState.Pressed){
            if((q-down).Length>3)moved=true;
            if(moved){Shift+=q-last;Clamp();Refresh();}
            last=q;
        }
        Hover?.Invoke(ToSource(q));
    }
    protected override void OnMouseUp(MouseButtonEventArgs e){
        if(!IsMouseCaptured || Image==null)return;
        ReleaseMouseCapture();
        Point q=ToSource(e.GetPosition(this));
        if(!moved && q.X>=0 && q.Y>=0 && q.X<Image.PixelWidth && q.Y<Image.PixelHeight)Clicked?.Invoke(q);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Ink,null,new Rect(RenderSize));
        if(!IsDetail){
            var grid=new Pen(GridColor,1);
            for(int i=0;i<ActualWidth;i+=32)dc.DrawLine(grid,new(i,0),new(i,ActualHeight));
            for(int i=0;i<ActualHeight;i+=32)dc.DrawLine(grid,new(0,i),new(ActualWidth,i));
        }
        if(Image==null)return;
        var (scale,pos)=TransformInfo();
        Point At(Point p)=>pos+(Vector)p*scale;
        Point XY(double[] a)=>At(new(a[0],a[1]));
        void TextAt(string t, Point p, Brush color,double fs=11){
            var f=new FormattedText(t,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Face,fs,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawRoundedRectangle(Ink,null,new(p.X-3,p.Y-1,f.Width+6,f.Height+2),3,3);
            dc.DrawText(f,p);
        }
        dc.DrawImage(Image,new(pos.X-scale*.5,pos.Y-scale*.5,Image.PixelWidth*scale,Image.PixelHeight*scale));
        if(Result!=null && (Layer>=4 || IsDetail)){
            foreach(var b in Result.Candidates.OrderBy(x=>x==Current)){
                bool focus=b==Current;
                if(IsDetail&&!focus || Layer==7 && b.Method!="opening") continue;
                var c=At(b.Mid);
                double r=(b.Width+b.Gap)*scale;
                if(c.X < -r-60 || c.Y < -r-60 || c.X>ActualWidth+r+60 || c.Y>ActualHeight+r+60) continue;
                Brush color=b.Decision==4?Dim:b.Decision==5||b.Kind=="uncertain"?Pink:b.HasSelection||b.Decision==6?Mint:Yellow;
                if(Layer==7 || (IsDetail && b.Edges.Count==0) || (Layer==4 && !IsDetail) || (Layer==5&&b.Edges.Count==0) || (Layer==6&&b.Paths.Count==0)){
                    dc.DrawLine(new Pen(Ink,5),XY(b.P),XY(b.Q));
                    dc.DrawLine(new Pen(color,2.5){DashStyle=(b.Decision==4 || Layer!=4)?DashStyles.Dash:DashStyles.Solid},XY(b.P),XY(b.Q));
                    foreach(var e in new[]{b.P,b.Q})dc.DrawEllipse(color,new(Ink,1),XY(e),3.2,3.2);
                }
                if(Layer is 5 or 6 ||IsDetail){
                    var sides=Layer==6?b.Paths:b.Edges;
                    foreach(var (side,line) in sides){
                        var l=XY(line[0]);var end=XY(line[1]);
                        Brush tint=side=="minus"?Blue:Orange;
                        bool muted=(b.HasSelection&&!b.Chosen(side))||b.Decision is 4 or 5;
                        if(Layer==6&&muted)continue;
                        dc.DrawLine(new Pen(muted?Dim:tint,b.Chosen(side)?2.8:1.7){DashStyle=muted?DashStyles.Dot:DashStyles.Solid},l,end);
                        if(IsDetail) TextAt(side=="minus"?"−":"+",l-new Vector(7,7),tint,13);
                    }
                    if(IsDetail && Layer!=6)foreach(var (side,line) in b.Paths)
                        dc.DrawLine(new Pen(side=="minus"?Blue:Orange,1.4){DashStyle=DashStyles.Dash},XY(line[0]),XY(line[1]));
                }
                if(focus && !IsDetail){
                    double radius=Math.Max(13,scale*Math.Sqrt(b.Width*b.Width+Math.Pow(b.Gap+b.Width,2))/2+6);
                    dc.DrawEllipse(null,new Pen(SelectColor,1.7),c,radius,radius);
                }
                if(!IsDetail && (focus || (Layer==4 && (Result.Candidates.Count<=48 || Zoom>=2.2)))){
                    double dx=Math.Abs(b.Angle)>50?10:-14, dy=Math.Abs(b.Angle)>50?-9:-23;
                    TextAt(b.Id,new(c.X+dx,c.Y+dy),focus?SelectColor:color);
                }
            }
        }
        if(ShowLoose && Result!=null && Layer>=3 && Layer!=7 && !IsDetail)
            foreach(var p in Result.Unmatched.Take(12000))dc.DrawEllipse(null,new Pen(Pink,1.6),XY(p),4.5,4.5);
        foreach(var t in References){
            Point c=At(t);
            dc.DrawEllipse(null,new Pen(Mint,1.6),c,9,9);
            dc.DrawLine(new(Mint,1.4),c-new Vector(5,0),c+new Vector(5,0));
            dc.DrawLine(new(Mint,1.4),c-new Vector(0,5),c+new Vector(0,5));
        }
        for(int i=0;i<Measures.Count;i++){
            Point c=At(Measures[i]);
            dc.DrawEllipse(Orange,new(SelectColor,1.5),c,5,5);
            TextAt((i+1).ToString(),c+new Vector(6,-16),SelectColor);
            if(i>0)dc.DrawLine(new(Orange,2),At(Measures[0]),c);
        }
    }
}
