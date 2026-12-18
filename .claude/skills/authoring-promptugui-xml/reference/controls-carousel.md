# Carousel（轮播卡）

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md). The `<Carousel>` attribute table lives in the main doc's built-in primitives catalog; read this for the dynamic/static-card patterns, dots config, card layout constraints, and lint rules.

`<Carousel>` 是水平翻页轮播卡容器：**自动播放 + 拖动吸附 + 无限循环 + 状态化指示点**。卡片用 `itemTemplate` + C# `BindItems` 动态填充（同 `<ScrollList>`），也接受静态 XML 子卡。当前页 `current` 是**运行期独占状态**（同 Tab `isOn`）—— resize / Variant / Theme 切换不重置。

## 动态卡（BindItems，§3.1）

```xml
<Carousel id="banner" anchor="top-stretch" height="200"
          itemTemplate="BannerCard"
          interval="5" loop="true" transition="0.3"
          dots="bottom-center" dotSize="8x8" dotSpacing="6"
          dotSprite="ui:dot" dotSelectedSprite="ui:dot_on"
          dotColor="#888888" dotSelectedColor="#ffffff"/>
```

```xml
<Template name="BannerCard">
  <Param name="title"/>
  <Frame>
    <Image anchor="stretch" sprite="ui:banner_bg"/>
    <Text id="title" anchor="bottom-stretch" height="32"
          align="center">{{title}}</Text>
    <Btn id="cta" anchor="bottom-right" size="80x28" margin="0,8,8,0">详情</Btn>
  </Frame>
</Template>
```

C#-side binding:

```csharp
screen.Get<Carousel>("banner")
      .BindItems(banners, (IControl card, Banner b) => {
          card.Get<Text>("title").TextValue = b.Title;
          card.Get<Btn>("cta").OnClick.Subscribe(_ => Open(b.Link)).AddTo(screen);
      }).AddTo(screen);
```

`BindItems` 的第三个可选参 `Func<T,object> key`（如 `key: x => x.Id`）：源 Observable
重新 emit（成员增删/换序）时，重建后按 key 把"上一帧居中的那张卡"重新居中；命中不到
（被删/无 key 引用对不上）则就近夹位。一次 emit 至多触发一次 `OnCurrentChanged`。
卡内实时字段在 `bind` 里订阅并 `.AddTo(card)`（重建/关窗自动退订）。

```csharp
screen.Get<Carousel>("sel")
      .BindItems(
          liveItems,                           // Observable<IReadOnlyList<T>>
          (IControl card, MyItem item) => {
              var lbl = card.Get<Text>("label");
              item.Name.Subscribe(n => lbl.TextValue = n).AddTo(card);  // .AddTo(card), not screen
          },
          key: x => x.Id)                      // re-centre by identity across membership changes
      .AddTo(screen);
```

## 静态卡（§3.2）

```xml
<Carousel id="intro" anchor="center" size="360x200"
          loop="false" interval="0"
          dots="bottom-center" dotColor="#666" dotSelectedColor="#fff">
  <Frame>
    <Image anchor="stretch" sprite="ui:slide1"/>
  </Frame>
  <Frame>
    <Image anchor="stretch" sprite="ui:slide2"/>
  </Frame>
  <Frame>
    <Image anchor="stretch" sprite="ui:slide3"/>
  </Frame>
</Carousel>
```

## 禁用自动播放 / 隐藏指示点（§3.3）

```xml
<!-- interval="0" → 无自动播放；dots 省略（或 dots="none"）→ 无指示点 -->
<Carousel id="gallery" anchor="stretch" interval="0"/>
```

## 卡片布局约束

每张卡的 `RectTransform` 由控件内部排版——卡片不能写 `anchor` / `margin`（lint `PUI-LAYOUT-ANCHOR` / `PUI-LAYOUT-MARGIN`）。默认 `fill="true"`（全幅翻页）下卡片也不能写 `size`/`width`/`height`（lint **`PUI-CAROUSEL-CARD-SIZE`**，error）——控件把每张卡撑满视口；`fill="false"`（peek，见下）反过来**要求**卡片自带尺寸。

