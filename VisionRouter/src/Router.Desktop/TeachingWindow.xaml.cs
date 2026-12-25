using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Router.Core;

namespace Router.Desktop;

public partial class TeachingWindow : Window
{
    private enum Tool { Select, Multi, Line, Arc, U }
    private enum Edit { Endpoints, Trim, Move, Array }
    private sealed record Snapshot(Recipe Recipe, int[] Selection, bool Multi);
    private sealed record PathRow(int Index, string Code, string Type, string Side, string Length, string Description)
    {
        public string Order => (Index + 1).ToString("00", CultureInfo.InvariantCulture);
    }

    private const int HistoryLimit = 64;
    private readonly List<Snapshot> _undo = [], _redo = [];
    private readonly List<XY> _points = [];
    private Recipe _draft;
    private int[] _selection = [];
    private Tool _tool;
    private Edit _edit;
    private Button? _endpointPick;
    private bool _sync;
    private string[] _values = [];
    private bool Drawing => _tool is Tool.Line or Tool.Arc or Tool.U;
    private bool Editable => Board.Calibrated && !Drawing;
    private int Count => _draft.Features.Length;
    private TextBox[] Inputs => [FieldA, FieldB, FieldC, FieldD];
    private bool Pending => Editor.Visibility == Visibility.Visible && Editor.IsEnabled &&
        !Inputs.Select(t => t.Text).SequenceEqual(_values);
    public Recipe? Result { get; private set; }
    internal Recipe Draft => RecipeStore.Clone(_draft);
    internal int[] SelectedIndices => [.. _selection];

    public TeachingWindow(Recipe recipe)
    {
        _draft = RecipeStore.Clone(recipe);
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(area.Width, MinWidth);
        MinHeight = Math.Min(area.Height, MinHeight);
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        Job.ToolTip = Job.Text = $"{recipe.Name}   ·   V{recipe.Revision}";
        BoardInfo.Text = $"{recipe.Width:0.###} × {recipe.Height:0.###} mm    /    刀径 {recipe.ToolDiameter:0.###} mm";
        Board.Picked += Pick;
        Board.Moved += p => Position.Text = p is XY xy ? $"X {xy.X,8:F3}    Y {xy.Y,8:F3}  mm" : "X  —      Y  —    mm";
        Board.Changed += BoardChanged;
        Paths.SizeChanged += (_, _) =>
        {
            if (_selection.Length > 0) ShowRow(_selection[^1]);
        };
        foreach (var input in Inputs)
            input.TextChanged += (_, _) => ResetFieldsBtn.Visibility = ShowIf(Pending);
        Refresh(rebuild: true);
    }

    private bool WaitForInput()
    {
        if (_endpointPick != null)
        {
            Say("待采点", $"请在板图上点选{_endpointPick.Content}，或取消采点。");
            return true;
        }
        if (!Pending) return false;
        Error("数值尚未应用。请点击「" + ApplyBtn.Content + "」，或点「恢复输入」撤回修改。");
        return true;
    }

    private void ResetFieldsClick(object sender, RoutedEventArgs e)
    {
        SetEndpointPick(null);
        UpdateEditor();
        GuideNext();
    }

