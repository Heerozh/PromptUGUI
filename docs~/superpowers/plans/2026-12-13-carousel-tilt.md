# `<Carousel>` 斜卡 —— 实施计划

> spec：`docs~/superpowers/specs/2026-12-13-carousel-tilt-design.md`（TILT-D1…D20）。分支 `feat/carousel-tilt`。
> 每个任务：先写会红的测试 → 实现 → 宿主工程里经 Unity MCP 跑绿 → `dotnet format --verify-no-changes --severity warn` →
> 提交。跑完测试看一眼宿主工程的 `git status`（自动同步可能改到宿主的 SpriteSet，开始时干净的就恢复）。

## Task 0 —— spec + plan

提交 spec 与本文。

## Task 1 —— 列表语法（纯 C#）

测试（红）：`Tests/EditMode/Core/EdgeCurveSyntaxTests.cs`

- `TryParse`：`"0.8"` → [0.8]；`" 45 , 60 "` → [45, 60]；`""` / null → 空（= 默认）；`"45,"`、`"a"`、`"45,,60"` → false + 错误信息。
- `Evaluate(values, identity, t)`：`k=1` 时 `t=0.5` 插值、`t=2` 保持 v1；`k=2` 时 `t=1.5` 插值、`t=3` 外推；`t≤0` = identity；空列表 = identity。

实现：`Runtime/Core/Parser/EdgeCurveSyntax.cs`（不引用 UnityEngine）。

## Task 2 —— 几何（`CarouselTiltMath`）

测试（红）：`Tests/EditMode/Controls/CarouselTiltMathTests.cs`

- `Project` / `Unproject` 往返；`α=0` 恒等；近侧边放大倍数 = `d/(d − W/2·sin α)`；正角时 +x 边更高。
- `Halves`：`θ=0` 时内外都 = `sc·W/2`；正角外侧 > 内侧；负角相反。
- `GapPosition`：`X(0)=0`、`X(1)=L(0)`、整数格处连续、单调；`L` 下限。
- `GridSize`：`θm=0` → 1×1；角度 / 卡尺寸 / σ 增大时格数不减；上限 48×32。
- `WrapFade`：`n<3` 恒 1；`n=5` 时 `t=2` → 1、`t=2.25` → 0.5、`t=2.5` → 0。

实现：`Runtime/Controls/Internal/CarouselTiltMath.cs`。

## Task 3 —— 属性与排位（不含渲染）

测试（红）：`Tests/EditMode/Controls/CarouselTiltLayoutTests.cs`

- 不写新属性：兄弟次序 = 序号，缩放 / 透明同今天，卡上没有 `CardTilt`。
- `edgeScale='0.84,0.78'`：`|off|=2` 卡缩放 0.78、`|off|=3` 外推 0.72；单值 `'0.8'` 时 `|off|=2` 仍 0.8（现有测试保持）。
- `edgeAlpha` 列表同理；`fill='true'` 时一律 1。
- `gap='24'`：卡位置 = `CarouselTiltMath.GapPosition`；拖动 `L(0)` 本地位移 = 翻一页（`ScrollForTests` 走满 1）。
- `spacing='-50'` 生效；`spacing='-1000'` 步距下限 `0.1×卡宽`、无 NaN。
- 可能重叠才排序：`spacing='-50'` 时焦点卡是最后一个兄弟；默认不动；变体切回恢复次序；`CardAt(i)` 始终是第 i 张。
- loop 交界淡出：`n=5`、`gap` 时 `|off|∈(2,2.5)` 的卡透明 < 1，静止 `|off|=2` 为 1；`n=2` 不淡出；旧配置不淡出。
- 变体只在 portrait 写 `edgeAngle` → 切回后角度复位（`OnBeforeApply` 复位）。

实现：`Carousel`（新 `[UIAttr]`、`OnBeforeApply` / `OnAfterApply` 汇总成 `CarouselTiltConfig` 下发、`CardAt`、保留 float setter）、
`CarouselView`（曲线求值、`gap` 排位、拖动步距、重叠排序、交界淡出、负间距下限、每卡状态计算并交给 Task 6 的 `CardTilt`）。

## Task 4 —— 网格修饰器 `TiltMeshEffect`

测试（红）：`Tests/EditMode/Controls/TiltMeshEffectTests.cs`（直接构造 `VertexHelper` 调 `ModifyMesh`）

