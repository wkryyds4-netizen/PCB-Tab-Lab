using System.Text.Json;
using System.Text.Json.Nodes;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Calibration04Cases() =>
    [
        ("K01 装夹索引只改运行副本，首板兼容，换板不累加板系偏移", () =>
        {
            var draft = RecipeStore.Demo();
            var original = Planner.Preview(draft);
            var first = Registration.ForPanel(draft, 0);
            Check(Planner.Preview(first).Hash == original.Hash);
            var second = Registration.ForPanel(first, 1);
            var plan = Planner.Preview(second);
            Check(plan.Hash != original.Hash && plan.Alignment.PanelIndex == 1);
            Check(plan.Alignment.Translation != original.Alignment.Translation);
            Check(plan.Alignment.AngleDeg != original.Alignment.AngleDeg);
            Check(plan.Blocks[0].BoardPath.SequenceEqual(original.Blocks[0].BoardPath));
            Check(plan.Blocks[0].AxisPath[0] != original.Blocks[0].AxisPath[0]);
            Check(Planner.Preview(Registration.ForPanel(second, 0)).Hash == original.Hash);
            Check(Planner.Preview(Registration.ForPanel(second, 1)).Hash == plan.Hash);
            Reject<InvalidDataException>(() => Planner.Compile(second, original.Alignment));
            second.Marks[0] = default;
            second.Features[0] = second.Features[1];
            Check(draft.PanelIndex == 0 && first.PanelIndex == 0 && Planner.Preview(draft).Hash == original.Hash);
            Check(Planner.Preview(first).Hash == original.Hash);
            Reject<InvalidDataException>(() => Registration.ForPanel(draft, -1));
        }),

        ("K02 同板帧像素可复现，序号覆盖最大整数，换板改变图像，错标只改 C", () =>
        {
            var r = RecipeStore.Demo();
            foreach (int index in new[] { 0, 1, 2, 13, 1048576, int.MaxValue })
            {
                var p = Registration.ForPanel(r, index);
                var fit = Registration.Locate(p);
                Check(fit.CheckError <= Registration.MaxCheckError);
                for (int i = 0; i < 3; i++)
                {
                    var frame = Registration.Sample(p, i, false);
                    Check(frame.Sequence == 3L * index + i + 1 && frame.TriggerId == "ABC"[i].ToString());
                    Check(frame.Pixels.Span.SequenceEqual(Registration.Sample(p, i, false).Pixels.Span));
                    Check(frame.Pixels.Span.SequenceEqual(Registration.Sample(p, i, true).Pixels.Span) == (i != 2));
                    if (index == 0) Check(frame.Pixels.Span.SequenceEqual(Registration.Sample(i, false).Pixels.Span));
                }
                Reject<InvalidDataException>(() => Registration.Locate(p, true));
            }
            Check(!Registration.Sample(r, 0, false).Pixels.Span.SequenceEqual(
                Registration.Sample(Registration.ForPanel(r, 1), 0, false).Pixels.Span));
            Reject<InvalidDataException>(() => Registration.Sample(r, -1, false));
            Reject<InvalidDataException>(() => Registration.Sample(r, 3, false));
        }),

        ("K03 相机偏置只改变测量，刀轴偏置只改变滑台目标，正反转换共用标定", () =>
        {
            var r = RecipeStore.Demo();
            var defaults = MachineCalibration.Default;
            var camera = r with { Calibration = defaults with { CameraOffset = new(15.25, -4.15) } };
            var tool = r with { Calibration = defaults with { ToolOffset = new(3.25, 1.85) } };
            var reference = Planner.Preview(r);
            var byCamera = Planner.Preview(camera);
            var byTool = Planner.Preview(tool);
            NearPoint(new(40.25, 19.85), byCamera.Alignment.Translation);
            NearPoint(new(40, 20), byTool.Alignment.Translation);
            var q = reference.Blocks[0].AxisPath[0];
            NearPoint(new(q.X + 0.25, q.Y - 0.15), byCamera.Blocks[0].AxisPath[0]);
            NearPoint(new(q.X - 0.25, q.Y + 0.15), byTool.Blocks[0].AxisPath[0]);
            NearPoint(new(54, 100), Registration.ToBoard(byTool.Blocks[0].AxisPath[0], byTool.Alignment));
            Check(reference.Hash != byTool.Hash && reference.Hash != byCamera.Hash);
            Reject<InvalidDataException>(() => Planner.Compile(tool, reference.Alignment));
        }),

        ("K04 改比例和安装角不重绘曝光，手选与自动共用像素方向", () =>
        {
            var r = RecipeStore.Demo();
            var c = MachineCalibration.Default with { MmPerPixel = 0.0101, CameraAngleDeg = 1 };
            var p = r with { Calibration = c };
            Check(Registration.Sample(r, 0, false).Pixels.Span.SequenceEqual(Registration.Sample(p, 0, false).Pixels.Span));
            var fit = Registration.Locate(p);
            var (s, co) = Math.SinCos(Math.PI / 180);
            var a = Registration.Locate(r).Measured[0];
            NearPoint(new(a.X - 0.35 + (35 * co + 15 * s) * c.MmPerPixel,
                          a.Y + 0.15 + (35 * s - 15 * co) * c.MmPerPixel), fit.Measured[0]);
            var pixels = ManualMarks.Detect(p, Scenario.Normal).Select(v => new XY(v.X + 1, v.Y + 2)).ToArray();
            var review = ManualMarks.Review(p, Scenario.Normal, pixels);
            var manual = ManualMarks.Compile(p, Scenario.Normal, review);
            NearPoint(new(fit.Translation.X + (co + 2 * s) * c.MmPerPixel,
                          fit.Translation.Y + (s - 2 * co) * c.MmPerPixel), manual.Alignment.Translation);
            Reject<InvalidDataException>(() => Registration.Locate(r with { Calibration = c with { MmPerPixel = 0.02 } }));
        }),

        ("K05 人工复核跨进程往返，同板与自动摘要一致，换板、改标定或错标拒绝", () =>
        {
            var p = Registration.ForPanel(RecipeStore.Demo() with { Calibration = MachineCalibration.Default }, 4);
            var pixels = ManualMarks.Detect(p, Scenario.Normal);
            var review = ManualMarks.Review(p, Scenario.Normal, pixels);
            var received = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(p))!;
            var copy = JsonSerializer.Deserialize<ManualReview>(JsonSerializer.Serialize(review))!;
            var plan = ManualMarks.Compile(received, Scenario.Normal, copy);
            Check(plan.Hash == Planner.Preview(p).Hash && plan.Alignment.PanelIndex == 4);
            var changed = p with { Calibration = p.Calibration! with { ToolOffset = new(3.01, 2) } };
            Reject<InvalidDataException>(() => ManualMarks.Compile(changed, Scenario.Normal, copy));
            Reject<InvalidDataException>(() => ManualMarks.Compile(Registration.ForPanel(p, 5), Scenario.Normal, copy));
            Reject<InvalidDataException>(() => ManualMarks.Review(p, Scenario.MarkMismatch,
                ManualMarks.Detect(p, Scenario.MarkMismatch)));
        }),

        ("K06 旧配方读入默认值，新标定完整往返，禁止文件注入装夹序号或缺失子字段", () =>
        {
            WithRecipeFile(path =>
            {
                var r = RecipeStore.Demo();
                RecipeStore.Save(path, r);
                var legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                legacy.Remove("Calibration");
                File.WriteAllText(path, legacy.ToJsonString());
                Check(Planner.Preview(RecipeStore.Load(path)).Hash == Planner.Preview(r).Hash);
                var c = MachineCalibration.Default with { CameraOffset = new(14.9, -3.9), CameraAngleDeg = 0.2 };
                var panel = Registration.ForPanel(r with { Calibration = c }, 21);
                RecipeStore.Save(path, panel);
                var read = RecipeStore.Load(path);
                Check(read.Calibration == c && read.PanelIndex == 0 && panel.PanelIndex == 21);
                var obj = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                Check(!obj.ContainsKey("PanelIndex"));
                obj["PanelIndex"] = 2;
                File.WriteAllText(path, obj.ToJsonString());
                Reject<InvalidDataException>(() => RecipeStore.Load(path));
                obj.Remove("PanelIndex");
                obj["Calibration"]!["ToolOffset"]!.AsObject().Remove("X");
                File.WriteAllText(path, obj.ToJsonString());
                Reject<InvalidDataException>(() => RecipeStore.Load(path));
            });
        }),

        ("K07 非有限、错误单位、越界偏置、超行程和负装夹序号均拒绝", () =>
        {
            var d = MachineCalibration.Default;
            var r = RecipeStore.Demo();
            foreach (var c in new[] { d with { MmPerPixel = 0 }, d with { MmPerPixel = double.NaN },
                         d with { MmPerPixel = 10 }, d with { CameraAngleDeg = -181 },
                         d with { CameraOffset = new(0, double.PositiveInfinity) },
                         d with { ToolOffset = new(100.1, 0) }, d with { ToolOffset = new(3, 75) } })
                Reject<InvalidDataException>(() => Planner.Preview(r with { Calibration = c }));
            Reject<InvalidDataException>(() => Planner.Preview(r with { PanelIndex = -1 }));
        }),

        ("K08 旧板复核在控制线程触发 V101，当前板复核与预览一致", () =>
        {
            var r = WithFeatures(new Feature("K", new(30, 30), new(40, 30)));
            var old = Registration.ForPanel(r, 2);
            var current = Registration.ForPanel(r, 3);
            const Scenario scenario = Scenario.Normal;
            var stale = ManualMarks.Review(old, scenario, ManualMarks.Detect(old, scenario));
            using var rejected = new CycleProbe();
            ((CycleController)rejected.Cycle).Start(current, scenario, stale);
            var fault = rejected.AwaitPhase(Phase.Faulted);
            Check(fault.FaultCode == "V101" && fault.Plan == null);
            Check(!rejected.Events.Any(e => e.Code is "BLOCK_INTENT" or "PLAN_READY"));
            using var accepted = new CycleProbe();
            var review = ManualMarks.Review(current, scenario, ManualMarks.Detect(current, scenario));
            ((CycleController)accepted.Cycle).Start(current, scenario, review);
            var done = accepted.AwaitPhase(Phase.Completed);
            Check(done.Plan?.Hash == Planner.Preview(current).Hash);
            Check(accepted.Events.Single(e => e.Code == "MANUAL_REVIEW").Message.Contains("装夹序号 3"));
        })
    ];
}
