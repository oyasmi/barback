# Barback 设计文档

| 项 | 内容 |
| --- | --- |
| 版本 | v1.0 设计基线 · 2026-09-12 |
| 前置 | [需求文档](./requirements.md) |
| 目标 | macOS 14+ / Universal 2 / Swift 6 / 零第三方依赖 |

---

## 1. 设计约束

所有取舍服从以下四条，冲突时按顺序仲裁：

1. **简单优先**——单进程、单数据库、无守护进程、无 IPC、无外部配置文件。能少一个活动部件就少一个。
2. **常态零开销**——无事件、无界面打开时 CPU 为零。进程退出靠 kqueue 事件、日志不经过主程序、菜单关闭即停止采样；全系统仅有的周期性检查是两个 300 s（leeway 30 s）定时器——日志尺寸检查、以及 §3.2/§3.7 提到的存活兜底校对——都足够宽松，内核可以自由合并唤醒。CRON 只对下次实际触发设置一个共享的单次定时器，不增加周期性检查。
3. **语义可预期**——与 supervisor 同名的字段必须同义。
4. **故障不扩散**——单个被管进程的任何异常不得波及 Barback 或其他被管进程。

**生命周期契约**：Barback 进程 = 所有被管进程的父进程。Barback 退出，被管进程一并退出。

---

## 2. 架构

### 2.1 进程拓扑

```
   登录项 (SMAppService) ── 开机自启
            │
            ▼
 ┌──────────────────────────────────────────────┐
 │  Barback.app  (LSUIElement, 单进程)           │
 │                                              │
 │  ── UI 层（主线程 / AppKit + SwiftUI）──      │
 │   StatusItemController  左右双菜单            │
 │   ConfigWindow · LogViewer · HistoryWindow    │
 │   PreferencesWindow · ImportSheet             │
 │            ▲ 状态快照        ▼ 操作指令        │
 │  ── 核心层（串行队列 core，无 UI 依赖）──      │
 │   Supervisor   状态机 / 退避 / 启停编排       │
 │   ProcessHost  posix_spawn / signal / 进程组   │
 │   ExitWatcher  kqueue NOTE_EXIT / waitpid     │
 │   LogManager   日志 fd 装配 / 轮转            │
 │   Store        SQLite（配置 / 运行 / 事件）    │
 │   ProcSampler  按需 CPU/RSS 采样              │
 │   PowerObserver 睡眠唤醒核对                  │
 └───────┬──────────────────┬───────────────────┘
         │ posix_spawn      │
         ▼ (独立会话/进程组)  ▼
   ┌───────────┐      ┌───────────┐
   │ 服务 A    │      │ 一次性命令 │
   └─────┬─────┘      └─────┬─────┘
         │ fd 1/2 直写       │
         ▼                  ▼
   ~/Library/Logs/Barback/{programs,runs}/*.log
                  ▲
                  └── 日志窗口打开时由 UI 层直接 tail
```

### 2.2 分层与线程模型

| 层 | 线程 | 职责 | 约束 |
| --- | --- | --- | --- |
| UI 层 | 主线程 | 菜单构建、窗口、用户输入 | 只读核心层发布的状态快照；所有操作以指令形式投递到 core 队列 |
| 核心层 | 串行队列 `barback.core` | 全部可变状态、进程生命周期、数据库读写 | **不 import AppKit / SwiftUI**；状态变更后向主线程发布不可变快照 |
| 辅助 | 独立队列 | 日志轮转的文件复制、批量采样、数据库备份 | 结果回投 core 队列 |

单一串行队列持有全部可变状态 → 天然无锁、无数据竞争。核心层与 UI 解耦，使 UI 卡顿不影响监管，也让状态机可脱离 UI 做穷举测试。

定时器统一用 `DispatchSourceTimer` 并设置宽松 `leeway`（≥10% 或 ≥1s），允许内核合并唤醒以省电。

### 2.3 关键决策

| # | 决策 | 理由 | 被否决的替代 |
| --- | --- | --- | --- |
| D-1 | 单进程：GUI 即监管者 | 无 IPC、无版本协商、无守护进程安装/卸载/升级流程；退出语义直观 | 独立守护进程 + launchd 托管：健壮性更高但活动部件翻倍，与"简单优先"冲突 |
| D-2 | Swift 6 + SwiftPM，零第三方依赖 | 原生、体积小、启动快、构建可复现 | Electron（内存 300 MB+）、Python（运行时依赖） |
| D-3 | 状态栏用 AppKit（`NSStatusItem`）分流左右键：左键 `NSPopover` 承载 SwiftUI 面板，右键 `NSMenu` | 左键是最高频路径，`NSMenu` 一行只能给一段文字、动作必须塞进子菜单；popover 里可以把启停、指标、告警补救都放在行上。右键是纯功能清单，`NSMenu` 更轻 | SwiftUI `MenuBarExtra`：无法区分左右键；左键继续用 `NSMenu`：无法去掉二级菜单 |
| D-4 | `posix_spawn` + `POSIX_SPAWN_SETSID` | 可控制会话/进程组（`stopAsGroup` 的前提）、fd 与环境；无 fork 后非 async-signal-safe 调用风险 | Foundation `Process`：无法设 pgid/sid，cmd_mgr 因此清理不掉子孙进程 |
| D-5 | `kqueue EVFILT_PROC/NOTE_EXIT` + `waitpid(WNOHANG)` | 内核事件驱动、零轮询；对非子进程同样有效，是崩溃后接管孤儿的技术前提 | SIGCHLD handler（处理受限）、轮询 `kill(pid,0)`（违反约束 2） |
| D-6 | 子进程 fd 直连日志文件，主程序不中转日志数据 | 日志吞吐对 Barback 的 CPU 开销恒为零；狂输出的程序不会拖垮监管 | 管道回流（supervisor 的做法）：每行日志唤醒一次监管者 |
| D-7 | 日志轮转用"复制后原地截断"（copytruncate） | 直连 fd 模式下 rename 会让子进程继续写旧 inode，只有原地截断能保持 fd 有效 | rename + reopen：需子进程配合 SIGHUP，不通用 |
| D-8 | SQLite 单库存配置/运行记录/事件 | 事务保证、查询能力（执行历史天然需要）、单文件易备份；GUI 唯一入口下不需要人类可读格式 | 文本配置文件：需要解析器、文件监听、并发写保护，且与"只能 GUI 配置"冲突 |
| D-9 | 纯用户级，不装特权助手 | 覆盖真实需求，避免授权弹窗与签名复杂度 | LaunchDaemon + `SMJobBless` |

> **已知取舍**：D-1 使 UI 层的崩溃会连带所有被管进程，且没有外部看门狗把 Barback 拉起来。缓解手段见 §8。

---

## 3. 进程管理

### 3.1 启动流程

```
start(program)  ← autostart / 用户操作 / 自动重启 / 一次性触发
 1. 前置校验：状态允许？可执行文件存在且有 x 位？工作目录存在？
 2. LogManager 备 fd：
      service : out = open(logPath, O_WRONLY|O_CREAT|O_APPEND|O_CLOEXEC, 0644)
      oneshot : out = open(runs/<name>-<runId>.log, 同上)
      err = mergeStderr ? dup(out) : open(errPath) ；写入分隔行（时间/PID/命令行）
 3. argv：useShell=false 时按 POSIX 词法解析 command；true 时 ["/bin/sh","-c",command]
 4. envp：登录环境快照 + program.environment + BARBACK_PROGRAM_NAME
 5. file_actions：fd0←/dev/null，fd1←out，fd2←err，addchdir_np(directory)
 6. attr：POSIX_SPAWN_SETSID | SETSIGDEF | SETSIGMASK
 7. posix_spawn → pid
 8. 立即读 proc_pidinfo(PROC_PIDTBSDINFO).pbi_start_tvsec/usec
      → (pid, startTime) 构成进程身份指纹，用于防 PID 复用
 9. ExitWatcher.register(pid)；关闭父侧 out/err fd
10. 写 live 表 + runs 表；状态迁移；发布快照
```

