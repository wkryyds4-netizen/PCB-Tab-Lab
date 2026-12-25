using Router.Core;
using VisionMotion.Platform;
using RoutingProcess = VisionMotion.Platform.IProcessModule<Router.Core.Recipe, Router.Core.Alignment, Router.Core.RunPlan>;

namespace Router.Tests;

internal static partial class Regression
{
    // 第二种工艺只使用平台的单行灰度帧。找到卷材标记后按节距排版，单位为像素。
    private sealed record LabelJob(GrayFrame Strip, int Pitch, int Count);
    private sealed class LabelLayout : IProcessModule<LabelJob, int, int[]>
    {
        public int Locate(LabelJob job)
        {
            var x = job.Strip.Pixels.Span[..job.Strip.Width].IndexOf((byte)255);
            return x >= 0 ? x : throw new InvalidDataException("未找到标签起印标记");
        }

        public int[] Compile(LabelJob job, int location) =>
            Enumerable.Range(0, job.Count).Select(i => location + i * job.Pitch).ToArray();

        public int[] Preview(LabelJob job) => Compile(job, Locate(job));
    }

    private sealed class CheckMarkAnalyzer : IFrameAnalyzer<Spot>
    {
        public List<GrayFrame> Frames { get; } = [];
        public Spot Analyze(GrayFrame frame)
        {
            Frames.Add(frame);
            var spot = new RoundSpotAnalyzer().Analyze(frame);
            // 只在外部分析器中给检查点增加 0.20 mm，验证工艺实际消费了注入模块的结果。
            return frame.TriggerId == "C" ? spot with { X = spot.X + 20 } : spot;
        }
    }

    // 控制台入口接收 Action。保留异步异常并保证每个用例等到相机释放后才返回。
    private static Action CameraCase(string id, Func<ICameraSource, Task> test)
    {
        async Task Run()
        {
            await using var camera = RouterModules.Default.Create<ICameraSource>(id);
            await test(camera);
        }
        return () => Run().GetAwaiter().GetResult();
    }

