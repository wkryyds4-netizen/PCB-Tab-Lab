using System.Collections.Concurrent;
using VisionMotion.Platform;
namespace Router.Core;

/// <summary>
/// One worker owns one simulated card for one run. Only snapshot changes, command admission
/// and operator requests share the gate. Planning and synchronous journal I/O run outside it.
/// </summary>
public sealed partial class CycleController : ICycle
{
    // A reset or a second controller in this process must not revive a consumed review.
    private static readonly ConcurrentDictionary<Guid, byte> UsedReviewIds = new();
    private readonly object _gate = new();
    private readonly Action<RunEvent>? _write;
    private readonly double _timeScale;
    private readonly ModuleCatalog _modules;
    private MachineSnapshot _state = Ready();
    private Thread? _worker;
    private bool _stop, _disposed, _needsIsolation, _isolating;

    private sealed class CycleFault(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    public CycleController(Action<RunEvent>? write = null, double timeScale = 1, string? unfinishedRunId = null,
        ModuleCatalog? modules = null)
    {
        if (!double.IsFinite(timeScale) || timeScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeScale), "仿真倍率必须为有限正数。");
        _write = write;
        _timeScale = timeScale;
        _modules = modules ?? RouterModules.Default;
        if (!string.IsNullOrWhiteSpace(unfinishedRunId))
        {
            _needsIsolation = true;
            _state = _state with
            {
                Phase = Phase.Unknown, RunId = unfinishedRunId, FaultCode = "M401",
                Connected = false, Spindle = null, Suction = null, Clamped = null,
                Message = "检测到未结束的运行，旧板待判。请隔离旧板后复位，禁止续切。"
            };
        }
    }

    private static MachineSnapshot Ready() => new(Phase.Ready, "", 0, -1, 0, new(0, 0, ManualClearance),
        false, true, false, false, false, "仿真就绪，请选择配方并启动。", "", null);

    public MachineSnapshot Snapshot
    {
        get
        {
            MachineSnapshot state;
            lock (_gate) state = _state;
            // Contract records contain arrays. Never lend writable plan buffers to UI or journal.
            if (state.Plan is not { } plan) return state;
            var copy = plan with
            {
                Recipe = RecipeStore.Clone(plan.Recipe),
                Alignment = plan.Alignment with { Measured = [.. plan.Alignment.Measured] },
                Blocks = plan.Blocks.Select(b => b with
                {
                    BoardPath = [.. b.BoardPath], AxisPath = [.. b.AxisPath]
                }).ToArray()
            };
            return state with { Plan = copy };
        }
    }

    public void Start(Recipe recipe, Scenario scenario) => Start(recipe, scenario, null);

