# `<Carousel>` 斜卡（coverflow 透视）设计

**日期**: 2026-12-13
**状态**: 已定稿，进入实施（分支 `feat/carousel-tilt`）
**承接**: [`2026-06-15-carousel-peek-mode-design.md`](2026-06-15-carousel-peek-mode-design.md)（peek 模式，CAR-D24…D32）。peek spec §9 把「3D / 旋转 coverflow」列为不做，本文把它扶正。决策编号用 `TILT-Dxx`。

**一句话**: `fill="false"` 时两侧的卡绕自己的竖直中线转过去，呈近大远小的梯形（默认外侧边靠近观众），越远越小、越暗、越斜；卡里的全部内容（图、程序化面板、TMP 文字、模板里嵌套的控件、之后才建或才改的东西）作为一张硬卡片一起斜。全部在 **Screen Space Overlay** 上成立：不加相机、不用 RenderTexture，做法是**顶点级假透视**。

**作用域**:

1. `Runtime/Controls/Carousel.cs`：新属性 `edgeAngle` / `edgePerspective` / `edgeDim` / `gap`；`edgeScale` / `edgeAlpha` 改为接受列表（C# 的 float 写法保留）；`spacing` 允许负值；新 C# 方法 `CardAt(int)`。
2. `Runtime/Controls/Internal/CarouselView.cs`：按 `|off|` 求每张卡的角度 / 缩放 / 透明 / 变暗；`gap` 累加排位与对应的拖动步距；重叠时的绘制顺序；loop 交界淡出。
3. 新内部类：`CarouselTiltMath`（投影、反投影、半宽、细分格数）、`CardTilt`（挂在卡根：发现图形、下发状态、点击过滤）、`TiltMeshEffect`（uGUI 图形的网格修饰器）、`TiltTextEffect`（TMP 文字）。
4. `Runtime/Core/Parser/EdgeCurveSyntax.cs`（纯 C#）：列表语法与求值，运行期与 lint 共用。
5. `Runtime/Controls/Internal/ProceduralPanel.cs`：倾斜时外扩 1.5px 抗锯齿边。
6. `Runtime/Core/Lint/CarouselRules.cs` + `IRWalker`：三条新规则（§9）。
7. XSD（反射生成）、`authoring-promptugui-xml`（`reference/controls-carousel.md` + 主文档属性表）、`scripting-promptugui-csharp`（`CardAt`）。

---

## 1. 背景与目标

「关卡 / 赛季 / 模式选择」常用 coverflow：居中卡正对观众，两侧卡绕竖轴转过去。peek 模式只有平移、`edgeScale`、`edgeAlpha`，做不出透视。

难点全在 Overlay：Overlay 画布用正交投影，`transform` 绕 Y 转只会水平压扁，没有近大远小；GPU 也不会做透视校正插值。所以只能在 CPU 上逐顶点做透视变换，再把三角形切细，压住仿射插值的折痕。

**目标**：

- `edgeAngle` 默认 `0` = 与今天逐字一样；`fill="true"` 时所有新属性无效（同其它 `edge*`）。
- 卡里一切图形一起斜：`Image` / `RawImage` / 程序化面板（含玻璃、雾）/ TMP（含回落字体与内联 sprite 的子网格）/ 嵌套控件；`BindItems` 重建的卡、之后才激活或才改的内容都算。
- 拖动和翻页补间逐帧跟随，平滑不闪；四条边是直的，图不折，字清楚。
- `|off| > 1` 的卡可以继续变小、变暗、变斜；`spacing` 允许负值，重叠时离中心近的画在上面。

**非目标**：真 3D（相机 / RenderTexture）；卡内 `RectMask2D` 跟着斜（§10）；竖向轮播；倒影 / 地板（由卡片模板自己拼）。

---

## 2. 决策一览

