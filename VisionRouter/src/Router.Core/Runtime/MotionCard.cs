namespace Router.Core;

// One owner per session. Coordinates are axis targets in mm, feed in mm/s.
public sealed record MotionSession(Guid Id, string Model, bool Simulated, bool LinearXY,
    bool IndependentZ, bool SettledFeedback);

public sealed record MotionCommand(Guid SessionId, string RunId, int BlockIndex, Guid CommandId,
    string PlanHash, CutBlock Block, double Feed, double CutZ, double ClearanceZ);

public enum MotionStage { Idle, Approaching, Plunging, Cutting, Retracting, PathEnded, Settled, Aborted, Unknown }

public sealed record MotionFeedback(Guid SessionId, long Sequence, DateTimeOffset SampledAt,
    Guid? CommandId, MotionStage Stage, XYZ Position, double Progress, bool? QueueEmpty);

/// <summary>
/// Serialized calls only. StartBlock may start execution immediately. A timeout leaves the result
/// unknown. Neither an empty queue nor a successful return proves physical standstill.
/// </summary>
public interface IMotionCard : IDisposable
{
    MotionSession Open();
    MotionFeedback ReadSnapshot();
    void StartBlock(MotionCommand command);
    void RequestStop();
}

/// <summary>Reserved integration point. No driver, probing, output or simulation fallback.</summary>
public sealed class VendorMotionCard : IMotionCard
{
    private static Exception Unavailable() => new NotSupportedException("未接入厂商 SDK，实卡功能未开放。");
    public MotionSession Open() => throw Unavailable();
    public MotionFeedback ReadSnapshot() => throw Unavailable();
    public void StartBlock(MotionCommand command) => throw Unavailable();
    public void RequestStop() => throw Unavailable();
    public void Dispose() { }
}
