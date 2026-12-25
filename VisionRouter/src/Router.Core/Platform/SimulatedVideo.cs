using VisionMotion.Platform;

namespace Router.Core;

/// <summary>Continuous demonstration feed. No file, system camera, or controller is opened.</summary>
public sealed class SimulatedVideo : ICameraSource
{
    public const int Width = 512, Height = 384;
    public const string Serial = "SIM-MONO-01";
    public const string PanelSerial = "SIM-PANEL-01";
    private readonly GrayFrame? _panel;
    private string Device => _panel == null ? Serial : PanelSerial;

    public SimulatedVideo() { }
    public SimulatedVideo(GrayFrame panel) => _panel=panel;
    private static readonly Lazy<byte[]> Background = new(DrawScene);
    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private long _number;
    private bool _reading, _disposed;

    public ValueTask<IReadOnlyList<CameraDescriptor>> DiscoverAsync(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ValueTask.FromResult<IReadOnlyList<CameraDescriptor>>(
            [new CameraDescriptor(Device,_panel==null?"单色模拟相机":"整板模拟相机",true,[CameraTrigger.Continuous])]);
    }

    public ValueTask OpenAsync(CameraSettings settings, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session != null || _reading) throw new InvalidOperationException("相机会话仍在占用。");
            if (settings.DeviceId != Device || settings.Trigger != CameraTrigger.Continuous ||
                settings.ExposureUs != null || settings.GainDb != null)
                throw new NotSupportedException("模拟相机仅支持连续取景和默认参数。");
            _session = new();
            _number = 0;
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<GrayFrame> ReadAsync(string? triggerId, CancellationToken cancel)
    {
        if (triggerId != null) throw new NotSupportedException("连续模拟帧不接受触发请求。");
        CancellationTokenSource source;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session == null || _reading) throw new InvalidOperationException("请在已打开的会话中逐帧读取。");
            source = CancellationTokenSource.CreateLinkedTokenSource(_session.Token, cancel);
            _reading = true;
        }
        try
        {
            await Task.Delay(_panel==null?40:100, source.Token).ConfigureAwait(false);
            long n = ++_number;
            if(_panel!=null) return RenderPanel(_panel,n,source.Token);
            double phase = n * .049;
            double cx = 12 * Math.Sin(phase), cy = 8 * Math.Cos(phase * .71);
            var roi = SyntheticMark.Render(cx * .01, -cy * .01);
            var bytes = (byte[])Background.Value.Clone();
            // Surround the same test mark with low-contrast copper, traces and through-holes.
            for (int row = 0; row < 128; row++)
            for (int col = 0; col < 128; col++)
            {
                double d2 = (col - 64 - cx)*(col - 64 - cx) + (row - 64 - cy)*(row - 64 - cy);
                int i = (row + Height/2 - 64) * Width + col + Width/2 - 64;
                if (d2 < 42 * 42) bytes[i] = roi[row * 128 + col];
                else if (d2 < 44 * 44) bytes[i] = 111;
            }
            source.Token.ThrowIfCancellationRequested();
            return new(Serial, n, DateTimeOffset.UtcNow, Width, Height, Width, bytes);
        }
        finally
        {
            source.Dispose();
            lock (_gate) _reading = false;
        }
    }

    public ValueTask CloseAsync()
    {
        CancellationTokenSource? old;
        lock (_gate) { old = _session; _session = null; }
        old?.Cancel();
        old?.Dispose();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) _disposed = true;
        return CloseAsync();
    }

    private static GrayFrame RenderPanel(GrayFrame frame,long n,CancellationToken cancel)
    {
        // A small change in fixture position prevents stale pixel transforms from looking valid.
        int dx=(int)Math.Round(5*Math.Sin(n*.14)),dy=(int)Math.Round(4*Math.Cos(n*.11));
        int w=frame.Width,h=frame.Height;
        var data=new byte[checked(w*h)];
        int count=w-Math.Abs(dx);
        if(count<1 || h<=Math.Abs(dy))throw new InvalidDataException("整板模拟源尺寸过小。");
        for(int row=Math.Max(0,-dy); row<Math.Min(h,h-dy); row++)
        {
            frame.Pixels.Span.Slice(row*frame.Stride+Math.Max(0,-dx),count)
                .CopyTo(data.AsSpan((row+dy)*w+Math.Max(0,dx),count));
        }
        cancel.ThrowIfCancellationRequested();
        return new(PanelSerial,n,DateTimeOffset.UtcNow,w,h,w,data);
    }

    private static byte[] DrawScene()
    {
        var pixels = new byte[Width * Height];
        var noise = new Random(710);
        for (int row = 0; row < Height; row++)
        for (int col = 0; col < Width; col++)
        {
            double x = col - 256 - .052 * (row-192);
            double y = row - 192 + .052 * (col-256);
            double u = Math.Abs(y);
            double value = 79;
            for (int i = 0; i < 4; i++)
            {
                var traceY = 14 + 13*i + Math.Clamp(x + 165 - i*5,0,90);
                if (Math.Abs(u-traceY)<2.5) value = 160;
            }
            if (u > 144 && u < 177 && x > -146 && x < 99 && (x+146)%26 < 11) value=194;
            var ring=Math.Sqrt((x+186)*(x+186)+(y+102)*(y+102));
            if (ring < 43) value=ring<32 ? 36 : 187;
            var pad = Math.Max(Math.Abs(x-166)-69,Math.Abs(y)-48);
            if (pad < 5) value=pad<0?183:35;
            if (Math.Abs(col-256)<=65 && Math.Abs(row-192)<=65) value=76;
            double shade=1-(x*x+y*y)/310000.0;
            pixels[row * Width + col]=(byte)Math.Clamp((int)(value*shade)+noise.Next(-7,8),0,244);
        }
        return pixels;
    }
}
