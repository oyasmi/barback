<div align="center">

<img src="Resources/icon-source/icon_1024.png" width="88" height="88" alt="Barback Icon" />

# Barback for macOS

**常驻状态栏的轻量级后台进程管理器**  
把长年跑在 Mac 上的本地服务与脚本交给它看着：挂了自动重启，状态一眼看清，重启与看日志两次点击搞定。

[![Release](https://img.shields.io/github/v/release/oyasmi/barback?label=Release)](https://github.com/oyasmi/barback/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-macOS%2014%2B%20(Apple%20Silicon)-lightgrey)](#-安装)
[![Swift](https://img.shields.io/badge/Swift-6-orange)](Package.swift)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](../LICENSE)

[← 返回总览](../README.md) · **简体中文** · [English](README.en.md)

</div>

---

## 为什么选择它？

Barback 专为 macOS 菜单栏（Menu Bar）设计，名字既指酒吧里的吧台助理（*barback*），也双关 **Menu Bar**：

- **纯单进程架构**——没有常驻 root 守护进程、没有 IPC 通信开销、没有需要手工维护的 XML/INI 配置文件。退出 Barback，受管进程干净退出。
- **零第三方依赖**——纯 Swift 6 + AppKit / SwiftUI + 系统 SQLite 打造，安装包仅约 **1 MB**。
- **空闲零开销**——进程退出通过内核 `kqueue` 事件实时感知而非定时轮询；CPU 与内存采样仅在打开面板时按需触发。

---

## 📥 安装

**系统要求**：macOS 14.0 Sonoma 及以上 · Apple Silicon（Intel 或通用二进制可通过源码构建）。

### 方式一：下载 DMG 安装（推荐）

1. 前往 [**GitHub Releases**](https://github.com/oyasmi/barback/releases/latest) 下载最新的 `Barback-<版本>-arm64.dmg`。
2. 双击打开磁盘镜像，将 **Barback.app** 拖入 `/Applications`（应用程序）。
3. 启动应用：Barback 是纯菜单栏应用（无 Dock 图标、无常驻主窗口），首次启动会引导设置「登录时启动」、通知权限，并带你添加第一个后台程序。

### 方式二：从源码编译安装

需安装 Xcode Command Line Tools（含 Swift 6）：

```bash
git clone https://github.com/oyasmi/barback.git
cd barback/macos
make                             # 构建 dist/Barback.app 与 dist/Barback-<版本>-arm64.dmg
cp -R dist/Barback.app /Applications/
```

> [!TIP]
> - **Gatekeeper 首次打开提示**：自行编译或未公证的 `.app` 首次打开若被系统拦截，请在访达（Finder）中**右键点击 `Barback.app` → 选择「打开」→ 再点「打开」**。
> - **构建 Intel / Universal 2 通用包**：执行 `ARCHS="arm64 x86_64" Scripts/build.sh && Scripts/package.sh`。
> - **签名与公证**（需开发者证书）：`DEVELOPER_ID_APPLICATION="Developer ID Application: ..." make sign`。

---

## 🖥️ 状态栏面板一览

左键点击菜单栏酒杯图标，即打开全应用最高频的操作面板——**常用操作全部直接落在行上，没有繁琐的二级子菜单**：

```text
┌─ 左键面板 ─────────────────────────────────────────────────┐
│ ●2 运行中  ○1 已停止  ◑1 过渡中  ⚠1 失败          ⚙  ⋯   │
│ 🔍 搜索程序                                （> 8 项时出现）│
├────────────────────────────────────────────────────────────┤
│ ⓘ 需要处理 2                                              │
│ ▎◑ api-server                     [■ 停止]                │
│    重试 2/3 · 12 秒后重试 · 上次退出 3 分钟前 · 退出码 1   │
│    ▁▁▁▁▁▁▁▁▃▃▃▃▃▃▃▃▃▃▃▃                                   │
│ ▎⚠ tunnel                         [▶ 启动]                │
│    启动失败 · 已重试 3 次 · 上次退出 8 分钟前 · 退出码 127 │
│    ⚠ 自动重试已停止 · 退出码 127               查看日志    │
│ 服务 3                                                     │
│ ▎● nslocal                        [ 停止 ]                │
│    运行中 · up 2d3h · CPU 累计 12.3s · 48.0 MB             │
│ ▎● web-api                        [■ 停止] [↻] [📄] [⌄]   │
│    运行中 · up 5h12min · CPU 累计 4min12s · 212 MB         │
│ 一次性命令 1                                               │
│ ▎✓ backup-db                      [ 运行 ]                │
│    成功 · 上次 2 小时前 · 耗时 3.4 秒 · 共 27 次           │
├────────────────────────────────────────────────────────────┤
│ ⚠ tunnel 进入启动失败 · 8 分钟前           [▶ 全部启动][⌄] │
└────────────────────────────────────────────────────────────┘
```

### 交互细节设计

- **异常自动置顶**：失败、退避重试中、待重启的服务会自动浮到顶部的「需要处理」分组；点击面板顶部的状态胶囊（如 `⚠ 1 失败`）可一键筛选同类项。
- **克制的视觉重心**：健康运行的行在静息态下保持安静，悬停或键盘选中时才展开次级按钮（重启 `↻` / 日志 `📄` / 展开 `⌄`）；高饱和色彩仅留给真正需要人工介入的异常与补救操作。
- **一眼掌握菜单栏角标**：酒杯图标通过右上角角标传达全局状态——**红点**代表有程序失败，**强调色圆点**代表有一次性命令正在执行，**空心环**代表应常驻的服务当前已停止。
- **行内详情抽屉**：点击任意行即可展开查看完整命令、工作目录、日志路径与配置摘要，并可一键「在访达中显示」「复制 PID」或「编辑配置」。

---

## ✨ 功能详解

### 1. 常驻服务（Services）

监管语义与 `supervisor` 同名同义，学习成本为零：

- **自启与自动拉起**：支持随应用自动启动（`autostart`）以及三种自动重启策略（`never` / `unexpected` / `always`）。
- **防风暴熔断**：可配置存活稳定期（`startSeconds`）与最大重试次数（`startRetries`），配合指数退避与风暴保护（超限后进入 `FATAL` 停止盲目重试）。
- **可控停止序列**：支持配置 `stopSignal`、`stopWaitSeconds`、`stopAsGroup`、`killAsGroup`，超时未退出自动升级为 `SIGKILL` 清理进程组。
- **自身崩溃接管**：即使 Barback 自身意外退出或被 `kill -9`，重新打开后也能通过「PID + 进程启动时间」双重校验安全认领仍在运行的子进程（杜绝 PID 复用误认），并在 Mac 睡眠唤醒后自动核对真实存活状态。
- **累计 CPU 与内存监控**：显示当前进程启动以来累计消耗的用户态 + 内核态 CPU 时间（`ms` / `s` / `min` / `h` / `d`）与实时内存。

### 2. 一次性命令与 CRON 定时（One-shot Commands）

面向数据库备份、代码同步、清理脚本等跑完即止的任务：

- **安全与历史记录**：支持超时自动终止、危险命令手动运行前二次确认；每次运行独立保存输出日志与执行记录（开始时间、耗时、退出码、结果），按上限自动清理旧记录。
- **轻量级 CRON 定时触发**：
  - 在配置的「运行规则」中填写标准五段表达式（`分 时 日 月 星期`，留空即关闭），支持数字、`*`、列表 `,`、范围 `-` 与步长 `/`，周日可用 `0` 或 `7`（例如 `0 9 * * 1-5` 表示工作日早 9 点，`*/15 * * * *` 表示每 15 分钟）。
  - 按系统本地时区运行，**仅在 Barback 运行且 Mac 处于唤醒状态时触发**；休眠、关机或退出期间错过的时刻不会补跑；若上一次执行尚未结束则自动跳过当次触发。
  - 所有定时任务共享单个精确计算下次唤醒时间的定时器，空闲零轮询。

### 3. 日志、通知与多语言

- **零中转直写日志**：子进程 `stdout` / `stderr` 文件描述符直接落盘并按大小无损轮转（Copy-Truncate），不经过 Barback 主进程中转；内置日志查看器支持实时跟随末尾（Tail）与关键字高亮过滤。
- **去抖系统通知**：服务进入失败、非预期重启、一次性命令完成时发送 macOS 原生通知（带去抖窗口，避免刷屏），所有决策同步写入事件日志。
- **中英双语切换**：默认跟随系统语言，也可在「偏好设置 → 通用 → 语言」中固定为简体中文或 English（重启应用生效）。

---

## ⌨️ 日常操作速查

| 想做的事 | 操作路径 / 快捷键 |
| --- | --- |
| **启停某个服务 / 运行命令** | 左键状态栏图标 → 点击该行右侧主按钮（或键盘选中后按 `⌘↩`） |
| **查看实时日志** | 左键面板 → 点击行上的 `📄`（或选中该行按 `⌘L`） |
| **重启服务** | 左键面板 → 悬停点击 `↻`（或选中该行按 `⌘R`） |
| **展开查看 PID / 目录 / 命令** | 左键面板 → 直接点击该行（或选中按 `↩`） |
| **纯键盘操作面板** | `↑` `↓` 移动选择 · `↩` 展开详情 · `⌘↩` 执行主动作 · `Esc` 逐层清空搜索 / 筛选 / 关闭面板（超过 8 项时搜索框自动聚焦） |
| **新增 / 编辑 / 删除程序** | 面板右上角 `⚙`，或右键状态栏图标 →「打开配置窗口」（`⌘,`） |
| **查看全局历史 / 事件 / 偏好设置** | **右键**状态栏图标（或按住 `Control` 左键，或点面板右上角 `⋯`） |
| **退出 Barback（并停止所有受管进程）** | 右键菜单 →「退出」（`⌘Q`） |

---

## 🔄 从 `supervisor` 迁移

如果你此前在 Mac 上用 `supervisord` 管理本地服务，右键状态栏图标选择 **「从 supervisor 粘贴导入」**，粘贴一段或多段 `[program:name]` INI 配置即可预览映射结果并勾选导入：

| `supervisor` 字段 | Barback 对应项 | 迁移行为说明 |
| --- | --- | --- |
| `command` | `command` | 含 `sh -c` 前缀时自动识别并开启 `use_shell` |
| `autostart` | `autostart` | **导入时一律强制设为 `false`**，防止与仍在运行的 `supervisord` 争抢端口 |
| `autorestart` | `autorestart` | `true → always` · `false → never` · `unexpected → unexpected` |
| `exitcodes` / `startsecs` / `startretries` | 同名字段 | 语义完全一致 |
| `stopsignal` / `stopwaitsecs` / `stopasgroup` / `killasgroup` | 同名字段 | 语义完全一致 |
| `stdout_logfile` / `stderr_logfile` / `redirect_stderr` | 日志路径与合并选项 | `AUTO` 转为默认日志目录，`NONE` 转为丢弃输出 |
| `user` / `numprocs` / `process_name` / `umask` 等 | — | 在预览界面明确列为「无法映射」并给出原因说明 |

> 导入过程完全只读、非破坏性，不会修改任何原有的 `supervisor` 文件。确认导入后，请先执行 `supervisorctl stop all` 停用旧守护进程，再在 Barback 中启动服务。

---

## 🗂️ 数据与日志路径

所有配置与运行数据均存放在当前用户的标准 macOS 目录中（配置请仅通过 GUI 修改）：

| 路径 | 说明 |
| --- | --- |
| `~/Library/Application Support/Barback/barback.db` | 程序配置、运行历史与系统事件（SQLite WAL） |
| `~/Library/Application Support/Barback/backups/` | 配置变更自动生成的 JSON 备份快照 |
| `~/Library/Logs/Barback/programs/` | 常驻服务的输出日志（按大小自动轮转） |
| `~/Library/Logs/Barback/runs/` | 一次性命令每次执行的独立输出记录 |
| `~/Library/Logs/Barback/barback.log` | Barback 自身运行日志 |

---

## 🛠️ 开发者构建与架构说明

```bash
make                # 默认目标：构建 Release 版 dist/Barback.app 与 dist/*.dmg
make build          # 调试编译（产物位于 .build/debug/BarbackApp）
make test           # 运行完整测试套件（纯函数状态机单测 + 真实子进程集成测试）
make check-strings  # 校验中英文 Localizable.strings 词条与占位符完整性
make run            # 直接运行调试可执行文件（无 .app 包，系统通知与多语言资源不生效）
make clean          # 清理 .build 与 dist 目录
```

> **自动发布**：推送与 `Resources/Info.plist` 中 `CFBundleShortVersionString` 一致的 `v*` 标签（如 `git tag v0.3.6 && git push origin v0.3.6`），或在 GitHub Actions 手动触发 [`.github/workflows/release.yml`](../.github/workflows/release.yml)，会在 Apple Silicon macOS runner 上自动执行多语言校验、完整测试、打包（`.dmg` + `.zip` + `SHA256SUMS.txt`）并创建/更新 GitHub Release。

### 模块分层

```text
Sources/BarbackCore    核心监管层（零 UI 依赖）：纯函数状态机、Supervisor 串行编排、posix_spawn 进程组、kqueue 监听、SQLite 存储、日志轮转、INI 导入
Sources/BarbackApp     界面层（AppKit + SwiftUI）：状态栏面板、右键菜单、配置编辑器、日志查看器、历史与事件窗口、偏好设置
Sources/CSQLite        系统 libsqlite3 的 C Module 映射
Fixtures/testchild     参数可控的测试子进程（模拟崩溃、忽略信号、高输出、衍生子进程等）
Tests/                 CoreTests（纯逻辑单测）· ProcessTests（真实进程）· IntegrationTests（含崩溃恢复的端到端测试）
```

`BarbackCore` 完全运行在单一串行队列上，不引入任何 UI 框架，每次状态变更后向主线程发布不可变快照——使复杂的重启、退避和崩溃接管逻辑都可以脱离界面进行确定性测试。

---

## ⚠️ 已知限制

- **调试直跑限制**：使用 `make run` 直接运行裸二进制时没有 `.app` Bundle 身份，macOS 系统通知与登录项功能会自动跳过，且界面固定显示中文；日常使用请通过 `make` 构建 `.app` 应用包。
- **设计边界**：不支持 `root` / 系统级守护进程、不支持远程控制或命令行客户端（CLI）、不支持需要交互式 TTY 输入的程序；内置 CRON 仅面向应用运行且电脑唤醒期间的轻量调度，需要唤醒机器或无人登录执行的系统任务请使用 macOS 原生 `launchd`。

## 📚 延伸阅读与许可证

- [需求说明文档](docs/requirements.md) — 产品定位、功能范围与用户路径
- [架构设计文档](docs/design.md) — 状态机推导、数据模型、GUI 细节与测试策略
- 许可证：[Apache License 2.0](../LICENSE) © 2026 oyasmi
