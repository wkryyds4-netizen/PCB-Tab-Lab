using System.Collections.Concurrent;
using System.Diagnostics;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private sealed class CycleProbe : IDisposable
    {
        private readonly ConcurrentQueue<RunEvent> _events = new();
        public ICycle Cycle { get; }
        public MachineSnapshot State => Cycle.Snapshot;
        public RunEvent[] Events => _events.ToArray();

        public CycleProbe(Action<ICycle, RunEvent>? onEvent = null, string? unfinished = null)
        {
            Cycle = new CycleController(e =>
            {
                onEvent?.Invoke(Cycle!, e);
                _events.Enqueue(e); // 仅统计写入成功的事件，故障注入的写入尝试不能算已落账。
            }, timeScale: 20, unfinishedRunId: unfinished);
        }

        public MachineSnapshot AwaitPhase(Phase expected, Func<MachineSnapshot, bool>? when = null)
        {
            var start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(8))
            {
                var snapshot = State;
                if (snapshot.Phase == expected && (when == null || when(snapshot)))
                    return snapshot;
                if (snapshot.Phase is Phase.Completed or Phase.Unknown or Phase.Faulted or Phase.Stopped)
                    break;
                Thread.Sleep(10);
            }
            var last = State;
            throw new InvalidOperationException(
                $"等待 {expected} 时处于 {last.Phase}  {last.FaultCode}  {last.Message}" +
                Environment.NewLine + string.Join(" → ", Events.Select(e => $"{e.Code}[{e.BlockIndex}]")));
        }

        public void Dispose() => Cycle.Dispose();
    }
}