| # | 决策 | 选择 | 理由 |
|---|---|---|---|
| TILT-D1 | 实现手段 | 顶点级假透视：每个图形的网格逐顶点变换，不动 `transform` | Overlay 没有透视；动 transform 只会压扁，还会搅乱布局与点击 |
| TILT-D2 | 透视模型 | **每张卡各自**绕自己的竖直中线转，消失点在卡中心；视距 = `edgePerspective × 卡宽` | 位置 / 步距 / 缩放仍归现有属性管，每张卡的数学互不相干；用卡宽的倍数，换卡尺寸（变体）不用重调 |
| TILT-D3 | 角度插值 | 与 `edgeScale` 同一套：按 `|off|`，焦点卡 0，邻卡到设定值，拖动与补间逐帧跟着变 | 需求原话；与 CAR-D32 一致 |
| TILT-D4 | 正负号 | 正 = 外侧边靠近观众；负 = 内侧边靠近观众 | 外侧边靠近是更常见的写法，给正号 |
| TILT-D5 | 外侧边超出原高 | 照真 3D 超出，不归一 | 归一（只缩不放）会削弱近大远小；文档写明视口要留高度（§6.1） |
| TILT-D6 | `|off|>1` 的写法 | `edge*` 接受逗号列表：`edgeAngle="45,60"` 是第 1、2 张邻卡的值，更远沿最后一段外推再夹取；**单个值 = 今天的行为**（`|off|>1` 不再变化） | 不加开关属性；单值语义不变，现有 `<Carousel>` 与 CenteredSlideBox 逐字不变 |
| TILT-D7 | 变暗 | 新属性 `edgeDim`（rgb 乘数），走**顶点色** | `edgeAlpha` 是透明度，卡重叠时会透出后面那张；CanvasRenderer 颜色已被 `*Modulate` 与 ColorTint 过渡占用，不能复用 |
| TILT-D8 | 等可见空隙排位 | 新属性 `gap`：相邻两卡**投影轮廓**之间的空隙；写了就按投影宽度累加排位，覆盖 `spacing` | 卡越远越小越斜时，卡中心等距会让远处空隙越拉越大，五张卡放不进视口；常见效果图是恒定空隙 |
| TILT-D9 | 负间距 | `spacing` 允许负值，步距下限 `0.1 × 卡宽` | 需求「最好有」；下限保证拖动换算不除零、不反向 |
| TILT-D10 | 绘制顺序 | **只在卡可能重叠时**（`gap<0`、或不用 `gap` 时 `spacing<0`、或 `edgeScale` 任一值 `>1`）按 `|off|` 调兄弟次序，离中心近的在后；否则兄弟次序 = 卡序号 | 现有测试与调用方按 `Strip.GetChild(i)` 取卡；另加 `CardAt(i)` 给调用方一个不依赖次序的入口 |
| TILT-D11 | 拖动步距 | `gap` 排位时用「中心卡到第一张邻卡」的实际距离当步距 | 否则卡只走手指位移的一部分（实测约 82%），不跟手 |
| TILT-D12 | loop 交界 | 用了任一新特性时，`|off|` 在 `n/2 − 0.5 … n/2` 的卡淡出（`n ≥ 3`） | 卡少且远卡可见时，交界处那张卡会在屏内瞬移；只对新配置生效，旧配置逐字不变 |
| TILT-D13 | 细分 | 按**卡空间统一网格**切；四边形（uGUI 图片 / 程序化面板的常态）直接拆网格，其它网格退回逐线切三角形；格数按误差预算（0.35 设备像素）从卡尺寸、画布缩放、最大角、视距算出，运行中不随当前角度变 | 实测逐线切三角形每帧 11.5ms、四边形拆网格 0.8ms（§13）；统一网格避免九宫格相邻块的 T 型接缝；拓扑固定避免拖动中描边微抖 |
| TILT-D14 | 修饰器顺序 | 透视排在最后：挂 `TiltMeshEffect` 前先给 `RotateFlipEffect` / `GradientTint` 占位（禁用实例） | uGUI 按组件顺序跑修饰器；`GradientTint` 是懒加的，状态 / 变体切到渐变时才挂；沿用 `RotateFlipApplier.ReserveSlot` 的先例 |
| TILT-D15 | TMP | `TEXT_CHANGED` 时按 `vertexCount` 拷原始顶点与顶点色（基准），投影 / 变暗后 `UpdateVertexData`；之后角度或亮度变了从基准重写 + `UpdateVertexData` | TMP 不走 IMeshModifier；对 TMP 标脏不会重新生成；TMP 在 `OnPreRenderText` **之后**才清子网格尾部，整数组拷会让文字改短后旧字形复活（实测）；`TEXT_CHANGED` 在上传、所有 `OnPreRenderText` 回调（含禁用置灰）与 TMP 自己的几何排序之后，一个钩子同时给位置与颜色正确的基准；代价是重新生成时同一帧多上传一次 |
| TILT-D16 | 抗锯齿 | 倾斜时程序化面板外扩 1.5 设备像素 | 面板网格正好等于矩形时 SDF 边缘覆盖率 0.5，外半条抗锯齿带落在网格外，斜边成锯齿（实测）；发光外扩的面板本来就平滑 |
| TILT-D17 | 点击 | 卡根挂点击过滤：屏幕点反投影回卡空间，落在卡矩形外就不接 | 「没斜的矩形」配合 `gap` 排位，远卡可见部分会被上层邻卡的矩形抢走点击（实测约 29px）；反投影是两次乘除，开销可忽略 |
| TILT-D18 | 发现与跟随 | `CardTilt` 在 `Canvas.preWillRenderCanvases` 里：扫描新图形、比对「图形→卡」矩阵，变了才重算 | 只改位置不会让 uGUI 重建网格（`<Animation>` 的代理、按下偏移、卡内滚动、布局重排）；`preWillRenderCanvases` 在所有 LateUpdate 之后、画布重建之前 |
| TILT-D19 | 默认与零开销 | 角度为 0 且不变暗时不挂任何组件；挂上之后回到恒等就复位网格并闲置（不销毁） | 默认逐字一样；仓库「懒加、禁用不销毁」惯例 |
| TILT-D20 | 属性生命周期 | 新属性与改动的 `edgeScale` / `edgeAlpha` 每遍在 `OnBeforeApply` 复位，`OnAfterApply` 统一下发 | 变体只写在某个变体里的值切走后能复位（「算，不要锁存」） |

