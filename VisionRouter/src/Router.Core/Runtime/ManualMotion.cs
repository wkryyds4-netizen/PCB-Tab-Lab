namespace Router.Core;

// Zero is deliberately undefined. A missing action in a pipe request must never cause motion.
public enum ManualAction { Home = 1, JogX, JogY, JogZ, LosePermit, RestorePermit, LoseReference }

/// <summary>One atomic simulated operation. Step is a signed distance in mm, zero for non-jog actions.</summary>
public sealed record class ManualCommand(ManualAction Action, double Step = 0);

/// <summary>Buffered counts unsent commands, excluding the active block. Positions are in mm.</summary>
public sealed record class ManualStatus(XYZ Position, bool Homed, bool Permit, bool CanManual, bool CanStart,
    int Buffered, int Capacity, int PeakBuffered, string Message);

public sealed partial class CycleController
{
    private const double ManualClearance = 8;
    private const int PrefetchCapacity = 4;
    private readonly Queue<MotionCommand> _pending = new(PrefetchCapacity);
    private int _peakBuffered;
    private bool _homed = true, _permit = true;

    public ManualStatus ManualState
    {
        get { lock (_gate) return ReadManualState(); }
    }

    private bool CanManual => !_disposed && _worker == null && !_isolating && !_needsIsolation &&
        _state is { Phase: Phase.Ready, Connected: true, Spindle: false, Suction: false, Clamped: false };

    private string? StartInhibit()
    {
        if (!CanManual) return "仅在控制器就绪且无在途任务时允许操作。";
        if (!_permit) return "仿真运行许可已撤销，请先恢复许可。";
        if (!_homed) return "轴参考已丢失，请重新回零。";
        if (_state.Position.Z < ManualClearance) return "Z 低于手动净空，请升至 8 mm 或回零后再启动。";
        return null;
    }

    private ManualStatus ReadManualState() => new(_state.Position, _homed && _state.Connected,
        _permit && _state.Connected, CanManual, StartInhibit() == null, _pending.Count, PrefetchCapacity,
        _peakBuffered, _state.Message);

    public ManualStatus Manual(ManualCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!CanManual) throw new InvalidOperationException("请结束当前任务并复位，仅就绪状态允许手动操作。");
            var action = command.Action;
            bool jog = action is ManualAction.JogX or ManualAction.JogY or ManualAction.JogZ;
            if (!Enum.IsDefined(action) || (!jog && command.Step != 0))
                throw new InvalidDataException("手动操作或参数无效。");

            string message;
            XYZ position = _state.Position;
            switch (action)
            {
                case ManualAction.LosePermit:
                    _permit = false;
                    message = "仿真运行许可已撤销，回零、点动和自动启动均已锁定。";
                    break;
                case ManualAction.RestorePermit:
                    _permit = true;
                    message = "已恢复仿真运行许可，未执行运动。";
                    break;
                case ManualAction.LoseReference:
                    _homed = false;
                    message = "轴参考已丢失，显示最后位置。请重新回零。";
                    break;
                case ManualAction.Home:
                    if (!_permit) throw new InvalidOperationException("无仿真运行许可，不能回零。");
                    position = new(0, 0, ManualClearance);
                    _homed = true;
                    message = "仿真三轴回零完成，Z 停在 8 mm 手动净空。";
                    break;
                default:
                    if (!_permit || !_homed) throw new InvalidOperationException(StartInhibit());
                    position = Jog(position, action, command.Step);
                    message = $"{action.ToString()[^1]} 轴已点动 {command.Step:+0.00;-0.00} mm，仿真轴已停稳。";
                    break;
            }
            _state = _state with { Position = position, Message = message };
            return ReadManualState();
        }
    }

    private static XYZ Jog(XYZ p, ManualAction axis, double step)
    {
        if (Math.Abs(step) is not (0.01 or 0.1 or 1 or 5 or 10))
            throw new InvalidDataException("点动步距仅允许 ±0.01、0.1、1、5 或 10 mm。");
        if (axis != ManualAction.JogZ && p.Z < ManualClearance)
            throw new InvalidOperationException("Z 低于 8 mm 手动净空，只允许升降或回零。");
        double Move(double value, double min, double max, string name)
        {
            double target = Math.Round(value + step, 2);
            if (target < min || target > max)
                throw new InvalidOperationException($"{name} 轴目标 {target:F2} mm 超出行程 {min}～{max} mm，位置未改变。");
            return target;
        }
        return axis switch
        {
            ManualAction.JogX => p with { X = Move(p.X, 0, 320, "X") },
            ManualAction.JogY => p with { Y = Move(p.Y, 0, 220, "Y") },
            ManualAction.JogZ => p with { Z = Move(p.Z, -5, 30, "Z") },
            _ => throw new InvalidDataException("点动轴无效。")
        };
    }

    // Called under the controller gate. Prefetch is host-only and never starts a card command.
    private MotionCommand NextCommand(Guid session, string runId, RunPlan plan)
    {
        CheckStop();
        var r = plan.Recipe;
        int next = _state.Completed + _pending.Count;
        while (_pending.Count < PrefetchCapacity && next < plan.Blocks.Length)
        {
            _pending.Enqueue(new(session, runId, next, Guid.NewGuid(), plan.Hash, plan.Blocks[next],
                r.Feed, r.CutZ, r.ClearanceZ));
            next++;
        }
        _peakBuffered = Math.Max(_peakBuffered, _pending.Count);
        return _pending.Peek();
    }
}
