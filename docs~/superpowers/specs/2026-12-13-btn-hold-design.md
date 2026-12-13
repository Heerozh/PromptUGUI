# `<Btn>` 长按触发（`hold`）设计

**日期**: 2026-12-13
**状态**: 草稿，待评审（分支 `feat/btn-hold`）
**承接**: [`2026-11-23-ui-sfx-cues-design.md`](2026-11-23-ui-sfx-cues-design.md)（音效 cue，§7.1 / §7.2 / §7.13 / §7.14）、[`2026-11-23-input-correctness-design.md`](2026-11-23-input-correctness-design.md)（被系统取消的触摸、按住期间的取消，§2.1 / §2.2）、[`2026-11-16-drag-drop-design.md`](2026-11-16-drag-drop-design.md)（长按拿起，§7.7）、[`2026-09-18-progress-fill-surface-design.md`](2026-09-18-progress-fill-surface-design.md)（SDF 内切填充）、[`2026-12-13-carousel-tilt-design.md`](2026-12-13-carousel-tilt-design.md)（网格修饰器顺序，TILT-D14）、[`2026-09-17-common-attr-runtime-state-design.md`](2026-09-17-common-attr-runtime-state-design.md)（runtime-owned 属性）、[`2026-06-24-btn-press-offset-design.md`](2026-06-24-btn-press-offset-design.md)（内容 holder）、[`2026-06-30-nav-hidden-submit-wake-design.md`](2026-06-30-nav-hidden-submit-wake-design.md)（Submit 唤醒门）。决策编号用 `HOLD-Dxx`。

**一句话**: `<Btn hold="0.6">` 要按住 0.6 秒才发 `OnClick`；按住期间库画进度填充（或推作者自己摆的 `<Progress>`）、可选抖动，报蓄力音 cue 与 XML 触发；没按满就松开什么都不确认。用来代替「确认」弹框。不写 `hold` 的钮逐字不变。

**作用域**:

1. `Runtime/Controls/Btn.cs`：属性 `hold` / `holdColor` / `holdFill` / `holdShake`；C# `Hold` / `DefaultHold` / `OnHold` / `HoldProgress`；`hold` 成为 `<Btn>` 的 runtime-owned 属性（`RuntimeStateAttr`）。
2. `Runtime/Controls/Internal/PuiButton.cs`：长按的指针 / Submit 入口；结束长按的那次松开不 click、不 deny；Submit 按住期间维持 Pressed。
3. 新内部类：`HoldGesture`（纯状态机，时钟由外部传入）、`HoldRegistry`（进行中的长按登记表 + 中央逐帧驱动 + 作废信号）、`HoldFillLayer`（缺省填充层）、`HoldShakeEffect`（底层图形的顶点平移）。
4. `Runtime/Core/Lint/HoldSyntax.cs` + `HoldRules.cs`（纯 C#，运行期与 CLI 共用）+ `IRWalker` 分发；`SfxRules` 的动作表；`StateTriggerRules`（源与 `<Show>` 的检查）。
5. 触发：`TriggerSpec` / `TriggerSourceResolver` / `Show` / `Animation` 新增 `holding` / `hold-idle` / `hold-done` / `hold-cancel` / `hold-short`。
6. 作废信号的接入点：`PopupChain.DismissBelow` / `DismissUnder`、`ScrollList` 的推送与「行不再显示原来那一项」、`DragSource` / `ReorderDriver` 的 `TryPress`、`ScreenInstantiator` 的 holder 预建条件。
7. `UI.Navigation.SubmitHeldProbe`（公开）；`PromptUGUISettings.holdDuration`。
8. XSD（反射生成）、XML skill（新 `reference/hold.md`，主文档 `<Btn>` 属性行与指针，`states.md` / `animations.md` / `sfx.md` / `navigation.md` / `drag-drop.md` / `reorder.md` / `virtualize.md`）、C# skill、`AGENTS.md` 的路由表。

---

## 1. 背景与目标

不少确认操作（升级、回收、花费稀有资源）想用「按住确认」代替确认弹框：少一次跳转，又能防误触。今天只能在库外订 `Btn.OnState` 自己计时、推一个 `<Progress>`、按满发事件，每颗钮各写一份状态机。而从库外只能看到 `OnState`，有几件事根本看不见（指针划出钮外时 uGUI 仍报 Pressed，§5.1）。

**目标**：

- 不写 `hold`（或写 `0`）的钮：行为、组件、开销与今天逐字一样。
- 长按钮的 `OnClick` 只在按满时发一次，短按不发；调用方现有的 `OnClick` 订阅、从外部控制 `Interactable` 的写法不用改。
- 指针、触摸、键盘 / 手柄 Submit 走同一套规则；计时不受 `timeScale` 影响。
- 表现：缺省进度填充，或推作者自己摆的 `<Progress>`；可选抖动（只动画面，不动点击区和布局）；XML 触发；音效 cue。
- 与库里已有的长按（拖放 / 重排的长按拿起）共用作废信号，不各自为政。

**非目标**见 §15。

---

## 2. 决策一览

