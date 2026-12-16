# `<ScrollList virtualize>` — long lists, chat logs, item grids

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md) (the `<ScrollList>` section). C# side (keyed `BindItems`, `ScrollTo*`, `IsAtEnd` / `OnAtEndChanged`): scripting-promptugui-csharp → **List / option push**.

A plain `<ScrollList>` builds a row for every item and lays all of them out, so every push costs time in proportion to the number of rows — fine for tens of rows, felt at a few hundred (a chat channel of wrapping messages: ~6 ms per message at 20 rows, ~70 ms at 200, desktop editor). `virtualize="true"` builds only the rows near the viewport — about a screenful plus a row on either side — and stands in for the rest of the list with empty space of the right height. A push, a scroll and a frame then cost about the same at 100 items as at 10,000 (a few ms per message in the desktop editor, where a plain list of 1,000 rows takes about a quarter of a second with a key and several seconds without). What still grows with the item count is each push's key diff and copy — a fraction of a microsecond per item, ~15 ms per push at 100,000.

```xml
<ScrollList id="chat" itemTemplate="ChatRow" width="stretch" height="stretch"
            virtualize="true" stickToEnd="true" spacing="4" padding="8"/>

<Template name="ChatRow">
  <HStack width="stretch" spacing="4" childAlign="upper-left">
    <Text id="time" width="44" fontSize="14"/>
    <Text id="body" width="stretch" wrap="true"/>
  </HStack>
</Template>
```

```csharp
var chat = screen.Get<ScrollList>("chat");
chat.BindItems(messages,                   // Observable<IReadOnlyList<Message>> — bind ONCE, push through it
    (IControl row, Message m) =>
    {
        row.Get<Text>("time").TextValue = m.Time;
        row.Get<Text>("body").TextValue = m.Body;
    },
    key: m => m.Id)                        // rows — and the scroll anchor — follow their messages
    .AddTo(screen);
```

## When to use it

Hundreds of rows or more, or a list that keeps growing: chat, logs, feeds, leaderboards — and grids of cards (inventories, collections, card libraries; see **Grids** below). Below a few dozen rows a plain list is simpler and just as fast; a card grid is worth virtualizing sooner, since every card is a dozen nodes or more.

## Attributes