---

## 3. XML 形态

```xml
<Carousel id="modes" anchor="top-stretch" height="700" margin="80,0,_,0"
          fill="false" interval="0" loop="false"
          edgeAngle="45,60" edgePerspective="4"
          edgeScale="0.84,0.78" edgeDim="0.92,0.7"
          gap="24" itemTemplate="ModeCard" dots="bottom-center"/>
```

```xml
<Template name="ModeCard">
  <Param name="title" default=""/>
  <Frame size="560x520" color="#0B1A33" radius="18" borderWidth="2" borderColor="#9FD3FFAA" glow="10">
    <Frame anchor="stretch" margin="4,4,4,4" color="#FFFFFF" radius="15" mask="self" showMask="false">
      <RawImage id="cover" anchor="stretch"/>
    </Frame>
    <Text id="title" anchor="top-left" size="420x52" margin="112,_,_,36" fontSize="40">{{title}}</Text>
  </Frame>
</Template>
```

- 第 1 张邻卡 45°、缩放 0.84、亮度 0.92；第 2 张 60°、0.78、0.7；第 3 张沿最后一段外推（75°、0.72、0.48）。
- `gap="24"`：相邻卡投影轮廓之间留 24，远卡越小排得越紧。

---

## 4. 属性

| 属性 | 取值 | 默认 | 作用 |
|---|---|---|---|
| `edgeAngle` | 度；数或逗号列表 | `0` | 边卡转角。正 = 外侧边靠近观众。`|值| < 90`（运行期夹到 89） |
| `edgePerspective` | 浮点（卡宽的倍数） | `4` | 视距。越小透视越强；须 `> 0.5`（运行期夹到 0.55） |
| `edgeScale` | 数或逗号列表 | `1` | 原有；现在可写列表 |
| `edgeAlpha` | 数或逗号列表 | `1` | 原有；现在可写列表 |
| `edgeDim` | 数或逗号列表，0–1 | `1` | 边卡亮度（rgb 乘数，透明度不变） |
| `gap` | px | 不写 | 相邻两卡投影轮廓之间的空隙；写了就按投影宽度累加排位，`spacing` 失效。可为负（重叠） |
| `spacing` | px | `0` | 原有；现在可为负（重叠），步距下限 `0.1 × 卡宽` |

全部只在 `fill="false"` 时生效。

---

## 5. 曲线语义（`EdgeCurveSyntax`）

`v0` 是恒等值（角度 0，其余 1），`v1…vk` 是作者写的值，`t = |off|`：

