using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using static Router.Core.Geometry2D;

namespace Router.Core;

public static class RecipeStore
{
    private const int MaxFileBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions FileOptions = CreateOptions();

    public static Recipe Demo()
    {
        var features = new List<Feature>();
        foreach (int top in new[] { 100, 56 })
        foreach (int x in new[] { 59, 141 })
        foreach (int y in new[] { top, top - 36 })
            features.Add(new($"T{features.Count + 1:00}", new(x - 5, y), new(x + 5, y)));

        return new("PANEL-04", 1, 200, 120, [new(10, 10), new(190, 10), new(18, 110)],
            [.. features], 1.6, 30, -1.8, 8, []);
    }

    /// <summary>仅复制数据，允许界面保留尚未通过预检的编辑草稿。</summary>
    public static Recipe Clone(Recipe recipe)
    {
        Require(recipe != null && recipe.Marks != null && recipe.Features != null && recipe.Obstacles != null,
            "配方缺失或 Mark、图元、禁区列表为空值");
        // Feature 与 KeepOut 均为仅含值和字符串的不可变记录。
        return recipe with
        {
            Marks = [.. recipe.Marks], Features = [.. recipe.Features], Obstacles = [.. recipe.Obstacles]
        };
    }

    /// <summary>文件导入、保存和仿真预览使用同一套几何及行程预检。</summary>
    public static void Validate(Recipe recipe) => _ = ToolpathEditor.Preflight(recipe);

    internal static void ValidateMarks(Recipe recipe)
    {
        Require(recipe != null, "缺少配方");
        Require(recipe.PanelIndex >= 0, "仿真装夹序号必须非负");
        if (recipe.Calibration is { } c)
        {
            Require(c.MmPerPixel is >= 0.001 and <= 0.1, "像素比例应为 0.001～0.1 mm/px");
            Require(c.CameraAngleDeg is >= -180 and <= 180, "相机安装角应为 −180°～180°");
            Require(ValidOffset(c.CameraOffset), "相机偏置 X、Y 应在 ±100 mm 以内");
            Require(ValidOffset(c.ToolOffset), "刀轴偏置 X、Y 应在 ±100 mm 以内");
        }
        Require(recipe.Width is > 0 and <= 320 && recipe.Height is > 0 and <= 220, "板尺寸超出仿真范围");
        Require(recipe.Marks is { Length: 3 } && recipe.Marks.All(p => OnBoard(p, recipe)),
            "需要位于板内的三个有限 Mark 坐标 A、B、C");
    }

    private static bool ValidOffset(XY offset) => Math.Abs(offset.X) <= 100 && Math.Abs(offset.Y) <= 100;

    internal static void ValidateTool(Recipe recipe)
    {
        Require(recipe != null && Enum.IsDefined(recipe.Tool), "缺少配方或刀具类型无效");
        Require(recipe.ToolDiameter is >= 0.1 and <= 10, "仿真刀径应为 0.1～10 mm");
        Require(recipe.CutZ is >= -5 and < 0, "切削 Z 应在 -5 mm 至板面以下");
    }

