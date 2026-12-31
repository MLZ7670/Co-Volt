<p align="center">
  <img src="src/CoVolt.WinUI/Assets/resources/CoVolt.png" width="150" alt="Co-Volt" />
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-0078D4?logo=windows11&logoColor=white" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white" />
  <img alt="Language" src="https://img.shields.io/badge/Language-C%23-239120" />
  <img alt="Version" src="https://img.shields.io/github/v/release/MLZ7670/Co-Volt?label=version&color=blue" />
</p>

***

## 简介

**Co-Volt** 是一款**不依赖 Intel XTU 主程序**的 Intel 处理器调校工具：直接通过内核驱动读写 MSR 与 OC Mailbox，在干净的 Windows 上完成降压、功耗墙、倍频、V/F 曲线等调校，并用原生 WinUI 3 界面实时监测处理器状态。



* **技术栈**：C# / .NET 10 + WinUI 3（Windows App SDK 1.8）。`CoVolt.Core` 负责硬件访问与调校核心，`CoVolt.Osd` 提供 WPF 悬浮监控窗，`CoVolt.WinUI` 是主界面。

* **界面**：Windows 11 Fluent 设计 —— Mica 背景、原生 `NavigationView`、亮 / 暗 / 跟随系统主题、主题色跟随系统或自定义 10 槽位、简体中文 / English 即时切换、自适应三档导航（展开 / 图标 / 最小）。

* **持久化**：参数改动即保存到 `config\Co-Volt.ini`；支持多套配置文件（Profiles）、登录后自启（计划任务）、启动时自动应用、一键「应用全部并卸载驱动」。

* **交付形态**：安装向导 `Co-Volt-v2.0.0-Setup.exe`，或解压即用的免安装版 `Co-Volt-v2.0.0.zip`。

## 界面预览



| 概览（浅色）                               | 电压偏移                                           |
| ------------------------------------ | ---------------------------------------------- |
| ![概览](docs/screenshots/overview.png) | ![电压偏移](docs/screenshots/voltage.png)          |
| **功耗与散热**                            | **OC Mailbox 高级功能**                            |
| ![功耗与散热](docs/screenshots/power.png) | ![OC Mailbox](docs/screenshots/oc-mailbox.png) |
| **设置：OSD 悬浮监控 / 个性化**                | **深色主题**                                       |
| ![设置](docs/screenshots/settings.png) | ![深色主题](docs/screenshots/dark.png)             |


## 功能一览



