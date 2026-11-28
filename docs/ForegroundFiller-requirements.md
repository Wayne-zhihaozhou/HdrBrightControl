# 需求文档：前台窗口铺满屏幕（精细化）

> 状态：草案　｜　关联代码：Ui/ForegroundFiller.cs　｜　开关：AppConfig.EnableForegroundFullscreen

## 1. 背景与目标

- 功能定义：开启后，应用运行期间把"当前前台窗口"强制设为**窗口式全屏**（外框尺寸 = 该窗口所在显示器整屏分辨率），让用户快速获得近似全屏的体验。
- 现有问题：当前实现"无差别填满所有可见前台窗口"，把菜单、弹窗、工具窗等临时 UI 也当成程序主窗口来填满，体验差。典型复现：**右键任务栏图标弹出菜单时，菜单被挪到 (0,0) 并撑满整屏**。
- 目标：让功能只对"真正的程序/游戏主窗口"生效，避开所有临时 UI 与系统浮层；在达成目标的前提下尽量不改变现有触发机制、配置项命名与日志风格。

## 2. 当前行为与根因

### 2.1 触发链路
- ForegroundFiller 通过 SetWinEventHook 监听 SYSTEM_FOREGROUND 与 SIZE/LOCATION 变化，经 150ms 防抖后调用 ApplyToForegroundCore。
- Core 逻辑：取 GetForegroundWindow；跳过自身进程、不可见窗口、刚切换的窗口、鼠标按键按下时、以及白名单 shell 窗口（Progman / WorkerW / Shell_TrayWnd 等）；其余一律按整屏 SetWindowPos。

### 2.2 根因
- 缺少对"临时 UI 窗口"的识别与排除。右键任务栏弹出的上下文菜单是顶层弹出窗，类名通常为 #32768（POPUP），由 Shell_TrayWnd 拥有；它可见、非本进程、不在现有白名单内 → 被当作普通前台窗口填满 → 外框被移到显示器左上角 (0,0) 并撑满。
- "鼠标按键按下时跳过"仅在按下瞬间生效，而菜单在松手后出现、且防抖（150ms）结束后才应用，故该防护对此场景失效。

### 2.3 可复现步骤
1. 开启"前台窗口铺满屏幕"。
2. 鼠标右键任务栏上的本程序图标（或任意程序图标）。
3. 弹出菜单的瞬间即被移动到 (0,0) 并放大到整屏尺寸。

### 2.4 其他"无脑"表现（建议纳入，实施前再确认）
- 拖拽/手动调整某窗口大小时，Resize / Location 事件会触发重新填满，用户手调也被覆盖。
- 各类顶层弹出：表情/输入法面板、取色器、屏幕标尺、查找替换对话框、系统通知 / 快速设置浮层等，若成为前台也会被填满。

## 3. 重新定义：填满 vs 不填满

### 3.1 应填满（目标窗口）
同时满足：
- 可见、非本进程；
- 是"程序/游戏主窗口"：有标题栏 + 客户区，且具备应用窗口的典型特征（例如 GetMenu(hwnd) 非空，或类名 / 风格符合常规顶层应用窗口）。

### 3.2 不应填满（排除清单）
任一命中即跳过：
1. 本进程及其子窗口。
2. Shell / 系统基础设施窗：Progman、WorkerW、Shell_TrayWnd、Shell_SecondaryTrayWnd、TrayNotifyWnd、TaskListThumbnailWnd（现有白名单保留并扩充）。
3. 拥有者为 shell/tray 的顶层弹出：GetWindow(hwnd, GW_OWNER) 属于 Shell_TrayWnd / Progman / WorkerW → 精确命中任务栏菜单及同类浮层。
4. 菜单 / 弹窗类名：#32768、ContextMenuPopupWnd，及其他已知菜单/弹出类（可维护扩展列表）。
5. 对话框风格窗口：WS_DLGSTYLE 置位（GetWindowLongPtr(GWL_STYLE) & 0x00C00000）→ 覆盖查找替换、设置弹窗等。
6. 工具窗：WS_EX_TOOLWINDOW 置位（GetWindowLongPtr(GWL_EXSTYLE) & 0x00000080）→ 取色器、浮层小工具等。
7. 系统通知 / 快速设置 / 锁屏类浮层：XamlExplorerHostIslandWindow、SystemToast、Windows.UI.Core.Window 等（白名单扩充）。