| # | 决策 | 选择 | 理由 |
|---|---|---|---|
| HOLD-D1 | `hold` 的取值 | `true`（设置里的缺省时长）· 时长（`0.6` / `0.6s` / `600ms`，同 `dragHold`）· `false` / `none` / `0` / 空（关）。负数、`auto` 与其它写法是 `PUI-HOLD-VALUE` | 与库里所有时长的写法一致；`true` 读作「这是长按钮」。不用 `auto`：`dragHold` 的 `auto` 意为「按上下文定」，这里没有上下文。`0` 必须合法——变体要能关掉长按（`hold.mobile="0"`） |
| HOLD-D2 | 运行期改时长 | `hold` 是 `<Btn>` 的 runtime-owned 属性（`RuntimeStateAttr`）：C# 写过 `Hold` 之后，ReSolve 不再回放 XML 声明的值。`<Style>`、主题 `<Style>`、变体都可以写（主题同 `hidden` / `interactable` 的取舍：写过的节点不再跟随） | 调用方会在同一个流程里改 `Hold` 和 `Interactable`，后者早已 runtime-owned；不这样做，转屏、换语言、换主题会把代码设的值冲掉 |
| HOLD-D3 | 状态机吃什么 | 指针 / Submit 事件与逐帧检查，不吃 `OnState`。四个阶段：空闲、计时、已发、已结束（§5） | uGUI 的 Pressed 在指针划出后仍保持；导航模式下结束时回到 `Focused`；Submit 只亮 Pressed 一个 fade 时长；置灰期间 uGUI 仍记着按下 |
| HOLD-D4 | 什么样的按下能开始 | 只有「按下这一刻钮可点、阶段为空闲」的那一按。按下这一刻的 `Hold` 决定这一按是不是长按；之后改 `Hold` 只能作废它 | 在灰钮上按住不放、钮变可点后不该开始计时——那会确认一次按下时还不能点的操作 |
| HOLD-D5 | 结束之后 | 任何结束（按满 / 取消 / 作废）都锁住，直到**这一指**或 Submit 键真正抬起才回到空闲 | uGUI 在钮变灰期间仍记着按下，恢复可点时会再报 Pressed。只锁「已发」不够：作废、划出之后同样会被重新开始 |
| HOLD-D6 | 划出钮外 | 计时中指针离开钮 → 取消；划回来不重新开始 | 与 D5 一致 |
| HOLD-D7 | 作废条件 | 与拖放的按住（input-correctness §2.2）对齐：钮不可点（逐帧查）、失活 / 隐藏 / 销毁、`Hold` 被改、Screen 开始关闭、上方开了层、所在行不再显示原来那一项、不带 key 的列表推送、系统取消的触摸、应用失焦、（Submit 路径）焦点移走（§6） | 不做就会出现：在正在关闭的 Screen 上发 `OnClick`；在盖上来的弹窗底下按满；按满时确认的已经是**另一项**（行被换绑） |
| HOLD-D8 | ReSolve | **不**作废（拖放的按住会作废）。进行中的长按跨过 ReSolve，填充、抖动、holder 的重装保持当前进度 | 变体是全局的，由游戏状态驱动的变体可能频繁翻转，长按的窗口又比拖放的 0.4s 长，会被随机打断。ReSolve 的实际后果（`Hold` 变了、不可点、隐藏、钮被挪开 → 划出）都已被 D6 / D7 覆盖 |
| HOLD-D9 | 列表推送 | 带 key 的 `BindItems`：只作废换了项 / 被移除 / 被停放的行（与 Popover 的 `AnchorLost` 同一判断）；不带 key：作废该列表里所有进行中的长按 | 不带 key 时库无法判断第 i 行还是不是原来那一项，宁可作废也不确认错项。会频繁推送的列表用带 key 的写法（文档写明） |
| HOLD-D10 | 时钟 | 不受 `timeScale` 影响的时钟（取法与测试缝同 `CooldownClock`），逐帧累加，**一帧最多推进 0.1s** | 卡顿或切后台回来时 unscaled 时间会一跳到位；不低于 10fps 时这条不起作用 |
| HOLD-D11 | XML 触发 | 持续对 `holding` / `hold-idle`；边沿 `hold-done`、`hold-cancel`（所有没按满的结束）、`hold-short`（`hold-cancel` 的子集）。向上找最近的 `<Btn>`（同 `state-*`），`@id` 指定 | `<Show>` 只收持续态；`reverse-on` 需要一个覆盖所有结束方式的边（`hold-idle`）；钮内部用的事件向上找（`click` 是向下找子树里唯一的钮） |
| HOLD-D12 | `hold-short` | 只在「放在普通钮上会成为一次点击」的松开时发：指针此刻在钮上、没有变成拖动、钮可点、不是系统取消；Submit 松开时焦点仍在钮上、钮可点 | 滚动接管时 uGUI 先给钮发一次 `OnPointerUp`（此时 `eligibleForClick` 仍为 true），只看「没按满就松开」会在滚列表时弹出「请按住」提示 |
| HOLD-D13 | 按满时的顺序 | cue `hold-done` → `OnHold(1)` → `onClick`（`OnClick`、`on="click"`、`<Popover on="click@…">`；算一次用户操作）→ `hold-idle` → `hold-done` | cue 先于控件自己的 C# 事件（音效契约）；Popover 靠「用户操作」标记报 `popover.expand` |
| HOLD-D14 | 松开、click 与 deny | 长按钮的松开从不 click；结束一次长按的那次松开也不 deny（哪怕钮此时是灰的）；`deny` 只给按下时就灰的那一按（照旧在松开时报）；Submit 在灰钮上照旧 deny | 典型流程是按满后在 `OnClick` 里置灰、发请求，手指随后松开——不能紧跟一个拒绝音 |
| HOLD-D15 | `OnHold` | 回放当前值、相同值不重发（同 `OnState`）；计时期间逐帧；按满后保持 1 直到真正松开（含期间被置灰）；取消 / 作废立刻回 0 | 补上订阅与「已发」阶段的语义 |
| HOLD-D16 | 音效 | 新动作 `hold` / `hold-done` / `hold-cancel`（缺省键 `btn.hold` 等）；长按钮不再报 `click`；裸键语义不变（覆盖这三个），文档推荐按动作写 | 裸键在库里一直是「这个元素所有动作都播它」，改成前缀会破坏现有语义；`SfxCue.Action` 本来就能区分 |
| HOLD-D17 | cue 的配对 | 每个 `hold` 之后恰好一个 `hold-done` 或 `hold-cancel`。`hold-cancel` 不受「只认用户操作」与「关闭中的 Screen 不报」（sfx §7.14）约束，teardown 中途结束的长按也报 | 蓄力音开了就得有人关；代码置灰、Screen 关闭、列表推送都会结束长按 |
| HOLD-D18 | 缺省填充 | 程序化钮：一块取钮形状的面板，`holdColor` 填，按进度平切（同 `<Progress mode="fill">`），切口走顶点数据。贴图钮：用背景当前显示的图做模板遮罩，里面一块方形面板。覆盖整个形状（含边框）；算 bg 的一部分（吃 `*Modulate` 与默认禁用灰）；缺省色 `white/0.3` | 程序化路径与 `<Progress>` 同一个机制，长按期间不换材质；贴图钮没有 SDF 形状，只能按图的 alpha 裁；不内缩，省掉各种角形的内缩几何，半透明缺省色让边框透出来 |
| HOLD-D19 | 抖动 | 内容 holder 整体平移（与 `pressedOffset` 共用 holder，叠加）+ 底层图形（根 `Image` / `__Surface` / 填充层）顶点平移；钮与命中层的 RectTransform 都不动；振幅 `holdShake × p²` | 文字走 holder 平移，不用像倾斜卡片那样改写 TMP 顶点；命中层永远不动，抖动不会让指针「划出」钮外 |
| HOLD-D20 | `holdIntensity` | 不做；配方用 `<Show on="holding">` 叠一层亮的 | `intensity` 是程序化材质缓存的键，逐帧改就逐帧新建材质；`states.md` 已明确不做按状态的 intensity |
| HOLD-D21 | Submit 的松开 | 逐帧问：`UI.Navigation.SubmitHeldProbe`（设了就用）→ `InputSystemUIInputModule.submit` → `StandaloneInputModule` 的 submit 键；都答不了时，Submit 不开始长按，告警一次 | uGUI 只在按下时通知 Submit。自定义输入模块由宿主给一个探针。不退回「Submit = 立即点击」：那会绕过长按的防误触 |
| HOLD-D22 | 与拖放 / 重排 | 按在长按钮上的按下不触发外层（行 / 拖放源）的长按拿起；同一元素同时有 `hold` 与 `drag=` 是 `PUI-HOLD-DRAG` | 滚动容器里手指按住 0.4s 就拿起，0.6s 的长按永远按不满；与「行里自带拖动控件的保留自己的手势」同一思路 |
| HOLD-D23 | 多指 | 只跟踪开始计时的那一指 | uGUI 的按下状态不分手指 |
| HOLD-D24 | 不做的 lint | 不报「写了 `holdFill` / `holdShake` / `holdColor` 却没写 `hold`」，也不报 `<Show on="holding">` 所在的钮没写 `hold` | CLI 没有警告级（任何发现都是退出码 1），而 `hold` 可以由 C# 在运行时打开，也可以来自 `class=` / 主题 / 变体 |

