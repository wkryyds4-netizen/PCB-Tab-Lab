using static Router.Core.Geometry2D;
using VisionMotion.Platform;

namespace Router.Core;

public static class Registration
{
    public const double MinBaseline = 50;
    public const double MaxBaselineError = 0.10;
    public const double MinCheckHeight = 10;
    public const double MaxCheckError = 0.05;
    private const double Epsilon = 1e-10;
    // Fixed geometry of the simulator. User-entered calibration must never change an exposure.
    private static readonly XY SimulatedCamera = new(15, -4);
    private static readonly XY NominalTranslation = new(40, 20);
    private const double NominalAngle = Math.PI / 180;

    /// <summary>注入本次装夹序号。只复制设计值，不把上一次变换累加到板坐标。</summary>
    public static Recipe ForPanel(Recipe input, int panelIndex)
    {
        Require(panelIndex >= 0, "仿真装夹序号必须非负");
        return RecipeStore.Clone(input) with { PanelIndex = panelIndex };
    }

    /// <summary>三张独立的仿真曝光。错标只改变 C 的图像，拍照位置保持不动。</summary>
    public static Alignment Locate(Recipe recipe, bool mismatch = false) =>
        RouterModules.Milling(mismatch).Locate(recipe);

    private static readonly XY[] Offsets = [new(0.35, -0.15), new(-0.20, 0.10), new(0.12, 0.08)];
    public static GrayFrame Sample(int index, bool mismatch) => Sample(RecipeStore.Demo(), index, mismatch);

    public static GrayFrame Sample(Recipe input, int index, bool mismatch)
    {
        RecipeStore.ValidateMarks(input);
        Require(index is >= 0 and < 3, "定位帧索引应为 0、1 或 2");
        var (_, d) = Exposure(input, index);
        var data = SyntheticMark.Render(d.X + (mismatch && index == 2 ? 0.2 : 0), d.Y);
        return new GrayFrame("simulation.triggered", 3L * input.PanelIndex + index + 1, DateTimeOffset.UtcNow,
            SyntheticMark.Size, SyntheticMark.Size, SyntheticMark.Size, data, "ABC"[index].ToString());
    }

    // Nominal exposure positions are fixed for a recipe. The physical board moves in the fixture.
    private static (XY Slide, XY Displacement) Exposure(Recipe input, int index)
    {
        var mark = input.Marks[index];
        var nominal = Add(Rotate(mark, NominalAngle), NominalTranslation);
        var slide = Sub(Sub(nominal, SimulatedCamera), Offsets[index]);
        Require(InTravel(slide), $"Mark {"ABC"[index]} 拍照位置超出滑台行程");
        if (input.PanelIndex == 0) return (slide, Offsets[index]);

        // A repeatable small displacement and yaw, bounded even at Int32.MaxValue.
        double phase = Math.Tau * ((input.PanelIndex * 0.6180339887498949) % 1);
        var (s, c) = Math.SinCos(phase);
        var translation = Add(NominalTranslation, new(0.035 * c, 0.035 * s));
        double angle = NominalAngle + 0.010 * Math.PI / 180 * Math.Sin(phase + 0.8);
        var actual = Add(Rotate(mark, angle), translation);
        return (slide, Sub(actual, Add(slide, SimulatedCamera)));
    }

    internal static XY DetectPixel(Recipe input, int index, bool mismatch, IFrameAnalyzer<Spot> analyzer)
    {
        var spot = analyzer.Analyze(Sample(input, index, mismatch));
        Require(double.IsFinite(spot.X) && double.IsFinite(spot.Y) &&
            spot.X >= 0 && spot.X <= SyntheticMark.Size - 1 && spot.Y >= 0 && spot.Y <= SyntheticMark.Size - 1,
            $"Mark {"ABC"[index]} 识别坐标无效");
        return new(spot.X, spot.Y);
    }

    internal static Alignment Locate(Recipe recipe, bool mismatch, IFrameAnalyzer<Spot> analyzer) =>
        FitPixels(recipe, i => DetectPixel(recipe, i, mismatch, analyzer));

