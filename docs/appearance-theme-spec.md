# Barback 外观与主题配色设计规范（Spec）

| 项 | 内容 |
| --- | --- |
| 文档版本 | v1.0 · 2026-12-11 |
| 状态 | Implemented（macOS 已完成全量测试与 Release 构建；Windows 已完成代码实现与静态校验，待真实 Windows 10/11 环境运行 `build.ps1` / `test.ps1` / `test-ui.ps1`） |
| 覆盖平台 | macOS 14+（Swift 6 / AppKit + SwiftUI）、Windows 10 2004+ / 11（.NET 10 / WPF Fluent） |
| 关联文档 | [macos/docs/design.md](../macos/docs/design.md)、[windows/docs/ui-redesign.md](../windows/docs/ui-redesign.md)、[windows/docs/design.md](../windows/docs/design.md) |

---

## 1. 背景与现状审计

### 1.1 当前项目是否支持跟随 OS 的 Dark / Light 模式？

| 维度 | macOS (`macos/`) | Windows (`windows/`) |
| --- | --- | --- |
| 跟随 OS 深浅色 | **被动支持**（`Info.plist` 未锁死浅色，未覆写 `NSApp.appearance`，系统自动适配） | **已实现**（`App.xaml` 设 `ThemeMode="System"`，`WorkbenchTheme.cs` 监听系统主题变更与注册表 `AppsUseLightTheme`） |
| 偏好设置手动切换（跟随系统 / Light / Dark） | **不支持**（`PreferencesWindowView.swift` 仅有语言、登录项、面板密度、日志字号、通知、维护） | **已实现基础版**（`MainWindow.cs` 设置页提供 `ComboBox`，持久化至 SQLite `settings["theme"]`） |
| 语义色彩系统与双模式校色 | **缺失**：颜色分散在 `StatusStyle.swift`、`FormFieldSupport.swift`、`EventsWindowView.swift` 与各视图内，大量混用固定透明度的 `Color.primary.opacity(...)` 与 `color.opacity(...)` | **初级实现，存在多处瑕疵**：`WorkbenchTheme.cs` 硬编码 16 组画刷，缺少交互/日志/执行中/软边框语义令牌 |
| 暗色表面层级与对比度 | 卡片描边 `Color.primary.opacity(0.06)` 与透明徽标在深色下发虚或边界模糊；日志区无专用阅读底色 | **暗色层级反转**：`DetailBrush (#23242A)` 比 `SurfaceBrush (#28292F)` 更暗，而列表行 hover 复用 `DetailBrush`，导致暗色下 hover **反向变暗沉下去** |
| 系统壳集成（菜单栏 / 标题栏 / 托盘） | `StatusItemController.swift` 带彩色角标时用 `NSColor.labelColor` 手绘酒杯——**一旦手动覆写 `NSApp.appearance`，若未隔离菜单栏外观，会导致浅色菜单栏上画出白酒杯或深色菜单栏上画出黑酒杯** | 1. WinForms `TrayAdapter.trayMenu`（托盘右键菜单）**不随主题变暗**，暗色下始终白底黑字；<br>2. 手动切暗色/浅色时，原生非客户区标题栏与二级窗口未显式同步 DWM `DWMWA_USE_IMMERSIVE_DARK_MODE` |
| 状态语义跨端一致性 | 服务运行中=绿（低强调）、一次性命令执行中=蓝、过渡/退避=橙、失败=红 | 缺少「执行中=蓝」语义，`UiSupport.cs` 将 `Running` 与 `Succeeded` 统一映射为绿色 |
| 无障碍 / 高对比度 | 未对 `Increase Contrast` / `Reduce Transparency` 做针对性边框与对比度增强 | 高对比度模式存在**选中态前景与背景冲突漏洞**：`SelectedBrush` 映射 `HighlightColor`，但 `ProgramItem` 与 `NavButton` 选中时未将前景切换为 `HighlightTextColor` |

### 1.2 本次设计目标

1. **双端完整支持「跟随系统 / 浅色 / 深色」三态配置**，默认「跟随系统」，切换后**实时生效、零重启**，覆盖所有窗口、弹窗、菜单、日志查看器与系统面板。
2. **建立统一的跨平台语义色彩系统（Barback Palette v2）**：以专业开发工具的克制美学为基准，全量校色并通过 WCAG 2.1 AA（核心文本/状态 ≥ 4.5:1）数学验证。
3. **同源语义、原生表达**：macOS 保留原生材质（Vibrancy）、系统强调色与菜单栏隔离；Windows 遵循 Fluent 2 层级规范、DWM 暗色标题栏与完整高对比度契约。
4. **优雅的偏好设置体验**：借鉴顶级原生应用，在双端设置页提供直观的三态外观选择器，保持与现有信息架构一致。

---

## 2. 设计哲学与优秀应用借鉴

Barback 是一个高频“扫视状态（Glance）”与低频“排障看日志（Deep Inspect）”并存的本地开发者进程监管工具。视觉设计服从以下四条原则：

### 2.1 色彩预算原则（Color Budget）
- **借鉴对象**：Linear、Raycast、OrbStack、Apple Console / Activity Monitor、Things 3。
- **核心做法**：界面 **90% 以上面积保持冷静的中性灰阶**。绿色“运行中”在列表正文中保持低强调（沿用 macOS `StatusStyle.isQuiet` 理念），只在小图标与细状态条上保留克制色点；把高饱和注意力预算完整留给**需要用户介入的状态**（`FATAL` / 失败 / 重试退避 / 配置待重启 / 执行中）。

### 2.2 中性表面阶梯（Neutral Elevation, 拒绝死黑与刺眼纯白）
- **借鉴对象**：macOS Sequoia 原生设置 / Xcode、Linear Dark、Windows 11 Fluent 2、VS Code Dark Modern / Light Modern。
- **Light 模式（Cool Porcelain & Paper）**：
  - 采用带极微弱冷调（Hue ~220°，饱和度 8%–14%）的瓷白与浅灰，比暖黄灰更契合开发工具的清爽精确感，同时比纯机械中性灰更有呼吸感。
  - 层级由背景向主内容提亮：`Shell (#F3F4F6)` → `Detail (#F8F9FB)` → `Surface (#FFFFFF)`；日志画布采用极轻柔的防眩光浅灰白 `#FAFBFD`，长时间阅读不刺眼。
