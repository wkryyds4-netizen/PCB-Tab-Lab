using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Production04Cases() =>
    [
        ("生产 · 版本不可覆盖、名称隔离与最小版本", () => WithProduction((root, store) =>
        {
            var r = RecipeStore.Demo() with { Name = "产品/A" };
            store.Archive(r);
            store.Archive(r);
            store.Archive(r with { Revision = 5 });
            Reject<InvalidDataException>(() => store.Archive(r with { Feed = 35 }));
            Check(store.NextRevision("产品/a", 1) == 6);
            Check(store.NextRevision(r.Name, 9) == 9 && store.NextRevision("产品/B", 1) == 1);
            var rows = store.ReadVersions();
            Check(rows.Length == 2);
            rows[0].Recipe.Features[0] = rows[0].Recipe.Features[0] with { Id = "edited" };
            Check(new ProductionStore(root).ReadVersions().All(x => x.Recipe.Features[0].Id == "T01"));
        })),
        ("生产 · 整板余量、重复完成与换刀留痕", () => WithProduction((root, store) =>
        {
            var r = RecipeStore.Demo();
            var plan = Planner.Preview(r);
            double size = plan.Blocks.Sum(b => b.Length);
            store.SetLimit(size);
            store.EnsureCapacity(r);
            store.Record(ProductionEvent("PLAN_READY"), plan);
            store.Record(ProductionEvent("BLOCK_INTENT", 0), null);
            Near(0, store.ReadTools()[0].ConfirmedMm);
            var done = ProductionEvent("BLOCK_DONE", 0);
            Parallel.For(0, 8, _ => new ProductionStore(root).Record(done, plan));
            store.Record(ProductionEvent("RUN_UNKNOWN"), null);
            Near(plan.Blocks[0].Length, store.ReadTools()[0].ConfirmedMm);
            Reject<InvalidOperationException>(() => store.EnsureCapacity(r));
            store.ReplaceTool(size);
            store.Record(done, plan);
            var tools = new ProductionStore(root).ReadTools();
            Check(tools.Length == 2 && tools[0].CompletedBlocks == 0 && tools[1].CompletedBlocks == 1);
            store.EnsureCapacity(r);
        })),
        ("生产 · 日志落盘后中断、只补已确认长度", () => WithProduction((root, store) =>
        {
            var plan = Planner.Preview(RecipeStore.Demo() with { Name = "演示－甲" });
            var log = new RunJournal(root);
            log.Append(ProductionEvent("RUN_START"));
            log.Append(ProductionEvent("PLAN_READY"));
            store.Record(ProductionEvent("PLAN_READY"), plan);
            Check(store.ReadPlan("run04")?.Hash == plan.Hash);
            log.Append(ProductionEvent("BLOCK_DONE", 0));
            log.Append(ProductionEvent("BLOCK_INTENT", 1));
            Reject<InvalidOperationException>(() => store.ReplaceTool(500));
            log.Append(ProductionEvent("RUN_UNKNOWN"));
            var restart = new ProductionStore(root);
            restart.SetLimit(plan.Blocks.Sum(b => b.Length));
            Reject<InvalidOperationException>(() => restart.EnsureCapacity(plan.Recipe));
            Near(plan.Blocks[0].Length, restart.ReadTools()[0].ConfirmedMm);
        })),
        ("生产 · 缺失计划、非法序号及无效阈值阻断", () => WithProduction((root, store) =>
        {
            var plan = Planner.Preview(RecipeStore.Demo());
            Reject<InvalidDataException>(() => store.Record(ProductionEvent("BLOCK_DONE", 0), null));
            Reject<InvalidDataException>(() => store.Record(ProductionEvent("BLOCK_DONE", 99), plan));
            Reject<InvalidDataException>(() => store.ReadPlan("../active"));
            foreach (double limit in new[] { double.NaN, double.PositiveInfinity, -1, 0 })
                Reject<InvalidDataException>(() => store.SetLimit(limit));
            new RunJournal(root).Append(ProductionEvent("BLOCK_DONE", 1));
            Reject<InvalidDataException>(() => store.EnsureCapacity(plan.Recipe));
        })),
        ("生产 · 台账损坏或丢失不能清零启动", () => WithProduction((root, store) =>
        {
            var r = RecipeStore.Demo();
            store.EnsureCapacity(r);
            string path = Path.Combine(root, "production", "tools.json");
            File.WriteAllText(path, "{}");
            Reject<InvalidDataException>(() => new ProductionStore(root).EnsureCapacity(r));
            Check(File.ReadAllText(path) == "{}");
            File.Delete(path);
            Reject<InvalidDataException>(() => new ProductionStore(root).EnsureCapacity(r));
            Check(!File.Exists(path));
        })),
        ("生产 · 计划摘要不符禁止回看", () => WithProduction((root, store) =>
        {
            var plan = Planner.Preview(RecipeStore.Demo());
            store.Record(ProductionEvent("PLAN_READY"), plan);
            var path = Path.Combine(root, "plans", "run04.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("PANEL-04", "PANEL-05"));
            Reject<InvalidDataException>(() => store.ReadPlan("run04"));
        }))
    ];

    private static RunEvent ProductionEvent(string code, int block = -1) =>
        new(DateTimeOffset.UtcNow, "run04", code, "测试", block);

    private static void WithProduction(Action<string, ProductionStore> test)
    {
        var root = Directory.CreateTempSubdirectory("Router-Production04-");
        try { test(root.FullName, new ProductionStore(root.FullName)); }
        finally { root.Delete(recursive: true); }
    }
}
