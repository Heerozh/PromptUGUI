# `<Btn>` 长按另做一件事（`longPress`）设计

**日期**: 2026-12-22
**状态**: 实施中（分支 `feat/btn-long-press`）
**承接**: [`2026-12-13-btn-hold-design.md`](2026-12-13-btn-hold-design.md)（长按确认 `hold`：状态机、作废信号、Submit 探针、cue 配对）。决策编号用 `LP-Dxx`。

**一句话**: `<Btn longPress="true">` 点一下照旧是 `OnClick`；按住满时长发 `OnLongPress`（手指还按着），结束它的那次松开不 click。按住期间没有填充、抖动、蓄力音，是一个藏起来的第二动作（切换模式、打开更多选项之类）。不写 `longPress` 的钮逐字不变。

**作用域**:

1. `Runtime/Controls/Btn.cs`：属性 `longPress`；C# `LongPress` / `OnLongPress`。
2. `Runtime/Controls/Internal/BtnHold.cs`：同一个驱动多一种模式（确认 / 长按），共用 `HoldGesture` 与 `HoldRegistry`。
3. `Runtime/Core/Lint/HoldSyntax.cs` / `HoldRules.cs` / `SfxRules.cs`：取值、两条新规则、新动作 `long-press`。
4. `Editor/XsdGenerator.cs`：`<Btn>` 的手写属性表加 `longPress`。
5. 文档：`authoring-promptugui-xml/reference/hold.md`（新一节）、主 `SKILL.md` 的 `<Btn>` 属性行、`sfx.md`、`navigation.md`、`drag-drop.md` / `reorder.md`；C# skill；`AGENTS.md` 路由表。

---

## 1. 背景与目标

想给一颗钮加一个不占地方的第二动作：点一下做主动作，长按切换它的模式（或者别的不常用的事）。今天只能在库外订 `OnState` 自己计时，而且没法让「长按之后的那次松开」不再 click——那一下是 uGUI 自己发的。`hold`（长按确认）已经有一整套按住计时、作废、Submit 的规则，长按只是按满之后做的事不同、松开得早的那一下照旧是 click。

**目标**：

- 不写 `longPress`（或写 `0`）的钮：行为、组件、开销与今天逐字一样。
- 短按照旧 click（`OnClick`、`click` cue、`deny`）；按满发 `OnLongPress` 与 `long-press` cue，结束它的那次松开不 click、不 deny。
- 指针、触摸、键盘 / 手柄 Submit 同一套规则；计时、作废与 `hold` 完全相同。
- 按住期间什么都不画、不响（藏起来的手势）。

---

## 2. 决策一览