---

## 3. XML 形态

```xml
<!-- 1. 最简：按住 0.6 秒，缺省填充 -->
<Btn id="confirm" hold="0.6">Hold to confirm</Btn>

<!-- 2. 设置里的缺省时长；渐变填充 + 抖动 -->
<Btn hold="true" holdColor="to right, accent/0.3, accent/0.8" holdShake="2" radius="10" color="surface">
  <Text anchor="center">Upgrade</Text>
</Btn>

<!-- 3. 作者自己的进度条：库只写它的 value，不画缺省填充 -->
<Btn hold="1.2s" holdFill="charge" radius="12" color="surface">
  <Progress id="charge" anchor="stretch" mode="fill" radius="12"
            fillColor="to right, #3cf, #9ff" glow="6" glowColor="white/0.4"/>
  <Text anchor="center">Overload</Text>
</Btn>

<!-- 4. 表现：按住时发光，平时显示提示，按满时文字弹一下（钮里的触发向上找到这颗钮） -->
<Btn hold="0.8" holdShake="1.5">
  <Show on="holding"><Image anchor="stretch" sprite="ui:btn-glow"/></Show>
  <Animation on="hold-done" type="pulse" duration="0.15s">
    <Frame anchor="stretch"><Text anchor="center">Recycle</Text></Frame>
  </Animation>
  <Show on="hold-idle"><Text anchor="bottom" fontSize="12">Hold</Text></Show>
</Btn>

<!-- 包住整颗钮的动画在钮外面，向上找不到它：用 @id。短按时整颗钮轻抖一下 -->
<Animation on="hold-short@scrap" type="shake" duration="0.2s">
  <Btn id="scrap" hold="0.8">Scrap</Btn>
</Animation>

<!-- 5. 样式里写；变体里关掉 -->
<Style name="btn-danger" hold="true" holdColor="danger/0.5"/>
<Btn class="btn-danger">Delete</Btn>
<Btn hold="0.6" hold.pc="0">Discard</Btn>   <!-- PC 上是普通钮 -->
```

```csharp
var confirm = screen.Get<Btn>("confirm");
confirm.OnClick.Subscribe(_ => Apply()).AddTo(screen);          // 按满时一次；短按不发
confirm.OnHold.Subscribe(p => meter.Value = p).AddTo(screen);   // 0..1
confirm.Hold = needsConfirm ? Btn.DefaultHold : 0f;             // 运行时切换；写过之后 ReSolve 不再回放 XML 值
```

---

## 4. 属性

| 属性 | 取值 | 缺省 | 说明 |
|---|---|---|---|
| `hold` | `true` / 时长 / `false`·`none`·`0` | 关 | 要按住多久才触发（D1）。runtime-owned（D2）。`true` = `PromptUGUISettings.holdDuration`（缺省 0.6s） |
| `holdColor` | 颜色（token / hex / 渐变 / `/alpha`） | `white/0.3` | 缺省填充层的颜色（§8.1）。写了 `holdFill` 时不用 |
| `holdFill` | 钮里一个 `<Progress>` 的 id | — | 改由这个 `<Progress>` 显示进度，不画缺省填充（§8.2） |
| `holdShake` | 非负数（设计像素） | `0` | 抖动的最大振幅（§8.3） |

四个属性都可以写进 `<Style>` / 主题 `<Style>`、可以用变体覆盖；都只对 `<Btn>` 有意义。`holdColor` / `holdFill` / `holdShake` 不是 runtime-owned：C# 写入立即生效，下一次 ReSolve 回放 XML 声明的值（与其它颜色同）。

---

## 5. 状态机

### 5.1 为什么不按 `OnState` 写

- uGUI 的 Pressed 优先于「指针在不在钮上」（`Selectable.currentSelectionState`；`FocuslessPress` 照抄了同一顺序）：划出钮外仍是 Pressed，「划出」在 `OnState` 上看不到。
- 键盘 / 手柄导航模式下，结束后回到的是 `Focused`，不是 Normal / Hover。
- uGUI 的 `Button.OnSubmit` 只亮 Pressed 一个 `colors.fadeDuration`（约 0.1s）就回到选中态。
- 置灰期间 uGUI 仍记着 `isPointerDown`，恢复可点时会再报一次 Pressed（调用方踩过的「回包后又开始计时」就是它）。

所以状态机吃的是 `PuiButton` 的指针事件（`OnPointerDown` / `OnPointerUp` / `OnPointerExit` / `OnPointerClick`，带 `pointerId`、`dragging`、`eligibleForClick`、`pointerCurrentRaycast`）、`OnSubmit` / `OnDeselect`，以及逐帧检查。`HoldGesture` 是不碰 Unity 的纯状态机，时钟由外部传入，测试直接驱动。

事件顺序的两个事实（Input System 的 UI 模块）：先处理进出、再处理按键；触摸松开的那一帧先发 `OnPointerUp`，`OnPointerExit` 要到下一帧才发。旧的 `StandaloneInputModule` 先处理按键、再处理移动。所以「松开时指针在不在钮上」按 `pointerCurrentRaycast` 当场判，不靠进出事件的先后。

### 5.2 阶段

| 阶段 | 含义 | XML 持续态 | `OnHold` | 填充 / 抖动 |
|---|---|---|---|---|
| 空闲 | 没有被跟踪的按下 | `hold-idle` | 0 | 隐藏 / 0 |
| 计时 | 被跟踪的按下，计时中 | `holding` | 逐帧 `p` | 按 `p` / `holdShake × p²` |
| 已发 | 按满、`OnClick` 已发，等真正松开 | `hold-idle` | 1 | 满格 / 0 |
| 已结束 | 没按满就结束了（划出 / 作废），等真正松开 | `hold-idle` | 0 | 隐藏 / 0 |

### 5.3 开始

全部满足才从空闲进入计时：

- 左键按下（触摸算左键），或通过了唤醒门的 Submit（§7）；
- 按下这一刻 `Hold > 0`（这一按从此按长按处理，D4）；
- 钮 `IsActive()` 且 `IsInteractable()`（含祖先 `CanvasGroup`）；
- 阶段为空闲。

开始时：记下 `pointerId`（Submit 记为「键」）→ cue `hold` → XML `holding`；`OnHold` 从下一帧起逐帧更新。

