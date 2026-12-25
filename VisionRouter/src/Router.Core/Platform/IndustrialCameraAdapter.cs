using VisionMotion.Platform;

namespace Router.Core;

/// <summary>No SDK is installed. Never search for or open a system webcam as a fallback.</summary>
public sealed class IndustrialCameraAdapter : ICameraSource
{
    private const string Reason = "工业相机 SDK 未接入，未打开设备。";
    public ValueTask<IReadOnlyList<CameraDescriptor>> DiscoverAsync(CancellationToken cancel) =>
        ValueTask.FromResult<IReadOnlyList<CameraDescriptor>>(Array.Empty<CameraDescriptor>());
    public ValueTask OpenAsync(CameraSettings settings, CancellationToken cancel) =>
        ValueTask.FromException(new NotSupportedException(Reason));
    public ValueTask<GrayFrame> ReadAsync(string? triggerId, CancellationToken cancel) =>
        ValueTask.FromException<GrayFrame>(new NotSupportedException(Reason));
    public ValueTask CloseAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
