using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Globalization;
using Microsoft.Win32;

namespace BridgeLab;

internal static class Program
{
    [STAThread] public static int Main(string[] args)
    {
        var app=new Application();
        var win=new MainWindow(args is ["--verify",_,..] ? Path.GetFullPath(args[1]) : null,
            args is ["--sample",_] or ["--verify",_,_] ? Path.GetFullPath(args[^1]) : null);
        return app.Run(win);
    }
}

public partial class MainWindow:Window
{
    readonly string? verify;
    readonly string? localCase;
    readonly string home=Path.Combine(Path.GetTempPath(),"BridgeLab-"+Guid.NewGuid().ToString("N"));
    readonly Dictionary<string,string> lights=new();
    Process? worker;
    string reference="", resultDir="";
    Analysis? data;
    Job? lastJob;
    Specimen? sample;
    bool busy,muted,changing,closing,dirty;
    bool truthLoaded,partial,edited;
    List<Point> truth=[];
    int action;
    static readonly string[] modes=["top","multi","back"];
    static readonly string[] captions=["原始拍摄图","灰度越亮，槽响应越强","白色为铣槽及邻近小孔","青色骨架  ·  紫色待查  ·  粉圈未配对","黄色候选  ·  白圈选中  ·  粉色待查","蓝色 − 侧  ·  橙色 + 侧  ·  虚黄线无拟合","蓝 − / 橙 + 侧刀心假设  ·  虚黄线无解","白色为补查开口  ·  粉色为窄颈假设"];
    static readonly string[] files=["raw","response","slots","network","raw","raw","raw","openings"];
    static readonly string[] lens=["左光","右光","上光","下光"];
    Button[] DirectionBtns=>[LeftImg,RightImg,UpImg,DownImg];
    string ModeName=>modes[Mode.SelectedIndex];
    string Photo=>sample!=null && ModeName=="back"?Data.Picture(sample.Dir,"back")??"":reference;
    Bridge? Current=>List.SelectedItem as Bridge;
    RadioButton Tab(int i)=>(RadioButton)Layers.Children[i];
    int Layer=>Enumerable.Range(0,8).FirstOrDefault(i=>Tab(i).IsChecked==true);
    string? lastLayer;
    string? latestError;

