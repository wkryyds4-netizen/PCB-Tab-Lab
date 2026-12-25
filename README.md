# PCB Tab Lab · 拼板连接筋识别

在一张 PCB 拼板照片里，先给工程师看哪几个位置，最有可能找到分板时要处理的连接筋？

本项目让一个 **106 万参数的视觉模型**和 **BridgeLab 槽口几何算法**看同一张板。模型寻找像连接筋的局部外观，几何算法沿预铣槽寻找相向的槽端。两路结果用于调整候选顺序、补充漏点，并保留每个位置的判断依据。实体筋和邮票孔筋都可以成为候选。

[快速使用](docs/usage.md) · [工作原理](docs/principles.md) · [实验记录](docs/results.md) · [局限与后续计划](docs/roadmap.md) · [模型与数据范围](models/README.md) · [MITNC-1.0](LICENSE)

![四联模拟板离线核对页，左图为视觉模型前 12 项，右图为两路联合排序前 12 项](docs/review.png)

*随仓库提供的四联模拟板。蓝圈表示模型提出的位置，青圈表示两路吻合，橙框表示几何单独提出的位置。下载整个目录后可直接用浏览器打开 [交互示例](examples/compare.html)，不需要先安装 Python。*

## 从一张图开始

已在 Windows x64、Python 3.14.5 上验证。以下命令在仓库根目录的 PowerShell 中运行。示例可在 CPU 上执行。只想用几何算法时，可以跳过 PyTorch，见 [BridgeLab](BridgeLab/README.md)。

~~~powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe student/predict.py --photo BridgeLab/samples/01-panel/top.png --out out/panel --device cpu
~~~

打开 `out/panel/compare.html`，切到“全部保留候选”，再勾选“几何线段”。结果同目录的 `prediction.json` 保留了学生位置、几何来源、联合排名和优先清单。换图时给 `--photo` 指定照片，并为 `--out` 选一个新目录。

> **这是离线视觉复核工具。** 坐标以图片像素表示。空清单仍可能漏筋。联合预测不提供加工许可、设备坐标或可执行刀路。

## 三个模块如何配合

| 入口 | 适合做什么 | 输出 |
|---|---|---|
| [学生与联合预测](student/predict.py) | 看一张照片，比较模型、几何、联合三种判断 | 候选中心、沿槽方向、理由及双图核对页 |
| [BridgeLab 0.1](BridgeLab/README.md) | 查看槽区、骨架、端点与疑点，比较单图、背光和四向光照 | 原始掩膜、几何分析和桌面复核 |
| [VisionRouter 0.4](VisionRouter/README.md) | 在独立的 Windows 仿真环境里学习标定、示教、配方与运行记录 | 模拟轨迹、预检结果与日志 |

联合预测直接复用 BridgeLab 的视觉代码。VisionRouter 接受自己的示范配方和板坐标格式，**不能直接导入上述像素预测文件**。三个模块都可以在没有真实设备的条件下使用。

## 实验里学到了什么

同一张板上，模型可能已经看见了连接筋，却把一排焊盘排在它前面。另一种情况是模型只找到连接区两端，漏掉中间的位置。前者需要重排，后者需要额外提出候选。

| 历史对照，每图最多看 12 处 | 学生 | 扩展几何 | 联合 | 复核名额 |
|---|---:|---:|---:|---:|
| 规则固定后补测的 8 张图 | 68.3 | 77.0 | **82.0** | 96 |
| 用于规则开发的 11 张图 | 95.7 | 98.0 | **126.0** | 132 |

表中是三次初始化的平均命中数。原图 12 像素内一对一配对。8 张图共 215 个局部参考点，96 是复核名额。**82 / 96 不能说明整板能找全多少根筋。** 8 张图里 3 张贡献了绝大多数增益，旧附加组还有退步。详见[逐板结果和失败案例](docs/results.md)。

**随仓库提供的是纯合成预训练权重。** 表中使用的是后来接受实拍局部反馈的研究权重。仓库包含合成样例、可运行的联合推断、三组对照表和统计复算方法。实拍原图与实拍反馈权重未随包分发。可运行示例和核对统计，无法仅凭此包从原始照片重跑表中实验。

## 从哪里继续读

- 初次使用可先看[操作步骤、结果字段和常见问题](docs/usage.md)。
- 研究者可从[网络结构和槽端配对](docs/principles.md)读到[预训练、使用中学习和对照试验](docs/results.md)。
- 工程开发可查阅 [BridgeLab 设计](BridgeLab/docs/design.md)、[VisionRouter 图文手册](VisionRouter/docs/manual-v04/使用与开发手册.md)和[后续验证计划](docs/roadmap.md)。
- [模型、数据与发布说明](models/README.md)列出权重版本、资料来源和使用边界。

## 许可

本项目采用 [MIT + NO CLAUDE License（MITNC-1.0）](LICENSE)，标识为 `LicenseRef-MITNC-1.0`。许可覆盖本仓库中项目有权授权的原创代码、文档、合成样例与标签、统计表和随包模型权重。第三方依赖和素材沿用各自的许可。

**NC 指 No Claude。** 第 2 条排除了 Anthropic、其关联方及条款界定的代理人和自动化系统。其他使用者遵守条款即可使用、修改、分发和商用。独立用户为自身目的选用工具，不会因此授予 Anthropic 留存、训练或评测本项目内容的权利。

再分发时请保留版权声明和许可全文。衍生作品也须遵守第 2 条。由于许可限定了授权对象，不符合 [OSI 开源定义第 5 条](https://opensource.org/osd)，本项目以“源码可用”（source-available）方式发布。具体条款以仓库内的英文许可为准。
