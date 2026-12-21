# Icon discovery & name resolution

> Part of the **authoring-promptugui-xml** skill. Main reference: [`../SKILL.md`](../SKILL.md). The `<Icon>` tag syntax and attribute table live in the main doc's built-in primitives catalog; read this when you need to find which `setName:icon-name` combinations exist in the project, or to understand name-resolution / sync-tool behaviour.

**Discovering available icons** — to find which `setName:icon-name` combinations are valid in the current project, run from the project root:

```bash
# 1) List every SpriteSet (setName → source folder)
find . -name "*.asset" -not -path "*/Library/*" -not -path "*/Temp/*" \
  -exec grep -l "PromptUGUI.Application.SpriteSet" {} \; 2>/dev/null \
| while IFS= read -r f; do
    n=$(grep -m1 "^  setName:" "$f" | awk '{print $2}')
    g=$(grep -m1 "^  sourceFolder:" "$f" | grep -oP 'guid: \K[a-f0-9]+')
    if [ -n "$g" ]; then
      p=$(grep -rl "^guid: $g$" --include="*.meta" . 2>/dev/null | head -1)
      echo "$n -> ${p%.meta}"
    else
      echo "$n -> (sourceFolder not set)"
    fi
  done
# example: solar -> Samples~/MainMenu/Icons

# 2) Search a known SpriteSet by keyword (relative path under sourceFolder, no extension)
cd <sourceFolder> && find . -iname "*<keyword>*.png" | sed 's|^\./||; s|\.png$||'
```

Icon name in XML = PNG path **relative to the SpriteSet's sourceFolder**, with `/` as separator and no extension. So `Arrow Right.png` directly under a set with `setName: solar` is `<Icon name="solar:Arrow Right"/>`; `Combat/heart.png` is `<Icon name="ui:Combat/heart"/>`. The bare basename (`ui:heart`) is also accepted as a shortcut **as long as it is unambiguous across the source folder** — when two PNGs in different subfolders share a basename you must use the path form, and the sync tool will error pointing at the candidates if XML still references the bare name. External packs (Font Awesome, Solar Icons, etc.) drop in as a folder of PNGs; create an SpriteSet ScriptableObject (`Create → PromptUGUI → Sprite Set`) pointing at it, set `setName`, then `Tools → PromptUGUI → Sprite → Sync Atlases (All Sets)` packs only the icons referenced from `.ui.xml` (plus `SpriteSet.alwaysInclude` entries).

**Atlas file format (V1 / V2).** Each SpriteSet has one atlas beside it, named after `setName`. `Sync Atlases` creates it in the format the project packs: `<setName>.spriteatlasv2` when *Project Settings › Editor › Sprite Atlas › Mode* is a **Sprite Atlas V2** mode, `<setName>.spriteatlas` (V1) otherwise. The two do not mix. With *Sprite Atlas V2 - Enabled* the editor packs a `.spriteatlasv2` whenever it imports it (under *Sprite Atlas V2 - Enabled for Builds* it draws source textures in the editor by design), but in a V2 mode it never packs a V1 atlas by itself: it draws from one only while that machine's `Library` still holds a packed cache of it. After a fresh clone or a rebuilt Library every sprite of the set draws from its own texture, with no error — nothing batches, anything that needs two sprites on one atlas texture fails, and the editor stops matching a build (building asset bundles, Addressables content included, does pack V1 atlases).

- **`Sync Atlases` warns** `… SpriteSet atlas(es) are Sprite Atlas V1 files (.spriteatlas), but this project's Sprite Packer mode is Sprite Atlas V2: <setNames>`, and the SpriteSet inspector shows the same notice. It never converts by itself — a sync also runs unattended (on save, before a build).
- **Fix: `Tools › PromptUGUI › Sprite › Upgrade Atlases to V2`** (all sets; asks first), the inspector's **Upgrade Atlas to V2** button (that set), or `SpriteAtlasSyncer.UpgradeAtlasesToV2(sets)` from an Editor script (does not ask). Each atlas is converted in place: same GUID — Addressables entries and labels on it stay valid — same packing list, same texture / packing settings, *Default* tab and per-platform overrides, and the SpriteSet is pointed at the result. Another asset that references the atlas object directly has to be pointed at it again; variant atlases are skipped; secondary-texture settings are not carried (a warning names the atlas). Commit first: Unity cannot convert a V2 atlas back.
- **Unity's own conversion** (it runs when a V2 mode is picked in Project Settings; observed on Unity 6) keeps each file name but gives the asset a new GUID, so every `SpriteSet.atlas` reads *None* afterwards. The next `Sync Atlases` links each set to the `<setName>` atlas beside it again rather than creating a second one; anything else that addressed the atlas by GUID has to be redone by hand. Upgrading with the menu command before switching modes avoids that.

