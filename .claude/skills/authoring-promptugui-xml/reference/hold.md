# `<Btn hold>` — hold to confirm (and `longPress`)

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md) (the `<Btn>` section). The `holding` / `hold-idle` / `hold-done` / `hold-cancel` / `hold-short` event vocabulary is also listed in [`animations.md`](animations.md), the two `<Show>` states in [`states.md`](states.md), the cues in [`sfx.md`](sfx.md). C# side (`Hold`, `DefaultHold`, `OnHold`, `HoldProgress`, `UI.Navigation.SubmitHeldProbe`): scripting-promptugui-csharp → **Hold to confirm**.

A button that has to be **held** before it acts — for destructive or costly actions (scrap, overwrite, spend). The button fills from left to right while it is held; when it is full it clicks — `OnClick`, `on="click"`, a `<Popover on="click@…">` — exactly once. Letting go early does nothing, and never clicks.

```xml
<!-- the simplest: hold 0.6 s, the default fill -->
<Btn id="confirm" hold="0.6">Hold to confirm</Btn>

<!-- the project's default duration; a gradient fill and a tremble -->
<Btn hold="true" holdColor="to right, accent/0.3, accent/0.8" holdShake="2" radius="10" color="surface">
  <Text anchor="center">Upgrade</Text>
</Btn>

<!-- your own bar: the library writes its value and draws no default fill -->
<Btn hold="1.2s" holdFill="charge" radius="12" color="surface">
  <Progress id="charge" anchor="stretch" mode="fill" radius="12" fillColor="to right, #3cf, #9ff"/>
  <Text anchor="center">Overload</Text>
</Btn>

<!-- in a style; off in a variant -->
<Style name="btn-danger" hold="true" holdColor="danger/0.5"/>
<Btn class="btn-danger">Delete</Btn>
<Btn hold="0.6" hold.pc="0">Discard</Btn>   <!-- a plain button on PC -->
```

## Attributes

| Attribute | Type / values | Default | Notes |
|---|---|---|---|
| `hold` | `true` \| duration \| `false` / `none` / `0` | off | How long the button must be held. `true` = the project default (`PromptUGUISettings.holdDuration`, 0.6 s when there is no settings asset; values below 0.05 count as 0.05). A duration is `0.6` / `0.6s` / `600ms`. **Runtime-owned**: once C# writes `Btn.Hold`, a ReSolve no longer replays the XML value (like `interactable`). A bad value (`auto`, a negative number) warns and keeps the previous one (`PUI-HOLD-VALUE`). |
| `holdColor` | colour — token / hex / gradient / `/alpha` | `white/0.3` | The default fill's colour. A gradient is laid along the whole button and then cut, so at 30 % you see its first 30 % (as on `<Progress>`). Not used with `holdFill`. |
| `holdFill` | id of a `<Progress>` inside the button | — | Shows the hold on that `<Progress>` instead of the default fill: its `Value` is written every frame (0..1, 1 when full, 0 on a cancel or the release — no tween). Looked up in the button's subtree, not inside a nested `<Btn>`; looked up again on every ReSolve. Not found / not a `<Progress>`: one warning and the default fill (`PUI-HOLD-FILL`). |
| `holdShake` | non-negative number (design pixels) | `0` | How far, at most, the button trembles while it charges; it grows with the square of the progress. `0` = still. |

All four work in `<Style>` / theme styles and take variant overrides; they only mean something on a `<Btn>`. `holdColor` / `holdFill` / `holdShake` are not runtime-owned — a C# write applies at once and the next ReSolve replays the XML (like any colour). `hold`, `holdColor`, `holdFill` and `holdShake` written without a `hold` are not reported: code, a class, a theme or a variant may turn the hold on.

## The gesture

| Phase | What it is | XML state | `OnHold` | Fill / shake |
|---|---|---|---|---|
| idle | no tracked press | `hold-idle` | 0 | hidden / still |
| charging | a tracked press, the timer runs | `holding` | `p` every frame | follows `p` / `holdShake × p²` |
| done | full, `OnClick` fired, waiting for the real release | `hold-idle` | 1 | full / still |
| spent | ended before full (slid off, voided), waiting for the real release | `hold-idle` | 0 | hidden / still |

