using VisionMotion.Platform;
using RouterProcess = VisionMotion.Platform.IProcessModule<Router.Core.Recipe, Router.Core.Alignment, Router.Core.RunPlan>;

namespace Router.Core;

/// <summary>Only this composition root selects concrete implementations. No file can select a motion driver.</summary>
public static class RouterModules
{
    public const string Routing = "pcb.routing";
    public const string RoutingFault = "pcb.mismatched-mark";
    public const string VirtualAxes = "simulation.xyz";
    public const string Video = "simulation.camera";
    public const string Industrial = "industrial.sdk";
    public const string OdbBridges = "pcb.odb.bridge-recognizer";
    public const string Dot = "vision.round-dot";

    public static ModuleCatalog Default { get; } = Build();
    private static ModuleCatalog Build()
    {
        var catalog = new ModuleCatalog()
            .Register<ICameraSource>(Video, () => new SimulatedVideo())
            .Register<ICameraSource>(Industrial, () => new IndustrialCameraAdapter())
            .Register<IOdbBridgeRecognizer>(OdbBridges, () => new UnavailableOdbBridgeRecognizer())
            .Register<IFrameAnalyzer<Spot>>(Dot, () => new RoundSpotAnalyzer())
            .Register<ISimulationCardFactory>(VirtualAxes, () => new VirtualCardFactory());
        return catalog
            .Register<RouterProcess>(Routing, () => new MillingProcess(catalog.Create<IFrameAnalyzer<Spot>>(Dot)))
            .Register<RouterProcess>(RoutingFault, () => new MillingProcess(catalog.Create<IFrameAnalyzer<Spot>>(Dot), true))
            .Seal();
    }

    public static RouterProcess Milling(bool mismatch = false)
        => Default.Create<RouterProcess>(mismatch ? RoutingFault : Routing);
}

public sealed class MillingProcess(IFrameAnalyzer<Spot> analyzer, bool mismatch = false) :
    IProcessModule<Recipe, Alignment, RunPlan>
{
    public Alignment Locate(Recipe job) => Registration.Locate(job, mismatch, analyzer);
    public RunPlan Compile(Recipe job, Alignment location) => Planner.Compile(job, location);
    public RunPlan Preview(Recipe job)
    {
        var frozen = RecipeStore.Clone(job);
        return Compile(frozen, Locate(frozen));
    }
}

public interface ISimulationCardFactory
{
    IMotionCard Create(XYZ origin, double timeScale, bool simulateInterruption);
}

internal sealed class VirtualCardFactory : ISimulationCardFactory
{
    public IMotionCard Create(XYZ origin, double timeScale, bool simulateInterruption) =>
        new VirtualMotionCard(origin, timeScale) { KeepCutVisible = true, InterruptAtMidpoint = simulateInterruption };
}
