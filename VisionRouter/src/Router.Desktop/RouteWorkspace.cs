using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Router.Core;

namespace Router.Desktop;

public partial class MainWindow
{
    private readonly DispatcherTimer _playerClock = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private long _lastTick;
    private bool _updatingPath;
    private PathPlayback? _playback;
    private RunPlan? _route;
    private double _cursor;
    private int _row;
    private bool _draftPreview;
    internal double CursorSeconds => _cursor;
    internal bool Playing => _playerClock.IsEnabled;

    private void InitPath()
    {
        RouteBoard.RouteOverlay = true;
        RouteBoard.Clicked += p =>
        {
            int i = RouteBoard.Hit(p);
            if (i >= 0) FocusBlock(i);
        };
        _playerClock.Tick += (_,_) =>
        {
            if (_playback == null) { StopPlayback(); return; }
            var time = Stopwatch.GetTimestamp();
            var factor = RouteSpeed.SelectedIndex switch { 0 => .5, 2 => 2, 3 => 4, _ => 1 };
            var elapsed = Stopwatch.GetElapsedTime(_lastTick,time).TotalSeconds;
            _lastTick = time;
            PaintPosition(_cursor + factor * elapsed);
        };
    }

    private void OpenRoute(RunPlan plan, bool draft)
    {
        _route = plan;
        _draftPreview = draft;
        _playback = new PathPlayback(plan);
        RouteBoard.DrawLinks = ShowLinks.IsChecked == true;
        ShowLinks.ToolTip = $"虚线为净空高度 Z {plan.Recipe.ClearanceZ:0.##} mm 的空移投影，隐藏图层不改变轨迹。";
        RouteBoard.Zoom(0);
        RouteSummary.Text = $"{plan.Blocks.Length} 块   /   切削 {_playback.CutLength:0.##} mm   /   空移 {_playback.TransferLength:0.#} mm";
        RouteSummary.ToolTip = $"预演从首段净空位置开始 · 计划 {plan.Hash}";
        _updatingPath = true;
        try
        {
            RouteList.ItemsSource = plan.Blocks.Select((b,i)=>new
            {
                Index = (i+1).ToString("00"), b.Id,
                Kind = plan.Recipe.Features[i].Kind switch { GeometryKind.Line=>"直线",GeometryKind.UShape=>"U 形",_=>"圆弧" },
                Length = $"{b.Length:0.##} mm"
            }).ToArray();
        }
        finally { _updatingPath = false; }
        PaintPosition(0);
    }

    private void PaintPosition(double seconds)
    {
        if (_playback == null || _route == null) return;
        var point = _playback.At(seconds);
        _cursor = point.Seconds;
        _row = point.Index;
        bool end = _cursor >= _playback.Duration;
        if (end) StopPlayback();
        var b = _route.Blocks[_row];
        var feature = _route.Recipe.Features[_row];
        var (phase,label) = point.Stage switch
        {
            MotionStage.Approaching => (Phase.Preparing,"空移"),
            MotionStage.Plunging => (Phase.Preparing,"进刀"),
            MotionStage.Cutting => (Phase.Cutting,$"切削 {point.CutProgress:0%}"),
            MotionStage.Retracting => (Phase.Retracting,"退刀"),
            MotionStage.PathEnded => (Phase.Retracting,"净空停稳"),
            _ => (Phase.Completed,"预演完成")
        };
        _updatingPath = true;
        try
        {
            RouteSeek.Value = 100 * _cursor / _playback.Duration;
            if (RouteList.SelectedIndex != _row)
            {
                RouteList.SelectedIndex = _row;
                RouteList.ScrollIntoView(RouteList.SelectedItem);
            }
        }
        finally { _updatingPath = false; }
        RoutePrev.IsEnabled = _row > 0;
        RouteNext.IsEnabled = _row < _route.Blocks.Length - 1;
        RouteStatus.Text = $"第 {_row+1} / {_route.Blocks.Length} 块   ·   {label}    {_cursor:0.0} / {_playback.Duration:0.0} s";
        var p = b.BoardPath[0]; var q = b.BoardPath[^1];
        string side = feature.Side switch { OffsetSide.KeepRight=>"右侧保留",OffsetSide.KeepLeft=>"左侧保留",_=>"刀心线" };
        RouteDetail.Text = $"起点   {p.X:0.##},  {p.Y:0.##} mm\n终点   {q.X:0.##},  {q.Y:0.##} mm\n{side}    ·    Z {point.Position.Z:0.00} mm";
        RouteBoard.Selected = end ? -1 : _row;
        // This local snapshot is never sent to MachineLink.
        RouteBoard.Display(_route,new MachineSnapshot(phase,"preview",end?_route.Blocks.Length:_row,end?-1:_row,
            point.CutProgress,point.Position,false,true,null,null,null,label,"",_route));
    }

    private void FocusBlock(int index)
    {
        if (_playback == null || _route == null || index < 0 || index >= _route.Blocks.Length) return;
        StopPlayback();
        PaintPosition(_playback.CutStart(index));
    }

    private void StopPlayback()
    {
        _playerClock.Stop();
        RoutePlay.Content = "播放";
    }

    private void RouteClick(object sender, RoutedEventArgs e)
    {
        if (_playback == null) return;
        if (sender == RoutePlay)
        {
            if (Playing) { StopPlayback(); return; }
            if (_cursor >= _playback.Duration) PaintPosition(0);
            RoutePlay.Content = "暂停";
            _lastTick = Stopwatch.GetTimestamp();
            _playerClock.Start();
        }
        else if (sender == RouteReset) { StopPlayback(); PaintPosition(0); }
        else if (sender == RoutePrev) FocusBlock(_row-1);
        else if (sender == RouteNext) FocusBlock(_row+1);
        else if (sender == RouteFit) RouteBoard.Zoom(0);
    }

    private void RouteLayerClick(object sender, RoutedEventArgs e)
    {
        RouteBoard.DrawLinks = ShowLinks.IsChecked == true;
        RouteBoard.InvalidateVisual();
    }

    private void RouteSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingPath) FocusBlock(RouteList.SelectedIndex);
    }

    private void RouteSeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_playback == null || _updatingPath) return;
        StopPlayback();
        PaintPosition(e.NewValue * _playback.Duration / 100);
    }
}
