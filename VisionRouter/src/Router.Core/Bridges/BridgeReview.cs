using static Router.Core.Geometry2D;

namespace Router.Core;

/// <summary>托管集成边界。作业路径由未来宿主指定，不能从候选文件取得。</summary>
public interface IOdbBridgeRecognizer
{
    Task<BridgeBatch> RecognizeAsync(string odbJobPath, CancellationToken cancellationToken = default);
}

public sealed class UnavailableOdbBridgeRecognizer : IOdbBridgeRecognizer
{
    public Task<BridgeBatch> RecognizeAsync(string odbJobPath, CancellationToken cancellationToken = default) =>
        Task.FromException<BridgeBatch>(new NotSupportedException(
            "ODB++ 识别 DLL 尚未接入。当前仅支持导入本地候选 JSON。"));
}

public sealed record BridgeCandidate(string Id, XY From, XY To, double Confidence);
public sealed record BridgeBatch(int SchemaVersion, string Source, string BoardName, double Width,
    double Height, string Unit, string Origin, string XAxis, string YAxis,
    IReadOnlyList<BridgeCandidate> Candidates);

/// <summary>一次复核固定一个草稿和一份候选快照。仅 Append 成功才产生新的完整草稿。</summary>
public sealed class BridgeReview
{
    private const double Epsilon = 1e-6;
    private readonly Recipe _draft;
    public BridgeBatch Batch { get; }
    // 允许分次追加同一份文件中其余候选。冲突行保留供核对，但不能勾选。
    public IReadOnlyList<string?> Conflicts { get; }

    public static BridgeReview Load(Recipe draft, string path) => new(draft, BridgeJson.Read(path));

    public BridgeReview(Recipe draft, BridgeBatch batch)
    {
        _draft = RecipeStore.Clone(draft);
        Require(batch != null && batch.SchemaVersion == 1, "缺少候选或候选格式版本无效，仅支持版本 1");
        Require(RecipeStore.ValidName(batch.Source) && RecipeStore.ValidName(batch.BoardName),
            "需要有效的识别来源 Source 和板名 BoardName");
        Require(batch.BoardName == _draft.Name, $"候选板名 {batch.BoardName} 与当前板 {_draft.Name} 不符");
        Require(batch.Unit == "mm", "单位 Unit 必须为 mm，请先在来源端换算");
        Require(batch.Origin == "LowerLeft" && batch.XAxis == "Right" && batch.YAxis == "Up",
            "坐标系不符，请使用左下原点、X 向右、Y 向上的板坐标");
        Require(batch.Width is > 0 and <= 320 && batch.Height is > 0 and <= 220 &&
            batch.Width == _draft.Width && batch.Height == _draft.Height,
            $"候选板尺寸与当前板 {_draft.Width} × {_draft.Height} mm 不符");
        Require(batch.Candidates is { Count: >= 1 and <= 2048 }, "需提供 1～2048 条连接筋候选");
        var items = batch.Candidates.ToArray();
        Batch = batch with { Candidates = Array.AsReadOnly(items) };
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            Require(item != null && RecipeStore.ValidName(item.Id), $"第 {i + 1} 条候选缺失或编号无效");
            Require(ids.Add(item.Id), $"候选编号重复 {item.Id}");
            Require(item.Confidence is >= 0 and <= 1, $"{item.Id} 置信度必须在 0～1 之间");
            Require(OnBoard(item.From, _draft) && OnBoard(item.To, _draft), $"{item.Id} 坐标无效或超出板范围");
            Require(Distance(item.From, item.To) > Epsilon, $"{item.Id} 起终点重合或距离过短");
            for (int j = 0; j < i; j++)
                if (Overlaps(item, items[j].From, items[j].To))
                    throw new InvalidDataException($"候选 {item.Id} 与 {items[j].Id} 存在重合线段");
        }

        var reasons = new string?[items.Length];
        if (_draft.Features.Length > 0)
        {
            var plan = Planner.Preview(_draft);
            for (int i = 0; i < items.Length; i++)
                reasons[i] = FindConflict(items[i], plan);
        }
        Conflicts = Array.AsReadOnly(reasons);
    }

    public Recipe Append(params int[] indices)
    {
        Require(indices is { Length: > 0 }, "请至少勾选一条候选");
        Require(_draft.Features.Length + indices.Length <= 2048, "追加后将超过 2048 条图元，请减少勾选数量");
        var selected = new bool[Batch.Candidates.Count];
        foreach (int index in indices)
        {
            Require(index >= 0 && index < selected.Length && !selected[index], "候选选择越界或重复");
            if (Conflicts[index] is string conflict)
                throw new InvalidDataException($"{Batch.Candidates[index].Id} {conflict}");
            selected[index] = true;
        }
        var extra = Batch.Candidates.Where((_, index) => selected[index])
            .Select(item => new Feature(item.Id, item.From, item.To));
        var result = _draft with { Features = [.. _draft.Features, .. extra] };
        return Planner.Preview(result).Recipe;
    }

    private static string? FindConflict(BridgeCandidate item, RunPlan plan)
    {
        for (int i = 0; i < plan.Blocks.Length; i++)
        {
            var feature = plan.Recipe.Features[i];
            if (string.Equals(feature.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                return $"与已有 {feature.Id} 编号重复";
            var p = plan.Blocks[i].BoardPath;
            // 检查名义线、刀补后的实际直线和 U 形两腿，避免把离散弧的弦当成直线。
            if (feature.Kind == GeometryKind.Line &&
                (Overlaps(item, feature.From, feature.To) || Overlaps(item, p[0], p[1])) ||
                feature.Kind == GeometryKind.UShape &&
                (Overlaps(item, p[0], p[1]) || Overlaps(item, p[^2], p[^1])))
                return $"与已有 {feature.Id} 存在重合线段";
        }
        return null;
    }

    private static bool Overlaps(BridgeCandidate item, XY a, XY b)
    {
        // 沿较长线段投影，正反方向等价。仅共端点或交叉允许通过。
        var start = item.From;
        var end = item.To;
        if (Distance(start, end) < Distance(a, b))
            (start, end, a, b) = (a, b, start, end);
        double length = Distance(start, end);
        var axis = Scale(Sub(end, start), 1 / length);
        var u = Sub(a, start);
        var v = Sub(b, start);
        if (Math.Abs(Cross(axis, u)) > Epsilon || Math.Abs(Cross(axis, v)) > Epsilon) return false;
        double x = Dot(axis, u), y = Dot(axis, v);
        return Math.Min(length, Math.Max(x, y)) - Math.Max(0, Math.Min(x, y)) > Epsilon;
    }
}