```xml
<!-- WRONG — 卡片自己写了 anchor，会触发 PUI-LAYOUT-ANCHOR -->
<Carousel id="x">
  <Frame anchor="stretch"/>   <!-- error: PUI-CAROUSEL-CARD-SIZE 或 PUI-LAYOUT-ANCHOR -->
</Carousel>

<!-- RIGHT — 什么都不写；控件会把它撑满视口 -->
<Carousel id="x">
  <Frame/>
</Carousel>
```

## 居中选择 / peek 模式（`fill="false"`）

默认 `fill="true"`：卡片撑满视口、一卡一页（banner，上面的用例）。`fill="false"` 切到**居中卡片选择器**——卡片用自身 `size`、两侧邻卡露出、焦点卡可放大、越往边越淡：

```xml
<Frame anchor="stretch" color="black">          <!-- 全黑底 -->
  <Carousel id="sel" anchor="center" size="600x360"
            fill="false" spacing="24" edgeScale="0.8" softness="120"
            interval="0" itemTemplate="LevelCard"
            dots="bottom-center" dotSprite="ui:dot"/>
  <!-- 左右翻页箭头：C# 端绑 car.Previous()/Next()，无需库改动 -->
  <Btn id="prev" anchor="center-left"  size="48x48" margin="_,_,_,16">‹</Btn>
  <Btn id="next" anchor="center-right" size="48x48" margin="_,16,_,_">›</Btn>
</Frame>
```

```xml
<Template name="LevelCard">
  <Param name="title"/>
  <Frame size="240x320">                         <!-- 焦点卡尺寸；fill=false 下卡片必须自定尺寸 -->
    <Image anchor="stretch" sprite="ui:card_bg"/>
    <Text id="title" anchor="bottom-stretch" height="40" align="center">{{title}}</Text>
  </Frame>
</Template>
```

- **卡片必须有尺寸**：卡根写 `size=`（裸 `<Frame>`），或用自带原生尺寸的控件（`<Image>` = sprite 尺寸、`<Text>` = 量出）。无尺寸的容器卡（`Frame`/`VStack`/`HStack`/`Grid`）会兜成视口、不 peek（lint `PUI-CAROUSEL-PEEK-NO-SIZE` 提示）。
- **peek 露出多少 = `(carousel 宽 − 卡宽)/2 − spacing`**，由卡尺寸 vs carousel 尺寸**隐式**决定，没有单独的 peek 属性。
- `edgeScale`（默认 `1.0`）/ `edgeAlpha`（默认 `1.0`）：基准是**选中卡**——中心 = 声明尺寸 / 不透明，按距中心距离线性插值到边值。`1.0` = 无效果；`<1` 缩 / 淡；`edgeScale>1` 也允许（放大邻卡）。Both also take a **comma list** — `edgeScale="0.84,0.78"` is the 1st and 2nd neighbour's value, and cards further out continue the last step (0.72, 0.66, …), clamped. A single value keeps its old meaning: the 1st neighbour reaches it and every card beyond keeps it.
- `softness` (default `0`, design units, int): how wide the viewport's **left and right edges** fade out. It sets the softness of the viewport's `RectMask2D` on its left and right sides (`edgeSoftness.x` / `.z` on Unity 7, `softness.x` before it), so the **pixels** of a card near the viewport's edge fade into the background — unlike `edgeAlpha`, which dims a whole card by its place in the row. Typically paired with `fill="false"` for a full-screen chooser that fades at its edges (the default `CenteredSlideBox` skin does this). It is **not gated by `fill`** (it acts on the viewport's mask directly), but it only shows where cards run past the viewport's edge. Procedural panels, blur / glow pictures and glass inside the cards fade too: the library's shaders read the mask's softness, side by side on Unity 7.
- `spacing`（默认 `0`，px）：相邻卡间距，步距 = 卡宽 + spacing。Negative overlaps the cards, down to a step of a tenth of a card; overlapping cards paint the one nearest the focus on top.
- These attributes — and the tilted-card ones below — **only apply with `fill="false"`**; `fill="true"` ignores them and behaves exactly as v1 (a variant switching fill back to true also resets scale / opacity / tilt).
- `fill="false"` 下 Carousel 占用卡根的 `localScale`（做 `edgeScale`）；卡根别再写 density `scale=`，要缩放写卡的里层节点。
- autoplay 与 fill 正交：选择器自己写 `interval="0"`。左右箭头 = `<Btn>` 绑 C# `car.Previous()` / `car.Next()`。

