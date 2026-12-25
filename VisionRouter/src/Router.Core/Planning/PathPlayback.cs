namespace Router.Core;

public sealed record PlaybackPoint(int Index, MotionStage Stage, XYZ Position, double CutProgress, double Seconds);

/// <summary>Read-only path player. Time starts at the first XY entry at clearance, excluding homing and localization.</summary>
public sealed class PathPlayback
{
    private readonly SimulatedTrajectory[] _lines;
    private readonly double[] _starts;
    public double Duration { get; }
    public double CutLength { get; }
    public double TransferLength { get; }

    public PathPlayback(RunPlan plan)
    {
        if (plan.Blocks.Length == 0) throw new InvalidDataException("计划无切削块。");
        var recipe=plan.Recipe;
        _lines=new SimulatedTrajectory[plan.Blocks.Length];
        _starts=new double[plan.Blocks.Length];
        var from=plan.Blocks[0].AxisPath[0];
        for(int i=0;i<_lines.Length;i++)
        {
            var block=plan.Blocks[i];
            var first=block.AxisPath[0];
            var origin=new XYZ(from.X,from.Y,recipe.ClearanceZ);
            var path=new MotionCommand(Guid.Empty,"preview",i,Guid.Empty,plan.Hash,block,recipe.Feed,recipe.CutZ,recipe.ClearanceZ);
            _starts[i]=Duration;
            _lines[i]=new SimulatedTrajectory(path,origin,1);
            Duration+=_lines[i].Duration;
            CutLength+=block.Length;
            TransferLength+=Math.Sqrt(Math.Pow(first.X-from.X,2)+Math.Pow(first.Y-from.Y,2));
            from=block.AxisPath[^1];
        }
    }

    public double CutStart(int index)=>_starts[index]+_lines[index].BeginCut;
    public double CutDuration(int index)=>_lines[index].CutDuration;

    public PlaybackPoint At(double seconds)
    {
        if(!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        var t=Math.Clamp(seconds,0,Duration);
        int index=Array.BinarySearch(_starts,t);
        if(index<0) index=~index-1;
        var (stage,position,progress)=_lines[index].Sample(t,false,_starts[index]);
        return new(index,t==Duration?MotionStage.Settled:stage,position,progress,t);
    }
}
