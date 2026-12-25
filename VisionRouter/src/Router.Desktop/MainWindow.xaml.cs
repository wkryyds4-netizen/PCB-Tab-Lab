using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Router.Core;

namespace Router.Desktop;

public partial class MainWindow : Window
{
    private readonly MachineLink _link;
    private readonly RunJournal _journal;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private readonly List<RunEvent> _events = [];
    private readonly TextBlock[] _coords = new TextBlock[3], _signals = new TextBlock[3];
    private readonly string _activeFile = Path.Combine(Program.DataRoot, "active.json");
    private Recipe _current;
    private RunPlan _preview;
    private MachineSnapshot? _state;
    private bool _busy, _lost, _editing, _closed, _commandPending;
    private readonly SemaphoreSlim _sendGate = new(1);
    private Phase? _previous;
    private int _shownFrames = -1;
    internal MachineSnapshot State => _state!;
    private static SolidColorBrush ColorOf(string value) => new((Color)ColorConverter.ConvertFromString(value));
    internal static bool Running(Phase phase) => phase is Phase.Locating or Phase.Checking or Phase.Preparing or Phase.Cutting or Phase.Retracting or Phase.Paused;
    internal MainWindow(MachineLink link)
    {
        InitializeComponent();
        InitPath();
        InitNumberPad();
        ScenarioBox.SelectionChanged+=(_,_)=>{ClearReview();if(!_lost&&_state!=null)DrawSnapshot(_state);};
        _link = link;
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, work.Width); MinHeight = Math.Min(MinHeight, work.Height);
        Width = Math.Min(Width,work.Width); Height = Math.Min(Height,work.Height);
        _journal = new(Program.DataRoot);
        _events.AddRange(_journal.ReadRecent(1000));
        _current = File.Exists(_activeFile) ? RecipeStore.Load(_activeFile) : RecipeStore.Demo();
        _production.Archive(_current);
        _preview = RouterModules.Milling().Preview(CurrentPanel);
        InitIndicators();
        Board.ZoomChanged += factor => ZoomLabel.Text = factor.ToString("P0",CultureInfo.InvariantCulture).Replace(" ","");
        Board.Moved += xy => Pointer.Text = xy is XY p ? $"X  {p.X:0.00}     Y  {p.Y:0.00}    mm" : "滚轮缩放   ·   右键平移";
        Board.Clicked += PickPoint;
        Pointer.Text = "滚轮缩放   ·   右键平移";
        StartBtn.IsEnabled = ResetBtn.IsEnabled = StopBtn.IsEnabled = EditTab.IsEnabled = false;
        Navigate(RunTab);
        ShowActivity();
        _clock.Tick += async (_,_) => { if (!_busy && !_commandPending) await SendAsync(Intent.Poll); };
        Loaded += async (_,_) =>
        {
            if (!Program.Testing) { await SendAsync(Intent.Poll); _clock.Start(); }
        };
        Closing += (_,e) =>
        {
            if(!Program.Testing && !_lost && _state != null && Running(_state.Phase) &&
               MessageBox.Show(this,"本板仍在仿真。退出会终止本板，并将其保留为待判。确定退出吗？",
                "退出工作站",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)
            { e.Cancel=true; return; }
            if(!ConfirmDiscard()) { e.Cancel=true; return; }
            _closed=true;
            StopFeed();
            StopPlayback();
            _clock.Stop();
        };
    }

