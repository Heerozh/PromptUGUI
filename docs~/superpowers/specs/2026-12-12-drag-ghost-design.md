# 跟手图 `dragGhost` —— 原物不动，一张图跟手

> 状态：**已实施**（2026-12-12，实施记录见 §12）。**决策已对齐**（2026-12-12：§11 的 GH-D1…D12 全部按推荐）。分支 `feat/drag-ghost`，plan 见
> `docs~/superpowers/plans/2026-12-12-drag-ghost.md`。
> 需求来源：一个物品库（虚拟网格）里的卡片拖到列表外的落点上 —— 库里的东西拖出去之后**原物要留在原处**，跟手的只是
> 一张图（一般就是卡上的图标）。PC 宽屏（鼠标）为主，手机竖屏（触屏）同一份 XML。
> 相关：
> `2026-11-16-drag-drop-design.md`（P1「控件子树不能克隆」、方案 B / C / D / E、DND-D1「拖的是本体」、§14 把
> `dragGhost="Template"` 列为 v2 —— 本文换了形态：见 §3）、
> `2026-12-12-virtual-list-drag-design.md`（虚拟列表钉住源行 —— 跟手图模式照用）。

## 1. 问题

今天的拖放拖的是**本体**（DND-D1）：拿起时源出流、原地抬层、跟着手指走，原来的位置变空。物品库要的是复制语义：

1. 拖源上写一个开关，指定源里的某个节点（一般是图标）当跟手的图。拿起时**原物留在原处**：不让出空位、不缩放、不压暗，
   但照样进入 lift 状态（描边之类由 XML 自己画）；
2. 跟手的图是那个节点在拿起那一刻的拷贝：只是画面、不接收点击，大小可以另外写；画在所有 Screen 之上，不被列表裁切；
3. 鼠标拖动时图跟着指针；触屏拖动时图在手指上方一点（免得被手指盖住），**落点按图的位置判**；
4. 放下时图飞进落点后消失；取消或被拒时图原地淡出，不飞回源；
5. 其余照旧：落点的 armed / over / deny、`OnLift` / `OnHover` / `OnEnd`、`DragData`、等确认时图停在落点上等结果、
   滚动容器里按住 0.4s 才拿起、虚拟列表里的源行；
6. lint：指定的节点必须在源里面。

## 2. 注意点（踩坑表）

