using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Reflection;
using Router.Core;

namespace Router.Desktop;

internal enum Intent { Poll, Start, Pause, Resume, Stop, Reset, Manual, Exit }
internal sealed record Request(Intent Action, Recipe? Recipe = null, Scenario Scenario = Scenario.Normal, ManualReview? Review = null, ManualCommand? Manual = null);
internal sealed record Reply(MachineSnapshot Snapshot, RunEvent[] Events, string? Error = null, ManualStatus? Manual = null);

/// <summary>Owns the simulator in a separate process. Only the UI process accepts pipe connections.</summary>
internal static class EngineHost
{
    internal static int Run(string id, string root, bool test)
    {
        try
        {
            using var channel = new NamedPipeClientStream(".", id, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            channel.Connect(8000);
            using var input = new StreamReader(channel, Encoding.UTF8, leaveOpen: true);
            using var output = new StreamWriter(channel, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            var log = new RunJournal(root);
            var production = new ProductionStore(root);
            RunPlan? archived = null;
            var events = new ConcurrentQueue<RunEvent>();
            CycleController? owner = null;
            using var engine = owner = new CycleController(e =>
            {
                if (e.Code == "PLAN_READY")
                {
                    archived = owner?.Snapshot.Plan ?? throw new InvalidDataException("运行计划缺失。");
                    log.SavePlan(e.RunId, archived);
                }
                log.Append(e);
                production.Record(e, e.Code is "PLAN_READY" or "BLOCK_DONE" ? archived : null);
                events.Enqueue(e);
            }, test ? 8 : 1, log.UnfinishedRunId());
            string? sentPlan = null;
            try
            {
                while (input.ReadLine() is string line)
                {
                    var q = JsonSerializer.Deserialize<Request>(line) ?? throw new InvalidDataException();
                    if (q.Action == Intent.Exit) break;
                    string? error = null;
                    try
                    {
                        switch (q.Action)
                        {
                            case Intent.Start:
                                var recipe = q.Recipe ?? throw new InvalidDataException("缺少配方");
                                if (engine.Snapshot.Phase != Phase.Ready) throw new InvalidOperationException("当前任务尚未复位。");
                                production.EnsureCapacity(recipe);
                                engine.Start(recipe, q.Scenario, q.Review);
                                break;
                            case Intent.Manual:
                                engine.Manual(q.Manual ?? throw new InvalidDataException("缺少手动操作。"));
                                break;
                            case Intent.Pause: engine.RequestPause(); break;
                            case Intent.Resume: engine.Resume(); break;
                            case Intent.Stop: engine.Stop(); break;
                            case Intent.Reset: engine.Reset(); break;
                            case Intent.Poll: break;
                            default: throw new InvalidOperationException("不支持的请求");
                        }
                    }
                    catch (Exception ex) { error = ex.Message; }
                    var s = engine.Snapshot;
                    if (s.Plan != null && sentPlan == s.RunId) s = s with { Plan = null };
                    else if (s.Plan != null) sentPlan = s.RunId;
                    var batch = new List<RunEvent>();
                    while (events.TryDequeue(out var e)) batch.Add(e);
                    output.WriteLine(JsonSerializer.Serialize(new Reply(s, batch.ToArray(), error, engine.ManualState)));
                }
            }
            finally { engine.Stop(); }
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(root, "engine-error.txt"), ex.ToString()); } catch { }
            return 1;
        }
    }
}

internal sealed class MachineLink : IDisposable
{
    private readonly NamedPipeServerStream _channel;
    private readonly Process _process;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _exclusive = new(1);
    private bool _disposed;
    private string? _lastId;
    private RunPlan? _lastPlan;

    public MachineLink(string id, bool testing)
    {
        _channel = new NamedPipeServerStream(id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("找不到工作站进程。");
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--engine");
        start.ArgumentList.Add(id);
        start.ArgumentList.Add(testing ? "test" : "local");
        _process = Process.Start(start) ?? throw new IOException("无法启动仿真服务。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        _channel.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
        _reader = new StreamReader(_channel, Encoding.UTF8, leaveOpen: true);
        _writer = new StreamWriter(_channel, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    }

    public async Task<Reply> Exchange(Request request)
    {
        await _exclusive.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _writer.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), limit.Token).ConfigureAwait(false);
            var line = await _reader.ReadLineAsync(limit.Token).ConfigureAwait(false);
            var result = line == null ? throw new EndOfStreamException("控制进程已退出。")
                : JsonSerializer.Deserialize<Reply>(line) ?? throw new InvalidDataException("控制快照无效。");
            if (_lastId != result.Snapshot.RunId) _lastPlan = null;
            _lastId = result.Snapshot.RunId;
            _lastPlan = result.Snapshot.Plan ?? _lastPlan;
            return result with { Snapshot = result.Snapshot with { Plan = _lastPlan } };
        }
        catch { _channel.Dispose(); throw; } // no retry when a command result is ambiguous
        finally { _exclusive.Release(); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Dispose();
        _process.WaitForExit(2000);
        _process.Dispose();
    }
}