**要点**

- 默认**不经过 shell**，避开 supervisor 中 `command=bash -c 'foo ; bar'` 被注释语法截断那类坑，也少一层进程；需要管道/重定向时用户显式开 `useShell`。
- `POSIX_SPAWN_SETSID` 让子进程成为新会话首进程，其派生的子孙默认同属一个进程组 → `kill(-pgid, sig)` 可一网打尽。这正是用户现有配置中 `stopasgroup=true` 依赖的行为。
- stdin 接 `/dev/null`，防止读 stdin 的程序永久阻塞。

**API 可用性**（已在本机 macOS 15.7 SDK 核对）：`POSIX_SPAWN_SETSID`/`SETSIGDEF`/`SETSIGMASK` 见 `sys/spawn.h`；部署目标 macOS 14 需用 `posix_spawn_file_actions_addchdir_np`（10.15+），该符号自 macOS 26 更名为 `posix_spawn_file_actions_addchdir`，按可用性分支调用；进程启动时刻取自 `proc_pidinfo(PROC_PIDTBSDINFO)`。

### 3.2 退出感知

`DispatchSource.makeProcessSource(identifier: pid, eventMask: .exit)`（底层即 kqueue `EVFILT_PROC/NOTE_EXIT`）→ 事件投递到 core 队列 → `waitpid(pid, &status, WNOHANG)` 取退出码/致死信号并回收僵尸。全程零轮询：没有进程退出就没有任何唤醒。

被接管的孤儿（非本次进程的子进程）同样能收到 NOTE_EXIT，但无法 `waitpid` 取状态 → 记为"退出码未知"，保守按非预期退出处理（宁可重启，不可失管）。

### 3.3 服务状态机

```
   [start]            存活 ≥ startSeconds
 STOPPED ──► STARTING ──────────────────► RUNNING
   ▲  ▲         │ 启动失败                    │ 进程退出
   │  │         ▼                            ▼
   │  │   retryCount < startRetries ?    autorestart 判定
   │  │    ├─是─► BACKOFF ──到期──► STARTING   ├─重启─► STARTING
   │  │    └─否─► FATAL ──[手动]──► STARTING   └─否──► EXITED
   │  │  [stop] 可从任意活动态进入
   │  └──── STOPPING ◄────────────────────────────────
   └──────────┘ 进程已消失
```

| 当前 | 事件 | 条件 | 新状态 | 副作用 |
| --- | --- | --- | --- | --- |
| STOPPED/EXITED/FATAL | `start` | — | STARTING | spawn；`retryCount` 清零 |
| STARTING | 存活满 `startSeconds` | — | RUNNING | 清零 `retryCount` |
| STARTING | 进程退出 | `retryCount < startRetries` | BACKOFF | 排定退避定时器；`retryCount += 1` |
| STARTING | 进程退出 | 重试耗尽（第 `startRetries+1` 次尝试仍失败） | FATAL | 通知 |
| BACKOFF | 退避到期 | — | STARTING | spawn |
| BACKOFF | `stop` | — | STOPPED | 取消定时器 |
| RUNNING | 进程退出 | `never` | EXITED | — |
| RUNNING | 进程退出 | `always` | STARTING | 经最小间隔后 spawn |
| RUNNING | 进程退出 | `unexpected` 且码 ∈ `exitCodes` | EXITED | 视为正常收工 |
| RUNNING | 进程退出 | `unexpected` 且码 ∉ `exitCodes` | STARTING | 通知（去抖）+ 退避后 spawn |
| RUNNING | 进程退出 | 触发崩溃风暴阈值 | FATAL | 通知，停止重试 |
| RUNNING/STARTING | `stop` | — | STOPPING | 执行停止序列 |
| STOPPING | 进程已退出 | — | STOPPED | **无论 autorestart 都不重启** |

**不变量**（debug 断言）：每个 Program 至多一个活动 PID；STARTING/RUNNING/STOPPING 必有有效 PID；STOPPED/EXITED/FATAL/BACKOFF 必无。

**`autostart` 语义**：Barback 每次启动时无条件拉起所有 `autostart=1` 的服务，**不记忆上次是否被手动停止**（`live` 表的状态只用于崩溃接管，不作为下次启动的依据）。"手动停止不自动重启"只在同一次会话内成立——它由 `stop_requested` 标志阻断本次退出触发的 autorestart，与 autostart 无关。

**退避**：`delay = min(base × 2^(n-1), max)`，默认 base=1s、max=60s，±20% 抖动避免多服务同步重启。

**`startRetries` 语义**：与 supervisor 的 `startretries` 同义——初次尝试之外还允许的重试次数，即总共 `startRetries + 1` 次尝试后仍失败才进 FATAL（design.md §1 约束 3「同名字段必须同义」）。

**崩溃风暴保护**（独立于 `startRetries`）：滑动窗口内（默认 10 分钟）重启超阈值（默认 10 次）→ 强制 FATAL。这覆盖"每次都活过 `startSeconds` 但很快就崩"的情形，supervisor 对此无保护。

### 3.4 一次性命令生命周期

复用同一套 spawn / 退出感知 / 停止序列，但走独立的简化状态：

```
IDLE ──[运行]──► RUNNING ──┬─ 退出码 ∈ exitCodes ─► SUCCEEDED
                          ├─ 其他退出码/信号 ────► FAILED(码)
                          ├─ 超过 timeoutSeconds ─► TIMEOUT   （先走停止序列）
                          └─ 用户中止 ───────────► CANCELLED （先走停止序列）
```

- **无** autostart / autorestart / startSeconds / startRetries / 退避——一次性命令永不自动重试。
- 禁止并发：RUNNING 时菜单「运行」置灰，`Supervisor.dispatchOneshotEvent` 无条件拒绝重复触发。曾经计划过 `allowConcurrent=true` 放开多实例，但 `OneshotRuntime`/`currentRunId` 只有单槽位记账，两个并发实例会互相踩踏对方的运行记录，故已放弃该方向并移除相关字段（ex-F12）。
- `confirmBeforeRun=true` 的命令在手动触发前弹确认框；配置 CRON 即启用无人值守执行，界面明确说明定时触发不弹确认。
- 每次执行写一条 `runs` 记录并分配独立输出文件 `runs/<name>-<runId>.log`——文件名取决于 run id，所以路径只能在插入记录之后回写（`Store.setRunLogPath`）；超出保留条数（默认 50）时按 FIFO 删记录与文件。
- 终态触发系统通知（结果 + 耗时），点击通知打开该次输出。

#### CRON 定时（v0.3.3）

