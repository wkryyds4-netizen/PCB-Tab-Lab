using Router.Core;
using Edit = Router.Core.ToolpathEditor;

namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Editing04Cases()
    {
        static Recipe Blank() => RecipeStore.Demo() with { Features = [] };
        static Recipe Mixed() => Blank() with
        {
            Features = [
                new("t04", new(110, 24), new(118, 24), Side: OffsetSide.KeepLeft),
                new("A02", new(140, 40), new(130, 50), GeometryKind.Arc, Center: new(130, 40)),
                UShapeGeometry.Create("U03", new(140, 32), new(150, 32), new(147, 20))
            ]
        };
        static string Invalid(Action attempt)
        {
            var ex = Reject<InvalidDataException>(attempt);
            Check(ex.Message.Any(c => c is >= '一' and <= '鿿'), ex.Message);
            return ex.Message;
        }

        return
        [
            ("E401 空白板能直接示教首条直线、弧或 U，新增结果仍执行完整预检", () =>
            {
                var r = Blank();
                var line = Edit.Line(r, new(20, 30), new(30, 30));
                var arc = Edit.Arc(r, new(80, 60), new(90, 70), new(100, 60));
                var u = Edit.U(r, new(25, 60), new(45, 60), new(30, 40));
                Check(r.Features.Length == 0);
                Check(line.Features.Single().Kind == GeometryKind.Line);
                Check(arc.Features.Single().Kind == GeometryKind.Arc);
                Check(u.Features.Single().Kind == GeometryKind.UShape);
                foreach (var result in new[] { line, arc, u })
                    Check(Planner.Preview(result).Blocks.Length == 1);
                Invalid(() => Edit.Line(r with { Feed = 0 }, new(20, 30), new(30, 30)));
                Invalid(() => Edit.Line(r, new(0.5, 40), new(20, 40)));
                Invalid(() => Edit.Arc(r, new(70, 115), new(80, 125), new(90, 115)));
                Invalid(() => Edit.U(r, new(20, 40), new(40, 40), new(30, 30)));
            }),
            ("E402 三点弧由途经点选定长短弧和顺逆向，越过象限仍通过指定点", () =>
            {
                XY a = new(110, 60), b = new(100, 70);
                foreach (var (via, major) in new[] { (new XY(106, 68), false), (new XY(90, 60), true) })
                foreach (bool reverse in new[] { false, true })
                {
                    var r = Edit.Arc(Blank(), reverse ? b : a, via, reverse ? a : b);
                    var f = r.Features.Single();
                    NearPoint(new(100, 60), f.Center!.Value);
                    Check(f.Clockwise == (major != reverse));
                    var block = Planner.Preview(r).Blocks.Single();
                    Near((major ? 15 : 5) * Math.PI, block.Length, 0.01);
                    // 途经点可落在两离散顶点之间，测点到线段的最小距离。
                    double nearest = double.PositiveInfinity;
                    for (int i = 1; i < block.BoardPath.Length; i++)
                    {
                        var p = block.BoardPath[i - 1];
                        var q = block.BoardPath[i];
                        double dx = q.X - p.X, dy = q.Y - p.Y;
                        double t = Math.Clamp(((via.X - p.X) * dx + (via.Y - p.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                        nearest = Math.Min(nearest, double.Hypot(p.X + t * dx - via.X, p.Y + t * dy - via.Y));
                    }
                    Check(nearest <= 0.0025 + 1e-9);
                }
            }),
            ("E403 弧三点共线、近共线、重合、非有限数及整圆拒绝", () =>
            {
                XY a = new(40, 40), b = new(60, 40);
                foreach (var p in new XY[] { a, b, new(50, 40), new(50, 40.00000001), new(double.NaN, 20) })
                    Invalid(() => Edit.Arc(Blank(), a, p, b));
                Invalid(() => Edit.Arc(Blank(), a, new(50, 60), a));
            }),
            ("E404 改端点保留编号、保留侧、圆心及 U 底参考，几何失效即拒绝", () =>
            {
                var r = Mixed();
                var l = Edit.Endpoints(r, 0, new(50, 60), new(60, 60));
                Check(l.Features[0] == (r.Features[0] with { From = new(50, 60), To = new(60, 60) }));
                var arc = Edit.Endpoints(r, 1, new(120, 40), new(130, 30));
                Check(arc.Features[1].Center == r.Features[1].Center && !arc.Features[1].Clockwise);
                var u = Edit.Endpoints(r, 2, new(139, 32), new(151, 32));
                Check(u.Features[2].Center == r.Features[2].Center);
                var path = Planner.Preview(u).Blocks[2].BoardPath;
                NearPoint(new(145, 20), path[path.Length / 2]);
                Invalid(() => Edit.Endpoints(r, 1, new(120, 40), new(130, 29)));
                Invalid(() => Edit.Endpoints(r, 2, new(130, 32), new(160, 32)));
                Invalid(() => Edit.Endpoints(r, 0, new(10, 20), new(10, 20)));
                Check(r.Features.SequenceEqual(Mixed().Features));
            }),
            ("E405 双端修剪按斜线实际毫米数，反向线同义，拒绝缩穿、非直线和非法数", () =>
            {
                var r = Edit.Line(Blank(), new(50, 40), new(56, 48));
                var extended = Edit.Trim(r, 0, 5, -2.5);
                NearPoint(new(47, 36), extended.Features[0].From);
                NearPoint(new(54.5, 46), extended.Features[0].To);
                Near(12.5, Planner.Preview(extended).Blocks.Single().Length);
                var reversed = Edit.Endpoints(r, 0, new(56, 48), new(50, 40));
                var trimmed = Edit.Trim(reversed, 0, -2.5, 5);
                NearPoint(extended.Features[0].To, trimmed.Features[0].From);
                NearPoint(extended.Features[0].From, trimmed.Features[0].To);
                Invalid(() => Edit.Trim(r, 0, -4, -6));
                Invalid(() => Edit.Trim(r, 0, -11, 0));
                Invalid(() => Edit.Trim(r, 0, double.PositiveInfinity, 0));
                Invalid(() => Edit.Trim(Mixed(), 1, 2, 0));
                Invalid(() => Edit.Trim(Mixed(), 2, 0, 2));
            }),
            ("E406 成组平移同步移动圆心和 U 底点，不动标记、标定、装夹及未选段", () =>
            {
                var r = Registration.ForPanel(Mixed(), 4) with
                {
                    Calibration = MachineCalibration.Default, Obstacles = [new("K", 5, 5, 4, 4, 1)]
                };
                var alignment = Registration.Locate(r);
                var moved = Edit.Move(r, [2, 1], -10, 20);
                Check(moved.Features[0] == r.Features[0]);
                NearPoint(new(120, 60), moved.Features[1].Center!.Value);
                NearPoint(new(137, 40), moved.Features[2].Center!.Value);
                NearPoint(new(130, 52), moved.Features[2].From);
                NearPoint(new(140, 52), moved.Features[2].To);
                Check(moved.PanelIndex == 4 && moved.Calibration == r.Calibration);
                Check(moved.Marks.SequenceEqual(r.Marks) && moved.Obstacles.SequenceEqual(r.Obstacles));
                Check(Planner.Compile(moved, alignment).Hash == Planner.Preview(moved).Hash);
                moved.Features[0] = moved.Features[1];
                moved.Marks[0] = default;
                moved.Obstacles[0] = new("K2", 10, 10, 5, 5, 4);
                Check(r.Features.SequenceEqual(Mixed().Features) && r.Marks[0] == new XY(10, 10) && r.Obstacles[0].Id == "K");
            }),
            ("E407 改侧只更新名义属性，编译后刀心偏移一次，U 混选失败不部分更新", () =>
            {
                var r = Mixed();
                var changed = Edit.Side(r, [0, 1], OffsetSide.KeepRight);
                Check(changed.Features[0] == (r.Features[0] with { Side = OffsetSide.KeepRight }));
                var blocks = Planner.Preview(changed).Blocks;
                NearPoint(new(110, 24.8), blocks[0].BoardPath[0]);
                NearPoint(new(139.2, 40), blocks[1].BoardPath[0]);
                Invalid(() => Edit.Side(r, [0, 2], OffsetSide.KeepRight));
                Invalid(() => Edit.Side(r, [0], (OffsetSide)9));
                Check(r.Features[0].Side == OffsetSide.KeepLeft);
            }),
            ("E408 有符号多选阵列含原件，行优先、源顺序和编号唯一", () =>
            {
                var r = Mixed();
                int[] selected = [2, 0];
                var result = Edit.ArrayCopy(r, selected, 2, 3, -40, 50);
                var fs = result.Features;
                Check(fs.Length == 13 && fs.Take(3).SequenceEqual(r.Features));
                Check(fs.Select(f => f.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fs.Length);
                Check(selected.SequenceEqual(new[] { 2, 0 }));
                NearPoint(new(70, 24), fs[3].From);
                NearPoint(new(107, 20), fs[4].Center!.Value);
                NearPoint(new(110, 74), fs[7].From);
                NearPoint(new(67, 70), fs[12].Center!.Value);
                Check(fs[11].Side == OffsetSide.KeepLeft && fs[12].Kind == GeometryKind.UShape);
                var arc = Edit.ArrayCopy(r, [1], 2, 1, 0, -20).Features[^1];
                NearPoint(new(130, 20), arc.Center!.Value);
                Check(arc.Clockwise == r.Features[1].Clockwise);
            }),
            ("E409 阵列校验步距与整数溢出，2048 条含原件，超过总量即拒绝", () =>
            {
                var r = Edit.Line(Blank(), new(2, 2), new(3, 2));
                Invalid(() => Edit.ArrayCopy(r, [0], 0, 1, 2, 3));
                Invalid(() => Edit.ArrayCopy(r, [0], 1, 2, 0, 0));
                Invalid(() => Edit.ArrayCopy(r, [0], 2, 1, 0, 0));
                Invalid(() => Edit.ArrayCopy(r, [0], 2, 1, 0, double.NaN));
                Invalid(() => Edit.ArrayCopy(Mixed(), [0, 1, 2], int.MaxValue, int.MaxValue, 1, 1));
                Check(Invalid(() => Edit.ArrayCopy(r, [0], 33, 64, 2.5, 3)).Contains("2048"));
                var full = Edit.ArrayCopy(r, [0], 32, 64, 2.5, 3);
                Check(full.Features.Length == 2048);
                NearPoint(new(160.5, 95), full.Features[^1].To);
                Invalid(() => Edit.Line(full, new(20, 110), new(25, 110)));
            }),
            ("E410 拒绝反向重切、相同补偿轨迹、等效 U 与重复弧，允许互补弧", () =>
            {
                var line = Edit.Line(Blank(), new(40, 40), new(50, 40));
                Invalid(() => Edit.Line(line, new(50, 40), new(40, 40)));
                var parallel = Edit.Line(line, new(40, 40.8), new(50, 40.8));
                Invalid(() => Edit.Side(parallel, [1], OffsetSide.KeepLeft));
                Invalid(() => Edit.U(Mixed(), new(150, 32), new(140, 32), new(141, 20)));
                XY a = new(110, 60), b = new(100, 70);
                var first = Edit.Arc(Blank(), a, new(106, 68), b);
                Invalid(() => Edit.Arc(first, b, new(108, 66), a));
                Check(Edit.Arc(first, a, new(90, 60), b).Features.Length == 2);
            }),
            ("E411 末格禁区、越界及阵列重叠均整批拒绝，原计划摘要不变", () =>
            {
                var r = Edit.Line(Blank(), new(10, 10), new(20, 10)) with
                    { Obstacles = [new("K9", 95, 90.8, 1, 1, 5)] };
                var hash = Planner.Preview(r).Hash;
                Check(Invalid(() => Edit.ArrayCopy(r, [0], 3, 3, 40, 40)).Contains("K9"));
                Invalid(() => Edit.ArrayCopy(r, [0], 1, 3, 90, 0));
                var adjacent = Edit.Line(r, new(40, 10), new(50, 10));
                Invalid(() => Edit.ArrayCopy(adjacent, [0], 1, 2, 30, 0));
                Invalid(() => Edit.ArrayCopy(adjacent, [0, 1], 1, 3, 30, 0));
                Check(r.Features.Length == 1 && Planner.Preview(r).Hash == hash);
            }),
            ("E412 保留和删除不改原先加工顺序，拒绝空选、重复、越界及删除全部", () =>
            {
                var r = Mixed();
                var kept = Edit.Keep(r, [2, 0]);
                var deleted = Edit.Delete(r, [1]);
                Check(kept.Features.SequenceEqual(new[] { r.Features[0], r.Features[2] }));
                Check(kept.Features.SequenceEqual(deleted.Features));
                Invalid(() => Edit.Keep(r, []));
                Invalid(() => Edit.Delete(r, [0, 1, 2]));
                Invalid(() => Edit.Move(r, [1, 1], 1, 1));
                Invalid(() => Edit.Move(r, [-1], 1, 1));
                Invalid(() => Edit.Side(r, [0, 3], OffsetSide.Center));
                Invalid(() => Edit.Trim(r, 3, 0, 0));
                Invalid(() => Edit.Move(r, [0], double.NaN, 1));
            }),
            ("E413 固定首块，按补偿后端点排序，方向及几何完整保留", () =>
            {
                var r = Blank() with { Features = [
                    new("A", new(20, 30), new(30, 30), Side: OffsetSide.KeepLeft),
                    new("B", new(31, 30), new(40, 30)),
                    new("C", new(31, 28.4), new(38, 28.4), Side: OffsetSide.KeepRight)] };
                // 名义出口离 B 更近，但 A 和 C 的刀心均位于 y=29.2。
                var sorted = Edit.Sort(r);
                Check(sorted.Features.SequenceEqual(new[] { r.Features[0], r.Features[2], r.Features[1] }));
                var before = new PathPlayback(Planner.Preview(r));
                var after = new PathPlayback(Planner.Preview(sorted));
                Check(after.TransferLength < before.TransferLength);
                Near(before.CutLength, after.CutLength);
            }),
            ("E414 排序等距按原序，局部最近导致总空移增加时回退", () =>
            {
                var tied = Blank() with { Features = [
                    new("A", new(20, 30), new(30, 30)), new("F", new(160, 90), new(165, 90)),
                    new("B", new(30, 40), new(31, 40)), new("C", new(30, 20), new(31, 20))] };
                var sorted = Edit.Sort(tied);
                Check(string.Join("", sorted.Features.Select(f => f.Id)) == "ABCF");
                Check(Edit.Sort(sorted).Features.SequenceEqual(sorted.Features));
                var trap = Blank() with { Features = [
                    new("A", new(10, 20), new(20, 20)), new("B", new(30, 20), new(21, 20)),
                    new("C", new(21, 20), new(194, 80))] };
                var unchanged = Edit.Sort(trap);
                Check(unchanged.Features.SequenceEqual(trap.Features) && !ReferenceEquals(unchanged.Features, trap.Features));
            }),
            ("E415 步距不足重切直段及 U 形腿时拒绝，首尾连接和单点相交允许", () =>
            {
                var line = Edit.Line(Blank(), new(20, 20), new(30, 20));
                Invalid(() => Edit.ArrayCopy(line, [0], 1, 2, 9.9, 0));
                var adjacent = Edit.ArrayCopy(line, [0], 1, 2, 10, 0);
                Check(Edit.Line(adjacent, new(25, 10), new(25, 30)).Features.Length == 3);
                var diagonal = Edit.Line(Blank(), new(10, 10), new(25, 30));
                Invalid(() => Edit.Line(diagonal, new(28, 34), new(22, 26)));
                Invalid(() => Edit.Line(Mixed(), new(140, 26), new(140, 30)));
            }),
            ("E416 同圆局部重切跨过角度分界也拒绝，U 底半圆与独立弧同样核对", () =>
            {
                var left = Edit.Arc(Blank(), new(94, 68), new(90, 60), new(94, 52));
                Invalid(() => Edit.Arc(left, new(92, 54), new(90, 60), new(92, 66)));
                Check(Edit.Arc(left, new(94, 52), new(100, 50), new(106, 52)).Features.Length == 2);
                Invalid(() => Edit.Arc(Mixed(), new(140, 25), new(145, 20), new(150, 25)));
                Check(Edit.Arc(Mixed(), new(140, 25), new(145, 30), new(150, 25)).Features.Length == 4);
            })
        ];
    }
}
