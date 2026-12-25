namespace VisionMotion.Platform;

/// <summary>Process-specific job and plan types stay outside the platform.</summary>
public interface IProcessModule<in TJob, TLocation, out TPlan>
{
    TLocation Locate(TJob job);
    TPlan Compile(TJob job, TLocation location);
    TPlan Preview(TJob job);
}

public interface IFrameAnalyzer<out TResult>
{
    TResult Analyze(GrayFrame frame);
}

/// <summary>Build once at startup. Registration is explicit, never load arbitrary DLLs from recipes.</summary>
public sealed class ModuleCatalog
{
    private readonly Dictionary<(Type, string), Func<object>> _factories = new();
    private bool _sealed;

    public ModuleCatalog Register<T>(string id, Func<T> factory) where T : class
    {
        if (_sealed) throw new InvalidOperationException("模块目录已锁定。");
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(factory);
        if (!_factories.TryAdd((typeof(T), id), () => factory() ?? throw new InvalidOperationException("工厂返回了空模块。")))
            throw new InvalidOperationException($"重复模块 {id}");
        return this;
    }

    public ModuleCatalog Seal() { _sealed = true; return this; }

    public T Create<T>(string id) where T : class
    {
        if (!_sealed) throw new InvalidOperationException("使用前请锁定模块目录。");
        if (!_factories.TryGetValue((typeof(T), id), out var factory))
            throw new NotSupportedException($"没有注册 {typeof(T).Name} / {id}");
        return (T)factory();
    }
}
