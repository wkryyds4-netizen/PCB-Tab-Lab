using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Router.Core;

namespace Router.Desktop;

public partial class NewProductDialog : Window
{
    private readonly Recipe _base;
    private bool _loaded;
    internal Recipe? Result { get; private set; }

    internal NewProductDialog(Recipe current)
    {
        InitializeComponent();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        ProductName.Text="PCB-"+DateTime.Now.ToString("MMdd-HHmmss");
        _base=RecipeStore.Demo() with { Features=[], Calibration=current.Calibration };
        Parameters.Text="新板初始无刀路、无禁区。默认平底刀 Ø1.6，切深 1.8，抬刀 8，沿用当前相机和刀轴标定。返回草稿后可改工艺。";
        foreach(var field in new[]{ ProductName, BoardWidth, BoardHeight, Ax, Ay, Bx, By, Cx, Cy })
        {
            if(field!=ProductName)field.MaxLength=16;
            field.TextChanged+=Refresh;
        }
        _loaded=true;
        ValidateForm();
    }

    private static double N(TextBox field)
    {
        if(!double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var v) || !double.IsFinite(v))
            throw new InvalidDataException("请填完整的数值，小数用英文句点。");
        return v;
    }

    private void ProposeClick(object sender,RoutedEventArgs e)
    {
        try
        {
            double w=N(BoardWidth),h=N(BoardHeight);
            double dx=Math.Min(w*.08,10),dy=Math.Min(h*.08,10);
            void Set(TextBox input,double n)=>input.Text=n.ToString("0.###",CultureInfo.InvariantCulture);
            Set(Ax,dx);Set(Bx,w-dx);Set(Ay,dy);Set(By,dy);
            Set(Cx,dx*1.5);Set(Cy,h-dy);
        }
        catch(InvalidDataException){ValidateForm();}
    }
    private void Refresh(object sender,TextChangedEventArgs e){if(_loaded)ValidateForm();}

    internal Recipe? ValidateForm()
    {
        Next.IsEnabled=false;
        Drawing.Children.Clear();
        try
        {
            var name=ProductName.Text.Trim();
            if(name.Length==0 || name.Any(char.IsControl))throw new InvalidDataException("请输入产品名称。");
            var r=_base with {Name=name, Width=N(BoardWidth),Height=N(BoardHeight),
                Marks=[new(N(Ax),N(Ay)),new(N(Bx),N(By)),new(N(Cx),N(Cy))]};
            var fit=Registration.Locate(r);
            Paint(r);
            Feedback.Text=$"定位检查通过   ·   C 点误差 {fit.CheckError:0.0000} mm。接下来导入正视整板图或使用演示图。";
            Feedback.Foreground=Brushes.DarkGreen;
            Next.IsEnabled=true;
            return r;
        }
        catch(Exception ex){Feedback.Text=ex.Message;Feedback.Foreground=Brushes.Firebrick;return null;}
    }

    private void Paint(Recipe r)
    {
        void Add(FrameworkElement element,double x,double y)
        {
            Drawing.Children.Add(element);Canvas.SetLeft(element,x);Canvas.SetTop(element,y);
        }
        double k=Math.Min(340/r.Width,178/r.Height),w=r.Width*k,h=r.Height*k,x=(406-w)/2,y=(246-h)/2;
        var ink=new SolidColorBrush(Color.FromRgb(16,96,82));
        Add(new Rectangle{Width=w,Height=h,RadiusX=6,RadiusY=6,Fill=ink},x,y);
        Add(new TextBlock{Text=$"X   {r.Width:0.###} mm   →",Foreground=Brushes.SlateGray},x,y+h+6);
        Add(new TextBlock{Text=$"↑   Y   {r.Height:0.###} mm",Foreground=Brushes.SlateGray},x,y-25);
        for(int i=0;i<3;i++)
        {
            var m=r.Marks[i];
            double u=x+m.X*k,v=y+h-m.Y*k;
            Add(new Ellipse{Width=13,Height=13,StrokeThickness=2.5,Stroke=Brushes.White,Fill=Brushes.DarkOrange},u-6.5,v-6.5);
            Add(new TextBlock{Text="ABC"[i].ToString(),FontSize=16,FontWeight=FontWeights.Bold,Foreground=Brushes.White},
                m.X>r.Width/2?u-24:u+11,v-11);
        }
    }
    private void Accept(object sender,RoutedEventArgs e){if((Result=ValidateForm())!=null)DialogResult=true;}
}