    public void Start(Recipe recipe, Scenario scenario, ManualReview? review)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_state.Phase != Phase.Ready)
                throw new InvalidOperationException("当前状态不能启动，请先结束任务并复位为新板。");
            if (StartInhibit() is string reason) throw new InvalidOperationException(reason);
            if (!Enum.IsDefined(scenario)) throw new ArgumentOutOfRangeException(nameof(scenario));
            var frozen = RecipeStore.Clone(recipe);
            var input = review == null ? null : ManualMarks.Freeze(review);
            if (input != null && input.ReviewId != Guid.Empty && !UsedReviewIds.TryAdd(input.ReviewId, 0))
                throw new InvalidOperationException("此复核号已用于其他任务，请重新复核当前板。");
            string runId = Guid.NewGuid().ToString("N");
            _stop = false;
            _peakBuffered = 0;
            _state = _state with
            {
                Phase = Phase.Locating, RunId = runId, Clamped = true,
                Message = input == null ? "模拟装夹完成，正在识别三个 Mark。" : "模拟装夹完成，正在核验人工复核记录。"
            };
            _worker = new Thread(() => Run(runId, frozen, scenario, input)) { IsBackground = true, Name = "Router.Simulation" };
            _worker.Start();
        }
    }

    public void RequestPause()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_worker == null || _stop || _state.Phase == Phase.Paused) return;
            _state = _state with { PauseRequested = true, Message = "已请求暂停，等待净空停稳。" };
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_state.Phase != Phase.Paused || _stop)
                throw new InvalidOperationException("只有块间暂停的任务可以继续。");
            _state = _state with { Phase = Phase.Preparing, Message = "正在复核下一块的执行条件。" };
            Monitor.PulseAll(_gate);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_worker != null) SignalStop();
        }
    }

    private void SignalStop()
    {
        _stop = true;
        _pending.Clear();
        _state = _state with { PauseRequested = false, Message = "已请求终止，等待仿真卡响应。" };
        Monitor.PulseAll(_gate);
    }

    public void Reset()
    {
        string id;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_worker != null || _isolating)
                throw new InvalidOperationException("任务或隔离记录尚未结束，不能复位。");
            if (_state.Phase == Phase.Ready) return; // Do not bypass a manual inhibit or silently move the axes.
            if (!_needsIsolation)
            {
                _state = Ready();
                return;
            }
            _isolating = true;
            id = _state.RunId;
        }
        // Do not close an interrupted run just because the application was reopened.
        try
        {
            Write(id, "RUN_UNKNOWN", "已显式隔离未决旧板，结果待判，禁止续切。");
            lock (_gate)
            {
                _needsIsolation = _isolating = false;
                _state = Ready();
            }
        }
        catch (CycleFault error)
        {
            lock (_gate)
            {
                _isolating = false;
                _state = _state with { FaultCode = error.Code, Message = error.Message };
            }
            throw new InvalidOperationException(error.Message, error);
        }
    }

    private void Run(string id, Recipe recipe, Scenario scenario, ManualReview? review)
    {
        try
        {
            Write(id, "RUN_START", $"启动仿真 {recipe.Name} v{recipe.Revision}，场景 {scenario}。" +
                (review == null ? "" : $"待核验复核号 {review.ReviewId}。"));
            Delay(700);
            var process = _modules.Create<IProcessModule<Recipe, Alignment, RunPlan>>(
                scenario == Scenario.MarkMismatch ? RouterModules.RoutingFault : RouterModules.Routing);
            var alignment = review == null
                ? process.Locate(recipe)
                : ManualMarks.Verify(recipe, scenario, review, message => Write(id, "MANUAL_REVIEW", message));
            lock (_gate)
                _state = _state with { Phase = Phase.Checking, Message = "正在编译刀路并检查行程与禁区。" };
            Delay(400);
            var plan = ToolpathEditor.CheckPlan(process.Compile(recipe, alignment));
            RunPlanOnCard(id, plan, scenario);
            Finish(id, Phase.Completed, "RUN_COMPLETE", "全部切削块已退出并停稳，仿真完成。");
        }
        catch (OperationCanceledException)
        {
            Finish(id, Phase.Stopped, "RUN_STOP", "仿真已终止，旧板待判，禁止续切。");
        }
        catch (CycleFault fault)
        {
            bool lost = fault.Code == "M401";
            Finish(id, lost ? Phase.Unknown : Phase.Faulted, lost ? "RUN_UNKNOWN" : "RUN_FAULT",
                fault.Message, fault.Code);
        }
        catch (InvalidDataException error)
        {
            Phase phase;
            lock (_gate) phase = _state.Phase;
            Finish(id, Phase.Faulted, "RUN_FAULT", error.Message, phase == Phase.Locating ? "V101" : "G102");
        }
        catch (Exception error)
        {
            Finish(id, Phase.Unknown, "RUN_UNKNOWN", $"仿真执行状态无法确认，{error.Message}", "M401");
        }
    }

    private void RunPlanOnCard(string id, RunPlan plan, Scenario scenario)
    {
        var r = plan.Recipe;
        XYZ origin;
        lock (_gate)
        {
            CheckStop();
            if (!_homed || !_permit || !_state.Connected || _state.Clamped != true ||
                _state.Position.Z < ManualClearance)
                throw new CycleFault("P203", "自动运行许可或仿真轴参考无效。");
            // Retain the manual X/Y position. Set the new panel's simulated clearance before traversing.
            origin = _state.Position with { Z = r.ClearanceZ };
        }
        var factory = _modules.Create<ISimulationCardFactory>(RouterModules.VirtualAxes);
        using var card = factory.Create(origin, _timeScale,
            scenario is Scenario.LinkLost or Scenario.SuctionLost or Scenario.ToolBroken);
        var session = card.Open();
        if (!session.Simulated || !session.LinearXY || !session.IndependentZ || !session.SettledFeedback)
            throw new InvalidOperationException("只允许具有完整反馈能力的仿真卡。");
        lock (_gate)
        {
            CheckStop();
            _state = _state with
            {
                Phase = Phase.Preparing, Plan = plan, Position = card.ReadSnapshot().Position,
                Spindle = true, Suction = true, Message = "预检通过，准备模拟主轴和吸尘。"
            };
        }
        Write(id, "PLAN_READY", $"定位检查误差 {plan.Alignment.CheckError:F4} mm，计划 {plan.Hash}。");
        Delay(450);
        for (int i = 0; i < plan.Blocks.Length; i++)
        {
            MotionCommand cmd;
            lock (_gate)
            {
                cmd = NextCommand(session.Id, id, plan);
                CheckBoundary(plan);
            }
            var block = cmd.Block;
            Write(id, "BLOCK_INTENT", $"准备执行 {block.Id}，会话 {session.Id:N}，命令 {cmd.CommandId:N}。", i);
            lock (_gate)
            {
                // Stop and pause can arrive even while the durable intent is being written.
                CheckBoundary(plan);
                if (cmd.BlockIndex != i || i != _state.Completed || cmd.SessionId != session.Id ||
                    cmd.RunId != id || cmd.PlanHash != plan.Hash || !ReferenceEquals(_pending.Peek(), cmd))
                    throw new CycleFault("M401", "预取命令与当前任务或块序不一致。");
                card.StartBlock(cmd);
                _pending.Dequeue();
                _state = _state with { ActiveIndex = i, BlockProgress = 0, Message = $"正在移至 {block.Id} 起点。" };
            }
            try
            {
                Follow(card, cmd, scenario);
            }
            catch (OperationCanceledException)
            {
                card.RequestStop();
                var last = card.ReadSnapshot();
                lock (_gate) _state = _state with { Position = last.Position, BlockProgress = last.Progress };
                throw;
            }
            Write(id, "BLOCK_DONE", $"{block.Id} 已退至净空并停稳，命令 {cmd.CommandId:N}。", i);
            lock (_gate)
            {
                _state = _state with
                {
                    Phase = Phase.Preparing, ActiveIndex = -1, Completed = i + 1, BlockProgress = 0,
                    Message = $"{block.Id} 已完成。"
                };
                CheckStop();
            }
        }
    }

    private void CheckBoundary(RunPlan plan)
    {
        CheckStop();
        while (_state.PauseRequested)
        {
            _state = _state with
            {
                Phase = Phase.Paused, PauseRequested = false, Message = "已在净空停稳，等待继续。"
            };
            while (_state.Phase == Phase.Paused && !_stop) Monitor.Wait(_gate);
            CheckStop();
        }
        if (!_permit || !_homed)
            throw new CycleFault("P203", "运行许可或轴参考失效。");
        if (!_state.Connected || _state.Clamped != true || _state.Spindle != true || _state.Suction != true
            || _state.Plan != plan || _state.Position.Z != plan.Recipe.ClearanceZ || _state.ActiveIndex != -1)
            throw new CycleFault("M401", "未能确认仿真卡、计划、工艺反馈和净空位置。");
    }

    private void Follow(IMotionCard card, MotionCommand cmd, Scenario scenario)
    {
        long sequence = 0;
        while (true)
        {
            var sample = card.ReadSnapshot();
            if (sample.SessionId != cmd.SessionId || sample.CommandId != cmd.CommandId || sample.Sequence <= sequence)
                throw new CycleFault("M401", "仿真卡回执与在途命令不符。");
            sequence = sample.Sequence;
            (Phase phase, string text) = sample.Stage switch
            {
                MotionStage.Approaching => (Phase.Preparing, "净空移位"),
                MotionStage.Plunging => (Phase.Preparing, "进刀"),
                MotionStage.Cutting => (Phase.Cutting, "切削"),
                MotionStage.Retracting => (Phase.Retracting, "退刀"),
                MotionStage.PathEnded or MotionStage.Settled => (Phase.Retracting, "确认停稳"),
                _ => throw new CycleFault("M401", "无法确认仿真卡执行状态。")
            };
            lock (_gate)
            {
                CheckStop();
                _state = _state with
                {
                    Phase = phase, Position = sample.Position, BlockProgress = sample.Progress,
                    Message = _state.PauseRequested ? "已请求暂停，等待当前块退出并停稳。" : $"{cmd.Block.Id} · {text}"
                };
            }
            if (sample.Progress >= 0.5)
            {
                if (scenario == Scenario.LinkLost)
                    throw new CycleFault("M401", "模拟板卡失联，位置仅为最后一次反馈，执行结果未知。");
                if (scenario is Scenario.SuctionLost or Scenario.ToolBroken)
                {
                    card.RequestStop();
                    throw scenario == Scenario.SuctionLost
                        ? new CycleFault("P202", "模拟吸尘失效，已中断切削。")
                        : new CycleFault("T301", "模拟断刀，已中断切削。");
                }
            }
            if (sample.Stage == MotionStage.Settled)
            {
                var end = cmd.Block.AxisPath[^1];
                if (sample.QueueEmpty != true || sample.Progress != 1 || sample.Position != new XYZ(end.X, end.Y, cmd.ClearanceZ))
                    throw new CycleFault("M401", "未取得完整的退出停稳证据。");
                return;
            }
            Delay(15);
        }
    }

    private void CheckStop()
    {
        if (_stop) throw new OperationCanceledException();
    }

    private void Delay(int simulatedMilliseconds)
    {
        lock (_gate)
        {
            CheckStop();
            Monitor.Wait(_gate, (int)Math.Clamp(Math.Ceiling(simulatedMilliseconds / _timeScale), 1, int.MaxValue));
            CheckStop();
        }
    }

    private void Write(string id, string code, string message, int block = -1)
    {
        try { _write?.Invoke(new(DateTimeOffset.UtcNow, id, code, message, block)); }
        catch (Exception error) { throw new CycleFault("D601", $"无法写入 {code}，{error.Message}"); }
    }

    private void Finish(string id, Phase phase, string code, string message, string fault = "")
    {
        int active;
        lock (_gate)
        {
            _pending.Clear();
            active = _state.ActiveIndex;
        }
        if (fault.Length > 0) message = $"{fault} {message} 旧板待判，禁止续切。";
        bool unknown = phase == Phase.Unknown;
        bool unrecorded = false;
        try { Write(id, code, message, active); }
        catch (CycleFault error)
        {
            unrecorded = true;
            if (!unknown) phase = Phase.Faulted;
            fault = error.Code;
            message = $"D601 {error.Message} 终态未确认，旧板待判。";
        }
        lock (_gate)
        {
            _state = _state with
            {
                Phase = phase, Message = message, FaultCode = fault, PauseRequested = false,
                Connected = !unknown, Spindle = unknown ? null : false, Suction = unknown ? null : false,
                Clamped = unknown ? null : phase != Phase.Completed
            };
            _needsIsolation = unrecorded;
            _worker = null;
        }
    }

    public void Dispose()
    {
        Thread? worker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _worker;
            if (worker != null) SignalStop();
        }
        if (worker != null && worker != Thread.CurrentThread) worker.Join();
    }
}