不满足时：钮灰着 → 照旧（松开时 `deny`，D14）；阶段不是空闲（已发 / 已结束还没松开，或另一指正在计时）→ 忽略这次按下。

### 5.4 计时

每帧，由一个中央驱动只对进行中的长按跑（不给每颗 `PuiButton` 加 `Update`）：

1. 作废检查（§6）：`IsInteractable()` 为 false，或 `Hold` 与开始时不同 → 作废。逐帧查而不是按每个 `OnState` 变化查：同一帧里 `Interactable` 先 false 再 true（先全部置灰、再按条件恢复的刷新写法）不打断长按；
2. Submit 路径：探针答「已松开」→ §5.6；
3. `elapsed += min(Δt, 0.1)`（D10），`p = clamp01(elapsed / Hold)`；
4. `OnHold(p)`、填充、抖动；
5. `p ≥ 1` → 按满（§5.5）。

### 5.5 按满

计时 → 已发，同一帧依次（D13）：

1. cue `hold-done`（代替这一下的 `click`）；
2. `OnHold(1)`；
3. `onClick`：`OnClick`、`<Trigger on="click">`、`<Popover on="click@…">`。期间 `InSfxActivation = true`，Popover 据此认作用户打开；
4. XML：`hold-idle`，然后 `hold-done`。

一次按住只发一次，之后要等真正松开（D5）。按满后钮被置灰不算松开；置灰后又恢复，只要手指没抬，仍停在已发。

### 5.6 结束原因

| 原因 | 条件 | 去向 | XML 边 | cue |
|---|---|---|---|---|
| 短按 | 计时中，被跟踪的指针松开：指针此刻在钮上（`pointerCurrentRaycast` 落在钮的子树里）、`!dragging`、`eligibleForClick`、钮可点、不是系统取消。或 Submit 松开时焦点仍在钮上、钮可点 | 空闲 | `hold-cancel`，然后 `hold-short` | `hold-cancel` |
| 松开（其它） | 计时中，被跟踪的指针松开但不满足上一行：滚动接管（uGUI 先给钮发 `OnPointerUp`，`dragging` 为 true）、在钮外松开、系统取消。Submit 松开但不满足上一行 | 空闲 | `hold-cancel` | `hold-cancel` |
| 划出 | 计时中，被跟踪的指针离开钮 | 已结束 | `hold-cancel` | `hold-cancel` |
| 作废 | §6 的任一条件（系统取消的触摸在松开时识别，按上一行「松开（其它）」处理） | 已结束；指针已不可见时（失活、销毁、失焦）直接回空闲 | `hold-cancel` | `hold-cancel`（D17） |
| 按满 | §5.5 | 已发 | `hold-done` | `hold-done` |

每种结束都按 cue → `OnHold`（回 0，按满时为 1）→ XML（先 `hold-idle`，再边）的顺序发。

### 5.7 真正松开

- 指针：被跟踪的 `pointerId` 的 `OnPointerUp`（在哪儿松开都算——uGUI 把它发给按下的对象），包括滚动接管时 uGUI 发的那一次；
- Submit：探针答「已松开」；
- 指针不再可见：钮失活 / 销毁、系统取消、失焦。

已发 / 已结束遇到真正松开 → 空闲：这一下不 click、不 deny（D14），不发 XML 边或 cue；已发阶段的 `OnHold` 由 1 回 0。

### 5.8 细节

- 其它手指（非被跟踪的 `pointerId`）的按下、松开不影响计时；uGUI 的按下外观可能因此先结束（已知限制）。
- 右键 / 中键不开始，同普通钮。
- 一次按下最多一轮计时；新一轮只能从空闲开始，所以松开与再按下落在同一帧也叠不出两轮。
- 计时中改 `Hold`（含改成 0）→ 作废（D4）；不在计时时改，只影响下一次按下。

---

## 6. 作废与信号

| 条件 | 信号 |
|---|---|
| 钮不可点（自己或祖先 `CanvasGroup`） | 逐帧 `IsInteractable()` |
| 钮失活、隐藏、所在页被切走、销毁 | `PuiButton.OnDisable` / `OnDestroy` |
| `Hold` 被改 | 逐帧比对 |
| Screen 开始关闭 | 拖放已用的同一入口（`PopupChain.DismissUnder(root, HostGone)`） |
| 上方开了层（模态、路由页、弹层） | `PopupChain.DismissBelow(order)`：根画布 `sortingOrder` 更低的长按作废 |
| 所在行不再显示原来那一项（退役、停放、交给别的项） | `ScrollList` 里 Popover `AnchorLost` 的同一处（`LoseAnchors`；它在没有弹层时会提前返回，长按的通知放在返回之前） |
| 不带 key 的列表推送 | `ScrollList` 的推送入口（D9） |
| 系统取消的触摸 | 松开时 `LiftGesture.IsSystemCancel`（同一个探测与测试缝）；不算短按 |
| 应用失焦 | `Application.focusChanged(false)`（只在有进行中的长按时订阅） |
| Submit 路径焦点移走 | `OnDeselect` |

不作废：ReSolve（D8）；带 key 推送里留在原项的行（D9）；`OnState` 在一帧内的闪变（§5.4）。

`HoldRegistry` 记着进行中（计时 / 已发 / 已结束）的长按，是 `[NoAutoStaticsCleanup]` 的静态状态：`UnloadAll` 与进入 Play 时复位；`ResetForTests` 静默清空（不报 cue，测试互不影响）。拖放现有的入口（`DragSession.BeforeStructureChange` / `OnLayerAbove`）与长按的接入可以抽成一个中立的登记点，plan 里定。

---

## 7. Submit

- **开始**：`PuiButton.OnSubmit` 过了唤醒门（`UI.Navigation.TryWakeOnSubmit`）之后：钮灰 → `deny`（照旧）；否则按 §5.3 开始。不调 `base.OnSubmit`（它会 `Press()` 立即 click）。被唤醒门拦下的那一按什么都不开始，键一直按着也不会开始——开始只认 `OnSubmit` 事件。
- **外观**：Submit 计时期间，以及之后的已发 / 已结束阶段，`PuiButton` 维持 Pressed（`state-pressed`、`pressedOffset`、`pressedSprite`、`pressedModulate` 照常；钮灰时照常显示 Disabled），松开后回到选中态。
- **松开**：逐帧问（D21）：
  1. `UI.Navigation.SubmitHeldProbe`（`Func<bool>`，宿主为自定义输入模块设置）；
  2. 当前输入模块是 `InputSystemUIInputModule`（`ENABLE_INPUT_SYSTEM`）→ `submit.action.IsPressed()`，尊重宿主改过的键；
  3. 是 `StandaloneInputModule`（`ENABLE_LEGACY_INPUT_MANAGER`）→ `Input.GetButton(submitButton)`；
  4. 都不是：答不了 → 这次 Submit 不开始长按，`UILog.Warn` 一次（指向 `SubmitHeldProbe`）。