- `Program.cronExpression: String?` / `program.cron_expression TEXT`，空值关闭，仅对启用的一次性命令生效。数据库 v3 原子迁移加列，迁移前备份配置；旧 JSON 备份缺少该可选字段时仍可恢复。
- 五段数字表达式：分（0–59）、时（0–23）、日（1–31）、月（1–12）、星期（0–7，0/7 为周日），支持 `*`、列表、范围、步长；不支持秒、名称、`@daily`、Quartz 扩展。日或星期以 `*` 开头时两者都须匹配，否则采用 CRON 的 OR 语义。保存时拒绝非法表达式和永不存在的日期。
- `CronExpression` 无 I/O，使用本地时区的公历：跳过不匹配的日期，再直接选择允许的时/分，不逐分钟扫描。搜索上限为 8 年（覆盖 2100 年等非闰世纪造成的闰日间隔）；夏令时缺失时间跳过、重复本地时间只取第一次。
- `CronScheduler` 在 core 串行队列缓存解析结果和下一次时间，所有条目共用一个 `DispatchSourceTimer`，按最早的墙钟时间单次唤醒，固定 1 s leeway；没有有效计划、休眠或退出时没有调度定时器。回调只重新计算到期条目的下次时间，不添加后台轮询、外部 cron/launchd 作业或调度记录表。
- 启动、配置保存/删除、唤醒、系统时间/时区变更后，从当前时间严格向后计算；休眠前取消定时器，代次标记拒绝取消前已排队的回调。错过的时间不补跑；正常回调允许在指定分钟内的系统调度延迟，迟到整分钟后跳过。计划不持久化，也不保存待补跑队列。
- 触发复用一次性命令的状态机、超时、日志和历史，`run.trigger = 'cron'`。正在执行（含停止中）的命令跳过当次触发、不并发、不排队；禁用或删除中的条目不触发。修改计划立即生效，不影响已启动的命令，退出清理前关闭调度。

### 3.5 停止序列（两类通用）

```
1. 状态 → STOPPING，置 stopRequested（该标志使本次退出绝不触发自动重启）
2. kill(stopAsGroup ? -pgid : pid, stopSignal)        # 默认 SIGTERM
3. 起 stopWaitSeconds 定时器（默认 10s）
4a. 收到 NOTE_EXIT → 取消定时器 → killAsGroup 时补发 kill(-pgid, SIGKILL) 清残留 → STOPPED
4b. 定时器到期 → kill(…, SIGKILL) → 再等 2s 兜底 → STOPPED（记 warning 事件）
```

`restart` = stop 完成（或超时 KILL）后再 start，两段之间不给自动重启逻辑插入的机会。

### 3.6 应用退出时的清理

```
applicationShouldTerminate:
 1. 若有一次性命令在跑 → 弹确认（"N 个命令正在执行，退出将终止它们"）
 2. 返回 .terminateLater，在 core 队列按 priority 降序对所有活动进程执行停止序列
 3. UI 若在 1 秒内未完成，显示带进度的停止面板（列出仍在停止的项）
 4. 全部进入终态 → 提交数据库事务 → NSApp.reply(toApplicationShouldTerminate: true)
 5. 兜底：总时长超过 max(各 stopWaitSeconds) + 5s 仍未清空 → 对残余 pgid 直接 SIGKILL 后退出
```

被 SIGTERM（注销/关机）时走同一路径但跳过确认与面板：系统本就会结束所有进程，此时只需尽快落盘。

### 3.7 崩溃后的接管

单进程架构下 Barback 崩溃会留下失管孤儿，违反生命周期契约。启动时修复：

```
1. 读 live 表（上次运行的 pid / startTime / pgid / state / retryCount）
2. 若记录的 appBootId 等于本次 → 说明是正常启动，表应为空；否则逐条身份校验：
     a. kill(pid, 0) 成功？ b. 进程启动时刻与记录一致？（防 PID 复用）
3. 双因子通过 → 接管：ExitWatcher.register(pid)，恢复 RUNNING（一次性命令恢复 RUNNING 并接管超时计时）
4. a 成功 b 失败 → PID 已复用，原进程已消失 → 按"退出码未知"处理
5. a 失败 → 进程已在 Barback 缺席期间退出 → 服务按 autorestart 语义处理，一次性命令记为"结果未知"
6. 接管完成后再处理 autostart（避免重复启动已接管的服务）
7. 事件日志记 `recoveredFromCrash`，面板顶部提示"上次异常退出，已接管 N 项"，带关闭按钮（`Supervisor.dismissRecoveryNotice` 清零 `recoveredCount`）——`recoveredCount` 在进程存活期内不会自然归零，没有这个按钮该提示会在每次打开面板时重复出现
```

`live` 表在每次状态迁移后同步写入（当前未做合并批量写入——每次迁移一次 `UPSERT`），崩溃时最多丢失最近一次尚未落盘的状态变化。

### 3.8 睡眠 / 唤醒

订阅 `NSWorkspace.didWakeNotification`，唤醒后延迟 3 秒对所有活动 PID 做一次 §3.7 的双因子校验，修正睡眠期间的状态漂移。生命周期定时器基于 mach 单调时钟调度（`.now() + N`），系统睡眠期间该时钟本身暂停，故定时器天然按"清醒时长"到期，无需显式重算——`backoffEndDates`（面板倒计时用的墙钟时间戳）在一次长睡眠后可能短暂显示与实际到期时间不符的倒计时，下一次快照发布即会更正。

CRON 使用墙钟时间，另订阅 `NSWorkspace.willSleepNotification`：休眠前取消 CRON 定时器，唤醒时立即从当前时间重新计算，只安排未来时间，不等待上述 3 秒存活核对。系统时间和时区变化也通过通知重算，不靠定期检查。

---

## 4. 日志

**写入（零中转）**：子进程 fd 1/2 直连日志文件（`O_APPEND`，内核保证单次 write 原子追加）。Barback 在进程生命周期内完全不参与日志数据流动——这是"日志吞吐 CPU 开销 ≈ 0"的实现基础。

**轮转**（仅服务；一次性命令按运行记录 FIFO 清理）：

- 触发：宽松定时器每 300 s（leeway 30 s）`stat` 各日志文件；另在每次启停时顺带检查。实际的复制/截断在一个后台 utility 队列上执行，不占用 `barback.core`——单个服务的超大日志文件不应阻塞其他被管进程的监管（design.md §1 约束 4）。
- 动作：`<name>.log` → 复制为 `.1`（旧的依次后移，超 `backups` 的删除）→ 对原文件 `ftruncate(0)`（子进程因 `O_APPEND` 从 0 继续写）→ 写入轮转标记行 → 记 `logRotated` 事件。
- **取舍**：复制与截断之间写入的极少量数据可能丢失。提供 `rotatePolicy = onRestart` 严格模式：仅在服务重启时 `rename` 轮转，此时无写入者，零丢失。
- 写失败（ENOSPC 等）：子进程的 fd 直连日志文件，Barback 并不在那条数据路径上，因此无法实时感知单次 `write` 失败；下一次周期性轮转检查（`stat`/复制/截断的过程）若因磁盘写满而出错，会记一条 `logWriteFailed` error 事件，**不停止业务进程**。

**重命名与删除**：默认日志路径由程序名派生，因此改名时 `LogManager.renameServiceLogs` 会把 `programs/<旧名>.out.log` 及其 `.N` 备份一并 `rename` 过去——`rename(2)` 保持 inode，运行中的子进程通过已打开的 fd 继续写，输出无缝落到新文件；显式配置过 `logPath` 的程序不动。删除程序时一并删除其 `run` 记录指向的输出文件与默认日志文件（`ON DELETE CASCADE` 会先抹掉唯一指向这些文件的记录，必须先取路径再删行）。

**读取（按需）**：日志窗口打开时由 UI 层直接读文件——`seek` 到 `max(0, size − 2 MB)` 对齐行边界后加载；更新用 `DispatchSource.makeFileSystemObjectSource(.write|.extend|.rename|.delete)` 增量读取，并监听最近的已存在父目录，以处理文件创建和轮转后的监听重建。自动滚动与暂停更新独立，手动向上滚动退出自动滚动；恢复更新立即重载末尾内容，包括等长重写。行数组设 5000 行上限。窗口关闭即注销监听、归零开销。渲染用 `NSTextView`（`NSViewRepresentable` 包装）而非 SwiftUI 列表，保证大文本性能。

---

## 5. 数据层

### 5.1 存储位置

