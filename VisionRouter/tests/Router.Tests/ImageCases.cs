using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static IEnumerable<(string, Action)> ImageCases()
    {
        yield return ("I01 独立像素样本核对列、行、正负号和毫米换算", () =>
        {
            // 不用 Render 生成已知答案，避免合成器和检测器共用错误的 Y 轴方向。
            var mark = SyntheticMark.DetectWithScore(Discs((99, 79)));
            Near(0.35, mark.DxMm);
            Near(-0.15, mark.DyMm);
            Check(mark.Score is >= 0.90 and <= 1);
        });
        yield return ("I02 灰度回放重复一致，覆盖四象限和亚像素偏移", () =>
        {
            foreach (var (x, y) in new[] { (-0.201, 0.102), (0.12, 0.08), (-0.17, -0.2), (0.35, -0.15) })
            {
                var pixels = SyntheticMark.Render(x, y);
                Check(pixels.Length == 128 * 128);
                Check(pixels.SequenceEqual(SyntheticMark.Render(x, y)));
                NearPoint(new(x, y), SyntheticMark.Detect(pixels), 0.005);
            }
        });
        yield return ("I03 无目标、多目标、过曝、出界、尺寸错误均拒绝", () =>
        {
            var saturated = Discs((64, 64));
            saturated[64 * 128 + 64] = 255;
            Reject<InvalidDataException>(() => SyntheticMark.Detect(Discs()));
            Reject<InvalidDataException>(() => SyntheticMark.Detect(Discs((30, 64), (90, 64))));
            Reject<InvalidDataException>(() => SyntheticMark.Detect(saturated));
            Reject<InvalidDataException>(() => SyntheticMark.Detect(Discs((8, 64))));
            Reject<InvalidDataException>(() => SyntheticMark.Detect(new byte[16]));
            Reject<InvalidDataException>(() => SyntheticMark.Render(double.NaN, 0));
            Reject<InvalidDataException>(() => SyntheticMark.Render(0, double.PositiveInfinity));
        });
        yield return ("I04 拒绝亮点和面积近似但形状错误的亮条", () =>
        {
            var pixels = new byte[128 * 128];
            pixels[64 * 128 + 64] = 200;
            Reject<InvalidDataException>(() => SyntheticMark.Detect(pixels));
            for (int row = 59; row < 69; row++)
                Array.Fill(pixels, (byte)200, row * 128 + 24, 80);
            Reject<InvalidDataException>(() => SyntheticMark.Detect(pixels));
        });
    }

    private static byte[] Discs(params (int Col, int Row)[] centres)
    {
        var image = new byte[128 * 128];
        foreach (var (cx, cy) in centres)
        for (int row = 0; row < 128; row++)
        for (int col = 0; col < 128; col++)
            if ((col - cx) * (col - cx) + (row - cy) * (row - cy) <= 16 * 16)
                image[128 * row + col] = 200;
        return image;
    }
}
