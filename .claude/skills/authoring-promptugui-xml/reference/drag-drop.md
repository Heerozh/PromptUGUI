# `drag=` / `drop=` — drag and drop

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md) (**Common attributes**). The `on=` values are also listed in [`animations.md`](animations.md), the `<Show>` values in [`states.md`](states.md). C# side — `UI.Drag`, `DragData`, `CanDrop`, `OnDrop`, the data contract, waiting for a server: scripting-promptugui-csharp → **Drag and drop**.

Any control can be picked up (`drag="kind"`) and put onto another (`drop="kinds"`): across containers, across Screens, with a mouse and with a finger from the same markup. The library draws everything the user sees — the lifted thing following the pointer, the targets lighting up, the landing — and C# hears what went where.

```xml
<!-- A 3×3 formation: each cell is a target, the unit card inside it is a source -->
<ScrollList id="formation" columns="3" cellSize="160x160" spacing="12"
            itemTemplate="FormationSlot" size="504x504"/>

<Template name="FormationSlot">
  <Frame id="slot" radius="12" color="@slot" drop="unit">
    <Show on="drop-armed"><Frame anchor="stretch" radius="12" borderWidth="2" borderColor="@accent"/></Show>
    <Show on="drop-over"><Frame anchor="stretch" radius="12" color="@accent/0.25"/></Show>
    <Show on="drop-deny"><Frame anchor="stretch" radius="12" color="@danger/0.25"/></Show>
    <Show on="lift@unit"><Frame anchor="stretch" margin="8" radius="8" borderWidth="1" borderColor="@muted"/></Show>
    <Frame id="unit" anchor="stretch" margin="8" radius="8" color="@card" drag="unit">
      <Image id="portrait" anchor="stretch" margin="4"/>
      <Text id="name" anchor="bottom-stretch" height="24"/>
    </Frame>
  </Frame>
</Template>
```

## Attributes (any element)

| Attribute | Values | Default | Notes |
|---|---|---|---|
| `drag` | a kind (`[A-Za-z_][A-Za-z0-9_-]*`) \| `none` | — | This control can be picked up. The kind decides which targets take it. `none` turns it off (for a variant: `drag="none" drag.portrait="unit"`). `true` / `false` are errors (`PUI-DRAG-VALUE`): it names what is carried, it is not a switch. |
| `drop` | kinds separated by spaces or commas \| `*` \| `none` | — | This control takes drags of these kinds. `*` = any kind. |
| `dragHold` | `auto` \| a duration (`0.4s` / `400ms` / `0.4`) | `auto` | How long the pointer must stay down before the lift. `auto` = **mouse 0**; a **finger 0.4s only inside a scroller** (`<ScrollList>` / `<Carousel>`), 0 elsewhere; 0 on both with a `dragHandle`. A duration applies to both. |
| `dragHandle` | id of a node inside the source | — | Only a press on that node lifts; the rest of the source behaves as before. Geometric hit (an `<Icon>` works). Missing id: `PUI-DRAG-HANDLE-ID`; at runtime one warning and the whole source lifts. |
| `dragDuration` | a duration | `0.18s` | The landing / going-home flight, `OutCubic`. `0` = instant. |
| `dragGhost` | id of an `<Image>` / `<Icon>` / `<RawImage>` inside the source (or of the source itself) \| `none` | — | The source **stays where it is**; a picture of that node follows the pointer instead — see **A picture that follows**. An id that names nothing, or another tag: `PUI-DRAG-GHOST-ID`; at runtime one warning and the source itself is carried. |
| `dragGhostSize` | `WxH` \| `auto` | `auto` | The box that picture is fitted into, uniformly (canvas units of the source's Screen). `auto` = the node's size on screen. |

- All are variant-switchable. A bad value warns at runtime and keeps the previous one.
- A **template invocation carries them** onto the instance root: `<EquipSlot id="weapon" drop="item"/>`.
- A control may be both a source and a target (drag a card onto another card to merge them).

## The gesture

- **Mouse: lifts on the first drag frame.** A click is still a click.
- **Touch, outside any scroller: lifts on the first drag frame too** — nothing to tell apart.
- **Touch, inside a scroller:** move along the scroll axis before 0.4s → the list scrolls as it always did; keep still for 0.4s → it lifts. In a **single-axis** scroller a finger whose first movement is **across** the axis (more than 60° off it) lifts at once — drag an item up out of a horizontal bag without waiting. A scroll that starts on a source is the scroller's to the end of the gesture (it keeps it even when a virtual list recycles that source's row), and a `<Btn>` source lets go of its press as any button under a scroll does.
- **Clicks stay clicks.** A source that is also a `<Btn>` (tap for details, hold to move) is let go the moment it lifts — no Pressed tint while it flies, no click on release.
- **A `drag=` node catches its press** even if it is a click-through `<Frame>` or `<Image>`; clicks still reach the `<Btn>` around it. An explicit `raycastTarget="false"` on the source wins (it can never be picked up — reported once).
- **One drag at a time.** A second finger's events are ignored; pressing another source meanwhile does nothing special.
  This is about drag and drop sessions: a `<ScrollList reorder>` row can be reordered with one finger while another
  finger drags a `drag=` source — the two do not exclude each other.