| # | 坑 | 不处理的后果 | 本文的处理 |
|---|---|---|---|
| G1 | **控件子树不能克隆**（2026-11-16 P1）：`ProceduralPanel` / `FxImage` / `DecorPanel` / `GradientTint` / `RotateFlipEffect` / `GlassGroupPanel` 的参数都在非序列化私有字段里 | `<Frame>` 拷出来透明；`<Image>` 丢了 blur / glow / 渐变 / 旋转；按钮、拖源、落点标记被复制一份 | 只支持**一张图**：节点必须是 `<Image>` / `<Icon>` / `<RawImage>`；不克隆 GameObject，**新建**一张图，把这张图此刻显示用的状态逐项抄过去（§5.2）。字段是定的，测试逐项对得上 |
| G2 | **落地飞行重复**：今天被接受时，目标里那个同 kind 拖源（或 `e.Land(x)`）从松手处 FLIP 飞进去 | 图再飞一次 = 两个东西同时在飞 | 跟手图模式下**图就是落地动画**：飞到落点控件的位置、缩放到放得进它，然后消失；落点控件不再 FLIP（§5.4） |
| G3 | **触屏底边够不着**：图在手指上方偏移 d，命中按图心判 | 离屏幕底边不到 d 的目标，手指得在屏幕外才压得上去（底部快捷栏、回收站） | 偏移量取 min(标准偏移, 手指到屏幕底边的距离)：越靠底边，图越回到手指下（§5.3） |
| G4 | **图挡射线** | 图下面的目标永远测不到 | 图的抬层 Canvas 不加 `GraphicRaycaster`（同 2026-11-16 P5）；图的 Graphic 也不收射线 |
| G5 | **每个 Screen 是独立的根 Canvas、缩放系数各不相同** | 图挂到库自己的顶层 Canvas：换了缩放系数、相机、gamma、shader channel（2026-11-16 方案 E） | 图挂在**源所在 Screen 的根画布**下，自带一个与 `LiftLayer` 同配置的抬层 Canvas（`UI.Drag.SortingOrder`，复制 channel / gamma / sorting layer） |
| G6 | **祖先缩放**：节点在一个 `scale="0.8"` 的面板里 | 图比屏幕上看到的大 | 默认大小按节点此刻在屏幕上的大小（`lossyScale` 相对根画布） |
| G7 | **按下态 / 状态乘色**：拿起那一刻源正处于按下态（触屏长按 0.4s 期间一直是） | 按下变暗被拷进图里 | `*Modulate` 在 `CanvasRenderer` 上（`CanvasTint`），本来就不抄；先松开按下（`EndPress`）再建图 |
| G8 | **lift 挂钩画在图里**：`<Show on="lift">` 的描边在节点里面 | 描边被拷进图 | 建图在 lift 挂钩之前 |
| G9 | **虚拟列表回收源行**（2026-12-12-virtual-list-drag） | 源被重绑 = 释放 → 取消拖动；lift 状态落到别的项上 | 照样钉住源行。需求里的「源行被回收不影响图」实际做到的是「源行不被回收」，图本来也不依赖它 |
| G10 | **节点找不到 / 不是图片 / 未激活** | 拖了个空气 | 告警一次（每个拖源），这次退回拖本体 —— 与 `dragHandle` 找不到时「整块可拿」同一个思路 |
| G11 | **等确认期间结构变动**（推送、ReSolve） | 今天：放开停靠、源回家、仍在等 | 图不属于任何结构：照停，只有等待结束才淡出 |
| G12 | **图的寿命跨出会话**：飞行 / 淡出时会话已结束，新会话可能已经开始 | 两张图互相干扰；Screen 关了图还在动 | 每张图各管各的补间；挂在源 Screen 的根画布下，Screen 销毁时一起没；补间回调判空 |

## 3. 否决的方案

**A. 克隆节点子树（`Object.Instantiate`）。否决。** G1：要给库里每个绘制组件补一套「拷自己」的协议、再加守卫测试防新组件漏标。
需求要的是「一般就一个图标」，这个成本不值得；以后真要整块（图标 + 边框 + 数量）跟手，再按这条扩，`dragGhost` 的写法不用变。

**B. `dragGhost="Template"` + C# 在 `OnLift` 里绑图（2026-11-16 §14 的 v2 计划）。否决。** 每个用到的地方都要写几行 C#；
需求就是不要这一步。

**C. RenderTexture 快照。否决。** 同 2026-11-16 方案 D：Overlay 画布要另搭相机。

**D. 网格镜像**（拿起时把节点里每个 Graphic 生成的网格、材质抄下来，交给一个只会画的 Graphic）。**否决。** 要反射调
`OnPopulateMesh`、TMP 另走一条路、材质寿命自己管；对「一张图」来说是杀鸡用牛刀。

**E. 新建一个 `<Image>` 控件（走 `ScreenInstantiator`）。否决。** 要一个不属于任何 Screen 的控件，注册、ReSolve、Dispose
都得假装；运行期 C# 写进去的内容（sprite、颜色）还得另抄 —— 直接新建 Unity 组件、抄显示状态更短。

## 4. 作者面（XML）

| 属性 | 取值 | 默认 | 说明 |
|---|---|---|---|
| `dragGhost` | 源里一个节点的 id \| `none` | — | 拿起时原物留在原处，这个节点的一张拷贝跟手。节点必须是 `<Image>` / `<Icon>` / `<RawImage>`，可以是源自己（源本身就是一张图时）。`none` 关掉（给 Variant 用：`dragGhost.landscape="none"`） |
| `dragGhostSize` | `WxH` \| `auto` | `auto` = 节点拿起时在屏幕上的大小 | 图等比放进这个框（源 Screen 的画布单位）。只缩放，不重新排版。`auto` 给 Variant 退回默认用 |