- **Dark 模式（Graphite Obsidian，绝不使用 `#000000`）**：
  - 纯黑背景配高白文字易引发散光晕影（Halation），导致盯日志视觉疲劳。选用深石墨灰 `#18191D` 起步，并严格遵循 **Elevation = Lighter（层级越高越亮）**：
    - 日志沉静槽位 `LogCanvas (#16181D)`（略沉于工作区，形成代码/终端焦点槽）
    - 窗口外框/侧栏 `Shell (#18191D)`
    - 主列表内容面 `Surface (#1F2127)`
    - 详情/卡片面 `Detail (#252830)`
    - 悬停/浮层交互面 `Hover / Elevated (#2B2E37)`
  - 暗色卡片与容器必须配以**清晰克制的 1px 低透明亮边**（而非和浅色共用的极低 alpha），确保层次清晰可辨。

### 2.3 明暗双轨独立校色的状态色
- 同一状态色绝不简单复用同一个 RGB 值：
  - **Light 态**：压低明度、稳重收敛，彻底规避“白底亮橙字/亮绿字看不清”的通病（如深翡翠绿 `#157347`、沉稳焦糖琥珀 `#9A5B04`、深绯红 `#C22E2A`、钴蓝 `#0B66C3`）。
  - **Dark 态**：提亮明度、适度收饱和，形成通透不刺眼的发光指示感（如薄荷翡翠 `#4ADE97`、暖琥珀 `#F5BA54`、珊瑚玫瑰 `#FF7B78`、天钴蓝 `#60B5FF`）。
  - **文字色与实心按钮填充色解耦**：暗色下危险文字用亮珊瑚红 `#FF7B78`，但**实心危险按钮**（如“删除 / 强制终止”）使用沉稳饱和红 `#C43632` + 纯白字 `#FFFFFF`（对比度 5.36:1），避免粉白按钮配深色字导致视觉发飘。

### 2.4 状态绝不单靠颜色传达
- 沿用双端既定无障碍契约：每个状态同时携带 **形状（图标）+ 文案 + 语义色**，在色觉障碍与高对比度模式下依然 100% 可区分。

---

## 3. 跨平台语义色彩系统（Barback Palette v2）

### 3.1 完整语义令牌表

#### A. 表面与层级（Surfaces）

| 语义令牌 | 用途说明 | Light | Dark | 高对比度策略 |
| --- | --- | --- | --- | --- |
| `canvas.shell` | 窗口底座、左侧导航栏、工具栏底 | `#F3F4F6` | `#18191D` | macOS: `.windowBackgroundColor`<br>Win: `SystemColors.WindowColor` |
| `canvas.surface` | 主内容面、程序列表、对话框与表单背景 | `#FFFFFF` | `#1F2127` | macOS: `.controlBackgroundColor`<br>Win: `SystemColors.WindowColor` |
| `canvas.detail` | 次级详情栏、配置分组卡片、内嵌信息区 | `#F8F9FB` | `#252830` | macOS: `.underPageBackgroundColor` + 1px 实线框<br>Win: `SystemColors.WindowColor` + 1px 实线框 |
| `canvas.elevated` | 浮层卡片、展开抽屉内嵌按钮、Popover 容器 | `#FFFFFF` | `#2B2E37` | 同上，强制 1px `border.strong` |
| `canvas.log` | 日志查看器与运行输出画布（阅读优化） | `#FAFBFD` | `#16181D` | macOS: `.textBackgroundColor`<br>Win: `SystemColors.WindowColor` |

> **macOS 材质约定**：`StatusPanelView` 的 Popover 壳体与头部/底部栏、`ConfigSidebarView` 侧栏默认尊重 macOS 原生材质（`.bar` / `.sidebar` / `NSVisualEffectView`）；当系统开启「降低透明度（Reduce Transparency）」时，自动回退至上表对应不透明色值。

#### B. 交互态与控件填充（Interactive Fills）

| 语义令牌 | 用途说明 | Light | Dark |
| --- | --- | --- | --- |
| `fill.hover` | 列表行 / 图标按钮 / 次级按钮悬停背景 | `#EEF1F6`（或 `primary @ 5%`） | `#2B2E37`（或 `white @ 7%`） |
| `fill.pressed` | 按钮与行按下反馈 | `#E4E8F0`（或 `primary @ 9%`） | `#343844`（或 `white @ 11%`） |
| `fill.selected` | 列表选中行、导航当前项背景 | `#E8F2FC`（macOS 跟随系统强调色 `12%`） | `#21364D`（macOS 跟随系统强调色 `20%`） |
| `fill.input` | 搜索框与文本输入框背景 | `#F1F3F7`（焦点态 `#FFFFFF`） | `#15171C`（焦点态 `#1B1E25`） |
| `fill.subtleTag` | 静默状态徽标（运行中/上次成功）、MetaTag | `#ECEFF4`（`primary @ 6%`） | `#2D313C`（`white @ 8%`） |

#### C. 边框与分隔线（Borders & Separators）

| 语义令牌 | 用途说明 | Light | Dark | 高对比度策略 |
| --- | --- | --- | --- | --- |
| `border.hairline` | 区域分隔线、表格水平线 | `#E5E8EE` | `#2E313B` | `border.strong` / `WindowTextColor` |
| `border.subtle` | 卡片描边、输入框常态边、弱按钮边框 | `#D9DEE7` | `#383C48` | macOS `.separatorColor` (HC)<br>Win `SystemColors.WindowTextColor` |
| `border.strong` | 悬停边框、禁用态外框、高对比度兜底边 | `#C3CAD6` | `#4D5363` | `SystemColors.WindowTextColor` |
| `border.focus` | 键盘焦点环、搜索框/选中行高亮描边 | `accent.primary`（macOS `.controlAccentColor`） | `accent.primary`（macOS `.controlAccentColor`） | `SystemColors.HighlightColor` |

#### D. 文本层级（Typography Ink）

| 语义令牌 | 用途说明 | Light | Dark | 高对比度策略 |
| --- | --- | --- | --- | --- |
| `text.primary` | 标题、程序名称、日志正文、主控件文案 | `#1C1F24` | `#ECEEF2` | `labelColor` / `WindowTextColor` |
| `text.secondary` | 详情指标、次级说明、表单提示、非活动名称 | `#575E6B` | `#A4ABB8` | `labelColor` / `WindowTextColor` |
| `text.tertiary` | 辅助标签（分组计数、事实键名、底栏指标） | `#69707E` | `#868E9E` | `secondaryLabelColor` / `WindowTextColor` |
| `text.disabled` | 禁用控件文字 | `#9CA3B0` | `#5C6373` | `disabledControlTextColor` / `GrayTextColor` |
| `text.onSelected` | 选中项内的文本颜色 | 同 `text.primary` | 同 `text.primary` | **强制 `HighlightTextColor`** |