- **焦点移走**（`OnDeselect`）→ 作废。
- 按满后打开的新界面里，默认选中的若也是长按钮：仍按着的 Submit 不会让它开始，要等新的一次按下。

---

## 8. 表现

### 8.1 缺省填充层（D18）

- 只在钮有 `hold` 且没写 `holdFill` 时建：应用时建；C# 运行时才打开 `Hold` 时当场建。节点名 `__HoldFill`（库自有节点的命名惯例），空闲时 `SetActive(false)`，从不销毁。不写 `hold` 的钮没有它。
- **层序**：在 `__Surface`（若有）之后、内容之前；与 `__Surface` 一样不被内容 holder 收进去（`StateOffsetInstaller` 的豁免名单）；`raycastTarget = false`。
- **程序化钮**（surface 在画）：`__HoldFill` 是一块 `ProceduralPanel`，形状取钮当前的角形（与 surface 同一份 `radius` / 角形），不带边框、发光、内发光、雾、玻璃、intensity；`SetFill(holdColor)`；`SetCut(→, p, round: false)`——`<Progress mode="fill">` 的平切：前缘是直的，起始端保留圆角。切口走顶点数据，一颗钮整个长按期间不换材质（材质键 = 形状 + `holdColor`）。
- **贴图钮**：`__HoldFill` 挂一个 `Image`（复制背景当前显示的图：`overrideSprite ?? sprite`、`type`、`pixelsPerUnitMultiplier`，颜色不透明）+ `Mask(showMaskGraphic: false)`，里面一块方形 `ProceduralPanel` 做同样的填色与平切。按下态换图（`pressedSprite`）、变体换图时遮罩跟着换；背景没有图时遮罩是整个矩形。遮罩只在填充层激活时有绘制开销。
- **覆盖整个形状，含边框区域**：不按角形内缩（圆角、切角、六边形、fillet 各有一套内缩几何）。缺省色半透明，边框能透出来；要让边框留在上面，用 `holdFill` 自己摆。
- **颜色**：`holdColor`，接受 token / 渐变 / `/alpha`；渐变沿整个钮铺开再被切（30% 时显示渐变的前 30%，同 `<Progress>`）。缺省 `white/0.3`：在任何底色上都看得出进度。
- **算 bg 的一部分**：`*Modulate` 扇出与默认禁用灰照常作用于它（按住期间一定是 Pressed，`pressedModulate` 会一并压暗填充）；`*Color` 绝对色只管 bg，不碰它。安装器在应用时把它收进去；运行时才建的，当场补装。
- 方向固定从左到右（v1）。

### 8.2 `holdFill`

- 值是钮里一个 `<Progress>` 的 id：在这颗钮的子树里找，不进嵌套 `<Btn>` 的子树；模板实例内按实例作用域，同 `dragGhost` / `dragHandle` 的查找。建好之后解析（`DeferAfterBuild`），每次 ReSolve 重新解析（变体可以改它）。
- 计时期间逐帧写 `Value = p`；按满写 1；取消、作废、真正松开写 0。直接写，不补间。`Value` 本来就是 runtime-owned，写过之后 ReSolve 不回放它的 XML 值。
- 写了 `holdFill` 就不建缺省填充层，`holdColor` 不起作用（同一元素内联同写是 `PUI-HOLD-INERT`）。
- 找不到，或找到的不是 `<Progress>`：`UILog.Warn` 一次，退回缺省填充层。
- `<Progress>` 本来就点不中，不会抢钮的按下。

### 8.3 抖动（D19）

- `holdShake="N"`：最大振幅，设计像素（画布单位，同 `pressedOffset`），缺省 0 = 不抖。
- 位移 `s(t) = N·p²·(sin 2πf₁t, sin(2πf₂t + φ))`：`t` 为开始计时以来、不受 `timeScale` 影响的时间；`f₁`、`f₂` 在 20–30Hz、不成整数比，常数在 plan 里定。只在计时阶段非零；按满、取消、作废、空闲时为 0（标脏一次复位）。确定性函数，测试可复现。
- **内容层**：内容 holder（`_offsetHolder`）整体平移 `s`。与 `pressedOffset` 共用 holder 和 `PressOffsetController`（它写的位置 = 按下偏移 + 抖动）。写了 `holdShake` 的钮像写了 `pressedOffset` 的一样，在子节点构建前就建好 holder（`ScreenInstantiator` 的预建条件加上 `holdShake`）。文字、图标、`<Decor>` 都在 holder 里，不改写 TMP 顶点。
- **底层**：根 `Image`、`__Surface`、`__HoldFill`（含遮罩图）挂 `HoldShakeEffect : BaseMeshEffect`，把顶点平移 `s`（换算到各自局部空间）。应用时挂上（偏移为 0 时直接返回）。沿用 TILT-D14 的占位：挂之前先给 `RotateFlipEffect` / `GradientTint` 占位，顺序是 翻转 → 渐变 → 抖动；倾斜卡片的 `TiltMeshEffect` 在之后才挂，排在最后。
- **不动的**：钮的 RectTransform、命中层（贴图钮是根 `Image`，程序化钮是继承了 `raycastTarget` 的 `__Surface`）、布局。Input System 的 UI 模块每帧都重新射线、发进出事件，所以命中层不动是硬要求。
- 像素模式（`scale-mode="pixel"`）下 `s` 取整到整设计像素。

---

## 9. XML 触发（D11）

| `on=` | 含义 |
|---|---|
| `holding` | 最近的祖先 `<Btn>` 开始计时。与 `hold-idle` 是一对持续态 |
| `hold-idle` | 它不在计时：按满、任何取消，以及开屏时的初始状态（建立，不触发） |
| `hold-done` | 边沿：按满（紧跟在 `OnClick` 之后） |
| `hold-cancel` | 边沿：没按满就结束——短按、松开、划出、作废，全部原因 |
| `hold-short` | 边沿：`hold-cancel` 的子集，「放在普通钮上会成为一次点击」的松开（D12），紧跟在 `hold-cancel` 之后 |
| `…@<id>` | 以上五个都可以 `@<id>`：源是该 id 的 `<Btn>`（词法作用域，可写路径） |

- 向上找最近的 `<Btn>`，同 `state-*`；找不到 → `PUI-HOLD-NO-SOURCE`（`UI.Open` 时同样报错）。包住整颗钮的 `<Animation>` 在钮外面，写 `@id`（§3 示例 4）。任何 `<Btn>` 都是源，不管它写没写 `hold`（C# 可以运行时打开）。
- `<Show on="holding">` / `<Show on="hold-idle">`：登记式（同 `ready` / `cooling`），没有 Normal 回退，与 `state-*` 块互不干涉；`hold-idle` 从第一帧起可见。
- 边沿在 `<Show>` 上是错误（与 `drop` / `close` / `receive` 同一处报错，运行时抛出），CLI 报 `PUI-HOLD-SHOW-EDGE`。
- `reverse-on=` 接受全部五个。`reverse-on` 与 `loop` 互斥（现有规则），所以「按住时一直脉动」写成 `<Show on="holding">` 里放一个 `on="loop"` 的 `<Animation>`（它第一次可见时才开始，见 `Screen.WhenLive`）。
- 开屏：`hold-idle` 建立，普通 `<Trigger on="hold-idle">` 不触发（同 `ready` 的首帧规则）。

