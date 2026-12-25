using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Router.Desktop;

internal sealed record NumberField(string Name,string Unit,double Min,double Max,bool OpenMin=false)
{
    internal bool Valid(double value)=>double.IsFinite(value) && (OpenMin?value>Min:value>=Min) && value<=Max;
    internal string Range=>OpenMin?$"大于 {Min} 且不超过 {Max} {Unit}":$"{Min} ～ {Max} {Unit}";
    internal double Read(TextBox input)
    {
        if(double.TryParse(input.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)&&Valid(value))return value;
        throw new System.IO.InvalidDataException($"{Name}应为{Range}。");
    }
}

internal sealed class NumberPad : Window
{
    internal static readonly NumberField DiameterField=new("刀径","mm",.1,10);
    internal static readonly NumberField FeedField=new("仿真进给","mm/s",.1,200);
    internal static readonly NumberField DepthField=new("切入深度","mm",0,5,true);
    internal static readonly NumberField LiftField=new("抬刀高度","mm",1,30);
    internal readonly Grid PanelRoot=new(){Width=400,Height=534,Background=Brushes.White};
    internal readonly TextBox Entry=new(){FontSize=24,HorizontalContentAlignment=HorizontalAlignment.Right,Height=52,MaxLength=14};
    internal readonly Button Accept=new(){Content="确定",Margin=new(4),Height=52};
    internal string Result=>Entry.Text;
    internal NumberPad(NumberField field,string initial)
    {
        Title=field.Name+"  /  "+field.Unit;
        Width=Math.Min(SystemParameters.WorkArea.Width,416);
        Height=Math.Min(SystemParameters.WorkArea.Height,574);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new("Microsoft YaHei UI");FontSize=16;
        Resources=new ResourceDictionary{Source=new Uri("/VisionRouter;component/Theme.xaml",UriKind.Relative)};
        Background=Brushes.White;
        Content=new Viewbox{Child=PanelRoot};
        var body=new StackPanel{Margin=new(18,15,18,0)};
        PanelRoot.Children.Add(body);
        body.Children.Add(new TextBlock {Text=Title,FontWeight=FontWeights.SemiBold,FontSize=20,Margin=new(4,0,4,11)});
        Entry.Text=initial;Entry.Margin=new(4,0,4,0);
        body.Children.Add(Entry);
        var range=new TextBlock{Margin=new(4,0,4,0),Height=45,FontSize=14};
        body.Children.Add(range);
        var keys=new UniformGrid{Columns=3,Rows=4,Height=266};
        foreach(string digit in new[]{"7","8","9","4","5","6","1","2","3",".","0","退格"})
        {
            var btn=new Button{Content=digit,Focusable=false,Height=57,Margin=new(4),FontSize=20};
            btn.Click+=(_,_)=>KeyIn(digit);
            keys.Children.Add(btn);
        }
        body.Children.Add(keys);
        var actions=new UniformGrid{Columns=3,Height=67};
        var clear=new Button{Content="清空",Focusable=false,Margin=new(4),Height=52};
        clear.Click+=(_,_)=>Entry.Clear();
        actions.Children.Add(clear);
        actions.Children.Add(new Button{Content="取消",IsCancel=true,Margin=new(4),Height=52});
        Accept.IsDefault=true;Accept.Style=(Style)FindResource("Primary");
        Accept.Click+=(_,_)=>{if(Accept.IsEnabled)DialogResult=true;};
        actions.Children.Add(Accept);
        body.Children.Add(actions);
        body.Children.Add(new TextBlock{Text="仅修改草稿，检查通过后再保存。",Margin=new(4,4,0,0),Style=(Style)FindResource("Small")});
        void Check()
        {
            Accept.IsEnabled=double.TryParse(Entry.Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)&&field.Valid(n);
            range.Text=(Accept.IsEnabled?"仿真范围    ":"请重新输入    ")+field.Range;
            range.Foreground=(Brush)FindResource(Accept.IsEnabled?"Sub":"Danger");
        }
        Entry.TextChanged+=(_,_)=>Check();
        Loaded+=(_,_)=>{Entry.Focus();Entry.SelectAll();};
        Check();
    }
    internal void KeyIn(string text)
    {
        if(text=="退格")
        {
            if(Entry.SelectionLength==0 && Entry.CaretIndex>0)Entry.Select(Entry.CaretIndex-1,1);
            Entry.SelectedText="";
            return;
        }
        var start=Entry.SelectionStart;
        var rest=Entry.Text.Remove(start,Entry.SelectionLength);
        if(text=="."&&rest.Contains('.'))return;
        if(text=="."&&rest.Length==0)text="0.";
        if(rest.Length+text.Length>Entry.MaxLength)return;
        Entry.SelectedText=text;
        Entry.Select(start+text.Length,0);
    }
}

public partial class MainWindow
{
    private void InitNumberPad()
    {
        foreach(var (input,field) in new[]{(Diameter,NumberPad.DiameterField),(Feed,NumberPad.FeedField),
            (CutZ,NumberPad.DepthField),(SafeZ,NumberPad.LiftField)})
        {
            input.ToolTip=$"{field.Name}    {field.Range}    双击或按 F2 打开数字面板";
            void OpenPad()
            {
                var pad=new NumberPad(field,input.Text){Owner=this};
                if(pad.ShowDialog()==true)input.Text=pad.Result;
            }
            input.MouseDoubleClick+=(_,e)=>{e.Handled=true;OpenPad();};
            input.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.F2){e.Handled=true;OpenPad();}};
            input.PreviewTouchDown+=(_,e)=>{e.Handled=true;Dispatcher.InvokeAsync(OpenPad);};
        }
        RecipeName.TextChanged+=(_,_)=>DescribeTool();
    }
}
