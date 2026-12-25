using Router.Core;

namespace Router.Tests;

internal static partial class Regression
{
    private static XY[] Design() => [new(0, 0), new(200, 0), new(30, 80)];

    private static void NearPoint(XY expected, XY actual, double tolerance = 1e-7)
    {
        Near(expected.X, actual.X, tolerance);
        Near(expected.Y, actual.Y, tolerance);
    }

    private static IEnumerable<(string, Action)> RegistrationCases()
    {
        yield return ("R01 配准算例 +1° 平移 (40, 20)，点位留存为快照", () =>
        {
            XY[] measured = [new(40, 20), new(239.969539031, 23.490481287), new(68.599238340, 100.511387806)];
            var result = Registration.Fit(Design(), measured);
            Near(1, result.AngleDeg);
            NearPoint(new(40, 20), result.Translation);
            Near(0, result.CheckError, 1e-8);
            measured[0] = new(99, 99);
            NearPoint(new(40, 20), result.Measured[0]);
        });
        yield return ("R02 AB 微差由中点平摊，C 偏移只改变独立残差", () =>
        {
            var result = Registration.Fit(Design(), [new(0, 0), new(200.04, 0), new(30.02, 80.04)]);
            Near(0, result.AngleDeg);
            NearPoint(new(0.02, 0), result.Translation);
            Near(0.04, result.CheckError);
        });
        yield return ("R03 顺时针旋转、非水平基线、设计原点偏置", () =>
        {
            var result = Registration.Fit([new(1, 2), new(1, 82), new(31, 2)],
                [new(12, 49), new(92, 49), new(12, 19)]);
            Near(-90, result.AngleDeg);
            NearPoint(new(10, 50), result.Translation);
            Near(0, result.CheckError);
        });
        yield return ("R04 基线最小长度和 C 最小高度含边界，略低即拒绝", () =>
        {
            XY[] boundary = [new(0, 0), new(50, 0), new(10, 10)];
            Near(0, Registration.Fit(boundary, boundary).CheckError);
            XY[] shortBase = [boundary[0], new(49.999, 0), boundary[2]];
            XY[] lowC = [boundary[0], boundary[1], new(10, 9.999)];
            Reject<InvalidDataException>(() => Registration.Fit(shortBase, shortBase));
            Reject<InvalidDataException>(() => Registration.Fit(boundary, lowC));
            Reject<InvalidDataException>(() => Registration.Fit(lowC, boundary));
        });
        yield return ("R05 长度、镜像、错序、共线、第三点超差拒绝", () =>
        {
            var d = Design();
            // C 与 AB 的中点偏差保持一致，确保长度超差不能被独立残差掩盖。
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[0], new(200.11, 0), new(30.055, 80)]));
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[0], d[1], new(30, -80)]));
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[1], d[0], d[2]]));
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[0], d[1], new(30, 0)]));
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[0], d[1], new(30.051, 80)]));
        });
        yield return ("R06 缺少检查点、NaN 或无穷坐标拒绝", () =>
        {
            var d = Design();
            Reject<InvalidDataException>(() => Registration.Fit(d, d[..2]));
            Reject<InvalidDataException>(() => Registration.Fit(d, [d[0], d[1], new(double.NaN, 80)]));
            Reject<InvalidDataException>(() => Registration.Fit([d[0], new(200, double.PositiveInfinity), d[2]], d));
        });
        yield return ("R07 实测长度偏差 0.10、C 残差 0.05 恰在上限", () =>
        {
            var d = Design();
            var a = Registration.Fit(d, [d[0], new(200.10, 0), new(30.05, 80.05)]);
            NearPoint(new(0.05, 0), a.Translation);
            Near(0.05, a.CheckError);
        });
        yield return ("R08 仿真曝光和滑台偏置核对算例，反算板坐标", () =>
        {
            var recipe = RecipeStore.Demo();
            var a = Registration.Locate(recipe);
            Near(1, a.AngleDeg);
            NearPoint(new(40, 20), a.Translation);
            Near(0, a.CheckError);
            NearPoint(new(49.823952887, 30.173001016), a.Measured[0]);
            // output/examples/registration_check.py 的已知答案，防止正反变换同时漏扣刀轴偏置。
            XY p = new(100, 25), q = new(136.548459355, 44.741433023);
            NearPoint(q, Registration.ToAxis(p, a));
            NearPoint(p, Registration.ToBoard(q, a));
            Reject<InvalidDataException>(() => Registration.Locate(recipe, mismatch: true));
            Reject<InvalidDataException>(() => Registration.ToAxis(p, a with { AngleDeg = double.NaN }));
            Reject<InvalidDataException>(() => Registration.ToBoard(new(double.PositiveInfinity, 0), a));
        });
    }
}
