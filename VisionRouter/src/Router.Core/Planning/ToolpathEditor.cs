using static Router.Core.Geometry2D;

namespace Router.Core;

/// <summary>在板坐标中编辑名义图元。所有操作返回独立且已整板预检的草稿。</summary>
public static class ToolpathEditor
{
    private const int MaxFeatures = 2048;
    private const double Tolerance = 1e-6; // 与图元最短长度一致，单位 mm。

    public static Recipe Line(Recipe r, XY a, XY b) =>
        Append(r, GeometryKind.Line, id => new Feature(id, a, b));

    /// <summary>按起点、途经点、终点的顺序确定圆及走向，支持优弧和劣弧。</summary>
    public static Recipe Arc(Recipe r, XY a, XY via, XY b)
    {
        Require(IsFinite(a) && IsFinite(via) && IsFinite(b), "圆弧三点必须是有限坐标");
        var u = Sub(via, a);
        var v = Sub(b, a);
        double first = Length(u), chord = Length(v), last = Distance(via, b);
        Require(Math.Min(first, Math.Min(chord, last)) > Tolerance, "圆弧三点不能重合或过近");

        // 平移到起点求外心，避免直接相减三个绝对坐标的平方。叉积符号决定经过 via 的方向。
        double cross = Cross(u, v);
        double longest = Math.Max(first, Math.Max(chord, last));
        Require(double.IsFinite(cross) && Math.Abs(cross) > Tolerance * longest,
            "圆弧三点共线或过于接近直线，请重新选择途经点");
        double uu = Dot(u, u), vv = Dot(v, v);
        var center = Add(a, new((uu * v.Y - vv * u.Y) / (2 * cross),
                                (vv * u.X - uu * v.X) / (2 * cross)));
        Require(IsFinite(center), "无法计算有效圆心，请重新选择圆弧三点");
        return Append(r, GeometryKind.Arc, id =>
            new Feature(id, a, b, GeometryKind.Arc, Center: center, Clockwise: cross < 0));
    }

    public static Recipe U(Recipe r, XY a, XY b, XY bottom) =>
        Append(r, GeometryKind.UShape, id => UShapeGeometry.Create(id, a, b, bottom));

    /// <summary>弧保留原圆心及旋向，U 形保留第三个示教点，约束由同一编译器复核。</summary>
    public static Recipe Endpoints(Recipe r, int index, XY a, XY b)
    {
        var copy = Draft(r);
        var f = At(copy, index);
        copy.Features[index] = f with { From = a, To = b };
        return Confirm(copy);
    }

    /// <summary>沿原直线的单位方向修剪。两端正量均表示向外延长，负量向内缩短。</summary>
    public static Recipe Trim(Recipe r, int index, double start, double end)
    {
        var copy = Draft(r);
        var f = At(copy, index);
        Require(f.Kind == GeometryKind.Line, $"{f.Id} 仅直线支持延长和缩短");
        Require(double.IsFinite(start) && double.IsFinite(end), "两端修剪量必须是有限数值");
        var delta = Sub(f.To, f.From);
        double length = Length(delta);
        Require(length > Tolerance && double.IsFinite(length), $"{f.Id} 原直线长度无效");
        Require(length + start + end > Tolerance, $"{f.Id} 修剪后两端重合或交叉，请减小缩短量");
        var direction = Scale(delta, 1 / length);
        copy.Features[index] = f with
        {
            From = Sub(f.From, Scale(direction, start)),
            To = Add(f.To, Scale(direction, end))
        };
        return Confirm(copy);
    }

    public static Recipe Move(Recipe r, int[] indices, double dx, double dy)
    {
        XY delta = new(dx, dy);
        Require(IsFinite(delta), "平移量必须是有限数值");
        var copy = Draft(r);
        foreach (int i in Selection(copy, indices))
            copy.Features[i] = Translate(copy.Features[i], delta);
        return Confirm(copy);
    }

    public static Recipe Side(Recipe r, int[] indices, OffsetSide side)
    {
        Require(Enum.IsDefined(side), "请选择有效的保留侧");
        var copy = Draft(r);
        foreach (int i in Selection(copy, indices))
            copy.Features[i] = copy.Features[i] with { Side = side };
        return Confirm(copy);
    }

