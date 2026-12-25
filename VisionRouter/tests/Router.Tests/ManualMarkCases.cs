using System.Text.Json;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static IEnumerable<(string, Action)> ManualMarkCases()
    {
        const Scenario normal = Scenario.Normal;
        static Recipe Single() => WithFeatures(new Feature("M", new(30, 40), new(40, 40)));
        static XY[] Shift(double x, double y) =>
            ManualMarks.Detect(normal).Select(p => new XY(p.X + x, p.Y + y)).ToArray();
        static ManualReview RoundTrip(ManualReview value) =>
            JsonSerializer.Deserialize<ManualReview>(JsonSerializer.Serialize(value))!;

        yield return ("MR01 定位帧 A/B/C 向右向下计像素，错标仅改变 C", () =>
        {
            XY[] expected = [new(99, 79), new(44, 54), new(76, 56)];
            var points = ManualMarks.Detect(normal);
            Check(points.SequenceEqual(expected));
            for (int i = 0; i < 3; i++)
            {
                var frame = Registration.Sample(i, false);
                Check(frame is { SourceId: "simulation.triggered", Width: 128, Height: 128 });
                var spot = new RoundSpotAnalyzer().Analyze(frame);
                NearPoint(points[i], new(spot.X, spot.Y));
            }
            points[0] = default;
            Check(ManualMarks.Detect(normal).SequenceEqual(expected));
            Check(ManualMarks.Detect(Scenario.LinkLost).SequenceEqual(expected));
            expected[2] = new(96, 56);
            Check(ManualMarks.Detect(Scenario.MarkMismatch).SequenceEqual(expected));
            Reject<InvalidDataException>(() => ManualMarks.Detect((Scenario)999));
        });

        yield return ("MR02 复核原中心与自动计划一致，亚像素偏移改变滑台目标并可跨 JSON 预演", () =>
        {
            var recipe = Single();
            var baseline = Planner.Preview(recipe);
            var exact = ManualMarks.Review(recipe, normal, ManualMarks.Detect(normal));
            Check(ManualMarks.Compile(recipe, normal, exact).Hash == baseline.Hash);
            var points = Shift(1.25, 2);
            var review = ManualMarks.Review(recipe, normal, points);
            Array.Clear(points);
            var received = RoundTrip(review);
            Check(received.Pixels.SequenceEqual(Shift(1.25, 2)) && received.ReviewId != Guid.Empty);
            Check(received.RecipeHash == exact.RecipeHash && received.ReviewId != exact.ReviewId);
            var plan = ManualMarks.Compile(recipe, normal, received);
            Check(plan.Hash != baseline.Hash && plan.Hash == ManualMarks.Compile(recipe, normal, review).Hash);
            NearPoint(new(40.0125, 19.98), plan.Alignment.Translation);
            Near(1, plan.Alignment.AngleDeg);
            Near(0, plan.Alignment.CheckError);
            var p = baseline.Blocks[0].AxisPath[0];
            NearPoint(new(p.X + 0.0125, p.Y - 0.02), plan.Blocks[0].AxisPath[0]);
        });

        yield return ("MR03 校验三点完整性、有限数、暗区、亮斑边缘与欧氏半径", () =>
        {
            var recipe = Single();
            var points = ManualMarks.Detect(normal);
            Reject<InvalidDataException>(() => ManualMarks.Review(recipe, normal, null!));
            Reject<InvalidDataException>(() => ManualMarks.Review(recipe, normal, points[..2]));
            Reject<InvalidDataException>(() => ManualMarks.Review(recipe, normal, [.. points, default]));
            foreach (var p in new XY[] { new(-1, 79), new(128, 79), new(99, double.NaN),
                         new(double.NegativeInfinity, 79), new(0, 0), new(109, 79), new(102.001, 79), new(101.5, 81.5) })
                Reject<InvalidDataException>(() => ManualMarks.Review(recipe, normal, [p, points[1], points[2]]));
            var edge = ManualMarks.Review(recipe, normal, Shift(3, 0));
            NearPoint(new(40.03, 20), ManualMarks.Compile(recipe, normal, edge).Alignment.Translation);
        });

        yield return ("MR04 三点各自都在半径内，C 的独立误差仍须不超过 0.05 mm", () =>
        {
            var recipe = Single();
            var points = Shift(-3, 0);
            points[2] = new(78, 56);
            var review = ManualMarks.Review(recipe, normal, points);
            Near(0.05, ManualMarks.Compile(recipe, normal, review).Alignment.CheckError);
            points[2] = new(79, 56);
            var ex = Reject<InvalidDataException>(() => ManualMarks.Review(recipe, normal, points));
            Check(ex.Message.Contains("C"));
        });

        yield return ("MR05 错标帧未通过原始定位，点在实际中心或移回理想点均拒绝", () =>
        {
            foreach (var points in new[] { ManualMarks.Detect(Scenario.MarkMismatch), ManualMarks.Detect(normal) })
            {
                var ex = Reject<InvalidDataException>(() => ManualMarks.Review(Single(), Scenario.MarkMismatch, points));
                Check(ex.Message.Contains("独立检查点 C"));
            }
        });

        yield return ("MR06 同名配方的参数、刀型、图元、禁区、场景或复核内容变化后不可沿用", () =>
        {
            var recipe = Single();
            var original = ManualMarks.Review(recipe, normal, Shift(0, 0));
            foreach (var changed in new[]
            {
                recipe with { Revision = 2 }, recipe with { Feed = 31 }, recipe with { Tool = ToolProfile.UGroove },
                recipe with { Features = [recipe.Features[0] with { To = new(45, 40) }] },
                recipe with { Obstacles = [new("fixture", 90, 90, 8, 8, 3)] }
            })
                Reject<InvalidDataException>(() => ManualMarks.Compile(changed, normal, original));
            Reject<InvalidDataException>(() => ManualMarks.Compile(recipe, Scenario.ToolBroken, original));
            foreach (var modified in new[]
            {
                original with { Pixels = Shift(1, 0) }, original with { Pixels = null! },
                original with { ReviewId = Guid.NewGuid() }, original with { ReviewId = Guid.Empty },
                original with { ReviewHash = "" }, original with { RecipeHash = null! }
            })
                Reject<InvalidDataException>(() => ManualMarks.Compile(recipe, normal, modified));
        });

        yield return ("MR07 控制端冻结输入并复算刀路，原始与人工像素先于计划归档", () =>
        {
            var recipe = Single();
            var review = ManualMarks.Review(recipe, normal, Shift(1.25, 2));
            var expected = ManualMarks.Compile(recipe, normal, review);
            using var probe = new CycleProbe();
            var controller = (CycleController)probe.Cycle;
            var input = RoundTrip(review);
            controller.Start(recipe, normal, input);
            Array.Clear(input.Pixels);
            var s = probe.AwaitPhase(Phase.Completed);
            Check(s.Plan?.Hash == expected.Hash && s.Completed == 1);
            var events = probe.Events;
            Check(events[0].Code == "RUN_START" && events[1].Code == "MANUAL_REVIEW" && events[2].Code == "PLAN_READY");
            var text = events[1].Message;
            Check(text.Contains(review.ReviewId.ToString()) && text.Contains(review.RecipeHash) && text.Contains(review.ReviewHash));
            Check(text.Contains("A(99,79)") && text.Contains("A(100.25,81)") && text.Contains("C 点误差"));
            controller.Reset();
            Reject<InvalidOperationException>(() => controller.Start(recipe, normal, RoundTrip(review)));
            Check(probe.State.Phase == Phase.Ready && probe.Events.SequenceEqual(events));
            controller.Start(recipe, normal, null);
            var automatic = probe.AwaitPhase(Phase.Completed);
            Check(automatic.Plan?.Hash == Planner.Preview(recipe).Hash);
            Check(probe.Events.Count(e => e.Code == "MANUAL_REVIEW") == 1);
        });

        yield return ("MR08 不合格输入在控制进程归入 V101，禁止回退自动定位或下发", () =>
        {
            var recipe = Single();
            ManualReview Fresh() => ManualMarks.Review(recipe, normal, Shift(0, 0));
            foreach (var (r, scenario, review) in new[]
            {
                (recipe with { Feed = 29 }, normal, Fresh()),
                (recipe, Scenario.LinkLost, Fresh()),
                (recipe, Scenario.MarkMismatch, Fresh() with { Scenario = Scenario.MarkMismatch }),
                (recipe, normal, Fresh() with { Pixels = [default, default, default] }),
                (recipe, normal, Fresh() with { Pixels = null! }),
                (recipe, normal, Fresh() with { Pixels = [new(96, 79), new(41, 54), new(79, 56)] })
            })
            {
                using var probe = new CycleProbe();
                var controller = (CycleController)probe.Cycle;
                controller.Start(r, scenario, review);
                var s = probe.AwaitPhase(Phase.Faulted);
                Check(s is { FaultCode: "V101", Plan: null, ActiveIndex: -1, Completed: 0 });
                Check(probe.Events.Select(e => e.Code).SequenceEqual(new[] { "RUN_START", "MANUAL_REVIEW", "RUN_FAULT" }));
                controller.Reset();
                Reject<InvalidOperationException>(() => controller.Start(r, scenario, review));
            }
        });

        yield return ("MR09 同一复核号并发提交给两个控制器，只能接受一次", () =>
        {
            var recipe = Single();
            var input = ManualMarks.Review(recipe, normal, Shift(0, 0));
            using var a = new CycleProbe();
            using var b = new CycleProbe();
            int accepted = 0;
            Parallel.ForEach(new[] { a, b }, probe =>
            {
                try { ((CycleController)probe.Cycle).Start(recipe, normal, RoundTrip(input)); }
                catch (InvalidOperationException) { return; }
                Interlocked.Increment(ref accepted);
            });
            Check(accepted == 1);
            var (winner, rejected) = a.State.Phase == Phase.Ready ? (b, a) : (a, b);
            Check(winner.AwaitPhase(Phase.Completed).Completed == 1 && rejected.Events.Length == 0);
            ((CycleController)rejected.Cycle).Start(recipe, normal, ManualMarks.Review(recipe, normal, input.Pixels));
            Check(rejected.AwaitPhase(Phase.Completed).Completed == 1);
        });

        yield return ("MR10 人工复核日志失败归入 D601，不归档计划、不启动切削", () =>
        {
            using var probe = new CycleProbe((_, e) =>
            {
                if (e.Code == "MANUAL_REVIEW") throw new IOException("无法写复核记录");
            });
            var recipe = Single();
            var review = ManualMarks.Review(recipe, normal, Shift(0, 0));
            ((CycleController)probe.Cycle).Start(recipe, normal, review);
            Check(probe.AwaitPhase(Phase.Faulted) is { FaultCode: "D601", Plan: null });
            Check(probe.Events.Select(e => e.Code).SequenceEqual(new[] { "RUN_START", "RUN_FAULT" }));
        });

        yield return ("MR11 复核通过仍执行刀路预检和切中故障演练", () =>
        {
            var blocked = Single() with { Obstacles = [new("fixture", 32, 39, 2, 2, 1)] };
            var review = ManualMarks.Review(blocked, normal, Shift(0, 0));
            Reject<InvalidDataException>(() => ManualMarks.Compile(blocked, normal, review));
            using var probe = new CycleProbe();
            var controller = (CycleController)probe.Cycle;
            controller.Start(blocked, normal, review);
            Check(probe.AwaitPhase(Phase.Faulted).FaultCode == "G102");
            Check(!probe.Events.Any(e => e.Code == "BLOCK_INTENT"));
            controller.Reset();
            var lost = ManualMarks.Review(Single(), Scenario.LinkLost, Shift(1, 0));
            controller.Start(Single(), Scenario.LinkLost, lost);
            Check(probe.AwaitPhase(Phase.Unknown) is { FaultCode: "M401", ActiveIndex: 0, Completed: 0 });
        });
    }
}
