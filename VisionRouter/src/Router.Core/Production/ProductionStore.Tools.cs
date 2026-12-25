namespace Router.Core;

public sealed partial class ProductionStore
{
    private Ledger Load()
    {
        var data = Read<Ledger>(_ledger);
        if (data.Schema != 1 || data.Tools is not { Count: > 0 } || data.Runs == null ||
            data.Tools.Any(t => t == null || t.Installed == default || !ValidLimit(t.Limit)) ||
            data.Runs.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is not { Cuts: not null } r ||
                r.Number < 1 || r.Number > data.Tools.Count || string.IsNullOrWhiteSpace(r.Hash) ||
                r.Cuts.Any(c => c.Key < 0 || !double.IsFinite(c.Value) || c.Value <= 0)))
            throw new InvalidDataException("刀具台账无效或版本不支持，请核对备份。");
        return data;
    }

    private static bool ValidLimit(double mm) => double.IsFinite(mm) && mm is > 0 and <= 1_000_000_000;

    private static ToolRecord Summary(Ledger data, int number)
    {
        var tool = data.Tools[number - 1];
        var lengths = data.Runs.Values.Where(r => r.Number == number).SelectMany(r => r.Cuts.Values).ToArray();
        return new(number, tool.Installed, tool.Limit, lengths.Sum(), lengths.Length);
    }

    private static void CheckCapacity(Ledger data, RunPlan plan)
    {
        var tool = Summary(data, data.Tools.Count);
        double required = plan.Blocks.Sum(b => b.Length);
        if (plan.Blocks.Length == 0 || !double.IsFinite(required) || plan.Blocks.Any(b => b.Length <= 0))
            throw new InvalidDataException("未能确认本板切削长度，禁止启动。");
        if (tool.ConfirmedMm + required > tool.LimitMm)
            throw new InvalidOperationException($"刀具寿命不足。本板需 {required:F3} mm，剩余 {tool.RemainingMm:F3} mm，请换刀或核对阈值。");
    }

    private static bool Apply(Ledger data, RunEvent entry, RunPlan plan)
    {
        if (string.IsNullOrWhiteSpace(entry.RunId) || string.IsNullOrWhiteSpace(plan.Hash)
            || plan.Blocks is not { Length: > 0 })
            throw new InvalidDataException("运行编号或计划内容不完整。");
        bool added = !data.Runs.TryGetValue(entry.RunId, out var run);
        if (run == null)
        {
            if (entry.Code == "PLAN_READY") CheckCapacity(data, plan);
            run = new Run(data.Tools.Count, plan.Hash, new());
            data.Runs.Add(entry.RunId, run);
        }
        if (run.Hash != plan.Hash) throw new InvalidDataException("同一运行号出现不同计划，禁止继续。");
        if (entry.Code == "PLAN_READY") return added;
        int index = entry.BlockIndex;
        if ((uint)index >= (uint)plan.Blocks.Length)
            throw new InvalidDataException("已完成块序号超出归档计划范围。");
        double length = plan.Blocks[index].Length;
        if (!double.IsFinite(length) || length <= 0) throw new InvalidDataException("已完成块长度无效。");
        if (run.Cuts.TryGetValue(index, out double existing))
        {
            if (existing != length) throw new InvalidDataException("同一块的确认长度与原记录不符。");
            return false;
        }
        run.Cuts.Add(index, length);
        return true;
    }

    // Recovery for a crash between durable journal append and atomic ledger replacement.
    // Only committed BLOCK_DONE rows qualify. No inference from progress or terminal status.
    private Ledger Reconcile(bool persist = true)
    {
        var data = Load();
        bool changed = false;
        foreach (var group in new RunJournal(_root).ReadRecent(int.MaxValue)
            .Where(e => e.Code == "BLOCK_DONE").GroupBy(e => e.RunId))
        {
            RunPlan? plan = null;
            foreach (var entry in group)
            {
                if (data.Runs.TryGetValue(entry.RunId, out var run) && run.Cuts.ContainsKey(entry.BlockIndex)) continue;
                plan ??= ReadPlanFile(entry.RunId) ?? throw new InvalidDataException($"运行 {entry.RunId} 缺失计划，无法核对刀具用量。");
                changed |= Apply(data, entry, plan);
            }
        }
        if (changed && persist) Write(_ledger, data, true);
        return data;
    }

    public void EnsureCapacity(Recipe recipe)
    {
        var plan = ToolpathEditor.Preflight(recipe);
        using var guard = Acquire();
        var data = Reconcile();
        CheckCapacity(data, plan);
        // Probe the same durable write/rename path used after a completed block.
        Write(_ledger, data, true);
    }

    public void Record(RunEvent entry, RunPlan? plan)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Code is not ("PLAN_READY" or "BLOCK_DONE" or "RUN_START" or "BLOCK_INTENT")) return;
        using var guard = Acquire();
        var data = Load();
        if (entry.Code is "RUN_START" or "BLOCK_INTENT") return;
        if (plan == null) throw new InvalidDataException("缺少本次运行计划，无法核对刀具用量。");
        if (Apply(data, entry, plan))
        {
            if (entry.Code == "PLAN_READY") new RunJournal(_root).SavePlan(entry.RunId, plan);
            Write(_ledger, data, true);
        }
    }

    public ToolRecord[] ReadTools()
    {
        using var guard = Acquire();
        var data = Reconcile(persist: false);
        return Enumerable.Range(1, data.Tools.Count).Reverse().Select(n => Summary(data, n)).ToArray();
    }

    public void SetLimit(double limitMm) => UpdateTool(limitMm, false);
    public void ReplaceTool(double limitMm) => UpdateTool(limitMm, true);

    private void UpdateTool(double limitMm, bool replace)
    {
        if (!ValidLimit(limitMm)) throw new InvalidDataException("寿命阈值应大于 0 且不超过 10⁹ mm。");
        using var guard = Acquire();
        if (new RunJournal(_root).UnfinishedRunId() != null)
            throw new InvalidOperationException("有未结束的运行，隔离旧板并复位后再调整刀具。");
        var data = Reconcile();
        if (replace) data.Tools.Add(new(DateTimeOffset.UtcNow, limitMm));
        else data.Tools[^1] = data.Tools[^1] with { Limit = limitMm };
        Write(_ledger, data, true);
    }
}
