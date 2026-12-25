using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Router.Core;

namespace Router.Desktop;

/// <summary>Exercise actual WPF views and the separate engine over a private test pipe and profile.</summary>
internal static partial class DesktopCheck
{
    internal static int Run(MainWindow w, string folder)
    {
        Directory.CreateDirectory(folder);
        var report=new List<string>();
        void Verify(bool ok,string description)
        {
            if(!ok)throw new InvalidOperationException(description);
            report.Add("PASS   "+description);
        }
        void Press(Button b)
        {
            if (!b.IsEnabled) throw new InvalidOperationException("控件不可用 "+b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Snap(string name,Grid? view=null)
        {
            var panel=view??w.Workspace;
            panel.Measure(new Size((int)panel.Width,(int)panel.Height));
            panel.Arrange(new Rect(0,0,(int)panel.Width,(int)panel.Height));
            panel.UpdateLayout();
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(panel.UpdateLayout));
            panel.UpdateLayout();
            var target=new RenderTargetBitmap((int)panel.Width,(int)panel.Height,96,96,PixelFormats.Pbgra32);
            target.Render(panel);
            using var f=File.Create(Path.Combine(folder,name+".png"));
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(target));png.Save(f);
        }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(w.Dispatcher));
        void Send(Intent action)
        {
            var task = w.SendAsync(action);
            var frame = new DispatcherFrame();
            task.GetAwaiter().OnCompleted(() => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }
        void Until(Func<MachineSnapshot,bool> predicate)
        {
            var timer=Stopwatch.StartNew();
            while(!predicate(w.State))
            {
                // This test has no Application.Run loop. Drain background-priority timers, too.
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(()=>{}));
                Thread.Sleep(7);Send(Intent.Poll);
                if(timer.Elapsed.TotalSeconds>20)throw new InvalidOperationException($"等待超时 {w.State} {w.RouteStatus.Text} {w.LiveHint.Text}");
            }
        }
        Send(Intent.Poll);
        Verify(Environment.Is64BitProcess&&w.State.Phase==Phase.Ready&&w.StartBtn.IsEnabled,"x64 WPF 与独立仿真进程已连接");
        var samples = Path.Combine(AppContext.BaseDirectory,"samples");
        Verify(Planner.Preview(RecipeStore.Load(Path.Combine(samples,"PANEL-04.json"))).Hash==Planner.Preview(RecipeStore.Demo()).Hash,"导入八块示例配方");
        var arc = Planner.Preview(RecipeStore.Load(Path.Combine(samples,"ARC-02.json")));
        Verify(arc.Blocks[0].BoardPath.Length>2 && arc.Recipe.Obstacles.Length==1,"导入圆弧与禁区");
        bool refused=false;
        try { RecipeStore.Load(Path.Combine(samples,"REJECT-CLAMP.json")); }
        catch (InvalidDataException error) when(error.Message.Contains("Clamp")){refused=true;}
        Verify(refused,"拒绝中段穿过夹具的弧线");
        Snap("01-ready");
        CheckProgramming(w,folder,Verify,Press,(name,view)=>Snap(name,view),Send,Until);
        foreach(var bounds in new[]{new Size(1280,795), new Size(916,560)})
        {
            w.Surface.Measure(bounds);
            w.Surface.Arrange(new Rect(bounds));
            w.Surface.UpdateLayout();
            bool Visible(FrameworkElement item)
            {
                var extent=item.TransformToAncestor(w.Surface).TransformBounds(new Rect(item.RenderSize));
                return extent.Height>18 && extent.Width>18 && new Rect(bounds).Contains(extent);
            }
            Verify(Visible(w.PathTab) && Visible(w.VisionTab) && Visible(w.StartBtn) && Visible(w.StopBtn)
                && Visible(w.ResetBtn),$"缩放到 {bounds.Width}×{bounds.Height} 可见导航和控制键");
        }
        w.Surface.Measure(new Size(1440,900));
        w.Surface.Arrange(new Rect(0,0,1440,900));
        w.Surface.UpdateLayout();
        var original = w.State.Position;
        Press(w.PathTab);
        Verify(w.RouteList.Items.Count==8 && w.RouteBoard.DrawLinks && !w.Playing,"工作配方八段刀路和空移图层");
        Press(w.RouteNext);Press(w.RouteNext);Press(w.RoutePrev);
        Verify(w.RouteList.SelectedIndex==1 && w.CursorSeconds>0,"前后逐段跳转");
        w.RouteList.SelectedIndex=2;
        var timeline=new PathPlayback(Planner.Preview(RecipeStore.Demo()));
        w.RouteSeek.Value=100*(timeline.CutStart(2)+timeline.CutDuration(2)*.5)/timeline.Duration;
        Verify(w.RouteStatus.Text.Contains("切削") && w.RouteList.SelectedIndex==2,"拖动时间轴到 T03 中段");
        Snap("06-route");
        w.ShowLinks.IsChecked=false;
        w.ShowLinks.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Verify(!w.RouteBoard.DrawLinks,"关闭空移图层");
        w.ShowLinks.IsChecked=true;w.ShowLinks.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Press(w.RouteReset);
        w.RouteSpeed.SelectedIndex=3;
        Press(w.RoutePlay);
        Until(_=>w.CursorSeconds>.15);
        Press(w.RoutePlay);
        Verify(!w.Playing && w.CursorSeconds>.15 && w.State.Position==original && w.State.RunId.Length==0,
            "四倍速播放与暂停不改变控制进程位置和运行号");
        w.RouteSeek.Value=100;
        Verify(w.RouteStatus.Text.Contains("完成") && w.RouteList.SelectedIndex==7,"时间轴末端完成");
        Press(w.RoutePlay);Press(w.VisionTab);
        Until(_=>w.CurrentFrame>=14);
        Verify(!w.Playing && w.LiveResult.Text.Contains("px") && w.LiveStats.Text.Contains("fps"),"切页停止刀路，连续取景提供像素结果和帧率");
        Snap("07-vision");
        Press(w.LiveFreeze);
        long frozen=w.CurrentFrame;
        Thread.Sleep(110); Send(Intent.Poll);
        Verify(w.CurrentFrame==frozen && w.LiveSourceText.Text.Contains("冻结"),"冻结期间保持同一帧");
        string imagePath=Path.Combine(folder,"raw.png");
        MainWindow.SaveRaw(imagePath,w.CurrentBitmap!);
        var image=BitmapFrame.Create(new Uri(Path.GetFullPath(imagePath)),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        Verify(image.PixelWidth==512 && image.PixelHeight==384 && image.Format==PixelFormats.Gray8,"保存不带十字分划的原始灰度 PNG");
        Press(w.LiveFreeze);
        Until(_=>w.CurrentFrame>frozen);
        Press(w.LiveToggle);
        Verify(w.CurrentFrame==0 && w.LiveImage.Source==null && !w.LiveSave.IsEnabled,"停止清除取景结果");
        Press(w.LiveToggle);Until(_=>w.CurrentFrame>0);
        w.SourcePicker.SelectedIndex=1;
        Thread.Sleep(75); Send(Intent.Poll);
        Verify(w.CurrentFrame==0 && w.LiveImage.Source==null && !w.LiveToggle.IsEnabled && !w.LiveSave.IsEnabled &&
            w.LiveSourceText.Text.Contains("未连接"),"工业相机未接入时停止模拟源且没有残留图像");
        Snap("08-sdk");
        w.SourcePicker.SelectedIndex=0;
        Until(_=>w.CurrentFrame>0);
        Press(w.RunTab);
        Verify(w.CurrentFrame==0 && w.State.Position==original && w.State.Phase==Phase.Ready && w.State.RunId.Length==0,
            "离开视觉页清空图像，控制进程仍就绪");

        w.PickPoint(new XY(59,100));
        Verify(w.Editor.Visibility==Visibility.Visible && w.PathGrid.SelectedIndex==0,"工作台点选连接筋直接进入示教并定位原段");
        Press(w.DownBtn);
        Verify(w.PathGrid.SelectedIndex==1,"选中段下移");
        Press(w.UpBtn);
        Press(w.ReverseBtn);
        Press(w.OnlyBtn);
        Verify(w.PathGrid.Items.Count==1 && w.UndoBtn.IsEnabled,"仅留此段只影响草稿，允许撤销");
        Press(w.DraftPreviewBtn);
        Verify(w.RouteList.Items.Count==1 && w.RouteDetail.Text.Contains("64,  100"),"反向后按新起点预演一段");
        Press(w.EditTab);Press(w.UndoBtn);
        Verify(w.PathGrid.Items.Count==8,"返回示教后撤销仅留选择");
        Press(w.RunTab);Press(w.RecipeBtn);
        w.LoadDraft(arc.Recipe);
        Press(w.PathTab);
        var arcPlayer=new PathPlayback(arc);
        w.RouteSpeed.SelectedIndex=1;
        w.RouteSeek.Value=100*(arcPlayer.CutStart(1)+arcPlayer.CutDuration(1)*.62)/arcPlayer.Duration;
        Snap("09-arc");
        Verify(w.RouteList.Items.Count==4 && w.RouteList.SelectedIndex==1 && w.RouteDetail.Text.Contains("右侧保留")
            && w.RouteBoard.Hit(arc.Blocks[1].BoardPath[8])==1,"圆弧刀补预演、夹具禁区和轨迹命中");
        Press(w.RunTab);
        Verify(w.Rev.Text=="R01" && w.Product.Text=="PANEL-04","退出圆弧草稿不替换工作配方");
        Press(w.EditTab);Press(w.TeachBtn);w.PickPoint(new XY(54,110));
        Press(w.PathTab);
        Verify(w.Editor.Visibility==Visibility.Visible && w.Board.Teaching && w.Board.TeachStart!=null,"未完成采点时保留起点并阻止预演");
        w.PickPoint(new XY(65,110));
        Verify(w.PathGrid.Items.Count==9,"两点示教得到第九段");
        w.Diameter.Text="0";Press(w.ValidateBtn);
        Verify(w.EditorHint.Text.Contains("未通过"),"刀径为零被拒绝");
        Press(w.PathTab);
        Verify(w.Editor.Visibility==Visibility.Visible && w.EditorHint.Text.Contains("无法预演"),"无效草稿阻止预演且保留编辑页");
        w.Diameter.Text="1.6";Press(w.ValidateBtn);
        Snap("02-edit");
        Press(w.PathTab);
        Verify(w.RouteList.Items.Count==9 && w.Footer.Text.Contains("草稿") && !File.Exists(Path.Combine(Program.DataRoot,"active.json")),
            "预演九段草稿未应用到生产工作台");
        Press(w.EditTab);
        Verify(w.PathGrid.Items.Count==9 && w.Diameter.Text=="1.6","从预览返回保留草稿");
        Press(w.ApplyBtn);
        Verify(w.Product.Text=="PANEL-04" && w.Rev.Text=="R02" && File.Exists(Path.Combine(Program.DataRoot,"active.json")),"保存并切换到 R02");
        Press(w.StartBtn);Until(s=>s.ActiveIndex>=0);
        Press(w.StartBtn);Until(s=>s.Phase==Phase.Paused);
        Verify(w.State.Completed==1&&w.State.Position.Z==8,"第一块退出并停稳后暂停");
        Verify(!w.PathTab.IsEnabled && !w.VisionTab.IsEnabled && !w.EditTab.IsEnabled && w.StopBtn.IsEnabled,"暂停期间控制按钮保持可用，锁定导航");
        Press(w.StartBtn);Until(s=>s.Completed>=2&&s.Phase==Phase.Cutting);
        Snap("03-running");
        Until(s=>s.Phase==Phase.Completed);
        Verify(w.State.Completed==9&&File.Exists(Path.Combine(Program.DataRoot,"plans",w.State.RunId+".json")),"完整执行九段且归档计划");
        Press(w.ResetBtn);Until(s=>s.Phase==Phase.Ready);
        foreach(var (scenario,code) in new[]{(1,"V101"),(2,"M401"),(3,"P202"),(4,"T301")})
        {
            w.ScenarioBox.SelectedIndex=scenario;
            Send(Intent.Start);Until(s=>s.Phase is Phase.Faulted or Phase.Unknown);
            Verify(w.State.FaultCode==code&&!w.StartBtn.IsEnabled&&w.ResetBtn.IsEnabled,"故障锁定 "+code);
            if(scenario==2)Snap("04-fault");
            Send(Intent.Reset);
        }
        w.ScenarioBox.SelectedIndex=0;
        Send(Intent.Start);Until(s=>s.ActiveIndex>=0);Press(w.StopBtn);Until(s=>s.Phase==Phase.Stopped);
        Verify(w.State.Completed==0,"中途终止不会计入完成块");
        Press(w.LogTab);w.Query.Text="BLOCK_DONE";
        Verify(w.EventTable.Items.Count==9,"历史仅含九条有效完成事件");
        w.Query.Text="";Snap("05-history");
        Press(w.RunTab);Send(Intent.Reset);
        Press(w.RecipeBtn);
        var u=RecipeStore.Load(Path.Combine(samples,"U-03.json"));
        w.Example("连续 U 形与槽刀","U-03").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Verify(w.PathGrid.Items.Count==3 && w.Product.Text=="U-03","从示例菜单直接打开 U-03 草稿");
        Verify(w.ToolPicker.SelectedIndex==1 && w.CutZ.Text=="0.4" && w.SafeZ.Text=="8"
            && w.ToolNote.Text.Contains("1.6"),"载入 U 形槽刀，切深以正数显示且计算理想槽宽");
        var pad=new NumberPad(NumberPad.DepthField,"0.4");
        pad.Entry.SelectAll();pad.KeyIn("9");
        Verify(!pad.Accept.IsEnabled,"数字面板越界禁用确定");
        pad.Entry.SelectAll();pad.KeyIn(".");pad.KeyIn("4");
        Verify(pad.Accept.IsEnabled && pad.Result=="0.4","数字面板输入小数并校验范围");
        Snap("17-number-pad",pad.PanelRoot);
        w.CutZ.Text="-0.4";Press(w.ValidateBtn);
        Verify(w.EditorHint.Text.Contains("未通过"),"切入深度负数拒绝，禁止重复取反");
        w.CutZ.Text="0.4";w.SafeZ.Text="31";Press(w.ValidateBtn);
        Verify(w.EditorHint.Text.Contains("未通过"),"抬刀高度超过仿真范围时拒绝");
        w.SafeZ.Text="9"; w.ToolPicker.SelectedIndex=0;
        Verify(w.ToolNote.Text.Contains("平底"),"同一刀路可以独立更换刀具截面");
        w.ToolPicker.SelectedIndex=1;
        Press(w.UTeachBtn);w.PickPoint(new(80,110));w.PickPoint(new(108,110));
        w.PickPoint(new(94,109));
        Verify(w.Board.Teaching && w.PathGrid.Items.Count==3,"U 形第三点太浅时保留前两点供重选");
        Press(w.UndoBtn);
        Verify(w.Board.TeachSecond==null&&w.Board.TeachStart!=null,"撤销单个 U 形采样点");
        w.PickPoint(new(108,110));
        Snap("10-teaching-u");
        w.PickPoint(new(94,82));
        Verify(!w.Board.Teaching && w.PathGrid.Items.Count==4 && w.PathGrid.SelectedIndex==3,"三点 U 形生成单一连续切削块");
        Press(w.ReverseBtn);
        Snap("11-tool");
        Press(w.DraftPreviewBtn);
        var reversed=RecipeStore.Demo() with{Features=[..u.Features,UShapeGeometry.Create("U04",new(108,110),new(80,110),new(94,82))],
            Tool=u.Tool,ToolDiameter=2,ClearanceZ=9,CutZ=-.4};
        var t=new PathPlayback(Planner.Preview(reversed));
        w.RouteSeek.Value=100*(t.CutStart(1)+t.CutDuration(1)*.57)/t.Duration;
        Snap("12-u-route");
        Verify(w.RouteList.Items.Count==4 && w.RouteList.SelectedIndex==1,"独立预演连续 U 形并跳段");
        Press(w.EditTab);Press(w.ApplyBtn);
        var used=RecipeStore.Load(Path.Combine(Program.DataRoot,"active.json"));
        Verify(used.Tool==ToolProfile.UGroove && used.CutZ==-.4 && used.ClearanceZ==9 &&
            used.Features.Length==4 && used.Features[3].From.X==108,"正深度保存为负切削 Z 并保留槽刀、反向端点和抬刀高度");

        used=w.CurrentPanel;
        var wrong=new MarkDialog(used,Scenario.MarkMismatch);
        Press(wrong.ConfirmPoint);Press(wrong.ConfirmPoint);Press(wrong.ConfirmPoint);
        Verify(!wrong.AcceptReview.IsEnabled && wrong.Result==null && wrong.Outcome.Text.Contains("未通过"),"三点错配不能人工覆盖");
        Snap("13-mark-rejected",wrong.ReviewSurface);
        var dlg=new MarkDialog(used,Scenario.Normal);
        dlg.PickImage(60,60);
        Verify(!dlg.ConfirmPoint.IsEnabled && !dlg.AcceptReview.IsEnabled,"点到背景不能采用，允许恢复");
        Press(dlg.Restore);
        var autoA=ManualMarks.Detect(used,Scenario.Normal)[0];
        var pickX=Math.Round(autoA.X)+.5;var pickY=Math.Round(autoA.Y);
        dlg.PickImage((pickX+.5)*4,(pickY+.5)*4);Press(dlg.MoveRight);
        Verify(dlg.Coordinate.Text.Contains($"{pickX+.25:0.00}") && dlg.Coordinate.Text.Contains($"{pickY:0.00}"),"图像点选和 0.25 px 微调换算准确");
        Snap("14-mark-pick",dlg.ReviewSurface);
        Press(dlg.ConfirmPoint);Press(dlg.ConfirmPoint);Press(dlg.ConfirmPoint);
        Verify(dlg.AcceptReview.IsEnabled && dlg.Result!=null,"逐点确认后重新计算通过");
        Snap("15-mark-confirm",dlg.ReviewSurface);
        Press(dlg.PointB);Press(dlg.MoveUp);
        Verify(dlg.Result==null && !dlg.AcceptReview.IsEnabled,"复核通过后再次调整，原结果立即失效");
        Press(dlg.Restore);Press(dlg.ConfirmPoint);
        w.UseReview(dlg.Result!);w.ScenarioBox.SelectedIndex=1;
        Verify(!w.HasReview,"切换场景废弃单板复核记录");
        w.ScenarioBox.SelectedIndex=0;
        w.UseReview(dlg.Result!);
        var expected=ManualMarks.Compile(used,Scenario.Normal,dlg.Result!);
        Press(w.PathTab);
        Verify(w.Footer.Text.Contains("人工复核"),"采用人工定位后刀路页标明来源");
        Press(w.RunTab);Snap("16-reviewed");
        Press(w.StartBtn);Until(s=>s.Phase==Phase.Completed);
        Verify(!w.HasReview && w.State.Completed==4 && w.State.Plan?.Hash==expected.Hash && w.State.Position.Z==9,
            "控制进程采用同一复核结果执行四条 U 形，抬至指定净空并清除单次记录");
        Press(w.LogTab);w.Query.Text="MANUAL_REVIEW";
        Verify(w.EventTable.Items.Count==1,"人工复核摘要可追溯");
        CheckProduction(w,Verify,Press,(name,view)=>Snap(name,view),Send,Until);
        var store=new RunJournal(Program.DataRoot);
        store.ExportCsv(Path.Combine(folder,"runs.csv"));
        Verify(store.UnfinishedRunId()==null,"终态记录完整");
        RecipeStore.Save(Path.Combine(folder,"PANEL-04.json"),RecipeStore.Demo());
        report.Add("Runtime "+Environment.Version+"  "+System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        File.WriteAllLines(Path.Combine(folder,"passed.txt"),report);
        return 0;
    }
}
