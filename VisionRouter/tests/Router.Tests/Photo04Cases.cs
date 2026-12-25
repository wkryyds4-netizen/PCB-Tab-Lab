using Router.Core;
namespace Router.Tests;

internal static partial class Regression
{
    private static (string Name, Action Run)[] Photo04Cases()
    {
        var m = RecipeStore.Demo().Marks;
        static XY Img(XY p) => new(600 + 4*p.X - 3*p.Y, 1200 - 3*p.X - 4*p.Y);
        XY[] px = m.Select(Img).ToArray();
        TeachingRegistration Fit(params XY[] p) => TeachingRegistration.Fit(m,p,1500,1450);
        return [
            ("工艺预检 / 修改刀径后重合的两段不能保存或启动", () => {
                var job=RecipeStore.Demo() with {Features=[
                    new Feature("edge",new(10,60),new(20,60),Side:OffsetSide.KeepLeft),
                    new Feature("next",new(14,59),new(19,59))]};
                RecipeStore.Validate(job);
                var conflict=job with {ToolDiameter=2};
                Reject<InvalidDataException>(()=>RecipeStore.Validate(conflict));
                var events=new List<RunEvent>();
                using var cycle=new CycleController(events.Add,20);
                cycle.Start(conflict, Scenario.Normal);
                Check(SpinWait.SpinUntil(()=>cycle.Snapshot.Phase==Phase.Faulted,3000));
                Check(cycle.Snapshot.FaultCode=="G102" && !events.Any(e=>e.Code=="BLOCK_INTENT"));
            }),
            ("示教图片 / 旋转、缩放与坐标反转往返", () => {
                var map=Fit(px);
                Near(5,map.PixelsPerMm); Near(0,map.CheckMm);
                foreach(var point in new XY[]{new(0,0),new(189,98.34),new(31.29,75.42)}) {
                    var uv=map.ToPixel(point);
                    Near(Img(point).X,uv.X); Near(Img(point).Y,uv.Y);
                    var back=map.ToBoard(uv);
                    Near(point.X,back.X);Near(point.Y,back.Y);
                }
            }),
            ("示教图片 / C 独立于 AB，容差两侧", () => {
                XY At(double delta) => px[2] with { X=px[2].X + delta };
                Near(.25,Fit(px[0],px[1],At(1.25)).CheckMm);
                Reject<InvalidDataException>(() => Fit(px[0],px[1],At(1.26)));
            }),
            ("示教图片 / 翻面、错序与退化拒绝", () => {
                Reject<InvalidDataException>(() => Fit(px[1],px[0],px[2]));
                Reject<InvalidDataException>(() => Fit(px.Select(p=>p with {Y=1450-p.Y}).ToArray()));
                Reject<InvalidDataException>(() => Fit(px[0],px[0],px[2]));
            }),
            ("示教图片 / 越框、NaN、缺点与低分辨率拒绝", () => {
                foreach(var p in new XY[]{new(1500,2),new(3,-1),new(0,1450),new(double.NaN,2)})
                    Reject<InvalidDataException>(() => Fit(px[0],px[1],p));
                Reject<InvalidDataException>(() => Fit(px[0],px[1]));
                Reject<InvalidDataException>(() => Fit(new(3,5),new(95,5),new(1,1)));
            })
        ];
    }
}
