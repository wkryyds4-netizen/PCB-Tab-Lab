using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Router.Core;

namespace Router.Desktop;

public partial class CalibrationDialog : Window
{
    private readonly Recipe _draft;
    private bool _loading = true;
    public Recipe? Result { get; private set; }

    public CalibrationDialog(Recipe recipe)
    {
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, work.Width);
        MinHeight = Math.Min(MinHeight, work.Height);
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        _draft = Registration.ForPanel(recipe, 0);
        Job.Text = $"{recipe.Name}    /    R{recipe.Revision:00}    /    标称装夹";
        Job.ToolTip = Job.Text;
        SetFields(_draft.Calibration ?? MachineCalibration.Default);
    }

    private void SetFields(MachineCalibration c)
    {
        _loading = true;
        PixelScale.Text = c.MmPerPixel.ToString("R", CultureInfo.InvariantCulture);
        CameraAngle.Text = c.CameraAngleDeg.ToString("R", CultureInfo.InvariantCulture);
        CameraX.Text = c.CameraOffset.X.ToString("R", CultureInfo.InvariantCulture);
        CameraY.Text = c.CameraOffset.Y.ToString("R", CultureInfo.InvariantCulture);
        ToolX.Text = c.ToolOffset.X.ToString("R", CultureInfo.InvariantCulture);
        ToolY.Text = c.ToolOffset.Y.ToString("R", CultureInfo.InvariantCulture);
        _loading = false;
        TryBuild(out _);
    }

    private void ShowFrames(Recipe recipe)
    {
        if (FrameA.Source != null) return;
        Image[] images = [FrameA, FrameB, FrameC];
        TextBlock[] labels = [SpotA, SpotB, SpotC];
        var points = ManualMarks.Detect(recipe, Scenario.Normal);
        for (int i = 0; i < 3; i++)
        {
            var frame = Registration.Sample(recipe, i, false);
            images[i].Source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Gray8, null,
                frame.Pixels.ToArray(), frame.Stride);
            labels[i].Text = $"{frame.TriggerId}    {points[i].X:F2},  {points[i].Y:F2}";
        }
    }

    private static double Read(TextBox input, string field)
    {
        if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new InvalidDataException($"请为{field}输入有限数值，小数使用英文句点。");
        return value;
    }

    private static string Format(XY point) => $"X  {point.X:F4}       Y  {point.Y:F4}";

    internal bool TryBuild(out Recipe? candidate)
    {
        candidate = null;
        ApplyCalibration.IsEnabled = false;
        FitReadout.Text = Translation.Text = SlideTarget.Text = "—";
        try
        {
            var c = new MachineCalibration(Read(PixelScale, "像素比例"),
                new(Read(CameraX, "相机 X"), Read(CameraY, "相机 Y")),
                new(Read(ToolX, "刀轴 X"), Read(ToolY, "刀轴 Y")), Read(CameraAngle, "相机安装角"));
            var edited = _draft with { Calibration = c };
            ShowFrames(edited);
            var fit = Registration.Locate(edited);
            FitReadout.Text = $"{fit.AngleDeg:F4}°      /      {fit.CheckError:F4} mm";
            Translation.Text = Format(fit.Translation);
            if (edited.Features.Length > 0)
            {
                var plan = Planner.Compile(edited, fit);
                SlideTarget.Text = Format(plan.Blocks[0].AxisPath[0]);
                ValidationStatus.Text = $"三点定位与 {plan.Blocks.Length} 个切削块预检通过。返回后仍需保存配方。";
            }
            else
            {
                ValidationStatus.Text = "三点定位通过。尚无刀路，完成示教后再检查滑台目标。";
            }
            ValidationStatus.Foreground = (Brush)FindResource("Brand");
            ValidationStatus.ToolTip = null;
            ApplyCalibration.IsEnabled = true;
            candidate = RecipeStore.Clone(edited);
            return true;
        }
        catch (InvalidDataException ex)
        {
            ValidationStatus.Foreground = (Brush)FindResource("Danger");
            ValidationStatus.Text = ex.Message;
            ValidationStatus.ToolTip = ex.Message;
            return false;
        }
    }

    private void ParameterChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) TryBuild(out _);
    }

    private void ResetClick(object sender, RoutedEventArgs e) => SetFields(MachineCalibration.Default);

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var candidate)) return;
        Result = candidate;
        DialogResult = true;
    }
}