## 4. 选择策略（判定顺序）

1. GetForegroundWindow；句柄为零 / 本进程 / 不可见 → 跳过。
2. 命中排除清单（第 3.2 节，含保留的 shell 白名单）→ 跳过。
3. 确认为应用主窗口 → 按整屏 SetWindowPos（沿用现有 SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS）。
4. 幂等：已与整屏一致则不重复设置（现有逻辑已具备，避免闪烁）。

## 5. 边界情况与安全护栏

- 防抖与重入：保留 150ms 防抖；连续事件共用同一 CancellationTokenSource 取消（现有机制）。
- 误伤防护：对每个候选窗口先做"是否已是整屏"的幂等判断，再决定是否 SetWindowPos。
- 不抢焦点：沿用 SWP_NOACTIVATE，不主动夺焦、不改 Z 序。
- 鼠标交互："按键按下时跳过"作为兜底保留；但对菜单/弹窗以窗口类型排除为主、按键检测为辅。
- 失败重试：沿用现有错误码去重与 600ms 重试日志。
- 多显示器：使用 MonitorFromWindow(MONITOR_DEFAULTTONEAREST) + GetMonitorInfo(rcMonitor)，按"前台窗口所在显示器"整屏（现有逻辑）。

## 6. 交互与体验细节（可选增强，降低"无脑感"）

- A. 手动调整不覆盖：用户正在拖拽 / 手动改尺寸期间（鼠标按键按下或窗口由用户主动移动），暂缓重新填满；松手后若仍为前台且非整屏再应用。
- B. 仅在前台切换时填满一次，而非对每次 Resize/Location 都重填：减少与用户手动操作的对抗。（需评估"窗口启动即非整屏"场景是否仍需纠正——可保留"变为前台时纠正一次"。）
- C. 提供开关粒度：在现有总开关下新增"排除弹窗 / 菜单 / 工具窗"子开关（默认开），让用户可控。

## 7. 配置项建议

- 保持 EnableForegroundFullscreen 总开关不变。
- 新增 EnableForegroundFillTransientUi（bool，默认 true）：false 时连弹窗/菜单也填满（兼容旧行为）；true 时按排除清单过滤。
- （可选）FillOnlyOnForegroundChange（bool，默认 true）：仅在前台切换时纠正一次。

## 8. 验收标准（测试用例）

1. 【必过】右键任务栏本程序图标弹出菜单 → 菜单位置/尺寸不变，不被挪到 (0,0)。
2. 【必过】右键任意其他程序图标弹出菜单 → 同样不受影响。
3. 【必过】打开普通游戏/应用主窗口并置于前台 → 正常填满整屏。
4. 【应过】手动拖拽调整该窗口大小 → 不被立即强制还原（若启用增强 A）。
5. 【应过】弹出表情面板 / 取色器 / 查找对话框并置于前台 → 不被填满。
6. 【应过】系统通知 / 快速设置浮层出现在前台 → 不被填满。
7. 【回归】关闭总开关后，以上均不发生；切换显示器（DisplaySettingsChanged）后行为正确。

## 9. 实施建议 / 分期

- P0：实现第 3/4 节排除清单（拥有者判断 + 类名 + 风格位），修复任务栏菜单误伤与常见弹窗。
- P1：增强 A/B（减少与手动操作对抗）。
- P2：配置项 C 与子开关，交给用户可控。
