using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace BridgeLab;
public partial class MainWindow
{
    void ZoomToCurrent(){
        if(Current is Bridge b)Scene.FocusOn(b.Mid, Math.Max(b.Width*8,(b.Gap+b.Width)*3.2));
    }
    void SelectRow(){
        changing=true;
        Bridge? b=Current;
        Decision.IsEnabled=Locate.IsEnabled=b!=null;
        Decision.SelectedIndex=b?.Decision??-1;
        Scene.Current=Loupe.Current=b;Scene.InvalidateVisual();
        Loupe.Visibility=b==null?Visibility.Collapsed:Visibility.Visible;
        Loupe.InvalidateVisual();
        TitleLine.Text=b==null?"局部检查":$"{b.Id}    {b.Tag}   ·   {b.Validity}";
        if(b==null)Detail.Text=data==null?"运行分析后可逐条核对。":"暂无候选。请查看响应图、骨架和未配对端点。";
        else{
            string unit=data!.Scale>0?$"   ≈ {b.Gap*data.Scale:F2} mm":"";
            Detail.Text=$"槽宽 {b.Width:F2} px    方向 {b.Angle:F1}°\n净跨约 {b.Gap:F1} px{unit}\n"+(b.Notes.LastOrDefault()??"");
            if(b.Method=="opening")Detail.Text=$"亮通道间疑似窄颈，约 {b.Gap:F1} px\n请核对开窗与实体桥。\n缺少可靠槽端，无刀心。";
            Detail.ToolTip=string.Join("\n",b.Notes);
        }
        changing=false;
    }
    void SetAction(int next){
        action=next;PickScale.Content=next==1?"取消标定":"两点标定";
        EditTruth.Content=next==2?"结束标注":"标注参考点";
        Scene.Measures.Clear();Scene.InvalidateVisual();
        HintStrip.Visibility=next!=0?Visibility.Visible:Visibility.Collapsed;
        Hint.Text=next==1?"按已知长度点取两端，先选第一点   ·   Esc 取消":"单击添加参考点，再点已有点删除   ·   Esc 结束";
        if(next==2)ShowTruth.IsChecked=true;
        RefreshTruth();
    }
    void ImageClick(Point point){
        if(busy||Scene.Image==null)return;
        if(action==1){
            if(Scene.Measures.Count==0){Scene.Measures.Add(point);Scene.InvalidateVisual();Hint.Text="请选择第二点   ·   Esc 取消";return;}
            double d=(point-Scene.Measures[0]).Length;
            if(d<5){Tell("两点距离不足 5 px，请重新选择第二点。");return;}
            try{
                var mm=ParseNumber(Length.Text,"已知长度",.001,10000);
                if(mm/d>100 || mm/d<.0000001)throw new InvalidDataException("比例超限，请检查标定长度。");
                Scale.Text=(mm/d).ToString("0.#########",System.Globalization.CultureInfo.InvariantCulture);
                SetAction(0);Tell($"两点间距 {d:F2} px，已更新尺度。按 F5 重新分析。");
            }catch(Exception e){Error(e.Message);}
            return;
        }
        if(action==2){
            double limit=10/Scene.TransformInfo().scale;
            var old=truth.OrderBy(q=>(q-point).Length).FirstOrDefault();
            if(truth.Count>0 && (old-point).Length<=limit)truth.Remove(old);
            else if(truth.Count<4096)truth.Add(point);
            edited=truthLoaded=partial=true;ShowTruth.IsChecked=true;RefreshTruth();return;
        }
        if(data==null)return;
        var b=data.Candidates.MinBy(t=>(point-t.Mid).Length);
        if(b!=null&&(point-b.Mid).Length<Math.Max((b.Width+b.Gap)*.65,20/Scene.TransformInfo().scale)){
            List.SelectedItem=b;List.ScrollIntoView(b);
        }
    }
    void ReadLabels(string file,bool subset){
        using var doc=JsonDocument.Parse(Data.Read(file));
        var j=doc.RootElement;
        if(Scene.Image==null)throw new InvalidDataException("请先打开照片。");
        int w=Scene.Image.PixelWidth,h=Scene.Image.PixelHeight;
        if((j.TryGetProperty("width",out var width)&&width.GetInt32()!=w)||
            (j.TryGetProperty("height",out var height)&&height.GetInt32()!=h))
            throw new InvalidDataException("参考点标注的图像尺寸不符。");
        var items=j.GetProperty("tabs");
        if(items.GetArrayLength()>4096)throw new InvalidDataException("单次最多加载 4096 个点。");
        var points=new List<Point>();
        foreach(var entry in items.EnumerateArray()){
            var p=entry.GetProperty("center");var a=new Point(p[0].GetDouble(),p[1].GetDouble());
            if(!(a.X>=0 && a.X<w && a.Y>=0 && a.Y<h))throw new InvalidDataException("标注点超出图像。");
            points.Add(a);
        }
        partial=subset||(j.TryGetProperty("partial",out var v)?v.GetBoolean():
            !Path.GetFileName(file).Equals("truth.json",StringComparison.OrdinalIgnoreCase));
        truth=points;edited=false;truthLoaded=true;RefreshTruth();
    }
    void SaveLabels(){
        if(Scene.Image==null)return;
        var dlg=new SaveFileDialog{FileName="reference.json",Filter="参考点|*.json"};
        if(dlg.ShowDialog(this)!=true)return;
        try{
            Data.Write(dlg.FileName,new{width=Scene.Image.PixelWidth,height=Scene.Image.PixelHeight,partial,tabs=truth.Select(p=>new{center=new[]{p.X,p.Y}})});
            edited=false;Tell("参考点已保存，算法不会读取标注。");
        }catch(Exception e){Error(e.Message);}
    }
    void LoadLabels(){
        if(Scene.Image==null)return;
        if(edited && MessageBox.Show(this,"载入将替换尚未保存的参考点，是否继续？","载入标注",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        var dlg=new OpenFileDialog{Filter="参考点|*.json"};
        if(dlg.ShowDialog(this)!=true)return;
        try{ReadLabels(dlg.FileName,false);ShowTruth.IsChecked=true;RefreshTruth();}
        catch(Exception e){Error("标注无效 · "+e.Message);}
    }
    void RefreshTruth(){
        Whole.IsChecked=truthLoaded&&!partial;
        Scene.References=ShowTruth.IsChecked==true?truth:[];
        Scene.InvalidateVisual();
        if(!truthLoaded){Metrics.Text="暂无参考点，可按图标注。";UpdateStats();return;}
        Metrics.Text=(partial?"局部参考":"全图参考")+" "+truth.Count+" 点";
        if(data==null)return;
        var m=Match();
        Metrics.Text+=$"   命中 {m.Count}   漏 {truth.Count-m.Count}"+(partial?"\n局部标注，不计误报":$"\n多报 {data.Candidates.Count-m.Count}    中心容差 12 px");
        Metrics.Text+=$"\n命中含待查 {m.Keys.Count(j=>data.Candidates[j].Kind=="uncertain")} 处";
        UpdateStats(m.Count);
    }
    // Independent of the detector. Find a maximum number of distinct reference/prediction pairs.
    Dictionary<int,int> Match(){
        if(data==null)return new();
        var near=truth.Select(p=>data.Candidates.Select((b,j)=>(j,d:(p-b.Mid).Length)).Where(x=>x.d<=12)
            .OrderBy(x=>x.d).Select(x=>x.j).ToArray()).ToArray();
        var owners=new Dictionary<int,int>();
        bool Pair(int i,HashSet<int> seen){
            foreach(int j in near[i])
                if(seen.Add(j)&&(!owners.TryGetValue(j,out int k)||Pair(k,seen))){owners[j]=i;return true;}
            return false;
        }
        for(int i=0;i<truth.Count;i++)Pair(i,[]);
        return owners;
    }
    void UpdateStats(int? matched=null){
        int total=data?.Candidates.Count??0;
        CountText.Text=(data?.Candidates.Count(b=>b.Decision!=0)??0)+" / "+total+" 已审";
        var comparison=data!=null && truthLoaded && truth.Count>0?$"    {(partial?"局部":"全图")}命中 {matched??Match().Count}/{truth.Count}":"";
        Stats.Text=data==null?"等待分析":$"候选 {total}"+comparison+$"    未配对 {data.Unmatched.Length}    待查像素 {data.UnknownFraction:P1}    提示 {data.Warnings.Length}";
        Stats.ToolTip=Stats.Text;
    }
    string Describe(){
        var b=new StringBuilder();
        if(sample!=null)b.AppendLine(sample.ToString()).AppendLine(sample.Info);
        b.AppendLine(Photo);
        if(data==null)return b.ToString();
        b.AppendLine().AppendLine("本次分析").AppendLine(Stats.Text).AppendLine(Dimensions.Text);
        foreach(var (key,t) in data.TimingsMs)b.AppendLine($"{key}    {t} ms");
        b.AppendLine($"槽区 {data.SlotFraction:P2}   ·   {data.Candidates.Count(c=>c.Paths.Count>0)} 处有刀心假设");
        foreach(string msg in data.Warnings)b.AppendLine("• "+msg);
        b.AppendLine().AppendLine("参考点核对").AppendLine(Metrics.Text);
        b.AppendLine("以未经人工筛选的全部候选参与最近邻增广匹配，中心距 ≤ 12 px，一对一。只评位置。");
        if(Current is Bridge row){
            b.AppendLine().AppendLine($"{row.Id}   {row.Tag}   几何评分 {row.Grade}   {row.Review}");
            b.AppendLine($"中心  ({row.Mid.X:F2}, {row.Mid.Y:F2}) px     p → q   {row.Angle:F1}°");
            foreach(var note in row.Notes)b.AppendLine("• "+note);
            foreach(var (name,lines) in new[]{("推断边",row.Edges),("刀心假设",row.Paths)})
                foreach(var (side,q) in lines)b.AppendLine($"{name} {(side=="minus"?"−":"+")}  ({q[0][0]:F2}, {q[0][1]:F2}) → ({q[1][0]:F2}, {q[1][1]:F2}) px");
        }
        b.AppendLine().AppendLine("原图左上像素中心为原点，向右为 X 正，向下为 Y 正。正侧法线为 (−uy, ux)。");
        b.AppendLine("两点标定仅确定局部比例，不校正透视和镜头畸变。评分是几何启发值，不是正确概率。");
        return b.ToString();
    }
    void ShowText(string title,string text){
        var box=new TextBox{Text=text,TextWrapping=TextWrapping.Wrap,IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=14,Padding=new Thickness(22),BorderThickness=new Thickness(0)};
        TextBlock.SetLineHeight(box,25);
        new Window{Title=title,Owner=this,Width=705,Height=Math.Min(700,ActualHeight-30),Content=box,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily}.ShowDialog();
    }
    void ExportReport(){
        if(data==null||lastJob==null)return;
        var dlg=new OpenFolderDialog{Title="选择父目录，将创建独立的实验记录子目录"};
        if(dlg.ShowDialog(this)!=true)return;
        try{
            var output=Path.Combine(dlg.FolderName,"BridgeLab-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            ExportTo(output);dirty=edited=false;
            Tell("已导出到 "+output);
            MessageBox.Show(this,output,"已保存实验记录");
        }catch(Exception e){Error("导出未完成 · "+e.Message);}
    }
    void ExportTo(string output){
        if(data==null || lastJob==null || !DataEqual(MakeJob(),lastJob))throw new InvalidOperationException("当前参数与分析结果不一致，请重新分析。");
        if(Directory.Exists(output))throw new IOException("目标目录已存在。");
        Directory.CreateDirectory(output);
        foreach(var path in Directory.GetFiles(resultDir))File.Copy(path,Path.Combine(output,Path.GetFileName(path)));
        var match=Match();
        Data.Write(Path.Combine(output,"review.json"),new{job=lastJob,source=sample?.Info,
            units="px",origin="image top left, y down",candidates=data.Candidates,
            truthLoaded,partial,matches=match.Select(k=>new{id=data.Candidates[k.Key].Id,reference=k.Value+1}),tolerancePx=12});
        if(truthLoaded)Data.Write(Path.Combine(output,"reference.json"),new{width=data.Width,height=data.Height,partial,tabs=truth.Select(p=>new{center=new[]{p.X,p.Y}})});
        var csv=new StringBuilder("编号,类型,中心X_px,中心Y_px,切向角_deg,槽宽_px,净跨_px,几何评分,复核,刀心假设数,匹配参考点\n");
        var cut=new StringBuilder("编号,保留侧,起X_px,起Y_px,终X_px,终Y_px,起X_mm,起Y_mm,终X_mm,终Y_mm,刀径_mm\n");
        for(int i=0;i<data.Candidates.Count;i++){
            var c=data.Candidates[i];
            csv.AppendLine(string.Join(',',c.Id,c.Tag,Data.F(c.Mid.X),Data.F(c.Mid.Y),Data.F(c.Angle),Data.F(c.Width),Data.F(c.Gap),Data.F(c.Score),c.Review,c.Paths.Count.ToString(),match.TryGetValue(i,out var k)?(k+1).ToString():""));
            foreach(var (side,line) in c.Paths.Where(p=>c.Chosen(p.Key))){
                var xy=line.SelectMany(p=>p).ToArray();
                cut.AppendLine(c.Id+","+side+","+string.Join(',',xy.Concat(xy.Select(x=>data.Scale*x)).Append(data.Tool).Select(Data.F)));
            }
        }
        File.WriteAllText(Path.Combine(output,"candidates.csv"),csv.ToString(),Encoding.UTF8);
        File.WriteAllText(Path.Combine(output,"reviewed-lines.csv"),cut.ToString(),Encoding.UTF8);
        var visual=new Viewer{Image=Loupe.Image,Result=data,Layer=4,ShowLoose=true};
        double scale=Math.Min(1,3600.0/Math.Max(data.Width,data.Height));
        Size size=new(data.Width*scale+28,data.Height*scale+28);
        visual.Measure(size);visual.Arrange(new Rect(size));visual.UpdateLayout();
        Data.Render(visual,Path.Combine(output,"overview.png"));
        Data.Render(Scene,Path.Combine(output,"view.png"));
        File.WriteAllText(Path.Combine(output,"说明.txt"),
            "仅供算法验证，所有坐标均以原图左上像素中心为原点，Y 向下。mm 列仅按图像尺度换算。不可用于下发加工。\n"+
            "analysis.json 为引擎原始输出。review.json 含复核标签。reviewed-lines.csv 仅列人工选定侧，可能为空。overview 和 view 用于浏览，勿从截图量尺寸。\n\n"+Describe());
    }
}
