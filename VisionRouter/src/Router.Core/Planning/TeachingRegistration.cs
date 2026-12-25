using static Router.Core.Geometry2D;

namespace Router.Core;

/// <summary>Map a fronto-parallel, undistorted, square-pixel teaching image to design coordinates.
/// Image coordinates are measured from the upper-left pixel edge, not the center of a trigger ROI.</summary>
public sealed class TeachingRegistration
{
    public const double MaxCheckMm = .25;
    private readonly XY _imageA, _boardA;
    private readonly double _c, _s;
    public double PixelsPerMm { get; }
    public double CheckMm { get; }

    private TeachingRegistration(XY[] marks, XY[] image)
    {
        _boardA = marks[0];
        _imageA = image[0];
        XY ab = Sub(marks[1], marks[0]), v = Sub(image[1], image[0]);
        Require(Length(ab) >= Registration.MinBaseline, "配方 AB 基线过短，请检查板尺寸和 Mark 坐标。");
        Require(Math.Abs(Cross(ab, Sub(marks[2], marks[0]))) / Length(ab) >= Registration.MinCheckHeight,
            "配方 C 点过于靠近 AB，不能独立检查。");
        Require(Length(v) >= 80, "图上 A、B 距离不足 80 像素，请换用分辨率更高的整板图。");
        var upright = new XY(v.X, -v.Y);
        _c = Dot(ab, upright) / Dot(ab, ab);
        _s = Cross(ab, upright) / Dot(ab, ab);
        PixelsPerMm = Math.Sqrt(_c * _c + _s * _s);
        Require(double.IsFinite(PixelsPerMm) && PixelsPerMm >= 1, "图片比例太小，至少需要 1 像素/mm。");
        XY c = ToBoard(image[2]);
        Require(Cross(ab, Sub(marks[2], _boardA)) * Cross(ab, Sub(c, _boardA)) > 0,
            "图上 C 方向不符，请检查镜像、板面或点选顺序。");
        CheckMm = Distance(c, marks[2]);
        Require(CheckMm <= MaxCheckMm + 1e-9,
            $"C 点误差 {CheckMm:0.000} mm，超过示教限值 {MaxCheckMm} mm。请放大重选并检查透视。");
    }

    public static TeachingRegistration Fit(XY[] marks, XY[] image, int width, int height)
    {
        Require(width > 0 && height > 0 && marks is { Length: 3 } && marks.All(IsFinite) && image is { Length: 3 } &&
            image.All(p => IsFinite(p) && p.X >= 0 && p.X < width && p.Y >= 0 && p.Y < height),
            "需要图像范围内的 A、B、C 三个点。");
        return new(marks, image);
    }

    public XY ToPixel(XY board)
    {
        XY d = Sub(board, _boardA);
        return Add(_imageA, new(_c * d.X - _s * d.Y, -_s * d.X - _c * d.Y));
    }

    public XY ToBoard(XY pixel)
    {
        XY d = Sub(pixel, _imageA);
        return Add(_boardA, Scale(new(_c * d.X - _s * d.Y, -_s * d.X - _c * d.Y), 1 / (_c * _c + _s * _s)));
    }
}