    private Brush Ink(string key) => (Brush)FindResource(key);
    private static Visibility ShowIf(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private static string PointText(XY p) => $"({p.X:0.####}, {p.Y:0.####})";
    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private string[] Prompts => _tool switch
    {
        Tool.Line => ["起点", "终点"],
        Tool.Arc => ["起点", "途经点", "终点"],
        Tool.U => ["开口起点", "开口另一端", "底部参考点"],
        _ => []
    };

    private void BoardChanged()
    {
        SetEndpointPick(null);
        _points.Clear();
        _tool = _selection.Length > 1 ? Tool.Multi : Tool.Select;
        Position.Text = "X  —      Y  —    mm";
        Refresh();
    }

    private void PhotoClick(object sender, RoutedEventArgs e)
    {
        if (Drawing || WaitForInput()) return;
        var open = new OpenFileDialog
        {
            Title = "选择正视板图，随后依次标定 A、B、C",
            Filter = "板图 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            InitialDirectory = System.IO.Path.Combine(AppContext.BaseDirectory,"samples"),
            CheckFileExists = true, Multiselect = false
        };
        try { if (open.ShowDialog(this) == true) Board.LoadPhoto(open.FileName); }
        catch (Exception ex) { Error("无法打开板图。" + ex.Message); }
    }

    private void SourceClick(object sender, RoutedEventArgs e)
    {
        if (Drawing || WaitForInput()) return;
        try
        {
            if (sender == DemoBtn) Board.UseDemo();
            else Board.Recalibrate();
        }
        catch (Exception ex) { Error(ex.Message); }
    }

    private void ZoomClick(object sender, RoutedEventArgs e) =>
        Board.Zoom(sender == ZoomOutBtn ? .8 : sender == ZoomInBtn ? 1.25 : 0);

    private void ToolClick(object sender, RoutedEventArgs e)
    {
        if (!Board.Calibrated || _points.Count > 0 || WaitForInput()) return;
        _tool = sender == MultiBtn ? Tool.Multi : sender == LineBtn ? Tool.Line :
            sender == ArcBtn ? Tool.Arc : sender == UBtn ? Tool.U : Tool.Select;
        if (_tool == Tool.Select && _selection.Length > 1) _selection = [_selection[0]];
        Refresh();
    }

    private void EndpointClick(object sender, RoutedEventArgs e)
    {
        if (!Editable || _selection.Length != 1 || _edit != Edit.Endpoints) return;
        HighlightStep(3);
        SetEndpointPick(_endpointPick == sender ? null : (Button)sender);
        if (_endpointPick == null) { GuideNext(); return; }
        var constraint = _draft.Features[_selection[0]].Kind == GeometryKind.Arc
            ? "将沿点击方向投影到原圆弧所在圆。" : "";
        Say("图上取点", $"请在板图上点选新的{_endpointPick.Content}。{constraint}点击「应用端点」后才修改刀路。");
    }

    private void SetEndpointPick(Button? target)
    {
        _endpointPick = target;
        PickStartBtn.Style = (Style)FindResource(target == PickStartBtn ? "Primary" : "Secondary");
        PickEndBtn.Style = (Style)FindResource(target == PickEndBtn ? "Primary" : "Secondary");
        ApplyBtn.IsEnabled = target == null;
        CancelPointsBtn.Visibility = ShowIf(Drawing || target != null);
    }

    internal void Pick(XY point, int hit = -1)
    {
        if (!Board.Calibrated) { CalibrationHint(); return; }
        if (!Drawing && _endpointPick == null)
        {
            if (WaitForInput()) return;
            if (hit < 0 || hit >= Count)
            {
                Say("未选中", "请点刀心轨迹或右侧列表。滚轮可放大，按住右键可拖动板图。");
                return;
            }
            _selection = _tool != Tool.Multi ? [hit] : _selection.Contains(hit)
                ? _selection.Where(i => i != hit).ToArray() : [.. _selection.Append(hit).Order()];
            Refresh(focus: hit);
            return;
        }
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X < 0 || point.Y < 0 || point.X > _draft.Width || point.Y > _draft.Height)
        {
            Error("采点超出板面，请在板内重新点选。");
            return;
        }
        if (_endpointPick is Button endpoint)
        {
            var (x, y) = endpoint == PickStartBtn ? (FieldA, FieldB) : (FieldC, FieldD);
            var feature=_draft.Features[_selection[0]];
            bool arc=feature.Kind==GeometryKind.Arc;
            if(arc && feature.Center is XY center)
            {
                double Radius(XY p)=>Math.Sqrt(Math.Pow(p.X-center.X,2)+Math.Pow(p.Y-center.Y,2));
                double distance=Radius(point);
                if(distance<1e-6){Error("不能选择圆心，请沿所需角度重新取点。");return;}
                double factor=Radius(feature.From)/distance;
                point=new(center.X+factor*(point.X-center.X),center.Y+factor*(point.Y-center.Y));
            }
            x.Text = Number(point.X);
            y.Text = Number(point.Y);
            SetEndpointPick(null);
            Say(arc?"已投影":"已取点", $"{endpoint.Content}已填入 {PointText(point)} mm。可继续选取另一端，点击「应用端点」后预检。");
            return;
        }
        if (_points.Count + 1 < Prompts.Length)
        {
            if (_points.Contains(point)) { Error("该点已选过，请重新点选。"); return; }
            _points.Add(point);
            Refresh();
            return;
        }
        // Only commit the last pick if the full path passes the geometric and machine checks.
        try
        {
            var next = _tool switch
            {
                Tool.Line => ToolpathEditor.Line(_draft, _points[0], point),
                Tool.Arc => ToolpathEditor.Arc(_draft, _points[0], _points[1], point),
                _ => ToolpathEditor.U(_draft, _points[0], _points[1], point)
            };
            Commit(next, $"已添加 {next.Features[^1].Id}。可继续绘制或修刀。");
        }
        catch (Exception ex) { Error(ex.Message + "。请重选末点或退回一点。"); }
    }

