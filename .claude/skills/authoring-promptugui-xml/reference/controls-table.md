# Tables — `<ScrollList>` with `<Column>` children

A `<ScrollList>` with `<Column>` children is a **table**: a header row of clickable column titles above
the rows, every row's cells lined up in columns, the leading columns optionally **frozen** while the rest
scroll sideways, and sorting by a click on a title. It is still the same list — `itemTemplate`,
`BindItems` (with or without a key), `virtualize`, the pool, anchoring, `stickToEnd`, static placeholder
rows all work as before. The mode is fixed when the list is built (like `virtualize`).

```xml
<Template name="MemberRow">
  <Param name="name"/> <Param name="level"/> <Param name="score"/> <Param name="recent"/> <Param name="region"/>
  <!-- the root positions its children freely: a <Frame>, or a <Btn> for a row that is clicked as a whole -->
  <Btn class="table-row" width="stretch" height="18">
    <Frame class="row-rule" anchor="bottom-stretch" height="1"/>  <!-- decoration: no column claims it, stays on the row -->
    <Text id="name"   anchor="stretch" margin="0,4" wrap="false" overflow="ellipsis">{{name}}</Text>
    <Text id="level"  anchor="stretch" margin="0,4" align="right">{{level}}</Text>
    <Text id="score"  anchor="stretch" margin="0,4" align="right">{{score}}</Text>
    <Text id="recent" anchor="stretch" margin="0,4" align="right">{{recent}}</Text>
    <Text id="region" anchor="stretch" margin="0,4" wrap="false" overflow="ellipsis">{{region}}</Text>
    <HStack id="actions" anchor="stretch" margin="0,2" spacing="2" childAlign="middle-right">
      <Btn id="promote" width="40" height="14">Promote</Btn>
      <Btn id="remove"  width="40" height="14">Remove</Btn>
    </HStack>
  </Btn>
</Template>

<ScrollList id="members" anchor="stretch" itemTemplate="MemberRow" virtualize="true"
            headerHeight="18" frozenColumns="0" frozenColumns.portrait="1" sortBy="level">
  <Column cell="name"    width="88" grow="1" sort="asc">Name</Column>
  <Column cell="level"   width="40" sort="desc" align="right">Level</Column>
  <Column cell="score"   width="52" sort="desc" align="right">Score</Column>
  <Column cell="recent"  width="52" sort="desc" align="right">7 days</Column>
  <Column cell="region"  width="64">Region</Column>
  <Column cell="actions" width="88"/>
  <Scrollbar overlay="true"/>
  <Scrollbar axis="horizontal" overlay="true"/>
  <MemberRow name="Placeholder" level="12" score="3,200" recent="140" region="North"/>  <!-- preview row; the first BindItems destroys it -->
</ScrollList>
```

## The list's table attributes