- `t ≤ k`：过 `(0,v0) (1,v1) … (k,vk)` 的折线；
- `t > k`：`k = 1` 时保持 `v1`（= 今天 `Clamp01(|off|)` 的行为）；`k ≥ 2` 时沿最后一段外推 `vk + (vk − v(k−1))·(t − k)`；
- 再按通道夹取：角度 `[-89, 89]`，缩放 `≥ 0`，透明与亮度 `[0, 1]`。

语法：逗号分隔的浮点数，允许空白；空值 = 默认。写错时运行期告警并用默认值（lint `PUI-CAROUSEL-EDGE-VALUE`）。

---

## 6. 几何

### 6.1 投影（`CarouselTiltMath`）

卡空间以卡矩形中心为原点；`α = side · θ(t)`（右侧 `side = +1`，左侧 `-1`），`d = edgePerspective × 卡宽`：

```
s(x) = d / (d − x·sin α)
x' = x · cos α · s(x)
y' = y · s(x)
```

反投影（点击过滤）：`x = x'·d / (d·cos α + x'·sin α)`，`y = y'·(d − x·sin α) / d`。

近侧边高度是原高的 `d / (d − W/2·sin α)` 倍（`edgePerspective=4`、45° 时约 1.10）。**视口要比卡高出这一截**，否则外侧边上下被视口的 `RectMask2D` 裁平；`edgeScale` 小于 1 时会抵掉一部分。

### 6.2 排位

- 不写 `gap`：`x = off × 步距`，步距 = `max(卡宽 + spacing, 0.1 × 卡宽)`（`spacing ≥ 0` 时与今天一样）。
- 写了 `gap`：右侧第 `t` 格卡的投影半宽（含卡缩放 `sc(t)`）为
  `内侧 = sc·W/2·cos θ / (1 + W/2·sin θ / d)`，`外侧 = sc·W/2·cos θ / (1 − W/2·sin θ / d)`；
  相邻整数格的距离 `L(k) = 外侧(k) + gap + 内侧(k+1)`（下限 `0.05 × 卡宽`）；
  `X(t) = Σ_{j<⌊t⌋} L(j) + frac(t)·L(⌊t⌋)`，卡位于 `side · X(|off|)`。在 `[0,1]` 内 `X` 是线性的，斜率 `L(0)`。
- 拖动步距（TILT-D11）：`gap` 排位用 `L(0)`，否则用步距。

### 6.3 绘制顺序（TILT-D10）

可能重叠时按 `|off|` 从远到近排兄弟次序（相同距离按序号）；不可能重叠时把次序恢复成卡序号（变体切回也复位）。

### 6.4 loop 交界淡出（TILT-D12）

`loop` 且 `n ≥ 3` 且用了任一新特性（`edgeAngle ≠ 0`、写了 `gap`、`edgeDim` 不为 1、或任一 `edge*` 写成列表）时，透明度再乘 `clamp01((n/2 − t) / 0.5)`。

---

## 7. 渲染

### 7.1 组件

- `CardTilt`（卡根，`internal`，实现 `ICanvasRaycastFilter`）：持有本卡状态 `(α, d, 亮度, 格数)`；扫描子树里的 `Graphic`：TMP 文字挂 `TiltTextEffect`，`TMP_SubMeshUI` 跳过（几何归父文字），其余挂 `TiltMeshEffect`；在 `Canvas.preWillRenderCanvases` 里刷新（只在活跃时订阅）。
- `TiltMeshEffect : BaseMeshEffect`：读入网格 → 按卡空间网格细分 → 逐顶点投影 → 顶点色乘亮度。
- `TiltTextEffect`：见 7.4。

### 7.2 细分（TILT-D13）

格线在卡空间：`x = xMin + k·W/cols`，越出卡矩形的部分按同一步长延伸（发光外扩、伸出卡外的子节点）。

- **快速路径**：网格全是四边形（uGUI 顺序 BL、TL、TR、BR，三角形 0-1-2、2-3-0），且在卡空间轴对齐 → 每个四边形在穿过它的格线处双线性拆分，索引输出。
- **兜底**：其它网格（Filled 径向、紧致 sprite 网格、旋转过的图形）用 `MeshSlicer` 逐线切三角形。

格数（`e = 0.35` 设备像素；`σ` = Strip 处每卡单位多少设备像素 × `max(1, 最大缩放)`；`θm` = `edgeAngle` 列表里的最大绝对值）：