```
~/Library/Application Support/Barback/
├── barback.db            (+ -wal, -shm)      # 唯一数据源，0600
└── backups/config-<ts>.json                  # 每次配置变更后的滚动备份，保留 10 份

~/Library/Logs/Barback/
├── barback.log                               # 自身日志（轮转）
├── programs/<name>.out.log[.1..N]            # 服务日志
└── runs/<name>-<runId>.log                   # 一次性命令每次输出
```

SQLite 以 **WAL + `synchronous=NORMAL`** 运行，写入全部发生在 core 串行队列（单写者），无并发写问题。启动时执行 `PRAGMA quick_check`（比 `integrity_check` 快一到两个数量级，代价是跳过索引交叉校验，足以覆盖启动时最常见的"文件根本坏了"这一类问题），失败则从最近备份恢复并提示。

### 5.2 Schema

```sql
PRAGMA user_version = 1;                      -- 迁移依据

CREATE TABLE program (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL UNIQUE,                  -- [A-Za-z0-9._-]{1,64}
  kind TEXT NOT NULL,                         -- 'service' | 'oneshot'，创建后不可改
  enabled INTEGER NOT NULL DEFAULT 1,
  command TEXT NOT NULL,
  use_shell INTEGER NOT NULL DEFAULT 0,
  directory TEXT,                             -- NULL = ~
  env_json TEXT NOT NULL DEFAULT '{}',        -- {"K":{"v":"...","sensitive":false}}
  group_name TEXT,
  priority INTEGER NOT NULL DEFAULT 100,      -- 小者先启动、后停止
  notes TEXT,
  -- service 专用
  autostart INTEGER NOT NULL DEFAULT 1,
  autorestart TEXT NOT NULL DEFAULT 'unexpected',   -- never|unexpected|always
  exit_codes TEXT NOT NULL DEFAULT '[0]',
  start_seconds INTEGER NOT NULL DEFAULT 5,
  start_retries INTEGER NOT NULL DEFAULT 3,
  backoff_base REAL NOT NULL DEFAULT 1.0,
  backoff_max REAL NOT NULL DEFAULT 60.0,
  storm_window_sec INTEGER NOT NULL DEFAULT 600,
  storm_max_restarts INTEGER NOT NULL DEFAULT 10,
  -- oneshot 专用
  timeout_seconds INTEGER NOT NULL DEFAULT 0, -- 0 = 不限
  confirm_before_run INTEGER NOT NULL DEFAULT 0,
  allow_concurrent INTEGER NOT NULL DEFAULT 0,
  history_limit INTEGER NOT NULL DEFAULT 50,
  cron_expression TEXT,                       -- NULL = 关闭，五段 CRON（v3）
  -- 停止（两类通用）
  stop_signal TEXT NOT NULL DEFAULT 'TERM',
  stop_wait_seconds INTEGER NOT NULL DEFAULT 10,
  stop_as_group INTEGER NOT NULL DEFAULT 1,
  kill_as_group INTEGER NOT NULL DEFAULT 1,
  -- 日志
  log_path TEXT, log_merge_stderr INTEGER NOT NULL DEFAULT 1,
  log_stderr_path TEXT,
  log_max_bytes INTEGER NOT NULL DEFAULT 10485760,
  log_backups INTEGER NOT NULL DEFAULT 3,
  log_rotate_policy TEXT NOT NULL DEFAULT 'size',   -- size|onRestart|never
  created_at REAL NOT NULL, updated_at REAL NOT NULL
);

-- 运行时快照：崩溃恢复的唯一依据，每次状态迁移后写入
CREATE TABLE live (
  program_id INTEGER PRIMARY KEY REFERENCES program(id) ON DELETE CASCADE,
  app_boot_id TEXT NOT NULL,                  -- 本次 Barback 启动的唯一 id
  state TEXT NOT NULL,
  pid INTEGER, pgid INTEGER,
  proc_start_time REAL,                       -- 防 PID 复用
  started_at REAL, retry_count INTEGER NOT NULL DEFAULT 0,
  stop_requested INTEGER NOT NULL DEFAULT 0,
  run_id INTEGER,                             -- oneshot 当前运行
  needs_restart INTEGER NOT NULL DEFAULT 0
);

-- 运行记录：服务每次启动一条，一次性命令每次执行一条
CREATE TABLE run (
  id INTEGER PRIMARY KEY,
  program_id INTEGER NOT NULL REFERENCES program(id) ON DELETE CASCADE,
  trigger TEXT NOT NULL,                      -- manual|autostart|autorestart|retry|cron
  pid INTEGER, started_at REAL NOT NULL, ended_at REAL,
  exit_code INTEGER, term_signal INTEGER,
  outcome TEXT,                               -- succeeded|failed|timeout|cancelled|unknown
  log_path TEXT
);
CREATE INDEX idx_run_program_time ON run(program_id, started_at DESC);

CREATE TABLE event (
  id INTEGER PRIMARY KEY, ts REAL NOT NULL,
  level TEXT NOT NULL,                        -- info|warn|error
  program_id INTEGER, type TEXT NOT NULL, detail_json TEXT
);
CREATE INDEX idx_event_time ON event(ts DESC);

CREATE TABLE setting (key TEXT PRIMARY KEY, value TEXT NOT NULL);
```

事件类型：`appStarted` / `appStopping` / `recoveredFromCrash` / `stateChanged` / `processSpawned` / `processExited` / `restartScheduled` / `enteredFatal` / `stopTimeout` / `logRotated` / `logWriteFailed` / `configChanged` / `imported` / `wakeReconcile`。保留策略：事件表超 20000 行时按时间裁剪；`run` 表按每程序 `history_limit` 裁剪并同步删除输出文件。

### 5.3 环境变量快照

登录项启动的进程不继承用户登录 shell 的 PATH（macOS 上最常见的"终端能跑、自启跑不了"问题）。对策：首次运行及每次应用启动时执行 `$SHELL -l -i -c 'export -p'` 抓取登录环境，过滤易变项（`_`、`PWD`、`SHLVL`、`OLDPWD`、`TERM*`）后存入 `setting` 表；以此为基础环境，程序级 `env_json` 在其上叠加。偏好中可查看、刷新、逐项禁用。

### 5.4 配置变更与运行中的服务

保存配置时按字段分类处理：

| 字段类别 | 字段 | 处理 |
| --- | --- | --- |
| 非运行时 | autostart / autorestart / exit_codes / start_retries / 退避 / priority / group / notes / 轮转参数 / oneshot 的 confirm & history_limit | 立即生效，不重启 |
| 运行时 | command / use_shell / directory / env / 日志路径 / stop_* / timeout | 未运行则下次启动生效；运行中则由 `Supervisor` 记下该 id（下次 spawn 即清除），面板行显示「配置已变更，重启后生效」并给出「立即重启」，配置窗口提供「保存并重启」 |

---

## 6. GUI

### 6.1 状态栏图标

`NSStatusItem(variableLength)`。主体始终是酒杯（有服务运行时为实心 `wineglass.fill`，否则为空心 `wineglass`），状态以右下角的小徽标叠加，而不是把整个图标换成警告三角或虚线圆——那样恰恰在需要注意时让人认不出这是 Barback。徽标按优先级取一：

| 徽标 | 条件 | 绘制 |
| --- | --- | --- |
| 红点 | 有服务 `FATAL`，或有一次性命令最近一次失败 / 超时 | 系统红，非 template |
| 强调色点 | 有一次性命令执行中 | `controlAccentColor`，非 template |
| 空心环 | 有「应当在跑」的服务（已启用且自动启动）处于已停止 / 已退出 | 单色，template |
| 无 | 以上皆否 | template |