| 页面                  | 主要功能                                                                                                                                                                                                                            |
| ------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **概览**              | 品牌徽标 + 完整型号 + CPU 规格 Hero；Win11 设置风格的三张硬件摘要卡（处理器内嵌利用率 / P・E 核平均频率 / 最高频率 / 封装温度 / 封装功耗，机带 RAM，图形卡）；功耗限制（MSR / MMIO 对照）；电压偏移；设备信息；运行环境（第三方安全模块状态）                                                                                |
| **CPU 监测**          | 传感器表格（当前 / 最低 / 最高三列独立统计，可清零）；限流原因统计表与详情窗口（核心 / 核显 / 环形三域全部位标签、触发次数与历史）                                                                                                                                                         |
| **电压偏移**            | FIVR Plane 0–5 偏移读取 / 写入 / 回读校验 / 归零（−1000 \~ +1000 mV，步进 1 mV）；按当前通道自动分发命令；每核心偏移实时回读；FIVR 电压一览                                                                                                                                 |
| **功耗与散热**           | MSR 功耗墙（PL1 / PL2 / Tau / PL4，含锁定位）与 MMIO 功耗墙（MCHBAR 0x59A0，实验性写入）；倍频策略（P / E 活跃核数倍频表、全核同频、Ring 最小 / 最大倍频、Ring Down Bin）；HWP / EPP、C1E / SpeedStep、Turbo、BD PROCHOT、C-State、时钟调制、PROCHOT 偏移、TjMax；IccMax 六域；整页应用并保存             |
| **V/F 曲线**          | P 核 / Ring / E 核各 V/F Point 偏移的读取、写入、回读校验、全部归零；步进 1 mV                                                                                                                                                                          |
| **OC Mailbox 高级功能** | AVX2 / AVX-512 / TMUL 倍频偏移与 AVX 电压保护带；TVB /eTVB/ RSR 开关；GT / GT Unslice / Ring 最大倍频；VccIN 覆写；TVB 活跃核温度倍频表（默认折叠且不读取）；性能核 / 能效核分核倍频、分核降压与电压覆写（按物理拓扑动态渲染，P 核跟随主题色并标注 ★ 优选核心，E 核每 4 核一簇、四种固定簇色）；内存 SPD / DDR5 XMP（默认不读取，写入重算 CRC16） |
| **设备信息**            | 品牌 / 子品牌识别 + Logo、完整型号、制造商、主板、BIOS、CPU 微架构、图形卡（逐 GPU 分行）、内存（逐 DIMM 分行）、网卡（过滤虚拟网卡）、操作系统、微码                                                                                                                                       |
| **硬件访问**            | 当前通道、驱动与服务状态、端口 I/O、物理内存读写（需启用 InpOutX64）、卸载 CoVoltWinRing0                                                                                                                                                                     |
| **术语表**             | MSR、OC Mailbox、FIVR、PL1 / PL2 / PL4、HWP / EPP、V/F Point、IccMax、TjMax、限制原因等 24 条说明                                                                                                                                               |
| **设置**              | 界面语言、轮询间隔、MSR 数据通道、关闭到托盘、静默启动、风险提示、InpOutX64、CSV 日志、启动自动应用、登录后自启、OSD 悬浮监控、维护（打开程序 / 配置 / 日志目录、查看启动日志、重新加载配置、保存全部设置、应用全部并卸载驱动、使用说明）、个性化（主题 / 主题色 / 背景图 / 卡片不透明度）、配置文件（Profiles）、说明、关于与许可                                         |

### 更多亮点



* **OSD 悬浮监控**：与主界面分离的 WPF 逐像素透明置顶小窗（独立 STA 线程，不抢焦点）。可显示 **利用率、性能核平均频率、能效核平均频率、最高频率、温度、功耗、电压、Ring 频率** 8 项指标；支持拖动排序、横向 / 竖向布局、不透明度（0–100%）、数值与标签字号（10–36 px）、刷新间隔（500–3000 ms）以及背景 / 标签 / 数值 / 警告 / 严重 5 组颜色。按住卡片即可拖动并自动保存位置（靠近屏幕边缘自动吸附）；可「锁定位置（鼠标穿透）」，不拦截鼠标，适合全屏或游戏时使用；隐藏到托盘时仍保持刷新。

* **右上角驱动状态**：标题栏常驻「驱动状态」胶囊按钮，点开即可查看 MSR 通道与 InpOutX64 的当前状态。

* **原生 Win11 体验**：Mica 背景与深浅色跟随、系统主题 / 强调色实时响应、原生 `MenuFlyout` 托盘右键菜单（显示主窗口 / 应用全部并卸载驱动 / 退出，点击外部或失焦 / Esc 自动关闭）、页面切换过渡动效。

* **细节设计**：自绘数字输入框 `NumericBox`（数值居中、点击任意位置聚焦并全选、Enter 提交、Esc 还原、↑/↓ 步进、失焦自动夹取范围）；写入失败或回读偏差时自动回滚；分核降压与全核偏移冲突提示；受限通道自动置灰并跳过无法写入的配置项，避免「显示有值却写不进硬件」。

* **品牌与徽章识别**：内置主流 PC 品牌 / 子品牌 Logo（联想、惠普、戴尔等）与 Intel 官方处理器徽章，按代际 / 核心代号 / 系列自动匹配。

* **单实例 + 托盘常驻**：重复启动会唤醒已运行实例；隐藏到托盘后压缩工作集以降低内存占用；支持任务栏 Jump List 与登录后自启（计划任务，最高权限）。

## 数据通道



