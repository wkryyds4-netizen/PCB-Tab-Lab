using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Router.Core;

namespace Router.Desktop;

public partial class BridgeDialog : Window
{
    private readonly Recipe _draft;
    private BridgeReview? _review;
    private BridgeRow[] _rows = [];
    private static string Samples => Path.Combine(AppContext.BaseDirectory, "samples");
    public Recipe? Result { get; private set; }

    private readonly IOdbBridgeRecognizer _recognizer;
    private CancellationTokenSource? _recognition;
    public BridgeDialog(Recipe recipe) : this(recipe,RouterModules.Default.Create<IOdbBridgeRecognizer>(RouterModules.OdbBridges)) { }

    internal BridgeDialog(Recipe recipe, IOdbBridgeRecognizer recognizer)
    {
        _recognizer=recognizer;
        InitializeComponent();
        RunRecognizer.IsEnabled=recognizer is not UnavailableOdbBridgeRecognizer;
        if(RunRecognizer.IsEnabled)
        {
            AdapterStatus.Text="已注册识别适配器。结果需勾选复核，示例数据由人工构造。";
            RunRecognizer.ToolTip="选择 ODB++ 作业文件，调用已注册的识别器";
        }
        Closed+=(_,_)=>_recognition?.Cancel();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        _draft = RecipeStore.Clone(recipe);
        BoardInfo.ToolTip = BoardInfo.Text = $"{recipe.Name}    /    {recipe.Width} × {recipe.Height} mm    /    现有 {recipe.Features.Length} 条";
        Diagram.Picked += index => FocusRow(_rows[index]);
        SetReview(null, "");
        try
        {
            Diagram.SetBoard(_draft, _draft.Features.Length == 0 ? [] : Planner.Preview(_draft).Blocks);
        }
        catch (Exception ex)
        {
            RunRecognizer.IsEnabled = OpenFile.IsEnabled = Example.IsEnabled = false;
            Message("当前草稿无法预览，请返回示教检查。" + ex.Message, true);
        }
    }

    private async void RecognizeClick(object sender,RoutedEventArgs e)
    {
        if(!RunRecognizer.IsEnabled)return;
        var dialog=new OpenFileDialog{Title="选择 ODB++ 作业文件",Filter="ODB++ 作业|*.tgz;*.tar.gz;*.zip|其他作业文件|*.*",
            CheckFileExists=true,DereferenceLinks=false};
        if(dialog.ShowDialog(this)==true)await LoadJobAsync(dialog.FileName);
    }