    // The exposure positions and calibration remain fixed when the operator changes a pixel.
    internal static Alignment FitPixels(Recipe recipe, Func<int, XY> readPixel)
    {
        RecipeStore.ValidateMarks(recipe);
        var calibration = recipe.Calibration ?? MachineCalibration.Default;
        const int center = SyntheticMark.Size / 2;
        var measured = new XY[3];
        for (int i = 0; i < measured.Length; i++)
        {
            var (q, _) = Exposure(recipe, i);
            var pixel = readPixel(i);
            var local = Scale(new(pixel.X - center, center - pixel.Y), calibration.MmPerPixel);
            var offset = Rotate(local, calibration.CameraAngleDeg * Math.PI / 180);
            measured[i] = Add(Add(q, calibration.CameraOffset), offset);
        }
        return Fit(recipe.Marks, measured) with { Calibration = recipe.Calibration, PanelIndex = recipe.PanelIndex };
    }

    /// <summary>板系刀心到滑台原点。刀具偏置在机床系内扣除。</summary>
    public static XY ToAxis(XY p, Alignment a)
    {
        CheckTransform(p, a);
        var q = Sub(Add(Rotate(p, a.AngleDeg * Math.PI / 180), a.Translation),
            (a.Calibration ?? MachineCalibration.Default).ToolOffset);
        Require(IsFinite(q), "滑台坐标计算溢出");
        return q;
    }

    /// <summary>滑台原点到板系刀心，与 ToAxis 互逆。</summary>
    public static XY ToBoard(XY q, Alignment a)
    {
        CheckTransform(q, a);
        var p = Rotate(Sub(Add(q, (a.Calibration ?? MachineCalibration.Default).ToolOffset), a.Translation),
            -a.AngleDeg * Math.PI / 180);
        Require(IsFinite(p), "板系坐标计算溢出");
        return p;
    }

    private static void CheckTransform(XY point, Alignment a) =>
        Require(IsFinite(point) && a != null && double.IsFinite(a.AngleDeg) && IsFinite(a.Translation),
            "待变换坐标、角度与平移必须是有限数");

    /// <summary>仅用 A、B 求保向刚体变换。C 全程留作独立校验。</summary>
    public static Alignment Fit(XY[] design, XY[] measured)
    {
        Require(design is { Length: 3 } && measured is { Length: 3 }, "定位需要 A、B 和独立检查点 C");
        Require(design.All(IsFinite) && measured.All(IsFinite), "Mark 坐标必须是有限数");
        var u = Sub(design[1], design[0]);
        var v = Sub(measured[1], measured[0]);
        var lu = Length(u);
        var lv = Length(v);
        Require(Math.Min(lu, lv) >= MinBaseline - Epsilon, $"AB 基线过短，至少 {MinBaseline} mm");
        Require(Math.Abs(lu - lv) <= MaxBaselineError + Epsilon, $"AB 基线长度不符，偏差 {Math.Abs(lu - lv):F4} mm");
        var h = Cross(u, Sub(design[2], design[0])) / lu;
        var mh = Cross(v, Sub(measured[2], measured[0])) / lv;
        Require(Math.Min(Math.Abs(h), Math.Abs(mh)) >= MinCheckHeight - Epsilon, "C 太靠近 AB 直线");
        Require(h * mh > 0, "三点方向翻转，疑似镜像或错配");

        var radians = Math.Atan2(Cross(u, v), Dot(u, v));
        var midpoint = Scale(Add(design[0], design[1]), 0.5);
        var measuredMidpoint = Scale(Add(measured[0], measured[1]), 0.5);
        var offset = Sub(measuredMidpoint, Rotate(midpoint, radians));
        var predicted = Add(Rotate(design[2], radians), offset);
        var error = Distance(measured[2], predicted);
        Require(error <= MaxCheckError + Epsilon, $"独立检查点 C 超差，误差 {error:F4} mm，上限 {MaxCheckError} mm");
        return new(radians * 180 / Math.PI, offset, error, [.. measured]);
    }
}