| 通道                       | 适用平台                                | 说明                                                                                                                                                                                                                     |
| ------------------------ | ----------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Co-Volt WinRing0**（默认） | 通用，功能覆盖最全                           | 首次运行把 `WinRing0x64.sys` 释放到 `%ProgramData%\Co-Volt\driver` 并注册内核服务 `CoVoltWinRing0`；全部 MSR / OC Mailbox 读写均可走这条通道。该驱动被微软列为易受攻击驱动，Windows 11 开启「内存完整性」时可能被拦截                                                            |
| **PawnIO**（备用）           | 兼容安全启动与内存完整性                        | 第三方签名驱动，功能最少：部分模块版本下倍频 / HWP / 限制原因 / 微码读取受限并自动置灰。内核驱动需运行 PawnIO 官方安装包（安装向导可勾选一并安装，或运行随包 `resources\pawnio\PawnIO_setup.exe`），随后在设置页切换并重启                                                                              |
| **iocbios2 独立通道**        | 8–14 代酷睿（理论值）                      | 与本机已装的原厂调校程序共用同一个 iocbios2 内核服务（`\\.\IOCBIOS2`）；随包附带驱动三件套与仅驱动安装脚本，已有服务时直接复用、不覆盖，干净机器首次使用自动仅注册内核服务，不安装原厂调校程序。与 WinRing0 / PawnIO 互斥、不自动回退，需管理员权限                                                                         |
| **实验性：IPF 独立通道**         | Ultra 200S / HX（含 Plus），**未做兼容性实测** | 随包附带 IPF 运行库与官方驱动包，首次使用自动仅安装驱动并注册 `ipfsvc` / `ipf_cpu`。支持 PL1 / PL2（平台节点）、IccMax 核心 / 核显、整包 OC Mailbox（AVX、TVB、VccIN 等）、电压 / V/F、单值倍频与 Ring 上限节点；不支持 PL4、Ring Down Bin、SPD / XMP、分核直写与裸 MSR（自动置灰）。不参与自动模式，需在设置页手动选择并重启 |
| **InpOutX64**（可选，默认关闭）   | 与 MSR 通道无关                          | 仅用于 MMIO 功耗墙（MCHBAR + 0x59A0）、实测外频 BCLK、端口 I/O 与物理内存读写。启用前会弹出未签名内核驱动风险确认；关闭时检测占用并联动关闭实验性 MMIO 写入，即时生效                                                                                                                  |



* 「自动」模式按 **WinRing0 → PawnIO → iocbios2** 顺序尝试，任一成功即停止；全部失败时「硬件访问」页会显示各通道失败原因。

* 各通道功能对照、OC Mailbox 细节与按钮说明详见随包《使用说明》（程序内「设置 → 使用说明」或标题栏「?」）。

## 运行环境

* Windows 10（1809 及以上）/ Windows 11，64 位

* **.NET 10 Desktop Runtime（x64）**；Windows App SDK 运行时随程序目录自包含，无需另装

* 管理员权限（UAC）；不需要 Python / Qt / VC++ 运行库，也不需要联网

## 安装与使用

### 方式一：安装向导（推荐）



1. 到本仓库 **Releases** 下载 `Co-Volt-v2.0.0-Setup.exe`；

2. 运行向导：**许可协议 → 安装位置与附加选项 → 安装中 → 完成**；

* 默认安装到 `C:\Program Files\Co-Volt`，可自定义；

* 可勾选：创建桌面快捷方式、创建开始菜单快捷方式、**安装 PawnIO**（PawnIO 通道必备驱动，已安装可不选）、安装完成后启动；

1. 安装完成后程序以管理员身份启动：首次会弹出**风险提示**与**使用说明**，确认后进入主界面。

