# 使用指南

[首页](../README.md) · [原理](principles.md) · [实验数据](results.md) · [排查局限](roadmap.md)

## 先选一种方式

| 目的 | 需要什么 | 从哪里开始 |
|---|---|---|
| 直接体验核对页 | 浏览器 | 下载仓库后在原目录打开 [examples/compare.html](../examples/compare.html) |
| 对自己的照片做联合排序 | Python、PyTorch、NumPy、OpenCV、Pillow、SciPy | 下面的单图流程 |
| 只看槽口、骨架或多光图像 | Python、NumPy 和 OpenCV，桌面版另需 Windows .NET 8 | [BridgeLab 使用说明](../BridgeLab/README.md) |
| 了解标定、候选线复核和模拟运行 | Windows x64、.NET 8 SDK、PowerShell 7 | [VisionRouter 入门](../VisionRouter/README.md) |
| 只核对实验表中的数字 | Python 标准库 | [统计复算](results.md) |

## 第一次做联合预测

以下 PowerShell 命令均从仓库根目录执行。只需首次安装依赖时连接软件包源。预测使用本地文件，不需要 API 密钥。发布检查使用 Python 3.14.5 x64 与 [requirements.txt](../requirements.txt) 列出的版本。

~~~powershell
python -m venv .venv
$py = '.\.venv\Scripts\python.exe'
& $py -m pip install -r requirements.txt
& $py student/predict.py --photo BridgeLab/samples/01-panel/top.png --out out/panel --device cpu
~~~

打开 `out/panel/compare.html`。本机参考运行显示 `wide / pre / 2412`、1440 × 900 像素。学生保留 16 处，原版几何报 16 处，联合前 12 项显示 12 处，优先清单 16 处。这些数是示例的报出量。推断没有读取同目录下的 [truth.json](../BridgeLab/samples/01-panel/truth.json)。

再试一张有假断口的图。固定相机下的顶光和背光能提供不同证据。联合入口只接收单张板图，多光比较请使用 BridgeLab。

~~~powershell
& $py student/predict.py --photo BridgeLab/samples/04-fixture/top.png --out out/fixture
~~~

换成自己的图片时，将原图放在仓库外，或放到被忽略的 `input/` 目录。使用清晰、近似正视的照片，保留板边和工艺边。避免压缩缩略图，优先漫射照明。实体筋、邮票孔和邻近槽宽应能在原分辨率下辨认。

~~~powershell
& $py student/predict.py --photo "input/my panel.png" --out "out/my-panel"
~~~

| 参数 | 说明 |
|---|---|
| `--photo` | 必填。单张本地图片，短边至少 64 px。按 EXIF 方向转正，透明区域铺白。 |
| `--out` | 必填。选择尚未创建的目录。已有目录会被拒绝，以免覆盖先前结果。 |
| `--device` | 默认 `auto`，CUDA 可用时选 GPU，其余使用 CPU。也可明确指定 `cpu` 或 `cuda`。 |
| `--weights` | 可选。默认使用仓库自带的纯合成预训练版本。仅加载可信来源、结构匹配的 `wide` 权重。 |

## 怎么读双图

1. **先看相同数量。** 默认左侧为学生，右侧为联合，各取前 12 项。点击相同区域可同步放大，悬停可看像素中心、学生分数和证据来源。箭头、焊盘、亮斑等图案可能让两路同时出错。
2. **再看证据。** 勾选“几何线段”，核对亮暗槽能否在两端接续。青圈表示两路吻合，橙框是几何单报，蓝圈是学生候选。显示线段只用于解释其来源。
3. **查没排进来的点。** 用“相同复核数量”比较优先清单与同样多的学生候选。发现清单很短或为空，切回“每图前 12 项”或“全部保留候选”。图上有清晰间隔而列表没有时，应记录为待查漏点。
4. **区分看图和教学。** 页面只做浏览。缩放、切换、悬停都不会保存新标注或更新模型。可用 BridgeLab 对自己的原图另作人工复核，两个界面的结果不会自动互写。

单图页通过路径引用原图。只复制 HTML 或移动原图会失去背景。若要分享自有图片的预测页，请保持相对位置并自行确认图片可分享。

## JSON 字段

结果文件为 `prediction.json`，包含完整候选。坐标使用转正后原图的像素，左上角为原点，x 向右、y 向下。角度表示沿槽方向，单位度，按 180° 周期比较。不要与 BridgeLab 独立入口忽略 EXIF 时的文件像素坐标混用。

| 路径 | 解读 |
|---|---|
| `info` | 输入图片摘要、所用模型与权重摘要、运行设备、像素尺寸、几何模块摘要 |
| `geometry.plain / extra / void` | 原始几何、扩展假设，以及在原图检查中被排除的条目序号 |
| `geometry.warnings` | 原版视觉模块给出的不确定性提示 |
| `results.student / bridge` | 学生保留列表、原版几何列表 |
| `results.intersection / basic` | 两路只取交集、只用原版几何与学生联合 |
| `results.geometry / joint` | 扩展几何单独排序、全部联合排序。`joint` 的前 12 项就是默认右图。 |
| `results.priority` | 通过证据筛选的优先复核项，数量随输入变化 |
| `center / angle / source` | 位置、方向和来源。`both` 表示吻合，`student` 与 `geometry` 表示单路。 |
| `sid / geom` | 从 0 起算的学生列表索引、匹配几何线索。单报时其中一个为空。 |
| `score / rank` | 学生原分数、联合排序分。两者量纲不同，不能当成正确率或工艺许可。 |

在 PowerShell 中读前五处及警告。

~~~powershell
$r = Get-Content -Raw -Encoding utf8 out/panel/prediction.json | ConvertFrom-Json
$r.results.joint | Select-Object -First 5 center,angle,source,rank,priority
$r.geometry.warnings
~~~

## 常见问题

| 现象 | 建议 |
|---|---|
| 机器只有 CPU | 显式传 `--device cpu`。也可以只运行几何方法。 |
| 看到 `CUDA is unavailable` | 先用 CPU 检查路径和图片。需要 GPU 时再确认当前环境中的 PyTorch 能否访问显卡。 |
| 运行后找不到界面 | 命令生成静态 HTML，在本地浏览器打开文件。它不会自动启动 WPF。 |
| 模型只报了 12 处，板上明明有更多 | 切换至全部保留候选。默认 12 处是复核数量限制。 |
| 学生分高但几何不同意 | 查看槽端是否被元件、支撑或反光遮住。保留原图与分歧点，必要时补拍。 |
| 使用默认模型得不到研究表中的数字 | 公开模型只做了合成预训练，研究表另用了实拍反馈权重和未分发的原始图片。 |
| 想把点位 JSON 交给模拟器 | 两套文件的坐标、单位和语义不同。请使用 VisionRouter 自带的示范候选线。 |
