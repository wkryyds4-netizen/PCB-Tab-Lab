using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Router.Core;

namespace Router.Desktop;

internal static partial class DesktopCheck
{
    // Contract fixture only. It never opens an archive and is never registered in the product.
    private sealed class FixtureRecognizer(BridgeBatch batch) : IOdbBridgeRecognizer
    {
        public Task<BridgeBatch> RecognizeAsync(string odbJobPath, CancellationToken cancellationToken=default) =>
            odbJobPath=="fixture.tgz" ? Task.FromResult(batch)
             : Task.FromException<BridgeBatch>(new InvalidDataException("模拟识别器失败"));
    }

    private static void CheckProgramming(MainWindow w,string folder, Action<bool,string> check,
        Action<Button> press, Action<string,Grid> snap, Action<Intent> send, Action<Func<MachineSnapshot,bool>> until)
    {
        var motion=new MotionDialog(w.ManualState!,w.SendManual);
        void Do(ManualAction action,double step=0)
        {
            var task=motion.DispatchAsync(new(action,step));
            var loop=new DispatcherFrame();
            task.GetAwaiter().OnCompleted(()=>loop.Continue=false);
            Dispatcher.PushFrame(loop);
            task.GetAwaiter().GetResult();
        }
        Do(ManualAction.JogX,5);
        check(motion.Current.Position.X==5 && w.State.Position.X==5,"点动经管道确认并反馈坐标");
        Do(ManualAction.JogZ,-1);
        check(!w.StartBtn.IsEnabled && !motion.XPlus.IsEnabled,"低于手动净空禁用横移和启动");
        Do(ManualAction.Home);Do(ManualAction.LosePermit);
        send(Intent.Start);
        check(!w.StartBtn.IsEnabled && w.State.Phase==Phase.Ready && w.State.RunId=="","撤销许可后控制进程也拒绝自动任务");
        Do(ManualAction.RestorePermit);Do(ManualAction.LoseReference);
        check(!w.StartBtn.IsEnabled && !motion.XPlus.IsEnabled,"参考丢失禁用点动和启动");
        Do(ManualAction.Home);
        check(w.StartBtn.IsEnabled && w.State.Position==new XYZ(0,0,8),"重新回零恢复就绪");
        snap("18-motion",motion.MotionSurface);

        var demo=RecipeStore.Demo();
        var wizard=new NewProductDialog(demo);
        wizard.ProductName.Text="SENSOR-04";
        wizard.BoardHeight.Text="0";
        check(!wizard.Next.IsEnabled,"新产品尺寸无效时不能进入编程");
        wizard.BoardHeight.Text="120";
        var blank=wizard.ValidateForm()!;
        check(blank.Features.Length==0 && wizard.Next.IsEnabled && blank.Marks.Length==3,"新的板定义从空白开始");
        snap("19-new-product",wizard.Sheet);
        var calibration=new CalibrationDialog(demo);
        calibration.PixelScale.Text="NaN";
        check(!calibration.ApplyCalibration.IsEnabled,"无效像素比例禁止采用");
        press(calibration.ResetDefaults);
        calibration.ToolX.Text="3.15";
        check(calibration.TryBuild(out var calibrated) && calibrated?.Calibration?.ToolOffset.X==3.15 &&
            Math.Abs(Planner.Preview(calibrated).Blocks[0].AxisPath[0].X-Planner.Preview(demo).Blocks[0].AxisPath[0].X+.15)<1e-8,
            "刀轴偏置改动参与实际轴目标计算");
        snap("20-calibration",calibration.CalibrationSurface);

        var teacher=new TeachingWindow(demo);
        string path=Path.Combine(folder,"panel-photo.png");
        MainWindow.SaveRaw(path,teacher.Board.Photo);
        teacher.Board.LoadPhoto(path);
        check(!teacher.LineBtn.IsEnabled && !teacher.TryAccept(),"载入照片使演示图坐标失效，禁止采点和提交");
        snap("21-register",teacher.Sheet);
        teacher.Board.Inspect(teacher.Board.Screen(new XY(126,1126)));
        snap("35-loupe",teacher.Sheet);
        void Pick(TeachingWindow win,double x,double y)
        {
            var uv=new XY(26+x*10,26+(120-y)*10);
            win.Board.SelectPoint(win.Board.Screen(uv));
        }
        void Register(TeachingWindow win,double cx=18)
        {
            Pick(win,10,10);Pick(win,190,10);Pick(win,cx,110);
        }
        Register(teacher,20);
        check(!teacher.Board.Calibrated && teacher.Board.Status.Contains("误差"),"照片独立 C 超差不放行");
        Register(teacher);
        check(teacher.Board.Calibrated && teacher.AcceptBtn.IsEnabled,"整板照片标定通过");
        Pick(teacher,59,100);
        check(teacher.SelectedIndices.SequenceEqual([0]),"在图像上命中首段");
        press(teacher.MultiBtn);Pick(teacher,59,64);
        check(teacher.SelectedIndices.SequenceEqual([0,1]),"多选联动刀路清单");
        press(teacher.SelectBtn);Pick(teacher,59,100);press(teacher.TrimTab);
        teacher.FieldA.Text="-20";teacher.FieldB.Text="0";
        press(teacher.ApplyBtn);
        check(teacher.Draft.Features[0]==demo.Features[0],"缩短过量时原刀路不变");
        teacher.FieldA.Text=".5";teacher.FieldB.Text="-1";press(teacher.ApplyBtn);
        check(teacher.Draft.Features[0].From.X==53.5 && teacher.Draft.Features[0].To.X==63,"两端独立延长和缩短");
        snap("22-trim",teacher.Sheet);
        press(teacher.EndpointsTab);
        press(teacher.PickStartBtn);
        Pick(teacher,53,100);
        check(teacher.Draft.Features[0].From.X==53.5 && teacher.FieldA.Text=="53","图上重选起点待应用，不立即改稿");
        press(teacher.ApplyBtn);
        press(teacher.PickEndBtn);Pick(teacher,66,100);
        snap("34-reteach",teacher.Sheet);
        press(teacher.ApplyBtn);
        check(teacher.Draft.Features[0].From.X==53 && teacher.Draft.Features[0].To.X==66,
            "图上重选两端后先应用并整板预检");
        press(teacher.LeftBtn);
        check(teacher.Draft.Features[0].Side==OffsetSide.KeepLeft,"保留侧与刀径补偿生效");
        press(teacher.UndoBtn);press(teacher.RedoBtn);
        check(teacher.Draft.Features[0].Side==OffsetSide.KeepLeft,"撤销和重做保留侧变更");

        var zones=new FixtureDialog(teacher.Draft,teacher.Board.CaptureReference());
        zones.Pick(new(57,98));zones.Pick(new(61,102));press(zones.Add);
        check(zones.Draft.Obstacles.Length==0 && zones.Feedback.Text.Contains("干涉"),"图像标注禁区时拦截已有刀路");
        press(zones.Reset);zones.Pick(new(97,76));zones.Pick(new(103,88));
        zones.HeightBox.Text="8";press(zones.Add);
        check(zones.Draft.Obstacles.Length==0 && !zones.Accept.IsEnabled,"夹具等于净空时保留角点供修正");
        zones.HeightBox.Text="4";press(zones.Add);
        check(zones.Draft.Obstacles.Length==1 && zones.Accept.IsEnabled,"有效夹具区域可加入当前草稿");
        snap("36-fixture",zones.Sheet);
        teacher.AcceptFixtures(zones.Draft);
        press(teacher.UndoBtn);
        check(teacher.Draft.Obstacles.Length==0,"禁区修改可以单独撤销");
        press(teacher.RedoBtn);
        var bridge=new BridgeDialog(teacher.Draft);
        check(!bridge.RunRecognizer.IsEnabled,"缺少 ODB++ 适配器时不接受原始作业文件");
        var fixture=BridgeReview.Load(teacher.Draft,Path.Combine(AppContext.BaseDirectory,"samples","BRIDGES-04.json")).Batch;
        var linked=new BridgeDialog(teacher.Draft,new FixtureRecognizer(fixture));
        check(linked.LoadJobAsync("fixture.tgz").GetAwaiter().GetResult() && !linked.Confirm.IsEnabled,
            "注入测试适配器后候选仍需勾选");
        press(linked.SelectAll);
        check(linked.BuildDraft().Features.Length==12 && !linked.LoadJobAsync("fail").GetAwaiter().GetResult() &&
            !linked.Confirm.IsEnabled && linked.Candidates.Items.Count==0,"识别器异常时不保留上一批候选或勾选");
        press(bridge.Example);
        check(bridge.Candidates.Items.Count==4 && !bridge.Confirm.IsEnabled,"四条 ODB++ 示例候选默认全部未勾选");
        press(bridge.SelectAll);
        var plus=bridge.BuildDraft();
        snap("23-bridges",bridge.BridgeSurface);
        check(teacher.ImportCandidate(plus) && teacher.Draft.Features.Length==12 && teacher.SelectedIndices.Length==4,"候选只追加到视觉编程草稿");
        snap("24-visual",teacher.Sheet);
        press(teacher.UndoBtn);
        check(teacher.Draft.Features.Length==8,"候选可整批撤销");
        press(teacher.RedoBtn);press(teacher.SortBtn);
        check(teacher.TryAccept() && teacher.Result?.Features.Length==12,"排序并交回草稿");
        w.ReceiveDraft(teacher.Result!,teacher.Board.CaptureReference());press(w.DraftPreviewBtn);
        var reopened=w.ReopenTeacher(teacher.Result!);
        check(reopened.Board.Calibrated && ReferenceEquals(reopened.Board.Photo,teacher.Board.Photo),
            "预演后重新修刀复用同一张冻结图和标定");
        var other=w.ReopenTeacher(teacher.Result! with {Marks=[new(11,10),new(190,10),new(18,110)]});
        check(!ReferenceEquals(other.Board.Photo,teacher.Board.Photo),"板面基准变化不复用旧图像标定");
        check(w.RouteList.Items.Count==12 && w.CurrentPanel.Features.Length==8,"预演十二段不改变使用中的八段配方");
        press(w.RunTab);

        var make=new TeachingWindow(blank);
        make.Board.LoadPhoto(path);
        check(!make.TryAccept(),"空白板不可直接交回");
        snap("25-blank",make.Sheet);
        Register(make);
        press(make.LineBtn);Pick(make,54,100);Pick(make,64,100);
        check(make.Draft.Features.Length==1 && make.SelectedIndices.Length==1,"零刀路从整板照片直接画第一段");
        press(make.ArrayTab);
        make.FieldA.Text="2";make.FieldB.Text="2";make.FieldC.Text="82";make.FieldD.Text="-44";
        snap("26-array",make.Sheet);
        press(make.ApplyBtn);
        check(make.Draft.Features.Length==4 && make.Draft.Features[^1].To==new XY(146,56),"2 × 2 阵列按负向 Y 步距复制并包含原件");
        press(make.ArcBtn);Pick(make,76,60);Pick(make,86,70);Pick(make,96,60);
        check(make.Draft.Features[^1].Kind==GeometryKind.Arc,"三点弧已编译");
        press(make.EndpointsTab);press(make.PickEndBtn);Pick(make,95,61);press(make.ApplyBtn);
        var end=make.Draft.Features[^1].To;
        check(end.Y>60 && Math.Abs(Math.Pow(end.X-86,2)+Math.Pow(end.Y-60,2)-100)<1e-6,"弧端点图上修刀沿新方向投影，保持原半径");
        press(make.UBtn);Pick(make,106,84);Pick(make,124,84);Pick(make,115,65);
        check(make.Draft.Features[^1].Kind==GeometryKind.UShape && make.TryAccept(),"连续 U 形与直线和弧可同板");
        snap("27-drawn",make.Sheet);

        press(w.VisionTab);w.SourcePicker.SelectedIndex=2;
        until(_=>w.CurrentFrame>=2);
        check(w.LiveTeach.IsEnabled && w.CurrentBitmap?.PixelWidth==1026,"连续整板模拟取景已就绪");
        var photo=w.FreezeForTeaching();
        var sequence=w.CurrentFrame;
        snap("28-panel-camera",w.Workspace);
        snap("29-frozen-frame",photo.Sheet);
        check(!photo.Board.Calibrated && w.LiveSourceText.Text.Contains("冻结") && w.CurrentFrame==sequence,"冻结同一帧直接示教，要求重新标定");
        int dx=(int)Math.Round(5*Math.Sin(sequence*.14)),dy=(int)Math.Round(4*Math.Cos(sequence*.11));
        void PointOnFrame(double x,double y)=>photo.Board.SelectPoint(photo.Board.Screen(new XY(13+5*x+dx,13+5*(120-y)+dy)));
        PointOnFrame(10,10);PointOnFrame(190,10);PointOnFrame(18,110);
        press(photo.LineBtn);PointOnFrame(24,60);PointOnFrame(35,60);
        check(photo.Draft.Features.Length==9 && photo.Draft.Features[^1].From==new XY(24,60) && photo.TryAccept(),
            "冻结帧点选标定、两点画线与毫米坐标一致");
        snap("30-camera-path",photo.Sheet);
        w.SourcePicker.SelectedIndex=0;
        press(w.RunTab);
    }

