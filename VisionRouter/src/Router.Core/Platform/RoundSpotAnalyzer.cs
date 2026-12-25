using VisionMotion.Platform;

namespace Router.Core;

// Image coordinates are in pixels. Positive Y points down in this type only.
public readonly record struct Spot(double X, double Y, double Score);

public sealed class RoundSpotAnalyzer : IFrameAnalyzer<Spot>
{
    public Spot Analyze(GrayFrame frame)
    {
        const int side = SyntheticMark.Size;
        if (frame.Width < side || frame.Height < side)
            throw new InvalidDataException("视野小于检测窗口。");
        int left = (frame.Width - side) / 2, top = (frame.Height - side) / 2;
        var roi = new byte[side * side];
        for (int y = 0; y < side; y++)
            frame.Pixels.Span.Slice((y + top) * frame.Stride + left, side).CopyTo(roi.AsSpan(y * side));
        var (x, yOffset, score) = SyntheticMark.DetectWithScore(roi);
        return new(left + side/2 + x / SyntheticMark.MmPerPixel, top + side/2 - yOffset / SyntheticMark.MmPerPixel, score);
    }
}
