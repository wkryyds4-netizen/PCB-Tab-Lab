namespace Router.Core;

/// <summary>Single-owner, in-memory motion model. All timing uses the supplied monotonic clock.</summary>
public sealed class VirtualMotionCard : IMotionCard
{
    private readonly TimeProvider _clock;
    private readonly double _timeScale;
    private readonly HashSet<Guid> _commandIds = [];
    private MotionSession? _session;
    private SimulatedTrajectory? _trajectory;
    private XYZ _position;
    private MotionStage _stage;
    private double _progress;
    private long _sequence;
    private long _started;
    private bool _disposed;

    // Pin a simulated incident to the same cut position even if polling skips a short segment.
    internal bool InterruptAtMidpoint { get; init; }
    // Accelerated desktop runs can reserve a sampling window. Standalone card timing is exact.
    internal bool KeepCutVisible { get; init; }

    public VirtualMotionCard(XYZ initial, double timeScale = 1, TimeProvider? clock = null)
    {
        if (!InTravel(new(initial.X, initial.Y)) || !(initial.Z is >= -5 and <= 30))
            throw new ArgumentOutOfRangeException(nameof(initial), "仿真初始位置超出行程。");
        if (!double.IsFinite(timeScale) || timeScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(timeScale), "仿真倍率必须为有限正数。");
        _position = initial;
        _timeScale = timeScale;
        _clock = clock ?? TimeProvider.System;
    }

    public MotionSession Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session != null) throw new InvalidOperationException("仿真卡已被当前会话独占。");
        return _session = new(Guid.NewGuid(), "SIM-XYZ", true, true, true, true);
    }

    private MotionSession Session
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _session ?? throw new InvalidOperationException("仿真卡尚未打开。");
        }
    }

    public void StartBlock(MotionCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.SessionId != Session.Id || _stage is not (MotionStage.Idle or MotionStage.Settled))
            throw new InvalidOperationException("会话不符或上个切削块尚未确认停稳。");
        var previous = _trajectory?.Command;
        if (command.CommandId == Guid.Empty || _commandIds.Contains(command.CommandId)
            || command.BlockIndex != _commandIds.Count || string.IsNullOrWhiteSpace(command.RunId)
            || string.IsNullOrWhiteSpace(command.PlanHash)
            || (previous != null && (previous.RunId != command.RunId || previous.PlanHash != command.PlanHash)))
            throw new InvalidOperationException("命令重复、块序错误或任务与当前计划不符。");
        if (!double.IsFinite(command.Feed) || command.Feed <= 0
            || !(command.CutZ is >= -5 and < 0) || !(command.ClearanceZ is > 0 and <= 30)
            || _position.Z != command.ClearanceZ)
            throw new InvalidDataException("进给、切深、净空或当前 Z 位置无效。");

        var trajectory = new SimulatedTrajectory(command, _position, KeepCutVisible ? _timeScale : 1);
        _started = _clock.GetTimestamp();
        _trajectory = trajectory;
        _commandIds.Add(command.CommandId);
        _progress = 0;
        _stage = MotionStage.Approaching;
    }

    public MotionFeedback ReadSnapshot()
    {
        var session = Session;
        Update();
        // The virtual queue is drained before Z reaches clearance.
        bool empty = _stage is MotionStage.Idle or MotionStage.Retracting or MotionStage.PathEnded
            or MotionStage.Settled or MotionStage.Aborted;
        return new(session.Id, ++_sequence, _clock.GetUtcNow(), _trajectory?.Command.CommandId,
            _stage, _position, _progress, empty);
    }

    public void RequestStop()
    {
        _ = Session;
        Update();
        _stage = MotionStage.Aborted; // Freeze in place. No automatic lift or restart.
    }

    private void Update()
    {
        if (_trajectory == null || _stage is MotionStage.Aborted or MotionStage.Settled) return;
        double elapsed = _clock.GetElapsedTime(_started).TotalSeconds * _timeScale;
        (_stage, _position, _progress) = _trajectory.Sample(elapsed, InterruptAtMidpoint);
    }

    public void Dispose() => _disposed = true;

    private static bool InTravel(XY p) => p.X is >= 0 and <= 320 && p.Y is >= 0 and <= 220;
}