    internal async Task<bool> LoadJobAsync(string job)
    {
        if(!RunRecognizer.IsEnabled || _recognition!=null)return false;
        SetReview(null,"");
        using var request=new CancellationTokenSource();
        _recognition=request;
        RunRecognizer.IsEnabled=OpenFile.IsEnabled=Example.IsEnabled=false;
        Message("正在读取连接筋，关闭复核窗口可取消。");
        try
        {
            var batch=await _recognizer.RecognizeAsync(job,request.Token);
            request.Token.ThrowIfCancellationRequested();
            SetReview(new BridgeReview(_draft,batch),job);
            return true;
        }
        catch(Exception ex)
        {
            if(!request.IsCancellationRequested)
            {
                SetReview(null,"");
                Message("识别未完成，原稿保留。"+ex.Message,true);
            }
            return false;
        }
        finally
        {
            _recognition=null;
            if(!request.IsCancellationRequested)RunRecognizer.IsEnabled=OpenFile.IsEnabled=Example.IsEnabled=true;
        }
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择本地连接筋候选文件", Filter = "候选 JSON (*.json)|*.json",
            CheckFileExists = true, InitialDirectory = Samples, DereferenceLinks = false
        };
        if (picker.ShowDialog(this) == true) LoadCandidates(picker.FileName);
    }

    private void ExampleClick(object sender, RoutedEventArgs e) =>
        LoadCandidates(Path.Combine(Samples, "BRIDGES-04.json"));

    internal bool LoadCandidates(string path)
    {
        try
        {
            SetReview(BridgeReview.Load(_draft, path), path);
            return true;
        }
        catch (Exception ex)
        {
            SetReview(null, "");
            Message("导入失败，已清空候选。原草稿保留。" + ex.Message, true);
            return false;
        }
    }

    private void SetReview(BridgeReview? review, string path)
    {
        Result = null;
        _review = review;
        _rows = review == null ? [] : review.Batch.Candidates
            .Select((item, i) => new BridgeRow(item, review.Conflicts[i])).ToArray();
        Diagram.SetRows(_rows);
        Candidates.ItemsSource = _rows;
        Placeholder.Visibility = review == null ? Visibility.Visible : Visibility.Collapsed;
        SourceLabel.ToolTip = SourceLabel.Text = review == null ? "等待导入" : $"来源    {review.Batch.Source}";
        FileLabel.ToolTip = path;
        FileLabel.Text = review == null ? "支持版本 1  ·  本地 JSON  ·  最大 1 MiB" : Path.GetFileName(path);
        SelectAll.IsEnabled = _rows.Any(row => row.Available);
        Candidates.SelectedIndex = _rows.Length == 0 ? -1 : 0;
        UpdateDetail();
        RefreshChecks();
    }

    private void FocusRow(BridgeRow row)
    {
        Candidates.SelectedItem = row;
        Candidates.ScrollIntoView(row);
    }

    private void FocusChanged(object sender, SelectionChangedEventArgs e) => UpdateDetail();

    private void UpdateDetail()
    {
        var row = Candidates.SelectedItem as BridgeRow;
        Diagram.FocusCandidate(row);
        DetailHint.Foreground = (Brush)FindResource(row?.Conflict == null ? "Sub" : "Danger");
        Detail.ToolTip = Detail.Text = row?.Description ?? "选中一行查看起终点和方向";
        DetailHint.ToolTip = DetailHint.Text = row?.Conflict ?? "置信度由文件提供。点选只定位，勾选后才会追加。";
    }

    private void CheckClick(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var row = (BridgeRow)box.DataContext;
        row.Included = box.IsChecked == true;
        FocusRow(row);
        RefreshChecks();
    }

    private void BulkClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows) row.Included = sender == SelectAll;
        RefreshChecks();
    }

    private void RefreshChecks()
    {
        int count = _rows.Count(row => row.Included);
        int total = count + _draft.Features.Length;
        CountLabel.Text = $"已勾选  {count} / {_rows.Length}";
        Clear.IsEnabled = count > 0;
        Confirm.IsEnabled = count > 0 && total <= 2048;
        Diagram.InvalidateVisual();
        if (_review == null) Message("打开候选文件，先核对板名、尺寸和连接筋位置。");
        else if (!SelectAll.IsEnabled) Message("所有候选均与已有图元冲突。点选对应行查看原因。", true);
        else if (total > 2048) Message("追加后超过 2048 条图元，请减少勾选数量。", true);
        else if (count == 0) Message("请勾选要追加的直线。冲突项不可勾选，预检包含刀具扫掠和禁区检查。");
        else Message($"按文件顺序追加 {count} 条刀心直线，共 {total} 条。预检通过后仅返回示教草稿。");
    }

    private void Message(string text, bool error = false)
    {
        Outcome.Foreground = (Brush)FindResource(error ? "Danger" : "Sub");
        Outcome.ToolTip = Outcome.Text = text;
    }

    private void FitClick(object sender, RoutedEventArgs e) => Diagram.Fit();

    internal Recipe BuildDraft() => (_review ?? throw new InvalidDataException("请先导入候选文件"))
        .Append(Enumerable.Range(0, _rows.Length).Where(i => _rows[i].Included).ToArray());

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        try { Result = BuildDraft(); }
        catch (Exception ex)
        {
            Result = null;
            Message("预检未通过，草稿未变。" + ex.Message, true);
            return;
        }
        DialogResult = true;
    }
}

internal sealed class BridgeRow(BridgeCandidate candidate, string? conflict) : INotifyPropertyChanged
{
    public BridgeCandidate Candidate => candidate;
    public string? Conflict => conflict;
    public bool Available => conflict == null;
    public string Score => $"{candidate.Confidence:P1}";
    public string Length => $"{Math.Sqrt(Math.Pow(candidate.To.X - candidate.From.X, 2) + Math.Pow(candidate.To.Y - candidate.From.Y, 2)):0.###}";
    public string State => Available ? Included ? "已勾选" : "待复核" : "冲突";
    public string Description => $"{candidate.Id}    ({candidate.From.X}, {candidate.From.Y})  →  ({candidate.To.X}, {candidate.To.Y}) mm";
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool _included;
    public bool Included
    {
        get => _included;
        set
        {
            if (!Available || value == _included) return;
            _included = value;
            PropertyChanged?.Invoke(this, new(nameof(Included)));
            PropertyChanged?.Invoke(this, new(nameof(State)));
        }
    }
}