    private void InitIndicators()
    {
        for(int i=0;i<3;i++)
        {
            var col=new StackPanel{Margin=new Thickness(10,0,1,0),VerticalAlignment=VerticalAlignment.Center};
            col.Children.Add(new TextBlock{Text="XYZ"[i]+"  /  mm",Style=(Style)FindResource("Small"),Foreground=ColorOf(i switch {0=>"#194DC8",1=>"#067453",_=>"#6743BD"})});
            _coords[i]=new TextBlock{FontFamily=new FontFamily("Consolas"),FontSize=21,Margin=new Thickness(0,5,0,0)};
            col.Children.Add(_coords[i]); Axes.Children.Add(col);
            _signals[i]=new TextBlock{FontSize=13};
            Signals.Children.Add(_signals[i]);
        }
    }
    private void SetFrames(int mode)
    {
        if(_shownFrames==mode)return;
        _shownFrames=mode;
        Frames.Children.Clear();
        for(int i=0;i<3;i++)
        {
            var error = mode==2 && i==2;
            var frame = new Border{Width=40, Height=40,Background=ColorOf("#EAF0F8"),CornerRadius=new(4),
                BorderThickness=new(2),BorderBrush=ColorOf(error?"#B62F28":mode>0?"#067453":"#B5C6DC")};
            if(mode>0)
            {
                byte[] pixels=Registration.Sample(CurrentPanel,i,mode==2).Pixels.ToArray();
                var src=BitmapSource.Create(128,128,96,96,PixelFormats.Gray8,null,pixels,128);
                frame.Child=new Image{Source=src};
                frame.ToolTip=new Image{Source=src,Height=160,Width=160};
            }
            else frame.Child = new TextBlock{Text="⊕",FontSize=22,Foreground=ColorOf("#426681"),HorizontalAlignment=HorizontalAlignment.Center};
            Frames.Children.Add(frame);
            Frames.Children.Add(new TextBlock{Text="  "+ "ABC"[i]+(error?"  ×":mode>0?"  ✓":"  —"),FontSize=14,Width=68,
                Foreground=ColorOf(error?"#B62F28":mode>0?"#067453":"#526782")});
        }
    }

    private ManualReview? _review;
    private RunPlan? _verified;
    internal bool HasReview => _review!=null;
    private void ClearReview()
    {
        _review=null;_verified=null;
        _previousBoard=null;
    }

    internal void UseReview(ManualReview review)
    {
        if(_lost||_state?.Phase!=Phase.Ready||_commandPending)throw new InvalidOperationException("当前不可采用复核记录。");
        var plan=ManualMarks.Compile(CurrentPanel,(Scenario)ScenarioBox.SelectedIndex,review);
        _review=review;_verified=plan;_previousBoard=null;
        DrawSnapshot(_state);
    }

