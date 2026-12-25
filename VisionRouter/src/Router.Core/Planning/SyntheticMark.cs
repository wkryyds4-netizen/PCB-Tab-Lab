namespace Router.Core;

/// <summary>单个亮圆标记的灰度回放器。图像列向右、行向下，机床 Y 向上。</summary>
public static class SyntheticMark
{
    public const int Size = 128;
    public const double MmPerPixel = 0.01;
    private const int Center = Size / 2;
    private const int Radius = 16;
    private const byte Threshold = 128;

    public static byte[] Render(double dxMm, double dyMm)
    {
        if (!double.IsFinite(dxMm) || !double.IsFinite(dyMm))
            throw new InvalidDataException("合成 Mark 的位置必须为有限数");

        var pixels = new byte[Size * Size];
        var col = Center + dxMm / MmPerPixel;
        var row = Center - dyMm / MmPerPixel;
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            double r = Math.Sqrt((x - col) * (x - col) + (y - row) * (y - row));
            // 一像素过渡带。固定灰度纹理使回放不依赖时钟或随机种子。
            var coverage = Math.Clamp(Radius + 0.5 - r, 0, 1);
            var texture = coverage is 0 or 1 ? (x * 13 + y * 7) % 9 - 4 : 0;
            pixels[y * Size + x] = (byte)(32 + texture + 192 * coverage);
        }
        return pixels;
    }

    public static XY Detect(byte[] pixels)
    {
        var (dx, dy, _) = DetectWithScore(pixels);
        return new(dx, dy);
    }

    /// <summary>只接收完整、未饱和的单个亮斑。返回标定平面偏移和形状分数。</summary>
    public static (double DxMm, double DyMm, double Score) DetectWithScore(byte[] pixels)
    {
        if (pixels is null || pixels.Length != Size * Size)
            throw new InvalidDataException("Mark 图像尺寸错误");

        int count = 0, first = -1;
        double sx = 0, sy = 0, sr2 = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] < Threshold) continue;
            int x = i % Size, y = i / Size;
            if (x == 0 || y == 0 || x == Size - 1 || y == Size - 1 || pixels[i] == 255)
                throw new InvalidDataException("Mark 出视野或过曝");
            if (first < 0) first = i;
            count++;
            sx += x;
            sy += y;
            sr2 += x * x + y * y;
        }
        if (count == 0) throw new InvalidDataException("未检出 Mark");

        // 上一步已排除边缘像素，四邻域索引始终有效。
        var seen = new bool[pixels.Length];
        var queue = new Queue<int>();
        void Visit(int i)
        {
            if (seen[i] || pixels[i] < Threshold) return;
            seen[i] = true;
            queue.Enqueue(i);
        }
        Visit(first);
        int connected = 0;
        while (queue.TryDequeue(out int i))
        {
            connected++;
            Visit(i - 1);
            Visit(i + 1);
            Visit(i - Size);
            Visit(i + Size);
        }
        if (connected != count) throw new InvalidDataException("存在多个 Mark 候选");

        var cx = sx / count;
        var cy = sy / count;
        // 同面积圆盘的极惯性矩为 A²/(2π)。
        var moment = sr2 - count * (cx * cx + cy * cy);
        var areaError = Math.Abs(count / (Math.PI * Radius * Radius) - 1);
        var momentError = Math.Abs(2 * Math.PI * moment / (count * count) - 1);
        var score = 1 - areaError - momentError;
        if (score < 0.90) throw new InvalidDataException("Mark 尺度或形状不符");
        return ((cx - Center) * MmPerPixel, (Center - cy) * MmPerPixel, score);
    }
}