    private static async Task RejectAsync<T>(Func<Task> attempt) where T : Exception
    {
        try { await attempt().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (T) { return; }
        throw new InvalidOperationException($"应抛出 {typeof(T).Name}");
    }

    private static IEnumerable<(string, Action)> PlatformCases()
    {
        yield return ("P01 注册表锁定前后、重复键、空工厂和未知模块", () =>
        {
            var catalog = new ModuleCatalog().Register("label", () => new LabelLayout());
            Reject<InvalidOperationException>(() => catalog.Create<LabelLayout>("label"));
            Reject<InvalidOperationException>(() => catalog.Register("label", () => new LabelLayout()));
            Reject<ArgumentException>(() => catalog.Register(" ", () => new LabelLayout()));
            Reject<ArgumentNullException>(() => catalog.Register<LabelLayout>("bad", null!));
            catalog.Register<LabelLayout>("empty", () => null!).Seal();
            Reject<InvalidOperationException>(() => catalog.Create<LabelLayout>("empty"));
            Reject<InvalidOperationException>(() => catalog.Register("extra", () => new LabelLayout()));
            Reject<NotSupportedException>(() => catalog.Create<LabelLayout>("missing"));
            Reject<NotSupportedException>(() => catalog.Create<ICameraSource>("label"));
            Check(!ReferenceEquals(catalog.Create<LabelLayout>("label"), catalog.Create<LabelLayout>("label")));
        });

        yield return ("P02 标签排版和分板工艺共用注册表，按接口类型独立解析", () =>
        {
            var catalog = new ModuleCatalog()
                .Register<RoutingProcess>("layout", () => RouterModules.Milling())
                .Register<IProcessModule<LabelJob, int, int[]>>("layout", () => new LabelLayout()).Seal();
            var labels = catalog.Create<IProcessModule<LabelJob, int, int[]>>("layout");
            var strip = new GrayFrame("roll", 1, DateTimeOffset.UnixEpoch, 5, 1, 6, [0, 0, 255, 0, 0, 255]);
            var job = new LabelJob(strip, 12, 3);
            Check(labels.Locate(job) == 2);
            Check(labels.Preview(job).SequenceEqual(new[] { 2, 14, 26 }));
            Check(labels.Compile(job, 4).SequenceEqual(new[] { 4, 16, 28 }));
            var board = catalog.Create<RoutingProcess>("layout").Preview(RecipeStore.Demo());
            Check(board.Blocks.Length == 8 && board.Recipe.Name == "PANEL-04");
        });

        yield return ("P03 工业 SDK 缺席时枚举为空，指定模拟序列号也不能取帧",
            CameraCase(RouterModules.Industrial, async camera =>
            {
                Check(camera is IndustrialCameraAdapter);
                Check((await camera.DiscoverAsync(default)).Count == 0);
                var settings = new CameraSettings(SimulatedVideo.Serial, CameraTrigger.Continuous);
                await RejectAsync<NotSupportedException>(() => camera.OpenAsync(settings, default).AsTask());
                await RejectAsync<NotSupportedException>(() => camera.ReadAsync(null, default).AsTask());
                await camera.CloseAsync();
            }));

        yield return ("P04 图像独立持有像素，跨行填充和偏心圆斑坐标正确", () =>
        {
            const int width = 164, height = 148, stride = 183;
            var buffer = new byte[stride * height];
            Array.Fill(buffer, (byte)255); // 饱和的周边与填充字节不得被当成检测窗口。
            var pixels = Discs((77, 55));
            for (int y = 0; y < 128; y++)
                Array.Copy(pixels, y * 128, buffer, (y + 10) * stride + 18, 128);
            var frame = new GrayFrame("roi", 5, DateTimeOffset.UnixEpoch, width, height, stride, buffer, "C");
            Array.Clear(buffer);
            Check(frame is { SourceId: "roi", Sequence: 5, TriggerId: "C", Width: width, Height: height, Stride: stride });
            Check(frame.CapturedAt == DateTimeOffset.UnixEpoch && frame.Pixels.Span[stride - 1] == 255);
            var detector = RouterModules.Default.Create<IFrameAnalyzer<Spot>>(RouterModules.Dot);
            var spot = detector.Analyze(frame);
            Near(95, spot.X);
            Near(65, spot.Y);
            Check(spot.Score is >= 0.90 and <= 1);
        });

        yield return ("P05 非法帧标识、步长、长度溢出和过小视野被拒绝", () =>
        {
            var t = DateTimeOffset.UnixEpoch;
            Reject<ArgumentException>(() => new GrayFrame(" ", 1, t, 1, 1, 1, [0]));
            Reject<InvalidDataException>(() => new GrayFrame("a", 0, t, 1, 1, 1, [0]));
            Reject<InvalidDataException>(() => new GrayFrame("a", 1, default, 1, 1, 1, [0]));
            Reject<InvalidDataException>(() => new GrayFrame("a", 1, t, 3, 1, 2, [0, 0]));
            Reject<InvalidDataException>(() => new GrayFrame("a", 1, t, 2, 2, 3, [0, 0, 0, 0]));
            Reject<InvalidDataException>(() => new GrayFrame("a", 1, t, 1, 65536, 65536, []));
            var small = new GrayFrame("a", 1, t, 127, 128, 128, new byte[128 * 128]);
            Reject<InvalidDataException>(() => new RoundSpotAnalyzer().Analyze(small));
        });

        var live = new CameraSettings(SimulatedVideo.Serial, CameraTrigger.Continuous);
        yield return ("P06 连续源仅接受声明的配置，顺序取帧并独立分析",
            CameraCase(RouterModules.Video, async camera =>
            {
                var d = (await camera.DiscoverAsync(default)).Single();
                Check(d.Simulated && d.DeviceId == live.DeviceId && d.Triggers is [CameraTrigger.Continuous]);
                await RejectAsync<InvalidOperationException>(() => camera.ReadAsync(null, default).AsTask());
                foreach (var invalid in new[] { live with { DeviceId = "invalid" }, live with { Trigger = CameraTrigger.Software },
                             live with { Trigger = CameraTrigger.External }, live with { ExposureUs = 10 }, live with { GainDb = 1 } })
                    await RejectAsync<NotSupportedException>(() => camera.OpenAsync(invalid, default).AsTask());
                await camera.OpenAsync(live, default);
                await RejectAsync<InvalidOperationException>(() => camera.OpenAsync(live, default).AsTask());
                await RejectAsync<NotSupportedException>(() => camera.ReadAsync("A", default).AsTask());
                var a = await camera.ReadAsync(null, default);
                var original = a.Pixels.ToArray();
                var b = await camera.ReadAsync(null, default);
                Check(a.Sequence == 1 && b.Sequence == 2 && a.SourceId == d.DeviceId && b.SourceId == d.DeviceId);
                Check(a.TriggerId == null && b.TriggerId == null && a.Width == SimulatedVideo.Width && a.Height == SimulatedVideo.Height);
                Check(a.Pixels.Span.SequenceEqual(original) && !b.Pixels.Span.SequenceEqual(original));
                var spot = RouterModules.Default.Create<IFrameAnalyzer<Spot>>(RouterModules.Dot).Analyze(a);
                Check(Math.Abs(spot.X - a.Width / 2) <= 13 && Math.Abs(spot.Y - a.Height / 2) <= 9);
            }));

        yield return ("P07 在途读取互斥，主动取消后同一会话可继续取帧",
            CameraCase(RouterModules.Video, async camera =>
            {
                await camera.OpenAsync(live, default);
                using var cancel = new CancellationTokenSource();
                var pending = camera.ReadAsync(null, cancel.Token).AsTask();
                await RejectAsync<InvalidOperationException>(() => camera.ReadAsync(null, default).AsTask());
                cancel.Cancel();
                await RejectAsync<OperationCanceledException>(() => pending);
                var next = await camera.ReadAsync(null, default);
                Check(next.Sequence == 1 && next.SourceId == live.DeviceId);
            }));

        yield return ("P08 关闭和释放均解除待读，关闭后可重开，释放后不可重开",
            CameraCase(RouterModules.Video, async camera =>
            {
                await camera.OpenAsync(live, default);
                var pending = camera.ReadAsync(null, default).AsTask();
                await camera.CloseAsync();
                await RejectAsync<OperationCanceledException>(() => pending);
                await RejectAsync<InvalidOperationException>(() => camera.ReadAsync(null, default).AsTask());
                await camera.OpenAsync(live, default);
                Check((await camera.ReadAsync(null, default)).Sequence == 1);
                var final = camera.ReadAsync(null, default).AsTask();
                await camera.DisposeAsync();
                await RejectAsync<OperationCanceledException>(() => final);
                await RejectAsync<ObjectDisposedException>(() => camera.OpenAsync(live, default).AsTask());
            }));

        yield return ("P09 注册工艺的预演、重新定位编译和直接规划哈希相同，错标拒绝", () =>
        {
            var process = RouterModules.Default.Create<RoutingProcess>(RouterModules.Routing);
            foreach (var job in new[] { RecipeStore.Demo(), TwoBlocks() })
            {
                var preview = process.Preview(job);
                var compiled = process.Compile(job, process.Locate(job));
                Check(preview.Hash == compiled.Hash && compiled.Hash == Planner.Preview(job).Hash);
                Check(preview.Hash != process.Preview(job with { Feed = job.Feed + 1 }).Hash);
            }
            var fault = RouterModules.Default.Create<RoutingProcess>(RouterModules.RoutingFault);
            Reject<InvalidDataException>(() => fault.Preview(RecipeStore.Demo()));
            Reject<InvalidDataException>(() => fault.Locate(RecipeStore.Demo()));
            var factory = RouterModules.Default.Create<ISimulationCardFactory>(RouterModules.VirtualAxes);
            using var card = factory.Create(new(0, 0, 8), 1, false);
            Check(card is VirtualMotionCard && card.Open().Simulated);
        });

        yield return ("P10 工艺按 A、B、C 触发顺序调用注入的分析器，独立残差阻断预演", () =>
        {
            var analyzer = new CheckMarkAnalyzer();
            var process = new MillingProcess(analyzer);
            Reject<InvalidDataException>(() => process.Preview(RecipeStore.Demo()));
            Check(analyzer.Frames.Select(f => f.TriggerId).SequenceEqual(new[] { "A", "B", "C" }));
            Check(analyzer.Frames.Select(f => f.Sequence).SequenceEqual(new long[] { 1, 2, 3 }));
        });

        yield return ("P11 播放直线和块间空移，区分切削、退刀、停稳等待和再次进刀", () =>
        {
            var recipe = WithFeatures(new Feature("L1", new(20, 30), new(40, 30)),
                new Feature("L2", new(70, 70), new(70, 80))) with { Feed = 10, ClearanceZ = 6, CutZ = -2 };
            var plan = RouterModules.Milling().Preview(recipe);
            var player = new PathPlayback(plan);
            // 8 mm 进退刀、30-40-50 直角三角形空移，按仿真速度分别需 0.5、0.4、0.4 秒。
            Near(30, player.CutLength);
            Near(50, player.TransferLength);
            Near(0.5, player.CutStart(0));
            Near(2, player.CutDuration(0));
            Near(3.95, player.CutStart(1));
            Near(1, player.CutDuration(1));
            Near(5.5, player.Duration);
            void At(double t, int index, MotionStage stage, XY board, double z, double progress)
            {
                var s = player.At(t);
                Check(s.Index == index && s.Stage == stage, $"t={t}，预期 {stage}，实际 {s.Stage}");
                NearPoint(board, Registration.ToBoard(new(s.Position.X, s.Position.Y), plan.Alignment));
                Near(z, s.Position.Z);
                Near(progress, s.CutProgress);
                Near(t, s.Seconds);
            }
            At(0, 0, MotionStage.Plunging, new(20, 30), 6, 0);
            At(0.25, 0, MotionStage.Plunging, new(20, 30), 2, 0);
            At(1, 0, MotionStage.Cutting, new(25, 30), -2, 0.25);
            At(2.7, 0, MotionStage.Retracting, new(40, 30), 2, 1);
            At(3, 0, MotionStage.PathEnded, new(40, 30), 6, 1);
            At(3.25, 1, MotionStage.Approaching, new(55, 50), 6, 0);
            At(3.7, 1, MotionStage.Plunging, new(70, 70), 2, 0);
            At(4.45, 1, MotionStage.Cutting, new(70, 75), -2, 0.5);
        });

        yield return ("P12 顺逆弧播放沿补偿后路径计程，反向拖动和外部修改不影响结果", () =>
        {
            foreach (bool clockwise in new[] { false, true })
            {
                var recipe = WithFeatures(new Feature("A", new(110, 60), new(100, 70), GeometryKind.Arc,
                    OffsetSide.KeepLeft, new(100, 60), clockwise));
                var plan = RouterModules.Milling().Preview(recipe);
                var player = new PathPlayback(plan);
                double radius = clockwise ? 9.2 : 10.8;
                double sweep = clockwise ? -1.5 * Math.PI : Math.PI / 2;
                Near(0, player.TransferLength);
                Near(radius * Math.Abs(sweep), player.CutLength, 0.01);
                Near(player.CutLength / recipe.Feed, player.CutDuration(0));
                Array.Clear(plan.Blocks[0].AxisPath);
                foreach (double f in new[] { 0.75, 0.1, 0.5, 0.75 })
                {
                    var s = player.At(player.CutStart(0) + f * player.CutDuration(0));
                    Check(s is { Index: 0, Stage: MotionStage.Cutting });
                    Near(recipe.CutZ, s.Position.Z);
                    Near(f, s.CutProgress);
                    var board = Registration.ToBoard(new(s.Position.X, s.Position.Y), plan.Alignment);
                    NearPoint(new(100 + radius * Math.Cos(f * sweep), 60 + radius * Math.Sin(f * sweep)), board, 0.0026);
                }
            }
        });

        yield return ("P13 八块逐段跳转，起止位置与进度准确，精确边界及两侧阶段正确", () =>
        {
            var plan = RouterModules.Milling().Preview(RecipeStore.Demo());
            var player = new PathPlayback(plan);
            const double dt = 1e-7;
            for (int i = 0; i < plan.Blocks.Length; i++)
            {
                var path = plan.Blocks[i].AxisPath;
                double start = player.CutStart(i), end = start + player.CutDuration(i);
                var a = player.At(start);
                var b = player.At(end);
                Check(a.Index == i && b.Index == i);
                Check(a.Stage == MotionStage.Cutting && b.Stage == MotionStage.Retracting);
                NearPoint(path[0], new(a.Position.X, a.Position.Y));
                NearPoint(path[^1], new(b.Position.X, b.Position.Y));
                Near(plan.Recipe.CutZ, a.Position.Z);
                Near(plan.Recipe.CutZ, b.Position.Z);
                Near(0, a.CutProgress);
                Near(1, b.CutProgress);
                Check(player.At(start - dt).Stage == MotionStage.Plunging);
                Check(player.At(start + dt).Stage == MotionStage.Cutting);
                Check(player.At(end - dt).Stage == MotionStage.Cutting);
                Check(player.At(end + dt).Stage == MotionStage.Retracting);
            }
        });

        yield return ("P14 终点停在最后一块净空，时间钳位，拒绝空计划和非有限时间", () =>
        {
            var plan = RouterModules.Milling().Preview(TwoBlocks());
            var player = new PathPlayback(plan);
            Check(player.At(-1) == player.At(0));
            var end = player.At(player.Duration);
            Check(end == player.At(player.Duration + 60));
            Check(end is { Index: 1, Stage: MotionStage.Settled, CutProgress: 1 });
            Near(player.Duration, end.Seconds);
            NearPoint(plan.Blocks[^1].AxisPath[^1], new(end.Position.X, end.Position.Y));
            Near(plan.Recipe.ClearanceZ, end.Position.Z);
            Check(player.At(player.Duration - 0.05).Stage == MotionStage.PathEnded);
            foreach (var t in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
                Reject<ArgumentOutOfRangeException>(() => player.At(t));
            Reject<InvalidDataException>(() => new PathPlayback(plan with { Blocks = [] }));
        });
    }
}