| attribute | type | default | meaning |
|---|---|---|---|
| `headerHeight` | number | `32` | Height of the header row. The viewport and the vertical bar start below it. `0` = no header (the columns still lay the cells out; sort from C#). |
| `frozenColumns` | int ≥ 0 | `0` | How many leading columns do not scroll sideways. Varies with variants (freeze on a narrow screen, not on a wide one). Out of range → `PUI-TABLE-FROZEN`; at runtime it is clamped to the column count. |
| `sortBy` | a column's `cell` | none | The first sort, in that column's `sort` direction. **Runtime-owned**: once a header click or C# (`SortBy` / `ClearSort`) changed the sort, a ReSolve does not put it back (like `<Tab isOn>`). Must name a column with `sort="asc|desc"` (`PUI-TABLE-SORTBY`). |

Still available: `virtualize`, `itemTemplate`, `spacing` (between rows), `padding` (on the rows as before;
the header leaves the same left / right insets), `mask` / `frame` / the background surface, `stickToEnd`,
`reuseItems`. **Not with a table** (`PUI-TABLE-MODE`): `columns` (grid), `direction="horizontal"`,
`reorder`, `height="hug"` — in the base value or any variant. A table needs `itemTemplate`, and
exactly one row template: the columns line up the cells of that template's rows, so a list of several
(`itemTemplate="A B"`) is an error at runtime and in the CLI (`PUI-TABLE-TEMPLATE`).

## `<Column>`

A direct child of a `<ScrollList>` (`PUI-TABLE-OUTSIDE` elsewhere): one header cell, and the declaration
of its column. Columns are laid out in document order.

| attribute | type | default | meaning |
|---|---|---|---|
| `cell` | string | required | The row template's cell for this column: the **direct child of the template's root** whose `id` is this. Also the name of the column's sort key (C# `SortKey`). |
| `width` | number | required | The column's width in dp — a number only (no `stretch` / `hug` / `clamp(…)`); varies with variants. |
| `grow` | number ≥ 0 | `0` | When the rows are wider than all the columns together, the spare width goes to the columns in proportion to `grow` (CSS `flex-grow`). Columns never shrink: when they do not fit, the table scrolls sideways. |
| `sort` | `none` / `asc` / `desc` | `none` | Whether a click on the title sorts by this column, and in which direction the first click sorts. A click on the column that already sorts the list reverses it. |
| `align` | `left` / `center` / `right` | `left` | Alignment of the title. |
| text content / `text` | string | — | The title (`<Column>Name</Column>` = `text="Name"`), with `font` / `fontSize` (default `24`, like `<Btn>`) / `textColor`. Goes into `.po` like any label. Child elements are allowed too (an icon beside the title), positioned freely inside the cell — then write the title as `text=`: XML text and child elements do not mix. |
| looks | | | The same set as `<Tab>`: `color` / `sprite` / the procedural surface (`radius`, `borderWidth`, `glow`, `glass`, …), `hoverColor` / `pressedColor` / `selectedColor` / `disabledColor`, the `*Modulate` family, `selectedSprite`. **Selected = this column sorts the list.** |
| `hidden` | bool | `false` | Common attribute (runtime-owned): a hidden column takes no width, and its cell is hidden in every row. |
| `interactable` | bool | `true` | Common attribute: `false` = a click does not sort (the title greys out unless a `disabled*` look is declared). |

The list places a column: `anchor` / `margin` / `size` / `height` on a `<Column>` have no effect
(`PUI-TABLE-COLUMN-LAYOUT`). `PUI-TABLE-COLUMN` covers a missing `cell` / `width`, a `width` that is not a
number, a negative `grow`, a bad `sort` / `align`, and two columns naming the same cell.

## Rows: cells move into columns

- The row template's root must position its children freely — **not** `<VStack>` / `<HStack>` / `<Grid>`
  (`PUI-TABLE-ROW-LAYOUT`; at runtime such rows are shown as they are, without columns).
- Each column takes the root's direct child whose `id` is its `cell` and moves it into a slot as wide as
  the column and as tall as the row. The cell's own `anchor` / `margin` / `width` / `height` now read
  against that slot: `anchor="stretch" margin="0,4"` fills the column less 4 on each side. A column whose
  cell is not there stays empty in that row (`PUI-TABLE-CELL`; checked against the expanded template).
- Direct children no column claims are **decorations**: they stay on the row, positioned against the
  whole row, and do not scroll sideways — row background, separators, a selection highlight.
- Frozen cells sit on the row; the others sit in a strip that starts where the frozen columns end and clips
  there — a cell scrolled under a frozen column is neither drawn nor hit. Nothing is opaque: a translucent
  or glass row shows through as it does in a plain list.
- A row is made over once, when it is built; recycled and pooled rows keep it. Static placeholder rows are
  made over too, so a preview shows the whole table.

**Bind contract** (on top of the list's own, [`virtualize.md`](virtualize.md)): get cells by id as before
(`row.Get<Text>("score")` — moving a cell does not change its id scope). Do not re-parent or destroy a cell
in a bind; to leave one cell of one row empty, hide the cell itself (`Hidden = true`; the slot stays).

## Scrolling sideways

- **Drag**: the axis is decided when a drag starts — the direction it has moved in most since the press —
  and kept for the whole drag, as in a spreadsheet on a touch screen. When only one axis has anything to
  scroll, every drag goes that way. Inertia and elasticity are uGUI's own on both axes.
- **Wheel**: a sideways wheel / trackpad swipe (`|x| > |y|`) scrolls sideways; **Shift + wheel** turns the
  wheel sideways (down = right). A plain wheel scrolls the rows.
- The header and every row move together; a row that enters the window takes the current offset.
  When the columns or the list's width change, the offset snaps back into range.
- `ScrollToStart` / `ScrollToEnd` / `ScrollToIndex` / `ScrollIntoView` / `stickToEnd` act on the rows
  (vertically) only.

## Scrollbars

A table takes **two** bars: the first `<Scrollbar>` that is not `axis="horizontal"` is the vertical one, the
first `axis="horizontal"` one is the horizontal one; a missing one is built stock. A second bar for the same
axis is parked (`PUI-SCROLLBAR-DUPLICATE`). The vertical bar starts below the header; the horizontal bar
starts right of the frozen columns. Both are `AutoHide`; a bar with `overlay="false"` still takes its room
while it shows — the list makes it (the header follows). Everything else is as in
[`controls-scrollbar.md`](controls-scrollbar.md).

## Sorting

- The host registers a value per column in C# (`SortKey`) — the library never reads the items. A click on a
  `sort="asc|desc"` title sorts by its column in that direction; a click on the sorting column reverses it.
  There is no third click back to "unsorted": the order the host pushes is the default order (and C#
  `ClearSort()` returns to it).
- **Stable on the host's order**: only the sorting column is compared; equal values keep the order the host
  pushed them in, both ways. So the host's order is every column's tie breaker — push "by level, then by
  score" and sorting by level descending gives exactly that back.
- A sort change re-pushes the host's last push in the new order (with a key, rows follow their items —
  nothing is rebuilt) and scrolls back to the top. Every new push is shown in the current sort.
- A column sorted before its key is registered (`sortBy` comes first) shows the host's order, warns once
  (`PUI-TABLE-SORTKEY`), and sorts as soon as the key arrives.
- Cost: one `O(N log N)` index sort per push while the list is sorted (sub-millisecond for a thousand rows).

## Column states and the default caret

- A `<Column>` has `<Tab>`'s states: `Normal` / `Hover` / `Pressed` / `Disabled`, plus **`Selected` = the
  column sorts the list** — so `selectedColor` / `selectedModulate` / `selectedSprite` /
  `<Show on="state-selected">` mark the sorting column ([`states.md`](states.md)).
- The direction is a second persistent state, three ways exclusive like `checked` / `unchecked`:
  `<Show on="sort-asc">` / `<Show on="sort-desc">` / `<Show on="sort-none">`; `<Trigger>` / `<Animation>`
  take the same values (and `@id`) — [`animations.md`](animations.md). A bare one resolves upward to the
  nearest `<Column>` (`PUI-SORT-NO-SOURCE` when there is none).
- **Default caret**: a small triangle at the right end of a sortable column (the `<Dropdown>` caret), up
  for ascending, down for descending, hidden while the column does not sort. The title always leaves room
  for it, so it does not move when the sort changes. Any `<Show on="sort-*">` under the column replaces the
  caret (the author draws the direction). A `sort="none"` column has no caret and keeps no room.

```xml
<Column cell="score" width="52" sort="desc" text="Score" selectedColor="accent/0.25">
  <!-- your own arrows: these two replace the default caret -->
  <Show on="sort-desc"><Icon name="arrow-down" anchor="right" size="10x10" margin="_,4,_,_"/></Show>
  <Show on="sort-asc"><Icon name="arrow-up" anchor="right" size="10x10" margin="_,4,_,_"/></Show>
</Column>
```

**Sound cues**: a `<Column>` plays `click` (its title pressed, whether or not it sorts) and `deny`
(pressed while `interactable="false"`), default keys `column.click` / `column.deny` — [`sfx.md`](sfx.md).

## Cost

Each row's scrolled cells sit in a strip of their own, a `RectMask2D`. A strip clips only sideways and leaves the
top and the bottom to the viewport, so under a **rectangular viewport** (`sprite="none"` or `mask=""` on the list)
every strip clips to the same rect, and uGUI batches the scrolled cells of all the rows together. What still breaks
up row by row is a material that the frozen and the scrolled cells both use — typically their text: the frozen and the
scrolled runs alternate, about one draw call per visible row for each such material. Under a rounded (stencil)
viewport the strips have no common rect, and every material in the scrolled cells costs a draw call per row.

Measured (8 columns, 1 frozen, 20 rows in view, rectangular viewports), draw calls a frame against the same rows in
a plain list: text in every cell, 56 against 12; a button in every scrolled cell, 17 against 14. For a big table on
mobile: a rectangular viewport, and few materials shared between the frozen columns and the others.

Building and pushing cost about the same as a plain virtual list of `<HStack>` rows (a first push of 1000 items with
its window built: about 20 ms against 17 ms in the editor; a re-push, a sort and a row of scrolling cost less than the
plain list's, whose rows run a layout group).

## Recipe (C#)

```csharp
var members = screen.Get<ScrollList>("members");
members.SortKey<Member, int>("level", m => m.Level);
members.SortKey<Member, long>("score", m => m.Score);
members.SortKey<Member, string>("name", m => m.Name, StringComparer.CurrentCulture);

members.BindItems(roster.Members,           // the host's order = the default order
    (IControl row, Member m) =>
    {
        row.Get<Text>("name").TextValue = m.Name;
        row.Get<Text>("level").TextValue = m.Level.ToString();
        row.Get<Btn>("promote").Hidden = !canManage;              // write every row fully: rows are reused
        row.Get<Btn>("promote").OnClick.Subscribe(_ => Promote(m.Id)).AddTo(row);
        ((Btn)row).OnClick.Subscribe(_ => OpenDetails(m.Id)).AddTo(row);   // the whole row opens details
    },
    key: m => m.Id).AddTo(screen);

members.OnSortChanged.Subscribe(SaveSortChoice).AddTo(screen);  // to remember the user's choice
```

Freeze on a narrow screen and not on a wide one with a variant (`frozenColumns="0" frozenColumns.portrait="1"`);
give the spare width of a wide screen to a `grow` column. More C#: the **Tables** section of the C# skill.

## Not supported

Resizing or reordering columns by drag; content-sized columns; multi-column sort; frozen columns on the
right; frozen rows (a totals row); horizontal virtualization (very many columns); a `ScrollToColumn`;
gamepad / keyboard navigation between cells; right-to-left layout. Zebra stripes and row selection are the
host's, in the row template and the bind.

## Lint

| code | when |
|---|---|
| `PUI-TABLE-OUTSIDE` | a `<Column>` that is not a direct child of a `<ScrollList>` |
| `PUI-TABLE-MODE` | a table with `columns`, `direction="horizontal"`, `reorder` or `height="hug"` (base or any variant, through `class=` too) |
| `PUI-TABLE-TEMPLATE` | a table without `itemTemplate`, or with several row templates listed in it |
| `PUI-TABLE-COLUMN` | a column without `cell` / `width`; a non-numeric `width`; a negative `grow`; a bad `sort` / `align`; two columns with one `cell` |
| `PUI-TABLE-COLUMN-LAYOUT` | `anchor` / `margin` / `size` / `height` on a `<Column>` |
| `PUI-TABLE-ROW-LAYOUT` | the row template's root is a `<VStack>` / `<HStack>` / `<Grid>` (expanded pass) |
| `PUI-TABLE-CELL` | a column's `cell` is not a direct child of the row template's root (expanded pass) |
| `PUI-TABLE-FROZEN` | `frozenColumns` not an integer from 0 to the column count |
| `PUI-TABLE-SORTBY` | `sortBy` names no column, or a column without `sort="asc|desc"` |
| `PUI-TABLE-SORTKEY` | runtime only: the list is sorted by a column with no C# `SortKey` yet |
| `PUI-SCROLLBAR-AXIS` | a bad `axis` value; `axis="horizontal"` under a host that is not a table |
| `PUI-SORT-NO-SOURCE` | a bare `on="sort-*"` with no `<Column>` around it |
