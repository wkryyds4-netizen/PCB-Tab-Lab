using System.Diagnostics.CodeAnalysis;

namespace Router.Core;

internal static class Geometry2D
{
    internal static XY Add(XY p, XY q) => new(p.X + q.X, p.Y + q.Y);
    internal static XY Sub(XY p, XY q) => new(p.X - q.X, p.Y - q.Y);
    internal static XY Scale(XY p, double k) => new(p.X * k, p.Y * k);
    internal static double Dot(XY p, XY q) => p.X * q.X + p.Y * q.Y;
    internal static double Cross(XY p, XY q) => p.X * q.Y - p.Y * q.X;
    internal static double Length(XY p) => Math.Sqrt(Dot(p, p));
    internal static double Distance(XY p, XY q) => Length(Sub(p, q));
    internal static bool IsFinite(XY p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    internal static bool InTravel(XY p, double margin = 0) =>
        p.X >= margin && p.X <= 320 - margin && p.Y >= margin && p.Y <= 220 - margin;

    internal static bool OnBoard(XY p, Recipe recipe, double margin = 0) =>
        p.X >= margin && p.X <= recipe.Width - margin && p.Y >= margin && p.Y <= recipe.Height - margin;

    internal static XY Rotate(XY p, double radians)
    {
        var (s, c) = Math.SinCos(radians);
        return new(c * p.X - s * p.Y, s * p.X + c * p.Y);
    }

    // 矩形沿线段法向、X、Y 投影均相交时，线段与矩形相交。
    private static bool Intersects(XY a, XY b, double x0, double y0, double x1, double y1)
    {
        if (Math.Min(a.X, b.X) > x1 || Math.Max(a.X, b.X) < x0 ||
            Math.Min(a.Y, b.Y) > y1 || Math.Max(a.Y, b.Y) < y0) return false;
        var v = Sub(b, a);
        var delta = new XY((x0 + x1) / 2 - a.X, (y0 + y1) / 2 - a.Y);
        return Math.Abs(Cross(v, delta)) <= (Math.Abs(v.X) * (y1 - y0) + Math.Abs(v.Y) * (x1 - x0)) / 2;
    }

    /// <summary>整段扫掠圆刀与闭矩形。膨胀后的四角为圆弧，避免对角误报。</summary>
    internal static bool Hits(XY a, XY b, KeepOut box, double radius)
    {
        double x0 = box.X, x1 = x0 + box.Width, y0 = box.Y, y1 = y0 + box.Height;
        double r = radius + 1e-10;
        if (!Intersects(a, b, x0 - r, y0 - r, x1 + r, y1 + r)) return false;
        if (Intersects(a, b, x0 - r, y0, x1 + r, y1) ||
            Intersects(a, b, x0, y0 - r, x1, y1 + r)) return true;

        var v = Sub(b, a);
        var vv = Dot(v, v);
        bool NearCorner(XY corner)
        {
            double t = vv == 0 ? 0 : Math.Clamp(Dot(Sub(corner, a), v) / vv, 0, 1);
            return Distance(Add(a, Scale(v, t)), corner) <= r;
        }
        return NearCorner(new(x0, y0)) || NearCorner(new(x0, y1)) ||
               NearCorner(new(x1, y0)) || NearCorner(new(x1, y1));
    }

    internal static void Require([DoesNotReturnIf(false)] bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }
}
