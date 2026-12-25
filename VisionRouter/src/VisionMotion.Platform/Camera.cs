namespace VisionMotion.Platform;

public enum CameraTrigger { Continuous, Software, External }

public sealed record CameraDescriptor(string DeviceId, string Model, bool Simulated, CameraTrigger[] Triggers);
public sealed record CameraSettings(string DeviceId, CameraTrigger Trigger, double? ExposureUs = null, double? GainDb = null);

/// <summary>Owned Mono8 snapshot. Driver memory must not outlive a callback. Timestamps are not axis latches.</summary>
public sealed class GrayFrame
{
    public string SourceId { get; }
    public long Sequence { get; }
    public DateTimeOffset CapturedAt { get; }
    public string? TriggerId { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public ReadOnlyMemory<byte> Pixels { get; }

    public GrayFrame(string sourceId, long sequence, DateTimeOffset capturedAt, int width, int height,
        int stride, ReadOnlySpan<byte> pixels, string? triggerId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        if (sequence < 1 || capturedAt == default || width <= 0 || height <= 0 || stride < width ||
            (long)stride * height != pixels.Length)
            throw new InvalidDataException("图像尺寸、步长或采集标识无效。");
        SourceId = sourceId; Sequence = sequence; CapturedAt = capturedAt;
        Width = width; Height = height; Stride = stride;
        Pixels = pixels.ToArray();
        TriggerId = triggerId;
    }
}

/// <summary>Single reader. Cancellation and disposal must unblock a pending read. No implicit fallback.</summary>
public interface ICameraSource : IAsyncDisposable
{
    ValueTask<IReadOnlyList<CameraDescriptor>> DiscoverAsync(CancellationToken cancel);
    ValueTask OpenAsync(CameraSettings settings, CancellationToken cancel);
    ValueTask<GrayFrame> ReadAsync(string? triggerId, CancellationToken cancel);
    ValueTask CloseAsync();
}