| Attribute | Type | Default | Meaning |
|---|---|---|---|
| `virtualize` | bool | `false` | Build only the rows near the viewport. **Decided once, when the list is built** (it picks Content's layout group): a variant or a theme cannot switch it. |
| `stickToEnd` | bool | `false` | While the viewport is at the end, pushes and size changes keep it there, and the first push opens at the end. Works on plain lists too; variant-switchable. |

Everything else works as on a plain list: `spacing`, `padding`, `mask`, `frame`, procedural surfaces, the `<Scrollbar>` part. Until the first `BindItems` the list is an ordinary one — static placeholder children render (in UI Preview too) and the first push destroys them, as usual. Wrap placeholders in `<Preview>` (main `SKILL.md`, **Preview-only content**) and the game never builds them.

**A vertical list — one column or a grid.** `virtualize` works with `columns` (see **Grids**), but not with `direction="horizontal"`, `reorder` or `reuseItems="false"`, and not with a height that grows with the rows — `height="hug"` / `clamp(min, hug, _)` let the viewport show every row, so every row would be built (a capped `clamp(_, hug, N)` is fine). Whether a virtual list is a grid or one column is decided when it is built, like `virtualize` itself. The runtime warns once and falls back; the CLI reports each as an error:

| Code | Trigger | At runtime |
|---|---|---|
| `PUI-SCROLL-VIRTUAL-LAYOUT` | with `direction="horizontal"` (base or any variant), or `columns` that is a grid (≥ 1) in some variants and one column (`0`, or not written) in others | horizontal: not virtualized — every row is built; grid ↔ column: keeps the shape it was built with |
| `PUI-SCROLL-VIRTUAL-REORDER` | with `reorder="true"` (base or any variant) | drag-to-reorder stays off |
| `PUI-SCROLL-VIRTUAL-REUSE` | with `reuseItems="false"` | ignored — a virtual list always recycles |
| `PUI-SCROLL-VIRTUAL-HUG` | an unbounded hug height (base or any variant) | works, but builds every row |
| `PUI-SCROLL-VIRTUAL-VARIANT` | any `virtualize.<variant>=` | the value at build time stays |
| `PUI-SCROLL-VIRTUAL-TEMPLATE` | no `itemTemplate` | `BindItems` throws |

All of them read through `class=` too.

## What changes for the bind callback

The plain-list contract holds as is — write every property unconditionally, subscribe per row with `.AddTo(row)` (C# skill, **List / option push**). On top of it:

- **Only realized rows are bound — and scrolling binds too.** A row scrolling out is handed to the item scrolling in and bound again. A push rebinds every realized row, as on a plain list.
- **Subscriptions made in `bind` go on the row: `.AddTo(row)`.** The list releases them before it rebinds or parks the row. A click handler put into a bag of your own that you only clear on your next push piles up while the user scrolls — the recycled row then fires the handlers of every item it showed.
- **A row keeps nothing that `bind` does not write.** State put on a row from outside — an expanded detail block, a text set by a click handler, a running animation — leaves with the row when it is recycled for another item. Keep such state in the item and write it in `bind`.
- **Clickable `<link>`s in a row**: subscribe `Text.OnLinkClicked` inside `bind` with `.AddTo(row)`. The id is read from the text on screen when the click lands, so a recycled row reports the links of the message it shows now (C# skill, **Events & subscriptions**).
- **Drag sources in rows work** — `drag=` inside a row or on the row itself. Write `DragData` in every bind like everything else. The row a drag is lifted from stays realized and bound to its item until the drag is over, even scrolled far away (it is not counted in `SlotCount` while out of the window); a push to the list cancels the drag — hold pushes while `UI.Drag.IsDragging`. → [`drag-drop.md`](drag-drop.md), **From a scrolling list**.
- **Hold buttons in rows (`<Btn hold>`)** — a row handed to another item (scrolled out and recycled, parked) ends a hold on it, and so does a push **without keys** (row *i* may show another item afterwards). Push with a key and a row that keeps its item keeps its hold. The same holds on a plain list. → [`hold.md`](hold.md)
- **Do not filter by hiding rows.** A row hidden by `bind` (`Hidden = true`, `flow="false"`) takes no space, but the list warns once: push the filtered items instead.
- **Rows may differ in height** — wrapping text is fine. A row is measured when it is built; items never built use the average so far — the average of their own row template when the list has several (below). The scroll position does not jump while estimates get corrected (anchoring, below).
- **Each row lays out on its own.** Only the rows a sync binds are laid out; the rest only move, so a scroll step costs about one row's layout whatever the window holds. A change inside a row from outside `bind` (a text set later, a `<Collapsible>` opening) lays out that row alone, and the rows after it follow in the same frame. Content's own layout group and size fitter are switched off from the first push on — the list places the rows itself; leave them alone.
- **`SlotCount` and the rows are the realized ones**; `ItemCount` is the number of items in the last push. Rows that scrolled out wait, inactive, in a `Pool` node under the list and are still alive — a walk over the list's descendants sees them.
- **Each push is copied** into the list's own buffer (no allocation once it has grown): `bind` runs later, while scrolling, so changing your list after pushing it changes nothing on screen until the next push. Pushing the same `List<T>` instance again is fine.
- **A hidden list only stores pushes.** Of four stacked chat channels only the shown one builds and binds rows; a hidden one does that when it shows (a push to it is just the key diff and the copy). Until then its rows still show the older data.
- **Errors are logged, not thrown at the pusher.** A push travels through R3: a duplicate or null key rejects that push, and a throwing `bind` is reported after the rest of the window was bound — both through R3's unhandled-exception handler. A `bind` that throws while scrolling is logged as an error with the row's source location.
- **A table's rows are these rows** (a list with `<Column>` children, [`controls-table.md`](controls-table.md)): window, measuring, keys, the pool, anchoring and sticky edges are unchanged. A row is made over once when it is built (its cells moved into column slots) and takes the current sideways offset when it enters the window. In `bind`, get cells by id as before; never re-parent or destroy a cell — hide the cell itself to leave one empty. In a sorted table, indexes (`ScrollToIndex`, `ItemCount`) are positions in the sorted order.

## Rows of several forms: a template per item

A feed whose rows come in forms — a header line, a card, a one-line entry — does not need one template that holds every form and a `bind` that hides all but one: every row would carry every form, and a recycled row would be any form. List the forms' templates in `itemTemplate`, space-separated, and pick one per item in C#:

```xml
<ScrollList id="feed" itemTemplate="FeedHeader FeedCard FeedLine" virtualize="true" spacing="2"/>
```

```csharp
feed.BindItems(items,
    item => item.Kind switch { Kind.Header => "FeedHeader", Kind.Line => "FeedLine", _ => "FeedCard" },
    (IControl row, Entry item) => { /* write the fields of this item's form */ },
    item => item.Id)
    .AddTo(screen);
```

- **A row only ever shows items of its own template.** A scroll hands a row leaving the window to an entering item of the same template, else takes a parked one of that template, else builds one; the pool keeps rows per template. After a push, a row whose item now asks for another template is replaced.
- **The selector returns a listed name, or null for the first.** It runs once per item per push. A name `itemTemplate` does not list rejects the whole push (logged through R3, like a duplicate key) and the list keeps the previous one. Without a selector every item uses the first template.
- **Estimates are per template**: an item not built yet is estimated from the rows of its template that were measured (from all rows until one of its template is), so a short header and a tall card are not averaged into one guess.
- **`bind` is called with the row of the item's template** — write that form's fields; there is nothing to hide. `TSlot` must fit every template's root (usually `IControl`).
- A variant may switch `itemTemplate` to another list: the realized rows are rebuilt; an item whose name the new list lacks is shown with the first template and the list warns once.
- Works the same in a grid (cells per template, all `cellSize`) and in a plain list (a row is reused only for an item of its template). A table takes one template (`PUI-TABLE-TEMPLATE`). A name listed twice is a parse error.

## Grids

`virtualize="true"` on a list with `columns` ≥ 1 (and the `cellSize` every grid needs) makes a **virtual grid**: only the cells of the rows near the viewport exist — about (rows on screen + 3) × columns, whatever the item count — and Content is as tall as the whole grid.

```xml
<ScrollList id="bag" anchor="stretch" itemTemplate="Card" virtualize="true"
            columns="4" columns.portrait="6" cellSize="60x80" cellSize.portrait="52x72"
            spacing="4" padding="4,0">
  <Scrollbar overlay="true"/>
  <Preview><Card name="Placeholder"/></Preview>   <!-- UI Preview only: never built in the game -->
</ScrollList>
```

```csharp
bag.BindItems(inventory,                                    // Observable<IReadOnlyList<Item>> — thousands are fine
    (IControl card, Item it) =>
    {
        card.Get<Text>("name").TextValue = it.Name;         // write everything: the cell is recycled for other items
        card.Get<Frame>("sel").Hidden = it.Id != selectedId;
        ((Btn)card).OnClick.Subscribe(_ => Pick(it.Id)).AddTo(card);   // on the card, not on a bag of yours
    },
    key: it => it.Id).AddTo(screen);
```

- **Exact geometry.** Every cell is `cellSize`, so nothing is measured or estimated: the window is cut by whole rows (one row of margin above and below), and the scrollbar is exact from the first push.
- **Columns and cell size may change per variant** — four columns in landscape, six in portrait. The window is re-cut on the new grid and the item at the top of the view stays at its height (it may land in another column). `spacing` / `padding` likewise.
- **A grid stays a grid.** A variant that turns the grid into one column (`columns="0"`, or no `columns` in the base) is `PUI-SCROLL-VIRTUAL-LAYOUT`: the list keeps the shape it was built with.
- **A cell hidden by `bind` keeps its cell** — the cells after it do not move up (in one column a hidden row collapses). The list warns once: filter the items instead.
- **Cells are `cellSize` when `bind` runs**, so a callback that measures the cell (to pick an image resolution) sees its real size — on plain grids too.
- **Items inserted or removed in front reflow the grid**: the anchored item keeps its height on screen but may move to another column — that is the grid reflowing, not the view jumping.
- **`ScrollToIndex(i)`** puts item *i*'s row at the top of the viewport.
- Whether switching tabs or filters should return to the top is the host's call: with a key, a push that replaces every item goes back to the start (its anchor is gone); one that keeps some items stays on the next surviving one. Call `ScrollToStart()` where a new list should start at the top.

## Scroll position: sticky edges and anchoring

The list **remembers** whether it sits at an edge. Only the user moving the content — a drag, the wheel, the bar, a fling, a bounce — re-reads that from the geometry; a row changing height, the scrollbar appearing or the viewport resizing never does. That is why a chat stays at the bottom while its rows rewrap. `ScrollTo*` sets it too.

Whenever a push lands or rows are re-measured, the list keeps one thing in place:

1. **A sticky edge** — the start by default; the end with `stickToEnd="true"` (the start is then not sticky). Content shorter than the viewport is at both edges.
2. **Otherwise the first visible row**, exactly where it is on screen — found again by key after a push. If its item is gone, the next surviving item takes its place.
3. **A first push**, or a push from another `BindItems` subscription, opens at the start — at the end with `stickToEnd`.

| Situation | Result |
|---|---|
| Chat at the bottom, a message arrives (the oldest trimmed or not) | still at the bottom |
| Chat scrolled up into history, a message arrives and the oldest is trimmed | nothing moves |
| Chat at the top loading older history (prepended) | the message being read stays put |
| Leaderboard at the top, a new first place is inserted | still at the top, showing it |

While the user drags or the list coasts, the list only shifts the content by what its anchor moved — it never snaps, and an elastic bounce at either end plays out; a push lands on a valid position once the list is at rest.

A plain list (no `virtualize`) keeps its scroll offset across a push, as it always has; `stickToEnd` works on it with the same remembered edge.

## Scrolling from code

`ScrollToStart()`, `ScrollToEnd()` and `ScrollToIndex(i)` jump at once (a fling stops); `ScrollToIndex` puts item *i*'s top edge at the viewport's top edge, clamped to what can be scrolled — it counts items on a virtual list, rows (static ones included) on a plain one. On a hidden list they take effect when it shows. `ScrollIntoView(control)` scrolls the least that shows a control inside the rows whole, and follows it while it moves (a row unfolding) until it settles — on a virtual list the control must sit in a realized row; `ScrollToIndex` reaches any item. `IsAtEnd` reads the current layout; `OnAtEndChanged` gives the current value on subscribe and then each change — the "↓ new messages" button:

```csharp
var more = screen.Get<Btn>("more");
chat.OnAtEndChanged.Subscribe(atEnd => more.Hidden = atEnd).AddTo(screen);
more.OnClick.Subscribe(_ => chat.ScrollToEnd()).AddTo(screen);
```

## Recipe: a chat capped at 1,000 messages

```csharp
var log = new List<Message>();                          // yours — each push is copied, so reuse it
var feed = new Subject<IReadOnlyList<Message>>();       // a Subject re-emits the same instance;
chat.BindItems(feed, Bind, key: m => m.Id).AddTo(screen);   // a ReactiveProperty would dedupe it

void OnMessage(Message m)
{
    log.Add(m);
    if (log.Count > 1000) log.RemoveAt(0);              // trim the oldest
    feed.OnNext(log);                                   // key diff + copy are O(n); the rest is O(window)
}
```

With `stickToEnd="true"` the chat follows new messages while it is at the bottom, stays on the message being read while the user is scrolled up, and the trim at the top does not move it.
