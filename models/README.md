# 模型卡与资料范围

[首页](../README.md) · [如何运行](../docs/usage.md) · [模型设计](../docs/principles.md) · [历史评测](../docs/results.md)

## 随包模型

| 项目 | 内容 |
|---|---|
| 文件 | [student-synthetic-2412.pt](student-synthetic-2412.pt) |
| 架构 | `wide`，宽度系数 1.5，1,057,287 个参数，160 × 160 局部训练，整板多尺度推断 |
| 阶段 | `pre`，随机种子 2412，使用合成训练池，尚未接收实拍反馈 |
| 输入与输出 | BGR 像素，输出局部中心响应和双角度方向。联合排序在模型外执行。 |
| 训练条件 | 16,384 个合成样本的池，带放回抽样，每批 32，1,100 步，AdamW 与 OneCycle，峰值学习率 0.0025 |
| 运行 | [predict.py](../student/predict.py) 使用 `weights_only=True` 加载，严格匹配网络结构。默认文件在加载前核对 SHA-256。 |
| SHA-256 | `42b1d276a632ec3cfcedde1758cbde6efe5fcf8d45efd49faba373bff728b857` |

合成图由 [teacher.py](../student/teacher.py) 按几何参数生成。数据池包含槽口、断口、孔列、连续槽、焊盘和图案干扰。给足训练步数也无法仅靠这些模拟数据验证现场可靠性。随仓库提供的 [BridgeLab 整板模拟图](../BridgeLab/docs/samples.md)另由[整板生成器](../BridgeLab/lab/make_samples.py)生成，与学生的局部训练池区分使用。

## 研究记录中的模型

第七课复用第六课经过主干和检测头更新的 `wide / full_new`。三个权重仅列摘要，以便持有本地副本的使用者核对。它们未随包提供，单靠合成预训练模型无法复现实拍对照表。

| 起点 | SHA-256 |
|---|---|
| 2412 | `ac80013f7a71f5b2713c59c67d6649b9befbf1089658ff25dd5f0849c6eb58d3` |
| 2413 | `1ca959c348e456003fc377a5bd10bdc39128fbbe420dfc4f4e19b4e4058228ba` |
| 2414 | `87668b4a82354b025f12c4104620eec58e87d3888734d5813ba3cebf92953896` |

如已有可信的兼容权重，可将它放在仓库之外，或放在默认忽略的 `private/` 中。先查摘要，再显式指定文件。自定义路径不走默认模型的固定摘要检查。

~~~powershell
Get-FileHash -Algorithm SHA256 private/student.pt
.\.venv\Scripts\python.exe student/predict.py --photo BridgeLab/samples/01-panel/top.png --out out/local --weights private/student.pt
~~~

权重文件应由本项目兼容的训练流程生成，包含 `width`、`stage`、`seed`、`weights`。当前入口只支持 `wide`，不支持直接载入其他参数档或任意检测网络。

## 资料范围

- 本仓库提供预测代码、合成样本及标签、纯合成预训练权重、仿真源码和历史统计表。预训练、使用中反馈和同板教学的过程以文档记录。没有打包原研究工作区、完整训练流水线或私有标注库。
- 以前研究所用的网络照片有多种来源，其中部分未核实再分发许可。本版省略全部实拍原图、含实拍内容的页面与截图、实拍训练权重和原始运行日志。结果表仅含图号和数值。
- 提交自有数据前请检查素材来源、客户保密范围和文件里的路径信息。第三方数据库、依赖和工具沿用各自的许可。

## 权重和数据许可

随包的 `student-synthetic-2412.pt`、项目原创合成样本与标签、统计表采用 [MIT + NO CLAUDE License（MITNC-1.0）](../LICENSE)。分发这些文件时请附上许可证。基于它们训练或生成的衍生权重、数据集和评测集也须遵守第 2 条的排除规定。

上表中三个实拍反馈模型的摘要仅用于核对文件。此处的授权不涵盖未随包发布的权重、实拍照片或私有标注。