- Not lifted by: a right / middle button, `interactable="false"` (on it or an ancestor), `drag="none"`.
- **A hold button keeps its gesture.** A press on a `<Btn hold>` inside a source never lifts the source — the button charges as it would anywhere (a press elsewhere on the source lifts as before). `hold` and `drag=` on the **same** button: the hold wins and the button never lifts (`PUI-HOLD-DRAG`). A `<Btn longPress>` keeps its gesture the same way (`longPress` + `drag=` on one button is `PUI-HOLD-DRAG` too). → [`hold.md`](hold.md)

## What moves

**The source itself** is lifted — not a copy. It stays in its parent (ids, Screen, theme, bindings all intact) and:

- leaves its layout group's flow behind a **same-size placeholder**, so nothing around it shifts (a free-positioned parent needs none);
- is raised above **every Screen** — pages, modals (1000), toasts (2000), the tutorial overlay (3000) — at `UI.Drag.SortingOrder` (4000), and is **not clipped** by a list's viewport;
- follows the pointer 1:1.

Its own slot is empty meanwhile; `<Show on="lift@unit">` in the slot draws an outline there. To leave the source where it is and carry a picture of one of its images instead, see **A picture that follows (`dragGhost`)**.

## Targets

When something is lifted, every target that takes its kind is judged once:

- **armed** — it will take it: `drop-armed` fires, and it becomes hit-testable for the length of the drag (a click-through `<Frame>` target needs no `raycastTarget`). Outside a drag nothing about its clicks changes.
- **denied** — the kind matches but C# refused (`CanDrop`) or it is `interactable="false"`: it shows `drop-deny` while hovered, and a release there sends the source back.
- The source's **own container** (any target it sits inside) never arms — dropping it back where it was is not a drop.
- A target for **another kind** is see-through: hovering it finds the target around it.

**Hover is a raycast**, the same answer a click gets: a target under a modal backdrop, a blocker, the tutorial mask or another Screen cannot be dropped on; a target scrolled out of a list's viewport cannot either. While a drag hovers near the edge of a `<ScrollList>` that holds armed targets, the list scrolls.

## Hooks

### Source side: `lift` / `drop`

The same two values `<ScrollList reorder>` rows use, resolved **upward to the nearest drag source or list row** (the nearer wins):

| Value | Fires |
|---|---|
| `lift` | when it is picked up. `<Show on="lift">` = while lifted |
| `drop` | when it is put down — any outcome (landed, went back, cancelled) — as the flight **starts**, so `reverse-on="drop"` runs alongside it |
| `lift@<id>` · `drop@<id>` | for the source containing `<id>` (lexical scope, a path allowed) |

The trigger must be the source itself or inside it: `<Animation on="lift" reverse-on="drop" drag="unit">…</Animation>` (the Animation *is* the source), or `<Frame drag="unit"><Animation on="lift" …>`. A source inside a list row: a bare `lift` on the row root resolves to the **row**; use `lift@<source id>`. A bare `lift` / `drop` with neither around it: `PUI-LIFT-NO-SOURCE`.

### Target side

Resolved **upward to the nearest `drop=` control** (`@<id>` to name one):