> 安装向导会先检测 .NET 10 Desktop Runtime（x64），缺失时可一键打开微软官方下载页。安装本身
>
> **不会注册内核驱动**
>
> ，驱动由程序首次以管理员身份运行时按需注册；升级安装会保留原有 
>
> `config\`、`logs\` 与 `profiles\`
>
>  用户数据。卸载入口在 Windows「设置 → 应用 → 安装的应用」或开始菜单「卸载 Co-Volt」。

### 方式二：免安装版



1. 下载并解压 `Co-Volt-v2.0.0.zip` 到本地任意目录（建议 `D:\Co-Volt` 这类简单路径，**不要**在压缩包内直接双击运行，`Co-Volt.exe` 需与所有 DLL 及 `resources\` 保持同级）；

2. 安装 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)；

3. 双击 `Co-Volt.exe`，UAC 选「是」。

### 三步上手



1. 打开「概览」：能正常显示 CPU 型号、温度、功耗、频率，说明驱动已就绪；

2. 打开「电压偏移」：填入目标偏移（建议先从 −20 \~ −30 mV 起步）→「应用并保存」；

3. 打开「CPU 监测」：做负载测试并观察温度、功耗与限流原因；一次只改一项，逐项验证稳定性。

### 卸载与移除驱动



* 设置页或托盘菜单点击 **「应用全部并卸载驱动」**：先把当前设置写入硬件寄存器，再卸载 `CoVoltWinRing0` 服务与驱动文件（参数仍留在寄存器中继续生效），随后程序退出；

* 免安装版删除程序目录即可，残留可手动删除 `C:\ProgramData\Co-Volt`；

* 开过「登录 Windows 后自动启动」的，请在设置页关闭，或到任务计划程序删除 `Co-Volt Autostart`；

* 单独安装的 PawnIO 可在 Windows「应用和功能」中自行卸载。

## 配置文件与日志



| 项目         | 位置                                                                                            |
| ---------- | --------------------------------------------------------------------------------------------- |
| 主配置（默认配置）  | `<程序目录>\config\Co-Volt.ini`（不可写时回退 `%AppData%\Co-Volt\config`；旧版 exe 同级的 `Co-Volt.ini` 会自动迁移） |
| 多套调校方案     | `<程序目录>\config\profiles\<名称>.ini`，可在设置页加载 / 另存 / 删除 / 切回默认                                    |
| 启动日志       | `<程序目录>\logs\Co-Volt-startup.log`                                                             |
| CSV 日志（可选） | `<程序目录>\logs\Co-Volt-log-YYYYMMDD.csv`（功耗 / 温度 / 电压 / PL / 最高频）                               |



* **自动持久化**：功耗、电压、V/F、OC Mailbox 页点击「应用 / 应用并保存」即写入当前配置；设置页开关与选项改动即写，无需手动保存。

* **升级迁移**：把旧目录的 `config\` 复制到新版程序目录即可；旧配置中的通道名称会自动映射为 `winring0` / `pawnio` / `iocbios2` / `ipf`。

* 分发包与安装包内**不含任何个人配置**，所有人的初始状态一致。

## 命令行参数



| 参数                                  | 说明                                                                                          |
| ----------------------------------- | ------------------------------------------------------------------------------------------- |
| `--apply`                           | 启动后在后台应用已保存的设置（等同设置页「启动时自动应用已保存设置」）                                                         |
| `--apply-unload`                    | 应用全部设置并卸载驱动后退出（托盘菜单 / Jump List 同款）                                                         |
| `--minimized`                       | 启动后直接最小化到托盘（静默启动）                                                                           |
| `--no-risk`                         | 跳过首次风险提示                                                                                    |
| `--tab=N`                           | 启动后直接打开第 N 页（0–9：概览 / CPU 监测 / 电压偏移 / 功耗与散热 / V/F 曲线 / OC Mailbox / 设备信息 / 硬件访问 / 设置 / 术语表） |
| `--profile <名称>` / `--profile=<名称>` | 启动时加载指定配置文件                                                                                 |

另保留若干离线自检 / 预览参数供维护与截图使用：`--selftest`、`--render=<目录>`、`--render-size=WxH`、`--preview-theme=light|dark`、`--preview-accent=#RRGGBB`、`--preview-accent-follow=1|0`、`--compat=<目录>`、`--tray-smoke`、`--probe-tvb`、`--dialog-anim`。

## 从源码构建

**环境要求**：.NET 10 SDK（x64；不要求安装 Visual Studio）。NuGet 包：`Microsoft.WindowsAppSDK 1.8.260921001`、`Microsoft.Windows.SDK.BuildTools 10.0.26100.4948`。`build.ps1` 会优先使用 `%USERPROFILE%\.dotnet10\dotnet.exe`，不存在时回退到 `PATH` 中的 `dotnet`。



