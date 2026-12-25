using System.Text.Json.Nodes;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static IEnumerable<(string, Action)> RecipeCases()
    {
        yield return ("D01 PANEL-04 的尺寸、工艺、三点与八条连接筋顺序", () =>
        {
            var r = RecipeStore.Demo();
            RecipeStore.Validate(r);
            Check(r is { Name: "PANEL-04", Revision: 1, SchemaVersion: 1, Width: 200, Height: 120,
                ToolDiameter: 1.6, Feed: 30, CutZ: -1.8, ClearanceZ: 8, Obstacles.Length: 0, Features.Length: 8 });
            Check(r.Marks.SequenceEqual(new XY[] { new(10, 10), new(190, 10), new(18, 110) }));
            XY[] centers = [new(59, 100), new(59, 64), new(141, 100), new(141, 64),
                            new(59, 56), new(59, 20), new(141, 56), new(141, 20)];
            for (int i = 0; i < centers.Length; i++)
            {
                var f = r.Features[i];
                Check(f.Id == $"T{i + 1:00}" && f.Kind == GeometryKind.Line && f.Side == OffsetSide.Center);
                Near(centers[i].Y, f.From.Y);
                Near(centers[i].Y, f.To.Y);
                Near(centers[i].X, (f.From.X + f.To.X) / 2);
                Near(10, Math.Abs(f.To.X - f.From.X));
            }
        });
        yield return ("D02 配方克隆独立持有图元、禁区和 Mark 数组", () =>
        {
            var r = RecipeStore.Demo() with { Obstacles = [new("夹具", 80, 35, 5, 5, 6)] };
            var copy = RecipeStore.Clone(r);
            copy.Marks[0] = default;
            copy.Features[0] = r.Features[1];
            copy.Obstacles[0] = copy.Obstacles[0] with { TopZ = 20 };
            Check(r.Marks[0] == new XY(10, 10) && r.Features[0].Id == "T01" && r.Obstacles[0].TopZ == 6);
        });
        yield return ("D03 保存再加载保留圆弧和禁区，保存失败不覆盖有效文件", () =>
        {
            WithRecipeFile(path =>
            {
                var r = RecipeStore.Demo() with
                {
                    Name = "验证板", Revision = 3, Obstacles = [new("压块", 30, 20, 10, 10, 3)],
                    Features = [new("圆弧", new(110, 60), new(100, 50), GeometryKind.Arc,
                        OffsetSide.KeepLeft, new(100, 60), true)]
                };
                RecipeStore.Save(path, r);
                var saved = File.ReadAllBytes(path);
                var loaded = RecipeStore.Load(path);
                Check(loaded.Features.Single() == r.Features[0] && loaded.Obstacles.Single() == r.Obstacles[0]);
                Check(Planner.Preview(loaded).Hash == Planner.Preview(r).Hash);
                Reject<InvalidDataException>(() => RecipeStore.Save(path, r with { Feed = 0 }));
                Check(saved.SequenceEqual(File.ReadAllBytes(path)));
            });
        });
        yield return ("D04 导入拒绝残缺、缺字段、重复字段、未知字段和未知版本", () =>
        {
            WithRecipeFile(path =>
            {
                RecipeStore.Save(path, RecipeStore.Demo());
                var good = File.ReadAllText(path);
                void Invalid(string json)
                {
                    File.WriteAllText(path, json);
                    Reject<InvalidDataException>(() => RecipeStore.Load(path));
                }
                Invalid("");
                Invalid(good[..(good.LastIndexOf('}'))]);
                Invalid(good.Insert(good.IndexOf('{') + 1, "\"Feed\": 30,"));
                Invalid(good.Insert(good.IndexOf('{') + 1, "\"Extra\": true,"));
                var data = JsonNode.Parse(good)!;
                data["SchemaVersion"] = 99;
                Invalid(data.ToJsonString());
                data["SchemaVersion"] = 1;
                Check(data["Features"]![0]!["From"]!.AsObject().Remove("X"));
                Invalid(data.ToJsonString());
            });
        });
        yield return ("D05 非法尺寸、刀径、进给、切深、净空及禁区拒绝", () =>
        {
            var r = RecipeStore.Demo();
            Recipe[] invalid =
            [
                r with { Revision = 0 }, r with { Width = 0 }, r with { Height = 221 },
                r with { Marks = [new(0, 0), new(205, 0), new(20, 70)] },
                r with { ToolDiameter = 0 }, r with { ToolDiameter = double.NaN },
                r with { Feed = double.PositiveInfinity }, r with { Feed = -1 },
                r with { CutZ = 0 }, r with { CutZ = -5.01 }, r with { ClearanceZ = 0 },
                r with { ClearanceZ = 30.01 }, r with { Obstacles = [new("K", 5, 5, 2, 2, 8)] },
                r with { Obstacles = [new("K", 5, 5, -1, 2, 1)] },
                r with { Obstacles = [new("K", 5, 5, 1, 2, double.NaN)] }
            ];
            foreach (var recipe in invalid)
                Reject<InvalidDataException>(() => RecipeStore.Validate(recipe));
        });
    }

    private static void WithRecipeFile(Action<string> run)
    {
        var dir = Directory.CreateTempSubdirectory("RouterTests-");
        var file = Path.Combine(dir.FullName, "配方.json");
        try { run(file); }
        finally
        {
            File.Delete(file);
            dir.Delete();
        }
    }
}