    /// <summary>行列数包含原件。按行、列、源加工顺序追加，其余图元留在原位。</summary>
    public static Recipe ArrayCopy(Recipe r, int[] indices, int rows, int columns, double pitchX, double pitchY)
    {
        var copy = Draft(r);
        var selected = Selection(copy, indices);
        Require(rows >= 1 && columns >= 1, "阵列行列数必须为正整数，包含原件");
        Require(double.IsFinite(pitchX) && double.IsFinite(pitchY), "阵列步距必须是有限数值");
        Require(columns == 1 || Math.Abs(pitchX) > Tolerance, "多列阵列的 X 步距过小，会形成重复刀路");
        Require(rows == 1 || Math.Abs(pitchY) > Tolerance, "多行阵列的 Y 步距过小，会形成重复刀路");

        // 两个 int 的乘积可放入 long。先用除法校验剩余容量，再分配数组，避免再乘选集长度时溢出。
        int original = copy.Features.Length;
        long cells = (long)rows * columns;
        Require(cells - 1 <= (MaxFeatures - original) / selected.Length,
            $"阵列后图元总数超过 {MaxFeatures}，请减少行列数或所选图元");
        var result = new Feature[original + ((int)cells - 1) * selected.Length];
        copy.Features.CopyTo(result, 0);
        var ids = new FeatureIds(copy);
        int next = original;
        for (int row = 0; row < rows; row++)
        for (int column = 0; column < columns; column++)
        {
            if (row == 0 && column == 0) continue;
            XY shift = new(column * pitchX, row * pitchY);
            Require(IsFinite(shift), "阵列偏移过大，请减小步距");
            foreach (int i in selected)
            {
                var source = copy.Features[i];
                result[next++] = Translate(source, shift) with { Id = ids.Next(source.Kind) };
            }
        }
        return Confirm(copy with { Features = result });
    }

    /// <summary>固定首块，按补偿后的刀心出口到下一入口的距离选邻近块。绝不反转图元。</summary>
    public static Recipe Sort(Recipe r)
    {
        var copy = Draft(r);
        var blocks = Preflight(copy).Blocks;
        int n = blocks.Length;
        if (n < 3) return copy;

        var used = new bool[n];
        var order = new Feature[n];
        used[0] = true;
        order[0] = copy.Features[0];
        int current = 0;
        double original = 0, candidate = 0;
        for (int pos = 1; pos < n; pos++)
        {
            original += Distance(blocks[pos - 1].BoardPath[^1], blocks[pos].BoardPath[0]);
            var exit = blocks[current].BoardPath[^1];
            int best = -1;
            double closest = double.PositiveInfinity;
            for (int j = 1; j < n; j++)
            {
                if (used[j]) continue;
                double gap = Distance(exit, blocks[j].BoardPath[0]);
                // 按原加工顺序遍历，等距时保留先出现者。
                if (gap < closest - 1e-10) (best, closest) = (j, gap);
            }
            current = best;
            used[current] = true;
            order[pos] = copy.Features[current];
            candidate += closest;
        }
        // 局部最近不保证全程更短。总空移未减少则原顺序更合适。
        return candidate < original - 1e-10 ? Confirm(copy with { Features = order }) : copy;
    }

    public static Recipe Keep(Recipe r, int[] indices) => Filter(r, indices, true);
    public static Recipe Delete(Recipe r, int[] indices) => Filter(r, indices, false);

    private static Recipe Filter(Recipe r, int[] indices, bool keep)
    {
        var copy = Draft(r);
        var selected = Selection(copy, indices).ToHashSet();
        var remaining = copy.Features.Where((_, i) => selected.Contains(i) == keep).ToArray();
        Require(remaining.Length > 0, "删除后没有可加工图元，请至少保留一条刀路");
        return Confirm(copy with { Features = remaining });
    }

    private static Recipe Append(Recipe r, GeometryKind kind, Func<string, Feature> create)
    {
        var copy = Draft(r);
        Require(copy.Features.Length < MaxFeatures, $"图元已达 {MaxFeatures} 条上限");
        var feature = create(new FeatureIds(copy).Next(kind));
        return Confirm(copy with { Features = [.. copy.Features, feature] });
    }

    private sealed class FeatureIds
    {
        private readonly HashSet<string> _used;
        private int _number;

        public FeatureIds(Recipe r)
        {
            _used = new(r.Features.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
            _number = r.Features.Length;
        }

        public string Next(GeometryKind kind)
        {
            string prefix = kind switch { GeometryKind.Arc => "A", GeometryKind.UShape => "U", _ => "T" };
            string id;
            do { id = FormattableString.Invariant($"{prefix}{++_number:00}"); } while (!_used.Add(id));
            return id;
        }
    }

    private static Feature Translate(Feature f, XY delta) => f with
    {
        From = Add(f.From, delta), To = Add(f.To, delta),
        Center = f.Center is XY center ? Add(center, delta) : null
    };

    private static Recipe Draft(Recipe r)
    {
        // 新建板可从零条开始，完整预检放在编辑之后。
        var copy = RecipeStore.Clone(r);
        Require(copy.Features.Length <= MaxFeatures, $"图元数量超过 {MaxFeatures}");
        Require(copy.Features.All(f => f != null), "图元列表中存在空项");
        return copy;
    }

    private static Feature At(Recipe copy, int index)
    {
        Require(index >= 0 && index < copy.Features.Length, "选择的刀路索引越界，请重新选择");
        return copy.Features[index];
    }

    private static int[] Selection(Recipe copy, int[] indices)
    {
        Require(indices is { Length: > 0 }, "请先选择至少一条刀路");
        var selected = new SortedSet<int>();
        foreach (int i in indices)
        {
            var f = At(copy, i);
            if (!selected.Add(i)) throw new InvalidDataException($"重复选择了图元 {f.Id}");
        }
        return [.. selected];
    }