```
# Debug 构建（asInvoker 清单，便于开发调试）
.\build.ps1

# Debug 构建并离屏自检（窗口移到屏幕外，不弹窗；可指定渲染目录 / 主题 / 尺寸）
.\build.ps1 -SelfTest
.\build.ps1 -SelfTest -RenderDir "$env:TEMP\covolt-render" -Theme light -Size 1240x840

# Release 发布：dist\Co-Volt（可运行目录）+ dist\Co-Volt-v2.0.0.zip（程序包）
# 并自动生成 source\Co-Volt-v2.0.0-source.zip（源码包，含 README、build.ps1、src 与中英文使用说明）
.\build.ps1 -Publish

# 发布开发清单版本（asInvoker，不弹 UAC）
.\build.ps1 -Publish -PublishDev
```



* 发布为**框架依赖**（不携带 .NET 运行时），Windows App SDK 自包含；发布脚本会裁剪未使用的 Windows AI / ONNX Runtime / DirectML / Widgets 等组件，只保留 `zh-CN`、`en-us` 语言目录。

* 发布前会备份并在发布后恢复 `dist\Co-Volt\config\` 与 `logs\`，程序包 zip 不含个人配置。

* 安装向导工程位于 `installer\CoVolt.Setup`（.NET Framework 4.8 WinForms），以免安装版程序包作为内嵌 `Payload.zip` 发布为单文件 `Co-Volt-Setup.exe`（即 `dist\Co-Volt-v2.0.0-Setup.exe`）；安装器内嵌 GPL v3 许可全文，卸载程序为安装目录中的 `Uninstall.exe`。

## 项目结构



```
C#Co-Voltwinui3/
├─ build.ps1                     构建 / 离屏自检 / 发布脚本
├─ src/
│  ├─ CoVolt.Core/               核心库（net10.0，无 UI 依赖）
│  │  ├─ Backends/               WinRing0 / PawnIO / iocbios2 / IPF 四个后端
│  │  ├─ Msr/                    寄存器定义、MSR 访问、分通道命令、限制原因
│  │  ├─ Sampling/               采样器：每核频率 / 负载 / 温度 / 电压、封装功耗、Ring
│  │  ├─ Hardware/               CPU 识别、品牌识别、整机信息、电源计划
│  │  ├─ Config/                 INI 读写、profiles、开机自启计划任务
│  │  ├─ InpOut.cs               MMIO 功耗墙、端口 I/O 与物理内存
│  │  └─ Interop/                单实例、JumpList、Win32 P/Invoke
│  ├─ CoVolt.Osd/                OSD 悬浮监控（WPF 逐像素透明置顶窗）
│  └─ CoVolt.WinUI/              WinUI 3 主程序
│     ├─ Views/                  10 个页面 + 使用说明 / 托盘菜单 / 限制原因 / 对话框
│     ├─ Controls/               Ui 工厂、NumericBox 自绘数字框、WrapPanel
│     ├─ Services/               主题、本地化、托盘、窗口样式、OSD 桥接、应用状态
│     └─ Assets/resources/       图标、品牌 Logo、CPU 徽章、驱动与许可、使用说明
├─ installer/CoVolt.Setup/       安装向导源码（内嵌 Payload.zip）
├─ docs/screenshots/             README 界面预览图
├─ dist/                         发布输出（程序目录 / 程序包 / 安装包）
└─ source/                       源码包输出
```

## 常见问题

本程序为框架依赖发布，请安装 .NET 10 Desktop Runtime（x64）后重新启动；无需安装 Python、Qt 或 VC++ 运行库。

程序未做商业代码签名，SmartScreen 提示时点「更多信息 → 仍要运行」。本工具通过内核驱动读写 MSR，可能被安全软件提示或拦截，请按所用安全软件的官方说明自行判断与处理，不建议直接关闭杀毒软件。

先确认以管理员身份运行。若 Windows 11 开启了「内存完整性（内核隔离）」，WinRing0 可能被拦截：可在设置页切换到 **PawnIO**（需安装官方驱动）或 **iocbios2 独立通道**（随包驱动可自动仅注册内核服务）。标题栏右上角「驱动状态」与「硬件访问 → 驱动与服务状态」可查看当前通道与错误信息。

可能当前通道不支持（如 PawnIO 不开放部分倍频、HWP 与 OC Mailbox 寄存器），或平台 / BIOS 未开放（如 TjMax、Ring Down Bin 被 BIOS 锁定、1–3 代没有 FIVR 电压偏移）。程序不会强行写入，受限项自动置灰。

确认已点击对应页面的「应用 / 应用并保存」；功耗限制需同时看 MSR 与 MMIO 两者较低值，带 EC 锁的机器可能覆盖 MMIO 值；CPU 倍频受功耗墙、电流墙、温度墙、Ring 等共同限制，可在「CPU 监测」页查看限流原因；部分机型需要重启后才生效。

默认「关闭窗口时最小化到托盘」，请看任务栏右下角托盘图标（可能需要点 `^` 展开隐藏图标）；左键单击唤出主窗口，右键为原生菜单。也可在设置页关闭托盘常驻或打开「启动时直接最小化到托盘」开关。

## 安全与风险提示



* 本程序提供软件层面（MSR / OC Mailbox / MMIO）的处理器与内存调校能力，直接修改电压、倍频、功耗墙、温度阈值等硬件设置，**存在固有且不可预测的风险**：可能导致系统不稳定、蓝屏、无法开机、数据丢失、处理器 / 主板 / 内存永久损坏或保修失效。

* 请充分评估风险、自行备份重要数据并做稳定性测试；一次只改一项，小步推进（电压建议从 −20 \~ −30 mV 起步）。

* 程序结束进程不会自动把硬件寄存器恢复默认值，设置会一直保留到重启或断电。

* XMP 写入会修改内存 SPD 非易失存储，属持久化高风险操作，请确认内存型号与参数后再写入。

* 各 MSR 通道均需加载内核驱动，可能与第三方安全软件互相影响；本软件不提供绕过安全检测的能力，是否使用请遵循系统及服务提供方规定。

* 本软件与 Intel 及其他硬件 / 软件厂商**毫无关联**，未获任何授权、认可或背书；所有商标、商号及产品名称归其各自权利人所有。

## 第三方组件与许可



| 组件                                | 许可                  | 说明                                                                                   |
| --------------------------------- | ------------------- | ------------------------------------------------------------------------------------ |
| .NET 10 / Windows App SDK         | MIT                 | Microsoft Corporation                                                                |
| WinRing0x64.sys                   | BSD 风格许可            | 许可全文见 `resources\WinRing0.LICENSE.txt`                                               |
| InpOutX64（InpOutx64.dll）          | MIT                 | 许可全文见 `resources\InpOut.LICENSE.txt`                                                 |
| PawnIO（pawnio.dll + IntelMSR.bin） | GPL-2.0 / LGPL-2.1+ | 随包仅附用户态调用库与模块数据；官方安装包位于 `resources\pawnio\PawnIO_setup.exe`，内核驱动由官方安装包安装             |
| iocbios2 / IPF                    | Intel 各自许可          | 附带 `resources\iocbios2`、`resources\ipf`，仅用于本机自动注册驱动服务，**请勿对外分发**这些 Intel 专有文件 |
| Co-Volt                           | GNU GPL v3          | 许可全文见安装向导许可页与 `installer\CoVolt.Setup\GPL-3.0.txt`                                   |

## 致谢



* **作者**：矿场疾风

* **联合开发**：DeepSeek-4.1F-1214 · Tencent Hunyuan-Hy4.1-flash

* **旧版（Python + PySide6）**：[MLZ7670/Co-Volt](https://github.com/MLZ7670/Co-Volt)

* OSD 悬浮窗采用与 ThinkBookToolkit 同机制的 WPF / DWM 逐像素透明合成方案

* 问题反馈：欢迎在本仓库 Issues 中提交，并附上版本号、CPU 型号、当前数据通道与 `logs\Co-Volt-startup.log`

* 联系方式：QQ 1137079393



***