---

## 10. 音效（D16、D17）

| 元素 | kind | 动作 | 何时 | 查找 |
|---|---|---|---|---|
| `<Btn hold>` | `btn` | `hold` | 开始计时 | the Btn |
| | | `hold-done` | 按满（代替这一下的 `click`） | the Btn |
| | | `hold-cancel` | 计时中没按满就结束：短按、松开、划出、作废、teardown | the Btn |

- 长按钮不再报 `click`；`deny` 照旧（D14）。
- **裸键覆盖全部三个**：`sfx="charge"` → 三个 cue 的 `Key` 都是 `charge`，只有 `Action` 不同。要分开写：`sfx="hold:charge hold-done:confirm"`（`hold-cancel` 留缺省键 `btn.hold-cancel`）。`sfx="none"` 三个都不报；`deny` 照旧只认 `deny:`。
- `hold-cancel` 是「停下」信号，不是要播的音：宿主按 `Action == "hold-cancel"` 停掉 `cue.Source` 那颗钮的蓄力音。单独静音它（`hold-cancel:none`）会让蓄力音停不下来——文档写明，lint 不管（短促的 `hold` 音本来不需要停）。
- 蓄力音的时长：`(cue.Source as Btn).Hold`。
- **配对**（D17）：每个 `hold` 之后恰好一个 `hold-done` 或 `hold-cancel`。`hold-cancel` 例外于 sfx §6.2 的「只认用户」（代码置灰、列表推送引起的作废也报）和 §7.14 的「关闭中的 Screen 不报」；teardown（`UI.Close` 的销毁体、`UnloadAll`、热重载）中途结束的长按也报。只有 `ResetForTests` 静默。
- **顺序**：cue 先于 `OnHold` / `OnClick` 与 XML 边（§5.5 / §5.6）。
- `SfxRules`：`Btn` 自有动作加上这三个（`PUI-SFX-ACTION` 认它们），词表加上；`SfxCue.Action` 的文档加上。
- 滚动列表里从长按钮上起滚：先 `hold`，滚动接管时 `hold-cancel`，两者只隔一个拖动阈值的时间。宿主可以延迟几十毫秒再起音，期间收到 `hold-cancel` 就不起（文档给写法）。

---

## 11. C# API

```csharp
// Btn
public float Hold { get; set; }               // 秒；0 = 普通钮；负数 / NaN 当 0；runtime-owned（D2）
public static float DefaultHold { get; }      // PromptUGUISettings.holdDuration；没有设置资产时 0.6
public Observable<float> OnHold { get; }      // 0..1，回放当前值（D15）
public float HoldProgress { get; }            // 当前值

// UI.Navigation
public static Func<bool> SubmitHeldProbe { get; set; }   // 自定义输入模块：Submit 此刻是否按着（D21）

// PromptUGUISettings
public float holdDuration = 0.6f;             // hold="true" 的时长；小于 0.05 按 0.05
```

- `OnClick`：长按钮上只在按满时发（用户操作）；`onClick.Invoke()`（代码）照旧立即触发，绕过长按。
- `Hold` 的写入只影响下一次按下；正在计时时写入 → 作废（D4）。
- `HoldColor` / `HoldFill` / `HoldShake` 是普通的 `[UIAttr]` setter（§4）。
- `SubmitHeldProbe` 是静态状态（`[NoAutoStaticsCleanup]`），进入 Play 时复位：宿主在启动时设置。

---

## 12. Lint

| Code | 触发条件 | 运行期 |
|---|---|---|
| `PUI-HOLD-VALUE` | `hold` 不是 `true` / `false` / `none` / 时长（负数、`auto`、其它写法）；`holdShake` 不是非负数。base 与变体都查，经 `class=` 也查 | 告警并保留上一个值（同 `dragHold`） |
| `PUI-HOLD-FILL` | `holdFill` 指向的不是这颗钮子树里（不进嵌套 `<Btn>`）的 `<Progress>`；模板体按它自己的作用域判 | 告警一次，退回缺省填充 |
| `PUI-HOLD-INERT` | 同一元素**内联**写了 `holdFill` 又写了 `holdColor`（样式带来的不判） | 无 |
| `PUI-HOLD-DRAG` | 同一元素有 `hold`（任一非关值：base / 变体 / `class=`）又有 `drag=`（非 `none`） | 长按优先，按在它上面不拿起（D22） |
| `PUI-HOLD-NO-SOURCE` | 不带 `@id` 的 `holding` / `hold-idle` / `hold-done` / `hold-cancel` / `hold-short`（`on=` 或 `reverse-on=`）没有 `<Btn>` 祖先；`@id` 指向的不是 `<Btn>` | `UI.Open` 时报错 |
| `PUI-HOLD-SHOW-EDGE` | `<Show>` 的 `on=` 是 `hold-done` / `hold-cancel` / `hold-short` | `UI.Open` 时报错 |

- 取值语法在 `Core/Lint/HoldSyntax.cs`（纯 C#，复用 `ScrollListRules.IsDuration`），运行期 setter 与 CLI 共用一份。
- 不查（D24）：写了 `holdFill` / `holdShake` / `holdColor` 却没写 `hold`；`<Show on="holding">` 所在的钮没写 `hold`；`hold-cancel:none`。

---

## 13. 与已有功能的交互

- **拖放 / 重排**（D22）：`DragSource.TryPress` / `ReorderDriver.TryPress` 在按下落在 `Hold > 0` 的钮上（含源自身）时返回 false，这次手势归滚动容器；行的其它地方照旧拿起。
- **滚动 / 轮播滑动**：拖动超过阈值后 uGUI 把按下交给滚动容器 → 「松开（其它）」→ 取消，不发 `hold-short`。
- **`<Popover on="click@id">`**：按满时开合，`popover.expand` 照报。
- **按下态外观**（`pressedColor` / `pressedModulate` / `pressedSprite` / `pressedOffset` / `state-pressed`）：指针按住期间照常；Submit 计时期间由库维持（§7）。
- **`on="press"`**：照旧在按下时触发（长按钮也一样）。`animations.md` 里「release / long-press are v2」一句改为指向 `hold`。
- **倾斜卡片**：§8.3 的修饰器顺序。
- **`<Animation type="shake">`**：它移动 `_offsetProxy`，会带着子树的命中区一起动，适合 `on="hold-short"` 的「轻抖一下」（那时已经松开），不适合计时中的抖动——那是 `holdShake`。
- **内置对话框**：它们的按钮是普通 `<Btn>`；公共 `<Style>` 或主题里给某个 class 写了 `hold`，会让用了这个 class 的对话框按钮也变成长按（文档提醒）。
- **引导遮罩**：洞里的长按钮照常工作，引导等待的 `OnClick` 在按满时到。