| # | 决策 | 选择 | 理由 |
|---|---|---|---|
| LP-D1 | 取值 | 同 `hold`（HOLD-D1）：`true`（设置里的 `holdDuration`）· 时长（`0.6` / `0.6s` / `600ms`）· `false` / `none` / `0` / 空（关）。别的写法是 `PUI-LONGPRESS-VALUE` | 两个都是「按住多久」，一个缺省时长就够 |
| LP-D2 | 运行期改时长 | `longPress` **不是** runtime-owned：`<Btn>` 的 runtime-owned 属性只有一个，已经是 `hold`（HOLD-D2）。C# 可以写 `LongPress`，但 XML 写了 `longPress` 时 ReSolve 会回放声明值 | 每个控件只登记一个 runtime-owned 属性。由 XML / 变体驱动，或者 XML 不写、只由 C# 写，都没问题；文档写明 |
| LP-D3 | 手势 | 与 `hold` 同一套（`HoldGesture` + `HoldRegistry`）：只有「按下时可点、空闲」的那一按开始；划出钮外结束；结束后锁到真正松开；作废条件、ReSolve、列表推送、时钟、多指都同 HOLD-D4…D10、D23 | 一套规则，一份实现 |
| LP-D4 | 短按 | 没按满就松开 = 普通钮的松开：click / deny 由 uGUI 照旧判（指针在钮上、没变成拖动才 click） | 主动作不能因为加了长按而变样 |
| LP-D5 | 按满 | 那一刻（手指还按着）：cue `long-press` → `OnLongPress`。这一按的松开不 click、不 deny（哪怕钮被 `OnLongPress` 的处理置灰了） | 同 HOLD-D13 / D14 的顺序与理由：cue 先于控件自己的事件 |
| LP-D6 | 没按满就结束（划出、作废） | 不发 `OnLongPress`；松开照普通钮的规则（uGUI 判 click） | 作废只说明「这一按不是长按」，不该吞掉一次本来会成立的点击 |
| LP-D7 | 表现 | 按住期间不画、不抖、不报 cue；`OnHold` / `HoldProgress` 保持 0，`holding` / `hold-*` 触发不动 | 这是藏起来的手势：每次点一下都闪一下填充、响一下蓄力音就不是藏了。要反馈的作者订 `OnLongPress` 或配 `long-press` 的声音 |
| LP-D8 | 音效 | 新动作 `long-press`（缺省键 `btn.long-press`）。只在按满时报一次，没有配对的结束 cue；短按照旧 `click` / `deny`。`sfx="none"` 与裸键同 `hold` 的三个动作一样覆盖它 | 一次用户操作一个 cue |
| LP-D9 | Submit | 长按钮的 Submit 不在按下时 click：按住期间维持 Pressed（同 HOLD-D21 的探针），满时长 → 长按；早于时长抬起 → click（报 `click`，算一次用户操作）；焦点移走 → 作废、什么都不发。读不到 Submit 的抬起（没有探针、输入模块不认识）→ 照普通钮当场 click，告警一次 | 读不到抬起时长按不可用，但主动作必须照旧可用（`hold` 那边是不开始，因为它没有别的动作） |
| LP-D10 | 与 `hold` 同写 | `hold` 优先（这一按归长按确认），`longPress` 不生效；lint `PUI-LONGPRESS-HOLD`，运行期告警一次 | 两者都要吞掉松开那一下，语义冲突 |
| LP-D11 | 与拖放 / 重排 | 同 HOLD-D22：按在长按钮上不触发外层的长按拿起；同一元素同时有 `longPress` 与 `drag=` 报 `PUI-HOLD-DRAG`（消息写明是哪个属性） | 同一个理由，同一条规则 |
| LP-D12 | 不做 | 按住连发；XML 触发（`on="long-press"`）；进度 API；`<Tab>` / `<Toggle>` 等的长按；无障碍的「长按改右键 / 双击」 | v1 只做一颗钮上的第二动作 |

---

## 3. XML 形态

```xml
<!-- 点一下 = OnClick；按住 0.5 秒 = OnLongPress -->
<Btn id="go" longPress="0.5">Go</Btn>
<!-- 项目缺省时长（PromptUGUISettings.holdDuration） -->
<Btn id="go" longPress="true">Go</Btn>
```

---

## 4. 状态机

不新写状态机：`BtnHold` 多一个模式，`Hold` 仍是「这一按要按多久」，模式决定按满与结束时做什么。

| 事件 | 确认模式（`hold`，不变） | 长按模式（`longPress`） |
|---|---|---|
| 开始 | cue `hold`、`holding`、填充 / 抖动 | 只登记逐帧推进；Submit 开始时维持 Pressed |
| 推进 | `OnHold`、填充、抖动 | 无 |
| 按满 | cue `hold-done` → `OnHold(1)` → click | cue `long-press` → `OnLongPress`；记下这一指，吞掉它的 click |
| 没按满结束 | cue `hold-cancel` → `OnHold(0)`；松开不 click | 无；指针的松开照 uGUI，Submit 的短按（抬起时还在计时）→ 报 `click` 并 click |
| 松开后的 click | 一律吞掉，按下时就灰的那一按 deny | 只吞按满过的那一指；其余走普通路径 |

- 新的一按开始前清掉这一指上次「按满」的记号（按满后在钮外松开时 uGUI 不发 click，记号会留下来）。
- 模式或时长在计时中被改 → 作废（同 HOLD-D7 的「`Hold` 被改」）。
- `HoldRegistry.PressIsOnHoldButton` 照旧看 `Hold > 0`，长按模式的钮因此同样不让外层拿起（LP-D11）。

---

## 5. C# API

- `float Btn.LongPress { get; set; }`：秒，0 = 关；负数与 NaN 当 0。写入影响下一按，计时中的那一按作废。
- `Observable<Unit> Btn.OnLongPress`：按满时发（LP-D5）。
- `Btn.DefaultHold` 同时是 `longPress="true"` 的时长。

---

## 6. Lint

