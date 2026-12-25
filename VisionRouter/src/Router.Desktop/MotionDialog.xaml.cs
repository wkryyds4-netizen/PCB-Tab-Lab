using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Router.Core;

namespace Router.Desktop;

public partial class MotionDialog : Window
{
    private readonly Func<ManualCommand, Task<ManualStatus>> _send;
    private bool _busy;
    private static readonly Brush ReadyColor = new SolidColorBrush(Color.FromRgb(13, 119, 81));
    internal ManualStatus Current { get; private set; }

    public MotionDialog(ManualStatus initial, Func<ManualCommand, Task<ManualStatus>> send)
    {
        Current = initial ?? throw new ArgumentNullException(nameof(initial));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        RefreshState(initialView: true);
    }

    private void RefreshState(bool initialView = false)
    {
        var s = Current;
        var p = s.Position;
        void Axis(TextBlock label, ProgressBar bar, double value)
        {
            label.Text = value.ToString("F2");
            bar.Value = value;
        }
        void Signal(TextBlock label, bool ok, string yes, string no)
        {
            label.Text = ok ? yes : no;
            label.Foreground = ok ? ReadyColor : (Brush)FindResource("Danger");
        }

        Axis(XValue, XBar, p.X);
        Axis(YValue, YBar, p.Y);
        Axis(ZValue, ZBar, p.Z);
        Signal(StartStatus, s.CanStart, "运动条件就绪", "自动启动锁定");
        Signal(PermitState, s.Permit, "已许可", "已撤销");
        Signal(HomeState, s.Homed, "已回零", "参考丢失");
        Signal(ClearanceState, s.Homed && p.Z >= 8, "已达到", s.Homed ? "低于 8 mm" : "无法确认");
        BufferState.Text = $"预取容量 {s.Capacity} 块    ·    最近一次峰值 {s.PeakBuffered} 块";
        bool jog = s.CanManual && s.Permit && s.Homed;
        XMinus.IsEnabled = XPlus.IsEnabled = YMinus.IsEnabled = YPlus.IsEnabled = jog && p.Z >= 8;
        ZMinus.IsEnabled = ZPlus.IsEnabled = jog;
        HomeButton.IsEnabled = s.CanManual && s.Permit;
        PermitButton.Content = s.Permit ? "模拟撤销许可" : "恢复仿真运行许可";
        PermitButton.IsEnabled = s.CanManual;
        ReferenceButton.IsEnabled = s.CanManual && s.Homed;
        Feedback.ToolTip = null;
        Feedback.Foreground = (Brush)FindResource(s.CanStart ? "Text" : "Danger");
        Feedback.Text = !s.CanManual ? "手动操作已锁定，请返回工作台核对控制状态。"
            : !s.Permit ? "运行许可已撤销。恢复许可后再检查轴参考与净空。"
            : !s.Homed ? "轴参考已丢失，坐标为最后已知值。请重新回零。"
            : p.Z < 8 ? "Z 低于 8 mm，横移和启动已锁定。请点动 Z+ 或重新回零。"
            : initialView ? "选择步距后点按轴方向键。已确认的移动立即生效，退出窗口后位置保留。"
            : s.Message;
    }

    // Commands take effect immediately. Never predict a move on the UI or retry an ambiguous reply.
    internal async Task DispatchAsync(ManualCommand command)
    {
        if (_busy || !Current.CanManual) return;
        _busy = true;
        Controls.IsEnabled = DoneButton.IsEnabled = false;
        Feedback.Text = "正在等待仿真控制进程确认…";
        try
        {
            Current = await _send(command) ?? throw new IOException("控制进程未返回手动状态。");
            RefreshState();
        }
        catch (Exception ex)
        {
            if (ex is IOException or TimeoutException or OperationCanceledException)
            {
                Current = Current with { CanManual = false, CanStart = false, Permit = false, Homed = false, Message = ex.Message };
                RefreshState();
                PermitState.Text = HomeState.Text = "未知";
                StartStatus.Text = "反馈已中断";
                XValue.Text = YValue.Text = ZValue.Text = "—";
                XBar.Visibility = YBar.Visibility = ZBar.Visibility = Visibility.Hidden;
            }
            Feedback.Foreground = (Brush)FindResource("Danger");
            Feedback.Text = ex.Message;
            Feedback.ToolTip = ex.Message;
        }
        finally
        {
            _busy = false;
            Controls.IsEnabled = Current.CanManual;
            DoneButton.IsEnabled = true;
        }
    }

    private async void JogClick(object sender, RoutedEventArgs e)
    {
        string direction = (string)((Button)sender).CommandParameter;
        double step = Step001.IsChecked == true ? 0.01 : Step01.IsChecked == true ? 0.1 :
            Step5.IsChecked == true ? 5 : Step10.IsChecked == true ? 10 : 1;
        var axis = direction[0] switch
        {
            'X' => ManualAction.JogX,
            'Y' => ManualAction.JogY,
            'Z' => ManualAction.JogZ,
            _ => throw new InvalidOperationException("点动轴无效。")
        };
        await DispatchAsync(new(axis, direction[1] == '+' ? step : -step));
    }

    private async void HomeClick(object sender, RoutedEventArgs e) => await DispatchAsync(new(ManualAction.Home));
    private async void ReferenceClick(object sender, RoutedEventArgs e) => await DispatchAsync(new(ManualAction.LoseReference));
    private async void PermitClick(object sender, RoutedEventArgs e) =>
        await DispatchAsync(new(Current.Permit ? ManualAction.LosePermit : ManualAction.RestorePermit));

    private void DoneClick(object sender, RoutedEventArgs e) => DialogResult = true;
    private void CheckClosing(object? sender, CancelEventArgs e) => e.Cancel = _busy;
    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_busy) Close();
    }
}