**Atlas packing (matters for `blur` / `glow`).** Those effects sample the atlas *around* each sprite and clamp every sample to that sprite's own rectangle, which only holds one sprite while the atlas packs **without rotation and without tight packing**. `Sync Atlases` sets both off on atlases it creates, and warns (without changing anything) when an existing atlas has either on — repacking moves every sprite, so that is the author's call: turn them off in the SpriteAtlas inspector, then **Pack Preview**. Rotation is worth fixing regardless: uGUI's `Image` draws a rotated atlas entry wrong with or without the effects.

**Mipmaps (matter for `blur` / `glow` radii past a few texels).** The effects sample the mip level that matches their tap spacing, so a Bilinear atlas with *Generate Mip Maps* on gives a smooth blur at any radius; without a mip chain they sample full resolution and draw ghost copies of thin strokes once the radius is past ~3 texels (the runtime warns once per texture, once those ghosts are far enough apart on screen to form a pattern — 0.35 × radius × canvas scale factor ≥ 2.5 px — so a 2-unit blur on a minified icon is quiet even on a 3x phone, a 3-unit one there warns). `Sync Atlases` does not turn mipmaps on for you — it is a per-atlas trade: a third more memory, and every sprite in the atlas is softened when drawn smaller than 1:1. Keep the atlas padding at Unity's default (the sampling assumes at least 2 texels) and leave *Alpha Is Transparency* on for source PNGs, otherwise the blur's colour darkens at the edges. Point-filtered pixel atlases gain nothing from mipmaps here and should keep their radii small.

**Variant overrides on literal `<Icon>`**: `<Icon name="ui:sun" name.dark="ui:moon"/>` — the scanner reads both `name` and every `name.<variant>` value, so each candidate sprite is packed.

**Template-Param-driven icon names**: the sync tool follows two recognized substitution shapes inside a `<Template>` body (also applies to `name.<variant>` overrides), without a warning:

- Full placeholder — `<Icon name="{{iconName}}"/>`. Treats each invocation arg (`<MyIcon iconName="solar:Bell Bing"/>`) as a complete `set:icon` ref. Param `default=` also counts.
- Partial placeholder — `<Icon name="solar:{{x}}"/>`. Treats each invocation arg as the icon-name half, paired with the literal `solar` set.

A Param written into several sprite attributes packs a sprite for each of them.

**Forwarded Params** are followed too, through any number of Templates and across files: an outer Template that passes its own Param on — `<MyIcon iconName="{{icon}}"/>`, or `<MyIcon iconName="solar:{{name}}"/>` into a Param used as a whole `set:icon` — packs whatever its own invocations and `default=` pass in:

```xml
<Template name="Badge">
  <Param name="icon" default="ui:star"/>
  <Icon name="{{icon}}"/>
</Template>
<Template name="ItemRow">
  <Param name="badge" default="ui:gem"/>   <!-- packed: it reaches <Icon> through Badge -->
  <Badge icon="{{badge}}"/>
</Template>
```

Anything else — `{{a}}:{{b}}`, `solar:{{a}}-{{b}}`, several placeholders, in a body or passed on, or `solar:{{x}}` passed to a Param the inner Template already puts after a set — is unanalyzable: the syncer logs one warning naming the attribute. Outside a `<Template>` (a literal `<Icon name="ui:{{x}}"/>` directly in a Screen) is always unanalyzable too. For unanalyzable cases, list final values in `SpriteSet.alwaysInclude`; do the same for sprites only C# picks (a `sprite="none"` filled in from code, a Param whose real values come from code rather than XML) — the syncer reads XML only and cannot warn about those.

## Runtime sprite sets (downloaded / UGC icons)

Besides SpriteSet assets, C# can register **runtime sprite sets** — a downloaded pack, or icons fetched one by
one from a server (`UI.RegisterRuntimeSpriteSet`, see scripting-promptugui-csharp → *Runtime sprite sets*).
XML references them with the same `set:key` spelling; nothing in the markup says a set is a runtime one:

```xml
<Template name="ItemCard">
  <Param name="icon" default="ui:placeholder"/>
  <Icon name="{{icon}}" size="48"/>    <!-- a built-in "ui:sword" and a UGC "ugc:9f3a@2" both fit -->
</Template>
```

- **Eager** runtime sets (all sprites registered up front) work in every sprite attribute, like SpriteSet assets.
- **On-demand** runtime sets (each key fetched the first time it is shown) work only in `<Icon name>` and
  `<Image sprite>`: they show the set's *loading* placeholder, then swap the sprite in when it arrives. In any
  other sprite attribute (`<Btn sprite>`, `<Tab icon>`, `<Progress fill>`, …) they log an error — the C# side
  decides which kind a set is, so ask, or put an `<Icon>` / `<Image>` there.