#### E. 强调色（Brand / Accent）

| 语义令牌 | 用途说明 | Light | Dark | 平台适配说明 |
| --- | --- | --- | --- | --- |
| `accent.primary` | 主确认按钮、选中指示条、焦点与链接 | `#0B66C3` | `#5EB0FF` | **macOS**：默认使用系统 `Color.accentColor`（`NSColor.controlAccentColor`），尊重用户在系统设置中选择的强调色；<br>**Windows**：使用本规范钴蓝（高对比下回退 `SystemColors.HighlightColor`） |
| `accent.hover` | 主按钮悬停 | `#0954A5` | `#78BEFF` | 同上 |
| `accent.soft` | 信息提示条、空状态图标底圆 | `#EFF6FF` | `#1B2A3D` | macOS：`accentColor @ 10%` (Light) / `@ 18%` (Dark) |
| `accent.onFill` | 实心主按钮文字色 | `#FFFFFF` | `#0E1722` | 高对比下 `SystemColors.HighlightTextColor` |

#### F. 状态语义色（Status Semantics — 双端统一）

| 状态角色 | 覆盖状态 | 令牌子项 | Light | Dark |
| --- | --- | --- | --- | --- |
| **Running**（健康运行） | 服务 `RUNNING`、一次性命令 `SUCCEEDED` | `fg` / `icon`<br>`softBg`<br>`softBorder`<br>`accentBar` | `#157347`<br>`#ECFDF3`<br>`#B7E8CE`<br>`#1E8E5A` | `#4ADE97`<br>`#183026`<br>`#26533E`<br>`#34C982` |
| **Executing**（瞬态执行） | 一次性命令 `RUNNING`（**Windows 补齐**） | `fg` / `icon`<br>`softBg`<br>`softBorder` | `#0B66C3`<br>`#EFF6FF`<br>`#BFDBFE` | `#60B5FF`<br>`#1B2A3D`<br>`#29466B` |
| **Transitioning**（过渡/告警） | `STARTING`、`BACKOFF`、`STOPPING`、`Cleaning`、配置待重启、`TIMEOUT`、`warn` 事件 | `fg` / `icon`<br>`softBg`<br>`softBorder`<br>`accentBar` | `#9A5B04`<br>`#FEF7E6`<br>`#F5D693`<br>`#D9820B` | `#F5BA54`<br>`#33291A`<br>`#5E4826`<br>`#E5A43B` |
| **Failure**（失败/危险） | `FATAL`、`FAILED`、`CleanupFailed`、表单校验错误、`error` 事件、危险按钮 | `fg` / `icon`<br>`softBg`<br>`softBorder`<br>`solidFill`<br>`solidHover`<br>`onSolid` | `#C22E2A`<br>`#FDF2F2`<br>`#F3C2C0`<br>`#C22E2A`<br>`#A62420`<br>`#FFFFFF` | `#FF7B78`<br>`#382124`<br>`#66363B`<br>`#C43632`<br>`#D2413D`<br>`#FFFFFF` |
| **Neutral**（静止/停用） | `STOPPED`、`EXITED`、`IDLE`、`CANCELLED`、`UNKNOWN`、已停用 | `fg` / `icon`<br>`softBg`<br>`softBorder` | `#69707E`<br>`#ECEFF4`<br>`#D9DEE7` | `#8E96A6`<br>`#2A2E38`<br>`#3B404E` |

### 3.2 WCAG 2.1 对比度数学验证表

下表为所有关键前景/背景组合的实测相对亮度对比度（WCAG AA 常规正文标准 ≥ 4.5:1，大文本/图标 ≥ 3.0:1）：

| 组合 | Light 对比度 | Dark 对比度 | 评级 |
| --- | :---: | :---: | :---: |
| `text.primary` on `canvas.surface` | **16.52 : 1** | **13.85 : 1** | AAA |
| `text.primary` on `canvas.log` | **15.96 : 1** | **15.29 : 1** | AAA |
| `text.secondary` on `canvas.surface` | **6.52 : 1** | **6.97 : 1** | AA+ |
| `text.secondary` on `canvas.detail` | **6.19 : 1** | **6.38 : 1** | AA+ |
| `text.secondary` on `fill.selected` | **5.76 : 1** | **5.35 : 1** | AA |
| `text.tertiary` on `canvas.surface` | **4.98 : 1** | **4.89 : 1** | AA |
| `running.fg` on `canvas.surface` / `running.softBg` | **5.87 / 5.57 : 1** | **9.34 / 8.18 : 1** | AA+ / AAA |
| `executing.fg` on `canvas.surface` / `executing.softBg` | **5.67 / 5.21 : 1** | **7.32 / 6.61 : 1** | AA+ / AAA |
| `transitioning.fg` on `canvas.surface` / `transitioning.softBg` | **5.42 / 5.08 : 1** | **9.22 / 8.17 : 1** | AA+ / AAA |
| `failure.fg` on `canvas.surface` / `failure.softBg` | **5.65 / 5.15 : 1** | **6.40 / 5.92 : 1** | AA+ |
| `accent.onFill` on `accent.primary` / `accent.hover` | **5.67 / 7.44 : 1** | **7.84 / 9.11 : 1** | AA+ / AAA |
| `failure.onSolid` on `failure.solidFill` / `failure.solidHover` | **5.65 / 7.25 : 1** | **5.36 / 4.60 : 1** | AA |

---

## 4. 偏好设置交互规范

### 4.1 通用行为契约（双端一致）
- **三态枚举**：
  1. `跟随系统`（System / Auto）—— **默认值**
  2. `浅色`（Light）
  3. `深色`（Dark）
- **即时生效**：选择任意外观后，**无需重启应用**，在当前渲染帧内即时切换所有已打开窗口、弹窗、托盘面板、日志查看器与菜单的外观。绝不展示类似语言设置那样的“重启后生效”横幅。
- **状态保持**：切换主题不得导致日志窗口丢失滚动位置/筛选词/选中文本，不得清空配置窗口未保存草稿，不得中断任何正在运行的被管进程或定时任务。
- **持久化隔离**：外观仅属于本地用户 UI 偏好，不写入程序配置备份，不影响任何被管进程行为。

### 4.2 macOS 偏好设置交互设计

在 `PreferencesWindowView` 的「通用（General）」分组顶部新增「外观（Appearance）」设置项（紧挨「语言」上方或下方，推荐置于「通用」首行，因为外观是最直观的视觉反馈项）：