    private void ReviewClick(object sender,RoutedEventArgs e)
    {
        if(!ReviewBtn.IsEnabled || _state?.Phase!=Phase.Ready)return;
        ClearReview();
        try
        {
            var dialog=new MarkDialog(CurrentPanel,(Scenario)ScenarioBox.SelectedIndex){ Owner=this };
            if(dialog.ShowDialog()==true && dialog.Result!=null)UseReview(dialog.Result);
            else if(!_lost) DrawSnapshot(_state);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"复核未应用",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }

    private async void ControlClick(object sender, RoutedEventArgs e)
    {
        if (_lost || _state==null || (_commandPending && sender!=StopBtn))return;
        Intent action = sender==StopBtn ? Intent.Stop : sender==ResetBtn ? Intent.Reset :
            _state.Phase==Phase.Paused ? Intent.Resume : _state.Phase==Phase.Ready ? Intent.Start : Intent.Pause;
        _commandPending=true;
        UpdateTabs();
        try { await SendAsync(action); }
        finally { _commandPending=false; UpdateTabs(); }
    }
    internal async Task SendAsync(Intent action, ManualCommand? manual = null)
    {
        if(_lost||_closed)return;
        await _sendGate.WaitAsync();
        if(_lost||_closed){_sendGate.Release();return;}
        _busy=true;
        try
        {
            var pending=action==Intent.Start?_review:null;
            if(action is Intent.Start or Intent.Reset or Intent.Manual)ClearReview();
            var reply=await _link.Exchange(new Request(action,action==Intent.Start?CurrentPanel:null,(Scenario)ScenarioBox.SelectedIndex,pending,manual));
            if(_closed)return;
            if(action!=Intent.Poll) _rejection=reply.Error;
            _manual=reply.Manual;
            if(action==Intent.Reset && reply.Error==null && _state?.Phase!=Phase.Ready &&
               reply.Snapshot.Phase==Phase.Ready)
            {
                _panelIndex=(_panelIndex+1) % int.MaxValue;
                _shownFrames=-1;
                try { _preview=Planner.Preview(CurrentPanel); }
                catch(InvalidDataException ex) { _rejection="本板预检未通过。"+ex.Message; }
            }
            _state=reply.Snapshot;
            if(reply.Events.Length>0)
            {
                _events.AddRange(reply.Events);
                if(_events.Count>1000)_events.RemoveRange(0,_events.Count-1000);
                ShowActivity();
                if(History.Visibility==Visibility.Visible)RefreshLog();
            }
            DrawSnapshot(_state);
            if(reply.Error!=null)Message.Text=reply.Error;
        }
        catch(Exception ex)
        {
            if(Program.Testing)throw;
            _lost=true; _clock.Stop();
            StartBtn.IsEnabled=ResetBtn.IsEnabled=StopBtn.IsEnabled=EditTab.IsEnabled=ApplyBtn.IsEnabled=ScenarioBox.IsEnabled=false;
            StatusLabel.Text="连接中断"; LinkText.Text="控制进程离线";
            PhaseBox.Background=ColorOf("#FFF0EE");
            StatusLabel.Foreground=Message.Foreground=ColorOf("#B62F28");
            UpdateTabs();
            foreach(var v in _signals.Concat(_coords))v.Text="未知";
            Message.Text="不再下发任务。请重启工作站，核对未决记录。"+ex.Message;
            Footer.Text=Message.Text;
        }
        finally{_busy=false;_sendGate.Release();}
    }
    private void DrawSnapshot(MachineSnapshot s)
    {
        bool running=Running(s.Phase), ready=s.Phase==Phase.Ready;
        bool alert=s.Phase is Phase.Stopped or Phase.Faulted or Phase.Unknown;
        LinkText.Text=s.Connected?"●   虚拟板卡在线":"●   板卡状态未知";
        Clock.Text=DateTime.Now.ToString("yyyy-MM-dd    HH:mm:ss");
        UpdateFooter();
        if(_previous!=s.Phase)
        {
            StatusLabel.Text=s.Phase switch
            {
                Phase.Ready=>"就绪",Phase.Locating=>"视觉定位",Phase.Checking=>"刀路预检",Phase.Preparing=>"准备加工",
                Phase.Cutting=>"切削中",Phase.Retracting=>"退刀确认",Phase.Paused=>"已暂停",Phase.Completed=>"加工完成",
                Phase.Stopped=>"已终止",Phase.Unknown=>"锁定待判",_=>"故障待判"
            };
            StatusLabel.Foreground=ColorOf(alert?"#B62F28":s.Phase==Phase.Paused?"#965516":running?"#1557EB":"#067453");
            PhaseBox.Background=ColorOf(alert?"#FFF0EE":s.Phase==Phase.Paused?"#FFF3DE":running?"#EDF4FF":"#E4F7EF");
            _previous=s.Phase;
        }
        UpdateTabs();
        ScenarioBox.IsEnabled=ready&&!_commandPending; SaveCsv.IsEnabled=!running;
        StartBtn.IsEnabled=(running || ready && _manual?.CanStart==true) && !s.PauseRequested;
        PanelNo.Text=$"仿真配准  ·  第 {_panelIndex+1} 板";
        ProgressTitle.Text=running && _manual!=null ? $"缓存 {_manual.Buffered} / {_manual.Capacity}  ·  进度" : "仿真进度";
        StartBtn.Content=s.PauseRequested?"等待当前块停稳":s.Phase==Phase.Paused?"▶    继续加工":running?"Ⅱ    请求块间暂停":_review!=null?"▶   按复核结果仿真":"▶   启动仿真 · 自动定位";
        StopBtn.IsEnabled=running; ResetBtn.IsEnabled=!running&&!ready;
        ResetBtn.Content=alert?"隔离并复位":"复位换板";
        int count=_current.Features.Length;
        Counter.Text=$"{s.Completed} / {count}  块";
        Progress.Width=340*Math.Clamp((double)s.Completed/count,0,1);
        double[] xyz=[s.Position.X,s.Position.Y,s.Position.Z];bool?[] io=[s.Clamped,s.Spindle,s.Suction];string[] names=["夹紧","主轴","吸尘"];
        for(int i=0;i<3;i++)
        {
            _coords[i].Text=s.Connected?xyz[i].ToString("0.000",CultureInfo.InvariantCulture):"—";
            _signals[i].Text=(io[i]==true?"●  ":"○  ")+names[i]+"  "+(io[i]==true?"有效":io[i]==false?"关闭":"未知");
            _signals[i].Foreground=ColorOf(io[i]==true?"#067453":io[i]==false?"#526782":"#B62F28");
        }
        var alignment=(s.Plan??_verified)?.Alignment;
        SetFrames(s.FaultCode=="V101"?2:alignment!=null?1:0);
        MarkResult.Text=s.FaultCode=="V101"?"定位未通过":alignment==null?"自动定位":$"C 点误差 {alignment.CheckError:F4} mm";
        MarkResult.ToolTip=alignment==null?"未取得定位结果":$"θ {alignment.AngleDeg:+0.000;-0.000;0}°  C 误差 {alignment.CheckError:F4} mm";
        ReviewBtn.Content=_review!=null?"重新复核":"复核 Mark";
        Message.Foreground=ColorOf(alert?"#B62F28":"#324E74");
        Message.Text=(s.FaultCode.Length>0 && !s.Message.StartsWith(s.FaultCode)?s.FaultCode+"   ":"")+s.Message+(alert?"  隔离旧板后可复位。":s.Phase==Phase.Completed?"  复位换板可再次演练。":"");
        if(ready) Message.Text=_review!=null?"本板已采用人工点位。切换场景或应用新配方将恢复自动定位。":
            $"启动将按清单顺序仿真全部 {count} 段。可先预演刀路或复核 Mark。";
        if(ready && (_rejection!=null || _manual?.CanStart==false))
        {
            Message.Foreground=ColorOf("#B62F28");
            Message.Text=_rejection ?? (_manual?.Permit==false?"运行许可已撤销。请在「手动运动」恢复许可。":
                _manual?.Homed==false?"参考已丢失。请在「手动运动」重新回零。":"Z 低于手动净空。请在「手动运动」抬升或回零。");
        }
        if(_tab==RunTab && (_previousBoard!=s.Phase || running || _lastBlock!=s.Completed))
        {
            Board.Display(s.Plan??_verified??_preview,s); _previousBoard=s.Phase;_lastBlock=s.Completed;
        }
    }
    private Phase? _previousBoard;
    private int _lastBlock=-1;
    private void ShowActivity()
    {
        Activity.Children.Clear();
        var recent=_events.AsEnumerable().Reverse().Take(3).Select(e=>(e.Time.ToLocalTime().ToString("HH:mm:ss"),e.Code,e.Message)).ToList();
        if(recent.Count==0)
        {
            recent.Add(("本地", "控制服务", "仿真板卡已就绪，未加载厂商 SDK。"));
            recent.Add(("预览", "当前配方", $"{_current.Name}  ·  {_current.Features.Length} 个切削块，刀路已通过预检。"));
            recent.Add(("示教", "操作提示", "视觉编程支持整板图、连接筋候选和手工修刀。"));
        }
        foreach(var (time,code,message) in recent)
        {
            var row=new DockPanel{Height=32,LastChildFill=true};
            row.Children.Add(new TextBlock{Text=time,Width=88,Style=(Style)FindResource("Small")});
            row.Children.Add(new TextBlock{Text=code,Width=150,Foreground=ColorOf(code is "RUN_FAULT" or "RUN_UNKNOWN"?"#B62F28":"#1557EB"),FontSize=13});
            string summary=code switch
            {
                "PLAN_READY"=>message.Split("，计划")[0]+"，轨迹已归档。",
                "BLOCK_INTENT" or "BLOCK_DONE"=>message.Split('，')[0]+"。",
                _=>message
            };
            row.Children.Add(new TextBlock{Text=summary,ToolTip=message,FontSize=13});
            Activity.Children.Add(row);
        }
    }
    private void ZoomClick(object sender,RoutedEventArgs e) => Board.Zoom(sender==Fit?0:sender==Plus?1.25:.8);
    private void NavClick(object sender,RoutedEventArgs e) => Navigate(sender==ShowLog?LogTab:sender==RecipeBtn?EditTab:sender==DraftPreviewBtn?PathTab:(Button)sender);
    private Button? _tab;
    private bool IsDraft => _editing || (_tab==PathTab && _draftPreview);
    private bool ConfirmDiscard() => Program.Testing || !IsDraft || (!IsDirty() && !Board.Teaching) ||
        MessageBox.Show(this,"离开会丢弃尚未保存的草稿或采点。要离开吗？","配方示教",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    private void UpdateTabs()
    {
        bool idle = !_commandPending && (_lost || _state is { } s && !Running(s.Phase));
        PathTab.IsEnabled=VisionTab.IsEnabled=LogTab.IsEnabled=ShowLog.IsEnabled=idle;
        if(!_lost)ScenarioBox.IsEnabled=idle && _state?.Phase==Phase.Ready;
        bool canEdit=idle && !_lost && _state?.Phase==Phase.Ready;
        ReviewBtn.IsEnabled=RecipeBtn.IsEnabled=EditTab.IsEnabled=canEdit;
        OpenTeacher.IsEnabled=NewJob.IsEnabled=TeachTab.IsEnabled=CalibrateTab.IsEnabled=canEdit;
        ManualTab.IsEnabled=canEdit && _manual?.CanManual==true;
        RecordsTab.IsEnabled=idle && !_lost;
    }

    private void UpdateFooter()
    {
        if(_lost)return;
        Footer.Text = _editing ? "配方草稿    /    板面左下原点    /    双击数值或按 F2 调出数字面板    /    选中只高亮，默认仿真全部段" :
            _tab==PathTab && _route!=null ? $"{(_draftPreview?"示教草稿":_review!=null?"本板人工复核":"工作配方")}    /    {_route.Recipe.Name}    /    独立预演    /    空移高度 Z {_route.Recipe.ClearanceZ:0.##} mm    /    从首段起点净空处开始" :
            _tab==VisionTab ? "视觉监视    /    像素坐标    /    未做实机标定" :
            _state is { RunId.Length: >0 } s ? $"运行编号   {s.RunId}     /     "+ (s.Plan==null?"尚无执行计划":$"计划   {s.Plan.Hash[..12]}") :
            "单工作台   /   逻辑 XYZ   /   本地仿真   /   未接入真实硬件";
    }

    private void Navigate(Button tab)
    {
        if(tab==_tab || !tab.IsEnabled)return;
        bool resumeDraft = tab==EditTab && IsDraft;
        if(tab!=EditTab && tab!=PathTab && !ConfirmDiscard())return;
        if(tab==PathTab)
        {
            try
            {
                if(_editing && Board.Teaching)throw new InvalidOperationException("请先完成或取消当前采点。");
                var plan = _editing ? RouterModules.Milling().Preview(Registration.ForPanel(WithFields(),_panelIndex)) : _verified??_state?.Plan??Planner.Preview(CurrentPanel);
                OpenRoute(plan,_editing);
            }
            catch(Exception ex) { Hint("无法预演。"+ex.Message,true);return; }
        }
        if(_tab==PathTab) StopPlayback();
        if(_tab==VisionTab) StopFeed();
        foreach(var b in new[]{RunTab,PathTab,VisionTab,EditTab,LogTab})
        {
            b.Background=ColorOf(b==tab?"#1557EB":"#122743");
            b.Foreground=ColorOf(b==tab?"#FFFFFF":"#C8D6E8");
        }
        _tab=tab;
        _editing=tab==EditTab;
        if(!IsDraft)_teachingReference=null;
        Workbench.Visibility=_editing||tab==RunTab?Visibility.Visible:Visibility.Collapsed;
        History.Visibility=tab==LogTab?Visibility.Visible:Visibility.Collapsed;
        PreviewPage.Visibility=tab==PathTab?Visibility.Visible:Visibility.Collapsed;
        VisionPage.Visibility=tab==VisionTab?Visibility.Visible:Visibility.Collapsed;
        Editor.Visibility=PathGrid.Visibility=_editing?Visibility.Visible:Visibility.Collapsed;
        ShowLog.Visibility=Activity.Visibility=Console.Visibility=_editing?Visibility.Collapsed:Visibility.Visible;
        DetailTitle.Text=_editing?"刀路清单":"运行动态";
        if(tab==VisionTab) { StopFeed();StartFeed(); }
        if(tab==LogTab)RefreshLog();
        if(_editing && resumeDraft)
        {
            PreviewDraft(WithFields(),PathGrid.SelectedIndex,ParametersChanged());
        }
        else if(tab==RunTab || _editing)
        {
            Board.Selected=-1;CancelTeach();Board.Zoom(0);
            if(_editing)SetDraft(_current);
            else { SetHeader(_current);Board.Display(_state?.Plan??_verified??_preview,_state); }
        }
        UpdateTabs();
        UpdateFooter();
    }
    private void SetHeader(Recipe r)
    {
        Product.Text=r.Name;Product.ToolTip=r.Name;Rev.Text="R"+r.Revision.ToString("00");
        RunDepth.Text=(-r.CutZ).ToString("0.00##",CultureInfo.InvariantCulture);
        RunClearance.Text=r.ClearanceZ.ToString("0.00##",CultureInfo.InvariantCulture);
        Spec.Text=$"{r.Width:g} × {r.Height:g} mm   /   {(r.Tool==ToolProfile.Flat?"平底刀":"U 形槽刀")} Ø{r.ToolDiameter:g}   /   {r.Feed:g} mm/s";
    }
    private void FilterChanged(object sender,TextChangedEventArgs e){if(EventTable!=null)RefreshLog();}
    private void RefreshLog()
    {
        string term=Query.Text.Trim();
        var rows=_events.AsEnumerable().Reverse()
            .Where(e=>(e.RunId+" "+e.Code+" "+e.Message).Contains(term,StringComparison.OrdinalIgnoreCase))
            .Select(e=>new{Time=e.Time.ToLocalTime().ToString("MM-dd  HH:mm:ss.fff"),e.RunId,e.Code,Block=e.BlockIndex<0?"—":(e.BlockIndex+1).ToString(),e.Message}).ToArray();
        EventTable.ItemsSource=rows;
        RecordCount.Text=$"显示 {rows.Length} 条  ·  最近 1,000 条内筛选";
        LogInfo.Text=Program.Testing?"数据目录    本次自检使用独立临时目录":"数据目录    "+Program.DataRoot;
        LogInfo.ToolTip=LogInfo.Text;
    }
    private void SaveCsvClick(object sender,RoutedEventArgs e)
    {
        var d=new SaveFileDialog{Filter="CSV 数据|*.csv",FileName="Router-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv"};
        if(d.ShowDialog(this)!=true)return;
        try{ _journal.ExportCsv(d.FileName); LogInfo.Text="已导出   "+d.FileName; }
        catch(Exception ex){ LogInfo.Text=ex.Message; }
    }
}
