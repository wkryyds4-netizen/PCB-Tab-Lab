using System.Text.Json.Nodes;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static IEnumerable<(string, Action)> UShapeCases()
    {
        static Feature Example() => UShapeGeometry.Create("U01", new(30, 95), new(70, 95), new(57, 40));
        static Recipe Groove() => WithFeatures(Example()) with
        {
            Tool = ToolProfile.UGroove, ToolDiameter = 2, CutZ = -0.4
        };

        yield return ("U01 三点生成一个连续块，保留两切点和底部投影，半圆弓高受限", () =>
        {
            var u = Example();
            Check(u is { Kind: GeometryKind.UShape, Side: OffsetSide.Center, Clockwise: false });
            Check(u.Center == new XY(57, 40));
            var plan = Planner.Preview(Groove());
            var block = plan.Blocks.Single();
            var path = block.BoardPath;
            Check(block.Id == u.Id && path.Length == block.AxisPath.Length);
            NearPoint(u.From, path[0]);
            NearPoint(new(30, 60), path[1]);
            NearPoint(new(50, 40), path[path.Length / 2]);
            NearPoint(new(70, 60), path[^2]);
            NearPoint(u.To, path[^1]);
            double length = 0;
            for (int i = 1; i < path.Length; i++)
            {
                var a = path[i - 1];
                var b = path[i];
                var chord = double.Hypot(b.X - a.X, b.Y - a.Y);
                Check(chord > 0);
                length += chord;
                NearPoint(b, Registration.ToBoard(block.AxisPath[i], plan.Alignment));
                if (i == 1 || i == path.Length - 1) continue;
                Near(20, double.Hypot(b.X - 50, b.Y - 60));
                Check(b.Y <= 60 && b.X > a.X);
                Check(20 - double.Hypot((a.X + b.X) / 2 - 50, (a.Y + b.Y) / 2 - 60) <= 0.0025 + 1e-9);
            }
            Near(length, block.Length);
            Near(70 + Math.PI * 20, length, 0.003);
        });

        yield return ("U02 斜开口沿线偏点、换侧和逆向走刀", () =>
        {
            XY a = new(60, 40), b = new(84, 72);
            XY[] Path(XY from, XY to, XY bottom) =>
                Planner.Preview(WithFeatures(UShapeGeometry.Create("U", from, to, bottom))).Blocks.Single().BoardPath;
            var original = Path(a, b, new(40, 80));
            var shifted = Path(a, b, new(46, 88));
            var reverse = Path(b, a, new(46, 88));
            Check(original.Length == shifted.Length && reverse.Length == shifted.Length);
            for (int i = 0; i < original.Length; i++)
            {
                NearPoint(original[i], shifted[i]);
                NearPoint(original[i], reverse[^(i + 1)]);
            }
            NearPoint(new(44, 52), shifted[1]);
            NearPoint(new(40, 80), shifted[shifted.Length / 2]);
            NearPoint(new(68, 84), shifted[^2]);
            var other = Path(a, b, new(104, 32));
            NearPoint(new(76, 28), other[1]);
            NearPoint(new(104, 32), other[other.Length / 2]);
            NearPoint(new(100, 60), other[^2]);
        });

        yield return ("U03 切点前后和最深点持续处于切削深度，结束后才退刀", () =>
        {
            var r = Groove();
            var plan = Planner.Compile(r, Registration.Locate(r));
            var player = new PathPlayback(plan);
            Near(0, player.TransferLength);
            var start = player.CutStart(0);
            var end = start + player.CutDuration(0);
            Near(player.CutLength / r.Feed, end - start);
            Check(player.At(start - 1e-6).Stage == MotionStage.Plunging);
            Check(player.At(end).Stage == MotionStage.Retracting);
            foreach (double s in new[] { 0, 34.999, 35, 35.001, player.CutLength / 2,
                         player.CutLength - 35.001, player.CutLength - 35, player.CutLength - 34.999, player.CutLength - 0.001 })
            {
                var sample = player.At(start + s / r.Feed);
                Check(sample is { Index: 0, Stage: MotionStage.Cutting });
                Near(r.CutZ, sample.Position.Z);
                Near(s / player.CutLength, sample.CutProgress);
                if (s == player.CutLength / 2)
                    NearPoint(new(50, 40), Registration.ToBoard(new(sample.Position.X, sample.Position.Y), plan.Alignment));
            }
        });

        yield return ("U04 开口退化、深度不足、非法参考点和重复刀补均拒绝", () =>
        {
            var u = Example();
            Reject<InvalidDataException>(() => UShapeGeometry.Create(" ", u.From, u.To, u.Center!.Value));
            Reject<InvalidDataException>(() => UShapeGeometry.Create("U", u.From, u.From, u.Center!.Value));
            Reject<InvalidDataException>(() => UShapeGeometry.Create("U", new(double.NaN, 9), u.To, new(57, 40)));
            // AB = (1,5)，第三点在中点沿法向移动半个开口宽度，H 与 r 精确相等。
            Reject<InvalidDataException>(() => UShapeGeometry.Create("U", new(90, 40), new(91, 45), new(88, 43)));
            foreach (var p in new XY[] { new(50, 95), new(50, 76), new(50, 75), new(50, 115), new(50, double.PositiveInfinity) })
                Reject<InvalidDataException>(() => UShapeGeometry.Create("U", u.From, u.To, p));
            foreach (var bad in new[] { u with { Center = null }, u with { Clockwise = true },
                         u with { Side = OffsetSide.KeepLeft }, u with { Side = OffsetSide.KeepRight },
                         u with { Center = new XY(50, 75) }, u with { Center = new XY(50, double.NaN) } })
                Reject<InvalidDataException>(() => Planner.Preview(WithFeatures(bad)));
        });

        yield return ("U05 即使浅切也按全刀径检查两腿、底部和板边，开口不封闭", () =>
        {
            var r = Groove() with { CutZ = -0.01 };
            Check(UShapeGeometry.SurfaceWidth(r) < 0.3);
            foreach (var p in new XY[] { new(31, 80), new(68.9, 80), new(49.95, 38.9) })
            {
                var error = Reject<InvalidDataException>(() =>
                    Planner.Preview(r with { Obstacles = [new("K", p.X, p.Y, 0.1, 0.1, 1)] }));
                Check(error.Message.Contains("U01") && error.Message.Contains("K"));
            }
            Planner.Preview(r with { Obstacles = [new("K", 49, 94, 2, 2, 1)] });
            var low = Example() with { Center = new XY(50, 0.9) };
            var edge = r with { Features = [low] };
            Planner.Preview(edge with { ToolDiameter = 1.6 });
            Reject<InvalidDataException>(() => Planner.Preview(edge));
            var shifted = Registration.Fit(r.Marks, r.Marks.Select(p => new XY(p.X + 40, p.Y - 38)).ToArray());
            Reject<InvalidDataException>(() => Planner.Compile(r, shifted));
        });

        yield return ("U06 平底刀、半圆刃浅切、等半径与深切，非法刀具参数拒绝", () =>
        {
            var r = Groove();
            Near(1.6, UShapeGeometry.SurfaceWidth(r));
            Near(2, UShapeGeometry.SurfaceWidth(r with { Tool = ToolProfile.Flat }));
            Near(2, UShapeGeometry.SurfaceWidth(r with { CutZ = -1 }));
            Near(2, UShapeGeometry.SurfaceWidth(r with { CutZ = -2 }));
            foreach (var bad in new[] { r with { Tool = (ToolProfile)7 }, r with { ToolDiameter = 0 },
                         r with { ToolDiameter = double.NaN }, r with { CutZ = double.NegativeInfinity }, r with { CutZ = 0 } })
            {
                Reject<InvalidDataException>(() => UShapeGeometry.SurfaceWidth(bad));
                Reject<InvalidDataException>(() => Planner.Preview(bad));
            }
        });

        yield return ("U07 同一份直线、圆弧与 U 形混合刀路只换刀型，几何不变、哈希改变", () =>
        {
            var r = Groove() with
            {
                Features = [new("L", new(90, 10), new(110, 10)), Example(),
                    new("A", new(110, 60), new(100, 70), GeometryKind.Arc, Center: new(100, 60))]
            };
            var groove = Planner.Preview(r);
            var flat = Planner.Preview(r with { Tool = ToolProfile.Flat });
            Check(groove.Hash != flat.Hash && groove.Hash == Planner.Compile(r, Registration.Locate(r)).Hash);
            Check(groove.Blocks.Length == 3 && flat.Blocks.Length == 3);
            for (int i = 0; i < 3; i++)
            {
                Check(groove.Blocks[i].BoardPath.SequenceEqual(flat.Blocks[i].BoardPath));
                Check(groove.Blocks[i].AxisPath.SequenceEqual(flat.Blocks[i].AxisPath));
            }
        });

        yield return ("U08 旧配方缺刀型默认平底刀，新文件保留第三点和刀型，未知刀型拒绝", () =>
        {
            WithRecipeFile(path =>
            {
                var demo = RecipeStore.Demo();
                Check(demo.Tool == ToolProfile.Flat && demo.SchemaVersion == 1);
                RecipeStore.Save(path, demo);
                var legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                Check(legacy.Remove("Tool"));
                File.WriteAllText(path, legacy.ToJsonString());
                var old = RecipeStore.Load(path);
                Check(old.Tool == ToolProfile.Flat && Planner.Preview(old).Hash == Planner.Preview(demo).Hash);
                var r = Groove();
                RecipeStore.Save(path, r);
                var loaded = RecipeStore.Load(path);
                Check(loaded.Tool == ToolProfile.UGroove && loaded.Features.Single() == Example());
                Check(Planner.Preview(loaded).Hash == Planner.Preview(r).Hash);
                var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                Check(saved["Tool"]!.GetValue<string>() == "UGroove");
                saved["Tool"] = "Unknown";
                File.WriteAllText(path, saved.ToJsonString());
                Reject<InvalidDataException>(() => RecipeStore.Load(path));
            });
        });

        yield return ("U09 三个朝向的 U 形仿真各只下发一次，退出后各记账一次", () =>
        {
            var recipe = Groove() with
            {
                Features = [Example(),
                    UShapeGeometry.Create("U02", new(95, 25), new(125, 25), new(110, 75)),
                    UShapeGeometry.Create("U03", new(180, 90), new(180, 50), new(140, 70))]
            };
            var preview = Planner.Preview(recipe);
            Near(180 + 55 * Math.PI, preview.Blocks.Sum(b => b.Length), 0.009);
            using var probe = new CycleProbe();
            probe.Cycle.Start(recipe, Scenario.Normal);
            var done = probe.AwaitPhase(Phase.Completed);
            Check(done.Completed == 3 && done.Plan?.Hash == preview.Hash);
            AssertEvents(probe, done.RunId, "RUN_COMPLETE", 3);
            NearPoint(preview.Blocks[2].AxisPath[^1], new(done.Position.X, done.Position.Y));
            Near(recipe.ClearanceZ, done.Position.Z);
        });
    }
}