```text
┌─ 通用 ─────────────────────────────────────────────────────┐
│ 外观                                                        │
│   ┌──────────────┐   ┌──────────────┐   ┌──────────────┐  │
│   │  ◐ 窗口缩略  │   │  ☀ 窗口缩略  │   │  ☾ 窗口缩略  │  │
│   │  (左浅右深)  │   │   (瓷白浅色) │   │  (石墨深色)  │  │
│   └──────────────┘   └──────────────┘   └──────────────┘  │
│       跟随系统             浅色               深色          │
│                                                            │
│ 语言                                     [ 跟随系统  ▾ ]   │
│ 开机自动启动 Barback                              [ ○─ ]   │
│ 面板密度                                 [ 正常 | 紧凑 ]   │
│ 日志字号                                  [ 11 pt  - + ]   │
└────────────────────────────────────────────────────────────┘
```

**控件设计细节（参考 macOS 系统设置 / Things 3 / Raycast）**：
- 每个选项由一块 `76 × 50 pt` 圆角（`8 pt`）迷你窗口缩略图 + 下方 `11 pt` 标签组成，纯 SwiftUI 矢量绘制（零位图资源，任意 Retina DPI 清晰锐利）：
  - **浅色缩略图**：浅灰顶栏 + 三色红黄绿小圆点 + 纯白主区 + 2 条浅灰列表条 + 右侧柔和绿点；
  - **深色缩略图**：石墨顶栏 + 三色圆点 + 深灰主区 + 2 条中灰列表条 + 右侧薄荷绿点；
  - **跟随系统缩略图**：左侧 50% 浅色缩略图与右侧 50% 深色缩略图沿中轴拼合（带 1px 中线），直观表达自动切换。
- **选中态**：外框 `2 pt` 实线 `Color.accentColor`（间距 `2 pt` 镂空呼吸圈），标签文字加粗并转为 `.primary`；未选中态为 `1 pt` `border.subtle`，标签为 `.secondary`。
- **无障碍与键盘**：整体作为单选组（`accessibilityElement` + `.isSelected` trait），支持 `Tab` 聚焦与 `← / →` 方向键切换。
- **窗口高度微调**：`WindowController.showPreferencesWindow()` 默认高度由 `520` 适当增至 `580`（最小高度 `480`），确保一屏完整显示且无需滚动。

### 4.3 Windows 设置页交互设计

在 `MainWindow.cs` 的 `SettingsPage`（「常规与外观」）中，将当前的主题 `ComboBox` 升级为与 macOS 视觉语言呼应的**三态单选卡片组（RadioButton 自定义模板）**：
- 保持横向排列（窄窗下自动 `WrapPanel` 折行），每张卡片约 `108 × 76 DIP`，顶部为轻量 Fluent 迷你窗口预览（含左侧导航条 + 右侧主面 + 顶部标题条，System 为对半切分），底部为单选文字 `跟随系统` / `浅色` / `深色`。
- 选中卡片使用 `2 DIP` `AccentBrush` 描边 + `SelectedBrush` 微底，保持完整键盘 `Tab` / 方向键、可见焦点环与 UI Automation `RadioButton` 语义（Narrator 播报为“外观，单选按钮，跟随系统，已选中”）。
- 选中「跟随系统」时，下方小字副标题显示当前系统解析结果（例如：`当前系统为深色模式` / `Currently Dark (from Windows)`），高对比度开启时显示提示：`已启用 Windows 高对比度主题，当前使用系统高对比配色`。

---

## 5. macOS 端详细工程规格

> 架构红线（`AGENTS.md`）：`BarbackCore` **绝不** `import AppKit` 或 `SwiftUI`。全部外观与主题代码严格留在 `macos/Sources/BarbackApp/` 内。

### 5.1 新增与修改模块结构

```text
macos/Sources/BarbackApp/
├── Preferences/
│   ├── Preferences.swift             # 新增 Key.appearance 与默认值注册
│   ├── AppAppearance.swift           # [新增] 外观枚举（system/light/dark）与 NSAppearance 映射
│   ├── AppearanceManager.swift       # [新增] @MainActor 单例/控制器：驱动 NSApp.appearance 与监听
│   ├── ThemePalette.swift            # [新增] 语义色令牌（基于 NSColor dynamicProvider）
│   └── PreferencesWindowView.swift   # 新增三态迷你预览外观选择器
├── AppDelegate.swift                 # 启动早期应用外观（在显示任何 NSAlert / Onboarding 前）
├── StatusItem/
│   ├── StatusItemController.swift    # [关键] 隔离菜单栏按钮外观与 Popover 外观
│   └── Panel/
│       ├── StatusStyle.swift         # 迁移至 ThemePalette 语义色
│       ├── StatusPanelView.swift     # 替换硬编码 opacity 为语义令牌
│       ├── ProgramRowView.swift      # 替换行背景/描边/提示条为语义令牌
│       └── PanelControls.swift       # 替换 Pill/Chip/Badge/DrawerButton 为语义令牌
├── Logs/
│   └── LogViewerView.swift           # 日志画布语义色 + 外观实时切换重绘保证
├── Config/
│   ├── ConfigSidebarView.swift       # 搜索框底色迁移至 ThemePalette
│   ├── FormFieldSupport.swift        # 卡片背景/描边/校验色迁移至 ThemePalette
│   ├── ProgramFormView.swift         # 重启提示条/状态胶囊迁移至 ThemePalette
│   └── ProgramFormSections.swift     # 环境变量编辑器背景与边框迁移
├── Events/EventsWindowView.swift     # warn/error 级别色迁移至 ThemePalette
├── History/HistoryWindowView.swift   # 依赖 StatusStyle + RunOutputSheet 日志画布同步
└── WindowController.swift            # 偏好设置窗口默认高度调整
```

### 5.2 持久化与生效机制

1. **持久化键值**：
   - `Preferences.Key.appearance = "barback.appearance"`
   - 合法值：`"system"`（默认）、`"light"`、`"dark"`；读到未知值安全回退 `.system`。
   - 在 `Preferences.registerDefaults()` 中注册 `Key.appearance: AppAppearance.system.rawValue`。