    private static void CheckProduction(MainWindow w, Action<bool,string> check,Action<Button> press,
        Action<string,Grid> snap,Action<Intent> send, Action<Func<MachineSnapshot,bool>> until)
    {
        var records=new RecordsDialog(Program.DataRoot,false);
        var completed=w.State.Plan!;
        records.Query.Text=w.State.RunId;
        check(records.Runs.Items.Count==1 && records.Board.Visibility==Visibility.Visible && records.Previous.IsEnabled,
            "按运行号查回计划与事件");
        press(records.Previous);
        check(records.StepDetail.Text.Contains("已确认") && records.Board.Selected==3,"诊断逐事件回放定位末段且显示已确认");
        snap("31-replay",records.RecordsSurface);
        press(records.VersionTab);
        check(!records.Restore.IsEnabled,"终态尚未复位，版本恢复只读");
        press(records.ToolTab);
        check(!records.Replace.IsEnabled,"终态尚未复位，换刀只读");
        press(w.RunTab);
        send(Intent.Reset);
        var next=w.CurrentPanel;
        check(next.PanelIndex==completed.Recipe.PanelIndex+1 && Planner.Preview(next).Alignment.Translation!=completed.Alignment.Translation,
            "换板索引自动增长，装夹偏移已变化");
        var edit=new RecordsDialog(Program.DataRoot,true);
        press(edit.VersionTab);
        check(edit.Restore.IsEnabled && edit.Versions.Items.Count>=3,"可读取初版、修订版与换型后的产品");
        snap("32-versions",edit.RecordsSurface);
        press(edit.ToolTab);
        var production=new ProductionStore(Program.DataRoot);
        var before=production.ReadTools()[0];
        check(before.CompletedBlocks==13 && before.ConfirmedMm>0,"用量只计九块加四块，故障未完成块不推算");
        edit.Limit.Text="1";press(edit.SaveLimit);
        send(Intent.Start);send(Intent.Poll);
        check(w.State.Phase==Phase.Ready && w.Message.Text.Contains("寿命不足"),"整板寿命不足经控制进程拒绝且提示保留");
        snap("33-tool",edit.RecordsSurface);
        production.ReplaceTool(10000);
        send(Intent.Start);
        until(s=>s.Phase==Phase.Completed);
        check(w.State.Plan?.Hash==Planner.Preview(next).Hash && w.ManualState?.PeakBuffered==4 &&
            w.State.Plan?.Alignment.Translation!=completed.Alignment.Translation,"新刀换板后采用新定位自动执行，预取峰值四块");
        var after=production.ReadTools();
        check(after.Length==2 && after[0].CompletedBlocks==4 && after[1]==before with {LimitMm=1},"新旧刀具用量分开保留");
        send(Intent.Reset);
        var old=production.ReadVersions().Single(i=>i.Recipe.Name=="PANEL-04" && i.Recipe.Revision==1);
        w.ReceiveDraft(old.Recipe);
        check(w.PathGrid.Items.Count==8 && w.CurrentPanel.Name=="U-03","恢复旧版本只创建草稿");
        press(w.ApplyBtn);
        check(w.CurrentPanel.Name=="PANEL-04" && w.CurrentPanel.Revision==3 && w.CurrentPanel.Features.Length==8,
            "恢复旧版后保存为新版本，不覆盖 R01 和 R02");
    }
}