酒杯本体始终作为 `isTemplate = true` 图像由系统菜单栏按壁纸/系统明暗着色，并在角标区域预先抠出空隙；彩色徽标（红三角 / 蓝点）绘制在独立的非交互叠加视图 `StatusBadgeOverlayView` 上。这样即使用户在偏好设置里将 Barback 强制设为浅色或深色（覆写 `NSApp.appearance`），酒杯依然严格适配系统菜单栏明暗而不隐形。图标状态只在变化时重建（`StatusItemController.refreshIcon`）。不做持续动画以免耗电。日志写入失败目前只记事件与通知，不进图标——快照里没有这一状态。

### 6.2 左右键分流

SwiftUI `MenuBarExtra` 无法区分左右键，故用 AppKit。左键打开**程序面板**（`NSPopover` + SwiftUI），右键弹出应用 `NSMenu`：

```swift
statusItem.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
statusItem.button?.action = #selector(handleClick(_:))

@objc func handleClick(_ sender: NSStatusBarButton) {
    let e = NSApp.currentEvent!
    let isRight = e.type == .rightMouseUp
        || (e.type == .leftMouseUp && e.modifierFlags.contains(.control))
    isRight ? showAppMenu()       // 打开瞬间才构建，用完摘除，下次点击仍走 action
            : togglePanel()       // popover 关闭即释放 contentViewController
}
```

面板与菜单都**只在打开的瞬间构建、关闭即释放**。服务的 CPU 显示当前进程自启动以来累计消耗的 CPU 时间（用户态 + 内核态），直接读取 `proc_taskinfo` 的累计值并将 mach 时间单位换算为秒；首次采样即可显示，关闭面板不清零，服务重启后按新进程重新计数。CPU/RSS 在面板打开时立即采样，打开期间每 3 秒刷新；若打开时有正在执行的一次性命令，800 ms 后再采样一次，以尽快给出命令的即时 CPU%。占用率需要两次采样的差值，不能将首次采样当成 0.0%。

面板另有一个**每秒推进一次 `Date()`**的时钟（`StatusPanelModel.startClock`），用于推进运行时长与退避倒计时——`backoff_remaining` 冻结在快照发布时刻，而 BACKOFF 等待期间不会有新快照，没有这个时钟时倒计时与进度发丝线在面板打开期间完全静止（与 §6.3 的约定相悖）。每第三个时钟周期刷新一次资源采样；没有活动进程时不调用系统进程采样 API。时钟随面板关闭一并取消。

`popoverDidClose` 取消尚未落地的第二次采样、停掉时钟并清空采样历史：**面板关闭时不采样 CPU/RSS、不走时钟**，这是常态零开销的关键。

### 6.3 左键面板

原来的左键是标准 `NSMenu`：一行只放得下名称与一句状态，启停要先展开子菜单、再移动到目标项，是全 App 使用频率最高却最慢的一条路径。改为自绘面板后，**日常动作直接落在行上**，长尾动作收进行内抽屉，不再有二级菜单。

```
┌─ 左键面板（宽 420）────────────────────────────────────────┐
│ ●3 运行中  ○1 已停止  ◑1 过渡中  ⚠1 失败          ⚙  ⋯   │ ← 摘要胶囊（可点击筛选）+ 配置 ⌘, + 应用菜单
│ 🔍 搜索程序                                （> 8 项时出现）│
├────────────────────────────────────────────────────────────┤
│ ⓘ 需要处理 2                                              │ ← 有 FATAL 时为红，否则橙
│ ▎◑ api-server                     [■ 停止]                │
│    重试 2/3 · 12 秒后重试 · 上次退出 3 分钟前 · 退出码 1   │
│    ▁▁▁▁▁▁▁▁▃▃▃▃▃▃▃▃▃▃▃▃  ← 退避倒计时                     │
│ ▎⚠ tunnel-gateway                 [▶ 启动]                │ ← 补救动作常亮
│    启动失败 · 已重试 3 次 · 上次退出 8 分钟前 · 退出码 127 │
│    ⚠ 自动重试已停止 · 退出码 127               查看日志    │
│ 服务 4                                                     │
│  网络 2                                                    │
│ ▎● nslocal                        [ 停止 ]                │ ← 静息：中性胶囊，次级按钮保留位置
│    运行中 · up 2d3h · CPU 累计 12.3s · 48.0 MB             │
│ ▎● web-api                        [■ 停止] [↻] [📄] [⌄]   │ ← 悬停 / 选中：主动作着色、次级按钮平铺
│    运行中 · up 5h12min · CPU 累计 4min12s · 212 MB         │
│  未分组 2                                                  │
│ ▎○ voice_typer_server             [ 启动 ]                │
│    已停止 · 上次退出 昨天 18:40 · 退出码 0                 │
│ 一次性命令 1                                               │
│  ✓ backup-db                      [ 运行 ]                │
│    上次成功 · 上次 2 小时前 · 耗时 3.4 秒 · 共 27 次       │
├────────────────────────────────────────────────────────────┤
│ ⚠ tunnel-gateway 进入启动失败 · 8 分钟前   [批量操作 ▾] │
└────────────────────────────────────────────────────────────┘

展开抽屉（点标题行 / 指标行任意处，或行末 ⌄）
 命令  /usr/local/bin/nslocal --config ~/x.yml        [复制]
 目录  ~/work
 日志  ~/Library/Logs/Barback/programs/nslocal.out.log
 分组 网络        启动于 09-06 13:33
 自动启动 开      自动重启 非预期退出      停止信号 SIGTERM
 [在 Finder 中显示]  [复制 PID 4821]  [清除状态]¹  [编辑配置…]
 ¹ 仅 FATAL
```

**行上的动作**取决于状态，一次点击即生效，不需要先选中：

| 状态 | 主按钮 | 平铺图标按钮 |
| --- | --- | --- |
| 服务 运行中 / 启动中 / 重试中 | 停止（红） | 重启 · 日志 · 展开 |
| 服务 已停止 / 已退出 | 启动（绿） | 重启（禁用）· 日志 · 展开 |
| 服务 启动失败 | 启动（绿，**常亮**） | 重启（禁用）· 日志 · 展开 |
| 服务 停止中 | 强制终止（红，**常亮**） | 重启（禁用）· 日志 · 展开 |
| 服务 已停用（未在运行） | 启用（绿） | 重启（禁用）· 日志 · 展开 |
| 一次性 执行中 | 中止（红） | 输出 · 历史 · 展开 |
| 一次性 其他 | 运行（强调色） | 输出 · 历史 · 展开 |