- 两个都是 `Control` 基类上的 `[UIAttr]`，按 Variant 切换；进 `TemplateExpander.CommonAttrs`（模板调用能带上）、
  `VariantBaseRules`、XSD 的公共属性组。
- 写了 `dragGhost` 的拖源：不出流、不抬层、没有默认的 1.03 外观；`lift` / `drop` 挂钩照发 —— 「正在被拖」的样子由 XML 画：

```xml
<ScrollList id="bag" itemTemplate="BagCell" virtualize="true" columns="4" cellSize="80x96" spacing="4"/>
<Template name="BagCell">
  <Btn drag="item" dragGhost="icon" dragGhostSize="64x64">
    <Show on="lift"><Frame anchor="stretch" radius="8" borderWidth="2" borderColor="@accent"/></Show>
    <Image id="icon" anchor="top-stretch" height="64" margin="8"/>
    <Text id="name" anchor="bottom-stretch" height="20"/>
  </Btn>
</Template>
```

## 5. 行为

### 5.1 拿起

顺序（`DragSession.Begin`）：

1. 找节点：源自己的 id → 源；否则同 `dragHandle` 的查找（实例根的 `ScopedIds`，再逐层找子节点）。是 `Image` / `Icon` /
   `RawImage` 控件、`activeInHierarchy`、Graphic `enabled` —— 才用跟手图；否则告警一次、这次走今天的路（G10）。
2. 钉住虚拟列表的源行（照旧，G9）；**不**出流、**不**抬层。
3. 建 `DragInfo`；`EndPress`（松开按下，G7）。
4. **建图**（§5.2）—— 在 lift 挂钩之前（G8）。
5. `lift` 音效、`lift` 挂钩；**没有**默认外观（需求 1：不缩放）。暂停所在 `<Carousel>` 的 autoplay、武装、`OnLift`（照旧）。

### 5.2 图

一个新 GameObject，挂在源 Screen 的根画布下（G5），自带 Canvas（`LiftLayer.Raise`：overrideSorting、
`UI.Drag.SortingOrder`、channel / gamma / sorting layer 取自根画布，无 raycaster）和一个 `CanvasGroup`（淡出用）。

**抄什么**（拿起那一刻）：

| 节点 | 图的 Graphic | 抄的状态 |
|---|---|---|
| `<Image>` / `<Icon>`（`FxImage`） | `FxImage` | 正在显示的 sprite（`overrideSprite`）、`color`、`type`、`preserveAspect`、`fillCenter`、`fillMethod` / `fillAmount` / `fillClockwise` / `fillOrigin`、`pixelsPerUnitMultiplier`、`useSpriteMesh`；fx 参数（blur、glow、glow 颜色、intensity、`tint="linear"`、grayscale、空图不画）—— `FxImage.CopyLookFrom`，材质由图自己从缓存申请 |
| 别的 `Image` 子类 / 普通 `Image` | `Image` | 同上，外加非默认的 `material`（`ImageTint` 的共享材质） |
| `<RawImage>` | `RawImage` | `texture`、`uvRect`、`color`、非默认的 `material` |
| 节点上的 `RotateFlipEffect`（启用时） | 同款 | `Rotation` / `FlipX` / `FlipY`；加在 `GradientTint` 之前（网格效果按添加顺序跑，同 `RotateFlipApplier.ReserveSlot`） |
| 节点上的 `GradientTint`（启用时） | 同款 | `Spec` |
| 节点自己的 `CanvasGroup` | 图的 `CanvasGroup` | `alpha` |