    private static Recipe Confirm(Recipe copy) => Preflight(copy).Recipe;

    public static RunPlan Preflight(Recipe copy) => CheckPlan(Planner.Preview(copy));

    internal static RunPlan CheckPlan(RunPlan plan)
    {
        var copy = plan.Recipe;
        // 只比较真实直段和圆弧，不能把弧离散后的短弦当作直线图元。
        var lines = new List<(int Index, XY A, XY B)>();
        var arcs = new List<ArcSpan>();
        for (int i = 0; i < plan.Blocks.Length; i++)
        {
            var f = copy.Features[i];
            var p = plan.Blocks[i].BoardPath;
            if (f.Kind == GeometryKind.Line)
            {
                AddLine(i, p[0], p[^1]);
                continue;
            }
            ArcSpan arc;
            if (f.Kind == GeometryKind.UShape)
            {
                AddLine(i, p[0], p[1]);
                AddLine(i, p[^2], p[^1]);
                var center = Scale(Add(p[1], p[^2]), 0.5);
                bool cw = Cross(Sub(p[1], center), Sub(p[p.Length / 2], center)) < 0;
                arc = ArcSpan.Create(i, center, p[1], p[^2], cw, Distance(p[1], center));
            }
            else
            {
                var center = f.Center!.Value;
                arc = ArcSpan.Create(i, center, p[0], p[^1], f.Clockwise, Distance(f.From, center));
            }
            foreach (var other in arcs)
                if (arc.Overlaps(other)) throw Conflict(other.Index, i);
            arcs.Add(arc);
        }
        return plan;

        void AddLine(int i, XY a, XY b)
        {
            var f = copy.Features[i];
            foreach (var (j, c, d) in lines)
            {
                if (i == j) continue;
                var g = copy.Features[j];
                if (Overlap(a, b, c, d) ||
                    (f.Kind == GeometryKind.Line && g.Kind == GeometryKind.Line &&
                     (f.Side != OffsetSide.Center || g.Side != OffsetSide.Center) &&
                     Overlap(f.From, f.To, g.From, g.To)))
                    throw Conflict(j, i);
            }
            lines.Add((i, a, b));
        }

        InvalidDataException Conflict(int a, int b) => new(
            $"{copy.Features[a].Id} 与 {copy.Features[b].Id} 刀路重复，请检查图元位置、保留侧或阵列步距");
    }

    // 共线且投影区间有正长度重叠才算重切。允许共端点、相切或正常交叉。
    private static bool Overlap(XY a, XY b, XY c, XY d)
    {
        if (Math.Max(a.X, b.X) + Tolerance < Math.Min(c.X, d.X) ||
            Math.Max(c.X, d.X) + Tolerance < Math.Min(a.X, b.X) ||
            Math.Max(a.Y, b.Y) + Tolerance < Math.Min(c.Y, d.Y) ||
            Math.Max(c.Y, d.Y) + Tolerance < Math.Min(a.Y, b.Y)) return false;
        if (Distance(c, d) > Distance(a, b)) (a, b, c, d) = (c, d, a, b);
        double length = Distance(a, b);
        var unit = Scale(Sub(b, a), 1 / length);
        var u = Sub(c, a);
        var v = Sub(d, a);
        if (Math.Abs(Cross(unit, u)) > Tolerance || Math.Abs(Cross(unit, v)) > Tolerance) return false;
        double x = Dot(unit, u), y = Dot(unit, v);
        return Math.Min(length, Math.Max(x, y)) - Math.Max(0, Math.Min(x, y)) > Tolerance;
    }

    // 统一成逆时针角区间，用两个相邻周期比较跨过 ±π 的弧，保留互补弧。
    private readonly record struct ArcSpan(int Index, XY Center, double Radius, double Nominal, double Start, double Sweep)
    {
        public static ArcSpan Create(int index, XY center, XY a, XY b, bool clockwise, double nominal)
        {
            if (clockwise) (a, b) = (b, a);
            var u = Sub(a, center);
            var v = Sub(b, center);
            double sweep = Math.Atan2(Cross(u, v), Dot(u, v));
            if (sweep < 0) sweep += Math.Tau;
            return new(index, center, Length(u), nominal, Math.Atan2(u.Y, u.X), sweep);
        }

        public bool Overlaps(ArcSpan other)
        {
            if (Distance(Center, other.Center) > Tolerance) return false;
            double radius = Math.Abs(Radius - other.Radius) <= Tolerance ? Radius :
                Math.Abs(Nominal - other.Nominal) <= Tolerance ? Nominal : 0;
            if (radius == 0) return false;
            double gap = other.Start - Start;
            if (gap < 0) gap += Math.Tau;
            double common = Math.Max(Math.Min(Sweep - gap, other.Sweep),
                                     Math.Min(other.Sweep - (Math.Tau - gap), Sweep));
            return common * radius > Tolerance;
        }
    }
}