- **Give such an `<Icon>` / `<Image>` an explicit size.** `<Icon>`'s default `size="native"` (and any width /
  height left out) is computed before the sprite arrives; the element keeps that size and the runtime warns
  *"its size comes from the sprite"*. Exempt: `<Image type="contain|cover">` (the parent sizes it) and Grid cells.
- A missing key shows the set's *missing* placeholder (or nothing) with one warning per key.
- `Sync Atlases` and lint know nothing about runtime sets: references to them are skipped, never packed or flagged.
  Inline `<sprite name>` in text cannot use them.

## Inline sprites in text (`<sprite name="...">`, 图文混排)

`<Icon>` places a standalone image; to drop a SpriteSet icon **inside a text run** — a coin right after a button label, or chat emoji that wrap together with the words — use TextMeshPro's native inline sprite markup instead.

**Setup (once per icon group):** tick **Generate Tmp Sprite Asset** on the SpriteSet asset (Inspector). About a second later the bake runs: every *flagged* set's sprites go into one global `TMP_SpriteAsset`, assigned as the project's TextMeshPro **default sprite asset**. It is rebuilt again by `Tools → PromptUGUI → Sprite → Sync Atlases`, the set's **Sync This Set** button, and before every player build. Only flagged sets are baked — window borders, button 9-slices, and other non-icon sprites stay out of it.

**Bake only a few icons of a set — `inlineNames`:** by default the *whole* flagged set is baked (not only the icons referenced from `.ui.xml`), so emoji chosen at runtime work too. The table is loaded with TMP Settings and stays in memory all session, so when a big set lends just a few icons to text, list them in the set's **Inline Names** (Inspector, under the toggle; greyed out while the toggle is off):

- Bare names only: `coin` — not `ui:coin`, not `Coins/coin`. Matched ignoring case (`COIN` finds `coin`); the glyph keeps the file's spelling.
- An empty list (blank rows don't count) bakes the whole set. Order and repeats don't matter.
- A listed name the set doesn't have, a path, a `set:` prefix, or a name more than one sprite of the set answers to is an error naming the set and the entry: nothing is rebuilt (the previous table stays) and a player build fails.

**Authoring (no new XML attribute — plain TMP rich-text in any `text=`):**

```xml
<Btn text="Confirm &lt;sprite name=&quot;coin&quot;&gt;"/>
<Text text="lol &lt;sprite name=&quot;smile&quot;&gt; nice"/>
```

(`&lt;` / `&quot;` are just the XML escapes for `<` / `"` — the runtime text is `Confirm <sprite name="coin">`.)

- The glyph name is the icon's **bare basename** (`coin`, `smile`) — the same bare name `<Icon>` accepts as a shortcut. TMP looks it up **ignoring case** (`<sprite name="COIN">` shows `coin`), unlike `<Icon name>` / `sprite=` keys, which are case-sensitive.
- Names must be **unique across all flagged sets, ignoring case**, counting only the names actually baked (a set whose list holds only `gem` does not clash with another set's `Coin` over its own `coin`). A clash aborts the bake with an error (`[InlineSprite] glyph name collision ...`) naming both sets — rename one side, or leave it out of that set's list.
- Inside one set, names TMP can't tell apart — `coin.png` and `Coin.png` in two subfolders, or one basename in two subfolders — stay out with a warning (and are an error if listed).
- A name missing from the table renders as the raw tag text (`<sprite name="gem">`).
- Each glyph is the sprite's whole rectangle (transparent margins included), copied from the texture it was imported from — never from a packed atlas page, so its size and pixels don't depend on whether an atlas happens to be packed. Import inline icons **uncompressed** (Compression: None): their pixels are then copied exactly, and the bake comes out byte for byte the same on every machine. A sprite from a compressed texture is baked with its compression artifacts, may come out differently on another machine or build target, and earns a warning.
- The baked sheet is point-filtered and uncompressed (crisp for pixel-art). It is stored non-readable and keeps no reference to the source sprites, so it costs memory for its own pixels only.
- Independent of the per-set atlas (which still serves `<Image>` / `<Icon>`): a flagged set does not need its icons referenced anywhere to be baked. The generated asset lives at `Assets/PromptUGUI.Generated/InlineSprites.asset`. Unticking every set leaves it in place (a warning says so) — delete it and clear TMP Settings › Default Sprite Asset if inline sprites are no longer used.

## `.pxl` text sprites

A SpriteSet `sourceFolder` may also contain `.pxl` files — LLM-authored pixel-grid
text that imports directly as point-filtered Sprites (with 9-slice border / PPU
declared in-file). Multi-section files contribute `path/section` keys (unique bare
section names work as aliases). Full format and drawing guidance: the
**authoring-promptugui-pxl** skill.
