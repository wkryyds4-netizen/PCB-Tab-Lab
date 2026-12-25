# BridgeLab 0.1 · 槽端几何与人工复核

[项目首页](../README.md) · [算法设计](docs/design.md) · [桌面操作](使用说明.txt) · [模拟图说明](docs/samples.md)

BridgeLab 可以独立运行。先分离槽区，再提取骨架和相向端点，检查圆头、槽宽及孔列。额外的开口补查会提示需要确认的窄连接。联合预测只调用这里的成像、几何与开口模块，另行扩展和排序。独立桌面程序没有装入学生模型。

## 只用 Python 运行几何算法

以下命令从**仓库根目录**执行。已安装根目录依赖时可沿用原虚拟环境，跳过前两行。几何入口只依赖 NumPy 与 OpenCV。

~~~powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r BridgeLab/requirements.txt
.\.venv\Scripts\python.exe BridgeLab/worker/analyze.py examples/job.json out/geometry
~~~

[示例任务](../examples/job.json) 对 [01-panel](samples/01-panel/top.png) 使用单张漫射图，标定尺度为 0。路径相对当前工作目录。输出目录须为空或尚未创建。

| 输出 | 用途 |
|---|---|
| `analysis.json` | 候选、未配对端点、标定状态和警告。示例得到 16 个候选，未标定时不返回刀心路径。 |
| `raw.png`、`response.png`、`slots.png` | 输入像素、响应和分割槽区 |
| `unknown.png`、`skeleton.png`、`network.png` | 待查区、骨架与叠加图 |
| `openings.png` | 有亮开口掩膜时另外输出 |

[成像](docs/imaging.md)支持单张顶光、独立背光、漫射加四向斜光三种模式。引擎按文件中的像素顺序读取照片，忽略 EXIF 自动旋转。请先把本应旋转的图片另存为方向已固定的像素图，再和学生结果比较。

[几何](docs/geometry.md)给出位置线索。[局部拟合](docs/routes.md)在尺度、边界、两侧证据等条件允许时提出分侧直线假设。不能借此推断应保留哪侧、是否切透或是否允许加工。

## Windows 桌面程序

开发环境需要 .NET 8 Windows x64 SDK。源码运行时桌面端会调用当前环境里的 `python`，请先把相应虚拟环境放到当前终端的 PATH 前面。

~~~powershell
$env:Path = (Resolve-Path .\.venv\Scripts).Path + ';' + $env:Path
dotnet build BridgeLab/Desktop/BridgeLab.csproj -c Release -m:1 -p:UseSharedCompilation=false
.\BridgeLab\Desktop\bin\Release\net8.0-windows\BridgeLab.exe
~~~

程序启动后先选择四联模拟板，依次查看铣槽、骨架、连接筋和未配对端点。再选择 `04-fixture`，观察同色支撑与金属柱造成的假断口。自己的照片可以用 Ctrl+O 导入。

## 检查源码包

~~~powershell
.\.venv\Scripts\python.exe -B -m unittest discover -s BridgeLab/tests -v
.\.venv\Scripts\python.exe BridgeLab/lab/benchmark.py out/geometry-bench
~~~

本版含 7 组参数化合成图。单元测试发现 49 项，其中 46 项可以直接执行，3 项依赖 R03、R04 或 R05 实拍资料，缺少素材时自动跳过。批测会先推断再读参考文件，写入结果汇总和逐图记录。模拟样本有已知尺度，不能将其数值套用到自己的照片。
