using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Router.Core;

namespace Router.Desktop;

public partial class RecordsDialog : Window
{
    private readonly ProductionStore _store;
    private readonly string _root;
    private readonly bool _edit;
    private RunRow[] _runs = [];
    private RunPlan? _plan;
    private Button _tab = null!;
    public Recipe? Result { get; private set; }

    private sealed record VersionRow(ArchivedRecipe Source)
    {
        public Recipe Recipe => Source.Recipe;
        public string Time => Source.Saved.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss");
        public string Revision => $"R{Recipe.Revision:00}";
        public string Size => $"{Recipe.Width:G6} × {Recipe.Height:G6}";
        public int Count => Recipe.Features.Length;
        public string Cutter => $"{(Recipe.Tool == ToolProfile.Flat ? "平底" : "U 槽")}  Ø{Recipe.ToolDiameter:G5}";
    }

    private sealed record RunRow(string Id, RunEvent[] Rows)
    {
        public string Label => $"{Rows[0].Time.ToLocalTime():MM-dd HH:mm:ss}    {Id}";
        public override string ToString() => Label;
    }

    private sealed record EventRow(RunEvent Entry)
    {
        public string Time => Entry.Time.ToLocalTime().ToString("HH:mm:ss.fff");
        public string Code => Entry.Code;
        public string Block => Entry.BlockIndex < 0 ? "—" : (Entry.BlockIndex + 1).ToString();
        public string Title => Code switch
        {
            "RUN_START" => "开始仿真", "PLAN_READY" => "计划就绪", "BLOCK_INTENT" => "准备下发",
            "BLOCK_DONE" => "完成并停稳", "RUN_COMPLETE" => "仿真完成", "RUN_UNKNOWN" => "未知 · 待判",
            "RUN_STOP" => "终止 · 待判", "RUN_FAULT" => "故障 · 待判", "MANUAL_REVIEW" => "定位复核", _ => "运行记录"
        };
    }

    public RecordsDialog(string root, bool canRestore)
    {
        _root = root;
        _store = new(root);
        _edit = canRestore;
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        Mode.Text = canRestore ? "离线仿真   /   诊断只读" : "只读模式   /   就绪后可编辑";
        Board.RouteOverlay = true;
        ShowPage(HistoryTab);
    }

    private void Report(string text, bool error = false)
    {
        Hint.Text = text;
        Hint.ToolTip = text;
        Hint.Foreground = (Brush)FindResource(error ? "Danger" : "Sub");
    }