    private void BackClick(object sender, RoutedEventArgs e)
    {
        if (_points.Count == 0) return;
        _points.RemoveAt(_points.Count - 1);
        Refresh();
    }

    private void CancelPointsClick(object sender, RoutedEventArgs e)
    {
        if (_endpointPick != null)
        {
            SetEndpointPick(null);
            Say("已取消", Pending ? "已保留框内数值，可继续修改或恢复输入。" : "原端点保持不变。");
            return;
        }
        _points.Clear();
        _tool = _selection.Length > 1 ? Tool.Multi : Tool.Select;
        Refresh();
    }

    private void GroupClick(object sender, RoutedEventArgs e)
    {
        if (!Editable || WaitForInput()) return;
        _selection = sender == AllBtn ? [.. Enumerable.Range(0, Count)] : [];
        if (sender == AllBtn) _tool = Tool.Multi;
        Refresh();
    }

    private void OnListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_sync || !Editable) return;
        if (Pending || _endpointPick != null)
        {
            SyncList();
            WaitForInput();
            return;
        }
        _selection = Paths.SelectedItems.Cast<PathRow>().Select(p => p.Index).Order().ToArray();
        Refresh(fromList: true);
    }

    private Snapshot Capture() => new(_draft, _selection, _tool == Tool.Multi || _selection.Length > 1);

    private void Restore(List<Snapshot> from, List<Snapshot> to, string action)
    {
        if (!Editable || from.Count == 0 || WaitForInput()) return;
        to.Add(Capture());
        var previous = from[^1];
        from.RemoveAt(from.Count - 1);
        _draft = previous.Recipe;
        _selection = previous.Selection;
        _tool = previous.Multi ? Tool.Multi : Tool.Select;
        Result = null;
        Refresh(rebuild: true);
        Say(action, Count == 0 ? "已返回空白板。请绘制或导入第一段刀路。" : $"当前共 {Count} 段，已选 {_selection.Length} 段。");
    }

    private void UndoClick(object sender, RoutedEventArgs e)
    {
        if (Drawing) BackClick(sender, e);
        else Restore(_undo, _redo, "已撤销");
    }

    private void RedoClick(object sender, RoutedEventArgs e) => Restore(_redo, _undo, "已重做");

    private void Commit(Recipe next, string message)
    {
        if (_draft.Features.SequenceEqual(next.Features) && _draft.Obstacles.SequenceEqual(next.Obstacles))
        {
            UpdateEditor();
            Say("未改变", "当前刀路没有变化，已保留原稿。");
            return;
        }
        var ids = _selection.Select(i => _draft.Features[i].Id).ToHashSet();
        int[] selected = next.Features.Length > Count
            ? [.. Enumerable.Range(Count, next.Features.Length - Count)]
            : [.. Enumerable.Range(0, next.Features.Length).Where(i => ids.Contains(next.Features[i].Id))];
        _undo.Add(Capture());
        if (_undo.Count > HistoryLimit) _undo.RemoveAt(0);
        _redo.Clear();
        if (Drawing) _edit = Edit.Endpoints;
        _points.Clear();
        _draft = next;
        _selection = selected;
        _tool = selected.Length > 1 ? Tool.Multi : Tool.Select;
        Result = null;
        Refresh(rebuild: true, focus: selected.Length == 0 ? -1 : selected[^1]);
        HighlightStep(4);
        Say("已预检", message + $"  共 {Count} 段，可撤销。");
    }

    internal bool ImportCandidate(Recipe candidate)
    {
        if (!Editable) { Error("请先完成标定并退出采点。"); return false; }
        if (WaitForInput()) return false;
        try
        {
            // The dialog may append geometry only. Never replace this window's registration or process data.
            var copy = RecipeStore.Clone(candidate);
            if (copy with { Features = _draft.Features, Marks = _draft.Marks, Obstacles = _draft.Obstacles } != _draft ||
                !copy.Marks.SequenceEqual(_draft.Marks) || !copy.Obstacles.SequenceEqual(_draft.Obstacles) ||
                copy.Features.Length <= Count || !copy.Features.Take(Count).SequenceEqual(_draft.Features))
                throw new InvalidDataException("候选与当前配方不符，请基于当前草稿重新导入。");
            int added = copy.Features.Length - Count;
            var checkedDraft = ToolpathEditor.Keep(copy, [.. Enumerable.Range(0, copy.Features.Length)]);
            Commit(checkedDraft, $"已追加 {added} 段候选，请检查蓝色选段。");
            return true;
        }
        catch (Exception ex) { Error(ex.Message); return false; }
    }

    internal void AcceptFixtures(Recipe candidate)
    {
        var next=_draft with { Obstacles=[..candidate.Obstacles] };
        RecipeStore.ValidateKeepOuts(next);
        if(Count>0)RecipeStore.Validate(next);
        Commit(next,$"已更新 {next.Obstacles.Length} 个夹具禁区。");
    }

    private void FixtureClick(object sender,RoutedEventArgs e)
    {
        if(!Editable || WaitForInput())return;
        try
        {
            var dialog=new FixtureDialog(_draft,Board.CaptureReference()){Owner=this};
            if(dialog.ShowDialog()==true)AcceptFixtures(dialog.Draft);
        }
        catch(Exception ex){Error(ex.Message);}
    }

    private void BridgeClick(object sender, RoutedEventArgs e)
    {
        if (!Editable || WaitForInput()) return;
        try
        {
            var dialog = new BridgeDialog(Draft) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is Recipe next) ImportCandidate(next);
        }
        catch (Exception ex) { Error("导入失败。" + ex.Message); }
    }

    private void TabClick(object sender, RoutedEventArgs e)
    {
        if (!Editable || WaitForInput()) return;
        HighlightStep(3);
        _edit = sender == TrimTab ? Edit.Trim : sender == MoveTab ? Edit.Move :
            sender == ArrayTab ? Edit.Array : Edit.Endpoints;
        UpdateEditor();
        GuideNext();
    }

    private double Read(TextBox input)
    {
        if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            double.IsFinite(number)) return number;
        input.Focus();
        input.SelectAll();
        throw new InvalidDataException($"{input.ToolTip}需要有效数字，小数请用点号。");
    }

    private int Quantity(TextBox input)
    {
        if (int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0) return n;
        input.Focus();
        input.SelectAll();
        throw new InvalidDataException($"{input.ToolTip}须为正整数，包含原件。");
    }

    private Recipe ApplyFields()
    {
        int i = _selection[0];
        return _edit switch
        {
            Edit.Endpoints => ToolpathEditor.Endpoints(_draft, i, new(Read(FieldA), Read(FieldB)), new(Read(FieldC), Read(FieldD))),
            Edit.Trim => ToolpathEditor.Trim(_draft, i, Read(FieldA), Read(FieldB)),
            Edit.Move => ToolpathEditor.Move(_draft, _selection, Read(FieldA), Read(FieldB)),
            _ => ToolpathEditor.ArrayCopy(_draft, _selection, Quantity(FieldB), Quantity(FieldA), Read(FieldC), Read(FieldD))
        };
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        if (!Editable || sender is not Button button || !button.IsEnabled) return;
        if ((sender != ApplyBtn || _endpointPick != null) && WaitForInput()) return;
        try
        {
            if (sender == SortBtn)
            {
                Commit(ToolpathEditor.Sort(_draft), "已按空移距离排序，首段和走刀方向不变。");
                return;
            }
            if (_selection.Length == 0) return;
            if (sender == DeleteBtn) Commit(ToolpathEditor.Delete(_draft, _selection), $"已删除 {_selection.Length} 段。");
            else if (sender == KeepBtn) Commit(ToolpathEditor.Keep(_draft, _selection), $"已移除 {Count - _selection.Length} 段未选刀路。");
            else if (sender == ApplyBtn) Commit(ApplyFields(), $"{ApplyBtn.Content}完成。");
            else
            {
                var side = sender == LeftBtn ? OffsetSide.KeepLeft : sender == RightBtn ? OffsetSide.KeepRight : OffsetSide.Center;
                Commit(ToolpathEditor.Side(_draft, _selection, side), $"已将选段设为「{button.Content}」。");
            }
        }
        catch (Exception ex) { Error(ex.Message); }
    }

    internal bool TryAccept()
    {
        Result = null;
        if (!Board.Calibrated) { CalibrationHint(); return false; }
        if (Drawing) { Error("请完成当前刀路或取消采点。"); return false; }
        if (Count == 0) { Error("空白板不能交回，请先绘制或导入刀路。"); return false; }
        if (WaitForInput()) return false;
        try
        {
            Result = ToolpathEditor.Keep(_draft, [.. Enumerable.Range(0, Count)]);
        }
        catch (Exception ex) { Error(ex.Message); return false; }
        HighlightStep(4);
        if (IsVisible) DialogResult = true;
        return true;
    }

    private void AcceptClick(object sender, RoutedEventArgs e) => TryAccept();
    private void DiscardClick(object sender, RoutedEventArgs e) { Result = null; Close(); }
    private void OnClosingWindow(object? sender, CancelEventArgs e)
    {
        if (Result == null && IsVisible && (_undo.Count > 0 || _points.Count > 0 || Pending))
            e.Cancel = MessageBox.Show(this, "放弃本次视觉编程的改动，回到原草稿？", "放弃修改",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Drawing || _endpointPick != null) CancelPointsClick(sender, e);
            else if (Pending) { UpdateEditor(); GuideNext(); }
            else return;
        }
        else if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key != Key.Enter || !ApplyBtn.IsEnabled) return;
            EditClick(ApplyBtn, e);
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) UndoClick(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) RedoClick(sender, e);
        else if (e.Key == Key.Delete && !e.IsRepeat) EditClick(DeleteBtn, e);
        else return;
        e.Handled = true;
    }

    private void SyncList(bool rebuild = false, int focus = -1)
    {
        int selected = _selection.Length;
        _sync = true;
        try
        {
            Paths.UnselectAll();
            if (rebuild)
            {
                var plan = Count > 0 ? Planner.Preview(_draft) : null;
                Paths.ItemsSource = _draft.Features.Select((f, i) => new PathRow(
                    i, f.Id, f.Kind switch { GeometryKind.Line => "直线", GeometryKind.Arc => "圆弧", _ => "U 形" },
                    f.Side switch { OffsetSide.KeepLeft => "左侧", OffsetSide.KeepRight => "右侧", _ => "刀心" },
                    plan!.Blocks[i].Length.ToString("F3", CultureInfo.InvariantCulture),
                    $"{f.Id}    {PointText(f.From)} → {PointText(f.To)} mm")).ToArray();
            }
            Paths.SelectionMode = _tool == Tool.Multi || selected > 1 ? SelectionMode.Multiple : SelectionMode.Single;
            if (selected == 1) Paths.SelectedIndex = _selection[0];
            else if (selected > 1)
            {
                if (selected == Count) Paths.SelectAll();
                else foreach (int i in _selection) Paths.SelectedItems.Add(Paths.Items[i]);
            }
            if (focus < 0 && selected > 0) focus = _selection[0];
            ShowRow(focus);
        }
        finally { _sync = false; }
    }

    private void ShowRow(int index)
    {
        if (index < 0 || index >= Paths.Items.Count || Paths.ActualHeight <= 0) return;
        // ScrollIntoView queues work via Dispatcher while a fresh item source is being realized.
        // Set the panel's logical row offset directly so the same frame shows the new selection.
        static VirtualizingStackPanel? FindPanel(DependencyObject node)
        {
            if (node is VirtualizingStackPanel panel) return panel;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindPanel(VisualTreeHelper.GetChild(node, i)) is { } result) return result;
            return null;
        }
        Paths.UpdateLayout();
        if (FindPanel(Paths) is not { } host) { Paths.ScrollIntoView(Paths.Items[index]); return; }
        double rows = Math.Max(1, Math.Floor(host.ViewportHeight));
        if (index < host.VerticalOffset) host.SetVerticalOffset(index);
        else if (index >= host.VerticalOffset + rows) host.SetVerticalOffset(index - rows + 1);
        Paths.UpdateLayout();
    }

    private void Refresh(bool rebuild = false, bool fromList = false, int focus = -1)
    {
        Board.Display(_draft, _selection, [.. _points]);
        int selected = _selection.Length;
        bool ready = Board.Calibrated;
        ImageStatus.ToolTip = ImageStatus.Text = Board.Status;
        ImageStatus.Foreground = Ink(ready ? "Sub" : CalibrationFailed ? "Danger" : "Brand");
        if (!fromList) SyncList(rebuild, focus);
        Summary.Text = selected == 1 ? $"已选 1 / {Count} 段    ·    {_draft.Features[_selection[0]].Id}"
            : $"已选 {selected} / {Count} 段";
        Summary.ToolTip = string.Join("、", _selection.Select(i => _draft.Features[i].Id));
        Empty.Visibility = ShowIf(Count == 0);
        Tools.IsEnabled = ready && _points.Count == 0;
        StyleButtons(Tools, (int)_tool);
        Paths.IsEnabled = Editable;
        AllBtn.IsEnabled = Editable && selected != Count;
        ClearBtn.IsEnabled = Editable && selected > 0;
        SortBtn.IsEnabled = Editable && Count > 2;
        KeepBtn.IsEnabled = Editable && selected > 0 && selected < Count;
        DeleteBtn.IsEnabled = Editable && selected > 0 && selected < Count;
        DeleteBtn.ToolTip = selected == Count ? "至少保留一段。空板开始可撤销最后一次添加。" : "删除所选刀路，可撤销";
        FixtureBtn.IsEnabled = BridgeBtn.IsEnabled = Editable;
        PhotoBtn.IsEnabled = DemoBtn.IsEnabled = CalibrateBtn.IsEnabled = !Drawing;
        UndoBtn.IsEnabled = Drawing ? _points.Count > 0 : Editable && _undo.Count > 0;
        RedoBtn.IsEnabled = Editable && _redo.Count > 0;
        AcceptBtn.IsEnabled = Editable && Count > 0;
        BackBtn.Visibility = CancelPointsBtn.Visibility = ShowIf(Drawing);
        BackBtn.IsEnabled = _points.Count > 0;
        HighlightStep(!ready ? 1 : Drawing || selected == 0 ? 2 : 3);
        UpdateEditor();
        GuideNext();
    }

    private void StyleButtons(Panel panel, int active, bool tab = false)
    {
        int i = 0;
        foreach (Button b in panel.Children)
        {
            bool chosen = i++ == active;
            b.Style = (Style)FindResource(tab ? "Flat" : chosen ? "Primary" : "RowBtn");
            b.Margin = new Thickness(tab ? 1 : 3, 0, tab ? 1 : 3, 0);
            b.Padding = new Thickness(2, 0, 2, 0);
            b.Height = tab ? 38 : panel == Tools ? 44 : 40;
            if (!tab) continue;
            b.Background = chosen ? Brushes.White : Brushes.Transparent;
            b.Foreground = Ink(chosen ? "Brand" : "Sub");
            b.FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void HighlightStep(int active)
    {
        int i = 0;
        foreach (var item in Steps.Children.OfType<StackPanel>())
        {
            bool current = ++i == active;
            var circle = (Border)item.Children[0];
            circle.Background = Ink(current ? "Brand" : "Inset");
            ((TextBlock)circle.Child).Foreground = current ? Brushes.White : Ink("Sub");
            ((TextBlock)item.Children[1]).Foreground = Ink(current ? "Brand" : "Sub");
        }
    }

    private void UpdateEditor()
    {
        bool guide = !Editable || _selection.Length == 0;
        Guide.Visibility = ShowIf(guide);
        Tabs.Visibility = Editor.Visibility = SideGroup.Visibility = ShowIf(!guide);
        if (guide) { BuildGuide(); return; }

        var selected = _selection.Select(i => _draft.Features[i]).ToArray();
        bool single = selected.Length == 1;
        Feature first = selected[0];
        bool line = single && first.Kind == GeometryKind.Line;
        if ((!single && _edit == Edit.Endpoints) || (!line && _edit == Edit.Trim)) _edit = Edit.Move;
        EndpointsTab.IsEnabled = single;
        TrimTab.IsEnabled = line;
        EndpointsTab.ToolTip = "选中单段可调整起终点";
        TrimTab.ToolTip = "选中单条直线可修剪两端";
        StyleButtons(Tabs, (int)_edit, true);
        bool hasU = selected.Any(f => f.Kind == GeometryKind.UShape);
        LeftBtn.IsEnabled = RightBtn.IsEnabled = !hasU;
        SideGroup.ToolTip = hasU ? "选段含 U 形，U 形只支持刀心模式" : "沿走刀方向确定保留侧，系统计算刀径补偿";
        StyleButtons(Sides, selected.Any(f => f.Side != first.Side) ? -1 :
            first.Side switch { OffsetSide.KeepLeft => 0, OffsetSide.KeepRight => 2, _ => 1 });

        bool twoRows = _edit is Edit.Array or Edit.Endpoints;
        PickStartBtn.Visibility = PickEndBtn.Visibility = ShowIf(_edit == Edit.Endpoints);
        LabelA.Visibility = ShowIf(_edit != Edit.Endpoints);
        LabelB.Visibility = ShowIf(_edit == Edit.Array);
        FieldC.Visibility = FieldD.Visibility = ShowIf(twoRows);
        Fields.VerticalAlignment = VerticalAlignment.Center;
        Fields.Height = twoRows ? 88 : 70;
        Fields.RowDefinitions[2].Height = new GridLength(twoRows ? 44 : 0);
        HeadingA.Visibility = HeadingB.Visibility = ShowIf(!twoRows);
        ResetFieldsBtn.Visibility = Visibility.Collapsed;
        string[] names;
        switch (_edit)
        {
            case Edit.Trim:
                EditorHint.Text = "沿直线修剪两端    ·    mm";
                HeadingA.Text = "起点修剪量";
                HeadingB.Text = "终点修剪量";
                LabelA.Text = "两端";
                LabelB.Text = "";
                names = ["起点修剪量", "终点修剪量", "", ""];
                _values = ["0", "0", "", ""];
                FieldHint.Text = "正值向外延长，负值向内缩短。";
                ApplyBtn.Content = "应用修剪";
                break;
            case Edit.Move:
                EditorHint.Text = $"平移 {selected.Length} 段    ·    mm";
                HeadingA.Text = "X 位移";
                HeadingB.Text = "Y 位移";
                LabelA.Text = "偏移";
                LabelB.Text = "";
                names = ["X 位移", "Y 位移", "", ""];
                _values = ["0", "0", "", ""];
                FieldHint.Text = "正 X 向右，正 Y 向上。移动刀路时 Mark 保持原位。";
                ApplyBtn.Content = "应用平移";
                break;
            case Edit.Array:
                EditorHint.Text = "左列沿 X 轴，右列沿 Y 轴    ·    数量含原件";
                LabelA.Text = "列 / 行";
                LabelB.Text = "步距";
                names = ["X 列数", "Y 行数", "X 步距", "Y 步距"];
                _values = ["2", "1", "0", "0"];
                FieldHint.Text = "步距单位 mm，负值向左或向下复制。";
                ApplyBtn.Content = "复制阵列";
                break;
            default:
                EditorHint.Text = "板面坐标    ·    左列 X  /  右列 Y    ·    mm";
                LabelA.Text = "起点";
                LabelB.Text = "终点";
                names = ["起点 X", "起点 Y", "终点 X", "终点 Y"];
                _values = [Number(first.From.X), Number(first.From.Y), Number(first.To.X), Number(first.To.Y)];
                FieldHint.Text = first.Kind switch
                {
                    GeometryKind.Arc => "保留圆心与旋向，两端到原圆心的距离须相等。",
                    GeometryKind.UShape => "保留底部参考点，U 形仅支持刀心模式。",
                    _ => "点「起点」或「终点」在图上重选，也可直接输入坐标。"
                };
                ApplyBtn.Content = "应用端点";
                break;
        }
        int index = 0;
        foreach (var box in Inputs)
        {
            box.ToolTip = names[index];
            AutomationProperties.SetName(box, names[index]);
            box.Text = _values[index++];
        }
    }

    private void BuildGuide()
    {
        GuideSteps.Children.Clear();
        void Step(string name, string detail, bool focus = false)
        {
            var panel = new Grid { Height = 36 };
            panel.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Foreground = Ink(focus ? "Brand" : "Text") });
            panel.Children.Add(new TextBlock { Text = detail, Margin = new Thickness(118, 0, 0, 0), Foreground = Ink(focus ? "Brand" : "Sub") });
            GuideSteps.Children.Add(panel);
        }
        if (!Board.Calibrated)
        {
            GuideTitle.Text = "按顺序点选三个 Mark 中心";
            GuideIcon.Data = (Geometry)FindResource("Target");
            for (int i = 0; i < 3; i++) Step($"Mark  {"ABC"[i]}", PointText(_draft.Marks[i]) + "  mm");
            GuideFoot.Text = "请使用正视板图。A、B 确定方向和比例，C 独立复核。";
        }
        else if (Drawing)
        {
            var tool = _tool == Tool.Line ? LineBtn : _tool == Tool.Arc ? ArcBtn : UBtn;
            GuideTitle.Text = $"{tool.Content}示教    ·    第 {_points.Count + 1} / {Prompts.Length} 点";
            GuideIcon.Data = (Geometry)tool.Tag;
            var prompts = Prompts;
            for (int i = 0; i < prompts.Length; i++)
                Step($"{i + 1}   {prompts[i]}", i < _points.Count ? PointText(_points[i]) + " mm" :
                    i == _points.Count ? "请在板图上点选" : "等待采点", i == _points.Count);
            GuideFoot.Text = _tool switch
            {
                Tool.Line => "从起点走向终点。完成后可输入精确坐标或调整保留侧。",
                Tool.Arc => "三点确定圆弧方向。途经点不能与起终点共线。",
                _ => "底部深度须大于开口宽度的一半。此处仅绘制板面路径。"
            };
        }
        else
        {
            GuideTitle.Text = Count == 0 ? "绘制第一条刀路" : "选择刀路后可修刀或阵列";
            GuideIcon.Data = (Geometry)FindResource("Pencil");
            if (Count > 0)
            {
                Step("点选", "点击橙色刀路或上方列表");
                Step("多选", "连续点选，再点一次取消该段");
                Step("绘制", "选择直线、三点弧或 U 形");
            }
            else
            {
                Step("直线", "起点  →  终点");
                Step("三点弧", "起点  →  途经点  →  终点");
                Step("U 形", "开口两端  →  底部参考点");
            }
            GuideFoot.Text = "滚轮缩放，按住右键拖动板图。点「适配」恢复全板视图。";
        }
    }

    private bool CalibrationFailed => !Board.Calibrated && Board.Status.Contains("请从 A 重选", StringComparison.Ordinal);

    private void CalibrationHint()
    {
        if (CalibrationFailed) Error(Board.Status);
        else Say("待标定", Board.Status);
    }

    private void GuideNext()
    {
        if (!Board.Calibrated) CalibrationHint();
        else if (Drawing) Say("下一点", $"请点选{Prompts[_points.Count]}。完成全部采点后自动预检，按 Esc 可取消采点。");
        else if (Count == 0) Say("下一步", "选择右侧绘图工具，在板图上采点。也可从 ODB++ 候选文件追加刀路。");
        else if (_tool == Tool.Multi) Say("多选", "点击刀路或列表可增减选段。选择不会改变加工范围，「仅保留」会移除其他段。");
        else if (_selection.Length == 0) Say("下一步", "点选刀路进行修刀，或选择绘图工具添加刀路。交回草稿后仍需保存换型。");
        else Say("下一步", "右侧可修改选段。预检将检查整板刀路，交回草稿后仍需保存换型。");
    }

    private void Error(string text) => Say("未通过", text, true);
    private void Say(string title, string text, bool error = false)
    {
        HintTitle.Text = title;
        HintTitle.Foreground = Ink(error ? "Danger" : "Brand");
        Badge.Background = new SolidColorBrush(error ? Color.FromRgb(255, 235, 232) : Color.FromRgb(234, 241, 255));
        Hint.Foreground = Ink(error ? "Danger" : "Text");
        Hint.ToolTip = Hint.Text = text;
    }
}