2. **`AppAppearance` 与 `AppearanceManager`**：
   - `AppAppearance.nsAppearance`:
     - `.system` → `nil`（交由 AppKit 自动跟随系统外观）
     - `.light` → `NSAppearance(named: .aqua)`
     - `.dark` → `NSAppearance(named: .darkAqua)`
   - **高对比度兼容细节**：当系统开启「提高对比度（Increase Contrast）」且用户选择 `.light` 或 `.dark` 时，AppKit 会为 `.aqua` / `.darkAqua` 配合系统无障碍标志解析，但在 `NSColor(name:dynamicProvider:)` 中**同时显式检查** `appearance.bestMatch(from: [.accessibilityHighContrastDarkAqua, .accessibilityHighContrastAqua, .darkAqua, .aqua])` 以及 `NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast`，确保强制模式下也尊重用户的「提高对比度」系统开关。
   - **启动时机**：在 `AppDelegate.applicationDidFinishLaunching` 中紧随 `Preferences.registerDefaults()` 之后、**数据库报错 `NSAlert` 和 `showOnboarding()` 之前**调用 `AppearanceManager.shared.applyStored()`，确保连首屏引导和错误弹窗都遵循用户的外观设定。
   - **动态监听**：
     - 监听 `NSWorkspace.accessibilityDisplayOptionsDidChangeNotification`（提高对比度、降低透明度变更），刷新发布状态与状态栏图标。
     - 通过 KVO 监听 `NSApp.observe(\.effectiveAppearance)`（零轮询），同步刷新需要重绘的 AppKit 组件（例如 `LogTextView` 与菜单栏图标）。

### 5.3 基于 `NSColor(name:dynamicProvider:)` 的零依赖令牌层

`macos/Package.swift` 是纯 SwiftPM 工程，不依赖 `.xcassets` 编译链路。通过 `NSColor(name: nil) { appearance in ... }` 构造的动态 `NSColor` 同时具备：
- 完美桥接 SwiftUI（`Color(nsColor: ...)`），外观切换时 SwiftUI 视图与 AppKit 视图自动重绘；
- 自动适配 `.aqua` / `.darkAqua` / 高对比度变体；
- 在 `swift test` 无 `.app` Bundle 环境下可直接创建 `NSAppearance(named: .aqua)` / `NSAppearance(named: .darkAqua)` 并用 `appearance.performAsCurrentDrawingAppearance { ... }` 做精确的色值与对比度单元测试！

示例设计接口（`ThemePalette.swift`）：

```swift
enum ThemePalette {
    static func dynamic(
        light: NSColor,
        dark: NSColor,
        highContrastLight: NSColor? = nil,
        highContrastDark: NSColor? = nil
    ) -> NSColor {
        NSColor(name: nil) { appearance in
            let match = appearance.bestMatch(from: [
                .accessibilityHighContrastDarkAqua,
                .accessibilityHighContrastAqua,
                .darkAqua,
                .aqua
            ])
            let isDark = match == .darkAqua || match == .accessibilityHighContrastDarkAqua
            let isHC = match == .accessibilityHighContrastDarkAqua
                || match == .accessibilityHighContrastAqua
                || NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
            if isDark { return (isHC ? highContrastDark : nil) ?? dark }
            return (isHC ? highContrastLight : nil) ?? light
        }
    }
    // SwiftUI 包装属性：surface, detail, logBackground, hoverFill, hairlineBorder, runningFg, runningSoftBg, ...
}
```

### 5.4 关键技术难点与防护策略（macOS）

#### 难点 1：菜单栏状态图标 (`StatusItemController`) 的外观隔离【高风险】
- **问题根因**：设置 `NSApp.appearance = NSAppearance(named: .darkAqua)` 后，AppKit 会把该外观继承到应用内的所有视图，包括 `NSStatusBarButton`。然而 macOS 顶部系统菜单栏的明暗取决于桌面壁纸与系统外观，并不跟随 Barback 的应用设置。在 `StatusItemController.swift` 中，当存在 `.failure` 或 `.busy` 彩色角标时，图标不是 template（`image.isTemplate = false`），而是用 `NSColor.labelColor` 手工绘制酒杯——如果继承了强制的 `NSApp.appearance`，浅色菜单栏配深色 App 时酒杯会变成白色隐形，深色菜单栏配浅色 App 时酒杯会变成黑色隐形！
- **标准解决方案**：
  1. **分离菜单栏按钮外观与 Popover 外观**：
     - 保持 `statusItem.button` 始终跟随**系统菜单栏自身的真实外观**，而非 Barback 的强制外观。具体实现：
       - 对于无彩色角标（`badge == nil` 或 `badge == .stopped`），保持 `image.isTemplate = true`，由系统菜单栏渲染器自动反色（天然不受 `NSApp.appearance` 干扰）。
       - 对于带彩色角标（`.failure` / `.busy`），在 `makeIcon` 的 `drawingHandler` 中，**不依赖当前可能被 `NSApp.appearance` 覆写的 `NSColor.labelColor`**，而是显式解析按钮所属 `NSStatusBarWindow` 的系统菜单栏外观（或检查 `statusItem.button?.window?.effectiveAppearance` 在未覆写时的明暗，且将 `statusItem.button?.appearance` 显式设为系统菜单栏的有效外观，或者通过监听 `AppleInterfaceStyle` / `button.effectiveAppearance` 驱动）；更稳妥的做法是：
         - **方案 A（推荐）**：不在 `NSStatusBarButton` 上应用 App 覆写，而是给 `statusItem.button` 绑定一个仅响应系统菜单栏外观的 `NSAppearance`（或把图标绘制拆分为两层：将酒杯保留为独立 `isTemplate = true` 的前景层，彩色角标作为 overlay 子 `NSImageView` 或使用 `NSImage.SymbolConfiguration` 组合，使酒杯本身 100% 交给 macOS 菜单栏原生 template 着色！）。
         - **方案 A 的子视图分层优势**：`statusItem.button` 的 `image` 始终是 `isTemplate = true` 的酒杯（永不出错，自动适配浅/深壁纸、全屏黑条、活跃/非活跃屏幕高亮态！），而右下角 `6 × 6 pt` 的失败红三角 / 执行中蓝点作为独立非交互 `NSView` 徽标叠加在按钮上，带微弱对比度描边。这样**彻底根除**菜单栏图标因 `NSApp.appearance` 覆写导致不可见的可能性！
  2. **Popover 与右键菜单显式继承应用外观**：
     - `popover.appearance = AppearanceManager.shared.currentNSAppearance`（当 `.system` 时为 `nil`，让 Popover 随系统）。
     - 若用户在 Popover 打开期间（虽然通常点击偏好设置会使 transient Popover 自动关闭）或右键菜单弹出时，均自动获取最新 `NSApp.appearance`。
     - 同步给所有标准窗口（`Config`、`Log`、`History`、`Events`、`Preferences`、`Import`、`Onboarding`、`TerminationProgress`、`NSAlert`、`NSSavePanel`、`About`）——因统一通过 `NSApp.appearance` 生效，所有原生窗口与系统弹窗自动保持一致。

