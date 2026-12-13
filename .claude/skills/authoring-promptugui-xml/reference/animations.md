# Triggers and Animations

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md). Read this before using `<Trigger>` or `<Animation>`. For the `state-*` values' visual usage on `<Btn>` / `<Tab>` / `<Toggle>`, see [`states.md`](states.md).

`<Trigger>` is the base — it subscribes to an event (open / loop / click / manual) and exposes an `OnFire` stream to C#. `<Animation>` extends Trigger by also playing a LitMotion animation on fire.

## `<Trigger>` — declarative event hook

```xml
<Trigger id="bonus" on="click@bonus-btn">
  <Frame><Btn id="bonus-btn">领取</Btn></Frame>
</Trigger>
```

`on=` values:

| Value              | Fires when                                                                                                                                                                                                        |
| ------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `open`             | Once when Screen opens (default if `on=` is omitted)                                                                                                                                                              |
| `close`            | Once when the Screen **begins closing** (`UI.Close` / `Router` deactivation / a modal being dismissed). The Screen waits for every `<Animation>` this event fires before its GameObjects are destroyed — the exit. No `@id` form, like `open`. Refused by `<Show>`. See **Exit animations** below |
| `loop`             | (Animation only) Fires once on open and enables looping (default yoyo)                                                                                                                                            |
| `click`            | The unique `<Btn>` inside this Trigger's subtree is clicked (uses Unity `Button.onClick`)                                                                                                                         |
| `click@<id>`       | The `<Btn>` with `<id>` is clicked (lexical scope, a path allowed: `click@slot/btn`). `<id>` naming something that is not a `<Btn>` — a template instance whose root is a `<Frame>` — means the **one** `<Btn>` inside it; none or several is an error |
| `hover-enter`      | Pointer enters the unique `<Btn>` or `<Image>` in this Trigger's subtree (uGUI `IPointerEnterHandler`)                                                                                                            |
| `hover-enter@<id>` | Pointer enters the `<Btn>` or `<Image>` with `<id>` inside the subtree                                                                                                                                            |
| `hover-exit`       | Pointer leaves the unique `<Btn>` or `<Image>` (`IPointerExitHandler`)                                                                                                                                            |
| `hover-exit@<id>`  | Pointer leaves the `<Btn>` or `<Image>` with `<id>`                                                                                                                                                               |
| `press`            | Pointer pressed down on the unique `<Btn>` or `<Image>` (`IPointerDownHandler`). Instantaneous — no release event; for a long press use `<Btn hold>` and its `holding` / `hold-*` values (below, [`hold.md`](hold.md)) |
| `press@<id>`       | Pointer pressed down on the `<Btn>` or `<Image>` with `<id>`                                                                                                                                                      |
| `state-normal`     | The nearest **ancestor** `<Btn>` / `<Tab>` / `<Toggle>` enters its Normal state (also fires once at open, since the control starts Normal)                                                                        |
| `state-hover`      | The nearest ancestor `<Btn>` / `<Tab>` / `<Toggle>` enters Hover                                                                                                                                                  |
| `state-pressed`    | The nearest ancestor `<Btn>` / `<Tab>` / `<Toggle>` enters Pressed                                                                                                                                                |
| `state-selected`   | The nearest ancestor `<Tab>` / `<Toggle>` is the active/`isOn` one at rest; fires on selection and once at open if already on. **Meaningful only with a `<Tab>` / `<Toggle>` source — a `<Btn>` never emits it.** |
| `state-disabled`   | The nearest ancestor `<Btn>` / `<Tab>` / `<Toggle>` enters Disabled                                                                                                                                               |
| `state-...@<id>`   | Same, but the source is the `<Btn>` / `<Tab>` / `<Toggle>` with `<id>` (any of the five `state-*` values)                                                                                                         |
| `expand`           | The nearest **ancestor** `<TabMenu>` / `<Collapsible>` / `<Popover>` opens. Fires on opening, not on closing — and with the content already active, so a row can measure itself                                                                                                                                            |
| `collapse`         | The nearest ancestor `<TabMenu>` / `<Collapsible>` / `<Popover>` closes                                                                                                                                                                            |
| `expand@<id>` · `collapse@<id>` | Same, but the source is the `<TabMenu>` / `<Collapsible>` / `<Popover>` with `<id>` (lexical scope: subtree → enclosing template instance → screen)                                                                                                                        |
| `checked`          | The nearest **ancestor** `<Toggle>` / `<Tab>` turns on (`isOn` becomes true). Persistent, not transient — see below                                                                                               |
| `unchecked`        | The nearest ancestor `<Toggle>` / `<Tab>` turns off                                                                                                                                                               |
| `checked@<id>` · `unchecked@<id>` | Same, but the source is the `<Toggle>` / `<Tab>` with `<id>`                                                                                                                                       |
| `lift`             | The nearest **drag source** (`drag=`, the trigger itself included) or **`<ScrollList>` row** around this trigger — whichever is nearer — is picked up (drag and drop, or `<ScrollList reorder="true">`). Edge event; inert while nothing lifts it. → [`drag-drop.md`](drag-drop.md) · [`reorder.md`](reorder.md) |
| `drop`             | It is put down — any outcome — the moment the landing / settle flight **starts**, so `reverse-on="drop"` runs alongside it. Also fires when a session is cancelled (it is put back). For a *sound*, use the `drag.land` / `drag.return` cues instead: they tell the outcomes apart and skip cancels ([`sfx.md`](sfx.md)) |
| `lift@<id>` · `drop@<id>` | Same, but for the source / row containing the node with `<id>` (lexical scope; an enclosing element's own id counts, so `lift@row` on the row root works)                                        |
| `drop-armed` · `drop-disarmed` | The nearest **`drop=` target** around this trigger (itself included): a drag it would take started / ended. Persistent pair; how it starts (disarmed) is established, not fired. → [`drag-drop.md`](drag-drop.md) |
| `drop-over` · `drop-deny` · `drop-out` | That drag hovers over the target (and would land) / hovers but is refused (`CanDrop`) / no longer hovers (moved off, dropped, cancelled — also the resting state). `drop-out` ends `drop-over`, `drop-deny` and `drop-pending` |
| `drop-pending`     | A drop onto the target waits for C#'s confirmation (`DropEvent.Defer`); ended by `drop-out`                                                                                                        |
| `receive`          | Something landed in the target (accepted) — as the landing starts. An edge: `<Show>` refuses it                                                                                                     |
| `drop-…@<id>` · `receive@<id>` | Same, for the `drop=` control `<id>` names (lexical scope, a path allowed)                                                                                                            |
| `ready`            | The nearest `<Cooldown>` runs out (remaining goes from above 0 to 0 — its clock, `Stop()`, or a pushed `value`). Persistent pair with `cooling`; resolves to the **nearest** Cooldown (see below). → [`controls-cooldown.md`](controls-cooldown.md) |
| `cooling`          | The nearest `<Cooldown>` starts (remaining goes from 0 to above 0). A re-time (`Start` while cooling) is not an edge |
| `ready@<id>` · `cooling@<id>` | Same, but the source is the `<Cooldown>` with `<id>` (lexical scope)                                                                                                                  |
| `sort-asc` · `sort-desc` · `sort-none` | The nearest **`<Column>`** around the trigger (a table's header cell) starts sorting the list ascending / descending, or stops sorting it. Three exclusive persistent states, like `checked` / `unchecked`; established, not fired, for the direction a Screen opens with. → [`controls-table.md`](controls-table.md) |
| `sort-asc@<id>` · `sort-desc@<id>` · `sort-none@<id>` | Same, but the source is the `<Column>` with `<id>` (lexical scope) |
| `holding` · `hold-idle` | The nearest **ancestor `<Btn>`** starts / stops charging a hold (`<Btn hold>`). A persistent pair; `hold-idle` is established, not fired, at open (a plain `<Trigger on="hold-idle">` stays silent then, like `ready`). Any `<Btn>` is a source, with or without `hold`. → [`hold.md`](hold.md) |
| `hold-done` · `hold-cancel` · `hold-short` | Edges of the same: full (right after `OnClick`); ended before full for any reason; the subset of those releases that would have been a click on a plain button (right after `hold-cancel`). `<Show>` refuses them |
| `holding@<id>` · `hold-…@<id>` | Same, but the source is the `<Btn>` with `<id>` (lexical scope, a path allowed) — for an `<Animation>` wrapping the whole button |
| `manual`           | Does not auto-fire; C# must call `Fire()`                                                                                                                                                                         |

**`expand` / `collapse` are not called `open` / `close`** — `on="open"` / `on="close"` already mean "the Screen opened / is closing". They exist because the panel that opens is an internal node you cannot wrap in an `<Animation>`: a `<TabMenu>`'s popup, a `<Collapsible>`'s body, a `<Popover>`'s panel (the node itself, placed by the popover).
On a **`<Show>`** the pair is a persistent state, like `checked`: `<Show on="expand@pop">` is visible while the source is open, `collapse@pop` while it is closed, right from the first frame (a `<Collapsible>` that starts open, an accordion's adjudication and a collapsible built in a template row included). A bare `<Show on="expand|collapse">` inside its own source's panel is `PUI-SHOW-EXPAND-SELF` — that panel is only seen while open. The panel's own entrance is that control's `transition=` attribute; these are for animating the **rows** inside it. They resolve upward exactly like `state-*`, and the subtree they live in is switched off while collapsed — which the ancestor walk accounts for. Establishing the initial look at Screen open is **not** an expand / collapse (a panel that opens folded has not just folded).

```xml
<!-- A row that slides in with the panel and back out with it — one Animation, both directions -->
<Template name="TaskRow">
  <Animation on="expand" reverse-on="collapse" translate="-12,0:0,0" fade="0:1" duration="0.12s">
    <Btn id="row" width="stretch" height="32"/>
  </Animation>
</Template>
```

**`checked` / `unchecked` are the PERSISTENT pair.** `state-selected` is part of uGUI's transient interaction machine — Hover and Pressed override it while they last, so a block keyed on it blinks out the moment the pointer touches the control. `checked` asks a different question ("is it on?"), which hovering does not change, and it is the one to use for a header that shows or hides a panel. A bare `checked` / `unchecked` with no `<Toggle>` / `<Tab>` ancestor is a runtime error and `PUI-CHECKED-NO-SOURCE` in the lint CLI; a `<Btn>` does **not** count — it has no checked state at all. They fire on the edge, and a control that is ALREADY in that state as the Screen opens dispatches once too — see *First-frame establishment* below.

**`state-*` source resolution is UPWARD**: unlike `click` / `hover-enter` / `press` (which search this Trigger's **subtree downward** for a `<Btn>` / `<Image>` source), `state-*` resolves to the nearest `<Btn>` / `<Tab>` / `<Toggle>` **ancestor** (`state-...@<id>` targets a specific source control by id). A bare `state-*` with no `<Btn>` / `<Tab>` / `<Toggle>` ancestor is a runtime error (and `PUI-STATE-NO-SOURCE` in the lint CLI; `@id` forms and Template bodies are exempt). They **fire on entering** the state, so `state-normal` fires once at open and `<Animation on="state-pressed">` plays on press with `<Animation on="state-normal">` as its natural revert.

**`lift` / `drop` resolve upward too — to the nearest `drag=` source or `<ScrollList>` row.** A drag source is the trigger itself or any ancestor carrying `drag=` (declared in any variant); a row is whichever direct child of the list's Content the trigger sits under (a static child, or the root of the `itemTemplate` instance). The nearer one wins — a bare `lift` on a row root inside which a card is the drag source belongs to the row; write `lift@<card id>`. A bare `lift` / `drop` with neither around it is a runtime error (`PUI-LIFT-NO-SOURCE` in the CLI; `@id` forms and Template bodies exempt). The drop-target values (`drop-armed` … `receive`) resolve upward the same way to the nearest `drop=` control (`PUI-DROP-NO-SOURCE`); full rules in [`drag-drop.md`](drag-drop.md). Hooks are legal in every list row — a list that never turns `reorder` on simply never fires them, so one row template serves sortable and plain lists alike. Writing **any** `on="lift"` hook on a row also switches off the driver's default lifted look (bring-to-front + a 1.03 scale): the look is then entirely yours, so `<Animation on="lift" scale=…>` never fights a built-in scale. A `drop`-only hook does not do that. Full rules, gesture, and C# contract: [`reorder.md`](reorder.md).

```xml
<Template name="TaskRow">
  <Animation on="lift" reverse-on="drop" scale="1:1.03" duration="0.12s">
    <Frame id="row" width="stretch" height="48" radius="8" color="@panel">
      <Text id="title" anchor="stretch" margin="0,12,0,12">{{title}}</Text>
      <Show on="lift"><Frame anchor="stretch" radius="8" glow="12" glowColor="@accent"/></Show>
    </Frame>
  </Animation>
</Template>
```

`<Show on="lift">` shows its subtree from lift to drop (registration-style like `checked`, no Normal fallback). `<Show on="drop">` is an error — drop is a moment, not a state.

**`ready` / `cooling` resolve to the NEAREST `<Cooldown>`.** A Cooldown is a leaf that sits *beside* what it decorates, so neither the subtree search (`click`) nor the ancestor search (`checked`) can reach it. A bare `ready` / `cooling` looks in the trigger's own subtree first, then in each enclosing element's whole subtree, and stops at the first level that holds any Cooldown: exactly one binds, two or more is an error asking for `@<id>` (`PUI-CD-AMBIGUOUS`), none anywhere is an error (`PUI-CD-NO-SOURCE`). `<Show on="ready">` / `<Show on="cooling">` follow the state (registration-style, no Normal fallback). Unlike `checked`, a **plain `<Trigger>` is never fired for the state found at open** — see *First-frame establishment*.

```xml
<Animation on="ready" type="pulse" duration="0.3s">          <!-- the Cooldown is inside: found in the subtree -->
  <Btn size="64x64" radius="10">
    <Icon name="skill:fireball" anchor="stretch"/>
    <Cooldown anchor="stretch" radius="10" countdown="true"/>
    <Show on="ready"><Frame anchor="stretch" radius="10" borderWidth="2" borderColor="accent"/></Show>  <!-- found beside it -->
  </Btn>
</Animation>
```

**`hover-enter` vs `state-hover`**: `hover-enter` / `press` are **raw pointer events** (`PointerEventRelay`, `IPointer*Handler`, downward source) — they fire on any pointer enter / down regardless of interactable state. `state-hover` / `state-pressed` come from the control's **Selectable state machine** (disabled-aware, drag-cancel-aware, upward source); a disabled `<Btn>` / `<Tab>` / `<Toggle>` never emits `state-hover` / `state-pressed`, only `state-disabled`.

**`@id` resolution is LEXICAL, nearest scope first** (every `@id` form: `click` / `hover-*` / `press` / `state-*` / `expand` / `collapse` / `checked` / `unchecked` / `ready` / `cooling` / `sort-*` / `holding` / `hold-*`). The id is looked for in the trigger's own subtree, then in each enclosing scope walking outward — which is where a Template instance's shared id table lives, so two invocations of one template never see each other's ids — and finally among the Screen's top-level ids. That is what lets a trigger point at a **sibling**:

```xml
<VStack width="150">
  <Toggle id="hdr" isOn="true">任务</Toggle>
  <Show on="checked@hdr">           <!-- not inside the Toggle — a sibling of it -->
    <ScrollList itemTemplate="TaskRow" width="stretch" height="clamp(_, hug, 200)"/>
  </Show>
</VStack>
```

An id that resolves nowhere is a runtime error naming all three places it looked. `click@<id>` keeps its historic subtree-first walk (which reaches a `<Btn>` at any depth) before falling back to the lexical lookup.

**An `@id` may be a path** — `on="click@search/btn"`, `on="checked@settings/sound"`, every `@id` form (`reverse-on=` and `<Popover on=>` included). The first segment is found lexically as above; each further segment in the id table of the template instance before it — the same path `Get("search/btn")` and `<Add into="#search/btn">` take, except that the first segment is looked up nearest-scope-first instead of at the Screen's top level. A segment that is not there is an error listing the ids the instance does hold.

**`click@x` where x is not a `<Btn>`** — typically a template instance whose root is a `<Frame>` holding a button plus a badge — listens to **the one `<Btn>` in x's subtree** (what a bare `on="click"` means). None, or more than one, is an error; with several it lists them — name one with a path, `click@x/<id>`. Only `click` falls back like this; `hover-*` / `press` / `state-*` and the rest want the control itself (use a path).

**Pointer-event source range**: only `<Btn>`, `<Image>` and `<RawImage>` can be `hover-enter` / `hover-exit` / `press` event sources. A `<Btn>`'s hit layer is always on. An `<Image>` / `<RawImage>` is click-through by default (`raycastTarget="false"`, see the main doc's **Pointer hit-testing**), and **binding a pointer trigger to it turns its `raycastTarget` on by itself** — the trigger is the intent, and a stream nobody can hit would be a silent failure. Using `@<id>` to reference `<Icon>` (hardcoded click-through), `<Text>`, `<Frame>` (no pointer streams), or any other control as a pointer source → runtime error `"id 'X' is a Y, not supported as pointer event source. Use <Btn> or <Image>."`

**Caveat — an explicit `raycastTarget="false"` on a source wins**: `<Image raycastTarget="false">` referenced via `on="hover-enter@..."` keeps its explicit false, so the pointer event can never reach it — the trigger never fires. This is reported once as a warning at bind time (`raycastTarget="false" … used as a pointer event source`); drop the attribute or pick another source.

**`click` vs `press`**:

- `click` uses Unity's `Button.onClick` (drag-cancel / disabled-state handling). **`<Btn>` only.**
- `press` is the raw `IPointerDownHandler` event. **Works on both `<Btn>` and `<Image>`.**
- Use `click` for button activation; use `press` for instant visual feedback on press (scale 0.95 etc.).

Subscribe in C#:

```csharp
screen.Get<Trigger>("bonus").OnFire
    .Subscribe(_ => Game.AwardBonus())
    .AddTo(screen);
```

## `<Animation>` — LitMotion-driven effects

Three exclusive attribute families. Each `<Animation>` uses **exactly one** family.

### Family A — Preset (opinionated bundle)

```xml
<Animation type="fadein" duration="0.3s">
  <Text>Welcome</Text>
</Animation>
```

Valid `type=` values: `fadein` / `fadeout` / `slidein-left` / `slidein-right` / `slidein-up` / `slidein-down` / `slideout-left` / `slideout-right` / `slideout-up` / `slideout-down` / `scalein` / `scaleout` / `pulse` / `bounce` / `shake`

### Family B — Low-level transform (compose any combination)

```xml
<Animation translate="0,-50:0,0" fade="0:1" duration="0.4s" easing="out-back">
  <Frame>...</Frame>
</Animation>
```

Attributes (any combination):

| Attribute   | Format                     | Notes                                                                      |
| ----------- | -------------------------- | -------------------------------------------------------------------------- |
| `translate` | `"x1,y1:x2,y2"`            | Offset from→to in pixels. Omitting `from` (e.g. `":50,0"`) means from=zero |
| `scale`     | `"s:s"` or `"sx,sy:sx,sy"` | Scale from→to; single value applies to both x and y                        |
| `rotate`    | `"d1:d2"`                  | Z-axis rotation in degrees                                                 |
| `fade`      | `"a1:a2"`                  | Alpha from→to (0..1)                                                       |

Transform attributes always target the Animation's inner `_offsetProxy` GO — they cannot be redirected with `target=`.

### Family C — Text effect

```xml
<!-- Count-up number -->
<Animation count="0:100000" format="{0:N0}" duration="2s">
  <Text>0</Text>
</Animation>

<!-- Per-character color wave (hex or theme token) -->
<Animation char-color="#ffffff:#ff4400" char-stagger="0.05s" duration="0.4s">
  <Text>VICTORY</Text>
</Animation>
<!-- Or with theme tokens -->
<Animation char-color="primary:secondary" char-stagger="0.05s" duration="0.4s">
  <Text>VICTORY</Text>
</Animation>
```

| Attribute                                       | Notes                                                                                                                                                                                          |
| ----------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `count="from:to"` + `format="{0:N0}"`           | Animates a number; writes formatted string into `<Text>` (LitMotion `BindToText`)                                                                                                              |
| `char-color="from:to"` + `char-stagger="0.05s"` | Per-char color wave (`BindToTMPCharColor`); `from:to` is hex literal / CSS named / theme token (e.g. `#ffffff:#ff0000` or `primary:secondary`); each char's motion is delayed by `i * stagger` |
| `target="@id"`                                  | Resolves a `<Text id="id">` in screen-global scope when the target is outside the wrapper subtree                                                                                              |

Text family default: looks for the unique `<Text>` in the subtree. Multiple `<Text>` descendants without `target=` → parse error.

### Family D — Reveal (grow and shrink a box)

```xml
<!-- an inline fold: the content below it moves as this opens and closes -->
<Animation on="expand@tasks" reverse-on="collapse@tasks" reveal="y" fade="0:1" duration="0.2s">
  <VStack width="stretch" spacing="4">…rows…</VStack>
</Animation>
```

| Attribute     | Values           | Default | Notes                                                                    |
| ------------- | ---------------- | ------- | ------------------------------------------------------------------------ |
| `reveal`      | `y` / `x`        | —       | The axis this animation owns: `y` = height, `x` = width                  |
| `reveal-from` | px / `hug`       | `0`     | Where it rests before anything fires                                     |
| `reveal-to`   | px / `hug`       | `hug`   | `hug` = the child's measured content size, re-measured on every fire      |

Unlike the transform channels — which move an invisible proxy and never touch layout — **reveal owns the host's size on that axis**, so the siblings around it move as it opens. That is the whole point: an inline fold pushes the content below it down.

- **Composes with Family B** (`fade` / `translate` / `scale` / `rotate`), which is why "grow open while fading in" is one animation and not two. It is exclusive with Family A (`type=`, a fixed bundle) and Family C (`count` / `char-color`, which drive a string).
- **The resting state is `reveal-from`, not identity.** This is the one channel that starts by hiding something: an `on="expand@…"` subtree has no business being visible before the expand. The default `on="open"` therefore plays 0 → content at Screen open.
- **Exactly one child** (`PUI-REVEAL-SINGLE-CHILD`) — it is the thing being measured and clipped. Wrap several in one `<VStack>` / `<Frame>`.
- **`hug` is measured per fire, never cached**, so new rows, a wrapped line or a locale switch are picked up by the next open. The child is measured even if it is currently inactive.
- **Clipping**: a `RectMask2D` on the host is enabled while anything is hidden and switched off at a `hug` endpoint (where the box is exactly the content, so nothing is). A numeric endpoint keeps the clip — it may or may not cover the content.
- **Do not also write the size** it owns: `height=` / `size=` alongside `reveal="y"` is `PUI-REVEAL-SIZE-CONFLICT` (the reveal overwrites it every pass); the cross axis is yours. `scale=` on the same node is `PUI-REVEAL-SCALE`; a child that stretches on the animated axis is `PUI-REVEAL-CHILD-STRETCH` (the child would follow the box while the box measures the child).

### `reverse-on` — play it backwards

```xml
<Animation on="checked@hdr" reverse-on="unchecked@hdr" rotate="0:180" duration="0.15s">
  <Icon name="ui:chevron" size="12x12"/>
</Animation>
```

`reverse-on=` takes the same event grammar as `on=` (minus `open` / `loop`, which describe a beginning rather than an event) and plays the animation **backwards from wherever it currently is** — an open interrupted half-way turns straight around instead of snapping to an end. The reversal takes the full `duration` and the same `easing`; `reverse-on="manual"` is the C# entry point (`animation.Reverse()`, plus an `OnReverse` stream).

- Declaring `reverse-on` also changes the **forward** direction: it starts from the current value too, so re-firing mid-flight continues rather than restarting. An animation without `reverse-on` keeps the historic "write `from`, then tween" restart exactly.
- Exclusive with `loop=` (`PUI-REVERSE-LOOP` — a looping motion has no resting end state) and with the text family (`PUI-REVERSE-TEXT` — a number counting backwards has no stable current value).
- Only on `<Animation>`; on a `<Trigger>` / `<Show>` there is nothing to reverse (`PUI-REVERSE-ON-TAG`). For a second event stream in C#, add another `<Trigger>`.
- An `on="open"` animation with `reverse-on=` **rests at `from`** before it plays (the forward direction reads the current value, and at open that would otherwise be the untouched node — a `fade="0:1"` would tween 1 → 1). Other `on=` values keep the node as authored until their event arrives: an `expand` / `checked` pair may legitimately start on its `to` side.

### Exit animations

`close` is the Screen-level counterpart of `open`. Two ways to declare an exit:

```xml
<!-- The entrance played backwards — the usual choice. -->
<Animation on="open" reverse-on="close" translate="-32,0:0,0" fade="0:1" duration="0.25s">
  <VStack …/>
</Animation>

<!-- An exit of its own, when it should not mirror the entrance. -->
<Animation on="open" type="fadein" duration="0.2s"><Frame …/></Animation>
<Animation on="close" type="slideout-down" duration="0.3s"><Frame …/></Animation>

<!-- A modal fading out as a whole: its backdrop lives in the modal's own XML, so wrap everything. -->
<Animation on="open" reverse-on="close" fade="0:1" duration="0.15s">
  <Image id="backdrop" anchor="stretch" …/>
  …
</Animation>
```

What happens on `UI.Close` (and on `Router.Back()` / a modal button): the Screen stops being the open one of its name at once (`UI.Get` → null, the name can be reopened), its input is sealed (no raycasts, no keyboard selection left inside, an expanded `<TabMenu>` collapses), `close` fires, and the GameObjects live on as a non-interactive **ghost** until every animation `close` fired has finished — then they are destroyed. A Screen with no close-bound `<Animation>` is destroyed on the same frame, exactly as before.

- The **wait set** is only what `close` fired: `on="close"` and `reverse-on="close"` animations. `on="loop"` motions, `<Collapsible>` / `<TabMenu>` transitions and a plain `<Trigger on="close">` (the C# exit hook: `OnFire`) never hold the close.
- `on="close"` with an endless `loop="true"` / `"yoyo"` is a lint error (`PUI-CLOSE-LOOP`) — the Screen would never close. `loop="count:N"` is fine.
- Closing mid-entrance turns around from the current value (that is what `reverse-on=` means); the ghost never snaps.
- Every `<Animation>` runs on **unscaled time**, so an exit completes under `Time.timeScale = 0` (a pause menu closing while the game is paused).
- A drag that was already captured inside the Screen keeps receiving its pointer until release; that is the one input the seal does not stop.
- Two Screens may be drawn at once for the length of the exit (the Router builds the next page immediately by default — `UI.Router.Transition = RouteTransition.Sequential` waits instead). Draw order follows hierarchy order: a page opened later draws above one opened earlier, which gives push and pop the expected stacking without any sorting tweak.

**First-frame establishment.** A `checked` / `unchecked` trigger whose control is *already* in that state as the Screen opens establishes the end state instead of animating into it — a header authored `isOn="true"` shows its chevron already turned rather than spinning it on frame 1. Every later flip animates normally. (The same idea as `states.md`'s first-frame rule for colours.) C# can ask for the same landing on a later flip: `tab.SetIsOn(true, animate: false)` / `toggle.SetIsOn(…, animate: false)` / `bar.ClearSelection(animate: false)` establish the end state of every `checked` / `unchecked` animation the change drives — the tab the group turns off included — for restoring a selection rather than answering a click. A plain `<Trigger>` still fires.

`ready` / `cooling` establish the same way at open — an `<Animation on="ready">` lands on its end state instead of pulsing, and a change that lands while the Screen is still opening (a `<Cooldown value=…>`) counts as how it starts — with one difference: **a plain `<Trigger on="ready">` / `on="cooling">` is not fired at all**, and an `<Animation>` that establishes raises no `OnFire` / `OnReverse`. What hangs on a ready trigger is a "skill ready" sound or burst; replaying it would sound every time the skill bar opens. Their `OnFire` therefore reports exactly the flips C#'s `Cooldown.OnReady` / `OnCooling` do. Read `IsCooling` for the state at open.

### Common attributes (all families)

| Attribute  | Default     | Notes                                                                                        |
| ---------- | ----------- | -------------------------------------------------------------------------------------------- |
| `duration` | `0.3s`      | Supports `0.3s` / `300ms` / bare float (seconds)                                             |
| `delay`    | `0s`        | Delay before motion starts                                                                   |
| `easing`   | `out-cubic` | See easing table below                                                                       |
| `loop`     | (none)      | `true` (infinite restart) / `yoyo` (infinite back-and-forth) / `count:N` (N times then stop) |
| `on`       | `open`      | Same as `<Trigger>`                                                                          |

**Easing values:** `linear` / `in-cubic` / `out-cubic` / `in-out-cubic` / `in-quad` / `out-quad` / `in-out-quad` / `in-quart` / `out-quart` / `in-out-quart` / `in-quint` / `out-quint` / `in-out-quint` / `out-back` / `out-elastic` / `out-bounce`

## Rules and parse errors

- Families A (preset), B (low-level transform) and C (text) are mutually exclusive: writing both `type=` and `translate=` → parse error. **D (reveal) is the exception — it composes with B**, and is exclusive with A and C.
- `count=` and `char-color=` are mutually exclusive within the text family
- `on="click"` requires a unique `<Btn>` descendant; multiple → use `on="click@<id>"` to disambiguate; zero `<Btn>` → error
- `reveal-from` and `reveal-to` may not be the same value (nothing would move); a reveal endpoint may not be negative
- `reverse-on` may not be `open` or `loop`
- `on="close"` may not carry an endless `loop=` (`PUI-CLOSE-LOOP`)
- a bare `on="ready"` / `on="cooling"` (or `reverse-on=`) needs exactly one `<Cooldown>` at the nearest level that has any — two is `PUI-CD-AMBIGUOUS`, none anywhere is `PUI-CD-NO-SOURCE` (both also errors at `UI.Open`)
- a bare `on="lift"` / `on="drop"` needs a `drag=` source or a `<ScrollList>` row around it (`PUI-LIFT-NO-SOURCE`); a bare `drop-armed` … `receive` (on `on=` or `reverse-on=`) needs a `drop=` control around it (`PUI-DROP-NO-SOURCE`) — both also errors at `UI.Open`
- a bare `on="sort-asc|sort-desc|sort-none"` (or `reverse-on=`) needs a `<Column>` around it (`PUI-SORT-NO-SOURCE`; also an error at `UI.Open`)
- a bare `on="holding|hold-idle|hold-done|hold-cancel|hold-short"` (or `reverse-on=`) needs a `<Btn>` around it, and its `@id` form must name a `<Btn>` (`PUI-HOLD-NO-SOURCE`); `<Show>` takes only `holding` / `hold-idle` (`PUI-HOLD-SHOW-EDGE`) — both also errors at `UI.Open`

## Patterns

**Menu rows entering with the popup** — one `<Animation on="expand">` per row, reused via a Template. With `reverse-on` the same row also plays out when the menu closes:

```xml
<Template name="ChannelRow">
  <Param name="text"/>
  <Animation on="expand" reverse-on="collapse" type="slidein-left" duration="0.12s">
    <Tab id="tab" text="{{text}}"/>
  </Animation>
</Template>

<TabMenu id="channel" itemTemplate="ChannelRow" popupWidth="240" padding="8"/>
```

**A toggle-driven chevron** — the icon turns as the header is checked, and turns back when it is not. Already-checked at open means already turned, with no first-frame spin:

```xml
<Toggle id="hdr" isOn="true" width="stretch" height="24">任务
  <Animation on="checked" reverse-on="unchecked" rotate="0:180" duration="0.15s">
    <Icon name="ui:chevron" anchor="center-right" size="12x12" margin="_,8,_,_"/>
  </Animation>
</Toggle>
```

**An inline fold** — content that grows open and pushes its siblings down, and closes again:

```xml
<VStack width="150" spacing="0">
  <Toggle id="hdr" isOn="true" width="stretch" height="24">任务</Toggle>
  <Animation on="checked@hdr" reverse-on="unchecked@hdr" reveal="y" fade="0:1" duration="0.2s">
    <VStack width="150" spacing="0">
      <TaskRow/><TaskRow/><TaskRow/>
    </VStack>
  </Animation>
</VStack>
```

**Menu entry stagger** (v1 has no stagger sugar — write siblings with explicit delays):

```xml
<VStack>
  <Animation type="slidein-left" delay="0.0s"><Btn>A</Btn></Animation>
  <Animation type="slidein-left" delay="0.05s"><Btn>B</Btn></Animation>
  <Animation type="slidein-left" delay="0.10s"><Btn>C</Btn></Animation>
</VStack>
```

**Score popup (count + char-color combo):** Nest animations sharing the same `<Text>`:

```xml
<Animation count="0:1000" format="{0:N0}" duration="2s">
  <Animation char-color="#ffffff:#ffcc33" char-stagger="0.05s" delay="2s" duration="0.4s">
    <Text id="score">0</Text>
  </Animation>
</Animation>
```

**Caveats:**

- `char-color` assumes Text content doesn't change during animation; concurrent `count` + `char-color` on the same `<Text>` may produce wrong-char colors as text length changes
- `<Animation>` adds a `CanvasGroup` and an inner `_offsetProxy` GameObject (transparent to layout, but visible in the Hierarchy)
- `on="open"` fires once at Screen open; Variant ReSolve does **not** re-fire
- An `on="open"` entrance renders its `from` state on the frame the Screen is built and starts moving on the frame after; the build frame's cost (which can be hundreds of ms in the Editor) is never charged to the animation, so the first visible step is always a normal frame's worth
- `<Animation>` motions run on unscaled time (`Time.timeScale` does not slow or freeze them) — like every other PromptUGUI transition