- **颜色预算**：主按钮静息时是中性灰胶囊，指针悬停、键盘选中或抽屉展开时才显出红 / 绿 / 强调色——十个健康服务曾是十颗红色「停止」胶囊，把颜色全花在了最不需要提醒的状态上。只有补救性的主动作（FATAL 的「启动」、STOPPING 的「强制终止」）始终着色（`StatusStyle.PrimaryAction.isUrgent`）。「运行中」「上次成功」属于**安静态**：颜色留在状态图标与服务的状态脊，文字退为次要色。颜色因此留给 BACKOFF 的橙与 FATAL 的红。
- **状态文字在指标行开头**（「运行中 · up 2d3h · CPU 累计 12.3s · …」），标题行只放状态点、名称、主按钮与次级按钮，名称因此多出约 50 pt。紧凑密度没有指标行，状态徽标留在标题行。已停用是属性而非状态，与运行状态同时展示；正常密度使用「已停用」标签，紧凑密度使用带提示与读屏标签的停用图标。
- **PID 不在指标行**：它是最少被看的数字，却占着最显眼的位置；抽屉里的「复制 PID」仍可直达（服务与一次性命令都有）。
- **相对时间**：上次退出 / 上次执行显示「刚刚 / 12 分钟前 / 3 小时前」，超过一天才显示「09-06 13:33」形式的绝对时间（`StatusStyle.relative`）。
- **需要处理**：`FATAL`、`BACKOFF`、重试中的 `STARTING`（`retry_count > 0`）以及运行中改了配置待重启的服务，从原位置提到列表顶部的「需要处理」分节（`StatusStyle.needsAttention`）。STARTING 只在重试时计入：崩溃循环在 BACKOFF ↔ STARTING 间每几秒切换一次，若首次启动也算，行会在两节之间来回跳，无法点中。键盘 ↑/↓ 按这一绘制顺序走。
- **摘要胶囊可点击**：点「⚠ 1 服务失败」或「✗ 1 命令异常」只看对应条目；命令异常与菜单栏徽标共用 `hasOneshotProblem`，包括上次失败或超时的非执行中命令，再点或按 Esc 恢复。计数与筛选共用 `PanelFilter.matches`，胶囊承诺的行数与筛出的行数不会不一致。筛中的类别若已清零（胶囊随之消失），筛选自动解除。六个胶囊同时出现放不下时（`ViewThatFits`）隐去文字，只留符号与数字，文字留在提示与读屏中。
- 状态**同时用形状、文字与颜色表达**：服务使用实心绿点=运行 / 橙色转轮=启动中·停止中 / 空心灰点=停止·退出 / 红⚠=启动失败，并在行首保留同色竖条作为可扫视的状态脊。一次性命令不显示竖条：尚未执行用灰色终端图标，执行中用蓝色转轮，结束后用静态 ✓✗ 等结果图标与「上次成功 / 上次失败 / 上次超时 / 上次已中止 / 上次结果未知」文案，重启应用后恢复的结果也沿用此展示。顶部「执行中」摘要使用同一蓝色；成功结果只保留小图标的绿色，避免被误读为持续运行。
- 强制终止只在 `STOPPING` 出现——状态机也只在这个状态接受 `forceKill`，其余状态给出这个按钮等于给一个死键。它会先关面板再弹确认。
- 异常态用整条提示带表达而不是一行小字。`FATAL` 的提示带写明退出码 / 信号，按钮是「查看日志」——失败后要回答的是「为什么」；「清除状态」（不启动、只回到 STOPPED）是更少用的一步，收进抽屉。运行中改过运行时字段给「立即重启」。
- 退避用倒计时 + 进度发丝线。快照里的 `backoff_remaining` 冻结在发布时刻，面板按本地时钟（§6.2 的每秒时钟）推进，不必等定时器到点才更新。
- 行上的次级按钮在鼠标移入、键盘选中或抽屉展开时平铺显示在主按钮后方：服务为重启 / 日志 / 展开，一次性命令为本次输出 / 历史 / 展开，均可直接点击。按钮预留位置，显隐不推动主按钮移动；隐藏时不接受点击或读屏焦点，同样的动作保留在行的 `accessibilityActions` 中。编辑配置位于展开详情。名称提供完整文本提示。
- **点击展开的范围只有标题行与指标行**；抽屉在点击区域之外，在两条信息之间点一下、或想在路径上定位光标，不会把抽屉收起。
- **头部 ⋯** 弹出与右键完全相同的应用菜单（同一份 `AppMenuBuilder.entries`），每项先关面板再执行——多数人不会想到去右键一个菜单栏图标。
- **底栏只有一行**：左侧依次显示复制提示 →「最近问题」（过去 24 小时内最新的 warn / error 事件，形如「tunnel-gateway 进入启动失败 · 8 分钟前」，点击打开事件日志；Supervisor 静默自动重启的崩溃就是在这里被看见）→ 活动进程合计（「3 个进程运行中 · 310 MB」；服务只有累计 CPU 时间，相加没有意义，故只合计内存）。事件只在面板打开时与打开期间快照变化时各查一次最新 50 条，不轮询。右侧固定为「批量操作」菜单，明确列出启动全部已启用服务、停止全部程序、重启全部活动服务，并说明作用范围不受搜索与筛选影响。停止 / 重启照旧先确认，停止与强制终止确认的默认回车操作为取消。原来的快捷键提示与版本号不再常驻：快捷键写进各按钮的提示，版本在「关于」里。
- 键盘（BAR-10）：面板打开即聚焦搜索框；↑/↓ 按绘制顺序移动选中行并滚动到可见，↩ 展开/收起抽屉，⌘↩ 执行该行主动作，⌘L 打开该行日志，⌘R 重启该行服务（仅运行中）。Esc 逐层退出：先清搜索，再清筛选，最后关闭面板。按键由 `StatusItemController` 在面板显示期间挂的 `NSEvent` 本地监视器转发给 `StatusPanelModel.handleKeyDown`。↩ 与 ⌘↩ 这样分工是刻意的：在搜索框里打完字顺手敲回车太容易，不能让它停掉一个服务。
- 搜索、筛选及快照变化会清除不可见条目的选择和展开状态；快捷键执行前再次核对条目可见性，按键监听限定于面板窗口。
- 主按钮的文案、图标、配色与行为统一来自 `StatusStyle.primaryAction(for:)`，键盘路径与按钮走同一个入口。
- 项数 > 8 时出现搜索框；已有搜索内容时继续保留搜索框，避免删减程序后无法清除搜索；服务存在一个以上 `group_name` 时按分组分节。
- 紧凑密度（偏好设置）去掉指标行（状态徽标回到标题行），其余不变。

### 6.4 右键菜单

```
关于 Barback                            ← 打开 macOS 标准关于面板
────────────────────────────────────────
打开配置窗口                       ⌘,
执行历史  /  事件日志
打开日志目录
────────────────────────────────────────
偏好设置
开机自动启动                         ✓
从 supervisor 粘贴导入
────────────────────────────────────────
导出诊断包
────────────────────────────────────────
退出 Barback（将停止全部被管进程）  ⌘Q
```

菜单以数据形式定义（`AppMenuBuilder.entries`），右键 `NSMenu`、面板头部的 ⋯ 与主菜单的应用子菜单共用这一份。「开机自动启动」的勾选在每次菜单验证时重读 `SMAppService` 状态（`ClosureMenuItem.stateProvider`），主菜单虽然只在启动时构建一次也不会显示过期状态。退出项保留括号里的警告：退出只对执行中的一次性命令弹确认，这个标题是服务会随之全部停止的唯一提示。

应用启动时安装主菜单及标准「编辑」菜单，将撤销、重做、剪切、复制、粘贴和全选快捷键交给 AppKit 响应链处理，使导入窗口与配置窗口中的文本控件支持原生编辑快捷键。

### 6.5 配置窗口

SwiftUI `NavigationSplitView` 挂在 AppKit 窗口上，默认 980×680、最小 840×560。左侧管理程序集合，右侧是按任务分组的单页编辑器，保存栏固定在底部。

```
┌─ 配置 ──────────────────────────────────────────────────────────────┐
│ 程序             ＋ │ api-server                         日志  ⋯   │
│ 搜索程序…           │ 服务 · 运行中 · PID 4821                     │
│ 分组方式：按类型    ├──────────────────────────────────────────────┤
│                     │ 基本信息                                     │
│ 服务              2 │   名称       [api-server                   ] │
│ ● api-server        │   分组       [开发环境                   ▾ ] │
│   运行中            │                                              │
│ ○ tunnel            │ 启动命令                                     │
│   已停止            │   [/usr/local/bin/server --port 8080       ] │
│                     │   执行方式   [直接执行 | 通过 Shell]          │
│ 一次性命令        1 │   工作目录   [~/projects/api      ] [选择…]  │
│ ○ backup-db         │   ▸ 环境变量          未添加 · 使用登录环境  │
│   成功              │                                              │
│                     │ 运行规则                                     │
│                     │   启用此配置                           [开]  │
│                     │   随 Barback 启动                      [开]  │
│                     │   自动重启                    [仅异常退出 ▾] │
│                     │   ▸ 启动判定与重试      5 秒 · 最多重试 3 次 │
│                     │   ▸ 停止方式          TERM · 10 秒后强制停止 │
│                     │ ▸ 日志与保留                                 │
│                     │ ▸ 备注                                       │
│                     ├──────────────────────────────────────────────┤
│                     │ 有未保存的更改           [放弃更改] [保存]   │
└─────────────────────┴──────────────────────────────────────────────┘
```