**不抄**：子节点；按钮、拖源、落点标记等任何带逻辑的组件；`*Modulate`（`CanvasRenderer` 颜色）；祖先的透明度与裁切；动画
（图是拿起那一刻的静态画面，之后数据变了也不跟）。图的 Graphic `raycastTarget = false`。

**几何**：`sizeDelta` = 节点的 `rect.size`，pivot / 锚点在中心；大小全靠 `localScale`（等比）：

- 默认 s₀ = 节点 `lossyScale.x` ÷ 根画布 `lossyScale.x`（G6）；
- `dragGhostSize="W×H"`：s = min(W ÷ 宽, H ÷ 高)。

只缩放、不改 rect，所以九宫格边、glow 半径一起缩 —— 它是一张图。

### 5.3 跟手与命中点

**命中点 = 图的中心。** 悬停判定（`RaycastAll` 用一份位置改过的指针事件）、边缘自动滚动、`DragInfo.ScreenPosition` 都用它。

- **鼠标**（以及笔）：图心就在指针上，不保留按下时的抓取偏移。
- **触屏**（`LiftGesture.IsTouch`）：图心 = 手指 + (0, d)，d = min(图高的一半 + 5mm, 手指到屏幕底边的距离)（G3）。5mm 按
  `Screen.dpi` 换算像素（取不到时按 160dpi）；图高取目标大小（不是出现过渡中的大小）。
- **出现**：图从节点此刻的位置、原大小（s₀）出发，0.12s OutCubic 过渡到跟手位置与目标大小（s）；过渡中目标位置每帧重算。
  命中从第一帧起就按最终位置算。`dragDuration="0"` 或 `!isPlaying` → 直接到位。
- 每帧（全局 runner）与每个 `OnDrag` 都重新跟手、重测落点（同 2026-11-16 P20）。

### 5.4 松手

结构不用复位（源从没离开过）；先发事件、后动画的顺序照旧（2026-11-16 §7.6）。

- **被接受**（没有 `Reject`、没有 `Defer`）：
  - 落点控件 = `e.Land(…)` 指定的；没指定 → 目标子树里唯一一个 active、同 kind 的拖源（同今天）。
  - 有落点控件、且它在视野里（不在 `<ScrollList>` 视口外、不是被钉在窗口外的行 —— `SettleFlight.OutOfSight`）：图飞到它
    此刻的屏幕矩形（先让它的 LayoutGroup 重排一次，拿推送之后的位置），缩放到**放得进**它（等比，可放大）。
  - 否则飞到目标的中心，缩小到放得进目标（等比，**不放大** —— 整块面板当落点时图不该变成面板那么大）。
  - 飞行 `dragDuration`，OutCubic；到位即销毁。**落点控件不 FLIP**（G2）；`e.Fly` 追加的飞行照旧；目标 `receive`、源 `drop`、
    `OnEnd(Dropped)` 照旧。
- **没有目标 / 在 denied 目标上 / `Reject()`**：图原地淡出（`dragDuration`，线性），然后销毁；源不动；`OnEnd(Returned)`。
- **取消**（2026-11-16 §7.7 的全部来源：Esc、`UI.Drag.Cancel()`、推送到源所在列表、ReSolve、源被关掉 / 销毁、源 Screen 关闭、
  新层盖上来、系统取消触摸）：图原地淡出；源 `drop`、`OnEnd(Cancelled)` 照旧。
- 晚到的 `e.Land(x)`（结算之后才调）：跟手图模式下什么都不做 —— 图已经选好了去处。

### 5.5 等确认（`e.Defer()`）

- 停靠：图飞到目标中心（`dragDuration`，大小不变）停着；目标 `drop-pending`（照旧）。源本来就在原处，不出流。
- `Accept(apply)`：执行 `apply` → 同 §5.4「被接受」，从停靠处飞。目标已经没了（等待中被销毁）且也没有落点控件 → 淡出。
- `Reject()`、等待结束（超时、`UI.Drag.Cancel()`、源被销毁、源 Screen 开始关闭）：图原地淡出。
- 推送 / ReSolve 打断停靠（2026-11-16 DND-D20）：图照停（G11）；源本来就没出流，没什么要放开的。