#### 难点 2：`LogTextView` (`NSTextView`) 的实时外观切换与视觉升级
- **现状问题**：`LogViewerView.swift` 使用 `NSTextView`，默认纯白背景且 `storage` 在写入时固化了属性。虽然 `NSColor.textColor` 是动态颜色，但需要确保外观切换时画布底色、文字颜色、选区高亮和内嵌 Find Bar 同步更新且无闪烁。
- **改进方案**：
  1. `textView.drawsBackground = true`、`textView.backgroundColor = ThemePalette.nsLogBackground`（Light `#FAFBFD` / Dark `#16181D`），`scrollView.drawsBackground = true`、`scrollView.backgroundColor = ThemePalette.nsLogBackground`。
  2. `textView.textContainerInset = NSSize(width: 8, height: 8)`，给日志四周留出呼吸边距，避免紧贴边框。
  3. 文本属性使用动态 `ThemePalette.nsLogText`（而非静态转换后的 sRGB），确保 `NSTextStorage` 中已存在的上万行日志在切换深浅色时**零重建、零滚动跳动、即时重绘**。
  4. `RunOutputSheet`（历史执行输出弹窗）复用同一个 `LogTextView`，自动获得一致的日志画布体验。

#### 难点 3：`StatusStyle` 与 `PanelControls` 的明暗分轨透明度
- 将 `PanelControls.swift`、`ProgramRowView.swift`、`StatusPanelView.swift` 中散落的 `.opacity(0.045 / 0.06 / 0.08 / 0.1 / 0.13 / 0.14 / 0.22 / 0.26)` 收拢至 `ThemePalette` 语义令牌：
  - `StateBadge` / `SummaryChip` / `alertStrip` / `noticeStrip` 在 Light 下使用高明度柔和色底 + 清晰的 `softBorder`（尤其「提高对比度」下显示 `1 pt` 描边）；在 Dark 下使用独立调校的深色透底（如 `#382124` / `#33291A` / `#1B2A3D`）+ `softBorder`，保证胶囊和提示条在暗色面板上边界锐利、层次清晰。
  - `PillButton` 的悬停/常驻边框在 Dark 下使用可见的高光边框，不再隐没在深灰行里。
  - `ConfigSection` 卡片在 Dark 下使用 `ThemePalette.detail` + `ThemePalette.subtleBorder`（`#383C48`），彻底替代在暗色下几乎看不见的 `Color.primary.opacity(0.06)`。

### 5.5 macOS 本地化新增键值

同步更新 Swift 源文案与 `macos/Resources/en.lproj/Localizable.strings`（实施后必须运行 `make check-strings` 校验）：

| 中文键（Swift 源） | 英文译文（`en.lproj/Localizable.strings`） |
| --- | --- |
| `"外观"` | `"Appearance"` |
| `"浅色"` | `"Light"` |
| `"深色"` | `"Dark"` |
| `"跟随系统"` | *（已存在，复用）* |

---

## 6. Windows 端详细工程规格

> 架构红线（`AGENTS.md`）：保持 `TreatWarningsAsErrors=true`、0 警告 0 错误、不引入未锁定 NuGet 包、标准用户权限运行、不破坏虚拟化与 DPI 缩放。

### 6.1 主题令牌体系升级（`WorkbenchTheme.cs` & `Resources/Workbench.xaml`）

保留现有 16 个资源键的向后兼容，修正暗色层级反转并扩展至完整的语义画刷集合：

| Resource Key | 角色说明 | Light | Dark | High Contrast |
| --- | --- | --- | --- | --- |
| `ShellBrush` | 窗口底 / 左侧导航 | `#F3F4F6` | `#18191D` | `WindowColor` |
| `SurfaceBrush` | 主内容面 / 列表底 | `#FFFFFF` | `#1F2127` | `WindowColor` |
| `DetailBrush` | 详情栏 / 卡片底（**修复暗色层级**） | `#F8F9FB` | `#252830` | `WindowColor` |
| `ElevatedBrush` | **[新增]** 浮层与嵌套表面 | `#FFFFFF` | `#2B2E37` | `WindowColor` |
| `HoverBrush` | **[新增]** 列表行 / 导航按钮悬停态（**修复暗色 hover 变暗**） | `#EEF1F6` | `#2B2E37` | `HighlightColor`（仅边框）或 `WindowColor` |
| `LogSurfaceBrush` | **[新增]** 日志输出区专用画布 | `#FAFBFD` | `#16181D` | `WindowColor` |
| `PrimaryTextBrush` | 主文本 | `#1C1F24` | `#ECEEF2` | `WindowTextColor` |
| `SecondaryTextBrush` | 次级说明文本 | `#575E6B` | `#A4ABB8` | `WindowTextColor` |
| `TertiaryTextBrush` | **[新增]** 三级弱标签 / 分隔符 | `#69707E` | `#868E9E` | `WindowTextColor` |
| `LineBrush` | 分隔线与基础边框 | `#E5E8EE` | `#2E313B` | `WindowTextColor` |
| `SubtleBorderBrush` | **[新增]** 卡片/输入框/控件边框 | `#D9DEE7` | `#383C48` | `WindowTextColor` |
| `AccentBrush` | 主强调色 | `#0B66C3` | `#5EB0FF` | `HighlightColor` |
| `AccentHoverBrush` | 主按钮悬停 | `#0954A5` | `#78BEFF` | `HighlightColor` |
| `AccentForegroundBrush` | 实心强调按钮文字 | `#FFFFFF` | `#0E1722` | `HighlightTextColor` |
| `SelectedBrush` | 列表/导航选中背景 | `#E8F2FC` | `#21364D` | `HighlightColor` |
| `SelectedForegroundBrush` | **[新增]** 选中态前景（**修复 HC 冲突**） | `#1C1F24` | `#ECEEF2` | `HighlightTextColor` |
| `SelectedSecondaryBrush` | **[新增]** 选中态次级文字 | `#575E6B` | `#C5CCD9` | `HighlightTextColor` |
| `SuccessBrush` | 运行中 / 成功 | `#157347` | `#4ADE97` | `WindowTextColor` |
| `SuccessSoftBrush` | **[新增]** 成功柔和容器底 | `#ECFDF3` | `#183026` | `WindowColor` |
| `ExecutingBrush` | **[新增]** 一次性命令执行中（**与 macOS 对齐**） | `#0B66C3` | `#60B5FF` | `HighlightColor` |
| `WarningBrush` | 过渡态 / 重试 / 待重启文字 | `#9A5B04` | `#F5BA54` | `WindowTextColor` |
| `NoticeBrush` | 警告提示条背景 | `#FEF7E6` | `#33291A` | `WindowColor` |
| `WarningBorderBrush` | **[新增]** 警告提示条边框 | `#F5D693` | `#5E4826` | `WindowTextColor` |
| `DangerBrush` | 失败 / 异常文字与图标 | `#C22E2A` | `#FF7B78` | `HotTrackColor` |
| `DangerHoverBrush` | 危险文本链接/按钮悬停（保留兼容） | `#A62420` | `#FF9693` | `HotTrackColor` |
| `DangerFillBrush` | **[新增]** 实心危险按钮背景（**修复暗色对比度**） | `#C22E2A` | `#C43632` | `HotTrackColor` |
| `DangerFillHoverBrush` | **[新增]** 实心危险按钮悬停 | `#A62420` | `#D2413D` | `HotTrackColor` |
| `DangerForegroundBrush` | **[新增]** 实心危险按钮文字 | `#FFFFFF` | `#FFFFFF` | `HighlightTextColor` |
| `ErrorSurfaceBrush` | 错误提示条背景 | `#FDF2F2` | `#382124` | `WindowColor` |
| `DangerBorderBrush` | **[新增]** 错误提示条边框 | `#F3C2C0` | `#66363B` | `HotTrackColor` |