```
Δx = sqrt(4·d·e / (σ · max(cos θm · sin θm, 0.05)))     cols = clamp(ceil(W/Δx), 1, 48)
Δy = 4·d·e / (σ · sin θm · (W/cols))                     rows = clamp(ceil(H/Δy), 1, 32)
```

推导：`y' = y·s(x)` 的交叉二阶导约 `sin α / d`，单元内双线性误差约 `(sin α/d)·Δx·Δy/4`；`x'` 的二阶导约 `2·cos α·sin α/d`，误差约 `Δx²·cos α·sin α/(4d)`。`θm = 0` 时 1×1（不细分）。格数只随配置与画布尺寸变，拖动中不变。

TMP 字形四边形小，不细分。

### 7.3 修饰器顺序（TILT-D14）

挂 `TiltMeshEffect` 前，若图形上没有 `RotateFlipEffect` / `GradientTint`，先各挂一个禁用实例占位。`ColorApplier` / `RotateFlipApplier` 复用已有组件，于是渐变与翻转永远先于透视。作者用 C# 自己加的 mesh effect 不在保证之内（文档写明）。`FxImage` 的外扩在 `OnPopulateMesh` 里，天然最先。

### 7.4 TMP（TILT-D15）

- `TMPro_EventManager.TEXT_CHANGED_EVENT`（上传与所有回调之后）：按 `meshInfo[m].vertexCount` 拷顶点位置与顶点色作为基准，按当前状态投影 / 变暗，`UpdateVertexData`（同一帧，不闪）。禁用置灰改的是生成时的顶点色，取到的底色已经是灰的。
- 状态或「文字→卡」矩阵变了：从基准重写，`UpdateVertexData(Vertices / Colors32)`。从没斜过的文字第一次倾斜时，直接从当前 `meshInfo` 取基准（回到恒等时总会先写回基准，所以那时的数据就是生成时的）。
- 全局事件按对象过滤；只在状态非恒等且组件启用时订阅（TMP 启用时会标脏布局、重新生成，基准随之更新）；回调里不退订。

### 7.5 亮度

uGUI 图形在 `TiltMeshEffect` 里把顶点色 rgb 乘亮度（与 `Graphic.color`、`*Modulate`、CanvasGroup 都是乘法，互不覆盖）；TMP 见 7.4。

### 7.6 程序化面板外扩（TILT-D16）

`ProceduralPanel.SetTiltPad(localUnits)`：网格外扩 `max(glow, tiltPad)`，局部坐标随之外延（SDF 在外扩区只有抗锯齿带）。`CardTilt` 在 `α ≠ 0` 时给面板 1.5 设备像素对应的局部单位，回到 0 时撤掉。玻璃焊接组（`GlassGroupPanel`）与 `<Decor>` 本版不外扩（§10）。

### 7.7 发现与跟随（TILT-D18）

`preWillRenderCanvases` 里每个活跃的 `CardTilt`：

1. `GetComponentsInChildren<Graphic>(true)` 与缓存比对，新的挂效果、销毁的移除（`<Show>` / 变体 Add 块 / Markdown / 异步图 / TMP 子网格都在这里接住，不会有一帧没斜）；
2. 每个网格效果：状态或「图形→卡」矩阵变了 → `SetVerticesDirty`；
3. 每个文字效果：同上 → 重投影 + `UpdateVertexData`。

### 7.8 点击过滤（TILT-D17）

`IsRaycastLocationValid`：屏幕点 → 卡局部坐标 → 反投影 → 在卡矩形内（容差 0.5）才接。未倾斜时恒为 true。代价：倾斜时卡外伸出的部分（徽章、倒影）不接点击。

### 7.9 恒等与零开销（TILT-D19）

`α = 0` 且亮度 = 1 的卡不挂 `CardTilt`。已挂的回到恒等时：网格标脏一次（还原）、TMP 写回原始顶点与底色、面板外扩撤掉、退订刷新，组件保留。

---

## 8. C# API