    private void SelectTab(object sender, RoutedEventArgs e) => ShowPage((Button)sender);
    private void RefreshClick(object sender, RoutedEventArgs e) => ShowPage(_tab);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void ShowPage(Button page)
    {
        _tab = page;
        foreach (var tab in new[] { HistoryTab, VersionTab, ToolTab })
            tab.Style = (Style)FindResource(page == tab ? "Primary" : "Secondary");
        HistoryPane.Visibility = page == HistoryTab ? Visibility.Visible : Visibility.Collapsed;
        VersionPane.Visibility = page == VersionTab ? Visibility.Visible : Visibility.Collapsed;
        ToolPane.Visibility = page == ToolTab ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (page == HistoryTab)
            {
                _runs = [];
                Filter();
                _runs = new RunJournal(_root).ReadRecent(int.MaxValue).GroupBy(x => x.RunId)
                    .Select(g => new RunRow(g.Key, g.ToArray())).OrderByDescending(r => r.Rows[^1].Time).ToArray();
                Filter();
            }
            else if (page == VersionTab)
            {
                Versions.ItemsSource = null;
                Restore.IsEnabled = false;
                Versions.ItemsSource = _store.ReadVersions().Select(x => new VersionRow(x)).ToArray();
                Versions.SelectedIndex = 0;
                Report(!_edit ? "只读模式。就绪后可将历史版本恢复为草稿。" :
                    Versions.Items.Count == 0 ? "还没有归档版本。" : "恢复只改变编辑草稿。当前活动配方与历史版本均会保留。");
            }
            else ShowTools();
        }
        catch (Exception ex) { Report("读取失败，请核对生产数据。 " + ex.Message, true); }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) { if (IsInitialized) Filter(); }
    private void Filter()
    {
        string query = Query.Text.Trim();
        var rows = _runs.Where(r => r.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Runs.ItemsSource = rows;
        Runs.SelectedIndex = rows.Length > 0 ? 0 : -1;
        Matches.Text = $"匹配 {rows.Length} / {_runs.Length} 次运行";
        if (rows.Length == 0) LoadRun(null);
    }

    private void RunSelected(object sender, SelectionChangedEventArgs e) => LoadRun(Runs.SelectedItem as RunRow);

    private void LoadRun(RunRow? run)
    {
        _plan = null;
        Events.ItemsSource = null;
        Board.Visibility = Visibility.Collapsed;
        NoPlan.Visibility = Visibility.Visible;
        NoPlan.Text = run == null ? "暂无匹配的运行记录" : "未找到计划快照。仍可逐条查看事件。";
        PlanTitle.Text = "计划快照";
        PlanInfo.Text = Detail.Text = StepDetail.Text = ProgressText.Text = "";
        Previous.IsEnabled = Next.IsEnabled = false;
        Report("回放仅按事件逐条定位刀路。未确认的块不推测进度，也不会重新执行。");
        if (run == null) return;
        try
        {
            _plan = _store.ReadPlan(run.Id);
            if (_plan is { } p)
            {
                PlanTitle.Text = $"{p.Recipe.Name}   R{p.Recipe.Revision:00}   ·   {p.Blocks.Length} 块";
                PlanInfo.Text = $"总长 {p.Blocks.Sum(b => b.Length):F3} mm    角度 {p.Alignment.AngleDeg:F3}°    复核误差 {p.Alignment.CheckError:F4} mm\n计划摘要  {p.Hash[..16]}…{p.Hash[^8..]}    ·    悬停查看完整摘要";
                PlanInfo.ToolTip = p.Hash;
                Board.Zoom(0);
                Board.Visibility = Visibility.Visible;
                NoPlan.Visibility = Visibility.Collapsed;
            }
            else if (run.Rows.Any(e => e.Code is "PLAN_READY" or "BLOCK_DONE" or "BLOCK_INTENT"))
                Report("本次运行已有计划或块事件，但缺少对应的计划快照。请核对归档。", true);
        }
        catch (Exception ex) { _plan = null; NoPlan.Text = ex.Message; Report(ex.Message, true); }
        Events.ItemsSource = run.Rows.Select(e => new EventRow(e)).ToArray();
        Events.SelectedIndex = run.Rows.Length - 1;
    }

    private void EventSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Events.SelectedItem is not EventRow row || Runs.SelectedItem is not RunRow run) return;
        Events.ScrollIntoView(row);
        int index = Events.SelectedIndex;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < run.Rows.Length;
        Detail.Text = $"{row.Entry.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}   {row.Entry.Message}";
        var done = run.Rows.Take(index + 1).Where(r => r.Code == "BLOCK_DONE").Select(r => r.BlockIndex).ToHashSet();
        ProgressText.Text = $"事件 {index + 1} / {run.Rows.Length}    已确认 {done.Count} 块";
        if (_plan is not { } plan) { StepDetail.Text = row.Title; return; }
        int block = row.Entry.BlockIndex;
        if (block < -1 || block >= plan.Blocks.Length || done.Any(i => i < 0 || i >= plan.Blocks.Length))
        {
            Board.Visibility = Visibility.Collapsed;
            NoPlan.Visibility = Visibility.Visible;
            NoPlan.Text = "块序号超出归档范围，无法匹配刀路。";
            StepDetail.Text = "";
            return;
        }
        Board.Visibility = Visibility.Visible;
        NoPlan.Visibility = Visibility.Collapsed;
        int prefix = 0;
        while (done.Contains(prefix)) prefix++;
        Board.Selected = block;
        Board.Display(plan, new(Phase.Unknown, run.Id, prefix, -1, 0, default, false, false, null, null, null, "", "", plan));
        double length = done.Sum(i => plan.Blocks[i].Length);
        StepDetail.Text = $"{row.Title}    已确认 {length:F3} mm";
        if (block >= 0)
        {
            var b = plan.Blocks[block];
            StepDetail.Text += $"\n{b.Id}   计划 {b.Length:F3} mm   轴起点 ({b.AxisPath[0].X:F2}, {b.AxisPath[0].Y:F2})   {(done.Contains(block) ? "已确认" : "未确认")}";
        }
        else StepDetail.Text += "\n滚轮缩放，按住右键平移。";
    }

    private void FitClick(object sender, RoutedEventArgs e) => Board.Zoom(0);
    private void StepClick(object sender, RoutedEventArgs e) => Events.SelectedIndex += sender == Next ? 1 : -1;
    private void VersionSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = Versions.SelectedItem as VersionRow;
        Restore.IsEnabled = _edit && row != null;
        VersionInfo.Text = row == null ? "" : $"选中 {row.Recipe.Name}   {row.Revision}    ·    切深 {row.Recipe.CutZ:G5} mm    净空 {row.Recipe.ClearanceZ:G5} mm";
    }

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (!_edit || Versions.SelectedItem is not VersionRow row) return;
        try
        {
            RecipeStore.Validate(row.Recipe);
            Result = RecipeStore.Clone(row.Recipe);
            DialogResult = true;
        }
        catch (Exception ex) { Result = null; Report("无法恢复此版本。 " + ex.Message, true); }
    }

    private void ShowTools()
    {
        SaveLimit.IsEnabled = Replace.IsEnabled = Limit.IsEnabled = false;
        Tools.ItemsSource = null;
        Limit.Text = Length.Text = Balance.Text = ToolName.Text = "";
        Meter.Value = 0;
        var tools = _store.ReadTools();
        var t = tools[0];
        ToolName.Text = $"当前模拟刀具   T{t.Number:0000}    /    已完成 {t.CompletedBlocks} 块";
        Length.Text = $"已确认  {t.ConfirmedMm:N3} mm";
        Balance.Text = $"剩余 {t.RemainingMm:N3} mm    /    阈值 {t.LimitMm:N3} mm";
        Meter.Value = Math.Min(100, t.ConfirmedMm / t.LimitMm * 100);
        Meter.Foreground = (Brush)FindResource(t.RemainingMm <= 0 ? "Danger" : "Brand");
        Limit.Text = t.LimitMm.ToString(CultureInfo.InvariantCulture);
        SaveLimit.IsEnabled = Replace.IsEnabled = Limit.IsEnabled = _edit;
        Tools.ItemsSource = tools.Select(x => new
        {
            Label = $"T{x.Number:0000}", Time = x.Installed.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss"),
            Count = x.CompletedBlocks, Used = x.ConfirmedMm.ToString("N3"), Max = x.LimitMm.ToString("N3"),
            Status = x != t ? "已更换" : t.RemainingMm <= 0 ? "寿命已到" : "使用中"
        }).ToArray();
        Report(t.RemainingMm <= 0 ? "已达到寿命阈值，启动已阻断。请核对刀具并登记换刀。" :
            "仅统计已确认长度，未决块用量未知。启动时核对整板所需长度，余量不足时禁止开切。", t.RemainingMm <= 0);
    }

    private void ToolClick(object sender, RoutedEventArgs e)
    {
        if (!_edit) return;
        try
        {
            if (!double.TryParse(Limit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double mm)
                || !double.IsFinite(mm) || mm <= 0 || mm > 1e9)
                throw new InvalidDataException("请输入有效的毫米数，范围为大于 0 至 10⁹。");
            if (sender == Replace)
            {
                if (MessageBox.Show(this, $"登记一把阈值为 {mm:G} mm 的新模拟刀具？旧刀用量将保留。", "确认换刀",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                _store.ReplaceTool(mm);
            }
            else _store.SetLimit(mm);
            ShowTools();
            if (Meter.Value < 100) Report(sender == Replace ? "已登记新刀，旧刀记录已保留。" : "阈值已保存，启动时将核对整板用量。");
        }
        catch (Exception ex) { Report("刀具设置未确认。 " + ex.Message, true); }
    }
}
