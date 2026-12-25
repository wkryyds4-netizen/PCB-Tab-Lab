using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Router.Core;

public sealed record ArchivedRecipe(DateTimeOffset Saved, Recipe Recipe);
public sealed record ToolRecord(int Number, DateTimeOffset Installed, double LimitMm, double ConfirmedMm, int CompletedBlocks)
{
    public double RemainingMm => Math.Max(0, LimitMm - ConfirmedMm);
}

/// <summary>One simulated spindle. The journal is authoritative for confirmed cuts.</summary>
public sealed partial class ProductionStore
{
    private readonly string _root, _directory, _versions, _ledger, _lock;
    private const double DefaultLimit = 10_000;
    private sealed record Tool(DateTimeOffset Installed, double Limit);
    private sealed record Run(int Number, string Hash, Dictionary<int, double> Cuts);
    private sealed record Ledger(int Schema, List<Tool> Tools, Dictionary<string, Run> Runs);
    private sealed record Envelope<T>(T Data, string Digest);

    public ProductionStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _directory = Path.Combine(_root, "production");
        _versions = Path.Combine(_directory, "versions");
        _ledger = Path.Combine(_directory, "tools.json");
        _lock = Path.Combine(_root, "production.lock");
    }

    // The lock survives atomic replacement of tools.json. A nonempty marker distinguishes
    // a new installation from accidental loss of the existing ledger.
    private FileStream Acquire()
    {
        Directory.CreateDirectory(_root);
        CheckPath(_root);
        CheckPath(_lock);
        var watch = Stopwatch.StartNew();
        FileStream guard;
        while (true)
        {
            try
            {
                guard = File.Open(_lock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (watch.ElapsedMilliseconds >= 1800)
                    throw new IOException("生产数据正被占用，请稍后重试。", ex);
                Thread.Sleep(15);
            }
        }
        try
        {
            CheckPath(_directory);
            Directory.CreateDirectory(_directory);
            CheckPath(_versions);
            CheckPath(_ledger);
            if (guard.Length == 0)
            {
                Directory.CreateDirectory(_versions);
                if (!File.Exists(_ledger))
                    Write(_ledger, new Ledger(1, [new(DateTimeOffset.UtcNow, DefaultLimit)], new()), false);
                guard.WriteByte(1);
                guard.Flush(true);
            }
            guard.Position = 0;
            if (guard.Length != 1 || guard.ReadByte() != 1 || !File.Exists(_ledger) || !Directory.Exists(_versions))
                throw new InvalidDataException("生产数据目录或刀具台账缺失，请核对备份，禁止自动重建。");
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    private static void CheckPath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"生产数据不支持链接路径 {path}");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static string Digest<T>(T data) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    private static void Write<T>(string path, T value, bool replace)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                JsonSerializer.Serialize(file, new Envelope<T>(value, Digest(value)));
                file.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        catch { File.Delete(temp); throw; }
    }

    private static T Read<T>(string path) where T : class
    {
        CheckPath(path);
        try
        {
            using var stream = File.OpenRead(path);
            var item = JsonSerializer.Deserialize<Envelope<T>>(stream);
            if (item?.Data == null || item.Digest != Digest(item.Data))
                throw new InvalidDataException("生产数据校验失败，请核对备份。文件 " + Path.GetFileName(path));
            return item.Data;
        }
        catch (JsonException ex) { throw new InvalidDataException("生产数据格式损坏。文件 " + Path.GetFileName(path), ex); }
    }

    private static string VersionKey(string name)
    {
        if (!RecipeStore.ValidName(name)) throw new InvalidDataException("配方名称无效。");
        return Digest(name.ToUpperInvariant()) + "-";
    }

    public void Archive(Recipe recipe)
    {
        var copy = RecipeStore.Clone(recipe);
        RecipeStore.Validate(copy);
        using var guard = Acquire();
        string path = Path.Combine(_versions, $"{VersionKey(copy.Name)}{copy.Revision}.json");
        if (File.Exists(path))
        {
            if (Digest(Read<ArchivedRecipe>(path).Recipe) == Digest(copy)) return;
            throw new InvalidDataException($"{copy.Name} R{copy.Revision} 已有不同内容，请保存为新版本。");
        }
        Write(path, new ArchivedRecipe(DateTimeOffset.UtcNow, copy), false);
    }

    private IEnumerable<ArchivedRecipe> Versions(string prefix)
    {
        foreach (var path in Directory.EnumerateFiles(_versions, prefix + "*.json"))
        {
            var row = Read<ArchivedRecipe>(path);
            var recipe = row.Recipe;
            if (recipe == null || recipe.Revision < 1 || row.Saved == default ||
                Path.GetFileName(path) != $"{VersionKey(recipe.Name)}{recipe.Revision}.json")
                throw new InvalidDataException("配方版本索引不一致，请核对归档。");
            yield return row;
        }
    }

    public ArchivedRecipe[] ReadVersions()
    {
        using var guard = Acquire();
        return Versions("").OrderByDescending(x => x.Saved).ToArray();
    }

    public int NextRevision(string name, int minimum)
    {
        using var guard = Acquire();
        int last = Versions(VersionKey(name)).Select(x => x.Recipe.Revision).DefaultIfEmpty().Max();
        if (last == int.MaxValue) throw new InvalidDataException("配方版本号已达上限。");
        return Math.Max(minimum, last + 1);
    }

    public RunPlan? ReadPlan(string runId)
    {
        var plan = ReadPlanFile(runId);
        if (plan == null) return null;
        using var guard = Acquire();
        if (Load().Runs.TryGetValue(runId, out var run) && run.Hash != plan.Hash)
            throw new InvalidDataException("计划与运行号对应的摘要不一致，已停止回看。");
        return plan;
    }

    private RunPlan? ReadPlanFile(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 200 || runId[0] == '.' || runId[^1] == '.'
            || runId.Contains("..") || runId.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.')))
            throw new InvalidDataException("运行编号无效，无法查看计划。");
        string directory = Path.Combine(_root, "plans");
        string path = Path.Combine(directory, runId + ".json");
        CheckPath(_root);
        CheckPath(directory);
        CheckPath(path);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            // Recompute from the original fields. A newer Recipe may have additional defaults.
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Recipe", out var recipe) || !root.TryGetProperty("Alignment", out var alignment)
                || !root.TryGetProperty("Blocks", out var blocks))
                throw new InvalidDataException("计划记录缺失必要字段。");
            var plan = root.Deserialize<RunPlan>();
            if (plan?.Recipe == null || plan.Alignment == null || plan.Blocks is not { Length: > 0 }
                || plan.Hash != Digest(new { Recipe = recipe, Alignment = alignment, Blocks = blocks }))
                throw new InvalidDataException("计划内容与摘要不符，已停止回看。");
            return plan;
        }
        catch (JsonException ex) { throw new InvalidDataException("运行计划文件损坏，无法回看。", ex); }
    }
}
