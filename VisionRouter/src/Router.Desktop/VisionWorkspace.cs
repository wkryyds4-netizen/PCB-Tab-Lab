using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Router.Core;
using VisionMotion.Platform;

namespace Router.Desktop;

public partial class MainWindow
{
    private readonly IFrameAnalyzer<Spot> _detector = RouterModules.Default.Create<IFrameAnalyzer<Spot>>(RouterModules.Dot);
    private CancellationTokenSource? _liveSession;
    private bool _holding;
    private bool PanelFeed => SourcePicker.SelectedIndex==2;
    private GrayFrame? _shown;
    private Spot? _spot;
    private BitmapSource? _raw;
    internal BitmapSource? CurrentBitmap => _raw;
    internal long CurrentFrame => _shown?.Sequence ?? 0;

    private void StopFeed()
    {
        var session = _liveSession;
        _liveSession = null;
        session?.Cancel();
        _holding = false;
        _shown = null;
        _spot = null;
        _raw = null;
        LiveImage.Source = null;
        bool sdk = SourcePicker.SelectedIndex == 1;
        LiveSourceText.Text = sdk ? "工业相机   /   未连接" : "模拟取景   /   已停止";
        LiveStats.Text = "无图像";
        LiveHint.Text = sdk ? "尚未接入厂商 SDK。未打开任何设备，也不会回退到模拟图像。" :
            "仅演示合成帧。取景独立于加工，标记坐标为像素，未进行实机标定。";
        LiveResult.Text = "中心 X    —\n中心 Y    —\n中心偏差    —";
        LiveToggle.IsEnabled = !sdk;
        LiveReticle.IsEnabled = !sdk;
        LiveToggle.Content = sdk ? "等待相机 SDK" : "开始取景";
        LiveFreeze.Content = "冻结";
        LiveTeach.IsEnabled = LiveSave.IsEnabled = LiveFreeze.IsEnabled = false;
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LiveToggle == null || VisionPage == null || VisionPage.Visibility != Visibility.Visible) return;
        StopFeed();
        if (SourcePicker.SelectedIndex is 0 or 2) StartFeed();
    }

    private void StartFeed()
    {
        if (_closed || _liveSession != null || SourcePicker.SelectedIndex is not (0 or 2)) return;
        _liveSession = new();
        LiveSourceText.Text = PanelFeed?"整板取景   /   连续合成帧":"模拟取景   /   连续合成帧";
        LiveToggle.Content = "停止取景";
        LiveHint.Text = PanelFeed ? "选择「冻结整板并编程」。在图上依次标记 A、B、C 后画刀路。可用滚轮放大对准白点中心。" :
            "若要在画面上编程，请在上方切换至「整板图像 · 模拟取景」。";
        _ = CaptureLoop(_liveSession);
    }

    private async Task CaptureLoop(CancellationTokenSource session)
    {
        var stopwatch = Stopwatch.StartNew();
        long total = 0;
        double fps = 0;
        var token = session.Token;
        try
        {
            bool panel=PanelFeed;
            var recipe=_current;
            await using ICameraSource camera = panel ? new SimulatedVideo(TeachingCanvas.PanelTemplate(recipe))
                : RouterModules.Default.Create<ICameraSource>(RouterModules.Video);
            await camera.OpenAsync(new CameraSettings(panel?SimulatedVideo.PanelSerial:SimulatedVideo.Serial,CameraTrigger.Continuous),token);
            while (!token.IsCancellationRequested)
            {
                var frame = await camera.ReadAsync(null,token);
                // A frame delivered by a cancelled reader must never cover a different source.
                if (_closed || _liveSession != session || token.IsCancellationRequested) return;
                total++;
                if (stopwatch.ElapsedMilliseconds >= 500)
                {
                    fps = total / stopwatch.Elapsed.TotalSeconds;
                    stopwatch.Restart();
                    total = 0;
                }
                if (_holding) continue;
                _shown = frame;
                _raw = BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Gray8,null,
                    frame.Pixels.ToArray(),frame.Stride);
                _raw.Freeze();
                LiveFreeze.IsEnabled = LiveSave.IsEnabled = true;
                LiveStats.Text = $"{frame.Width} × {frame.Height}    /    {(fps > 0 ? fps.ToString("0.0") : "—")} fps    /    #{frame.Sequence:00000}";
                _spot = null;
                LiveTeach.IsEnabled=panel && EditTab.IsEnabled;
                if(panel)
                {
                    LiveResult.Text=$"{recipe.Name}    ·    {recipe.Width:g} × {recipe.Height:g} mm\n"+string.Join("    ",recipe.Marks.Select((m,i)=>$"{"ABC"[i]} ({m.X:g}, {m.Y:g})"));
                    DrawLiveOverlay();
                    continue;
                }
                try
                {
                    var result = _detector.Analyze(frame);
                    _spot = result;
                    LiveResult.Text = $"中心 X      {result.X:0.00} px\n中心 Y      {result.Y:0.00} px\n偏差     {result.X-frame.Width/2:+0.00;-0.00;0},  {result.Y-frame.Height/2:+0.00;-0.00;0} px";
                }
                catch (InvalidDataException ex) { LiveResult.Text = ex.Message; }
                DrawLiveOverlay();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_liveSession == session) { StopFeed(); LiveHint.Text = "取景中断。"+ex.Message; }
        }
        finally { session.Dispose(); }
    }

    private void DrawLiveOverlay()
    {
        if (_raw == null) return;
        if (LiveReticle.IsChecked != true) { LiveImage.Source = _raw; return; }
        var group = new DrawingGroup();
        using (var d = group.Open())
        {
            double w=_raw.PixelWidth,h=_raw.PixelHeight;
            d.DrawImage(_raw,new Rect(0,0,w,h));
            var center = new Pen(ColorOf("#D7FFBF5C"),.7);
            var marker = new Pen(ColorOf("#68FFDB"),.95);
            var roi = new Pen(ColorOf("#68FFDB"),.85){ DashStyle = DashStyles.Dash };
            d.DrawLine(center,new Point(0,h/2),new Point(w,h/2));
            d.DrawLine(center,new Point(w/2,0),new Point(w/2,h));
            d.DrawRectangle(null,roi,new Rect(w/2-64,h/2-64,128,128));
            if (_spot is Spot p)
            {
                d.DrawEllipse(null,marker,new Point(p.X,p.Y),16.5,16.5);
                d.DrawLine(marker,new Point(p.X-9,p.Y),new Point(p.X+9,p.Y));
                d.DrawLine(marker,new Point(p.X,p.Y-9),new Point(p.X,p.Y+9));
            }
        }
        group.Freeze();
        LiveImage.Source = new DrawingImage(group);
    }

    private void LiveLayerClick(object sender, RoutedEventArgs e) => DrawLiveOverlay();

    private void LiveClick(object sender, RoutedEventArgs e)
    {
        if(sender==LiveTeach && LiveTeach.IsEnabled)
        {
            try
            {
                var editor=FreezeForTeaching();
                editor.Owner=this;
                if(editor.ShowDialog()==true && editor.Result!=null)ReceiveDraft(editor.Result,editor.Board.CaptureReference());
            }
            catch(Exception ex){LiveHint.Text=ex.Message;}
        }
        else if (sender == LiveToggle)
        {
            if (_liveSession == null) StartFeed(); else StopFeed();
        }
        else if (sender == LiveFreeze && _shown != null)
        {
            _holding = !_holding;
            LiveFreeze.Content = _holding ? "恢复显示" : "冻结";
            LiveSourceText.Text = (PanelFeed?"整板取景":"模拟取景")+(_holding ? $"   /   已冻结 #{_shown.Sequence}" : "   /   连续合成帧");
            if (_holding) LiveStats.Text = $"{_shown.Width} × {_shown.Height}    /    {_shown.CapturedAt.ToLocalTime():HH:mm:ss.fff}";
        }
        else if (sender == LiveSave && _raw is { } captured && _shown is { } info)
        {
            var dialog = new SaveFileDialog { Filter="PNG 原始灰度图|*.png",FileName=$"SIM-{info.CapturedAt:yyyyMMdd-HHmmss}-{info.Sequence}.png" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                SaveRaw(dialog.FileName,captured);
                LiveHint.Text = $"已保存第 {info.Sequence} 帧原始灰度图。";
            }
            catch (Exception ex) { LiveHint.Text = ex.Message; }
        }
    }

    internal TeachingWindow FreezeForTeaching()
    {
        if(!EditTab.IsEnabled || !PanelFeed || _shown is not {SourceId:SimulatedVideo.PanelSerial} frame)
            throw new InvalidOperationException("请在就绪状态下选择整板图像。");
        if(!_holding)LiveClick(LiveFreeze,new RoutedEventArgs());
        var editor=new TeachingWindow(RecipeStore.Clone(_current));
        editor.Board.UseFrame(frame);
        return editor;
    }

    internal static void SaveRaw(string path, BitmapSource captured)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(captured));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
