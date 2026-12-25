namespace Router.Core;

// Public geometry uses mm, angles in degrees, positive CCW. Board origin at lower left.
public readonly record struct XY(double X, double Y);
public readonly record struct XYZ(double X, double Y, double Z);
public enum GeometryKind { Line, Arc, UShape }
public enum ToolProfile { Flat, UGroove }
public enum OffsetSide { Center, KeepLeft, KeepRight }
// Center is the arc center for Arc and the original third teaching point for UShape.
public sealed record Feature(string Id, XY From, XY To, GeometryKind Kind = GeometryKind.Line,
    OffsetSide Side = OffsetSide.Center, XY? Center = null, bool Clockwise = false);
public sealed record KeepOut(string Id, double X, double Y, double Width, double Height, double TopZ);
// Camera angle is measured counterclockwise after reversing the image row direction.
public sealed record MachineCalibration(double MmPerPixel, XY CameraOffset, XY ToolOffset, double CameraAngleDeg = 0)
{
    public static MachineCalibration Default { get; } = new(0.01, new(15, -4), new(3, 2));
}
public sealed record Recipe(string Name, int Revision, double Width, double Height, XY[] Marks,
    Feature[] Features, double ToolDiameter, double Feed, double CutZ, double ClearanceZ,
    KeepOut[] Obstacles, int SchemaVersion = 1, ToolProfile Tool = ToolProfile.Flat,
    MachineCalibration? Calibration = null, int PanelIndex = 0);
public sealed record Alignment(double AngleDeg, XY Translation, double CheckError, XY[] Measured,
    MachineCalibration? Calibration = null, int PanelIndex = 0);
public sealed record CutBlock(string Id, XY[] BoardPath, XY[] AxisPath, double Length);
public sealed record RunPlan(Recipe Recipe, Alignment Alignment, CutBlock[] Blocks, string Hash);
public enum Scenario { Normal, MarkMismatch, LinkLost, SuctionLost, ToolBroken }
public enum Phase { Ready, Locating, Checking, Preparing, Cutting, Retracting, Paused, Completed, Stopped, Faulted, Unknown }
public sealed record RunEvent(DateTimeOffset Time, string RunId, string Code, string Message, int BlockIndex = -1);
public sealed record MachineSnapshot(Phase Phase, string RunId, int Completed, int ActiveIndex,
    double BlockProgress, XYZ Position, bool PauseRequested, bool Connected, bool? Spindle,
    bool? Suction, bool? Clamped, string Message, string FaultCode, RunPlan? Plan);
public interface ICycle : IDisposable
{
    MachineSnapshot Snapshot { get; }
    void Start(Recipe recipe, Scenario scenario);
    void RequestPause();
    void Resume();
    void Stop();
    void Reset();
}
