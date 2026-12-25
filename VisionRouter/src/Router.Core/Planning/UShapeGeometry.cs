using static Router.Core.Geometry2D;

namespace Router.Core;

/// <summary>平面 U 形示教与理想刀尖截面，二者可以独立选用。</summary>
public static class UShapeGeometry
{
    public static Feature Create(string id, XY from, XY to, XY bottom)
    {
        Require(RecipeStore.ValidName(id), "U 形图元编号无效");
        var feature = new Feature(id, from, to, GeometryKind.UShape, Center: bottom);
        Resolve(feature);
        return feature;
    }

    /// <summary>板面处的理想槽宽，单位 mm。避障与刀补仍取全刀径。</summary>
    public static double SurfaceWidth(Recipe r)
    {
        RecipeStore.ValidateTool(r);
        double depth = -r.CutZ;
        if (r.Tool == ToolProfile.Flat || depth >= r.ToolDiameter / 2) return r.ToolDiameter;
        return 2 * Math.Sqrt(depth * (r.ToolDiameter - depth));
    }

    // 编译外部配方也要经过同一套校验。参考点只提供垂直于开口的有向深度。
    internal static (XY Direction, XY Normal, double Radius, double Leg) Resolve(Feature f)
    {
        Require(f.Side == OffsetSide.Center && !f.Clockwise, $"{f.Id} U 形只支持刀心模式，方向由三点确定");
        Require(IsFinite(f.From) && IsFinite(f.To) && f.Center.HasValue && IsFinite(f.Center.Value),
            $"{f.Id} U 形需要两个开口端点和一个有效底部参考点");
        var across = Sub(f.To, f.From);
        double width = Length(across);
        Require(double.IsFinite(width) && width > 1e-6, $"{f.Id} U 形开口两端重合或宽度无效");
        var direction = Scale(across, 1 / width);
        var normal = new XY(-direction.Y, direction.X);
        double area = Cross(across, Sub(f.Center.Value, f.From));
        double radius = width / 2;
        // 先比较面积再除以宽度，避免斜开口归一化后将 H = r 误判为正长度。
        double leg = (Math.Abs(area) - Dot(across, across) / 2) / width;
        Require(double.IsFinite(leg) && leg > 1e-10,
            $"{f.Id} U 形总深度 {Math.Abs(area) / width:F3} mm 必须大于底弧半径 {radius:F3} mm");
        return (direction, area < 0 ? Scale(normal, -1) : normal, radius, leg);
    }
}
