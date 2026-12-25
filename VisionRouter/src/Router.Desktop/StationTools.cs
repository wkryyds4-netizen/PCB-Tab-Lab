using System.IO;
using System.Windows;
using System.Windows.Controls;
using Router.Core;

namespace Router.Desktop;

public partial class MainWindow
{
    private readonly ProductionStore _production=new(Program.DataRoot);
    private int _panelIndex;
    private ManualStatus? _manual;
    private string? _rejection;
    private TeachingCanvas.Reference? _teachingReference;

    internal TeachingWindow ReopenTeacher(Recipe draft)
    {
        var editor=new TeachingWindow(draft);
        if(IsDraft)editor.Board.Reuse(_teachingReference);
        return editor;
    }
    internal Recipe CurrentPanel => Registration.ForPanel(_current,_panelIndex);
    internal ManualStatus? ManualState => _manual;

    internal async Task<ManualStatus> SendManual(ManualCommand command)
    {
        if(_lost || _commandPending || _closed) throw new InvalidOperationException("控制进程不可用或仍有指令在途。");
        _commandPending=true;
        UpdateTabs();
        try
        {
            await SendAsync(Intent.Manual,command);
            if(_lost||_closed || _manual==null)throw new IOException("控制进程连接中断，结果待判。");
            if(_rejection!=null)throw new InvalidOperationException(_rejection);
            return _manual;
        }
        finally { _commandPending=false;UpdateTabs(); }
    }

    internal void ReceiveDraft(Recipe candidate, TeachingCanvas.Reference? reference=null)
    {
        if(!EditTab.IsEnabled || _lost || _state?.Phase!=Phase.Ready || _commandPending)
            throw new InvalidOperationException("状态已变，请回到就绪状态再编辑。");
        RecipeStore.Validate(candidate);
        ClearReview();
        if(!_editing)Navigate(EditTab);
        if(!_editing)throw new InvalidOperationException("未进入配方示教。");
        CancelTeach();
        PreviewDraft(candidate,0,true);
        _teachingReference=reference;
        Board.Zoom(0);
        Hint($"已接收 {candidate.Features.Length} 段，尚未更换工作配方。请核对刀具、切深与抬刀高度，预演后保存。");
    }

    private void StationClick(object sender,RoutedEventArgs e)
    {
        if(_lost || sender is not Button {IsEnabled:true})return;
        try
        {
            if(sender==ManualTab && _manual is {CanManual:true})
            {
                new MotionDialog(_manual,SendManual){Owner=this}.ShowDialog();
                return;
            }
            if(sender==RecordsTab)
            {
                var dialog=new RecordsDialog(Program.DataRoot,EditTab.IsEnabled){Owner=this};
                if(dialog.ShowDialog()==true && dialog.Result is Recipe restored && ConfirmDiscard())
                    ReceiveDraft(restored);
                return;
            }
            if(IsDraft && Board.Teaching)
                throw new InvalidOperationException("请先完成或取消当前的逐点示教。");
            if(sender==NewJob)
            {
                var wizard=new NewProductDialog(_current){Owner=this};
                if(wizard.ShowDialog()!=true || wizard.Result is not Recipe blank || !ConfirmDiscard())return;
                var teacher=new TeachingWindow(blank){Owner=this};
                if(teacher.ShowDialog()==true && teacher.Result!=null)ReceiveDraft(teacher.Result,teacher.Board.CaptureReference());
                return;
            }
            var draft=IsDraft?WithFields():RecipeStore.Clone(_current);
            RecipeStore.Validate(draft);
            if(sender==CalibrateTab)
            {
                var dialog=new CalibrationDialog(draft){Owner=this};
                if(dialog.ShowDialog()==true && dialog.Result!=null)ReceiveDraft(dialog.Result,_teachingReference);
            }
            else
            {
                var teacher=ReopenTeacher(draft);
                teacher.Owner=this;
                if(teacher.ShowDialog()==true && teacher.Result!=null)ReceiveDraft(teacher.Result,teacher.Board.CaptureReference());
            }
        }
        catch(Exception ex)
        {
            MessageBox.Show(this,ex.Message,"工作台提示",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}
