using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Router.Core;

namespace Router.Desktop;

public partial class FixtureDialog : Window
{
    internal Recipe Draft {get; private set;}
    private readonly List<XY> _corners=[];

    internal FixtureDialog(Recipe recipe,TeachingCanvas.Reference? reference)
    {
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Draft=RecipeStore.Clone(recipe);
        Board.Picked+=(p,_)=>Pick(p);
        Refresh();
        Board.Reuse(reference);
    }

    internal void Pick(XY p)
    {
        if(_corners.Count==2)_corners.RemoveAt(1);
        _corners.Add(p);
        Refresh();
    }

    private void Refresh()
    {
        Board.Display(Draft,[],[.._corners]);
        Add.IsEnabled=_corners.Count==2;
        Reset.IsEnabled=_corners.Count>0;
        Accept.IsEnabled=Remove.IsEnabled=_corners.Count==0;
        Count.Text=$"已定义 {Draft.Obstacles.Length} 个   ·   净空 {Draft.ClearanceZ:g} mm";
        Selection.Text=_corners.Count==0?"在图上依次点选矩形的两个对角。":
            string.Join("\n",_corners.Select((p,i)=>$"对角 {i+1}     X  {p.X:0.####}     Y  {p.Y:0.####}"));
        Feedback.Foreground=Brushes.DarkSlateBlue;
        Feedback.Text=_corners.Count switch
        {
            0=>"滚轮放大，按住右键移动。移除或新增后需返回视觉编程，再保存配方。",
            1=>"请点另一对角。禁区边缘平行于板面坐标轴。",
            _=>"请检查红色虚线区域与顶面高度，然后点「检查并加入」。可点图重选第二角。"
        };
        Areas.ItemsSource=Draft.Obstacles.Select(b=>$"{b.Id}    {b.Width:0.###} × {b.Height:0.###}    Z +{b.TopZ:0.###}").ToArray();
        Areas.SelectedIndex=Draft.Obstacles.Length-1;
        Remove.IsEnabled=Areas.SelectedIndex>=0 && _corners.Count==0;
        Board.BoxPreview=_corners.Count==2?(_corners[0],_corners[1]):null;
        Board.InvalidateVisual();
    }

    private void AddClick(object sender,RoutedEventArgs e)
    {
        if(_corners.Count!=2)return;
        try
        {
            if(!double.TryParse(HeightBox.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double height))
                throw new InvalidDataException("请填写夹具顶面高度。");
            XY p=_corners[0],q=_corners[1];
            int n=1;
            while(Draft.Obstacles.Any(o=>o.Id.Equals($"K{n:00}",StringComparison.OrdinalIgnoreCase)))n++;
            var box=new KeepOut($"K{n:00}",Math.Min(p.X,q.X),Math.Min(p.Y,q.Y),
                Math.Abs(p.X-q.X),Math.Abs(p.Y-q.Y),height);
            var next=Draft with {Obstacles=[..Draft.Obstacles,box]};
            RecipeStore.ValidateKeepOuts(next);
            if(next.Features.Length>0)RecipeStore.Validate(next);
            Draft=next;_corners.Clear();Refresh();
            Feedback.Text=$"已加入 {box.Id}。后续绘图、刀补及阵列都会检查此禁区。";
        }
        catch(Exception ex){Feedback.Text=ex.Message;Feedback.Foreground=Brushes.Firebrick;}
    }

    private void SelectArea(object sender,SelectionChangedEventArgs e)
    {
        if(Remove!=null)Remove.IsEnabled=Areas.SelectedIndex>=0 && _corners.Count==0;
        Board.HighlightBox=Areas.SelectedIndex;Board.InvalidateVisual();
    }

    private void RemoveClick(object sender,RoutedEventArgs e)
    {
        int index=Areas.SelectedIndex;
        if(index<0 || _corners.Count>0)return;
        Draft=Draft with { Obstacles=Draft.Obstacles.Where((_,i)=>i!=index).ToArray() };
        Refresh();
    }
    private void ResetClick(object sender,RoutedEventArgs e){_corners.Clear();Refresh();}
    private void FitClick(object sender,RoutedEventArgs e)=>Board.Zoom(0);
    private void AcceptClick(object sender,RoutedEventArgs e){if(_corners.Count==0)DialogResult=true;}
}
