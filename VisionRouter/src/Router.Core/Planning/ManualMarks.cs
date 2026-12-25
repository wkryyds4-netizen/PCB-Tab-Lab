using System.Security.Cryptography;
using System.Text.Json;
using VisionMotion.Platform;
using static Router.Core.Geometry2D;

namespace Router.Core;

/// <summary>Single-board input in trigger order A, B, C. No UI-supplied transform or plan.</summary>
public sealed record ManualReview(Guid ReviewId, string RecipeHash, Scenario Scenario,
    XY[] Pixels, string ReviewHash);

public static class ManualMarks
{
    public const double MaxOffsetPixels = 3.0;

    /// <summary>Pixel centers on the three 128×128 triggered frames, X right and Y down.</summary>
    public static XY[] Detect(Scenario scenario) => Detect(RecipeStore.Demo(), scenario);

    public static XY[] Detect(Recipe recipe, Scenario scenario)
    {
        Require(Enum.IsDefined(scenario), "未知的复核场景。");
        var analyzer = RouterModules.Default.Create<IFrameAnalyzer<Spot>>(RouterModules.Dot);
        var centers = new XY[3];
        for (int i = 0; i < centers.Length; i++)
            centers[i] = Registration.DetectPixel(recipe, i, scenario == Scenario.MarkMismatch, analyzer);
        return centers;
    }

    public static ManualReview Review(Recipe recipe, Scenario scenario, XY[] pixels)
    {
        var frozen = RecipeStore.Clone(recipe);
        Require(pixels is { Length: 3 }, "请依次复核 A、B、C 三个标记。");
        XY[] selected = [.. pixels];
        Fit(frozen, Detect(frozen, scenario), selected);
        var id = Guid.NewGuid();
        var hash = Digest(frozen);
        return new(id, hash, scenario, selected, ReviewDigest(id, hash, scenario, selected));
    }

    /// <summary>Preview may revalidate repeatedly. Only an accepted Start consumes the review ID.</summary>
    public static RunPlan Compile(Recipe recipe, Scenario scenario, ManualReview review)
    {
        var frozen = RecipeStore.Clone(recipe);
        var alignment = Verify(frozen, scenario, Freeze(review));
        return Planner.Compile(frozen, alignment);
    }

    internal static ManualReview Freeze(ManualReview review)
    {
        Require(review != null, "缺少人工复核记录。");
        // Preserve invalid input as an invalid set for the worker to reject and journal as V101.
        return review with { Pixels = review.Pixels is { Length: 3 } points ? [.. points] : [] };
    }

    internal static Alignment Verify(Recipe recipe, Scenario scenario, ManualReview review, Action<string>? audit = null)
    {
        XY[] centers = [];
        var selected = review.Pixels;
        string recipeHash = "";
        string reviewHash = "";
        void Record(string result) => audit?.Invoke(
            $"人工复核{result} · 原始 px {Points(centers)} · 人工 px {Points(selected)} · " +
            $"场景 {scenario}，装夹序号 {recipe.PanelIndex}，复核号 {review.ReviewId}，当前配方 {recipeHash}。" +
            (reviewHash.Length == 0 ? "" : $"复核摘要 {reviewHash}。"));

        try
        {
            Require(review.ReviewId != Guid.Empty, "复核号无效，请重新复核。");
            centers = Detect(recipe, scenario);
            recipeHash = Digest(recipe);
            Require(review.Scenario == scenario, "复核后场景已改变，请重新复核。");
            Require(review.RecipeHash == recipeHash, "复核后配方、标定或装夹已改变，请重新复核。");
            var fit = Fit(recipe, centers, selected);
            reviewHash = ReviewDigest(review.ReviewId, recipeHash, scenario, selected);
            Require(review.ReviewHash == reviewHash, "复核记录与原始摘要不符，请重新复核。");
            double delta = selected.Zip(centers, Distance).Max();
            Record(FormattableString.Invariant($"通过，最大偏移 {delta:F3} px，C 点误差 {fit.CheckError:F4} mm"));
            return fit;
        }
        catch (InvalidDataException error)
        {
            Record($"未通过，{error.Message}");
            throw;
        }
    }

    private static Alignment Fit(Recipe recipe, XY[] centers, XY[] selected)
    {
        // A failed independent check on the actual images can never be overridden by clicking.
        Registration.FitPixels(recipe, i => centers[i]);
        Require(selected.Length == 3, "请依次复核 A、B、C 三个标记。");
        for (int i = 0; i < selected.Length; i++)
        {
            var p = selected[i];
            Require(IsFinite(p) && p.X >= 0 && p.Y >= 0 && p.X <= SyntheticMark.Size - 1 && p.Y <= SyntheticMark.Size - 1,
                $"标记 {"ABC"[i]} 的点选坐标无效或超出图像。");
            Require(Distance(p, centers[i]) <= MaxOffsetPixels,
                $"标记 {"ABC"[i]} 点选偏差超过 {MaxOffsetPixels} px，请重新点选亮斑中心。");
        }
        return Registration.FitPixels(recipe, i => selected[i]);
    }

    private static string Points(XY[] p) => p.Length != 3 ? "三点不完整" :
        FormattableString.Invariant($"A({p[0].X:R},{p[0].Y:R}) B({p[1].X:R},{p[1].Y:R}) C({p[2].X:R},{p[2].Y:R})");

    // Detect stale or modified input across the local pipe. This is not authentication.
    private static string ReviewDigest(Guid id, string hash, Scenario scenario, XY[] pixels) =>
        Digest(new { ReviewId = id, RecipeHash = hash, Scenario = scenario, Pixels = pixels });

    private static string Digest<T>(T value)
    {
        try { return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))); }
        catch (ArgumentException error) { throw new InvalidDataException("复核数据无法编码，请检查数值。", error); }
    }
}