---

## 14. 已知限制（文档写明）

- 缺省填充盖住边框；要边框在上面，用 `holdFill`。
- 贴图钮的缺省填充按背景图的 alpha 裁：像素皮肤的边框像素也会被盖住；背景没有图时是整块矩形。
- 抖动：内容里自己开了 `raycastTarget` 的子节点，命中区会随 holder 动不超过 `holdShake`。变体后来才打开 `holdShake`、且钮在倾斜卡片里时，底层修饰器可能排在透视之后（不超过 `holdShake` 的平移，差别可以忽略）。
- 不带 key 的列表推送会作废列表里所有进行中的长按（D9）。
- 自定义输入模块不设 `SubmitHeldProbe`：Submit 不能触发长按钮。
- 多指：其它手指松开时 uGUI 的按下外观可能先结束，计时不受影响。
- 缺省填充的方向固定从左到右。

---

## 15. 非目标 / v2

- 按住连发（按满之后继续按着接着触发）。
- `<Tab>` / `<Toggle>` / 表头 `<Column>` / `<Collapsible>` 头部 / `<TabMenu>` 把手的长按。
- 时长的全局倍率与「长按改点按」的无障碍开关（例如 `UI.HoldScale`：按下时乘上去即可，不影响本版的设计）。
- 起始延迟（避免滚动列表里短促的 `hold` cue；本版由宿主延迟起音）。
- `holdIntensity`（D20）。
- 缺省填充内缩到边框以内；竖向 / 从右到左的填充方向。

---

## 16. 向后兼容

- 不写 `hold`：不建填充层、不挂抖动修饰器、不进登记表、`OnPointerClick` / `OnSubmit` 走原路——回归测试钉住 click / deny / Submit / 音效。
- `<Btn>` 多了 `RuntimeStateAttr = "hold"`：只影响 `hold` 本身。
- `SfxCue.Action` 多三个值：按 `Key` / `DefaultKey` 播放的游戏不受影响。
- XSD 多四个属性（`hold` 为 `xs:string`）。
- 设置多一个字段（缺省 0.6）。

---

## 17. 测试计划（Red 先行）

EditMode（`PromptUGUI.Tests.EditMode`）：

- `HoldSyntaxTests`（纯）：`true` / `false` / `none` / `0` / 空 / `0.6` / `0.6s` / `600ms` 合法；`-1`、`auto`、`abc` 不合法。
- `HoldGestureTests`（纯，注入时钟）：只在可点时开始；按满只发一次；已发 / 已结束锁到真正松开；松开后可以再来；划出取消、划回不重新开始；计时中置灰作废（逐帧）、一帧内的置灰闪变不作废；灰钮上按住、变可点后不开始；计时中改 `Hold` 作废；一帧最多推进 0.1s；只跟踪一指；短按 / 滚动接管 / 钮外松开 / 系统取消的分类；Submit 的开始与松开。
- `BtnHoldTests`（真 `PuiButton`，`ExecuteEvents` 驱动）：`OnClick` 只在按满时一次；松开不 click；按满后置灰再松开不 deny；按下时就灰的那一按照旧 deny；`OnHold` 的序列（回放、逐帧、按满保持 1、回 0）与 `HoldProgress`；C# 写过的 `Hold` 跨过 ReSolve、没写过时跟随 `hold.mobile="0"`；`hold="true"` 读设置（测试缝固定）；不写 `hold` 时不加任何组件。
- `BtnHoldSfxTests`：`hold` → `hold-done`（没有 `click`）、`hold` → `hold-cancel` 的顺序；`sfx="none"` 三个都不报而 `deny` 照报；按动作写的键；裸键覆盖三个；teardown（EditMode 的关闭是立即销毁）中途结束也报 `hold-cancel`；`ResetForTests` 不报。
- `BtnHoldVoidTests`：不带 key 的推送作废；带 key 推送、行保留原项时继续；行交给别的项时作废；虚拟列表复用行时作废；上方开层作废；Screen 关闭作废；失焦作废；系统取消（`LiftGesture.CanceledProbeForTests`）作废；ReSolve 不作废，进度不丢。
- `BtnHoldSubmitTests`：Submit 开始；探针答松开；唤醒门拦下的那一按不开始；计时期间维持 Pressed；焦点移走作废；不认识的输入模块且没设探针时不开始并告警一次。
- `BtnHoldTriggerTests`：`<Show on="holding">` / `hold-idle` 的显隐；边沿在 `<Trigger>` / `<Animation>` 上触发、`@id`；开屏时 `hold-idle` 建立、普通 Trigger 不触发；`<Show on="hold-done">` 报错；「`<Show on="holding">` 里的循环动画」配方在第一次可见时开始。
- `BtnHoldFillTests`：程序化钮的切口跟随进度，长按期间材质数不变；贴图钮的遮罩用当前显示的图（含 `pressedSprite`）；`holdFill` 的 `Value` 被写入且不建缺省层；`holdFill` 找不到时告警并退回缺省层；层序在 surface 之后、内容之前；空闲时不激活。
- `BtnHoldShakeTests`：计时中 holder 有偏移、底层顶点有偏移；钮与命中层的 RectTransform 不变（贴边射线仍命中）；按满 / 取消后归位；与 `pressedOffset` 叠加。
- `BtnHoldDragTests`：重排行 / 拖放源里的长按钮，按在它上面不拿起；按在行的其它地方照旧拿起。
- `HoldRulesTests`：六条规则（含变体、`class=`、模板体、嵌套 `<Btn>` 的排除）；`SfxRules` 在 `<Btn>` 上认新动作。
- `XsdGeneratorTests`：四个新属性出现。

PlayMode（`PromptUGUI.Tests.PlayMode`）：

- Input System 测试鼠标：`timeScale = 0` 时按住，按时长完成；`<ScrollList>` 里从长按钮起滚 → `hold-cancel`，没有 `hold-short`；计时中 Screen 开始关闭 → `hold-cancel` 照报（`IsClosing` 的例外只能在 PlayMode 测）。

验收：UI Preview 里一颗程序化钮、一颗贴图钮、一颗 `holdFill` 钮，各按一次，看填充、抖动、触发与 cue。

---

## 18. 文档同步（同一 PR，英文）