| 码 | 什么时候 |
|---|---|
| `PUI-LONGPRESS-VALUE` | `longPress`（行内、`class=` 带来的、变体）不是 LP-D1 的写法 |
| `PUI-LONGPRESS-HOLD` | 一颗 `<Btn>` 同时声明了非 0 的 `hold` 与 `longPress` |
| `PUI-HOLD-DRAG` | 扩到 `longPress`：同一元素同时有 `longPress` 与 `drag=` |

---

## 7. 测试计划（Red 先行）

- `BtnLongPressTests`：短按 click 一次、报 `click`；按满在松开前发一次 `OnLongPress`、报 `long-press`、松开不 click；按满后被置灰再松开不 deny；按下时就灰的那一按照旧 deny、不发长按；划出后在钮外松开什么都不发；`OnHold` 保持 0、不建填充层；`longPress="true"` 用 `DefaultHold`；C# 打开 / 关闭 `LongPress`；`hold` 与 `longPress` 同写时 `hold` 优先；一按按满在钮外松开后，下一次短按照旧 click。
- Submit：抬起得早 → click 并报 `click`；按满 → 长按、抬起不 click；焦点移走 → 什么都不发；读不到抬起 → 当场 click、告警一次。
- 拖放：重排行里的长按钮，按在它上面不拿起。
- `HoldRulesTests`：`PUI-LONGPRESS-VALUE`、`PUI-LONGPRESS-HOLD`、`longPress` + `drag=` 的 `PUI-HOLD-DRAG`；`SfxRules` 在 `<Btn>` 上认 `long-press`。
- `XsdGeneratorTests`：`longPress` 出现。

---

## 8. 文档同步（同一 PR，英文）

- `reference/hold.md`：新一节「Long press (`longPress`)」：取值、短按 / 按满 / 作废、Submit、音效、与 `hold` 同写、lint 码、C# API。
- 主 `SKILL.md` 的 `<Btn>` 属性行；`sfx.md` 动作表；`navigation.md` 的 Submit；`drag-drop.md` / `reorder.md` 的让位一句。
- C# skill：Hold 小节加 `LongPress` / `OnLongPress`，速查表。
- `AGENTS.md` 路由表：`hold.md` 那一项写上 `longPress`。

---

## 9. 实施记录

- **结构**：没有新状态机。`BtnHold` 多一个 `Mode`（`HoldMode.Confirm` / `LongPress`），`Hold` 仍是这一按要按多久；`Btn.ConfigureHoldDriver` 按
  `hold` 优先、否则 `longPress` 配置它（两个都开时告警一次 `PUI-LONGPRESS-HOLD`）。每一轮记下开始时的模式（`_startedMode`），模式或时长在计时中被改就作废。
- **吞掉的 click**：按满的那一指记进 `_longPressed`，`TryHoldClick` 见到就吞（不 click、不 deny）；同一指再按下时先清掉（按满后在钮外松开时 uGUI 不发 click）。
  长按模式的按下不进 `_holdPresses`，没按满的松开走普通钮的 click / deny。
- **Submit**：`TryLongPressSubmit`；没按满就抬起（`HoldEnd.Short`）在 `OnEnded` 里补报 `click` 再 `ClickAsUser`。读不到抬起时返回 false，交给普通钮的
  Submit 当场 click，告警一次（`HoldRegistry.WarnUnreadableLongPressSubmit`）。
- **不显示**：长按模式下 `IsHolding` 恒假、`Progress` 恒 0，所以 `holding` / `hold-*` 触发、`OnHold`、填充层都不动；开始、结束都不报 cue。
- **验证**：新增 `BtnLongPressTests`（12）、`BtnLongPressSubmitTests`（4）、`BtnHoldDragTests` 一条、`HoldRulesTests` 五条、`XsdGeneratorTests` 一句。
  hold 的全部测试类照旧通过。EditMode + EditorOnly 全量 7338 条里 7334 通过；4 条失败都是 `ClipRectRenderTests` 的 `fx` 行（`<Image blur>` 的裁剪边），
  把本分支的改动全部 stash 掉在同一宿主里重跑同样失败，与本功能无关。`dotnet format whitespace` / `style` 干净，UIXmlLint CLI 编进新规则、
  `Runtime/Resources/` 无问题。未做：PlayMode 用例、UI Preview 里的人工目测。