- **Starts** on a left press (a touch counts as left) or a Submit (below), when the button is interactable and active (its ancestors' `CanvasGroup`s included) and idle. The press is a hold press from then on, whatever happens to `hold` later. A press on a greyed-out hold button is refused on release as on a plain one (`btn.deny`); right and middle buttons do nothing.
- **Charges on unscaled time** — a pause menu's button still confirms at `timeScale = 0`. One long frame advances it by at most 0.1 s, so a hitch never completes a hold by itself.
- **Full**: in this order — the `hold-done` cue, `OnHold(1)`, the click (`OnClick`, `on="click"`, `<Popover on="click@…">`, all seeing a user action), then `hold-idle`, then `hold-done`. Once per press: the button then waits for the real release, even if it is greyed out and back in between.
- **Ends early**, every way reporting the `hold-cancel` cue, `OnHold(0)`, then `hold-idle` and the `hold-cancel` edge:

| End | When | Then |
|---|---|---|
| short | the tracked pointer is released where a plain button would have clicked: over the button, not turned into a drag, the button interactable, not a system cancel — or Submit released with the focus still on the button. Also fires `hold-short` | idle |
| released | any other release of the tracked pointer: a scroll took the drag over, released outside, a system-cancelled touch | idle |
| slid off | the tracked pointer leaves the button while charging | spent until the release |
| voided | one of the conditions below | spent until the release (idle at once when the pointer can no longer be seen: hidden, destroyed, focus lost) |

- **The real release** (from done or spent) reports nothing — no click, no deny, no cue, no edge. `OnHold` drops from 1 to 0 after a full hold.
- Other fingers do not affect the tracked one. A press on the button while it is done / spent (or another finger is charging it) is ignored. One press is at most one round.

### What voids a hold

| Condition | |
|---|---|
| The button stops being interactable (itself or an ancestor `CanvasGroup`) | checked once per frame, so a refresh that greys everything and restores it in the same frame does not interrupt the hold |
| The button is hidden, its page switched away, deactivated or destroyed | the next frame |
| `hold` changes (to 0 included) while charging | |
| The Screen starts closing | |
| A layer opens above it (a modal, a routed page, a popup) | holds on a lower-sorted root canvas end |
| Its `<ScrollList>` row stops showing its item (retired, parked, handed to another item) | |
| A `BindItems` push **without keys** to its list | row *i* may show another item afterwards — a keyed push keeps the holds of rows that keep their item |
| The application loses focus | |
| Submit: the focus moves away | |

A ReSolve (variant / theme / orientation change) does **not** void a hold; the progress carries on.

## The default fill

Built on a button that has a `hold` and no `holdFill` (at apply time, or on the spot when C# turns the hold on): a layer named `__HoldFill` right above the button's background and under its content, switched off while idle, never destroyed.

- **Procedural button** (any `radius` & co): a panel in the button's own shape, filled with `holdColor` and cut flat from the left (`<Progress mode="fill">`'s cut) — vertex data, so a hold never creates a material.
- **Sprite button**: the same panel, masked by the sprite the background shows right now — its `pressedSprite` while held. A background with no sprite is a plain rectangle.
- It **covers the whole shape, border included**. The default colour is translucent so a border shows through; to keep a border on top, draw your own fill with `holdFill`.
- It is part of the background: `*Modulate` reaches it (held = pressed, so `pressedModulate` darkens the fill too) and so does the default disabled grey; `*Color` (absolute, background only) does not.
- Left to right only (v1).

## The shake

`holdShake="N"` moves the content (in the same holder `pressedOffset` uses — the two add up) and the background's mesh (`Image`, procedural surface, the fill) by the same offset, `N × p²` times a pair of 20–30 Hz sines. The button's RectTransform, its hit area and the layout never move — the input module raycasts every frame, so a moving hit area would make the pointer "slide off". Zero when done, cancelled, voided or idle. Whole design pixels under `scale-mode="pixel"`.

A content child with its own `raycastTarget="true"` moves with the holder, by at most `holdShake`. For a one-off wobble after a short press use `<Animation type="shake" on="hold-short@<id>">` (the release has already happened then).

## XML triggers

`on=` / `reverse-on=` values on `<Trigger>` / `<Animation>` / `<Show>`. A bare one resolves **upward** to the nearest `<Btn>` (like `state-*`); `@<id>` names one (lexical scope, paths allowed). Any `<Btn>` is a source, with or without `hold` (C# may turn it on later).

| Value | Fires |
|---|---|
| `holding` | the button starts charging. A persistent pair with `hold-idle` |
| `hold-idle` | it stops charging: full, any cancel — and the state found at open (established, never fired: no "idle" sound each time the Screen opens) |
| `hold-done` | edge: full (right after `OnClick`) |
| `hold-cancel` | edge: ended before full, for any reason — short, released, slid off, voided |
| `hold-short` | edge: the subset of `hold-cancel` that would have been a click on a plain button — the place for a "hold it" hint. Right after `hold-cancel` |

- `<Show on="holding">` / `<Show on="hold-idle">` — registration style like `ready` / `cooling`, no Normal fallback, independent of the button's `state-*` blocks; `hold-idle` shows from the first frame. An edge on `<Show>` is an error (`PUI-HOLD-SHOW-EDGE`, and `UI.Open` throws).
- A bare value with no `<Btn>` around it, or an `@id` naming something else, throws at `UI.Open` (`PUI-HOLD-NO-SOURCE`). An `<Animation>` wrapping the whole button is outside it — use `@id`.
- `reverse-on=` takes all five. `reverse-on` and `loop` exclude each other, so "pulse while held" is a `loop` `<Animation>` inside `<Show on="holding">` (it starts the first time the block shows).

```xml
<Btn hold="0.8" holdShake="1.5">
  <Show on="holding"><Image anchor="stretch" sprite="ui:btn-glow"/></Show>
  <Animation on="hold-done" type="pulse" duration="0.15s">
    <Frame anchor="stretch"><Text anchor="center">Recycle</Text></Frame>
  </Animation>
  <Show on="hold-idle"><Text anchor="bottom" fontSize="12">Hold</Text></Show>
</Btn>

<!-- the whole button wobbles on a short press: the Animation is outside it, so @id -->
<Animation on="hold-short@scrap" type="shake" duration="0.2s">
  <Btn id="scrap" hold="0.8">Scrap</Btn>
</Animation>
```

## Sound cues

A hold button raises `btn.hold` when it starts charging, `btn.hold-done` when it is full (in place of that press's `btn.click`) and `btn.hold-cancel` when it ends before full — and never `btn.click`. **Every `hold` is followed by exactly one `hold-done` or `hold-cancel`**: `hold-cancel` is raised even when code ended the hold (a grey-out, a list push), while the Screen closes, and from a teardown — it is the host's signal to stop a charge sound (`cue.Action == "hold-cancel"`, `cue.Source` the button). Muting it alone (`hold-cancel:none`) leaves a charge sound running.

A bare key covers all three (`sfx="charge"` → three cues keyed `charge`, told apart by `Action`); key them apart with `sfx="hold:charge hold-done:confirm"` (`hold-cancel` keeps `btn.hold-cancel`). `sfx="none"` mutes all three; `deny` still answers only to `deny:`. Starting a scroll on a hold button in a list raises `hold`, then `hold-cancel` one drag threshold later — a host can delay the charge sound by a few tens of milliseconds and skip it when `hold-cancel` arrives first. → [`sfx.md`](sfx.md)

## Submit (keyboard / gamepad)

Submit on a focused hold button charges for as long as the key is down; the button shows Pressed the whole time. Releasing the key early is a short press; moving the focus away voids it. The key is read from the current input module — the Input System UI module's `submit` action (the host's bindings included) or the legacy module's submit button. With any other module set `UI.Navigation.SubmitHeldProbe` (C#); without one a Submit on a hold button is ignored, with one warning. The first Submit that only wakes the gamepad cursor starts nothing. A key still held from a press that opened a new Screen does not start a hold button that is selected there — a new press does. → [`navigation.md`](navigation.md)

## With drag and drop, reorder, lists

- **Inside a `drag=` source or a `reorder` row** a press on a hold button keeps its gesture: the source / row does not lift from it (the rest of the source lifts as before) — the courtesy a row's own drag controls already get. `hold` and `drag=` on the **same** button: the hold wins and the button never lifts (`PUI-HOLD-DRAG`).
- **In a `<ScrollList>`**: starting a scroll on a hold button cancels the hold (a release that a drag took over is never `hold-short`). Pushes: see *What voids a hold* — push with keys so a row that keeps its item keeps its hold. → [`virtualize.md`](virtualize.md), [`drag-drop.md`](drag-drop.md), [`reorder.md`](reorder.md)

## Lint

| Code | When | At runtime |
|---|---|---|
| `PUI-HOLD-VALUE` | `hold` is not `true` / `false` / `none` / a duration (a negative number, `auto`, anything else); `holdShake` is not a non-negative number. Base and variants, through `class=` too | warns, keeps the previous value |
| `PUI-HOLD-FILL` | `holdFill` names no `<Progress>` in this button's subtree (a nested `<Btn>` does not count); a template body is judged in its own scope | warns once, default fill |
| `PUI-HOLD-INERT` | `holdFill` and `holdColor` both written **inline** on one element (a style's are not judged) | — |
| `PUI-HOLD-DRAG` | `hold` (any value that is on: base / variant / `class=`) and `drag=` (not `none`) on the same element | the hold wins; the button never lifts |
| `PUI-HOLD-NO-SOURCE` | a bare `holding` / `hold-idle` / `hold-done` / `hold-cancel` / `hold-short` (`on=` or `reverse-on=`) with no `<Btn>` around it; an `@id` naming something that is not a `<Btn>` | `UI.Open` throws |
| `PUI-HOLD-SHOW-EDGE` | `<Show on="hold-done">` / `hold-cancel` / `hold-short` | `UI.Open` throws |

## Long press (`longPress`)

`longPress` keeps the button's click and adds a second action behind a long press — a mode switch, a "more options" —
without taking any room:

```xml
<Btn id="go" longPress="true">Go</Btn>      <!-- tap = OnClick; hold for the project default = OnLongPress -->
<Btn id="go" longPress="0.5">Go</Btn>
```

- **Values** as `hold`: `true` (the same project default, `PromptUGUISettings.holdDuration`), a duration (`0.5` / `0.5s` /
  `500ms`), or `false` / `none` / `0` for none. Anything else is `PUI-LONGPRESS-VALUE` (warned, previous value kept).
- **A shorter press is the ordinary click** — `OnClick`, the `btn.click` cue, `deny` on a greyed-out button — exactly as on
  a plain button.
- **Held to the end** (the finger or the key still down): the `btn.long-press` cue, then `OnLongPress`. The release that
  ends it neither clicks nor denies — even if the handler greyed the button out.
- **Ended early** (slid off, voided by everything in *What voids a hold*): no long press, and the release follows the
  plain-button rules. A long press released off the button does not swallow the next click.
- **Nothing shows or sounds while it charges**: no fill, no shake, no charge cue; `OnHold` / `HoldProgress` stay `0` and the
  `holding` / `hold-*` triggers do not move. It is a hidden gesture — give feedback from `OnLongPress` (a sound, a toast,
  the button's own look changing).
- **Submit**: a focused long-press button does not click on the key's press; it charges while the key is down (Pressed the
  whole time). Let go early → the click (with its `btn.click` cue); held to the end → the long press, and the key's
  release clicks nothing; focus moved away → nothing. Without a readable Submit key (a custom input module and no
  `UI.Navigation.SubmitHeldProbe`) the Submit clicks at once, as on a plain button, and a long press by Submit is not
  available (warned once).
- **With drag and drop / reorder**: same as a hold button — a press on it never lifts the source or row around it;
  `longPress` and `drag=` on the same button is `PUI-HOLD-DRAG`.
- **With `hold`**: the hold wins (it takes every press), the long press never fires — `PUI-LONGPRESS-HOLD`, warned once at
  runtime.
- **Not runtime-owned**: a ReSolve replays a `longPress` written in the XML (the button's one runtime-owned attribute is
  `hold`). Drive it from the XML / a variant, or leave it out of the XML and set `Btn.LongPress` from C#.

| Code | When | At runtime |
|---|---|---|
| `PUI-LONGPRESS-VALUE` | `longPress` is not `true` / `false` / `none` / a duration. Base and variants, through `class=` too | warns, keeps the previous value |
| `PUI-LONGPRESS-HOLD` | `hold` and `longPress` both on (any configuration) on one `<Btn>` | the hold wins; warns once |

C# side (`LongPress`, `OnLongPress`): scripting-promptugui-csharp → **Hold to confirm** → *Long press*.

## Not in v1

A long press that repeats, an `on="long-press"` trigger, a long-press progress API, a long press on `<Toggle>` / `<Tab>`.
A fill direction other than left to right; a hold on `<Toggle>` / `<Tab>` / list rows; a "hold to repeat" (auto-fire) mode; per-state `holdIntensity` (intensity is a material key — layer a brighter `<Show on="holding">` instead).
