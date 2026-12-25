using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static Recipe WithFeatures(params Feature[] features) => RecipeStore.Demo() with { Features = features };

    private static IEnumerable<(string, Action)> GeometryCases()
    {
        yield return ("G01 预览和执行计划一致，输入突变不回写计划", () =>
        {
            var r = RecipeStore.Demo();
            var a = Registration.Locate(r);
            var preview = Planner.Preview(r);
            var plan = Planner.Compile(r, a);
            Check(plan.Hash.Length == 64 && plan.Hash == preview.Hash);
            Check(plan.Blocks.Length == 8);
            for (int i = 0; i < plan.Blocks.Length; i++)
            {
                var b = plan.Blocks[i];
                Check(b.Id == r.Features[i].Id && b.AxisPath.SequenceEqual(preview.Blocks[i].AxisPath));
                Check(b.BoardPath.SequenceEqual(new[] { r.Features[i].From, r.Features[i].To }));
                Near(10, b.Length);
                for (int j = 0; j < b.BoardPath.Length; j++)
                    NearPoint(b.BoardPath[j], Registration.ToBoard(b.AxisPath[j], a));
            }
            Check(plan.Hash != Planner.Preview(r with { Feed = r.Feed + 1 }).Hash);
            r.Features[0] = r.Features[1];
            a.Measured[0] = default;
            Check(plan.Recipe.Features[0].Id == "T01" && plan.Alignment.Measured[0] == preview.Alignment.Measured[0]);
        });
        yield return ("G02 定位与原始观测必须一致，旧定位和超行程拒绝", () =>
        {
            var r = RecipeStore.Demo();
            var a = Registration.Locate(r);
            Reject<InvalidDataException>(() => Planner.Compile(r, a with { AngleDeg = 0 }));
            Reject<InvalidDataException>(() => Planner.Compile(r, a with { CheckError = 0.5 }));
            Reject<InvalidDataException>(() => Planner.Compile(r, a with { Measured = a.Measured[..2] }));
            var stale = r with { Marks = [r.Marks[0], r.Marks[1], new(18, 109)] };
            Reject<InvalidDataException>(() => Planner.Compile(stale, a));
            // 保持刚体自洽，避免因定位参数不一致而误以为已测到轴限位。
            foreach (var offset in new XY[] { new(200, 20), new(40, 130), new(-53, 0), new(0, -19) })
            {
                var measured = r.Marks.Select(p => new XY(p.X + offset.X, p.Y + offset.Y)).ToArray();
                var shifted = Registration.Fit(r.Marks, measured);
                Reject<InvalidDataException>(() => Planner.Compile(r, shifted));
            }
        });
        yield return ("G03 保留侧取决于行进方向，中心线不重复刀补", () =>
        {
            Feature edge = new("E", new(20, 20), new(40, 20), Side: OffsetSide.KeepLeft);
            var plan = Planner.Preview(WithFeatures(edge,
                edge with { Id = "R", From = edge.To, To = edge.From },
                edge with { Id = "S", To = new(23, 24), Side = OffsetSide.KeepRight },
                new Feature("C", new(20, 19.2), new(40, 19.2))));
            var b = plan.Blocks;
            NearPoint(new(20, 19.2), b[0].BoardPath[0]);
            NearPoint(new(40, 20.8), b[1].BoardPath[0]);
            NearPoint(new(19.36, 20.48), b[2].BoardPath[0]);
            NearPoint(new(22.36, 24.48), b[2].BoardPath[^1]);
            Near(5, b[2].Length);
            NearPoint(b[0].BoardPath[^1], b[3].BoardPath[^1]);
        });
        yield return ("G04 顺逆时针大小弧、内外补偿、弓高和折线总长", () =>
        {
            foreach (bool cw in new[] { false, true })
            foreach (var side in Enum.GetValues<OffsetSide>())
            {
                Feature f = new("A", new(110, 60), new(100, 70), GeometryKind.Arc, side, new(100, 60), cw);
                var plan = Planner.Preview(WithFeatures(f));
                var block = plan.Blocks.Single();
                double r = side == OffsetSide.Center ? 10 : (side == OffsetSide.KeepLeft) == cw ? 9.2 : 10.8;
                var path = block.BoardPath;
                Check(path.Length >= 3 && path.Length == block.AxisPath.Length);
                NearPoint(new(100 + r, 60), path[0]);
                NearPoint(new(100, 60 + r), path[^1]);
                double sweep = 0, length = 0;
                for (int i = 1; i < path.Length; i++)
                {
                    XY p = path[i - 1], q = path[i];
                    Near(r, double.Hypot(q.X - 100, q.Y - 60));
                    NearPoint(q, Registration.ToBoard(block.AxisPath[i], plan.Alignment));
                    double cross = (p.X - 100) * (q.Y - 60) - (p.Y - 60) * (q.X - 100);
                    Check(cw ? cross < 0 : cross > 0);
                    double chord = double.Hypot(p.X - q.X, p.Y - q.Y);
                    double sagitta = r - double.Hypot((p.X + q.X) / 2 - 100, (p.Y + q.Y) / 2 - 60);
                    Check(sagitta <= 0.0025 + 1e-9);
                    sweep += 2 * Math.Asin(chord / (2 * r));
                    length += chord;
                }
                Near((cw ? 3 : 1) * Math.PI / 2, sweep);
                Near(length, block.Length);
            }
        });
        yield return ("G05 禁区细于线段、擦边和圆角近失，错误能定位到图元", () =>
        {
            var r = WithFeatures(new Feature("X1", new(30, 20), new(80, 20)));
            KeepOut box = new("K1", 55, 20.8, 0.1, 1, 1);
            var collision = Reject<InvalidDataException>(() => Planner.Preview(r with { Obstacles = [box] }));
            Check(collision.Message.Contains("X1") && collision.Message.Contains("K1"));
            Planner.Preview(r with { Obstacles = [box with { Y = 20.81 }] });
            Planner.Preview(r with { Obstacles = [box with { X = 80.6, Y = 20.6 }] });
            Reject<InvalidDataException>(() => Planner.Preview(r with { Obstacles = [box with { X = 80.5, Y = 20.5 }] }));
        });
        yield return ("G06 圆弧两端均合法，中间扫过禁区或板边仍拒绝", () =>
        {
            Feature arc = new("A", new(110, 60), new(90, 60), GeometryKind.Arc, Center: new(100, 60));
            var r = WithFeatures(arc) with { Obstacles = [new("K", 99.95, 69.95, 0.1, 0.1, 1)] };
            Reject<InvalidDataException>(() => Planner.Preview(r));
            Planner.Preview(r with { Features = [arc with { Clockwise = true }] });
            var high = arc with { From = new(110, 110), To = new(90, 110), Center = new(100, 110) };
            Reject<InvalidDataException>(() => Planner.Preview(WithFeatures(high)));
        });
        yield return ("G07 重复编号、非法枚举、端点、圆心、半径和补偿退化均拒绝", () =>
        {
            Feature line = new("L", new(10, 10), new(30, 10));
            Feature arc = new("A", new(60, 50), new(50, 60), GeometryKind.Arc, Center: new(50, 50));
            Feature[] invalid =
            [
                line with { From = line.To }, line with { Kind = (GeometryKind)42 },
                line with { Side = (OffsetSide)42 }, line with { To = new(double.NaN, 20) },
                line with { From = new(0.5, 10) }, arc with { Center = null },
                arc with { To = new(50, 61) }, arc with { Center = new(50, double.NaN) },
                arc with { From = new(50.5, 50), To = new(50, 50.5), Side = OffsetSide.KeepRight }
            ];
            foreach (var f in invalid)
                Reject<InvalidDataException>(() => Planner.Preview(WithFeatures(f)));
            Reject<InvalidDataException>(() => Planner.Preview(WithFeatures()));
            Reject<InvalidDataException>(() => Planner.Preview(WithFeatures(line, line)));
        });
    }
}