### 6.2 关键缺陷修复清单（Windows）

1. **修复暗色模式悬停态与卡片层级**：
   - `Workbench.xaml` 中 `ProgramItem` 的 `IsMouseOver` 触发器改为 `{DynamicResource HoverBrush}`（而非 `DetailBrush`）。
   - `NavButton` 悬停使用 `HoverBrush`，选中时背景设 `SelectedBrush`、前景设 `SelectedForegroundBrush`。
   - `FailurePanel`、`MessagePanel` 边框改为 `DangerBorderBrush`，`PendingPanel` 边框改为 `WarningBorderBrush`。
   - `LogView.cs` 中日志 `output` 列表改用 `LogSurfaceBrush` 作为背景、`SubtleBorderBrush` 作为边框。
2. **修复 `DangerButton` 暗色对比度与前景解耦**：
   - `Workbench.xaml` 的 `DangerButton` 改用 `DangerFillBrush` / `DangerFillHoverBrush` / `DangerForegroundBrush`，不再继承 `AccentForegroundBrush`。
3. **补齐一次性命令「执行中」语义色（与 macOS 对齐）**：
   - `UiSupport.cs` 中 `ProgramRow.StatusBrush`：当 `Snapshot.Config.Kind == ProgramKind.Oneshot && Snapshot.Runtime.Phase == Phase.Running` 时返回 `"ExecutingBrush"`（蓝色），与常驻服务运行的 `"SuccessBrush"`（绿色）明确区分。
   - `TrayIcons.cs` 同步更新圆点颜色与新色板一致（Busy 琥珀 `#E5A43B` / Attention 红 `#D2413D`），圆点外圈继续严格跟随系统任务栏 `SystemUsesLightTheme`（而非 App 主题）。
4. **原生标题栏 DWM 暗色同步**：
   - 在 `Barback.Windows/Native.cs` 新增 `SetWindowDarkTitleBar(nint hwnd, bool dark)`：调用 `DwmSetWindowAttribute` 写入 `DWMWA_USE_IMMERSIVE_DARK_MODE`（属性 `20`，Windows 10 build 19041+ 原生支持，若返回失败可优雅回退属性 `19` 并忽略非致命错误）。
   - 在 `WorkbenchTheme` 中暴露 `IsDark` 只读属性和 `ApplyWindowFrame(Window window)` 辅助方法：
     - 窗口 `SourceInitialized` 时自动同步标题栏；
     - `WorkbenchTheme.Apply()` 遍历 `Application.Current.Windows` 实时更新所有已创建窗口（包括 `MainWindow`、隐藏中的 `TrayAdapter.panel`、`LogWindow`、`EditorWindow`、`ImportWindow`、`EnvironmentWindow`、`ExitProgressWindow`、`RecoveryWindow`、`Dialog`、`LogView` 搜索结果窗）的标题栏。
   - 高对比度模式下跳过 DWM 暗色覆写，把标题栏完全交还给 Windows 高对比度系统主题。
5. **修复托盘右键菜单暗色割裂（`TrayAdapter.cs`）**：
   - 现状：`Forms.ContextMenuStrip` 在深色模式下始终为白底黑字。
   - 方案：为 `trayMenu` 配置自定义 `ThemedToolStripRenderer : ToolStripProfessionalRenderer`（搭配动态 `ProfessionalColorTable`），随 `WorkbenchTheme.Changed` 更新菜单背景（`ElevatedBrush`）、文字（`PrimaryTextBrush`）、悬停项（`HoverBrush`）、分隔线（`LineBrush`）与边框（`SubtleBorderBrush`）；高对比度模式下切回 `ToolStripRenderMode.System` 交由系统接管。
   - **可选决策点**：托盘右键菜单的颜色是跟随 **Barback 应用主题** 还是跟随 **Windows 任务栏主题（`SystemUsesLightTheme`）**？建议默认跟随 **Barback 应用主题**（与托盘左键面板 `TrayAdapter.panel` 保持视觉一体），并在 `System` 模式下自动与系统同步。
6. **修复高对比度模式选中态文字不可读**：
   - `ProgramItem` 的 `IsSelected` 触发器同步设置 `Foreground` 为 `{DynamicResource SelectedForegroundBrush}`；`MainWindow.RefreshNavigation()` 选中导航按钮同步设置 `Foreground` 为 `SelectedForegroundBrush`（未选中为 `PrimaryTextBrush`）。
   - 高对比模式下，所有 `Border`（卡片、提示条、输入框）显式保留 `1 DIP` `LineBrush` / `SubtleBorderBrush` 实线边界，不依赖色块微差区分区域。

### 6.3 Windows 本地化新增键值

保持 `windows/src/Barback.App/Resources/Strings.resx` 与 `Strings.zh-Hans.resx` 键名 100% 对等：

| Key | `Strings.resx` (English) | `Strings.zh-Hans.resx` (简体中文) |
| --- | --- | --- |
| `Theme` | *（已存在：`Theme`）* | *（已存在：`主题`）* |
| `ThemeSystem` | *（已存在：`Follow system`）* | *（已存在：`跟随系统`）* |
| `ThemeLight` | *（已存在：`Light`）* | *（已存在：`浅色`）* |
| `ThemeDark` | *（已存在：`Dark`）* | *（已存在：`深色`）* |
| `ThemeEffectiveDark` | `Currently using dark appearance from Windows.` | `当前跟随系统使用深色外观。` |
| `ThemeEffectiveLight` | `Currently using light appearance from Windows.` | `当前跟随系统使用浅色外观。` |
| `ThemeHighContrastNote` | `Windows high contrast is active; system colors take precedence.` | `已启用 Windows 高对比度主题，当前优先使用系统配色。` |