## Tilted cards (coverflow) — `edgeAngle`

With `fill="false"`, the side cards can turn about their own vertical centre line and recede in perspective —
the outer edge nearer, the inner edge farther — getting smaller, darker and steeper the further they are from
the focus card. It works on a **Screen Space Overlay** canvas: no camera, no render texture; every vertex of
the card is moved where the turned card puts it.

```xml
<Carousel id="modes" anchor="top-stretch" height="700" margin="80,0,_,0"
          fill="false" interval="0" loop="false" itemTemplate="ModeCard" dots="bottom-center"
          edgeAngle="45,60" edgePerspective="4"
          edgeScale="0.84,0.78" edgeDim="0.92,0.7"
          gap="24"/>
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

| Attribute | Value | Default | |
|---|---|---|---|
| `edgeAngle` | degrees; number or comma list | `0` | How far the side cards turn. Positive = a card's **outer** edge comes toward the viewer (the usual coverflow); negative = its inner edge does. `\|value\| < 90` |
| `edgePerspective` | card widths | `4` | Eye distance. Smaller = stronger perspective (the near edge grows more). Must be above `0.5` |
| `edgeDim` | 0–1; number or comma list | `1` | Brightness: multiplies the rgb of every vertex colour on the card. Unlike `edgeAlpha`, overlapping cards do not show through |
| `gap` | px | — | The visible gap between neighbouring cards' outlines as drawn. Declared, the cards are laid out by their projected widths (so far, small, steep cards close up instead of drifting apart) and `spacing` no longer applies. Negative overlaps |

**Curves.** `edgeAngle` / `edgeScale` / `edgeAlpha` / `edgeDim` share one rule: the focus card is the identity
(0° / 1), the value moves linearly with the card's distance from the focus — dragging and the page-turn tween
update it every frame — and reaches the 1st value at the 1st neighbour. One value holds from there on; a list
gives the 2nd, 3rd … neighbour's value and continues its last step past the end (clamped: ±89°, scale ≥ 0,
opacity / brightness 0–1). `edgeAngle="45,60"` → 45°, 60°, 75°, 89°…

**What turns.** Everything drawn on the card, as one hard card: images, raw images, procedural panels (glass,
haze, glows and borders included), text (fallback-font and inline-sprite glyphs included), controls nested in
templates, and anything that appears later — a `<Show>`, a variant's `<Add>` block, a `BindItems` rebuild, a
picture that loads late, a text changed from code. The card's flat rect stays where it is for layout.

**Layout and gesture.** Without `gap` the cards sit `card width + spacing` apart, as before. With `gap` the
step between neighbours is their projected half-widths plus the gap; a drag moves the strip by exactly that
first step per page, so the card under the finger follows it.

**Clicks** count only where the card is drawn: a point inside the card's flat rect but off its turned outline
misses it (and reaches the card underneath). Children that reach outside the card rect take no clicks while
the card is turned.

**Paint order.** When cards may overlap — any tilted-card attribute, a negative `spacing` / `gap`, an
`edgeScale` above 1 — the card nearest the focus paints on top: the strip's children are reordered every frame.
From C#, reach a card with `car.CardAt(i)`, not the strip's child order.

**Looping.** With any tilted-card attribute, a looping carousel fades out the card about to jump to the other
side over its last half step (3 cards or more), so it never pops across the screen. With few cards and a wide
viewport, `loop="false"` is often the better look.

**Leave room.** The near edge of a turned card is taller than the card — `d / (d − W/2·sin θ)` with
`d = edgePerspective × W` (about 1.10 at 45° and the default 4). Give the carousel that much height beyond the
card (plus any reflection you draw), or the viewport's clip flattens the near edge; an `edgeScale` below 1
pays for part of it.

**Limits.**

- A **rectangular clip inside a turning card stays upright**: `mask="rect"`, the viewport of a `<ScrollList>` /
  `<Markdown>` / `<InputField>` / nested `<Carousel>`, a `<Collapsible>` body, an `<Animation reveal>` — the
  content is cut along straight, untilted lines (`PUI-CAROUSEL-TILT-CLIP`). Clip with a shaped frame instead:
  `mask="self"` turns with the card.
- **Hard edges**: a stencil mask (`mask="self"`) and an image's own edge are not anti-aliased, so slanted they
  show stairs. Cover such edges with a procedural border drawn on top (a panel with `borderWidth` / `glow`) —
  procedural panels anti-alias their slanted edges.
- Pixel scale mode (`scale-mode="pixel"`) is not supported: it snaps vertices to whole pixels, and turned cards
  shimmer.
- `<Animation char-color>` on a text of a turned card freezes that text's turn while it plays.
- What works from the flat rect does not follow the turn: the gamepad focus cursor, tutorial spotlights,
  popover / dropdown anchoring, a text's link hit areas. Glass weld groups and `<Decor>` do not get the extra
  anti-aliasing margin of procedural panels.
- **Cost**: while cards move, every graphic of a turned card is cut on a grid and re-projected each frame (the
  grid is finer for bigger cards, higher resolutions and steeper angles); at rest nothing is recomputed. Flat
  carousels — `edgeAngle` unset or `0`, no `edgeDim` — add no component at all.

## `current` 是运行期独占状态

`current=` 的值是**初始页**；一旦用户或代码在运行期切换了页面，resize / Variant / Theme 切换都不会把它打回声明值。`current.<variant>` 仍然有效：只要运行期没动过，切到该 Variant 会正常重应用覆盖值；动过之后用户的选择优先（同 Tab `isOn`）。

## Disabled

`interactable="false"` on the Carousel (or on a panel around it) turns off its dots, the controls on its cards **and the
swipe**: the gesture goes to the scroller around it instead. Autoplay is not input and keeps turning — stop it with
`interval="0"` (or `Playing = false` from C#).

## Sound cues

A page the user turns raises `carousel.flip`: a swipe past the snap threshold, a click on a dot (never a `btn.click`), a
CenteredSlideBox's side card. Autoplay, `GoTo` / `Next` / `Previous` / `Current=`, a rebind and a short swipe that
springs back raise nothing. Arrow buttons you wire to `Next()` in C# raise their own `btn.click` — key them
`<Btn sfx="carousel.flip">` to sound like a page turn. → [`sfx.md`](sfx.md)

## Lint 规则

| Code                        | 触发条件                                                                     | 级别    |
| --------------------------- | ---------------------------------------------------------------------------- | ------- |
| `PUI-CAROUSEL-CARD-SIZE`    | `<Carousel>`（`fill` 非 `"false"`，即默认全幅）的直接子卡写了 `size`/`width`/`height` | error   |
| `PUI-CAROUSEL-PEEK-NO-SIZE` | `fill="false"` 的卡根是无原生尺寸容器（`Frame`/`VStack`/`HStack`/`Grid`）且没写 `size`（会兜成视口、不 peek） | warning |
| `PUI-CAROUSEL-DOTS-ANCHOR`  | `dots=` 值不是合法的 anchor 关键字（如 `dots="center-center-wrong"`）        | warning（runtime 回退 `bottom-center`） |
| `PUI-CAROUSEL-EDGE-VALUE`   | `edgeAngle` / `edgeScale` / `edgeAlpha` / `edgeDim` is not a number or a comma list, or out of range (angle `\|v\| ≥ 90`, scale `< 0`, opacity / brightness outside 0–1); `edgePerspective ≤ 0.5`. Base and every variant | warning (runtime: an unreadable curve → the default, out of range → clamped) |
| `PUI-CAROUSEL-GAP-SPACING`  | `gap` and `spacing` both declared | warning (`gap` wins) |
| `PUI-CAROUSEL-TILT-CLIP`    | a rect clip (`mask="rect"`, `<ScrollList>` / `<Markdown>` / `<InputField>` / `<Carousel>` viewport, `<Collapsible>` body, `<Animation reveal>`) on a card of a carousel that may turn (`fill="false"` and a non-zero `edgeAngle`, base or any variant); the `itemTemplate` body is checked when the document declares it | warning |

（`anchor`/`margin` 违规已由通用规则 `PUI-LAYOUT-ANCHOR` / `PUI-LAYOUT-MARGIN` 覆盖，Carousel 不额外重复）
