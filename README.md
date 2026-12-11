<div align="center">

<img src="macos/Resources/icon-source/icon_1024.png" width="96" height="96" alt="Barback Icon" />

# Barback

**面向个人开发者的原生桌面后台进程管理器**  
看住你本机常年跑着的服务与脚本——挂了自动拉起，状态一眼看清，启停与看日志两次点击搞定。

[![Release](https://img.shields.io/github/v/release/oyasmi/barback?label=Release)](https://github.com/oyasmi/barback/releases/latest)
[![macOS CI](https://github.com/oyasmi/barback/actions/workflows/ci.yml/badge.svg)](https://github.com/oyasmi/barback/actions/workflows/ci.yml)
[![Windows CI](https://github.com/oyasmi/barback/actions/workflows/windows.yml/badge.svg)](https://github.com/oyasmi/barback/actions/workflows/windows.yml)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

**简体中文** · [English](README.en.md)

[立即体验](#-快速开始) · [核心特性](#-核心特性) · [macOS 指南](macos/README.md) · [Windows 指南](windows/README.md)

</div>

---

## 为什么做 Barback？

日常开发中，我们手头总有一批长期跑在本机的后台程序：内网穿透与代理隧道、本地大模型推理（Ollama / llama.cpp）、开发 API 服务、文件同步脚本、定时备份命令……

把它们散落在十几个终端标签页或 `tmux` 会话里，关错窗口就断、挂了也没人知道；交给 `launchd`、Windows 计划任务或 `supervisord`，又要手写冗长的 XML / INI 配置、频繁敲命令行查状态翻日志。

**Barback**（取名自酒吧里的吧台助理 *barback*，也双关 macOS 的 *Menu Bar*）把本地进程监管做成一个安静、轻量的原生桌面应用：

- **无需手写配置文件，无需后台守护进程**——单应用管理生命周期，打开界面即可增删改查。
- **Supervisor 级可靠监管**——支持自动重启、存活门槛、指数退避与重启风暴熔断，异常问题自动置顶提醒。
- **两端纯原生打造**——告别百兆级 Electron 套壳；macOS 与 Windows 各自采用系统原生 UI 与底层进程控制机制。

---

## ✨ 核心特性

- **常驻服务监管（Services）**
  - 支持随应用自启、按需自动重启（`never` / `unexpected` / `always`）。
  - 具备启动存活期判定（`startSeconds`）、重试上限、指数退避与风暴熔断（`FATAL`），防止配置错误导致无限死循环。
  - 优雅停止与超时强制清理，确保子进程与进程树不残留。
- **一次性命令（One-shot Commands）**
  - 适合备份、同步、构建等跑完即止的脚本，支持超时自动中止与危险命令执行前确认。
  - 保留每次执行的时间、耗时、退出码与独立输出历史；macOS 端额外支持轻量级五段式 **CRON 定时触发**。
- **实时日志与历史回溯**
  - 自动按大小轮转 stdout / stderr 日志，内置日志查看器支持尾部跟随（Tail）、关键字搜索与定位。
  - 完整的系统事件记录与去抖桌面通知——服务崩溃、非预期重启、任务结束第一时间知晓。
- **从 `supervisor` 无痛迁移**
  - 直接粘贴 `[program:x]` INI 配置文本，自动预览字段映射与不兼容项，勾选即可安全导入（默认关闭自启，避免端口冲突）。
- **中英双语界面**
  - 原生支持简体中文与英文，默认跟随系统语言，也可在设置中手动固定。

---

## 🖥️ 平台支持与架构对照

Barback 在两端共享一致的产品理念，但尊重各操作系统的原生生命周期与交互习惯（不强求跨平台配置通用或行为 100% 对等）：

| 平台 | 当前状态 | 技术栈 | 系统要求 | 交互形态与底层机制 | 文档入口 |
| --- | --- | --- | --- | --- | --- |
| **macOS** | **可用（v0.3.6）** | Swift 6 + AppKit / SwiftUI | macOS 14+（Apple Silicon，支持自编译 Universal 2） | 纯状态栏常驻（无 Dock 图标）、`posix_spawn` 进程组、`kqueue` 零轮询退出监听、约 **1 MB** 体积 | **[macOS 使用与构建](macos/README.md)** · [设计文档](macos/docs/design.md) |
| **Windows** | **开发预览（Preview）** | C# + .NET 10 LTS + WPF Fluent | Windows 10 2004 (19041)+ / Windows 11（x64 / ARM64） | Fluent 主工作台 + 系统托盘快捷面板、每实例独立 Win32 Job Object、`ConsoleHost` 受控停止、DPAPI 敏感变量加密 | **[Windows 使用与构建](windows/README.md)** · [总体设计](windows/docs/design.md) |

> [!NOTE]
> **关于 Windows 版当前状态**：Windows 端已完成核心功能、原生工作台 UI 及未签名 MSIX / 免安装 Portable 构建验证，目前处于**开发候选（Preview）**阶段，正式发布前的代码签名证书与全矩阵实机验收仍在进行中（详见 [Windows 开发验证记录](windows/docs/implementation-status.md)）。

---

## 🚀 快速开始

### macOS

#### 方式一：下载安装包（推荐）

1. 前往 [**GitHub Releases**](https://github.com/oyasmi/barback/releases/latest) 下载最新的 `Barback-<版本>-arm64.dmg`。
2. 打开镜像，将 `Barback.app` 拖入 `Applications`（应用程序）文件夹。
3. 启动后，状态栏右上角会出现酒杯图标，跟随首次引导即可添加你的第一个后台程序。

> 若使用未公证或自行编译的构建版本，首次打开被系统拦截时，在访达（Finder）中**右键点击 `Barback.app` → 选择「打开」**即可。

#### 方式二：从源码构建

需要 macOS 14+ 与 Xcode Command Line Tools（Swift 6）：

```bash
git clone https://github.com/oyasmi/barback.git
cd barback/macos
make                             # 编译并打包至 macos/dist/Barback.app 与 .dmg
cp -R dist/Barback.app /Applications/
```

完整的键盘快捷键、面板操作与 `supervisor` 迁移说明请参阅 👉 **[macOS 完整指南](macos/README.md)**。

---

### Windows（Preview）

Windows 版目前通过源码或 GitHub Actions 构建产物体验，在普通用户 PowerShell（非管理员）下运行，需安装 `.NET 10 SDK`（固定版本见 `windows/global.json`）：

```powershell
git clone https://github.com/oyasmi/barback.git
cd barback/windows

# 编译并直接启动开发工作台
./scripts/build.ps1
./scripts/run.ps1
```

如需打包**免安装目录版（Portable ZIP）**或未签名 MSIX：

```powershell
# 生成免安装自包含 ZIP（解压后直接双击 Barback.App.exe 即可运行，无需预装 .NET）
./scripts/package-portable.ps1 -Architecture x64

# 生成轻量级未签名 MSIX（目标机器需安装 .NET 10 Desktop Runtime）
./scripts/package.ps1 -Architecture x64
```

详细的工作台使用指南、环境变量加密、备份恢复与打包选项请参阅 👉 **[Windows 完整指南](windows/README.md)**。

---

## 📂 仓库结构

```text
barback/
├── macos/          # macOS 原生实现（Swift 6、AppKit/SwiftUI、测试与打包脚本）
├── windows/        # Windows 原生实现（C#、.NET 10、WPF、Job Object 宿主与打包脚本）
├── .github/        # GitHub Actions 持续集成（macOS 与 Windows 独立流水线）
├── Makefile        # 根目录快捷转发入口（make build / test / clean 等转发至 macos/）
└── LICENSE         # Apache License 2.0
```

## 🛠️ 适用边界

Barback 专注于**个人开发者当前登录会话下的本地后台任务**，刻意保持克制与简单：

- **不接管系统级守护服务**：不以 `root` 或 Windows `Administrator` / `SYSTEM` 身份运行，不替代 `systemd` / `launchd` 系统服务或 Windows SCM。
- **不做远程集群编排**：无网络监听端口、无遥测上报、无守护进程 IPC。
- **不托管交互式终端**：不支持需要持续 TTY 键盘输入的交互式命令，也不直接管理 Docker 容器或 WSL 内部生命周期。

## 📄 许可证

本项目基于 [Apache License 2.0](LICENSE) 开源 © 2026 oyasmi。
