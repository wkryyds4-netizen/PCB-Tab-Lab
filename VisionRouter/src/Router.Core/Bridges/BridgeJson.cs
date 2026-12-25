using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using static Router.Core.Geometry2D;

namespace Router.Core;

internal static class BridgeJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    internal static BridgeBatch Read(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path), "请指定本地候选 JSON 文件");
        string file = Path.GetFullPath(path);
        Require(Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase),
            "仅支持本地 .json 候选文件");
        if (OperatingSystem.IsWindows())
        {
            Require(Path.GetPathRoot(file) is { Length: 3 } && !file.AsSpan(2).Contains(':') &&
                new DriveInfo(file[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram,
                "请将候选 JSON 保存在本机磁盘");
        }
        // 沿路径从根目录检查，拒绝经符号链接、联接点等跳转到其它位置。
        var info = new FileInfo(file);
        var directories = new Stack<DirectoryInfo>();
        for (var d = info.Directory; d != null; d = d.Parent) directories.Push(d);
        foreach (var directory in directories)
            Require(!directory.Attributes.HasFlag(FileAttributes.ReparsePoint), "候选路径不能经过重解析点");
        Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint), "候选文件不存在或为链接");
        using var stream = File.OpenRead(file);
        Require(stream.Length is > 0 and <= 1024 * 1024, "候选 JSON 为空或超过 1 MiB");
        try
        {
            using var document = JsonDocument.Parse(stream, new() { MaxDepth = 8 });
            CheckKeys(document.RootElement);
            return document.Deserialize<BridgeBatch>(Options) ?? throw new InvalidDataException("缺少候选内容");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"候选 JSON 格式错误、字段缺失或包含未知字段 {ex.Path ?? "$"}", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("候选 JSON 编码无效", ex);
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(BridgeBatch) || info.Type == typeof(BridgeCandidate) || info.Type == typeof(XY))
                foreach (var property in info.Properties) property.IsRequired = true;
        });
        return new() { TypeInfoResolver = resolver, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    }

    private static void CheckKeys(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"候选 JSON 字段重复 {property.Name}");
                CheckKeys(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var child in node.EnumerateArray()) CheckKeys(child);
    }
}