### 5.6 图的寿命

- 每张图自己持有补间（位置、缩放、透明度）。会话结束（`Finish`）不等它：飞行 / 淡出期间新会话可以开始，两张图互不相干。
- 图挂在源 Screen 的根画布下：Screen 销毁时一起没；补间回调判空。
- 静态表 `s_live` 记着活着的图：`DragSession.ResetForTests` / 进入 Play（`SubsystemRegistration`）时全部销毁。

## 6. C# 面

没有新 API。文档与 XML 注释更新：

- `DragInfo.ScreenPosition`：落点判定用的那个点 —— 指针；写了 `dragGhost` 的触屏拖动是图的中心（往 3D 世界射线时，打到的就是
  用户看到的位置）。
- `DropEvent.Land`：跟手图模式下决定图飞去哪里（落点控件本身不飞）。
- `UI.Drag.IsDragging` / `IsPending` / 事件流的时机都不变；飞行 / 淡出期不属于会话（同今天的结算飞行）。

## 7. lint

| 代码 | 条件 | 哪一遍 |
|---|---|---|
| `PUI-DRAG-GHOST-ID`（新） | `dragGhost="x"`：拖源子树（含它自己）里没有 `id="x"`；或者有，但不是 `<Image>` / `<Icon>` / `<RawImage>` | 展开遍下结论；原样遍的子树里有模板调用时不判（同 `PUI-DRAG-HANDLE-ID`） |
| `PUI-DRAG-VALUE`（扩展） | `dragGhostSize` 不是 `WxH`（两个正数）或 `auto` | raw + expanded |

运行期：`dragGhostSize` 坏值在 setter 里告警并保留旧值；`dragGhost` 的问题在拿起时告警一次（§5.1）。

## 8. 实现地图

| 文件 | 改动 |
|---|---|
| `Runtime/Controls/Internal/DragGhost.cs`（新） | 选节点、建图（§5.2）、跟手与命中点（§5.3）、停靠 / 飞入 / 淡出（§5.4–5.5）、`s_live`、测试缝（`DpiForTests`、`MotionForTests`） |
| `Runtime/Controls/Internal/FxImage.cs` | `CopyLookFrom(FxImage)`：抄 fx 参数 |
| `Runtime/Controls/Internal/DragSession.cs` | `Begin` 分叉；`Follow` / `UpdateHover` / `TopHit` / `AutoScroll` 用命中点；`Settle` / `Park` / `LetGoOfPark` / `CancelDrag` / `EndPending` 的跟手图分支；`LandLate` 跳过 |
| `Runtime/Controls/Internal/SettleFlight.cs` | `OutOfSight` 改 internal，给图复用 |
| `Runtime/Controls/Internal/DragSource.cs` | 告警一次的标记 |
| `Runtime/Controls/Control.cs` | `dragGhost` / `dragGhostSize` 两个 `[UIAttr]` |
| `Runtime/Controls/DragInfo.cs` | `ScreenPosition` / `Land` 的注释；`DropEvent.GhostMode`（internal） |
| `Runtime/Core/Lint/DragDropRules.cs` | `GhostCode`、`CheckGhost`、`TryParseGhostSize`、`Attributes` |
| `Runtime/Core/Lint/IRWalker.cs` | 调 `CheckGhost` |
| `Runtime/Core/Lint/VariantBaseRules.cs`、`Runtime/Core/Template/TemplateExpander.cs`、`Editor/XsdGenerator.cs` | 两个属性名 |

`Core/Lint` 的改动保持纯 C#。

## 9. 测试（Red 先行）

EditMode（`Tests/EditMode/Controls/DragGhostTests.cs`，沿用 `DragDropTestBase`）：

