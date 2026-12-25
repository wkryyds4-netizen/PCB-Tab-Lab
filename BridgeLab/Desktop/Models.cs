using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;

namespace BridgeLab;

public sealed class Job
{
    public string Image { get; set; } = "";
    public string Mode { get; set; } = "top";
    public double Scale { get; set; }
    public double Tool { get; set; } = 1.6;
    public bool CheckOpenings { get; set; } = true;
    public double MaxGap { get; set; }
    public int Sensitivity { get; set; }
    public Dictionary<string,string> Lights { get; set; } = new();
}

public sealed class Analysis
{
    public int Width { get; set; }
    public int Height { get; set; }
    public double Scale { get; set; }
    public double Tool { get; set; }
    public string Mode { get; set; } = "";
    public double SlotFraction { get; set; }
    public double UnknownFraction { get; set; }
    public List<Bridge> Candidates { get; set; } = new();
    public double[][] Unmatched { get; set; } = [];
    public string[] Warnings { get; set; } = [];
    public Dictionary<string,double> TimingsMs { get; set; } = new();
}

public sealed class Bridge
{
    public string Id { get; set; } = "";
    public double[] P { get; set; } = [];
    public double[] Q { get; set; } = [];
    public double[] Center { get; set; } = [];
    public double Angle { get; set; }
    public double Width { get; set; }
    public double Gap { get; set; }
    public double Score { get; set; }
    public string Method {get;set;}="slot";
    public string Kind { get; set; } = "";
    public string[] Notes { get; set; } = [];
    public Dictionary<string,double[][]> Edges { get; set; } = new();
    public Dictionary<string,double[][]> Paths { get; set; } = new();
    public int Decision { get; set; }
    public string Review => Labels[Decision];
    public static readonly string[] Labels = ["待复核", "保留 − 侧", "保留 + 侧", "双侧保留", "误检", "需补拍", "确认有筋"];
    [JsonIgnore] public string Tag => Kind switch {"perforated"=>"邮票孔","solid"=>"实心筋",_=>"疑似筋"};
    [JsonIgnore] public string Grade => Score.ToString("0%");
    [JsonIgnore] public string GradeColor => Kind=="uncertain"?"#B05525":"#14695C";
    [JsonIgnore] public Point Mid => new(Center[0],Center[1]);
    public bool Chosen(string side) => Decision==3 || Decision==(side=="minus"?1:2);
    [JsonIgnore] public bool HasSelection => Decision is >=1 and <=3;
    public string Validity => Paths.Count==0?"无刀心":Paths.Count==1?"单侧":"双解";
}

public sealed record Specimen(string Name,string Dir,double Scale,bool Real,string Info)
{
    public override string ToString()=> (Real?"实拍   ":"模拟   ")+Name;
}

internal static class Data
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        for(;dir!=null;dir=dir.Parent)
            if(Directory.Exists(Path.Combine(dir.FullName,"samples")) &&
              (File.Exists(Path.Combine(dir.FullName,"engine","BridgeEngine.exe")) ||
               File.Exists(Path.Combine(dir.FullName,"worker","analyze.py")))) return dir.FullName;
        return AppContext.BaseDirectory;
    }
    public static string? Picture(string folder,string stem)
    {
        if(!Directory.Exists(folder))return null;
        return Directory.EnumerateFiles(folder).FirstOrDefault(p=>
          Path.GetFileNameWithoutExtension(p).Equals(stem,StringComparison.OrdinalIgnoreCase) &&
          Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".png" or ".bmp" or ".tif" or ".tiff" or ".jpeg");
    }
    public static IEnumerable<Specimen> Samples(string? photos=null)
    {
        foreach(bool real in new[]{false,true}) {
            string home=real && photos!=null ? photos : Path.Combine(Root,real?"real":"samples");
            if(!Directory.Exists(home))continue;
            foreach(string dir in Directory.GetDirectories(home).Order()) {
                string path=Path.Combine(dir,real?"source.json":"truth.json");
                if(!File.Exists(path) || Picture(dir,"top")==null)continue;
                Specimen? specimen=null;
                try {
                    using var doc=JsonDocument.Parse(File.ReadAllText(path));
                    var j=doc.RootElement;
                    string Field(string key)=>j.TryGetProperty(key,out var prop)?prop.ToString():"";
                    var title=Field("name");
                    var id=Path.GetFileName(dir);
                    specimen=new(title==""?id:(real?id+"  ":"")+title,dir,
                        real?0:j.GetProperty("scale").GetDouble(),
                        real,real?Field("notes")+"\n"+Field("author")+"\n"+Field("url")+"\n"+Field("license"):"参数化模拟图，真值只用于事后评估。");
                }catch(Exception){ /* Skip incomplete optional examples. */ }
                if(specimen!=null)yield return specimen;
            }
        }
    }
    public static BitmapSource Load(string path)
    {
        using var stream=File.OpenRead(path);
        var image=BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }
    public static void Render(FrameworkElement control,string path)
    {
        var image=new RenderTargetBitmap((int)Math.Ceiling(control.ActualWidth),(int)Math.Ceiling(control.ActualHeight),96,96,PixelFormats.Pbgra32);
        image.Render(control);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(path);
        encoder.Save(file);
    }
    public static string Read(string file)=>File.ReadAllText(file,Encoding.UTF8);
    public static void Write(string file, object value)=>File.WriteAllText(file, JsonSerializer.Serialize(value,Json),Encoding.UTF8);
    public static string F(double v)=>v.ToString("0.#####",CultureInfo.InvariantCulture);
}
