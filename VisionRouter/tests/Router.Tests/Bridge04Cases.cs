using System.Text.Json;
using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Bridge04Cases()
    {
        var a = new BridgeCandidate("B01", new(22, 78), new(22, 86), .98);
        var b = new BridgeCandidate("B02", new(178, 78), new(178, 86), .91);
        var batch = new BridgeBatch(1, "离线测试", "PANEL-04", 200, 120, "mm", "LowerLeft",
            "Right", "Up", [a, b]);
        var demo = RecipeStore.Demo();
        void Invalid(BridgeBatch data) => Reject<InvalidDataException>(() => new BridgeReview(demo, data));
        return
        [
            ("ODB01 未接入的托管适配器拒绝识别，不读取作业", () =>
            {
                IOdbBridgeRecognizer adapter = new UnavailableOdbBridgeRecognizer();
                Reject<NotSupportedException>(() => adapter.RecognizeAsync("未提供作业").GetAwaiter().GetResult());
            }),
            ("ODB02 本地中间文件读取、必填键、重复键、未知字段与文件边界", () =>
            {
                WithRecipeFile(path =>
                {
                    var good = JsonSerializer.Serialize(batch);
                    File.WriteAllText(path, good);
                    var review = BridgeReview.Load(demo, path);
                    Check(review.Batch.Source == batch.Source && review.Batch.Candidates.SequenceEqual(batch.Candidates));
                    Check(review.Append(1).Features[^1] == new Feature(b.Id, b.From, b.To));
                    void Bad(string data)
                    {
                        Check(data != good);
                        File.WriteAllText(path, data);
                        Reject<InvalidDataException>(() => BridgeReview.Load(demo, path));
                    }
                    Bad("");
                    Bad(good[..^1]);
                    Bad(good.Replace("\"X\":22,", ""));
                    Bad(good.Replace("\"X\":22,", "\"X\":22,\"\\u0058\":0,"));
                    Bad(good.Replace("\"Confidence\":0.98", "\"Confidence\":1e999"));
                    Bad(good.Replace(",\"Confidence\":0.98", ""));
                    Bad(good.Insert(1, "\"Dll\":\"vendor.dll\","));
                    Bad(new string(' ', 1024 * 1024) + good);
                    Reject<InvalidDataException>(() => BridgeReview.Load(demo, path + ".dll"));
                    if (OperatingSystem.IsWindows())
                        Reject<InvalidDataException>(() => BridgeReview.Load(demo, @"\\invalid\share\board.json"));
                });
            }),
            ("ODB03 版本、来源、板名、尺寸、英寸、原点、镜像及方向错误拒绝", () =>
            {
                Invalid(batch with { SchemaVersion = 2 });
                Invalid(batch with { Source = " " });
                Invalid(batch with { BoardName = "OTHER" });
                Invalid(batch with { Width = 201 });
                Invalid(batch with { Height = double.NaN });
                Invalid(batch with { Unit = "inch" });
                Invalid(batch with { Origin = "UpperLeft" });
                Invalid(batch with { XAxis = "Left" });
                Invalid(batch with { YAxis = "Down" });
            }),
            ("ODB04 数量、编号、置信度、非有限端点、越界、零长及反向重合拒绝", () =>
            {
                Invalid(batch with { Candidates = [] });
                Invalid(batch with { Candidates = new BridgeCandidate[2049] });
                Invalid(batch with { Candidates = [null!] });
                Invalid(batch with { Candidates = [a, b with { Id = "b01" }] });
                Invalid(batch with { Candidates = [a, b with { From = a.To, To = a.From }] });
                foreach (var bad in new[]
                {
                    a with { Confidence = double.NaN }, a with { Confidence = -.01 }, a with { Confidence = 1.01 },
                    a with { From = new(double.PositiveInfinity, 1) }, a with { To = new(0, -1) },
                    a with { To = a.From }, a with { Id = " B" }
                }) Invalid(batch with { Candidates = [bad] });
            }),
            ("ODB05 勾选按文件顺序追加、快照隔离、空白草稿第一刀", () =>
            {
                var input = RecipeStore.Clone(demo);
                BridgeCandidate[] source = [a, b];
                var review = new BridgeReview(input, batch with { Candidates = source });
                source[0] = b;
                input.Features[0] = input.Features[1];
                var result = review.Append(1, 0);
                Check(result.Features.Length == 10 && result.Features.Take(8).SequenceEqual(demo.Features));
                Check(result.Features[8] == new Feature(a.Id, a.From, a.To) && result.Features[^1].Id == "B02");
                result.Marks[0] = default;
                Check(review.Append(0).Marks.SequenceEqual(demo.Marks));
                var blank = demo with { Features = [] };
                Check(new BridgeReview(blank, batch).Append(0).Features.Single().Id == a.Id);
                Check(blank.Features.Length == 0);
                Reject<InvalidDataException>(() => review.Append());
                Reject<InvalidDataException>(() => review.Append(1, 1));
                Reject<InvalidDataException>(() => review.Append(-1));
                Reject<InvalidDataException>(() => review.Append(2));
            }),
            ("ODB06 分次追加排除重复编号、同线反向部分重叠及刀补后的重合", () =>
            {
                var once = new BridgeReview(demo, batch).Append(0);
                var again = new BridgeReview(once, batch);
                Check(again.Conflicts[0] != null && again.Conflicts[1] == null);
                Check(again.Append(1).Features.Length == 10);
                Reject<InvalidDataException>(() => again.Append(0, 1));
                var left = demo with { Features = [demo.Features[0] with { Side = OffsetSide.KeepLeft }] };
                foreach (double y in new[] { 100, 99.2 })
                {
                    var line = a with { From = new(70, y), To = new(60, y) };
                    var conflict = new BridgeReview(left, batch with { Candidates = [line] });
                    Reject<InvalidDataException>(() => conflict.Append(0));
                }
                var next = a with { From = new(64, 100), To = new(70, 100) };
                Check(new BridgeReview(left, batch with { Candidates = [next] }).Append(0).Features.Length == 2);
            }),
            ("ODB07 未勾选项不追加，禁区和刀具越界整批拒绝，输入保留", () =>
            {
                var clamped = demo with { Obstacles = [new("夹具", 22.5, 80, 1, 1, 4)] };
                var review = new BridgeReview(clamped, batch);
                var ex = Reject<InvalidDataException>(() => review.Append(0, 1));
                Check(ex.Message.Contains("夹具") && clamped.Features.Length == 8);
                Check(review.Append(1).Features.Length == 9);
                var edge = a with { From = new(.1, 78), To = new(.1, 86) };
                var empty = demo with { Features = [] };
                Reject<InvalidDataException>(() => new BridgeReview(empty, batch with { Candidates = [edge] }).Append(0));
                Check(empty.Features.Length == 0);
            })
        ];
    }
}