- **布局与操作归属**：侧栏理想宽度 224pt（200–280pt），顶部集中添加、导入、搜索与分组方式；不再重复放置底部加减按钮。复制、删除在详情的更多菜单及列表右键菜单中。列表仅显示名称与简短状态，当前编辑项标记未保存，PID 位于详情头部。
- **表单分组**：基本信息 → 启动命令（命令、执行方式、工作目录、环境变量）→ 运行规则 → 日志与保留 → 备注。启用开关带可见标签，属于保存后生效的配置，不是即时启停按钮。服务的自动重启、启动判定与重试、启动顺序、停止方式归入运行规则。一次性命令显示执行前确认、超时和成功退出码；输出与历史保留单独分组。
- **视觉层级**：详情头部、滚动正文与固定保存栏共同采用 24pt 水平边距及 820pt 最大内容宽度；正文区块间距 24pt，区块内部统一行距和标签宽度。命令占整行，空环境变量默认折叠，有内容时默认展开。颜色主要表达状态、错误和主操作。
- **渐进展开**：高级组最多一层折叠，收起时显示当前配置摘要。偏离默认值标记为「自定义 N 项」，与「未保存」严格区分；恢复默认值按钮在组内。错误自动展开相应组，修复后保持展开。
- **编辑连续性**：窗口重新打开时恢复上次选择（已删除时选择第一项）；本次窗口会话内，按程序保留展开状态及滚动区顶部的章节，切换回来恢复到该章节。
- **环境变量**：模型独立持有原始文本草稿，输入过程中保留空行、未完成行、值中的等号与空格。有效文本同步到配置，非法文本仍参与脏状态与离开确认；保存时阻止缺失等号、空变量名、重复变量名等错误，按行号报告，不静默丢弃或覆盖。`*KEY=VALUE` 标记敏感变量，错误消息不包含值。
- **保存与生效**：未修改时禁用保存；运行中的服务存在待生效配置或运行时字段修改时，提供「保存并重启」。仅在没有未保存修改且存在待生效配置时提供「立即重启」。重启提示条只说明生效条件，操作集中在底部。一次性命令不显示保存并重启。保存进行中禁止编辑、重复提交和关闭，避免异步保存覆盖后续编辑。放弃整份草稿需确认，不绑定 Esc；配置侧栏与详情头部共用面板的状态图标与文案，停用属性独立展示。
- **校验与键盘**：命令实时解析，其余配置停止输入 0.5 秒后校验；保存失败时显示错误数量、滚动到第一个错误所在分区并聚焦字段。⌘S 保存、Esc 放弃更改、⌘D 复制、⌘⌫ 删除，⌘N 新建服务、⇧⌘N 新建一次性命令。标题栏 edited 圆点与原始环境变量草稿同步，切换和关闭时保护未保存内容。
- 左栏按「类型 / 分组 / 状态 / 名称」分组；仅在按类型且未搜索时允许拖拽排序 = 调整 `priority`。日常启停归状态栏面板。
- 首次使用时显示添加／导入引导。删除前确认，并提示会清除执行历史及停止正在运行的程序。

### 6.6 其他窗口

| 窗口 | 要点 |
| --- | --- |
| 日志查看器 | 每程序一个窗口；程序入口跟随最新输出路径，一次性命令标明执行时间与记录 ID。自动滚动 / 暂停更新 / 回到最新独立；过滤只作用于已加载内容，显示匹配行数。原生查找保留上下文并高亮、前后跳转。底部显示加载范围、路径与大小 |
| 执行历史 | 表格（程序 / 时间 / 触发 / 结果 / 耗时 / 退出码），筛选在分页前执行，显示总数并支持加载更多。程序入口每次更新筛选，异步响应核对请求标识。历史输出固定在所选记录，一次性命令提供「用当前配置再次运行…」并确认配置来源，执行中禁用。清理前读取全部匹配的已结束记录并显示范围和数量；删除核对 ID、程序与起止时间，保留确认期间新增或结束的记录以及复用旧 ID 的记录 |
| 事件日志 | 表格（时间 / 级别 / 对象 / 类型 / 详情），按对象与级别筛选，可导出 |
| 偏好设置 | 单页分组表单：通用（外观：跟随系统/浅色/深色即时生效、语言、开机自启、面板密度、日志字号）/ 通知（分级开关、去抖窗口）/ 维护（环境快照刷新、数据库备份目录）；外观与语义色板规范见 `docs/appearance-theme-spec.md` |

### 6.7 无障碍与本地化

菜单项与按钮提供 `accessibilityLabel`；状态不单靠颜色传达；完整键盘导航；尊重"减少动态效果"与系统字号；首发 zh-Hans + en。

文案以中文源文本为键：SwiftUI 字面量（`Text("…")`、`Button("…")` 等）自动查表，以 `String` 传递的文案用 `String(localized:)`，含 `%` 的格式串用 `NSLocalizedString`。英文在 `Resources/en.lproj/Localizable.strings`，插值写成格式符（文本 `%@`、`Int` `%lld`、`Int32` `%d`）；缺失条目回退为中文原文，不会出错。SwiftPM 不编译 String Catalog（`.xcstrings`），因此用 `.strings`，由 `Scripts/build.sh` 复制进 app。同一中文在不同语境需要不同译文时，用 `String(localized: "kind.service", defaultValue: "服务")` 这类独立键。`Scripts/check-strings.py`（`make check-strings`，CI 也会跑）核对源码中每条中文文案都有英文条目、且格式符与键一致；刻意不翻译的文字（如语言自身的名称）在行尾标 `// l10n: ignore`。

界面语言在偏好设置「通用」第一行选择：跟随系统（默认）/ 简体中文 / English，后两项总以自身语言书写。选择存为 Barback 自己域里的 `AppleLanguages`（`["zh-Hans"]` / `["en"]`，跟随系统即删除该键）——这正是 Foundation 启动时挑选 `.lproj` 所读的键，也是「系统设置 → 通用 → 语言与地区 → 应用程序」为单个应用写入的位置，两处因此始终一致。读取时直接读应用域（`persistentDomain(forName:)`），否则未设置时会读到全局域的系统语言列表。跟随系统时按系统首选语言顺序取第一个简体中文或英文，都没有则用开发语言中文；繁体中文不匹配简体。

语言只在下次启动时生效，不做运行时切换：SwiftUI 字面量、`String(localized:)`、菜单与系统控件自带的文字都在启动时绑定语言，热切换要么改造全部文案、要么替换 `Bundle.main` 的查表，且系统文字仍停留在旧语言，结果又是中英混杂。选择与当前界面语言不同时，该行下方提示"重新启动后生效"并给出「立即重启」：有程序在运行时先确认（"重启将停止 N 个正在运行的程序……"，同时代替退出时的一次性命令确认），随后走 §3.6 的正常退出——停止全部被管进程，开启 autostart 的服务随新实例重新拉起。退出完成后起一个独立会话的 `/bin/sh`，等旧进程退出后再 `open` 应用包：两个实例不能同时运行，否则会争用同一个数据库与 `live` 表（§3.7）；60 秒后旧进程仍在则放弃。未打包运行（`make run`）没有 `.lproj`，界面总是中文，也不提供重启按钮。

事件类型、状态名等在显示时查表，切换语言后跟着变；启动失败原因、日志轮转失败等在写入时已成文的详情保留写入时的语言。

