using Router.Core;
using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 1) {
    Console.Error.WriteLine("dotnet run --project docs/manual-v04/QuickCheck -- samples");
    return 2;
}
string FileAt(string name) => Path.Combine(args[0], name);
void Check(bool ok, string title) {
    if (!ok) throw new InvalidDataException(title);
    Console.WriteLine($"PASS  {title}");
}
void Reject(Action act, string title) {
    try { act(); } catch (InvalidDataException ex) {
        Console.WriteLine($"PASS  {title}  {ex.Message}");
        return;
    }
    throw new InvalidDataException($"未按预期拒绝  {title}");
}
bool Eq(double a, double b) => Math.Abs(a - b) < 1e-6;
var r = RecipeStore.Load(FileAt("PANEL-04.json"));
var plan = ToolpathEditor.Preflight(r);
var play = new PathPlayback(plan);
var q = plan.Blocks[0].AxisPath[0];
Check(plan.Blocks.Length == 8 && Eq(play.CutLength, 80), "PANEL-04   8 / 80 mm");
Console.WriteLine($"T01  ({q.X:F4}, {q.Y:F4}) mm    C = {plan.Alignment.CheckError:F4} mm");
var trim = ToolpathEditor.Trim(r, 0, 0.5, -1);
var t = trim.Features[0];
Check(Eq(t.From.X, 53.5) && Eq(t.To.X, 63) && Eq(ToolpathEditor.Preflight(trim).Blocks[0].Length, 9.5), "T01   53.5 -> 63  / 9.5 mm");
var pair = ToolpathEditor.Keep(r, [0, 1]);
var array = ToolpathEditor.ArrayCopy(pair, [0, 1], 2, 2, 82, -44);
Check(array.Features.Select(f => (f.From,f.To)).ToHashSet().SetEquals(r.Features.Select(f => (f.From,f.To))) && array.Features.Length == 8, "2 x 2   8");
var sorted = new PathPlayback(ToolpathEditor.Preflight(ToolpathEditor.Sort(r)));
Check(sorted.TransferLength < play.TransferLength && Eq(sorted.CutLength,80), $"XY   {play.TransferLength:F3} -> {sorted.TransferLength:F3} mm");
var candidates = BridgeReview.Load(r, FileAt("BRIDGES-04.json"));
var updated = candidates.Append(0, 1, 2, 3);
var approved = ToolpathEditor.Preflight(updated);
Check(approved.Blocks.Length == 12 && Eq(approved.Blocks.Sum(b => b.Length),112), "BRIDGES   12 / 112 mm");
var single = BridgeReview.Load(r, Path.Combine(args[0], "..", "docs", "manual-v04", "B01-only.json"));
var one = ToolpathEditor.Preflight(single.Append(0));
Check(one.Blocks.Length == 9 && Eq(one.Blocks.Sum(b => b.Length),88), "B01   9 / 88 mm");
var moved = ToolpathEditor.Preflight(Registration.ForPanel(r,1));
Check(q != moved.Blocks[0].AxisPath[0] && moved.Blocks[0].BoardPath[0] == plan.Blocks[0].BoardPath[0], "换板后板系不变，轴目标改变");
var review = ManualMarks.Review(r, Scenario.Normal, ManualMarks.Detect(r, Scenario.Normal));
Check(ManualMarks.Compile(r,Scenario.Normal,review).Blocks.Length==8, "人工复核预览");
foreach(var name in new[]{"U-03.json","ARC-02.json"}) {
    var p = ToolpathEditor.Preflight(RecipeStore.Load(FileAt(name)));
    Check(p.Blocks.Length > 0, $"{name}   {p.Blocks.Length} / {p.Blocks.Sum(b=>b.Length):F3} mm");
}
Reject(() => RecipeStore.Load(FileAt("REJECT-CLAMP.json")), "夹具干涉");
Reject(() => Registration.Locate(r, true), "错配 C");
Reject(() => ToolpathEditor.ArrayCopy(r, [0,1], 2, 2, 82, -44), "重复阵列");
return 0;
