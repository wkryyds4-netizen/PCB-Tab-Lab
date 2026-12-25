using System.Collections.Concurrent;
using System.Text.Json;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Motion04Cases() =>
    [
        ("AX01 开机已回零，管道命令及状态往返，手动与工作台坐标一致", () =>
        {
            using var engine = new CycleController();
            Check(engine.ManualState is { CanManual: true, CanStart: true, Permit: true, Homed: true,
                Buffered: 0, Capacity: 4, Position: { X: 0, Y: 0, Z: 8 } });
            var command = new ManualCommand(ManualAction.JogX, 0.1);
            var input = JsonSerializer.Deserialize<ManualCommand>(JsonSerializer.Serialize(command))!;
            Check(input == command);
            var s = engine.Manual(input);
            Check(JsonSerializer.Deserialize<ManualStatus>(JsonSerializer.Serialize(s)) == s);
            Check(s.Position == new XYZ(0.1, 0, 8) && s.Position == engine.Snapshot.Position);
            for (int i = 0; i < 10; i++) engine.Manual(new(ManualAction.JogX, -0.01));
            Check(engine.ManualState.Position.X == 0);
            engine.Manual(new(ManualAction.JogY, 5));
            engine.Manual(new(ManualAction.JogZ, 1));
            Check(engine.Manual(new(ManualAction.Home)).Position == new XYZ(0, 0, 8));
        }),
        ("AX02 参数或轴无效、越界时整步拒绝，行程端点精确可达", () =>
        {
            using var engine = new CycleController();
            foreach (double step in new[] { 0, 0.001, -0.5, 11, double.NaN, double.PositiveInfinity })
                Reject<InvalidDataException>(() => engine.Manual(new(ManualAction.JogX, step)));
            Reject<InvalidDataException>(() => engine.Manual(new((ManualAction)0)));
            Reject<InvalidDataException>(() => engine.Manual(new(ManualAction.Home, 1)));
            Reject<InvalidOperationException>(() => engine.Manual(new(ManualAction.JogX, -0.01)));
            Reject<InvalidOperationException>(() => engine.Manual(new(ManualAction.JogY, -1)));
            for (int i = 0; i < 32; i++) engine.Manual(new(ManualAction.JogX, 10));
            for (int i = 0; i < 22; i++) engine.Manual(new(ManualAction.JogY, 10));
            engine.Manual(new(ManualAction.JogZ, 10));
            engine.Manual(new(ManualAction.JogZ, 10));
            engine.Manual(new(ManualAction.JogZ, 1));
            var atLimit = engine.Manual(new(ManualAction.JogZ, 1));
            Check(atLimit.Position == new XYZ(320, 220, 30));
            foreach (var axis in new[] { ManualAction.JogX, ManualAction.JogY, ManualAction.JogZ })
                Reject<InvalidOperationException>(() => engine.Manual(new(axis, 0.01)));
            Check(atLimit == engine.ManualState);
            for (int i = 0; i < 3; i++) engine.Manual(new(ManualAction.JogZ, -10));
            Near(-5, engine.Manual(new(ManualAction.JogZ, -5)).Position.Z);
            Reject<InvalidOperationException>(() => engine.Manual(new(ManualAction.JogZ, -0.01)));
            Near(-5, engine.Snapshot.Position.Z);
        }),
        ("AX03 丢失许可、轴参考或手动净空时不能启动，复位不绕过门禁", () =>
        {
            using var probe = new CycleProbe();
            var c = (CycleController)probe.Cycle;
            var r = WithFeatures(RecipeStore.Demo().Features[0]);
            var review = ManualMarks.Review(r, Scenario.Normal, ManualMarks.Detect(Scenario.Normal));
            void Inhibited()
            {
                Check(!c.ManualState.CanStart && c.ManualState.CanManual);
                Reject<InvalidOperationException>(() => c.Start(r, Scenario.Normal, review));
                Reject<InvalidOperationException>(() => c.Manual(new(ManualAction.JogX, 1)));
                Check(probe.Events.Length == 0 && c.Snapshot.Phase == Phase.Ready);
            }
            c.Manual(new(ManualAction.LosePermit));
            c.Reset();
            Inhibited();
            Reject<InvalidOperationException>(() => c.Manual(new(ManualAction.Home)));
            c.Manual(new(ManualAction.RestorePermit));
            c.Manual(new(ManualAction.LoseReference));
            Inhibited();
            c.Manual(new(ManualAction.Home));
            c.Manual(new(ManualAction.JogZ, -1));
            Inhibited();
            c.Manual(new(ManualAction.JogZ, 1));
            Check(c.ManualState.CanStart);
            c.Start(r, Scenario.Normal, review);
            Check(probe.AwaitPhase(Phase.Completed).Completed == 1);
        }),
        ("AX04 手动 XY 延续到自动准备，运行、暂停、终止和未决阶段拒绝手动", () =>
        {
            using var probe = new CycleProbe((c, e) => { if (e.Code == "RUN_START") c.RequestPause(); });
            var c = (CycleController)probe.Cycle;
            c.Manual(new(ManualAction.JogX, 10));
            c.Manual(new(ManualAction.JogY, 5));
            c.Start(RecipeStore.Demo() with { ClearanceZ = 7 }, Scenario.Normal);
            Reject<InvalidOperationException>(() => c.Manual(new(ManualAction.Home)));
            var paused = probe.AwaitPhase(Phase.Paused);
            Check(paused.Position == new XYZ(10, 5, 7) && !c.ManualState.CanManual);
            foreach (var action in Enum.GetValues<ManualAction>())
                Reject<InvalidOperationException>(() => c.Manual(new(action)));
            Check(!probe.Events.Any(e => e.Code == "BLOCK_INTENT"));
            c.Stop();
            probe.AwaitPhase(Phase.Stopped);
            Reject<InvalidOperationException>(() => c.Manual(new(ManualAction.JogZ, 1)));
            c.Reset();
            Check(c.ManualState.CanManual && c.ManualState.Buffered == 0);
            using var unknown = new CycleController(unfinishedRunId: "pending");
            Check(!unknown.ManualState.CanManual && !unknown.ManualState.Homed);
            Reject<InvalidOperationException>(() => unknown.Manual(new(ManualAction.Home)));
        }),
        ("AX05 缓存最多四块，暂停不下发下一块，恢复按原顺序逐块记账", () =>
        {
            var counts = new ConcurrentQueue<int>();
            using var probe = new CycleProbe((c, e) =>
            {
                if (e.Code == "BLOCK_INTENT") counts.Enqueue(((CycleController)c).ManualState.Buffered);
                if (e.Code == "BLOCK_DONE" && e.BlockIndex == 0) c.RequestPause();
            });
            var controller = (CycleController)probe.Cycle;
            controller.Start(RecipeStore.Demo(), Scenario.Normal);
            var paused = probe.AwaitPhase(Phase.Paused);
            Check(paused.Completed == 1 && paused.Position.Z == 8 && controller.ManualState.Buffered == 4);
            Check(counts.Count == 1);
            controller.Resume();
            var done = probe.AwaitPhase(Phase.Completed);
            AssertEvents(probe, done.RunId, "RUN_COMPLETE", 8);
            Check(counts.SequenceEqual(new[] { 4, 4, 4, 4, 4, 3, 2, 1 }));
            Check(controller.ManualState is { Buffered: 0, PeakBuffered: 4, CanManual: false });
        }),
        ("AX06 意图写入期间收到终止，立即清空缓存，换板不重放", () =>
        {
            int before = -1, after = -1;
            using var probe = new CycleProbe((owner, e) =>
            {
                if (e.Code != "BLOCK_INTENT" || before >= 0) return;
                var c = (CycleController)owner;
                before = c.ManualState.Buffered;
                c.Stop();
                after = c.ManualState.Buffered;
            });
            var controller = (CycleController)probe.Cycle;
            controller.Start(RecipeStore.Demo(), Scenario.Normal);
            var stop = probe.AwaitPhase(Phase.Stopped);
            Check(before == 4 && after == 0 && stop.ActiveIndex == -1 && stop.Completed == 0);
            controller.Reset();
            Check(controller.ManualState is { Buffered: 0, PeakBuffered: 4 });
            controller.Start(WithFeatures(RecipeStore.Demo().Features[1]), Scenario.Normal);
            var next = probe.AwaitPhase(Phase.Completed);
            Check(next.Completed == 1 && next.RunId != stop.RunId && controller.ManualState.PeakBuffered == 1);
        }),
        ("AX07 失联、断刀、吸尘故障和存储异常清空预取，不再发块", () =>
        {
            foreach (var scenario in new[] { Scenario.LinkLost, Scenario.ToolBroken, Scenario.SuctionLost, Scenario.Normal })
            {
                using var probe = new CycleProbe((_, e) =>
                {
                    if (scenario == Scenario.Normal && e.Code == "BLOCK_DONE") throw new IOException("模拟写入故障");
                });
                var c = (CycleController)probe.Cycle;
                c.Start(RecipeStore.Demo(), scenario);
                var end = probe.AwaitPhase(scenario == Scenario.LinkLost ? Phase.Unknown : Phase.Faulted);
                Check(c.ManualState is { Buffered: 0, PeakBuffered: 4, CanStart: false, CanManual: false });
                Check(end.Completed == 0 && probe.Events.Count(e => e.Code == "BLOCK_INTENT") == 1);
                Reject<InvalidOperationException>(() => c.Manual(new(ManualAction.RestorePermit)));
            }
        }),
        ("AX08 并发启动与撤销许可互斥，只有被接受的任务写启动事件", () =>
        {
            using var probe = new CycleProbe();
            var controller = (CycleController)probe.Cycle;
            int accepted = 0;
            void TryAction(Action operation)
            {
                try { operation(); }
                catch (InvalidOperationException) { return; }
                Interlocked.Increment(ref accepted);
            }
            Parallel.Invoke(
                () => TryAction(() => controller.Start(RecipeStore.Demo(), Scenario.Normal)),
                () => TryAction(() => controller.Manual(new(ManualAction.LosePermit))));
            Check(accepted == 1);
            if (!controller.ManualState.Permit)
            {
                Check(probe.State.Phase == Phase.Ready && probe.Events.Length == 0);
                return;
            }
            controller.Stop();
            probe.AwaitPhase(Phase.Stopped);
            Check(probe.Events.Count(e => e.Code == "RUN_START") == 1 && controller.ManualState.Buffered == 0);
        })
    ];
}