状态栏面板的字号固定（弹出面板不随系统字号变化），但承载信息的文字不小于 10.5 pt，只有装饰图标更小；正文不用 `.quaternary`。

---

## 7. supervisor 粘贴导入

用户把一段或多段 INI 文本粘到导入窗口 → 解析 `[program:name]` 小节 → 展示映射预览表（每行：程序名 / 将导入的字段 / 无法映射的字段与原因 / 勾选框）→ 导入。

| supervisor 字段 | Barback | 备注 |
| --- | --- | --- |
| `command` | `command` | 含 `sh -c` 前缀时自动改为 `use_shell=true` + 去前缀 |
| `directory` / `environment` | `directory` / `env_json` | `environment` 支持带引号的逗号分隔解析 |
| `autostart` | `autostart` | **导入时一律强制 false**（避免与仍在跑的 supervisord 抢端口） |
| `autorestart` | `autorestart` | `true→always`、`false→never`、`unexpected→unexpected` |
| `exitcodes` / `startsecs` / `startretries` | 同名字段 | 缺省时 `startsecs` 用 supervisor 自己的默认值 1（不是 Barback 新建服务用的 5），保持同名字段同义 |
| `stopsignal` / `stopwaitsecs` / `stopasgroup` / `killasgroup` | 同名字段 | 缺省时 `stopasgroup`/`killasgroup` 用 Barback 的默认值 true（supervisor 默认 false），更适合桌面场景下可能派生子进程的命令；INI 里显式的 true/false 总是被尊重 |
| `priority` | `priority` | — |
| `stdout_logfile` / `stderr_logfile` / `redirect_stderr` | `log_path` / `log_stderr_path` / `log_merge_stderr` | `AUTO`/`NONE` 转为默认路径/丢弃 |
| `stdout_logfile_maxbytes` / `_backups` | `log_max_bytes` / `log_backups` | 支持 `10MB` 后缀解析 |
| `user` / `numprocs` / `process_name` / `serverurl` / `umask` 等 | — | 列入"无法映射"并说明原因（用户级运行 / 不支持多实例等） |

导入是非破坏性的：不读写任何 supervisor 文件。导入后提示"请先 `supervisorctl stop all` 并停用 supervisord，再在 Barback 中启动"，附可复制命令。

---

## 8. 容错、安全与工程

### 8.1 容错清单

| 风险点 | 对策 |
| --- | --- |
| UI 层崩溃连带所有被管进程 | 核心层零 UI 依赖、跑独立队列；编码规范禁用 `!` 与无检查下标；崩溃后下次启动自动接管存活进程（§3.7）并记事件以便发现 |
| PID 复用误判 | PID + 进程启动时刻双因子校验 |
| 子进程狂输出日志 | 日志不经过 Barback（§4）；轮转上限约束磁盘 |
| 子进程吃满内存 | 独立进程互不影响；v1.1 提供 RSS 阈值自动重启 |
| 崩溃风暴 | 指数退避 + 滑动窗口阈值强制 FATAL |
| 停止残留子孙进程 | SETSID + 整组信号 + KILL 兜底 |
| 磁盘写满 | 事件 + 通知 + 菜单标注，业务进程照常运行 |
| 数据库损坏 | WAL + 事务；启动 `quick_check`；每次配置变更后滚动 JSON 备份（10 份）可一键恢复 |
| 睡眠唤醒状态漂移 | 唤醒后全量双因子核对 |
| 升级 | 只换 `.app`；按 `PRAGMA user_version` 做 schema 迁移，迁移前自动备份数据库 |

### 8.2 安全

数据库与日志目录 0700、文件 0600；环境变量可标记 sensitive，在界面打码、在导出与诊断包中替换为 `***`；子进程以当前用户身份运行，不提权；不监听端口、不发遥测；仅申请通知权限与登录项；发布走 Developer ID 签名 + 公证 + Hardened Runtime。

### 8.3 代码结构

```
barback/
├── Package.swift                  # 可执行 target + 核心库 target + CSQLite 系统库 shim
├── Sources/
│   ├── CSQLite/                   # libsqlite3 的 modulemap（无第三方依赖）
│   ├── BarbackCore/               # 无 UI 依赖，可脱离 App 测试
│   │   ├── Model/                 # Program, ProgramState, RunRecord, Event, Settings
│   │   ├── StateMachine/          # (State, Event, Config) -> (State, [Action]) 纯函数
│   │   ├── Process/               # ProcessHost, ExitWatcher, ProcSampler
│   │   ├── Store/                 # SQLite 封装、schema 迁移、备份
│   │   ├── Log/                   # LogManager（fd 装配 + 轮转）
│   │   ├── Import/                # supervisor INI 解析与映射
│   │   └── Util/                  # shell 词法解析、路径展开、时间
│   └── BarbackApp/
│       ├── AppDelegate.swift      # 生命周期、退出清理、登录项、通知
│       ├── Supervisor.swift       # 编排：core 队列上的唯一状态持有者
│       ├── StatusItem/            # 双菜单构建与刷新
│       ├── Config/ Logs/ History/ Events/ Preferences/ Import/ Onboarding/
├── Tests/{CoreTests,ProcessTests,IntegrationTests}/
├── Fixtures/testchild/            # 可控行为的测试子进程
└── Scripts/{build,package,sign-notarize}.sh
```

**关键约定**：状态机写成纯函数 `(State, Event, Config) -> (State, [Action])`，副作用（spawn / kill / 计时 / 写库）以 `Action` 值返回给 `Supervisor` 执行。这让全部语义可脱离真实进程做穷举测试（验收 A2）。

### 8.4 测试

| 层 | 内容 |
| --- | --- |
| 纯函数单测 | 服务状态机矩阵（`{autorestart×3} × {码 0/非0/信号} × {startSeconds 内外}`）、一次性命令终态判定、退避计算、配置校验、shell 词法解析、supervisor INI 映射 |
| 进程集成测试 | `Fixtures/testchild` 提供 `--exit-after/--exit-code/--ignore-term/--spawn-children/--spam-stdout/--alloc`，覆盖启停、重试至 FATAL、TERM 超时升级 KILL、整组清理、超时中止、日志轮转 |
| 端到端 | 崩溃接管（反复 `kill -9` 自身，断言 PID 不变、无重复启动，A5）、退出清理（20 项混合场景后 `pgrep` 无残留，A4）、真实 INI 黄金用例（A1） |
| 故障注入 | 只读目录、磁盘满（小 sparse 卷）、损坏数据库、PID 复用模拟 |
| 性能 / Soak | RSS/CPU 采样脚本（CI 做 RSS 回归）；30 天长跑 + 随机杀进程/睡眠唤醒（A7、A10） |

### 8.5 打包与分发

`swift build -c release --arch arm64 --arch x86_64` → 组装 `Barback.app`（`LSUIElement=true`）→ 签名公证 → `.dmg`。开机自启用 `SMAppService.mainApp.register()`（出现在"系统设置 → 通用 → 登录项"，用户可自行关闭）——这是登录项注册，不是 LaunchAgent 守护进程，Barback 崩溃后不会被系统自动拉起。

---

## 9. 未决问题

| # | 问题 | 倾向 | 何时定 |
| --- | --- | --- | --- |
| Q1 | 日志轮转默认 `size`（copytruncate，可能丢极少量行）还是 `onRestart`（零丢失但可能长期不轮转） | 默认 `size`，文档标注取舍 | M5 前 |
| Q2 | 一次性命令是否需要"参数化输入"（运行前弹框填变量） | v1 不做，排入 v1.1 | — |
| Q3 | 分发方式：Developer ID 签名公证 vs 自签名 + 放行说明 | 取决于是否有开发者账号 | M5 前 |