- `authoring-promptugui-xml/reference/hold.md`（新）：属性、阶段与结束原因、作废条件、填充 / `holdFill` / 抖动、XML 触发与配方、音效、Submit、与拖放和列表的关系、lint 表。
- 主 `SKILL.md` 的 `<Btn>` 节：四个属性行 + 指向 `reference/hold.md`。
- `states.md`：`<Show>` 的合法值加 `holding` / `hold-idle`；Submit 长按期间维持 Pressed。
- `animations.md`：`on=` 表加五行；`press` 一行的「long-press are v2」。
- `sfx.md`：动作表三行、配对规则、`deny` 的例外、裸键提醒、滚动列表里的起音建议。
- `navigation.md`：Submit 长按与 `SubmitHeldProbe`。
- `drag-drop.md` / `reorder.md`：长按钮保留自己的手势；`PUI-HOLD-DRAG`。
- `virtualize.md`：带 key / 不带 key 的推送对进行中长按的影响。
- `scripting-promptugui-csharp`：`Btn.Hold` / `DefaultHold` / `OnHold` / `HoldProgress`、`OnClick` 在长按钮上的语义、`UI.Navigation.SubmitHeldProbe`、`PromptUGUISettings.holdDuration`、`SfxCue.Action` 表与蓄力音写法、速查表。
- `AGENTS.md` 的路由表：`hold` 相关 → `reference/hold.md`（以及 `states.md` / `animations.md` / `sfx.md` / `navigation.md` 的联动、C# API 同时改 C# skill）。

---

## 19. 里程碑（一个 PR，分步提交）

1. `HoldSyntax` + `HoldGesture`（纯）与测试。
2. `Btn` / `PuiButton` 的指针路径：`OnClick` / `deny` / 松开、`OnHold`、runtime-owned 的 `Hold`、设置。
3. 作废信号：登记表、列表 / 行 / 层 / Screen / 失焦 / 系统取消；拖放 / 重排让位。
4. Submit 路径与探针。
5. 音效动作与配对。
6. XML 触发。
7. 缺省填充与 `holdFill`。
8. 抖动。
9. Lint 与 XSD。
10. 文档同步与实施记录。

---

## 20. 实施记录

- **结构**：纯状态机 `HoldGesture`（`Controls/Internal`，不碰 Unity，时钟外部传入）；每颗钮一个 `BtnHold`（第一次需要时建：写了 `Hold`、读了 `OnHold`、绑了触发），实现 `IHoldSink`，由 `PuiButton.HoldSink` 转进指针 / Submit / 取消选中事件；普通钮没有 sink，走原来的 uGUI 路径。`HoldRegistry`（`[NoAutoStaticsCleanup]` 静态）记着进行中的长按，Play 时由隐藏的 Runner 的 `Update` 逐帧推进，EditMode 测试用 `TickForTests`；`UI.ResetForTests` 在拆 Screen 之前静默清空它。
- **逐帧检查代替 `OnDisable`**：钮失活 / 隐藏 / 所在页切走在下一帧作废（`isActiveAndEnabled`），不在 uGUI 的启停回调里改状态（那里改会撞上「激活过程中 `SetActive`」）。
- **作废信号的接入点**：`PopupChain.DismissBelow`（上方开层，按根画布 `sortingOrder`）、`PopupChain.DismissUnder`（Screen 关闭、行失去锚点；`Covered` 原因除外——对话框只是被移到更高层）、`ScrollList.LoseAnchors`（放在没有弹层时的提前返回之前）、`ScrollList.OnPush`（不带 key 的推送：`ItemBinding.Keyed`）、`Application.focusChanged`（第一次登记时挂上，`SubsystemRegistration` 摘下）。拖放与重排的让位在 `DragSource.TryPress` / `ReorderDriver.TryPress`：按下对象是开着长按的钮就不拿起。
- **cue 的配对**：`hold-cancel` 走 `Control.RaiseSfxEvenWhileClosing`（不看 `IsClosing`）；teardown（`Btn.Dispose` / `PuiButton.OnDestroy`）对计时中的长按只报这一个 cue，不发 XML 边与 `OnHold`。
- **Submit 探针**：`HoldRegistry.TryReadSubmit` 依次问 `UI.Navigation.SubmitHeldProbe`、`InputSystemUIInputModule.submit.action.IsPressed()`（`ENABLE_INPUT_SYSTEM`）、`StandaloneInputModule` 的 `Input.GetButton(submitButton)`（`ENABLE_LEGACY_INPUT_MANAGER`）；都答不了就不开始，并告警一次。Submit 长按期间 `PuiButton.DoStateTransition` 把非 Disabled 的状态换成 Pressed。
- **缺省填充层**（`HoldFillLayer`）：两种钮同一个结构——`__HoldFill` 上一直挂着 `Image` + `Mask`（`showMaskGraphic = false`），子节点 `Fill` 是 `ProceduralPanel`。程序化钮关掉遮罩、面板取 surface 的 `RadiusSpec`；贴图钮开遮罩、复制背景当前显示的图（`overrideSprite`、`type`、`pixelsPerUnitMultiplier`、`fillCenter`、`preserveAspect`），面板是矩形。主题在两种钮之间切换只是开关组件。遮罩图被 `StateSubtree.CollectGraphics` / `StateTintInstaller` 排除（灰度材质换到模板图上会破坏模板写入），面板照常进 `*Modulate` 扇出与默认禁用灰。运行时才打开 `Hold` 时当场建层并重跑状态视觉的安装器。
- **抖动**：`s(t) = N·p²·(sin 2π·23t, sin(2π·29t + 1.1))`（`HoldShakeEffect.OffsetAt`），`t` 为本轮已计时秒数。内容走 `PressOffsetController.SetExtraOffset`（holder = 按下偏移 + 抖动）；底层图形挂 `HoldShakeEffect`，挂之前给 `RotateFlipEffect` / `GradientTint` 占位。`holdShake` 在 `ScreenInstantiator` 的 holder 预建条件里；像素模式按开始时 Screen 的 `IsPixelMode` 取整。
- **Lint**：`Core/Lint/HoldRules.cs`。`PUI-HOLD-NO-SOURCE` 是一遍独立的树遍历（同 `sort-*`），模板调用的子树留给展开遍；`@id` 只判这棵树里恰好出现一次、且不在模板实例自己作用域里的 id（其余交给运行期）；`<Add>` 子节点只判 `@id` 形式（落点静态未知）。`<Btn>` 的 XSD 属性表是手写的，补了四个属性。
- **遍历可重入**：`HoldRegistry` 的逐帧推进与作废遍历走快照，最外层复用一个列表、嵌套的另取一份——按满时的点击回调里开对话框、推列表会在遍历中途作废别的长按，原来共用一个列表时其后的长按会漏掉一帧（回归测试覆盖）。
- **验证**：EditorOnly 全量通过；EditMode 全量通过（最后一轮全量里两条依赖异步弹窗 / Toast 时序的用例偶发失败，所在的类单独重跑通过）；PlayMode 全量里两条与本功能无关的偶发失败（Input System 的 `Map index out of range` 断言、真实鼠标点 TMP 下拉框）所在的类单独重跑通过。`dotnet format --verify-no-changes` 干净；UIXmlLint CLI 编进新规则，包内 `Runtime/Resources/` 无新增问题。未做：UI Preview 里的人工目测验收。