- 新增 `IControl Carousel.CardAt(int index)`：按卡序号取卡（越界返回 null），不受绘制顺序影响。
- `edgeScale` / `edgeAlpha` 的 `[UIAttr]` 移到字符串属性 `EdgeScaleCurve` / `EdgeAlphaCurve`（`[UIAttr("edgeScale")]` / `[UIAttr("edgeAlpha")]`，列表）；原来的 `float EdgeScale` / `EdgeAlpha` setter 保留为 C# 便捷写法（单值，不再是 XML 属性）。
- 新属性对应的 C# setter：`EdgeAngle`（string）、`EdgePerspective`（float）、`EdgeDim`（string）、`Gap`（float）。
- 这些属性每遍应用开头复位（TILT-D20），C# 写入立即生效，但只到下一次 ReSolve。

---

## 9. Lint

| Code | 触发条件 | 级别 |
|---|---|---|
| `PUI-CAROUSEL-EDGE-VALUE` | `edgeAngle` / `edgeScale` / `edgeAlpha` / `edgeDim` 不是数或逗号列表；角度 `|值| ≥ 90`；缩放 `< 0`；透明 / 亮度不在 0–1；`edgePerspective ≤ 0.5`。base 与 variant 都查 | warning（运行期回退默认或夹取） |
| `PUI-CAROUSEL-GAP-SPACING` | 同时写了 `gap` 与 `spacing` | warning（`gap` 生效） |
| `PUI-CAROUSEL-TILT-CLIP` | `fill="false"` 且 `edgeAngle` 非 0（base 或任一变体）的轮播，卡里（静态子卡，或本文档声明的 `itemTemplate` 模板体）有矩形裁剪：`mask="rect"`、`<ScrollList>` / `<Markdown>` / `<InputField>` / 嵌套 `<Carousel>` 的视口、`<Collapsible>` 的主体、带 `reveal` 的 `<Animation>`（`<Suggestions>` 在 `<InputField>` 里，由后者覆盖） | warning |

`TILT-CLIP` 是整屏遍历（要带上模板），同 `DragDropRules.CheckContainers` 的串法；前两条是 CLI 专用的取值检查（`CheckEdgeValues`，同 `ScrollListRules.CheckReorderValues`：运行期 setter 用同样措辞告警并回退）。每遍复位的六个属性（`CarouselRules.PassResetAttributes`）不再触发 `PUI-VARIANT-NO-BASE`。

---

## 10. 已知限制（文档写明）

- **卡内的矩形裁剪不跟着斜**：`RectMask2D` 按没斜的轴对齐矩形裁，还按没斜的矩形剔除；倾斜的卡里用 `mask="self"`（模板遮罩跟着斜）。
- **模板遮罩与图片的边是硬边**：模板测试是二值的，图片网格的边没有抗锯齿；斜过来是阶梯。需要平滑的边就在上面盖一层程序化边框（带 `glow` 或倾斜外扩的面板是平滑的）。
- **Pixel 模式**（`scale-mode="pixel"`）不支持：`Canvas.pixelPerfect` 把顶点吸到整像素，PixelSnap 每帧挪文字，斜卡会抖。
- **`<Animation char-color>`**：LitMotion 的 TMP 动画器用自己拍的顶点快照覆盖位置，播放期间文字的倾斜停在拍快照那一刻。
- 按没斜的矩形工作的系统不跟着斜：手柄焦点框、教程聚光灯、Popover / Dropdown 的锚点定位、文字链接点击区。
- 玻璃焊接组与 `<Decor>` 不做倾斜外扩，斜边可能有轻微锯齿。
- 视口要给近侧边与倒影留高度（§6.1）。

---

## 11. 向后兼容

- 新属性默认值都是恒等；`edgeScale` / `edgeAlpha` 的单值语义不变；不写新属性时不挂任何组件，网格、兄弟次序、透明度与今天逐字一样（回归测试钉住）。
- `spacing` 负值以前被静默夹成 0，现在生效（只影响写了负值的作者）。
- `edgeScale` / `edgeAlpha` 的 XSD 类型由 `xs:float` 变为 `xs:string`（允许列表）。

---

## 12. 测试计划

EditMode：