---

## 7. 实施路线图（Phased Rollout）

建议分为三个独立、可逐一验证的阶段落地：

### Phase 1 — macOS 端完整落地
1. 新增 `AppAppearance.swift`、`AppearanceManager.swift`、`ThemePalette.swift`，注册 `Preferences.Key.appearance`。
2. 在 `AppDelegate` 启动最早阶段调用 `AppearanceManager.shared.applyStored()`。
3. 改造 `PreferencesWindowView.swift`，新增三态迷你预览外观选择器并调整偏好设置窗口默认尺寸。
4. 重构 `StatusItemController.swift` 图标合成方式（template 酒杯 + 叠加状态徽标），消除强制外观下的菜单栏图标反色隐患；确认 `popover.appearance` 与 `NSApp.appearance` 同步。
5. 将 `StatusStyle`、`StatusPanelView`、`ProgramRowView`、`PanelControls`、`LogViewerView`、`ConfigSidebarView`、`FormFieldSupport`、`ProgramFormView`、`ProgramFormSections`、`EventsWindowView` 全部迁移至 `ThemePalette`。
6. 补齐 `en.lproj/Localizable.strings` 并新增 `AppTests`（覆盖 `AppAppearance` 持久化/映射、`ThemePalette` 明暗及高对比度色值解析与 WCAG 对比度断言）。
7. 运行 `make check-strings`、`make build`、`make test` 及本机真机视觉走查。

### Phase 2 — Windows 端视觉升级与缺陷修复
1. 在 `Barback.Windows/Native.cs` 新增 `SetWindowDarkTitleBar`。
2. 升级 `WorkbenchTheme.cs` 与 `Resources/Workbench.xaml` 至完整令牌表，修复暗色层级、悬停态、实心危险按钮与高对比度选中态前景。
3. 更新 `UiSupport.cs`（补齐 `ExecutingBrush`）、`LogView.cs`（`LogSurfaceBrush`）、`MainWindow.xaml` / `MainWindow.cs`（边框令牌 + 导航选中前景 + DWM 标题栏 + 三态外观卡片选择器）。
4. 更新所有二级窗口与 `Dialog.cs` 接入 `WorkbenchTheme.ApplyWindowFrame`，并在 `TrayAdapter.cs` 接入 `ThemedToolStripRenderer`。
5. 同步 `Strings.resx` / `Strings.zh-Hans.resx`，扩展单元测试与 `Barback.UiHarness` 截图回归。
6. 在真实 Windows 10/11（x64/ARM64）运行 `./scripts/build.ps1`、`./scripts/test.ps1`、`./scripts/test-ui.ps1`。

### Phase 3 — 文档同步与验收归档
- 更新 `macos/docs/design.md`、`macos/docs/requirements.md`（APP-6 偏好设置）与 `macos/docs/interface-validation.md`。
- 更新 `windows/docs/ui-redesign.md`、`windows/docs/implementation-status.md`。

---

## 8. 验收标准与测试矩阵

### 8.1 自动化验证要求
- **macOS**：
  - `make check-strings`：0 缺失、0 多余键。
  - `make test`：全部 `CoreTests` / `AppTests` / `ProcessTests` / `IntegrationTests` 通过；新增单测自动验证 Light / Dark 核心色彩组合的 WCAG 对比度 ≥ 4.5:1。
  - `swift build -c release`：0 错误。
- **Windows**：
  - 跨平台阶段：`dotnet test tests/Barback.Core.Tests -c Release`、`Barback.Storage.Tests`、`Barback.Windows.Tests` 通过。
  - 真实 Windows 环境：`./scripts/build.ps1`（0 警告 0 错误）、`./scripts/test.ps1`、`./scripts/test-ui.ps1` 通过并核对 Light / Dark / Settings / Tray / Dialog 真实截图。

### 8.2 手动视觉与边界走查矩阵

| 测试编号 | 平台 | 测试场景 | 预期结果 |
| :---: | :---: | --- | --- |
| T-01 | 双端 | 新安装首次启动 | 外观默认为「跟随系统」，与当前 OS 外观一致 |
| T-02 | 双端 | 设为「跟随系统」后切换 OS 深浅色 | 所有已打开窗口、面板、日志查看器、托盘/菜单栏即时跟随切换，无需重启 |
| T-03 | 双端 | 手动在 跟随系统 / 浅色 / 深色 间反复切换 | 即时生效；日志滚动位置与筛选词不丢；配置草稿不丢；被管进程无任何波动 |
| T-04 | 双端 | 退出重启应用 | 启动即按已保存外观渲染，包括首屏窗口与启动告警弹窗，无白屏/黑屏闪烁 |
| T-05 | macOS | 系统为**浅色壁纸/浅色菜单栏** + Barback 强制**深色**（含 `.failure` / `.busy` 态） | 菜单栏酒杯仍为深色清晰可见（不隐形）；左键 Popover 与所有窗口为深色 |
| T-06 | macOS | 系统为**深色壁纸/深色菜单栏** + Barback 强制**浅色**（含 `.failure` / `.busy` 态） | 菜单栏酒杯仍为浅色清晰可见；左键 Popover 与所有窗口为浅色 |
| T-07 | macOS | 开启系统「提高对比度」与「降低透明度」 | 卡片/徽标/分割线边界清晰可见，无半透明发糊 |
| T-08 | macOS | `LogViewerView` 与 `HistoryWindow` 输出弹窗在查看万行日志时实时切换外观 | 画布背景、文字与查找栏即时切换，不卡顿、不跳回顶部 |
| T-09 | Windows | 系统为浅色 + Barback 强制深色（及反向） | 主窗口、二级窗口、应用内 Dialog、托盘面板的**原生标题栏**与内容区一致，无白框/黑框割裂 |
| T-10 | Windows | 深色模式下鼠标悬停程序列表项、点击托盘右键菜单 | 悬停行**轻微提亮**（不再变暗）；托盘右键菜单呈深色主题渲染 |
| T-11 | Windows | 开启 Windows 高对比度主题（水生/沙漠/黄昏/夜空） | 优先使用系统高对比度颜色；选中行与选中导航文字清晰可读；设置页显示高对比度说明 |
| T-12 | Windows | 100% / 125% / 150% / 200% DPI + 800×560 窄窗 | 设置页三态外观卡片正常折行、无截断、无模糊 |
