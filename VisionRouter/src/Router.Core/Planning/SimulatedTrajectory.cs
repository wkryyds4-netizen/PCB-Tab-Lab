namespace Router.Core;

// Shared deterministic interpolation math only. Has no access to a motion session.
internal sealed class SimulatedTrajectory
{
    private static bool InTravel(XY p) => p.X is >= 0 and <= 320 && p.Y is >= 0 and <= 220;
    private static double Distance(XY a, XY b) =>
        Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    internal double Duration => _approach + _plunge + _cut + _retract + SettleTime;
    internal double BeginCut => _approach + _plunge;
    internal double CutDuration => _cut;

    public MotionCommand Command { get; }
    private readonly XY _origin;
    private readonly XY[] _path;
    private readonly double[] _distance;
    private readonly double _approach, _plunge, _cut, _retract;
    private const double SettleTime = 0.15;

    public SimulatedTrajectory(MotionCommand command, XYZ origin, double displayScale)
    {
        if (command.Block?.AxisPath is not { Length: >= 2 } path)
            throw new InvalidDataException("切削块缺少有效轴轨迹。");
        Command = command;
        _origin = new(origin.X, origin.Y);
        _path = [.. path];
        _distance = new double[_path.Length];
        for (int i = 0; i < _path.Length; i++)
        {
            if (!InTravel(_path[i])) throw new InvalidDataException("轴轨迹超出仿真行程。");
            if (i == 0) continue;
            double length = Distance(_path[i - 1], _path[i]);
            if (length <= 0) throw new InvalidDataException("切削块包含零长度段。");
            _distance[i] = _distance[i - 1] + length;
        }

        // Illustrative speeds in mm/s for the desktop demo only.
        _approach = Distance(_origin, _path[0]) / 125;
        _plunge = (command.ClearanceZ - command.CutZ) / 16;
        _cut = _distance[^1] / command.Feed;
        _retract = (command.ClearanceZ - command.CutZ) / 20;
        if (!double.IsFinite(_cut) || _cut <= 0)
            throw new InvalidDataException("切削时间无效。");
        // A short cut at 20x can be shorter than a single Windows polling interval.
        // Keep up to 50 ms observable without ever making a cut longer than its 1x run.
        if (displayScale > 1) _cut = Math.Max(_cut, Math.Min(0.05, _cut) * displayScale);
    }

    public (MotionStage, XYZ, double) Sample(double seconds, bool interrupt, double start = 0)
    {
        double top = Command.ClearanceZ, bottom = Command.CutZ;
        // Compare the same timestamps the seek bar uses. Repeated subtraction can turn an
        // exact cut start into a point just before the start due to rounding.
        double plungeStart = start + _approach, cutStart = start + BeginCut, cutEnd = cutStart + _cut;
        if (seconds < plungeStart)
            return (MotionStage.Approaching, Interpolate(_origin, _path[0], (seconds - start) / _approach, top), 0);
        if (seconds < cutStart)
            return (MotionStage.Plunging, new(_path[0].X, _path[0].Y, top + (bottom - top) * (seconds - plungeStart) / _plunge), 0);
        if (seconds < cutEnd || interrupt)
        {
            double fraction = Math.Min((seconds - cutStart) / _cut, interrupt ? 0.5 : 1);
            double distance = fraction * _distance[^1];
            int i = Array.BinarySearch(_distance, distance);
            i = i < 0 ? ~i : Math.Max(1, i);
            double local = (distance - _distance[i - 1]) / (_distance[i] - _distance[i - 1]);
            return (MotionStage.Cutting, Interpolate(_path[i - 1], _path[i], local, bottom), fraction);
        }
        var end = _path[^1];
        if (seconds < cutEnd + _retract)
            return (MotionStage.Retracting, new(end.X, end.Y, bottom + (top - bottom) * (seconds - cutEnd) / _retract), 1);
        var stage = seconds < start + Duration ? MotionStage.PathEnded : MotionStage.Settled;
        return (stage, new(end.X, end.Y, top), 1);
    }

    private static XYZ Interpolate(XY a, XY b, double f, double z) =>
        new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f, z);
}
