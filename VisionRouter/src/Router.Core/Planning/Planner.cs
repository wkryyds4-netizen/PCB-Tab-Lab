using System.Security.Cryptography;
using System.Text.Json;
using static Router.Core.Geometry2D;

namespace Router.Core;

public static class Planner
{
    private const double MaxSagitta = 0.0025;
    private const int MaxSegments = 100_000;

    public static RunPlan Preview(Recipe recipe)
    {
        var copy = RecipeStore.Clone(recipe);
        return Build(copy, Registration.Locate(copy));
    }

    public static RunPlan Compile(Recipe recipe, Alignment alignment)
    {
        var copy = RecipeStore.Clone(recipe);
        RecipeStore.ValidateMarks(copy);
        Require(alignment != null && alignment.Measured is { Length: 3 }, "缺少完整定位结果");
        Require(alignment.PanelIndex == copy.PanelIndex && alignment.Calibration == copy.Calibration,
            "装夹序号或标定参数已改变，请重新定位");
        // 由观测值重新计算，拒绝被修改的定位或与当前 Mark 不符的旧结果。
        var checkedFit = Registration.Fit(copy.Marks, [.. alignment.Measured]);
        Require(Math.Abs(checkedFit.AngleDeg - alignment.AngleDeg) <= 1e-9 &&
            Distance(checkedFit.Translation, alignment.Translation) <= 1e-9 &&
            Math.Abs(checkedFit.CheckError - alignment.CheckError) <= 1e-9 &&
            alignment.CheckError >= 0, "定位参数与三点观测不一致，请重新定位");
        return Build(copy, checkedFit with { Calibration = copy.Calibration, PanelIndex = copy.PanelIndex });
    }

    private static RunPlan Build(Recipe recipe, Alignment alignment)
    {
        RecipeStore.ValidateFields(recipe);
        double radius = recipe.ToolDiameter / 2;
        var blocks = new CutBlock[recipe.Features.Length];
        int segmentCount = 0;
        for (int i = 0; i < blocks.Length; i++)
        {
            var feature = recipe.Features[i];
            double right = feature.Side switch
            {
                OffsetSide.KeepLeft => radius,
                OffsetSide.KeepRight => -radius,
                _ => 0
            };
            var board = feature.Kind switch
            {
                GeometryKind.Line => OffsetLine(feature, right),
                GeometryKind.Arc => OffsetArc(feature, right),
                GeometryKind.UShape => ContinuousU(feature),
                _ => throw new InvalidDataException($"{feature.Id} 未知图元类型")
            };
            segmentCount += board.Length - 1;
            Require(segmentCount <= MaxSegments, $"{feature.Id} 计划超过 {MaxSegments} 段");

            // 直线段逐段查扫掠，包括下刀与退刀点。圆弧另留最大弓高。
            double envelope = radius + (feature.Kind == GeometryKind.Line ? 0 : MaxSagitta);
            var axis = new XY[board.Length];
            double length = 0;
            for (int j = 0; j < board.Length; j++)
            {
                var p = board[j];
                var q = axis[j] = Registration.ToAxis(p, alignment);
                if (!OnBoard(p, recipe, envelope))
                    throw new InvalidDataException($"{feature.Id} 刀具超出板边界，板坐标 ({p.X:F3}, {p.Y:F3})");
                if (!InTravel(q, envelope))
                    throw new InvalidDataException($"{feature.Id} 刀具超出轴行程，滑台 ({q.X:F3}, {q.Y:F3})");
                if (j == 0) continue;
                if (axis[j - 1] == q) throw new InvalidDataException($"{feature.Id} 补偿后出现零长段");
                length += Distance(board[j - 1], p);
                foreach (var box in recipe.Obstacles)
                    if (Hits(board[j - 1], p, box, envelope))
                        throw new InvalidDataException($"{feature.Id} 第 {j} 段刀具与禁区 {box.Id} 干涉");
            }
            blocks[i] = new(feature.Id, board, axis, length);
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(new { Recipe = recipe, Alignment = alignment, Blocks = blocks });
        return new(recipe, alignment, blocks, Convert.ToHexString(SHA256.HashData(payload)));
    }

    private static XY[] OffsetLine(Feature f, double right)
    {
        var v = Sub(f.To, f.From);
        var offset = Scale(new(v.Y, -v.X), right / Length(v));
        return [Add(f.From, offset), Add(f.To, offset)];
    }

    private static XY[] OffsetArc(Feature f, double right)
    {
        Require(f.Center.HasValue && IsFinite(f.Center.Value), $"{f.Id} 圆弧缺少有效圆心");
        XY center = f.Center.Value;
        var start = Sub(f.From, center);
        var end = Sub(f.To, center);
        double r = Length(start);
        Require(r > 1e-6 && Math.Abs(r - Length(end)) <= 1e-6, $"{f.Id} 圆弧半径无效或两端半径不同");
        double adjusted = r + (f.Clockwise ? -right : right);
        Require(adjusted > 1e-6, $"{f.Id} 半径不足，刀补后圆弧消失");

        double sweep = Math.Atan2(Cross(start, end), Dot(start, end));
        Require(double.IsFinite(sweep) && sweep != 0, $"{f.Id} 圆弧角度无效");
        if (f.Clockwise && sweep > 0) sweep -= Math.Tau;
        if (!f.Clockwise && sweep < 0) sweep += Math.Tau;

        int n = ArcSegments(f.Id, adjusted, sweep);
        var path = new XY[n + 1];
        var radial = Scale(start, adjusted / r);
        path[0] = Add(center, radial);
        for (int i = 1; i < n; i++)
            path[i] = Add(center, Rotate(radial, sweep * i / n));
        path[n] = Add(center, Scale(end, adjusted / Length(end)));
        return path;
    }

    private static int ArcSegments(string id, double radius, double sweep)
    {
        // e = 2R sin²(Δθ/4)。同时限制小圆弧步距，避免一条直线替代整段弧。
        double maxAngle = Math.Min(Math.PI / 18, 4 * Math.Asin(Math.Sqrt(Math.Min(1, MaxSagitta / (2 * radius)))));
        double count = Math.Max(2, Math.Ceiling(Math.Abs(sweep) / maxAngle));
        Require(count <= MaxSegments, $"{id} 圆弧离散段数超限");
        return (int)count;
    }

    private static XY[] ContinuousU(Feature feature)
    {
        var (across, inward, radius, leg) = UShapeGeometry.Resolve(feature);
        int n = ArcSegments(feature.Id, radius, Math.PI);
        n += n % 2; // 最深点必须落在一个实际的插补点上。
        var path = new XY[n + 3];
        path[0] = feature.From;
        path[^1] = feature.To;
        var offset = Scale(inward, leg);
        path[1] = Add(feature.From, offset);
        path[^2] = Add(feature.To, offset);
        var center = Scale(Add(path[1], path[^2]), 0.5);
        // 一条折线中的两个相切点各写一次。沿开口方向从 -r 到 +r，朝底部一侧走半圆。
        for (int i = 1; i < n; i++)
        {
            var (s, c) = Math.SinCos(Math.PI * i / n);
            path[i + 1] = Add(center, Add(Scale(across, -radius * c), Scale(inward, radius * s)));
        }
        return path;
    }
}
