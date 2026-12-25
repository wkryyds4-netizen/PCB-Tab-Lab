using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Router.Core;

namespace Router.Desktop;

public partial class MarkDialog : Window
{
    private readonly Recipe _recipe;
    private readonly Scenario _scenario;
    private readonly XY[] _auto, _pixels;
    private readonly bool[] _confirmed = new bool[3];
    private int _index;
    private Button[] _tabs;
    internal ManualReview? Result { get; private set; }
    internal int SelectedMark => _index;

    internal MarkDialog(Recipe recipe,Scenario scenario)
    {
        InitializeComponent();
        var work=SystemParameters.WorkArea;
        MinWidth=Math.Min(MinWidth,work.Width);MinHeight=Math.Min(MinHeight,work.Height);
        Width=Math.Min(Width,work.Width);Height=Math.Min(Height,work.Height);
        _tabs=[PointA,PointB,PointC];
        _recipe=RecipeStore.Clone(recipe);
        _scenario=scenario;
        _auto=ManualMarks.Detect(_recipe,scenario);
        _pixels=[.._auto];
        Job.Text=$"{recipe.Name}    /    R{recipe.Revision:00}    /    第 {(long)recipe.PanelIndex + 1} 板";
        Job.ToolTip=Job.Text;
        Select(0);
    }

    private void Select(int index)
    {
        _index=index;
        var frame=Registration.Sample(_recipe,index,_scenario==Scenario.MarkMismatch);
        Exposure.Source=BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Gray8,null,
            frame.Pixels.ToArray(),frame.Stride);
        FrameName.Text=$"Mark  {"ABC"[index]}    /    4 ×    /    帧 {frame.Sequence}";
        Refresh();
    }
    private void Refresh()
    {
        var p=_pixels[_index];var a=_auto[_index];
        var dx=p.X-a.X;var dy=p.Y-a.Y;
        bool ok=dx*dx+dy*dy<=Math.Pow(ManualMarks.MaxOffsetPixels,2);
        foreach(var item in new FrameworkElement[]{Cross,CrossShadow})
        {
            Canvas.SetLeft(item,4*(p.X+.5));Canvas.SetTop(item,4*(p.Y+.5));
        }
        Canvas.SetLeft(AutoRing,4*(a.X+.5)-65);Canvas.SetTop(AutoRing,4*(a.Y+.5)-65);
        Steps.Text=$"已复核   {_confirmed.Count(x=>x)} / 3";
        for(int i=0;i<3;i++)
        {
            var tab=_tabs[i];
            tab.Content="ABC"[i]+(_confirmed[i]?"   ✓":"");
            tab.Background=i==_index?(Brush)FindResource("Brand"):Brushes.White;
            tab.Foreground=i==_index?Brushes.White:(Brush)FindResource(_confirmed[i]?"Brand":"Text");
        }
        Coordinate.Text=$"X   {p.X:0.00} px        Y   {p.Y:0.00} px";
        Difference.Text=$"相对自动中心    ΔX {dx:+0.00;-0.00;0}      ΔY {dy:+0.00;-0.00;0} px";
        ReviewInfo.Foreground=(Brush)FindResource(ok?"Sub":"Danger");
        ReviewInfo.Text=ok?"图像 X 向右，Y 向下。单点调整半径 ≤ 3 px。":"所选位置离亮圆中心超过 3 px，请重选或恢复自动值。";
        ConfirmPoint.Content="确认 "+"ABC"[_index]+" 点"+(_confirmed.Count(x=>!x)>1?"，下一点 →":"，复核三点");
        ConfirmPoint.IsEnabled=ok;
        AcceptReview.IsEnabled=Result!=null;
        if(Result==null)
        {
            Outcome.Foreground=(Brush)FindResource("Sub");
            Outcome.Text="尚未采用人工点位。全部确认后，将重新计算定位与刀路。";
        }
    }
    internal void PickImage(double x,double y)
    {
        if(x<0||y<0||x>=512||y>=512)return;
        SetPoint(new(x/4-.5,y/4-.5));
    }
    private void SetPoint(XY p)
    {
        _pixels[_index]=new(Math.Clamp(Math.Round(p.X,2),0,127),Math.Clamp(Math.Round(p.Y,2),0,127));
        _confirmed[_index]=false;
        Result=null;Refresh();
    }
    private void PickClick(object sender,MouseButtonEventArgs e)
    {
        var p=e.GetPosition(FrameBox);PickImage(p.X,p.Y);
    }
    private void SelectClick(object sender,RoutedEventArgs e)=>Select(Array.IndexOf(_tabs,(Button)sender));
    private void ShiftClick(object sender,RoutedEventArgs e)
    {
        var p=_pixels[_index];
        SetPoint(new(p.X+(sender==MoveLeft?-.25:sender==MoveRight?.25:0),
            p.Y+(sender==MoveUp?-.25:sender==MoveDown?.25:0)));
    }
    private void RestoreClick(object sender,RoutedEventArgs e)=>SetPoint(_auto[_index]);
    private void ConfirmClick(object sender,RoutedEventArgs e)
    {
        _confirmed[_index]=true;
        var next=Array.FindIndex(_confirmed,x=>!x);
        if(next>=0){Select(next);return;}
        try
        {
            var review=ManualMarks.Review(_recipe,_scenario,_pixels);
            var plan=ManualMarks.Compile(_recipe,_scenario,review);
            Result=review;Refresh();
            var a=plan.Alignment;
            Outcome.Foreground=(Brush)FindResource("Brand");
            Outcome.Text=$"三点复核通过    旋转 {a.AngleDeg:F4}°    C 偏差 {a.CheckError:F4} mm\n重算 {plan.Blocks.Length} 段刀路通过。采用后仍需手动启动仿真。";
        }
        catch(Exception ex)
        {
            Result=null;_confirmed[_index]=false;Refresh();
            Outcome.Foreground=(Brush)FindResource("Danger");
            Outcome.Text="复核未通过。"+ex.Message;
            Outcome.ToolTip=Outcome.Text;
        }
    }
    private void AcceptClick(object sender,RoutedEventArgs e){if(Result!=null)DialogResult=true;}
    private void CancelClick(object sender,RoutedEventArgs e){Result=null;DialogResult=false;}
}