1. **属性**：`dragGhost` / `dragGhostSize` 解析；坏的 `dragGhostSize` 告警并保留旧值；`dragGhost.<variant>="none"` 关掉。
2. **拿起**：源位置、缩放不变，没有 placeholder、没有抬层 Canvas；图在源 Screen 的根画布下，有 overrideSorting 4000 的
   Canvas、没有 `GraphicRaycaster`；`<Show on="lift">` 显示；`OnLift` 的 `Data` 照旧。
3. **抄图**：sprite / color / type / preserveAspect；fx 参数；旋转翻转；渐变；节点自己的 alpha；`RawImage` 的 texture /
   uvRect / color；`*Modulate` 不抄；子节点不抄；`raycastTarget` 为 false。
4. **大小**：祖先 `scale` 算进去；`dragGhostSize` 等比放进框。
5. **跟手**：鼠标图心在指针上；触屏图心在手指上方「半高 + 5mm」；手指贴近底边时偏移收到「手指到底边的距离」；
   `HitTestForTests` 收到的是命中点；`UI.Drag.Current.ScreenPosition` 是命中点。
6. **松手**：被接受 → 图飞向落点控件（`MotionForTests` 记下目标矩形）、落点控件没被 FLIP、`receive` 照发、图销毁；没有
   落点控件 → 飞向目标中心、不放大；没有目标 / denied / `Reject` / Esc / `Cancel()` → 淡出；源一直不动。
7. **等确认**：停靠在目标中心；`Accept` → 飞入；`Reject` / 超时 → 淡出；等待中推送源所在列表 → 图照停。
8. **退回**：节点找不到 / 不是图片 / 未激活 → 告警一次、这次拖本体（有 placeholder）。
9. **虚拟列表**：跟手图模式拖起一行里的图标、拖动中把源行滚出窗口再滚回 → 图在、行没被回收、`OnDrop` 拿到拿起时的数据。

lint（`DragDropRulesTests`）：在里面 / 不在 / 不是图片 / 源自己是 `<Icon>` / 模板调用里的原样遍不误报；`dragGhostSize` 坏值。
XSD（`XsdGeneratorTests`）：两个属性在公共属性组里。

PlayMode（`Tests/PlayMode/Controls/DragGhostPlayTests.cs`）：出现过渡从节点原位到指针；被接受的飞行真的在 `dragDuration`
内移向落点、结束后图没了；淡出的 alpha 递减到 0 后图没了。

## 10. 文档

- XML skill `reference/drag-drop.md`：新小节 **A picture that follows (`dragGhost`)**；属性表两行；lint 表一行；「Not in v1」
  去掉 `dragGhost`（「整块跟手」留在那里）。主 `SKILL.md` 的 `drag` 行提一句。
- C# skill：**Drag and drop** 小节里 `ScreenPosition` 与 `Land` 的跟手图语义；速查表。
- `2026-11-16-drag-drop-design.md`：方案 B / C、DND-D1 的备选列、§14 的 `dragGhost="Template"` 行指向本文。

## 11. 决策表