    internal static void ValidateFields(Recipe recipe)
    {
        Require(recipe.SchemaVersion == 1, $"不支持配方格式版本 {recipe.SchemaVersion}");
        Require(ValidName(recipe.Name) && recipe.Revision >= 1, "配方名称或版本号无效");
        ValidateTool(recipe);
        Require(recipe.Feed is >= 0.1 and <= 200, "仿真进给应为 0.1～200 mm/s");
        Require(recipe.ClearanceZ is >= 1 and <= 30, "净空 Z 应为 1～30 mm");
        Require(recipe.Features.Length is >= 1 and <= 2048, "需要 1～2048 条图元");
        ValidateKeepOuts(recipe);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in recipe.Features)
        {
            Require(f != null && ValidName(f.Id), "图元或图元编号无效");
            Require(ids.Add(f.Id), $"图元编号重复 {f.Id}");
            Require(Enum.IsDefined(f.Kind) && Enum.IsDefined(f.Side), $"{f.Id} 图元类型或保留侧无效");
            Require(OnBoard(f.From, recipe) && OnBoard(f.To, recipe), $"{f.Id} 端点无效或超出板范围");
            Require(Distance(f.From, f.To) > 1e-6, $"{f.Id} 起终点重合，不支持零长或整圆");
            if (f.Kind == GeometryKind.Line)
                Require(f.Center == null && !f.Clockwise, $"{f.Id} 直线不能指定圆心或顺时针方向");
        }

    }

    public static void ValidateKeepOuts(Recipe recipe)
    {
        Require(recipe?.Obstacles != null && recipe.Obstacles.Length <= 256, "禁区列表缺失或数量超过 256");
        Require(recipe.ClearanceZ is >= 1 and <= 30, "净空 Z 应为 1～30 mm");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var box in recipe.Obstacles)
        {
            Require(box != null && ValidName(box.Id), "禁区或禁区编号无效");
            Require(ids.Add(box.Id), $"禁区编号重复 {box.Id}");
            Require(box.Width > 0 && box.Height > 0 && OnBoard(new(box.X, box.Y), recipe) &&
                OnBoard(new(box.X + box.Width, box.Y + box.Height), recipe), $"{box.Id} 禁区尺寸或位置无效");
            Require(box.TopZ >= 0 && box.TopZ < recipe.ClearanceZ, $"{box.Id} 禁区高度无效或净空不足");
        }
    }

    internal static bool ValidName(string s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= 100 && s == s.Trim() && !s.Any(char.IsControl);

    public static Recipe Load(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path), "缺少配方文件路径");
        using var file = File.OpenRead(path);
        Require(file.Length is > 0 and <= MaxFileBytes, "配方文件为空或大于 4 MiB");
        try
        {
            using var document = JsonDocument.Parse(file, new() { MaxDepth = 12 });
            // .NET 8 延迟解码属性名，残缺的 Unicode 转义会在读取 Name 时失败。
            try { CheckUniqueKeys(document.RootElement); }
            catch (InvalidOperationException ex) { throw new InvalidDataException("配方字段名编码无效", ex); }
            var recipe = document.Deserialize<Recipe>(FileOptions);
            Require(recipe != null, "缺少配方内容");
            Require(recipe.PanelIndex == 0, "配方文件不能指定运行装夹序号");
            Validate(recipe);
            return recipe;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"配方 JSON 格式或字段无效 {ex.Path}", ex);
        }
    }

    public static void Save(string path, Recipe recipe)
    {
        Require(!string.IsNullOrWhiteSpace(path), "缺少配方文件路径");
        var copy = Clone(recipe);
        Require(copy.PanelIndex >= 0, "仿真装夹序号必须非负");
        copy = copy with { PanelIndex = 0 };
        Validate(copy);
        var content = JsonSerializer.SerializeToUtf8Bytes(copy, FileOptions);
        Require(content.Length <= MaxFileBytes, "配方文件大于 4 MiB");
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target);
        Require(directory != null && Path.GetFileName(target).Length > 0, "配方文件路径无效");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        // 缺少 X、Y、TopZ 等数值时，禁止把反序列化的默认 0 当成真实数据。
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(Recipe) || info.Type == typeof(Feature) ||
                info.Type == typeof(KeepOut) || info.Type == typeof(XY) || info.Type == typeof(MachineCalibration))
                foreach (var property in info.Properties)
                {
                    // 只向旧配方开放新增可选项。进程通信和运行归档使用独立的序列化设置。
                    property.IsRequired = info.Type != typeof(Recipe) ||
                        property.Name is not (nameof(Recipe.Tool) or nameof(Recipe.Calibration) or nameof(Recipe.PanelIndex));
                    if (info.Type == typeof(Recipe) && property.Name == nameof(Recipe.PanelIndex))
                        property.ShouldSerialize = static (_, _) => false;
                }
        });
        return new()
        {
            TypeInfoResolver = resolver, WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    private static void CheckUniqueKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in element.EnumerateObject())
            {
                var name = item.Name;
                if (!keys.Add(name)) throw new InvalidDataException($"配方字段重复 {name}");
                CheckUniqueKeys(item.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckUniqueKeys(item);
    }
}
