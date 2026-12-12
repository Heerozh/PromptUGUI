# 跟手图 `dragGhost` —— 实施计划

> spec：`docs~/superpowers/specs/2026-12-12-drag-ghost-design.md`（GH-D1…D12）。分支 `feat/drag-ghost`。
> 每个任务：先写会红的测试 → 实现 → 宿主工程里经 Unity MCP 跑绿 → `dotnet format --verify-no-changes --severity warn` →
> 提交。跑完测试看一眼宿主工程的 `git status`。

## Task 0 —— spec + plan

提交 spec 与本文。

## Task 1 —— 属性与 lint

测试（红）：

- `Tests/EditMode/Lint/DragDropRulesTests.cs`：`PUI-DRAG-GHOST-ID` —— 图标在源里面不报；id 不存在报；id 指向 `<Frame>` / `<Text>` 报；
  源自己是 `<Icon id='x' drag='u' dragGhost='x'>` 不报；子树里有模板调用时原样遍不判、展开遍判；`dragGhost='none'` 不判；
  `dragGhostSize='64x64'` 不报，`'64'` / `'0x10'` / `'big'` 报 `PUI-DRAG-VALUE`（base 与 variant）。
- `Tests/EditMode/Controls/DragDropAttributeTests.cs`：`dragGhost` / `dragGhostSize` 读进 `Control`；坏的 `dragGhostSize` 告警、保留旧值；
  模板调用 `<Cell drag='u' dragGhost='icon'/>` 不报 unknown attribute。
- `Tests/EditMode/Editor/XsdGeneratorTests.cs`：两个属性名进公共属性组。

实现：`DragDropRules`（`GhostCode`、`TryParseGhostSize`、`CheckGhost`、`CheckValues` 扩展、`Attributes`）、`IRWalker` 调
`CheckGhost`、`Control` 两个 `[UIAttr]`（`DragGhost` / `DragGhostSize` internal 只读）、`TemplateExpander.CommonAttrs`、
`VariantBaseRules`、`XsdGenerator._commonAttrNames`。

## Task 2 —— 图本身（`DragGhost` 建图）

测试（红，`Tests/EditMode/Controls/DragGhostTests.cs` 的「抄图 / 大小 / 层」部分，直接调 `DragGhost.Resolve` / `Create`）：

- `<Image>`：sprite、color、type、preserveAspect、fill*、pixelsPerUnitMultiplier；fx（blur、glow、glowColor、intensity、tint linear、
  grayscale）；`rotation` / `flip`；渐变 `color`；节点自己的 `alpha`；`raycastTarget` false；子节点不抄；`*Modulate`（CanvasRenderer
  颜色）不抄。
- `<Icon>`、`<RawImage>`（texture、uvRect、color）。
- 层：父级是源 Screen 的根画布；Canvas overrideSorting、sortingOrder = `UI.Drag.SortingOrder`、没有 `GraphicRaycaster`。
- 大小：在 `scale='0.5'` 的父级里，图的屏幕大小 = 节点的屏幕大小；`dragGhostSize` 等比放进框。
- 选节点：源自己的 id、子节点 id、实例根 `ScopedIds`；不是图片 / 未激活 / 找不到 → 不可用并给出原因。

实现：`DragGhost.cs`（`Resolve`、`Create`、几何）、`FxImage.CopyLookFrom`。

## Task 3 —— 会话：拿起、跟手、命中点、退回

测试（红，`DragGhostTests.cs`）：

- 拿起：源不动（位置、缩放、没有 placeholder、没有抬层 Canvas）；图出现；`<Show on='lift'>` 显示；没有默认 1.03。
- 鼠标：图心在指针上；`HitTestForTests` 收到指针位置。
- 触屏（`pointerId: 0`，`DragGhost.DpiForTests`）：图心在手指上方「半高 + 5mm」；`HitTestForTests` 收到图心；
  `UI.Drag.Current.ScreenPosition` 是图心；手指在底边附近时偏移 = 手指 y。
- 退回：找不到 / 不是图片 / 未激活 → 告警一次（`LogAssert`）、placeholder 出现（拖本体）；第二次拿起不再告警。
- `dragGhost.landscape='none'` 之类的 Variant 关掉 → 拖本体。

实现：`DragSession.Begin` 分叉、`s_ghost` / `s_hitPoint`、`Follow`、`TopHit`（位置改过的探针事件）、`AutoScroll`、
`DragSource` 告警标记。

## Task 4 —— 会话：松手、等确认、取消

测试（红，`DragGhostTests.cs`，`DragGhost.MotionForTests` 记下每次动画的种类与目标矩形；EditMode 下动画瞬间完成）：

- 被接受：飞向目标里唯一的同 kind 拖源的矩形；`e.Land(x)` → 飞向 x；`e.Land(null)` / 没有 → 飞向目标中心且不放大；
  `SettleFlight.FlownForTests` 没收到落点控件；`receive` 照发；图销毁；源不动；`OnDrop.Data` 照旧。
- 没有目标 / denied / `Reject()` / Esc / `UI.Drag.Cancel()` / 推送到源所在列表 → 淡出；`OnEnd` 结果照旧。
- 等确认：停靠（飞向目标中心）；`Accept` → 飞入；`Reject` → 淡出；超时 → 淡出；等待中 ReSolve → 图还在。
- 晚到的 `Land` 不做事。
- 虚拟列表：拖动中源行滚出窗口再滚回，图在、`OnDrop` 拿到拿起时的数据。

实现：`Settle` / `Park` / `LetGoOfPark` / `CancelDrag` / `EndPending` / `Resolve` / `LandLate` 的分支；`DragGhost` 的
`Park` / `FlyInto` / `FadeOut`；`SettleFlight.OutOfSight` 改 internal；`ResetForTests` / `ResetStatics` 清 `s_live`。

## Task 5 —— PlayMode

`Tests/PlayMode/Controls/DragGhostPlayTests.cs`：出现过渡、被接受的飞行、淡出（真实时间、真实补间）。

## Task 6 —— 文档

XML skill `reference/drag-drop.md` + 主 `SKILL.md`；C# skill；旧 spec 的指针。文档里的 XML 示例抽出来跑一遍 UIXmlLint。

## Task 7 —— 收尾

全量回归（EditMode / EditorOnly / PlayMode）、spec 补实施记录、推送、开 PR。
