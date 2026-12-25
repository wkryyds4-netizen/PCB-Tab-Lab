using System.Collections.Concurrent;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    // 将第一块的切削窗口拉长，允许调度器跳过若干次轮询。第二块验证暂停恢复的起点。
    private static Recipe TwoBlocks() => WithFeatures(
        new Feature("ARC", new(120, 60), new(100, 80), GeometryKind.Arc, Center: new(100, 60), Clockwise: true),
        new Feature("LINE", new(40, 20), new(50, 20))) with { Feed = 5, ClearanceZ = 7, CutZ = -2 };

    private static void AssertEvents(CycleProbe probe, string runId, string terminal, int done, bool inFlight = false)
    {
        var events = probe.Events;
        Check(runId.Length > 0 && events.Length >= 2 && events.All(e => e.RunId == runId));
        Check(events[0].Code == "RUN_START" && events[^1].Code == terminal);
        Check(events.Count(e => e.Code == "RUN_START") == 1);
        Check(events.Count(e => e.Code is "RUN_COMPLETE" or "RUN_FAULT" or "RUN_UNKNOWN" or "RUN_STOP") == 1);
        var expected = new List<(string, int)>();
        for (int i = 0; i < done; i++)
        {
            expected.Add(("BLOCK_INTENT", i));
            expected.Add(("BLOCK_DONE", i));
        }
        if (inFlight) expected.Add(("BLOCK_INTENT", done));
        var blocks = events.Where(e => e.Code is "BLOCK_INTENT" or "BLOCK_DONE")
            .Select(e => (e.Code, e.BlockIndex));
        Check(expected.SequenceEqual(blocks), string.Join(" → ", blocks));
    }

    private static void AssertLocked(CycleProbe probe, MachineSnapshot state)
    {
        var before = probe.Events;
        Reject<InvalidOperationException>(probe.Cycle.Resume);
        Reject<InvalidOperationException>(() => probe.Cycle.Start(RecipeStore.Demo(), Scenario.Normal));
        Check(probe.State.Phase == state.Phase && probe.State.RunId == state.RunId);
        Check(probe.Events.SequenceEqual(before));
    }

    private static IEnumerable<(string, Action)> CycleCases()
    {
        yield return ("C01 八块完整循环，每次退出停稳后记账，计划与预览一致", () =>
        {
            var exits = new ConcurrentQueue<MachineSnapshot>();
            using var probe = new CycleProbe((cycle, e) =>
            {
                if (e.Code == "BLOCK_DONE") exits.Enqueue(cycle.Snapshot);
            });
            var r = RecipeStore.Demo();
            var expected = Planner.Preview(r);
            Check(probe.State is { Phase: Phase.Ready, Completed: 0, ActiveIndex: -1, Plan: null });
            probe.Cycle.Start(r, Scenario.Normal);
            r.Marks[0] = r.Marks[1];
            r.Features[0] = r.Features[1];
            var complete = probe.AwaitPhase(Phase.Completed);
            Check(complete is { Completed: 8, Spindle: false, Suction: false, Clamped: false, ActiveIndex: -1 });
            Check(complete.Plan?.Hash == expected.Hash && exits.Count == 8);
            AssertEvents(probe, complete.RunId, "RUN_COMPLETE", 8);
            int i = 0;
            foreach (var s in exits)
            {
                Check(s.ActiveIndex == i && s.Completed == i);
                var end = expected.Blocks[i++].AxisPath[^1];
                NearPoint(end, new(s.Position.X, s.Position.Y));
                Near(r.ClearanceZ, s.Position.Z);
                Near(1, s.BlockProgress);
            }
        });
        yield return ("C02 弧上请求暂停，第一块退至净空才暂停，继续只执行第二块", () =>
        {
            using var probe = new CycleProbe();
            var r = TwoBlocks();
            var expected = Planner.Preview(r);
            probe.Cycle.Start(r, Scenario.Normal);
            var s = probe.AwaitPhase(Phase.Cutting, s => s.BlockProgress >= 0.1);
            Check(s is { ActiveIndex: 0, Completed: 0, Spindle: true, Suction: true, Clamped: true });
            Check(s.BlockProgress is > 0 and < 1);
            Near(r.CutZ, s.Position.Z);
            var p = Registration.ToBoard(new(s.Position.X, s.Position.Y), expected.Alignment);
            double angle = -1.5 * Math.PI * s.BlockProgress;
            NearPoint(new(100 + 20 * Math.Cos(angle), 60 + 20 * Math.Sin(angle)), p, 0.003);
            probe.Cycle.RequestPause();
            var paused = probe.AwaitPhase(Phase.Paused);
            Check(paused is { Completed: 1, ActiveIndex: -1, PauseRequested: false });
            Near(r.ClearanceZ, paused.Position.Z);
            NearPoint(expected.Blocks[0].AxisPath[^1], new(paused.Position.X, paused.Position.Y));
            Check(probe.Events.Count(e => e.Code == "BLOCK_INTENT") == 1);
            Check(probe.Events.Single(e => e.Code == "BLOCK_DONE").BlockIndex == 0);
            Reject<InvalidOperationException>(probe.Cycle.Reset);
            // 外部持有的快照允许修改数组，控制器内部和后续快照必须保持原值。
            var copy = paused.Plan!;
            copy.Blocks[1].AxisPath[^1] = default;
            copy.Blocks[1].BoardPath[0] = default;
            copy.Alignment.Measured[0] = default;
            copy.Recipe.Features[1] = copy.Recipe.Features[0];
            var fresh = probe.State;
            Check(fresh.Phase == Phase.Paused && fresh.Position == paused.Position);
            var frozen = fresh.Plan!;
            Check(frozen.Recipe.Features[1] == r.Features[1]);
            Check(frozen.Alignment.Measured[0] == expected.Alignment.Measured[0]);
            Check(frozen.Blocks[1].BoardPath[0] == r.Features[1].From);
            probe.Cycle.Resume();
            var complete = probe.AwaitPhase(Phase.Completed);
            NearPoint(expected.Blocks[1].AxisPath[^1], new(complete.Position.X, complete.Position.Y));
            AssertEvents(probe, s.RunId, "RUN_COMPLETE", 2);
        });
        yield return ("C03 并发点击只建立一个任务，暂停中终止不下发下一块", () =>
        {
            using var probe = new CycleProbe((cycle, e) =>
            {
                if (e.Code == "RUN_START") cycle.RequestPause();
            });
            int accepted = 0;
            Parallel.For(0, 8, _ =>
            {
                try { probe.Cycle.Start(RecipeStore.Demo(), Scenario.Normal); }
                catch (InvalidOperationException) { return; }
                Interlocked.Increment(ref accepted);
            });
            Check(accepted == 1);
            var paused = probe.AwaitPhase(Phase.Paused);
            Check(paused.Completed == 0 && paused.ActiveIndex == -1);
            probe.Cycle.Stop();
            var stopped = probe.AwaitPhase(Phase.Stopped);
            AssertEvents(probe, paused.RunId, "RUN_STOP", 0);
            AssertLocked(probe, stopped);
        });
        yield return ("C04 切中终止不计完成，显式复位后新板使用新运行号", () =>
        {
            using var probe = new CycleProbe();
            probe.Cycle.Start(TwoBlocks(), Scenario.Normal);
            var cutting = probe.AwaitPhase(Phase.Cutting);
            probe.Cycle.Stop();
            var stopped = probe.AwaitPhase(Phase.Stopped);
            Check(stopped.Completed == 0);
            AssertEvents(probe, cutting.RunId, "RUN_STOP", 0, inFlight: true);
            AssertLocked(probe, stopped);
            var oldEvents = probe.Events;
            probe.Cycle.Reset();
            Check(probe.State is { Phase: Phase.Ready, Completed: 0, ActiveIndex: -1, Plan: null });
            probe.Cycle.Start(WithFeatures(RecipeStore.Demo().Features[0]), Scenario.Normal);
            var next = probe.AwaitPhase(Phase.Completed);
            Check(next.Completed == 1 && next.RunId != stopped.RunId);
            Check(probe.Events.Where(e => e.RunId == stopped.RunId).SequenceEqual(oldEvents));
        });
        yield return ("C05 错标 V101 和刀路冲突 G102 均在首条切削意图前拦截", () =>
        {
            var r = RecipeStore.Demo();
            var conflict = r with { Obstacles = [new("夹具", 58, 99, 2, 2, 4)] };
            foreach (var (recipe, scenario, code) in new[]
                     { (r, Scenario.MarkMismatch, "V101"), (conflict, Scenario.Normal, "G102") })
            {
                using var probe = new CycleProbe();
                probe.Cycle.Start(recipe, scenario);
                var failed = probe.AwaitPhase(Phase.Faulted);
                Check(failed.FaultCode == code && failed.Completed == 0 && failed.Plan == null);
                AssertEvents(probe, failed.RunId, "RUN_FAULT", 0);
                AssertLocked(probe, failed);
            }
        });
        foreach (var (id, scenario, code) in new[]
        {
            ("C06", Scenario.LinkLost, "M401"), ("C07", Scenario.SuctionLost, "P202"), ("C08", Scenario.ToolBroken, "T301")
        })
        {
            yield return ($"{id} {scenario} {code} 切中中断，未完成块不得重发或续切", () =>
            {
                bool lost = scenario == Scenario.LinkLost;
                using var probe = new CycleProbe();
                var recipe = RecipeStore.Demo();
                probe.Cycle.Start(recipe, scenario);
                var s = probe.AwaitPhase(lost ? Phase.Unknown : Phase.Faulted);
                Check(s.FaultCode == code && s.ActiveIndex == 0 && s.Completed == 0);
                if (lost) Check(s is { Connected: false, Clamped: null, Suction: null, Spindle: null });
                else Check(s is { Connected: true, Spindle: false, Suction: false });
                Near(0.5, s.BlockProgress);
                Near(recipe.CutZ, s.Position.Z);
                NearPoint(new(59, 100), Registration.ToBoard(new(s.Position.X, s.Position.Y), s.Plan!.Alignment));
                AssertEvents(probe, s.RunId, lost ? "RUN_UNKNOWN" : "RUN_FAULT", 0, inFlight: true);
                AssertLocked(probe, s);
            });
        }
        yield return ("C09 带未决运行号重建时锁定，显式隔离只写一次未知终态", () =>
        {
            const string old = "pending-42";
            using var probe = new CycleProbe(unfinished: old);
            var initial = probe.State;
            Check(initial is { Phase: Phase.Unknown, RunId: old, Plan: null, Connected: false, Clamped: null });
            Check(probe.Events.Length == 0);
            AssertLocked(probe, initial);
            probe.Cycle.Reset();
            probe.Cycle.Reset();
            Check(probe.Events.Single() is { RunId: old, Code: "RUN_UNKNOWN" });
            Check(probe.State is { Phase: Phase.Ready, Plan: null, Completed: 0 });
        });
        yield return ("C10 写启动、计划、意图或完成记录失败均报 D601 且不再下发", () =>
        {
            foreach (string failure in new[] { "RUN_START", "PLAN_READY", "BLOCK_INTENT", "BLOCK_DONE" })
            {
                using var probe = new CycleProbe((_, e) =>
                {
                    if (e.Code == failure) throw new IOException("模拟写入失败");
                });
                probe.Cycle.Start(RecipeStore.Demo(), Scenario.Normal);
                var s = probe.AwaitPhase(Phase.Faulted);
                Check(s.FaultCode == "D601" && s.Completed == 0, failure);
                if (failure != "BLOCK_DONE") Check(s.ActiveIndex == -1 && s.BlockProgress == 0, failure);
                var events = probe.Events;
                Check(events.Count(e => e.Code == "BLOCK_INTENT") == (failure == "BLOCK_DONE" ? 1 : 0), failure);
                Check(!events.Any(e => e.Code is "RUN_COMPLETE" or "BLOCK_DONE") && events[^1].Code == "RUN_FAULT");
                AssertLocked(probe, s);
            }
        });
        yield return ("C11 终态写入失败不能判良，隔离记录失败仍保持锁定", () =>
        {
            bool failed = true;
            using var probe = new CycleProbe((_, e) =>
            {
                if (failed && e.Code is "RUN_COMPLETE" or "RUN_UNKNOWN") throw new IOException("模拟存储不可用");
            });
            probe.Cycle.Start(WithFeatures(RecipeStore.Demo().Features[0]), Scenario.Normal);
            var s = probe.AwaitPhase(Phase.Faulted);
            Check(s.FaultCode == "D601" && s.Completed == 1);
            Reject<InvalidOperationException>(probe.Cycle.Reset);
            AssertLocked(probe, s);
            failed = false;
            probe.Cycle.Reset();
            Check(probe.State.Phase == Phase.Ready);
            AssertEvents(probe, s.RunId, "RUN_UNKNOWN", 1);
        });
        yield return ("C12 写入意图期间终止，返回后重新检查下发许可", () =>
        {
            using var probe = new CycleProbe((cycle, e) =>
            {
                if (e.Code == "BLOCK_INTENT") cycle.Stop();
            });
            probe.Cycle.Start(RecipeStore.Demo(), Scenario.Normal);
            var s = probe.AwaitPhase(Phase.Stopped);
            Check(s is { ActiveIndex: -1, Completed: 0, BlockProgress: 0 });
            AssertEvents(probe, s.RunId, "RUN_STOP", 0, inFlight: true);
        });
        yield return ("C13 非法场景和倍率拒绝，释放时结束暂停任务", () =>
        {
            Reject<ArgumentOutOfRangeException>(() => new CycleController(timeScale: double.NaN));
            Reject<ArgumentOutOfRangeException>(() => new CycleController(timeScale: 0));
            using var probe = new CycleProbe((cycle, e) =>
            {
                if (e.Code == "RUN_START") cycle.RequestPause();
            });
            var recipe = RecipeStore.Demo();
            Reject<ArgumentOutOfRangeException>(() => probe.Cycle.Start(recipe, (Scenario)99));
            Check(probe.State.Phase == Phase.Ready && probe.Events.Length == 0);
            probe.Cycle.Start(recipe, Scenario.Normal);
            var paused = probe.AwaitPhase(Phase.Paused);
            probe.Cycle.Dispose();
            AssertEvents(probe, paused.RunId, "RUN_STOP", 0);
            Reject<ObjectDisposedException>(() => probe.Cycle.Start(recipe, Scenario.Normal));
        });
    }
}
