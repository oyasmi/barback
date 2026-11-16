<div align="center">

<img src="packaging/Assets/Square150x150Logo.png" width="88" height="88" alt="Barback Icon" />

# Barback for Windows

**面向 Windows 开发者的原生后台进程管理工作台**  
统一管理你本机运行的开发服务、穿透隧道与批处理脚本——崩溃自动拉起、实时输出检索、托盘一键启停。

![Status](https://img.shields.io/badge/Status-Preview%20(v0.3.5)-d97706)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%202004%2B%20%7C%2011%20(x64%20%2F%20ARM64)-0078D4)
![Stack](https://img.shields.io/badge/.NET%2010%20LTS-WPF%20Fluent-512BD4)
[![Windows CI](https://github.com/oyasmi/barback/actions/workflows/windows.yml/badge.svg)](https://github.com/oyasmi/barback/actions/workflows/windows.yml)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](../LICENSE)

[← 返回总览](../README.md) · [总体设计](docs/design.md) · [工作台设计](docs/ui-redesign.md) · [验收标准](docs/validation.md)

</div>

---

> [!IMPORTANT]
> **当前版本状态：开发候选（Preview）**  
> Windows 端基于 C# + .NET 10 LTS + WPF 原生实现已完成核心监管、Fluent 工作台界面与打包构建，但**尚未完成全矩阵实机发布验收，暂不提供附带正式证书签名的安装发行包**。当前进展与待实机核对项详见 [开发验证记录](docs/implementation-status.md)。

---

## ✨ 为什么在 Windows 上用 Barback？

在 Windows 上跑本地开发服务（Node/Python/Go 后端、FRP/Cloudflare 隧道、本地推理服务、同步与备份脚本），往往面临一堆黑框控制台窗口、关掉窗口残留孤儿进程、或者写 NSSM / 计划任务的繁琐配置。

Barback 用纯正的 Windows 原生机制解决这些问题：

- **清爽的 Fluent 主工作台 + 系统托盘**——左侧导航、中间列表、右侧实时日志并排展示；关掉主窗口自动安静驻留托盘，常用启停无需打开大图界面。
- **不留孤儿进程的 Job Object 监管**——每次运行绑定独立的 Win32 Job Object，停止、超时或应用异常退出时整棵子孙进程树一并干净回收。
- **无黑框闪窗与优雅停止**——通过专属 `Barback.ConsoleHost` 隐藏控制台托管进程，优先发送定向 `Ctrl+Break` 优雅退出，超时再按策略升级终止。
- **安全的环境变量与配置保护**——密码、API Key 等敏感环境变量采用当前用户 **Windows DPAPI** 加密落盘，导出配置与诊断包时自动脱敏。
- **零遥测、纯本地、普通用户权限**——不监听任何网络端口、不上传任何遥测数据，严格运行在当前登录用户权限下。

---

## 💻 系统要求与运行边界

- **操作系统**：Windows 10 2004（Build `19041`）及以上（含 21H2 / LTSC 2021 / 22H2）或 Windows 11。不支持 LTSC 2019（`17763`）及更早版本。
- **处理器架构**：`x64` 与 `ARM64`。
- **权限模型**：仅限**普通用户登录会话**运行。若检测到以管理员（Administrator）身份启动，应用会明确提示并退出，避免高权限与普通会话混用数据库、托盘和环境变量。
- **管理边界**：Barback 管理由它启动的本地进程树——**不是 Windows 系统服务（SCM）管理器**，不接管外部任意 PID，不直接管理 WSL 内部、Docker 容器或需要交互式终端输入的程序。

---

## 🚀 快速体验与打包

请在**普通用户权限**的 PowerShell / PowerShell 7 中执行以下命令（需安装 `windows/global.json` 中指定版本的 `.NET 10 SDK`）。

### 方式一：构建免安装 Portable 版（推荐尝鲜）

免安装目录版自带 `.NET` 与 `Windows App SDK` 运行时，解压后双击即可使用，无需配置证书或预装运行时：

```powershell
cd windows

# 生成自包含免安装 ZIP（x64 或 arm64）
./scripts/package-portable.ps1 -Architecture x64
```

生成产物位于 `windows/dist/Barback-0.3.5.0-x64-portable.zip`：

1. 将整个压缩包**完整解压**到任意普通目录。
2. 直接双击目录内的 **`Barback.App.exe`** 启动（请保持同目录下的 `Barback.ConsoleHost.exe`、`Assets` 及 DLL 完整，切勿单独拷走主程序 EXE）。

> 若目标电脑已安装同架构的 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，也可追加 `-FrameworkDependent` 参数生成轻量体积的免安装压缩包。

### 方式二：源码编译并直接运行（适合本地开发）

```powershell
cd windows
./scripts/build.ps1
./scripts/run.ps1          # ARM64 机器请传 -Architecture arm64
```

> `run.ps1` 会将主程序、`Barback.ConsoleHost` 与图标资源统一发布至 `artifacts/dev/x64/` 后启动；请勿单独对 `Barback.App` 执行裸 `dotnet run`，否则缺少同目录的 `ConsoleHost` 宿主。

### 方式三：构建 MSIX 安装包

需要 Windows SDK 工具（`mt`、`makepri`、`makeappx`，脚本支持自动定位 NuGet 缓存中的 `Microsoft.Windows.SDK.BuildTools`）：

```powershell
cd windows

# 默认构建框架依赖版 MSIX（约 16 MB，目标机器需已安装 .NET 10 Desktop Runtime）
./scripts/package.ps1 -Architecture x64

# 构建携带完整运行时的自包含 MSIX（体积较大）
./scripts/package.ps1 -Architecture x64 -SelfContained

# 使用发布证书构建已签名 MSIX（Publisher 须与证书 Subject 一致）
./scripts/package.ps1 -Architecture x64 -Publisher 'CN=YourName' -CertificateThumbprint '<thumbprint>'
```

> [!NOTE]
> - 未传入证书参数时生成的是未签名构建产物，仅供打包验证，不可直接双击安装。
> - 默认 MSIX 是否切换为自包含模式仍在维护者待决策项中（见 [总体设计 §9.2](docs/design.md) 与 [开发验证记录](docs/implementation-status.md)）。

---

## 🖥️ 日常使用指南

### 1. 工作台布局一览

主窗口采用三栏式原生 Fluent 工作台（窄窗口下自动切换为单页钻取视图）：

```text
Barback 工作台
├─ 程序（默认首页：所有实时控制）
│  ├─ 视图筛选：全部 / 需要处理 / 自定义分组 / 搜索
│  └─ 右侧详情面板（默认占宽 55%，可拖拽调整）：
│     ├─ 输出：实时 stdout / stderr、全文检索、导出
│     ├─ 配置：当前生效配置摘要 → 进入内嵌编辑器
│     └─ 记录：当前程序的历史执行记录
├─ 活动（回顾与排障）
│  ├─ 执行记录：所有已结束的运行记录与当次输出快照
│  └─ 系统事件：Barback 自身的监管决策、告警与故障记录
└─ 设置（外观语言、应用级环境变量、通知、INI 迁移、备份与诊断）
```

- **动作随状态自动切换**：每行仅常驻最核心的一个状态动作（如已停止显示「启动」、运行中显示「停止」、重试中显示「停止重试」），其余操作收进更多菜单；异常、清理失败或待处理的项目自动汇总至「需要处理」视图。
- **批量操作安全清晰**：列表顶部的全局菜单明确区分「启动全部已启用服务」「停止所有运行程序…」「重启全部已启用服务…」，搜索过滤不会悄悄改变全局操作的影响范围。

### 2. 三种程序执行模式

添加「常驻服务」或「一次性命令」时，按需显式选择执行方式（不隐式加载用户 Profile，也不篡改系统执行策略）：

| 模式 | 适用场景与规则 |
| --- | --- |
| **可执行文件（普通模式）** | 填写绝对 `.exe` 路径与逐行参数（每行一个参数，空行代表空字符串参数，全部留空代表无参数）。 |
| **PowerShell 模式** | 直接运行 PowerShell 脚本或命令文本（不加载个人 Profile，遵守系统当前 ExecutionPolicy）。 |
| **CMD 模式** | 运行传统 `.bat` / `.cmd` 批处理命令。 |

### 3. 环境变量与敏感凭据加密

- 支持设置**应用级全局环境变量**与**单个程序级覆盖**：`KEY=value` 为字面量赋值，`-KEY` 表示从继承环境中移除该变量。
- **敏感变量保护**：勾选为敏感项的变量使用密码框输入，并以当前 Windows 用户的 **DPAPI** 加密保存。修改环境或配置保存后，不会打断当前正在运行的实例（运行中服务可一键选择「保存并重启」，一次性命令不会因保存而自动重跑）。

### 4. 日志查看与全文检索

- `stdout` 与 `stderr` 原始字节独立采集并按大小自动轮转；即使超出单次或全局日志配额，也会安全排空管道并记录 `.gaps` 缺口提示，绝不阻塞子进程。
- 内置日志查看器支持**实时跟随（Tail）**、自动换行、已加载内容即时搜索，以及针对磁盘历史分段的**可取消全文搜索**（双击结果直接定位上下文）与原始日志导出。

### 5. 托盘常驻与安全退出

- 点击主窗口右上角关闭按钮默认**最小化驻留至系统托盘**（可在设置中修改）；托盘图标通过右下角红点/琥珀色圆点提示异常或过渡状态，左键托盘即可呼出轻量快捷面板启停服务。
- 选择「退出」时，若有正在运行的程序，会展示停止进度对话框，支持中途「取消退出」（已停止的程序不会因此误重启）或确认「立即强制清理」。

### 6. 从 `supervisor` INI 迁移

在「设置 → 数据与诊断」或首次空状态页可导入 `supervisor` 的 `[program:x]` INI 文本：仅做安全的纯文本解析（不执行命令、不展开外部 include），预览字段映射与重名冲突后在一个事务内导入。导入项**默认禁用且关闭自启**，便于你将原有的 Linux/macOS POSIX 命令调整为 Windows 路径后再启用。

---

## 🗂️ 数据目录、备份与恢复

| 运行形态 | 数据与日志目录 | 说明 |
| --- | --- | --- |
| **已签名 MSIX 安装版** | 应用私有 `LocalState\Barback` | 支持 Windows「登录时自动启动」；**注意：卸载 MSIX 可能被系统一并清除私有数据，卸载前请先导出备份**。 |
| **Portable 免安装版 / 开发版** | `%LOCALAPPDATA%\Barback\Dev` | 两者当前共享同一数据目录与单实例锁（不可同时双开，配置互通），数据不会随程序文件夹移动。 |

- **自动配置备份**：每次保存配置自动保留最近 **10 份**快照。若遇到数据库损坏或版本不兼容，Barback 不会覆盖原文件，而是弹出恢复向导，引导你从备份重建配置（恢复后的程序默认禁用，无法跨账户解密的 DPAPI 敏感值会安全标记为待重新输入）。
- **脱敏导出与诊断包**：在「设置」中可随时执行 SQLite 在线备份、导出不含密码的配置清单，或一键生成默认脱敏的诊断 ZIP 压缩包。
- **升级建议**：更新版本前请先通过托盘或菜单正常退出 Barback（停止所有受管任务），再替换目录或安装新包。

---

## 🛠️ 开发者测试与目录结构

### 运行测试套件

在 Windows PowerShell 下：

```powershell
cd windows
./scripts/test.ps1       # 运行 Core + Storage + Windows 真实进程/Job/Ctrl+Break 集成测试
./scripts/test-ui.ps1    # 运行 x64 原生 WPF 工作台控件回归与自动截图检查（使用隔离数据库与模拟宿主）
```

在 Linux / macOS 环境下也可直接运行跨平台核心、存储与协议单测（Win32 专属用例会自动跳过）：

```bash
cd windows
dotnet test tests/Barback.Core.Tests -c Release
dotnet test tests/Barback.Storage.Tests -c Release
dotnet test tests/Barback.Windows.Tests -c Release
```

### 代码目录布局

```text
src/Barback.Core/          领域模型、纯函数状态机（Reducer）、串行 Supervisor、日志缓冲与 INI 解析预览
src/Barback.Windows/       Win32 Job Object、CreateProcessW、PID+启动时间身份核验、受限命名管道、进程宿主
src/Barback.ConsoleHost/   按次启动的隐藏控制台宿主（负责转发定向 Ctrl+Break 信号）
src/Barback.Storage/       SQLite WAL 持久化、版本迁移、在线备份恢复、DPAPI 敏感项加密
src/Barback.App/           WPF Fluent 主工作台、内嵌编辑器、虚拟化日志视图、系统托盘、通知与恢复向导
fixtures/                  可控测试子进程与崩溃探针
tests/                     核心状态机、存储迁移、宿主协议与 Windows 进程树测试
packaging/                 MSIX 清单与品牌图标资源
scripts/                   构建、运行、测试、Portable/MSIX 打包与实机环境取证脚本
```

## 📚 设计与验收文档

- [Windows 总体设计](docs/design.md) — 定位边界、与 macOS 的能力映射、进程与存储架构
- [工作台界面设计](docs/ui-redesign.md) — 信息架构、状态主动作规则与视觉规范
- [交互细节规范](docs/interaction.md) — 通知去抖、退出确认与异常反馈规则
- [40 项发布验收标准](docs/validation.md) · [实机测试操作手册](docs/windows-test-runbook.md) · [开发验证记录](docs/implementation-status.md)
- 许可证：[Apache License 2.0](../LICENSE) © 2026 oyasmi