    public MainWindow(string? verifyFolder,string? localSample)
    {
        InitializeComponent();
        verify=verifyFolder;
        localCase=localSample;
        if(verify!=null){Left=-18000;Top=-18000;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.Manual;}
        else {Width=Math.Min(Width,SystemParameters.WorkArea.Width-12);Height=Math.Min(Height,SystemParameters.WorkArea.Height-12);}
        Loupe.IsDetail=true;
        Decision.ItemsSource=Bridge.Labels;
        Sample.ItemsSource=new object[]{"外部照片"}.Concat(Data.Samples(localCase==null?null:Path.GetDirectoryName(localCase))).ToList();
        Scene.Clicked=ImageClick;
        Scene.Zoomed=z=>Magnify.Text=$"{z:P0}".Replace(" ","");
        Scene.Hover=p=>{
            if(Scene.Image==null)return;
            Coordinates.Text=p.X>=0 && p.Y>=0 && p.X<Scene.Image.PixelWidth && p.Y<Scene.Image.PixelHeight
                ? $"X {p.X:F1}   Y {p.Y:F1} px" : "X —   Y —";
        };
        foreach(var t in Layers.Children.OfType<RadioButton>())t.Checked+=(_,_)=>SetLayer();
        Sample.SelectionChanged+=async (_,_)=>{
            if(muted||Sample.SelectedIndex<0)return;
            var pick=Sample.SelectedItem as Specimen;
            if(pick==null || !CanDiscard()){
                muted=true;Sample.SelectedItem=(object?)sample??Sample.Items[0];muted=false;
                if(pick==null)Import();
                return;
            }
            await LoadSpecimen(pick);
        };
        Mode.SelectionChanged+=(_,_)=>{if(!muted){
            if(!DiscardDecisions()){muted=true;Mode.SelectedIndex=Array.IndexOf(modes,lastJob!.Mode);muted=false;return;}
            SourceChanged();
        }};
        foreach(var btn in DirectionBtns)btn.Click+=(_,_)=>{
            string? path=PickImage("选择对应方向的照片");
            if(path==null || !DiscardDecisions())return;
            lights[(string)btn.Tag]=path;
            ShowDirections();ResetAnalysis();
        };
        foreach(var entry in new[]{Scale,ToolSize,MaxGap})entry.TextChanged+=(_,_)=>ParamChanged();
        LargeGaps.Click+=(_,_)=>ParamChanged();
        Sense.ValueChanged+=(_,_)=>ParamChanged();
        Loose.Click+=(_,_)=>{Scene.ShowLoose=Loose.IsChecked==true;Scene.InvalidateVisual();};
        Open.Click+=(_,_)=>Import();
        OpenSet.Click+=async (_,_)=>{
            var dlg=new OpenFolderDialog{Title="选择实拍库根目录，如 BridgeLab 下的 real"};
            if(dlg.ShowDialog(this)!=true || !CanDiscard())return;
            try{await OpenCollection(dlg.FolderName);}
            catch(Exception e){Error(e.Message);}
        };
        Run.Click+=async (_,_)=>await AnalyzeAsync();
        PickScale.Click+=(_,_)=>SetAction(action==1?0:1);
        SaveTruth.Click+=(_,_)=>SaveLabels();
        LoadTruth.Click+=(_,_)=>LoadLabels();
        EditTruth.Click+=(_,_)=>SetAction(action==2?0:2);
        ShowTruth.Click+=(_,_)=>RefreshTruth();
        Whole.Click+=(_,_)=>{
            if(Scene.Image==null){Whole.IsChecked=false;return;}
            truthLoaded=edited=true;partial=Whole.IsChecked!=true;RefreshTruth();
        };
        List.SelectionChanged+=(_,_)=>SelectRow();
        List.MouseDoubleClick+=(_,_)=>ZoomToCurrent();
        Locate.Click+=(_,_)=>ZoomToCurrent();
        Decision.SelectionChanged+=(_,_)=>{
            if(changing || Current==null || Decision.SelectedIndex<0)return;
            var b=Current;
            int next=Decision.SelectedIndex;
            if(next is 1 or 3 && !b.Paths.ContainsKey("minus") || next is 2 or 3 && !b.Paths.ContainsKey("plus")){
                changing=true;Decision.SelectedIndex=b.Decision;changing=false;
                Tell("该侧没有可靠刀心。请查看分析详情，检查尺度、刀径或遮挡。");return;
            }
            b.Decision=next;dirty=true;
            int idx=List.SelectedIndex;
            List.Items.Refresh();List.SelectedIndex=idx;
            SelectRow();UpdateStats();
        };
        Minus.Click+=(_,_)=>Scene.ChangeZoom(1/1.3);
        Plus.Click+=(_,_)=>Scene.ChangeZoom(1.3);
        Fit.Click+=(_,_)=>Scene.ResetView();
        Export.Click+=(_,_)=>ExportReport();
        Help.Click+=(_,_)=>ShowText("快速使用",File.Exists(Path.Combine(Data.Root,"使用说明.txt"))?
            Data.Read(Path.Combine(Data.Root,"使用说明.txt")):"请查看 BridgeLab 目录中的 README.md。");
        Details.Click+=(_,_)=>ShowText("分析详情",Describe());
        PreviewKeyDown+=async (_,e)=>{
            if(e.Key==Key.F5 && !busy){e.Handled=true;await AnalyzeAsync();}
            if(e.Key==Key.Escape){if(busy)Stop();else SetAction(0);}
            if(e.Key==Key.O && Keyboard.Modifiers==ModifierKeys.Control && !busy)Import();
        };
        AllowDrop=true;
        DragOver+=(_,e)=>{e.Effects=!busy && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        Drop+=(_,e)=>{if(!busy && e.Data.GetData(DataFormats.FileDrop) is string[] p && p.Length==1 && CanDiscard())LoadExternal(p[0]);};
        Closing+=(_,e)=>{if(!CanDiscard()){e.Cancel=true;return;}closing=true;Stop();};
        Closed+=(_,_)=>{try{if(Directory.Exists(home))Directory.Delete(home,true);}catch(IOException){}catch(UnauthorizedAccessException){}};
        Loaded+=async (_,_)=>{
            try{
                Directory.CreateDirectory(home);
                if(!File.Exists(Path.Combine(Data.Root,"engine","BridgeEngine.exe")) && verify==null && !Directory.Exists(Path.Combine(Data.Root,"worker")))
                    Tell("找不到引擎，请解压完整应用目录。");
                var demo=(verify==null?RequestedSample():null)??Sample.Items.OfType<Specimen>().FirstOrDefault();
                if(demo!=null)await LoadSpecimen(demo);
                else {ResetAnalysis();Tell("请选择照片");}
                if(verify!=null)await Verify();
            }catch(Exception e){
                if(verify!=null){Directory.CreateDirectory(verify);File.WriteAllText(Path.Combine(verify,"failed.txt"),e.ToString());Application.Current.Shutdown(3);}
                else Tell(e.Message);
            }
        };
    }
    bool CanDiscard()=>verify!=null || !(edited||dirty) || MessageBox.Show(this,"有未导出的复核结果或未保存的参考点。继续将丢弃这些改动。","切换任务",MessageBoxButton.OKCancel,MessageBoxImage.Information)==MessageBoxResult.OK;
    bool DiscardDecisions()=>!dirty || verify!=null ||MessageBox.Show(this,"重新分析会清空未导出的复核选择，是否继续？","重新分析",MessageBoxButton.OKCancel)==MessageBoxResult.OK;
    void ParamChanged(){
        if(muted||busy||data==null)return;
        if(dirty){Export.IsEnabled=false;Tell("参数已改，重新分析前保留上次复核。还原参数可导出。");try{Export.IsEnabled=DataEqual(MakeJob(),lastJob!);}catch{}return;}
        ResetAnalysis();Tell("参数已改，请按 F5 重新分析。");
    }
    static bool DataEqual(Job a,Job b)=>JsonSerializer.Serialize(a)==JsonSerializer.Serialize(b);
    void Tell(string msg){Status.Text=msg;Status.ToolTip=msg;}
    void Error(string msg){latestError=msg;Tell(msg);if(verify==null&&!closing)MessageBox.Show(this,msg,"BridgeLab",MessageBoxButton.OK,MessageBoxImage.Warning);}
    string? PickImage(string title){
        var dialog=new OpenFileDialog{Title=title,Filter="照片|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff",CheckFileExists=true};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }
    void Import(){
        var file=PickImage("打开原始照片 · 以相机像素方向为准");
        if(file!=null && CanDiscard())LoadExternal(file);
    }
    Specimen? RequestedSample()=>Sample.Items.OfType<Specimen>().FirstOrDefault(
        s=>s.Dir.Equals(localCase,StringComparison.OrdinalIgnoreCase));
    async Task OpenCollection(string folder){
        var all=Data.Samples(folder).ToList();
        var photo=all.FirstOrDefault(s=>s.Real&&File.Exists(Path.Combine(s.Dir,"partial.json")))
                  ??all.FirstOrDefault(s=>s.Real)??throw new InvalidDataException("请选择包含样本子目录的实拍库。每个子目录应有 top 照片和 source.json。");
        muted=true;Sample.ItemsSource=new object[]{"外部照片"}.Concat(all).ToList();muted=false;
        await LoadSpecimen(photo);
    }
    void LoadExternal(string file){
        if(!File.Exists(file))return;
        muted=true;sample=null;Sample.SelectedIndex=0;Mode.SelectedIndex=0;
        reference=file; LargeGaps.IsChecked=true; Scale.Text="0";Sense.Value=0;MaxGap.Text="0";ToolSize.Text="1.6";
        edited=dirty=false;truth=[];truthLoaded=partial=false;ShowTruth.IsChecked=false;
        FindLights();muted=false;SourceChanged();
    }
    async Task LoadSpecimen(Specimen item){
        muted=true;
        sample=item;Sample.SelectedItem=item;
        reference=Data.Picture(item.Dir,"top")!;
        LargeGaps.IsChecked=true;Scale.Text=Data.F(item.Scale);Sense.Value=0;MaxGap.Text="0";ToolSize.Text="1.6";Mode.SelectedIndex=0;
        edited=dirty=false;truthLoaded=partial=false;truth=[];ShowTruth.IsChecked=false;
        FindLights();muted=false;SourceChanged();
        await AnalyzeAsync();
        if(data!=null){
            var full=Path.Combine(item.Dir,"truth.json");var local=Path.Combine(item.Dir,"partial.json");
            if(File.Exists(full)||File.Exists(local))
                try{ReadLabels(File.Exists(full)?full:local,!File.Exists(full));}catch(Exception e){Tell("无法核对参考点 · "+e.Message);}
        }
    }
    void FindLights(){
        lights.Clear();
        var folder=Path.GetDirectoryName(reference)!;
        foreach(var (key,file) in new[]{("left","left"),("right","right"),("top","up"),("bottom","down")})
            if(Data.Picture(folder,file) is string p && p!=reference)lights[key]=p;
    }
    void ShowDirections(){
        LargeGaps.IsEnabled=ModeName!="back";
        Directions.Visibility=ModeName=="multi"?Visibility.Visible:Visibility.Collapsed;
        int i=0;
        foreach(var b in DirectionBtns){
            var ready=lights.TryGetValue((string)b.Tag,out var path);
            b.Content=lens[i++]+(ready?"  ✓":"  …");b.ToolTip=path??"选择方向光照片";
        }
        ModeHint.Text=ModeName switch{
            "multi"=>"保持同一机位，以漫射图为主图。可点击上方按钮更换方向图。",
            "back"=>"选择透射光源拍摄的照片，槽口应亮于板材。",
            _=> sample?.Real==true?"网络实拍，未标定。拍摄条件与来源见分析详情。":"识别预铣槽和实体断口，无需配方或设计文件。"};
    }
    void SourceChanged(){
        SetAction(0);ShowDirections();ResetAnalysis();Scene.ResetView();
        FileLabel.Text=Path.GetFileName(Photo);
        FileLabel.ToolTip=Photo;Sample.ToolTip=sample?.Info??reference;
        Scene.Image=null;Dimensions.Text="";Coordinates.Text="X —   Y —";Scene.InvalidateVisual();
        if(string.IsNullOrEmpty(Photo)){Tell("此样本无对应照片，请切换模式或导入文件。");return;}
        try{
            var info=new FileInfo(Photo);
            if(info.Length>100*1024*1024 || !new[]{".bmp",".jpg",".jpeg",".png",".tiff",".tif"}.Contains(info.Extension.ToLowerInvariant()))throw new InvalidDataException("请使用 100 MB 以内的 PNG、JPEG、BMP 或 TIFF 照片。");
            using(var s=File.OpenRead(Photo)){
                var f=BitmapDecoder.Create(s,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                if((long)f.PixelWidth*f.PixelHeight>32_000_000 || Math.Max(f.PixelWidth,f.PixelHeight)>16000)throw new InvalidDataException("图片过大，请使用 3200 万像素以内的照片。");
            }
            Scene.Image=Data.Load(Photo);
            Scene.InvalidateVisual();Dimensions.Text=$"{Scene.Image.PixelWidth} × {Scene.Image.PixelHeight} px";
            Tell("照片已载入。按 F5 运行分析，滚轮缩放，拖动平移。");
        }catch(Exception e){Error("无法预览照片 · "+e.Message);}
    }
    void ResetAnalysis(){
        if(Loupe.Image!=null)Scene.Image=Loupe.Image;
        if(Scene.Image!=null)Dimensions.Text=$"{Scene.Image.PixelWidth} × {Scene.Image.PixelHeight} px";
        data=null;lastJob=null;dirty=false;List.ItemsSource=null;
        Scene.Result=Loupe.Result=null;Loupe.Image=null;lastLayer=null;
        Tab(0).IsChecked=true;SetLayer();SelectRow();UpdateStats();RefreshTruth();
        Export.IsEnabled=false;Details.IsEnabled=sample!=null;
        for(int i=1;i<8;i++)Tab(i).IsEnabled=false;
    }
    void SetLayer(){
        if(data!=null){
            var name=files[Layer];
            if(lastLayer!=name){
                Scene.Image=name=="raw"?Loupe.Image:Data.Load(Path.Combine(resultDir,name+".png"));
                lastLayer=name;
            }
        }
        Scene.Layer=Layer;Legend.Text=captions[Layer];Legend.ToolTip=Legend.Text;
        Scene.InvalidateVisual();Loupe.InvalidateVisual();
    }
    static double ParseNumber(string text,string label,double min,double max){
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double x) || !double.IsFinite(x) || x<min || x>max)
            throw new InvalidDataException($"{label}应为 {min} 到 {max} 之间的数字。");
        return x;
    }
    Job MakeJob(){
        if(Scene.Image==null || !File.Exists(Photo))throw new InvalidDataException("请先载入照片。");
        if(ModeName=="multi" && lights.Count!=4)throw new InvalidDataException("四向模式需要完整的四张斜光图。");
        return new Job{Image=Photo,Mode=ModeName,CheckOpenings=LargeGaps.IsChecked==true && ModeName!="back",Tool=ParseNumber(ToolSize.Text,"铣刀直径",.01,100),
            Scale=ParseNumber(Scale.Text,"图像尺度",0,100),Sensitivity=(int)Sense.Value,
            MaxGap=ParseNumber(MaxGap.Text,"最大净跨度",0,16000),Lights=ModeName=="multi"?new(lights):new()};
    }
    void SetBusy(bool value){
        busy=value;Loading.Visibility=value?Visibility.Visible:Visibility.Collapsed;
        Open.IsEnabled=Run.IsEnabled=Params.IsEnabled=List.IsEnabled=!value;
        Export.IsEnabled=!value&&data!=null;
    }
    void Stop(){try{if(worker is { HasExited:false })worker.Kill(true);}catch(InvalidOperationException){}}
    async Task AnalyzeAsync(){
        if(busy||!DiscardDecisions())return;
        latestError=null;
        try{
            var job=MakeJob();
            SetAction(0);ResetAnalysis();SetBusy(true);Tell("等待本地视觉引擎，按 Esc 取消。");
            if(resultDir.Length>0 && Path.GetDirectoryName(resultDir)==home){
                try{if(Directory.Exists(resultDir))Directory.Delete(resultDir,true);File.Delete(resultDir+".json");}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            resultDir=Path.Combine(home,Guid.NewGuid().ToString("N"));
            string request=resultDir+".json";
            Data.Write(request,job);
            string exe=Path.Combine(Data.Root,"engine","BridgeEngine.exe");
            bool packaged=File.Exists(exe);
            var psi=new ProcessStartInfo(packaged?exe:"python"){
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=Data.Root};
            if(!packaged){psi.ArgumentList.Add("-B");psi.ArgumentList.Add(Path.Combine(Data.Root,"worker","analyze.py"));}
            psi.ArgumentList.Add(request);psi.ArgumentList.Add(resultDir);
            using var proc=Process.Start(psi)??throw new InvalidOperationException("引擎无法启动");
            worker=proc;
            var task=proc.StandardError.ReadToEndAsync();
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(150));
            try{await proc.WaitForExitAsync(cancel.Token);}
            catch(OperationCanceledException){Stop();throw new TimeoutException("处理超时，请缩小视野。");}
            string err=await task;
            if(closing)return;
            if(proc.ExitCode!=0)throw new InvalidDataException(string.IsNullOrWhiteSpace(err)?"分析已取消或引擎意外退出。":err.Trim()[..Math.Min(err.Trim().Length,780)]);
            data=JsonSerializer.Deserialize<Analysis>(Data.Read(Path.Combine(resultDir,"analysis.json")),Data.Json)!;
            lastJob=job;
            Loupe.Result=Scene.Result=data;Loupe.Image=Data.Load(Path.Combine(resultDir,"raw.png"));
            Scene.Image=Loupe.Image;
            Scene.ShowLoose=data.Unmatched.Length<=60;
            Loose.IsChecked=Scene.ShowLoose;
            Loose.ToolTip=Scene.ShowLoose?"在骨架和候选视图标出未配对的槽端":"端点较多，已暂时隐藏粉圈。勾选即可查看。";
            List.ItemsSource=data.Candidates;
            if(data.Candidates.Count>0)List.SelectedIndex=0;
            for(int i=1;i<7;i++)Tab(i).IsEnabled=true;
            Tab(7).IsEnabled=File.Exists(Path.Combine(resultDir,"openings.png"));
            Tab(4).IsChecked=true;
            SelectRow();UpdateStats();RefreshTruth();Details.IsEnabled=true;
            Dimensions.Text=$"{data.Width} × {data.Height} px    ·    "+(data.Scale==0?"未标定":Data.F(data.Scale)+" mm/px")+$"    ·    {data.TimingsMs["total"]:F0} ms";
            Tell(data.Warnings.FirstOrDefault()??"已生成候选。单击编号查看局部边界，双击列表定位原图。评分为几何指标。");
        }catch(Exception e){if(!closing){ResetAnalysis();Error(e.Message);}}
        finally{worker=null;SetBusy(false);}
    }
}