- 恒等状态：网格原样（顶点数、位置、颜色逐位相同）。
- 一个四边形、`α=45°`、3×2 格：输出 `(3+1)×(2+1)` 顶点、`3×2×2` 三角形；外侧边高于内侧边；上边各点共线。
- 九宫格（9 个四边形）共用格线：相邻块共享边上的顶点位置一致（无 T 型缝）。
- 非四边形（扇形三角）走兜底，仍投影。
- 亮度 0.5：rgb 减半、alpha 不变。
- 顺序：图形先挂 `TiltMeshEffect`（经 `CardTilt` 占位）后再由 `ColorApplier` 加渐变 → 渐变组件在透视之前。

实现：`Runtime/Controls/Internal/TiltMeshEffect.cs`。

## Task 5 —— TMP `TiltTextEffect`

测试（红）：`Tests/EditMode/Controls/TiltTextEffectTests.cs`

- 倾斜后 `textInfo.meshInfo[0].vertices` 已投影（外侧字高于内侧字）。
- 改角度：顶点变了，`OnPreRenderText` 次数不变（不重新生成）。
- 改文字：新文字仍是斜的。
- **改短文字（含中文回退字体子网格）：用不到的尾部顶点保持为零**（回归 TILT-D15）。
- 亮度 0.5：顶点色减半；禁用置灰 + 亮度 → 灰且减半；回到恒等 → 底色还原。

实现：`Runtime/Controls/Internal/TiltTextEffect.cs`。

## Task 6 —— `CardTilt` 与接入

测试（红）：`Tests/EditMode/Controls/CardTiltTests.cs`

- `edgeAngle='45'` 打开后：侧卡有 `CardTilt`，子树每个非 TMP 图形有 `TiltMeshEffect`（前面有占位的 `RotateFlipEffect` / `GradientTint`），TMP 有 `TiltTextEffect`，`TMP_SubMeshUI` 没有。
- 之后加进卡里的 `Image`：下一次 `Canvas.ForceUpdateCanvases()` 后有效果。
- 只挪子节点位置：效果的矩阵检查触发重建（脏标记）。
- 点击过滤：倾斜卡矩形内但轮廓外的屏幕点 → false；轮廓内 → true；恒等 → true。
- 程序化面板：倾斜时网格大于矩形（`BuildMeshForTests`），恒等时等于矩形。
- 变体切回 `edgeAngle='0'`：效果回到恒等、面板外扩撤掉。

实现：`Runtime/Controls/Internal/CardTilt.cs`、`ProceduralPanel.SetTiltPad`、`CarouselView` 下发状态。

## Task 7 —— Lint 与 XSD

测试（红）：`Tests/EditMode/Lint/CarouselRulesTests.cs`、`Tests/EditMode/Editor/XsdGeneratorTests.cs`

- `PUI-CAROUSEL-EDGE-VALUE`：`edgeAngle='95'`、`edgeScale='a'`、`edgeAlpha='1.5'`、`edgeDim='-0.1'`、`edgePerspective='0.4'` 报；合法值不报；variant 也查。
- `PUI-CAROUSEL-GAP-SPACING`：同时写才报。
- `PUI-CAROUSEL-TILT-CLIP`：倾斜轮播的静态卡里 `mask='rect'` / `<ScrollList>` / `<Markdown>` / `<InputField>` / `<Collapsible>` / `<Suggestions>` / `<Animation reveal=…>` 报；`mask='self'` 不报；`edgeAngle='0'` 或 `fill='true'` 不报；`itemTemplate` 模板体里的也报。
- XSD：`edgeAngle` / `edgePerspective` / `edgeDim` / `gap` 出现。

实现：`CarouselRules`（`EdgeValueCode`、`GapSpacingCode`、`TiltClipCode`、`CheckTiltClips`）、`IRWalker` 整屏遍历挂上。

## Task 8 —— PlayMode 与回归

- `Tests/PlayMode/Controls/CarouselTiltPlayTests.cs`：补间中逐帧采样侧卡一个图形的投影顶点，相邻帧位移有界、无跳变；TMP 同。
- 全量 EditMode / EditorOnly / PlayMode 回归（Linux 宿主上已知的 1 条 EditorOnly 失败不算）。
- `dotnet format`、`UIXmlLint Runtime/Resources/`。

## Task 9 —— 文档与验收

- `authoring-promptugui-xml`：`reference/controls-carousel.md` 新增「Tilted cards (coverflow)」小节与 lint 行；主 `SKILL.md` 的 `<Carousel>` 属性表补行。
- `scripting-promptugui-csharp`：`CardAt`。
- UI Preview 验收：35° 左右、封面图 + 文字 + 程序化面板的轮播，截图与拖动序列检查。
- spec 末尾补实施记录。