| Value | Kind | When |
|---|---|---|
| `drop-armed` | state, paired with `drop-disarmed` | a drag this target will take is in progress |
| `drop-disarmed` | state | no such drag (also how it starts) |
| `drop-over` | state, paired with `drop-out` | that drag hovers here — releasing now drops here |
| `drop-deny` | state, ended by `drop-out` | a drag of a matching kind hovers here but is refused |
| `drop-out` | state | nothing hovers here (also how it starts). Ends `drop-over`, `drop-deny` and `drop-pending` |
| `drop-pending` | state, ended by `drop-out` | a drop here is **waiting for confirmation** (C# deferred it): the dragged thing waits over this target |
| `receive` | edge | something landed here (accepted) — as the landing starts |

- `<Show>` takes all but `receive`; blocks are independent (an armed, hovered slot shows both its `drop-armed` and `drop-over` blocks — layer them yourself). `<Show on="receive">` is an error: a moment, not a state.
- How it starts is established like `ready` / `cooling`: an `<Animation on="drop-out">` lands on its end state at open, a plain `<Trigger>` is not fired for it.
- `<Animation on="drop-over" reverse-on="drop-out" scale="1:1.06">` grows on hover and shrinks back however the hover ends (moved off, dropped, cancelled).
- A bare target value with no `drop=` around it: `PUI-DROP-NO-SOURCE`.

```xml
<Template name="EquipSlot">
  <Frame size="96x96" radius="10" color="@slot">
    <Show on="drop-armed"><Frame anchor="stretch" radius="10" borderWidth="2" borderColor="@accent"/></Show>
    <Animation on="drop-over" reverse-on="drop-out" scale="1:1.08" duration="0.1s">
      <Frame anchor="stretch" radius="10" color="@accent/0.2"/>
    </Animation>
    <Show on="drop-pending"><Icon name="ui:spinner" anchor="center" size="24x24"/></Show>
    <Frame id="equipped" anchor="stretch" drag="item">   <!-- what is equipped can be dragged out again -->
      <Image id="icon" anchor="stretch" margin="8"/>
    </Frame>
  </Frame>
</Template>

<HStack spacing="16">
  <EquipSlot id="weapon" drop="item"/>
  <EquipSlot id="armor" drop="item"/>
</HStack>
```

## Default look

- **Source:** with no `on="lift"` hook, a lift scales it to ×1.03 (0.12s) and the drop eases it back — the same default as a reorder row. Write any `on="lift"` hook (`<Animation>` / `<Trigger>` / `<Show>`) and the look is entirely yours. Relative to its own scale.
- **Target:** none. Hover feedback is always authored — every target should have at least a `<Show on="drop-over">`.

## Release

1. The structure goes back first (placeholder out, source back in the flow) — the picture stays where it was let go.
2. C# hears of it (`OnDrop`), synchronously, and updates the data.
3. The landing, over the already-updated screen:
   - **dropped:** the one active drag source of the same kind inside the target (a slot's card, which the push has just filled) flies in from where the source was let go, growing or shrinking from its size; the target fires `receive`. Zero or several such sources: nothing flies — animate `receive` instead. C# can name what lands or add flights (a swap's displaced card) — see the C# skill.
   - **released over nothing / a refusing target / rejected by C#:** the source flies home.
   - A place **scrolled out of sight** gets no flight: when where something would land is outside its `<ScrollList>`'s viewport (its centre), it is simply put there — see **From a scrolling list**.
   - With **`dragGhost`** the source never left: the picture lands, or fades — see **A picture that follows**.
4. `drop` fires on the source, every target goes back to `drop-out` / `drop-disarmed`.

### Waiting for confirmation

When a server has the final word, C# can **defer** the drop: the source flies over the target and waits there (the target shows `drop-pending`), then lands when C# accepts or flies home when it rejects. Nothing new can be lifted while a drop waits (a safety timeout gives up after `UI.Drag.PendingTimeout`, 10s by default). The target it waits over stays armed and `drop-over` (only the others let go); the source's Screen starting to close ends the wait (`OnEnd(Cancelled)`), while a push or a ReSolve only puts the source back and keeps waiting. The XML side is just `drop-pending`; the API is in the C# skill.

## Across Screens

A source in one Screen and a target in another (a bag page and an equipment modal) needs nothing special: the lifted thing draws above every Screen, the hover raycast sees every Screen, and the event says both Screens. Sizes: the lifted thing keeps its own Screen's scale while dragged and the landing grows / shrinks it into the target's. **Limitation:** a source on a `canvas="camera"` Screen dragged over an Overlay Screen draws under it (Overlay always draws above camera canvases) — keep both Overlay, or both on the same camera.

## From a scrolling list

A source can sit in a row of any `<ScrollList>` — `virtualize="true"` included — inside the row, or as the row itself (a card template whose root is the `<Btn>`):

```xml
<ScrollList id="bag" anchor="stretch" itemTemplate="BagCell" virtualize="true"
            columns="4" cellSize="60x80" spacing="4"/>

<Template name="BagCell">
  <Btn drag="item">                                <!-- the whole cell is picked up; a tap still clicks -->
    <Image id="icon" anchor="stretch" margin="4,4,16,4"/>
    <Text id="name" anchor="bottom-stretch" height="14"/>
  </Btn>
</Template>
```

- **The row being dragged stays.** A virtual list recycles the rows that scroll away; the one a drag was lifted from is kept — bound to its item, in its place — until the drag is over, however far the list scrolls meanwhile (the wheel, a second finger, `ScrollTo*`, edge auto-scroll). The other rows keep their places while it is lifted.
- **What C# gets is fixed at the lift:** `Data` is the source's `DragData` then, `SourceIndex` the item's index (in a sorted list, its position in the sorted order). `Source` is that row until the drop settles — read the item from the event, not from the row, afterwards.
- **Write `DragData` in every bind** (and `DragKind` if it depends on the item): a recycled row keeps whatever its bind did not write, the previous item's data included.
- **A push to the list cancels a drag from it**, as on any list — C# gets `OnEnd(Cancelled)`, never a drop of an item that moved. A list that refreshes on its own (a timer, server updates) holds its pushes while `UI.Drag.IsDragging` and pushes once on `UI.Drag.OnEnd`; the push from `OnDrop` is not held (`IsDragging` is already false there). → C# skill, **Drag and drop**.
- **Out of sight, no flight.** When the place a source would fly back to is scrolled out of its list's viewport, it goes back without a flight — no card crossing the UI around the list. The same for anything landing in a list.
- **Touch is unchanged** — hold 0.4s inside the list, a first move across a single-axis list lifts at once, a move along it scrolls (see **The gesture**).

## A picture that follows (`dragGhost`)

For copy semantics — a shop, a library, a palette: the thing stays where it is, and what follows the pointer is a picture of one of its images.

```xml
<ScrollList id="library" anchor="stretch" itemTemplate="LibCell" virtualize="true"
            columns="4" cellSize="80x96" spacing="4"/>

<Template name="LibCell">
  <Btn drag="item" dragGhost="icon" dragGhostSize="64x64">
    <Show on="lift"><Frame anchor="stretch" radius="8" borderWidth="2" borderColor="@accent"/></Show>
    <Image id="icon" anchor="top-stretch" height="64" margin="8,8,_,8"/>
    <Text id="name" anchor="bottom-stretch" height="20"/>
  </Btn>
</Template>
```

- **The source stays put:** it keeps its place in its layout, does not grow (no default ×1.03) and is not raised. It still **is lifted** — its `lift` / `drop` hooks fire, so `<Show on="lift">` draws "being dragged" on it (the outline above). A source in a virtual list keeps its row, as any source does.
- **The picture** is a copy of the named `<Image>` / `<Icon>` / `<RawImage>` as it looked when lifted: the sprite or texture, its colour or gradient, `type` and fill, `blur` / `glow` / `intensity` / `grayscale` / `tint`, `rotation` / `flip`, its own transparency. Not copied: the node's children, a state modulate (a pressed `<Btn>` darkening it), its ancestors' transparency and clipping, any animation — it is a still picture, and it catches no pointer. **One image:** an icon with a frame and a count around it travels as the icon (name the icon).
- **Drawn above every Screen** (`UI.Drag.SortingOrder`), not clipped by a list. **Size:** the node's size on screen (its ancestors' `scale` included), or fitted uniformly into `dragGhostSize`.
- **It slides from the node to the pointer** (0.12s), then follows it: **centred on a mouse**; with a **finger**, half its height plus 5mm **above the finger**, so the finger does not cover it — and **the drop is judged at the picture's centre**, not under the finger: hover states, edge auto-scroll and C#'s `ScreenPosition` all use that point. Near the bottom of the screen it comes down to the finger, so targets along the bottom edge stay reachable. A large picture sits far above the finger: give touch a smaller one (`dragGhostSize.portrait="48x48"`).
- **Dropped:** the picture flies into what now shows the drop — the target's one source of the same kind (the slot's card the push has just filled), or what C# names with `Land` — fitted to it, and is gone; that card does not fly itself. With nothing like that it flies into the target, shrinking to fit but never growing. `receive` fires as before.
- **Not dropped** (released over nothing or a refusing target, rejected, cancelled): the picture **fades where it is** over `dragDuration` — nothing flies back.
- **Waiting for confirmation:** the picture waits over the target; accepted, it lands; rejected or given up, it fades. A push or a ReSolve meanwhile leaves it waiting.
- Everything else is as without it: the gesture (0.4s hold in a scroller), arming, `DragData` read at the lift, cancellation, sound cues.
- The node must be an `<Image>`, `<Icon>` or `<RawImage>` inside the source, or the source itself — otherwise `PUI-DRAG-GHOST-ID`. At runtime a node that is missing, of another tag, or hidden at the lift (an empty slot's icon) warns once and the source itself is carried: switch `drag` off for what has nothing to drag.

## Cancellation

These end a drag at once: the source goes back without a flight, `drop` fires, C# gets no drop (`OnEnd` says `Cancelled`), and the rest of that gesture goes nowhere:

- a push / clear / `itemTemplate` change of the list the source lives in;
- **any** ReSolve — a Variant, theme, orientation or locale change;
- the source destroyed, hidden, disabled, or its `drag` turned off;
- the source's Screen closing; a modal or routed page opening above it;
- **Escape** / the gamepad's East (the press is spent on it);
- a touch the **system cancels** — a call, the notification shade, a system gesture, too many fingers, the app losing
  focus. It is never taken for a release: nothing is put into the target under the finger;
- `UI.Drag.Cancel()`.

The same signals hold while a source is only **pressed** — counting down its hold, or (mouse) waiting for its first move:
the press ends, nothing is lifted, no `OnLift` / `OnEnd`, and the rest of that gesture goes nowhere. A row re-bound under a
held finger (a push to its list) is therefore never lifted with its new item.

A target's Screen closing only takes its targets away; the drag goes on.

## Sound cues

`drag.lift` when it is picked up; `drag.land` when it goes into a target — the key looked up on the **target** first
(`<Frame drop="item" sfx="land:equip">`), then on the dragged element; `drag.return` when it goes home (let go over
nothing or a refusing target, a `Reject`, Escape — with `dragGhost`, the same moments fade its picture). A deferred drop raises nothing when let go and speaks at
`Accept` / `Reject`; `UI.Drag.Cancel()`, a push, a ReSolve, a close, a layer above, the pending timeout and a late answer
raise nothing. Not the same moments as the `drop` hook, which fires for any ending. → [`sfx.md`](sfx.md)

## Lint

| Code | When |
|---|---|
| `PUI-DRAG-VALUE` | `drag` is not a kind (incl. `true` / `false`), `drop` lists a non-kind, `dragHold` is not `auto` / a duration, `dragDuration` is not a duration, `dragGhostSize` is not `WxH` / `auto` (base and variants, through `class=` too) |
| `PUI-DRAG-HANDLE-ID` | `dragHandle="x"` but the source's subtree has no `id="x"` |
| `PUI-DRAG-GHOST-ID` | `dragGhost="x"` but the source's subtree (the source included) has no `id="x"`, or it is not an `<Image>` / `<Icon>` / `<RawImage>` |
| `PUI-DRAG-REORDER` | `drag=` on or inside a row of a `<ScrollList reorder="true">` (any variant) — two gestures would fight over one drag |
| `PUI-DRAG-CAROUSEL-CARD` | `drag=` on a `<Carousel>` card root (it repositions its cards) — put it on a node inside the card |
| `PUI-DROP-NO-SOURCE` | a bare `drop-armed` / `drop-disarmed` / `drop-over` / `drop-deny` / `drop-out` / `drop-pending` / `receive` with no `drop=` around it (template bodies and `@id` forms exempt) |
| `PUI-LIFT-NO-SOURCE` | a bare `lift` / `drop` with neither a `drag=` source nor a `<ScrollList>` row around it |
| `PUI-HOLD-DRAG` | `hold` (on in some configuration) and `drag=` (not `none`) on the same `<Btn>` — the hold wins, it never lifts ([`hold.md`](hold.md)) |

## Not in v1

Gamepad / keyboard drag and drop; a picture of a whole subtree following the pointer (`dragGhost` copies one image); dragging a row out of a sortable list; switching tabs / pages by hovering over them; several drags at once.
