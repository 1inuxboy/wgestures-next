# WGestures Next

[![Build Portable WGestures Next](https://github.com/1inuxboy/wgestures-next/actions/workflows/build.yml/badge.svg)](https://github.com/1inuxboy/wgestures-next/actions/workflows/build.yml)
[![License: GPL-2.0](https://img.shields.io/badge/License-GPL--2.0-blue.svg)](LICENSE)

> **上游复刻与开源声明**
>
> 本项目是复刻 / 二次开发自 **[qinxs/WGestures](https://github.com/qinxs/WGestures)**（上游基线提交 [`ca610ee`](https://github.com/qinxs/WGestures/commit/ca610ee) / 版本 `v1.8.4.0`），其原始项目为 **YingDev** 开发的 **[yingDev/WGestures](https://github.com/yingDev/WGestures)**。
>
> 衷心感谢原作者 **YingDev**、绿色版维护者 **qinxs** 及所有上游贡献者的杰出工作。本项目严格遵守 **[GNU General Public License v2.0 (GPL-2.0)](LICENSE)** 开源协议，保留原有版权声明并继续以 GPL-2.0 协议开放源代码。

**WGestures Next** 是面向现代 Windows 10 / 11 环境的全局鼠标手势工具。它在完整保留经典 WGestures 轻量、顺手与旧配置兼容性的基础上，对工程构建、权限模型、现代应用匹配、多屏高 DPI 及日常可靠性进行了系统性的现代化改进。

---

## 核心现代化改进

相比上游 `qinxs/WGestures`（`v1.8.4.0` / `ca610ee`），WGestures Next 主要包含以下改进：

- **.NET SDK 风格工程与 `.NET Framework 4.8` 一键构建**：所有项目迁移至现代 SDK-style `.csproj` 与 `PackageReference`（升级至 `Newtonsoft.Json 13.0.3`、`NLua 1.7.3`），并补充单元测试工程 `WGestures.Tests`；无需安装老旧 Visual Studio 2015 或 WiX，使用标准 `.NET 8 SDK` 即可一键 `dotnet build` / `dotnet test`。
- **移除测试根证书与 `uiAccess` 强依赖**：移除了构建期自签名事件、测试根证书（`YingDevCA.cer` / `YingDevSPC.pfx`）安装流程及清单中的 `uiAccess` 强制要求，绿色解压即可直接运行，不再污染系统受信任根证书存储。
- **老配置无损兼容**：完整兼容上游 `user-data/gestures.wg2` 与 `user-data/config.plist`；自动规范化旧配置中可能存在的重复反斜杠（`\\`）应用路径，保留原有全局手势、分应用规则与触发角设置。
- **MSIX / Electron 动态路径匹配**：新增 `AppPathMatcher`，支持对版本目录频繁变化的现代应用（如 Discord、Slack、VS Code、Electron 与 MSIX 打包应用）进行动态路径与进程名回退匹配，避免应用自动更新后专属手势失效（默认关闭回退以保持向后兼容，可按需开启）。
- **多屏混合 DPI（Per-Monitor V2）与稳定性增强**：适配 Windows 10/11 多显示器混合缩放环境（Per-Monitor V2），修复多屏场景下轨迹画布偏移、斜向手势识别偏差以及手势覆盖提示等问题。
- **配置自动备份与还原**：对核心手势配置提供自动备份与还原机制，降低异常退出或误操作导致配置丢失的风险。
- **开机自启路径纠偏**：绿色版程序移动目录后，自动检测并修正开机自启动项对应的可执行文件路径，避免自启失效或残留旧路径。
- **托盘定时暂停**：系统托盘菜单支持按预设时长临时暂停鼠标手势（如游戏、绘图、远程桌面场景），到期后自动恢复，避免忘记重新开启。
- **管理员窗口按需提权**：针对以管理员身份运行的目标窗口提供按需提权能力，在日常低权限安全运行与特权窗口手势操作之间取得平衡。

---

## 快速开始（绿色版）

### 1. 下载与校验

1. 前往本仓库的 [Releases](https://github.com/1inuxboy/wgestures-next/releases) 页面下载最新的便携压缩包（`WGestures-Next-v*-portable-win.zip`）与校验文件 `SHA256SUMS.txt`。
2. （可选）在 PowerShell 中校验压缩包完整性：
   ```powershell
   Get-FileHash .\WGestures-Next-v*-portable-win.zip -Algorithm SHA256
   Get-Content .\SHA256SUMS.txt
   ```
3. 解压至任意非系统受保护目录（例如 `D:\Tools\WGestures-Next\`），直接双击运行 `WGestures.exe` 即可使用，**无需运行任何导入证书的批处理脚本**。

### 2. 老配置迁移说明

如果你此前正在使用 `qinxs/WGestures` 或旧版 WGestures 绿色版：

1. 完全退出正在运行的旧版 WGestures（在托盘图标上右键退出）。
2. 在旧版程序目录下找到 `user-data` 文件夹（包含 `gestures.wg2` 与 `config.plist`），建议先复制一份作为手动备份。
3. 将整个 `user-data` 文件夹复制到新版 `WGestures.exe` 所在的同级目录。
4. 启动新版 `WGestures.exe`，即可无缝继承原有手势、应用规则与设置。

> [!NOTE]
> 旧配置中带有重复反斜杠（如 `c:\\windows\\...`）的应用路径会在加载匹配时自动规范化，无需手动编辑 `gestures.wg2`。

---

## 普通权限与 UIPI 边界说明

由于 WGestures Next 已移除自签名根证书与 `uiAccess="true"`，默认以**当前普通用户权限**运行。受 Windows **UIPI（用户界面特权隔离，User Interface Privilege Isolation）** 安全机制限制：

- 在**普通权限窗口**（浏览器、资源管理器、编辑器、聊天工具等）中，手势与快捷键均可正常工作。
- 在**以管理员身份运行的高权限窗口**（如任务管理器、管理员权限终端/PowerShell、UAC 提权后的安装程序等）中，普通权限进程无法向高权限窗口注入鼠标/键盘事件，因此手势默认不会在这些窗口中生效。这是 Windows 操作系统的标准安全边界，并非程序故障。
- 如确需在管理员窗口中使用手势：
  - 可使用程序提供的**管理员窗口按需提权**能力；
  - 或在需要时右键 `WGestures.exe` 选择「以管理员身份运行」（或在属性 → 兼容性中勾选）。

---

## 从源码构建

### 环境要求

- 操作系统：Windows 10 / 11
- 工具链：[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或更高版本）

> [!TIP]
> 本项目通过 NuGet 包 `Microsoft.NETFramework.ReferenceAssemblies.net48` 自动获取 `.NET Framework 4.8` 编译期引用程序集，**无需**单独安装 Visual Studio 2015 / .NET 4.x Developer Pack，也**无需**运行仓库遗留的 `makeTestCert.bat`。

### 构建与测试命令

```powershell
git clone https://github.com/1inuxboy/wgestures-next.git
cd wgestures-next

# 还原依赖
dotnet restore WGestures.sln

# 构建 Release 版本
dotnet build WGestures.sln -c Release --no-restore

# 运行单元测试
dotnet test WGestures.sln -c Release --no-build --verbosity normal
```

构建完成后，便携版输出文件位于 `WGestures.App/bin/Release/`（可直接运行 `WGestures.exe` 或排除 `*.pdb` / `*.xml` 后打包分发）。

---

## 项目结构

| 目录 | 说明 |
| --- | --- |
| `WGestures.App` | WinForms 主程序入口、托盘控制、设置界面与默认配置 |
| `WGestures.Core` | 手势解析引擎、命令执行、应用路径匹配与配置持久化 |
| `WGestures.Common` | Windows 原生 API 封装、屏幕/DPI 辅助与自启管理 |
| `WGestures.View` | 透明轨迹画布与提示标签渲染 |
| `WGestures.Tests` | xUnit 单元测试（配置兼容、动态路径匹配、P1 修复回归等） |
| `WindowsInput` | 底层键鼠输入模拟库 |
| `NativeMultiFileArchiveLib` | 多文件归档辅助库 |

---

## 开源协议与版权

本项目以 **[GNU General Public License v2.0 (GPL-2.0)](LICENSE)** 协议开源发布：

- 原始代码版权归 **YingDev.com**（`Copyright © 2014-2016`）及上游 **[qinxs/WGestures](https://github.com/qinxs/WGestures)** 贡献者所有。
- 本仓库在此基础上的所有二次开发与衍生修改同样遵循 **GPL-2.0** 协议开放。
- 完整的许可条款请参阅根目录的 [LICENSE](LICENSE) 文件。
