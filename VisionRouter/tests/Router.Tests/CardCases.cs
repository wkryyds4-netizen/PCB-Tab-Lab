using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private sealed class ManualClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public void Advance(int ms = 5) => ticks += TimeSpan.TicksPerMillisecond * ms;
    }

    private static MotionCommand OneBlock(Guid session)
    {
        CutBlock block = new("TEST-01", [new(20, 20), new(25, 20)], [new(57, 38), new(62, 38)], 5);
        return new(session, "QA", 0, Guid.NewGuid(), new string('A', 64), block, 10, -1, 6);
    }

    private static IEnumerable<(string, Action)> CardCases()
    {
        yield return ("M01 厂商卡占位接口拒绝打开、读取、执行和停止", () =>
        {
            using IMotionCard card = new VendorMotionCard();
            Reject<NotSupportedException>(() => card.Open());
            Reject<NotSupportedException>(() => card.ReadSnapshot());
            Reject<NotSupportedException>(() => card.StartBlock(OneBlock(Guid.NewGuid())));
            Reject<NotSupportedException>(card.RequestStop);
        });
        yield return ("M02 虚拟时钟区分队列空、轨迹结束和退刀后停稳", () =>
        {
            var clock = new ManualClock();
            using IMotionCard card = new VirtualMotionCard(new(50, 38, 6), clock: clock);
            var session = card.Open();
            Check(session.Simulated && session.SettledFeedback && session.Id != Guid.Empty);
            var previous = card.ReadSnapshot();
            Check(previous.Stage == MotionStage.Idle && previous.CommandId is null);
            var command = OneBlock(session.Id);
            card.StartBlock(command);
            var samples = new List<MotionFeedback>();
            for (int i = 0; i < 4000; i++)
            {
                clock.Advance();
                var sample = card.ReadSnapshot();
                Check(sample.Sequence > previous.Sequence && sample.SampledAt >= previous.SampledAt);
                Check(sample.SessionId == session.Id && sample.CommandId == command.CommandId);
                Check(sample.Progress is >= 0 and <= 1);
                samples.Add(sample);
                if (sample.Stage == MotionStage.Settled) break;
                previous = sample;
            }
            int cutting = samples.FindIndex(s => s.Stage == MotionStage.Cutting);
            int retract = samples.FindIndex(s => s.Stage == MotionStage.Retracting);
            int end = samples.FindIndex(s => s.Stage == MotionStage.PathEnded);
            int settled = samples.FindIndex(s => s.Stage == MotionStage.Settled);
            Check(0 < cutting && cutting < retract && retract < end && end < settled);
            Check(samples.Take(end).Any(s => s.QueueEmpty == true), "未覆盖提前清空的指令队列");
            Near(-1, samples[cutting].Position.Z);
            Near(62, samples[settled].Position.X);
            Near(38, samples[settled].Position.Y);
            Near(6, samples[settled].Position.Z);
            Near(1, samples[settled].Progress);
        });
        yield return ("M03 会话独占，拒绝过期会话、插队、重发和跨计划命令", () =>
        {
            var clock = new ManualClock();
            using var card = new VirtualMotionCard(new(50, 38, 6), clock: clock);
            Reject<InvalidOperationException>(() => card.ReadSnapshot());
            var first = OneBlock(card.Open().Id);
            var next = first with { BlockIndex = 1, CommandId = Guid.NewGuid() };
            Reject<InvalidOperationException>(() => card.Open());
            Reject<InvalidOperationException>(() => card.StartBlock(first with { SessionId = Guid.NewGuid() }));
            Reject<InvalidOperationException>(() => card.StartBlock(next));
            card.StartBlock(first);
            Reject<InvalidOperationException>(() => card.StartBlock(next));
            clock.Advance(10000);
            Check(card.ReadSnapshot().Stage == MotionStage.Settled);
            Reject<InvalidOperationException>(() => card.StartBlock(next with { CommandId = first.CommandId }));
            Reject<InvalidOperationException>(() => card.StartBlock(next with { RunId = "other" }));
            Reject<InvalidOperationException>(() => card.StartBlock(next with { PlanHash = new string('B', 64) }));
            card.StartBlock(next);
            Check(card.ReadSnapshot().CommandId == next.CommandId);
        });
        yield return ("M04 虚拟卡独立拦截非法参数、越界中间点与零长段", () =>
        {
            Reject<ArgumentOutOfRangeException>(() => new VirtualMotionCard(new(0, 0, 31)));
            Reject<ArgumentOutOfRangeException>(() => new VirtualMotionCard(default, double.NaN));
            using var card = new VirtualMotionCard(new(50, 38, 6));
            var cmd = OneBlock(card.Open().Id);
            Reject<InvalidDataException>(() => card.StartBlock(cmd with { Feed = double.NaN }));
            Reject<InvalidDataException>(() => card.StartBlock(cmd with { CutZ = -5.01 }));
            Reject<InvalidDataException>(() => card.StartBlock(cmd with { ClearanceZ = 7 }));
            foreach (var point in new XY[] { new(57, 38), new(-0.01, 40), new(20, 220.1), new(double.NaN, 0) })
            {
                var block = cmd.Block with { AxisPath = [new(57, 38), point, new(62, 38)] };
                Reject<InvalidDataException>(() => card.StartBlock(cmd with { Block = block }));
            }
            Check(card.ReadSnapshot().Stage == MotionStage.Idle);
        });
        yield return ("M05 不等长折线按路程插补，切中停止冻结当前位置", () =>
        {
            var clock = new ManualClock();
            using var card = new VirtualMotionCard(new(50, 38, 6), clock: clock);
            var cmd = OneBlock(card.Open().Id);
            var path = new XY[] { new(57, 38), new(60, 38), new(60, 45) };
            var block = cmd.Block with { AxisPath = path, BoardPath = [new(20, 20), new(23, 20), new(23, 27)], Length = 10 };
            card.StartBlock(cmd with { Block = block });
            path[1] = new(250, 100); // 下发后修改源数组不应改变虚拟轨迹。
            bool leg1 = false, leg2 = false;
            for (int i = 0; i < 2000 && !leg2; i++)
            {
                clock.Advance();
                var s = card.ReadSnapshot();
                if (s.Stage != MotionStage.Cutting) continue;
                double d = 10 * s.Progress;
                Near(57 + Math.Min(3, d), s.Position.X);
                Near(38 + Math.Max(0, d - 3), s.Position.Y);
                Near(-1, s.Position.Z);
                leg1 |= d is > 0 and < 3;
                leg2 |= d is > 5 and < 10;
            }
            Check(leg1 && leg2);
            var cutting = card.ReadSnapshot();
            card.RequestStop();
            clock.Advance(10000);
            var stopped = card.ReadSnapshot();
            Check(stopped.Stage == MotionStage.Aborted && stopped.Position == cutting.Position);
            Near(cutting.Progress, stopped.Progress);
            Reject<InvalidOperationException>(() => card.StartBlock(cmd with { BlockIndex = 1, CommandId = Guid.NewGuid() }));
        });
    }
}
