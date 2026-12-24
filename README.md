<div align="center">

# OSH-Integrated（OmenSuperHub 增强集成版）

**纯原生 Win11 Fluent 2 (Mica) 控制中心 · 透明监控悬浮窗 · 7 天硬件历史 · 独立风扇曲线库**

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6)
![Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![UI](https://img.shields.io/badge/UI-Pure%20Native%20WinForms%20%28Zero%20WebView2%29-0F7B0F)

</div>

---

> **GPL-3.0 衍生作品声明（修改说明）**  
> 本项目是基于 **[breadeding/OmenSuperHub](https://github.com/breadeding/OmenSuperHub)**（上游基线 commit `a6ab698`）修改与扩展的衍生开源版本，继续遵循 **GNU General Public License v3.0 ([LICENSE](LICENSE))** 开源发布。  
> 主要新增与修改（2026-12）：整合纯原生 Win11 Fluent 2 深浅双主题控制中心（无色差一体标题栏、`Segoe Fluent Icons`、三态外观跟随系统/浅色/深色、隐形细滚条虚拟平滑滚动、分层柔影 Toast 与滑块拖动气泡、深浅自适应弹窗/提示框、左侧常驻微遥测、首页 `60s / 5m` 趋势图与 270° 风扇弧盘、风扇页内嵌实时曲线工作点、纯原生 Fluent 2 关于与帮助窗）、原生 GDI ClearType 物理像素清晰文字渲染、按需 `DwmFlush()` 120Hz VSync 动效引擎、内置透明硬件监控悬浮窗（14 款外观与自定义布局编辑器）、7 天本地 CSV 历史与预设对比窗口（同步深浅主题）、5 档自定义预设与独立风扇曲线库 (`FanCurves.json`)、插拔电源自动切换预设、BIOS 显卡模式 + 内置屏实际输出双层检测 (`DisplayConfig` CCD)、OMEN 物理键与全局快捷键管理、设置加密/导入导出备份，以及深度常驻性能瘦身（LHM 轻量采集、按需管道、可卸载全局滚轮钩子、独显休眠状态透传）与高温 Fail-Safe / 事务回滚安全加固。

---

## 界面预览（150% DPI 实机渲染）

| 监控总览（深色） | 监控总览（浅色） |
|---|---|
| ![监控总览深色](docs/screenshots/home-dark.png) | ![监控总览浅色](docs/screenshots/home-light.png) |

| 风扇与散热 | 性能调校 & 显卡输出 |
|---|---|
| ![风扇与散热](docs/screenshots/fan-dark.png) | ![性能调校](docs/screenshots/perf-dark.png) |

| 键位设置（浅色） | 系统与设置 |
|---|---|
| ![键位设置](docs/screenshots/keys-light.png) | ![系统与设置](docs/screenshots/settings-dark.png) |

---

## 核心特性

### 1. 纯原生 Win11 Fluent 2 (Mica) 控制中心（零 WebView2 / 极低常驻占用）
- **常驻性能瘦身与零浏览器内核**：纯 C# + .NET Framework 4.8 WinForms + Win11 DWM 无色差一体标题栏与 `Segoe Fluent Icons`（含纯原生 Fluent 2 帮助窗，彻底移除 `WebBrowser`/MSHTML）；关闭 LibreHardwareMonitor 24 小时冗余传感器历史与无关线程采集、休眠独显惰性初始化 NVML、OMEN 命名管道按需事件驱动、托盘滚轮切换预设默认关闭并卸载全局鼠标钩子，控制中心关闭/隐藏自动停表并延迟释放 Mica 缓存。左键点击托盘图标直开控制中心，同时**完整保留原版右键托盘菜单**并双向实时同步。
- **高 DPI 刀锋锐利清晰度**：文字渲染脱离 `ScaleTransform` 缩放矩阵，按物理整数像素坐标使用 Win32 原生 GDI ClearType (`TextRenderer.DrawText`) 绘制，并缓存 Mica 背景位图与物理字号 `Font`；弹窗、输入框与悬停提示 (`StudioDialog` / `StudioTextBox` / `StudioToolTip`) 及暗色滚动条全面原生深浅自适应。
- **原生硬件 VSync 跟手动效与隐形细滚条**：基于 `dwmapi.dll!DwmFlush()` + `NativeWindow` 按需驱动（**静止时 0% CPU、零唤醒、不改系统时钟精度**）；交互时 60/120/144/165Hz 屏跑原生满帧，240Hz 屏锁相 `120.0 FPS`，驱动**虚拟平滑惯性滚动 + 自动隐藏细滚条**、160ms 页签上滑切换、左侧导航条弹性滑行、83ms Hover 过渡、折叠卡片平滑伸缩与 **分层柔影 (`UpdateLayeredWindow`) Toast / 滑块拖动数值气泡**。
- **高密度首页总览与常驻微遥测**：5 档预设卡片直显功率与曲线副标题；硬件趋势图支持 **`60s | 5m`** 与 **`温度 | 功耗`** 紧凑分段切换、自适应 Y 轴、2°C 滞回高温警示色、右侧无重叠最新值胶囊与浮动柔影悬停读数；运行状态卡提供 **270° 风扇转速弧形仪表盘**、物理内存容量与占用条（如 `18.3 / 31.6 GB`）及 CPU/GPU 实时功耗双栏；左侧栏常驻实时微遥测（子页展开 CPU/GPU/风扇 3 行进度条），并支持「跟随系统 / 浅色 / 深色」三态外观与窗口快捷键（`Ctrl+1..6`、`Ctrl+H`、`F5`、`Esc`）。

### 2. 风扇温控安全、电源自动化、性能与键位闭环
- **5 档自定义预设、内嵌实时曲线与安全护栏**：支持自定义预设重命名（右键卡片）与独立曲线库 (`FanCurves.json`)；风扇页内嵌 CPU/GPU 实时双曲线预览（悬停测算与平滑控扇实时工作点），曲线编辑器支持原始虚线对比、实时工作点菱形、`Ctrl+Z/Y` 撤销重做、`Esc` 取消与双击精确输入；统一强制 `>= 1200 RPM` 高温安全门槛与非破坏性加载，高温自动保护仅信任新鲜实测转速并在传感器长时间断流时自动切入安全兜底转速。
- **插拔电源自动切换预设**：系统与设置页支持独立配置「接通电源时 / 使用电池时」目标预设与防抖延迟（`0 / 3 / 5 / 10 秒`），具备休眠唤醒补切、未保存草稿保护与除尘/解锁忙态避让。
- **CPU / TPP / GPU 功耗与限帧**：CPU 功耗墙、TPP 联合功耗、TGP/PPAB/DState 策略与 NVIDIA 全局最大帧率（草稿机制，导航栏琥珀点提示未应用改动，切换预设/关闭窗口时提醒确认）。
- **双层显卡状态（BIOS + 运行时实际输出）与独显休眠透传**：区分 HP BIOS 显卡模式（独显直连 / 混合 / Advanced Optimus / UMA）与通过 Windows CCD (`QueryDisplayConfig`) 实测的内置屏实际输出 GPU，支持一键拉起 NVIDIA Advanced Optimus 热切换面板；8 字段监控协议原生区分独显活跃/休眠状态，避免空转唤醒独显。
- **OMEN 物理键与全局系统快捷键**：一站配置 OMEN 键 6 种触发动作（含预设循环多选、桌面/UWP 应用启动、组合键模拟、悬浮窗开关），并支持直接启停与编辑系统级全局快捷键。

### 3. 内置桌面悬浮窗与 7 天硬件历史
- **透明硬件监控悬浮窗**：共用同一 `--hwmonitor` 传感器采集子进程，无需独立监控程序或 Python；支持鼠标穿透、14 种内置样式图库、自定义字段/排版/阈值编辑器（支持滑块 `Esc` 撤销草稿）、四角与自由拖动定位、多显示器记忆。
- **7 天本地历史与预设对比**：独立窗口实时同步控制中心深浅主题（含自适应自绘 Tooltip 与暗色滚动条），支持温度/功耗/风扇/频率/原始温度 5 维切换与 15 分钟～7 天区间对比，并同步输出 `metrics.json` 供外部壁纸/状态栏读取。
- **按需只读诊断与设置备份**：系统与设置页支持按需展开查看扩展传感器（IR/环境/PCH/VR、GPU 功耗墙）与独显运行进程（支持右键复制名称/PID/路径与打开文件位置），零后台常驻轮询；支持一键加密导出/验证/演练/恢复五档预设、风扇曲线、电源自动化与快捷键配置，并对旧版低转速曲线给出明确修复提示。

---

## 快速使用

### 方式一：直接运行（推荐）
1. 确保系统已安装 **PawnIO 驱动**（否则无法读取 CPU 传感器数据），且关闭/退出 HP OMEN Gaming Hub 后台进程 `OmenCommandCenterBackground` 避免冲突。
2. 将编译好的 `OmenSuperHub.exe` 与 `OmenSuperHub.exe.config` 放到任意非构建目录（例如 `C:\OmenSuperHub\` 或 `D:\Tools\OmenSuperHub\`）。
3. 以管理员身份运行 `OmenSuperHub.exe`：
   - **左键单击托盘图标**：打开/切回控制中心；
   - **右键单击托盘图标**：打开完整托盘菜单（含底层专家项：DB 解锁、ICCMax、AC Loadline、GPU 超频/锁频、重启独显、强杀独显进程、键盘/灯条 WMI 协议、语言切换与退出）。
   - 监控数据与 7 天历史默认保存在安装目录上一级的 `OmenMonitor\` 文件夹（也可通过环境变量 `OSH_MONITOR_DIR` 自定义）。

> **安全边界提示**：  
> - `OmenSuperHub.Preview.exe` 为**纯只读预览版**，不会接管硬件、不会修改注册表或注册系统热键，可随时安全打开体验界面。  
> - 在源码仓库构建目录（`artifacts\`、`src\bin\`、`tests\`）直接运行 `OmenSuperHub.exe` 也会自动进入只读预览模式，避免开发调试时误动真实风扇。

### 方式二：从源码构建与一键部署
需要 **Windows 10/11 x64**、**.NET SDK**（已含 MSBuild）与 **NuGet**（首次构建需还原 NuGet 包）：

```powershell
# 1. 首次构建（还原 NuGet 依赖 + 编译 Release 与 Preview + 运行内置集成与存储测试）
.\build.ps1 -Restore

# 后续增量构建
.\build.ps1

# 仅跳过测试快速构建
.\build.ps1 -SkipTests
```

构建完成后，产物位于 `artifacts\Release\` 与 `artifacts\Preview\`：
- 可直接运行 `.\install.ps1 -DryRun` 预演检查，或以管理员身份运行 `.\install.ps1`（或双击 `安装并切换.cmd`）备份现有配置并安全部署至同级 `..\OmenSuperHub\` 目录（也支持 `-TargetDir`、`-MonitorDir`、`-BackupBase` 参数自定义路径）；
- 若需回退至切换前版本，以管理员身份运行 `.\rollback.ps1`（或双击 `回退到旧版.cmd`）。

---

## 测试与验证

项目 `tests\` 目录提供隔离回归测试套件（仅使用标准 `csc.exe` 与独立桌面/隔离目录，不影响现用配置）：

```powershell
.\tests\run-history.ps1                                   # 10 万条历史读取与绘图性能
.\tests\run-features.ps1                                  # 风扇曲线精度(30,603组 0 RPM偏差)与窗口句柄压测
.\tests\run-features.ps1 -Styles                          # 14 款悬浮窗外观 1,800 次渲染压测
.\build.ps1 -StudioTrial                                  # 构建 Studio 回归产物
.\tests\run-features.ps1 -StudioTrial -Preview -PhaseOne  # 控制中心、自定义布局与 1,200 次重绘回归
```

---

## 致谢与上游项目

- **[breadeding/OmenSuperHub](https://github.com/breadeding/OmenSuperHub)**：本项目核心上游代码库与暗影精灵硬件/WMI 交互实现。
- **[@GeographicCone](https://github.com/OmenMon)** 的 [OmenMon](https://github.com/OmenMon/OmenMon) 与 [OmenHwCtl](https://github.com/OmenMon/OmenHwCtl)：HP OMEN BIOS/WMI 交互协议灵感来源。
- **[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)**：CPU / GPU 硬件传感器采集。
- **[TaskScheduler](https://github.com/dahall/TaskScheduler)**：Windows 计划任务开机自启管理。
- **[NvAPIWrapper](https://github.com/falahati/NvAPIWrapper)**：NVIDIA GPU 功耗与限帧交互。

## 免责声明

本程序不属于 HP 或 OMEN 官方软件，品牌名称仅作兼容性参考。程序直接与硬件/WMI/显卡驱动交互，可能存在潜在风险，请确认机型兼容性（主要面向暗影精灵 7 及以后机型）并自行承担使用风险。

## 开源许可与第三方二进制声明

- 本项目自有源代码与基于 `breadeding/OmenSuperHub` 的修改部分遵循 **[GNU General Public License v3.0](LICENSE)** 协议开源。
- `src/Resources/` 目录中沿用自上游仓库的专有运行时组件（包括 `HP.Omen.*.dll`、`PerformanceControl.dll`、`McuSDK2.dll`、`SMBiosSDK.dll`、`IntelXTUSDK.dll`、`NvidiaApi.dll` 及 `nvpcf_*` 驱动文件）版权分别归 **HP Inc.**、**Intel Corporation**、**NVIDIA Corporation** 及相应权利人所有，**不受 GPL-3.0 协议覆盖**，仅作暗影精灵原厂硬件互操作兼容之用。如相关权利人对再分发存在异议，请提交 Issue 联系，项目将第一时间移除对应文件。

