using System.IO;
using System.Windows;
using System.Windows.Threading;
namespace BridgeLab;

public partial class MainWindow
{
    async Task Verify()
    {
        Directory.CreateDirectory(verify!);
        void Require(bool val,string reason){if(!val)throw new InvalidOperationException(reason+" "+latestError);}
        async Task Shot(string name){
            await Dispatcher.InvokeAsync(()=>Root.UpdateLayout(),DispatcherPriority.ApplicationIdle);
            Data.Render(Root,Path.Combine(verify!,name+".png"));
        }
        Require(data?.Candidates.Count==16 && Match().Count==16 && truth.Count==16,"主样本位置不符");
        await Shot("01-overview");
        var first=data!.Candidates[0];
        Require(first.Paths.Count==2,"主样本未生成双侧刀心");
        Decision.SelectedIndex=1;
        Require(first.Decision==1,"未更新复核");
        Tab(6).IsChecked=true;ZoomToCurrent();
        await Shot("02-path");
        string record=Path.Combine(verify!,"export-"+Guid.NewGuid().ToString("N"));
        ExportTo(record);
        Require(File.ReadAllLines(Path.Combine(record,"reviewed-lines.csv")).Length==2,"已审刀心数量不符");
        dirty=false;
        Mode.SelectedIndex=1;await AnalyzeAsync();
        Require(data?.Mode=="multi" && Match().Count==16,"四向样本不符");
        Tab(3).IsChecked=true;await Shot("03-network");
        Mode.SelectedIndex=2;await AnalyzeAsync();
        Require(data?.Mode=="back" && Match().Count==16,"背光样本不符");
        var src=Photo;LoadExternal(src);
        Mode.SelectedIndex=2;await AnalyzeAsync();
        Require(data?.Scale==0 && data.Candidates.Count>0 && data.Candidates.All(c=>c.Paths.Count==0),"未标定时提供了刀心");
        SetAction(1);ImageClick(new(10,10));ImageClick(new(110,10));
        Require(Math.Abs(MakeJob().Scale-.1)<1e-9 && data==null,"两点标定后结果未失效");
        await AnalyzeAsync();
        Require(data!.Candidates.Count==16,"标定后未出结果");
        SetAction(2);ImageClick(data.Candidates[0].Mid);SetAction(0);
        Require(Match().Count==1 && partial && Whole.IsChecked==false,"手动标注或统计口径异常");
        var fixture=Sample.Items.OfType<Specimen>().First(s=>Path.GetFileName(s.Dir)=="04-fixture");
        await LoadSpecimen(fixture);
        Require(Match().Count==3 && data!.Candidates.Count(b=>b.Kind=="uncertain"&&b.Paths.Count==0)==2,"治具误判");
        Tab(2).IsChecked=true;Tab(0).IsChecked=true;
        Require(Scene.Image==Loupe.Image,"切回原图失败");
        Tab(4).IsChecked=true;await Shot("06-fixture");
        if(Directory.Exists(Path.Combine(Data.Root,"real")))await OpenCollection(localCase==null?Path.Combine(Data.Root,"real"):Path.GetDirectoryName(localCase)!);
        Width=1120;Height=730;
        var real=Sample.Items.OfType<Specimen>().FirstOrDefault(s=>s.Real&&Path.GetFileName(s.Dir)=="R03");
        if(real!=null){
            await LoadSpecimen(real);
            Require(data!=null && data.Candidates.All(b=>b.Paths.Count==0) && Match().Count==2,"实拍亮开口回归失败");
            Require(Tab(7).IsEnabled,"实拍无亮开口掩膜");
            Require(partial && Whole.IsChecked==false,"局部标注误当成整板");
            Tab(7).IsChecked=true;await Shot("05-openings");
            ShowTruth.IsChecked=true;RefreshTruth();Tab(4).IsChecked=true;
            Decision.SelectedIndex=6;
            Require(Current?.Decision==6,"纯视觉复核失败");
        }
        if(real!=null)Require(data!=null && data.Scale==0,"实拍入口失败");
        await Shot("04-compact");
        if(localCase!=null){
            var specified=RequestedSample()??throw new InvalidDataException("找不到指定实拍样本");
            Width=1460;Height=925;
            await LoadSpecimen(specified);
            Require(data!=null && data.Scale==0 && data.Candidates.All(c=>c.Paths.Count==0),"指定实拍图加载失败");
            ShowTruth.IsChecked=true;RefreshTruth();
            await Shot("07-local");
            File.WriteAllText(Path.Combine(verify!,"local.txt"),Metrics.Text+"\n"+Stats.Text);
        }
        File.WriteAllText(Path.Combine(verify!,"passed.txt"),"PASS · 单图 / 四向 / 背光 / 图层 / 标定 / 标注 / 刀心复核 / CSV / 导出 / 治具"+(real==null?"":" / 实拍目录 / 纯视觉复核"));
        Application.Current.Shutdown(0);
    }
}