| # | 决策 | 理由 | 备选 |
|---|---|---|---|
| GH-D1 | 只支持一张图：`<Image>` / `<Icon>` / `<RawImage>`；新建一张图抄显示状态 | 需求「一般就一个图标」；绕开 P1，字段是定的 | 克隆子树（§3-A）、模板 + C#（§3-B） |
| GH-D2 | 图挂在源 Screen 的根画布下，自带抬层 Canvas | 缩放系数、相机、channel 都对（2026-11-16 方案 E 的理由） | 库自己的顶层 Canvas |
| GH-D3 | 原物不出流、不抬层、无默认外观；`lift` / `drop` 挂钩照发；虚拟列表源行照钉 | 需求 1；钉行让 lift 状态留在对的那一项上 | 不钉、允许回收（回收即释放 → 取消） |
| GH-D4 | 命中点 = 图心；鼠标图心在指针上；触屏图心在手指上方半高 + 5mm，偏移不超过手指到底边的距离；`ScreenPosition` / 自动滚动跟着用 | 需求 3「按图的位置判」；底边仍能放到 | 固定偏移（底边一条够不着）；按手指判（与需求相反） |
| GH-D5 | 默认大小 = 节点此刻在屏幕上的大小；`dragGhostSize` 等比放进框；只缩放不改 rect | 它是一张图 | 改 rect（九宫格边变比例） |
| GH-D6 | 出现：0.12s 从节点原位滑到跟手位置；命中按最终位置 | 视觉连续；判定不抖 | 直接出现在指针处 |
| GH-D7 | 被接受：图飞进落点控件（放得进它）或目标中心（不放大），到位销毁；落点控件不 FLIP | 只有一个东西在飞；「飞进落点后消失」 | 两者都飞；图消失、落点控件 FLIP |
| GH-D8 | 未接受 / 被拒 / 取消：原地淡出 `dragDuration` | 需求 4：不飞回源 | 瞬间消失 |
| GH-D9 | 等确认：图停在目标中心；推送 / ReSolve 不动它 | 图不属于任何结构 | 放开停靠即淡出 |
| GH-D10 | 节点不可用：告警一次，这次拖本体 | 与 `dragHandle` 的退路一致；拖动照样能完成 | 拖一个看不见的东西 |
| GH-D11 | lint `PUI-DRAG-GHOST-ID`（不在源里 / 不是图片）；`dragGhostSize` 归 `PUI-DRAG-VALUE` | 需求 6；照 `PUI-DRAG-HANDLE-ID` 的做法 | — |
| GH-D12 | 不抄子节点、`*Modulate`、祖先透明度与裁切、动画 | 「拿起那一刻的一张图」；按下变暗不该进图 | 把祖先效果算进来 |

## 12. 实施记录（2026-12-12）

与上文的出入：

1. **`dragGhostSize` 多了 `auto`**：Variant 要能退回默认大小（`dragGhostSize.portrait="48x48"` 之外的变体写 `auto`）。§4、§7 已同步。
2. **找节点在 `Begin` 开头**（决定走哪条路：拿本体还是建图），**建图在 `EndPress` 之后**（§5.1 原样）。节点不在任何画布下
   归进「没在显示」那条退路 —— 活着的控件不会这样，只是让建图不可能失败。
3. **命中点的射线**：命中点不是指针位置时（触屏），用一份探针 `PointerEventData`（同一个 EventSystem，抄 `pointerId` /
   `displayIndex`）问同一个 `RaycastAll`；鼠标与没有图的拖动仍用指针自己的事件，行为不变。
4. **`SettleFlight.OutOfSight` 改 internal**：落点控件在 `<ScrollList>` 视口外（或是被钉在窗口外的行）时，图改飞目标。
5. **测试缝**：`DragGhost.MotionForTests` 报的是图在动作结束时的矩形（中心 + 大小），所以「飞进目标不放大」「飞进落点控件
   放大到它的大小」能在 EditMode（动画瞬间完成）里断言；`DragGhost.DpiForTests` 顶替 `Screen.dpi`；`DragSession.Ghost`
   给测试看当前的图。
6. 拿起时不复制 `CanvasRenderer` 颜色，所以按下的 `<Btn>` 给里面图标乘的暗色（`*Modulate`）不会进图 —— 测试直接验了这一条。

验证：

- EditMode 6328 / 6328（新增 46：lint 9、属性 4、图 12、会话 8、松手与等确认 12、虚拟列表 1）。
- EditorOnly 509 / 510：失败的是一条按 Windows 盘符写的路径夹具，Linux 上必然失败，与本改动无关。
- PlayMode 377 / 379（新增 4：出现过渡、触屏真实射线、飞入、淡出）：失败的两条 `I18nFontSwapTests` 在 main 上同样失败，
  与本改动无关。
- 只跑了测试，还没有在真实界面里试拖。
