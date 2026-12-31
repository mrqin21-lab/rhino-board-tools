# BoardTools — 犀牛 8 板材拆块与放平排版工具箱

[![Build & Release](https://github.com/mrqin21-lab/rhino-board-tools/actions/workflows/release.yml/badge.svg)](https://github.com/mrqin21-lab/rhino-board-tools/actions/workflows/release.yml)

面向板材加工、雕塑与异形构件生产的 **Rhino 8 原生插件**，支持 **Windows & macOS（Apple Silicon M 系列 / Intel）双平台**，打通 **拆块 → 编号 → 放平排版 → 旋转 → 立体编号 → 查询 → 三围标注 → 端面下料单** 全流程，零第三方依赖。

## 支持平台

| 平台 | Rhino 版本 | 状态 |
| :--- | :--- | :--- |
| **Windows** | Rhino 8 (`net7.0`) | ✅ 全部 13 个工具完整支持 |
| **macOS (M1/M2/M3/M4 & Intel)** | Rhino 8 (`net7.0`) | ✅ 全部 13 个工具完整支持 |

## 13 个内置工具一览

| 按钮名 | 命令名 | 核心功能与亮点 |
| :--- | :--- | :--- |
| **拆块留板缝** | `BT_SplitGap` | 统一点选 / 统一高度 / 自定义厚度；游标累加不吞板厚；精准包围盒修复弧面高度算偏；完整保留 U/C 形多块分离体；内置强力封口兜底与坏块 `IsValid` 原子保护 |
| **一键分割** | `BT_SmartSplit` | **实体/曲面/网格通吃**：O(F) 极速纯几何劈分（31 万面脏网格零卡顿），沿路径线/模型边缘相对垂直零缝切割，**自动识别闭合平面线框抠切**，支持固定块数/定尺寸、实时预览与自动防穿切 |
| **模型修复** | `BT_ModelRepair` | **零变形无损清洗 + Rhino 8 重包救场（ShrinkWrap）**：递归炸开图块、退化面清除、极短微边折叠、重复面剔除、合并共面、破口标红体检，保 `35°` 硬边折角光影 |
| **强力封口** | `BT_ForceCap` | **实体/网格通吃**：高精度平面三角化封洞（自动配对外环与内孔），支持**单层浮雕选背板或自动拟合厚度一键围边封底成水密实体** |
| **编号管理** | `BT_NameManager` | 点选编号、批量按坐标排序编号、显示编号、开关标注、清除编号；通过 `UserString` 精确绑定物件与 TextDot，防重复叠标、防清除误删 |
| **自动放平** | `BT_FlattenAuto` | 选完即排（自动留白排在原模型右侧空地、默认复制留底）；直接取**面积最大面**（平面/弧面大弯板通吃）拟合放平 + 自动按世界 `+Z` 摆正；默认**底边齐平**且**底面贴齐原模型 Z 高度**（防悬空） |
| **手动放平** | `BT_FlattenManual` | 选完直接点 3 点（零前置废话弹窗）：临时孤立 + 表面锁死 + 语义三点实时蓝面预览 + 歪斜报警 + 平度体检 + 单块微调；落地默认**底边齐平**并**贴齐原模型 Z 高度** |
| **一键旋转** | `BT_Rotate180` | **一键旋转 2.0**：实时预览操控窗，支持平面/立体/立起放倒/自定义角度组合叠加（可撤销/重置/取消无损还原）、自动**保持原净间距**与原 Z 高度、**行内底/中/顶对齐**、**整批两点摆正**、**逐块点两角拉平**与**吸到参考线** |
| **厚度编号** | `BT_SolidNumber` | 根据物件 `Name` 批量生成带孔洞立体厚度编号（独立「立体编号」图层，命令行单行参数记忆，关重绘高速执行） |
| **编号查询** | `BT_NameQuery` | 轻量实时搜索窗（支持逗号批量查询），优先读物件 `Name` 兼容旧 `TextDot`，平滑定位不卡死，支持「图面点选反查」 |
| **三围标注** | `BT_DimSize` | 批量在物体下方生成自适应比例的 `X / Y / Z` 三围文字标注（输出至「尺寸标注」图层） |
| **下料单截面** | `BT_CutListSection` | 批量提取左右垂直端面压平轮廓，按自然编号成对排版并标注宽高（`CUT` / `TEXT` 图层，排完保持选中便于直接导出） |
| **单面截面** | `BT_SingleSection` | 免 `Ctrl+Shift` 直选单个平面端面，提取闭合轮廓并生成炸开文字曲线群组 |

## 自适应横/竖停靠面板

- 停靠在**顶部/底部**时自动横向流式排开，停靠在**左侧/右侧**时自动转为单列中文竖排，外层带**滚轮滚动防截断**；
- 支持**防误触自由拖拽排序**（横/竖排均支持，拖动超过 6px 触发，顺序永久保存），右键任意按钮可**设置快捷键（命令别名，实时冲突提醒并同步写入 Rhino）、改显示名、上移/下移、隐藏按钮与恢复默认顺序**；
- 自动适配 Rhino 8 浅色/深色主题与系统字体（Windows `Microsoft YaHei UI` / macOS `PingFang SC`）；
- 面板自带 **「⚙ 设置」** 按钮：统一管理保留原模型（复制放平）、临时孤立、标记「顶」字、**放平底面贴齐原模型 Z 高度（防悬空）**、**放平排版行内对齐（底边齐平 / 居中 / 顶边齐平）**、排版间距、每行数量、自动放平方式、清除旧三围标注、显示/隐藏按钮与恢复默认排序，永久保存（Windows `%APPDATA%\BoardTools\settings.json` / macOS `~/.config/BoardTools/settings.json`），平时干活零弹窗打扰；
- 面板自带 **「导入到常用命令」** 按钮，可一键备份并合并到 [rhino-quick-cmd](https://github.com/mrqin21-lab/rhino-quick-cmd) 的配置中。

## 安装方法（Win & Mac 通用）

1. 前往 [Releases](https://github.com/mrqin21-lab/rhino-board-tools/releases) 下载最新的安装包：
   - **推荐（Win + Mac 通用）**：**`boardtools-1.5.0-rh8_0-any.yak`**（Rhino 官方跨平台包）
   - **备用单文件**：**`BoardTools.rhp`**（`net7.0`）
2. **直接把文件拖进 Rhino 8 窗口**完成安装（Mac 用户若提示需要重启 Rhino，重启 Rhino 8 即可生效）。
3. 在 Rhino 命令行输入 **`BoardTools`** 或 **`板材工具箱`** 回车，即可打开面板并拖动停靠。

## 从源码编译

```bash
# 任意安装了 .NET 8 SDK 的 Windows / macOS / Linux 机器均可编译
dotnet build BoardTools.csproj -c Release
```

Windows 无 Visual Studio / .NET SDK 时，也可直接运行 `powershell -ExecutionPolicy Bypass -File .\build.ps1` 使用系统自带 `csc.exe` 编译。

## 联动推荐

- [**rhino-quick-cmd（犀牛 8 常用命令快捷面板 · Win & Mac 双平台）**](https://github.com/mrqin21-lab/rhino-quick-cmd)

## 开源协议

本项目采用 [MIT License](LICENSE) 开源。
