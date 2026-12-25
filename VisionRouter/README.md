# VisionRouter 0.4 · 单工作台分板仿真

[项目首页](../README.md) · [40 节使用与开发手册](docs/manual-v04/使用与开发手册.md) · [六模块设计](docs/六模块研发方案-0.4.md) · [开发记录](docs/开发记录-0.4.md)

Windows x64、.NET 8、WPF。这个子项目用于验证从示教、配方预检到模拟运行、暂停和记录回放的流程。使用虚拟相机与运动卡，没有真实设备控制。它独立于 Python 联合预测。

![示例配方 PANEL-04 的工作台界面](docs/manual-v04/images/01-ready.png)

## 构建与体验

在 Windows x64 安装 .NET 8 x64 SDK 与 PowerShell 7。从仓库根目录进入此子目录。

~~~powershell
Set-Location VisionRouter
.\tools\Build.ps1
.\src\Router.Desktop\bin\Release\net8.0-windows\VisionRouter.exe
~~~

构建脚本会构建解决方案，运行核心与日志两个测试控制台。当前源码包在 .NET SDK 8.0.425 下分别通过 126 项与 12 项。若有多个 SDK，可为 `Build.ps1` 指定 `-Dotnet` 和目标 `dotnet.exe`。本仓库未附 SDK 或桌面发行包。

1. 使用示范配方 [PANEL-04](samples/PANEL-04.json) 与[模拟板图](samples/PANEL-04.png)。在刀路预览中核对 8 段、切削总长 80 mm。所有尺寸均为仿真练习值。
2. 在视觉编程的连接筋复核窗口载入 [BRIDGES-04.json](samples/BRIDGES-04.json)。候选线来自示范数据。默认不勾选，确认后才追加到草稿。
3. 用原版配方体验模拟运行，在运行记录中定位对应事件。已使用过的程序可能载入上次保存的活动配方，数据位于 `%LOCALAPPDATA%\VisionRouter\Simulator-v4`。
4. [图文手册](docs/manual-v04/使用与开发手册.md)第 13 节专门说明候选 JSON。只验证计算时，可在本子目录单独构建并运行手册的 13 项练习。

~~~powershell
$proj = 'docs/manual-v04/QuickCheck'
dotnet build "$proj/QuickCheck.csproj" -c Release -m:1 -p:UseSharedCompilation=false
dotnet "$proj/bin/Release/net8.0/QuickCheck.dll" samples
~~~

## 接口边界

[候选格式](docs/ODB连接筋对接-0.4.md)要求板名、单位、方向、尺寸及有端点的候选线。联合预测的 `prediction.json` 是像素中心，BridgeLab 的 `analysis.json` 是图像分析，两者均不满足此格式。当前只提供中间文件示范，未附 ODB++ 识别库或厂商设备驱动。

[定位](docs/定位与标定-0.4.md) · [几何编辑](docs/几何编辑-0.4.md) · [运动与工艺](docs/运动与工艺-0.4.md) · [生产履历](docs/生产履历-0.4.md) · [相机抽象](docs/平台扩展与相机接口.md)