- `EdgeCurveSyntaxTests`（纯）：解析（空白、空项、非法）、求值（单值夹取、列表折线、外推、`k=1` 不外推）。
- `CarouselTiltMathTests`：投影 / 反投影往返；近侧边放大倍数；半宽；`gap` 排位连续且 `X(1) = L(0)`；格数公式（`θm=0` → 1×1，单调）；交界淡出权重（`n<3` 不淡出）。
- `CarouselTiltTests`：
  - 不写新属性 → 没有 `CardTilt`、兄弟次序 = 序号、缩放与透明同今天；
  - `fill="true"` 时新属性无效；
  - 角度按侧取号、按 `|off|` 插值；列表外推；单值不外推；
  - `gap` 排位与拖动步距；负 `spacing` 的步距下限；
  - 重叠才排序，`CardAt` 不受影响，变体切回恢复次序；
  - 变体把 `edgeAngle` 切回 0 → 网格与文字还原、组件闲置；
  - loop 交界淡出（`n=5`），`n=2` 不淡出，旧配置不淡出。
- `TiltMeshEffectTests`：四边形拆网格（顶点数、外侧边更高、边是直线）；兜底路径；亮度乘顶点色；之后挂的渐变仍先于透视。
- `TiltTextEffectTests`：文字投影；改文字后重新斜；**文字改短后没有旧字形**；角度变化不触发重新生成；亮度与禁用置灰叠加。
- `CardTiltTests`：新图形被接住；只动位置也会重算；点击过滤（矩形内但轮廓外 → false）；程序化面板外扩（倾斜有、恒等无）。
- `CarouselRulesTests`：三条新规则（含 variant、模板体、`fill="true"` 不报 TILT-CLIP）。
- `XsdGeneratorTests`：新属性名出现。

PlayMode：补间中逐帧采样侧卡顶点位置，相邻帧连续、无跳变。

验收：UI Preview 里一个 `fill="false"`、35° 左右、卡里有封面图、文字、程序化面板的轮播，截图检查边直、图不折、字清楚，拖动序列连续。

---

## 13. 实测依据（spike）

在宿主工程里用一次性 spike 验证过（5 张卡、每张 6 个图形 + 7 段文字的测试界面，编辑器内）：

| 做法 | 每帧（拖动中） | 顶点数 |
|---|---|---|
| 不倾斜 | 0.09 ms | — |
| 倾斜、不细分 | 0.41 ms | 179 |
| 逐线切三角形（16×4） | 11.5 ms | 3.6 万 |
| 四边形拆网格（16×4） | 0.79 ms | 1.8 千 |
| 四边形拆网格（32×8） | 1.5 ms | 5.6 千 |

结论：投影本身便宜（35 段 TMP 0.05 ms），细分必须走四边形拆网格；不细分时网格线沿对角线折、圆是歪的；Overlay 与 Camera 模式渲染一致。实测同时证实了 TILT-D15（旧字形复活）、TILT-D16（无外扩时的半对比度锯齿）、TILT-D17（点击被邻卡抢走）、§6.1（视口裁平近侧边）与 TILT-D12（交界瞬移）。

---

## 14. 实施记录

- **ReSolve 后卡片塌到中心（既有问题，一并修复）**：首次构建按 DFS 后序应用属性（先子后父），ReSolve 却按 `_nodeMap` 的先父后子顺序——Carousel 在 `OnAfterApply` 里排好卡，随后每张卡自己的 anchor / margin 再把位置写回声明值，所有卡叠在中心，直到下一次翻页或尺寸变化。修法：`Control.OnScreenReSolved()`，`Screen.ReSolve` 在整屏（含 `BindItems` 动态子树）重新应用完之后对每个控件调用一次；Carousel 在里面重排。回归测试覆盖静态卡、fill 模式与绑定卡。
- **平面状态的比较**：视图给平面侧卡推的状态带真实视距，网格效果比较「画出来是否一样」（`CardTiltState.DrawsSame`：都平面时只比亮度），避免视距 / 格数这类不影响平面网格的字段触发重建。
- **TMP 基准改取 `TEXT_CHANGED`**（见 TILT-D15 / §7.4）。
- **验证**：全部 EditMode / EditorOnly / PlayMode 回归通过（EditorOnly 一条与本功能无关、在 Linux 宿主上主线同样失败的路径用例除外；PlayMode 一条 Input System 偶发报错重跑通过）。在宿主工程的 UI Preview 里按验收条件跑通：斜卡在 Overlay 与 Camera 两种画布下一致，网格边是直的、图不折、文字清楚并随卡倾斜，过渡中途逐帧状态正确；模板遮罩的边在倾斜后呈阶梯，符合 §10 已列的限制。宿主工程现有界面在新 lint 规则下无新增问题。
