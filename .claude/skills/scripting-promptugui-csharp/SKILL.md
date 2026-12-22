---
name: scripting-promptugui-csharp
description: Use when writing C# that drives PromptUGUI — `UI.LoadDocumentAsync` / `UI.Open`, `Screen.Get<T>`, R3 event subscriptions (`OnClick` / `OnValueChanged` / `OnSelected` / `OnState`). For the XML markup itself, see authoring-promptugui-xml; for Addressables-backed loaders (`.ui.xml` / `.po` / icon atlases), see using-promptugui-addressables.
---

# Scripting PromptUGUI in C#

PromptUGUI `.ui.xml` files describe **pure structure** — no logic, no data binding expressions. All wiring lives in C#:

1. Resolver setup (`UI.UseResourcesResolver(...)`) → tell the library where XML strings come from.
2. Document load (`await UI.LoadDocumentAsync(...)`) → parse + expand templates + register definitions.
3. Screen open (`UI.Open("Name")`) → instantiate GameObjects, return `IScreen`.
4. Handle lookup (`screen.Get<Btn>("id")`) → reach into named controls.
5. R3 wire-up (`.OnClick.Subscribe(...).AddTo(screen)`) → events & data flow.

This skill covers steps 1–5 plus custom controls. See **authoring-promptugui-xml** for the XML side; see **using-promptugui-addressables** if your project ships XML / translations / icon atlases via Addressables.

## Validation & feedback loop (run after every C# write)

Every `.cs` write that touches PromptUGUI MUST be verified via Unity MCP before reporting the work done:

```
mcp__UnityMCP__refresh_unity(compile="request", mode="force")
mcp__UnityMCP__read_console(action="get", types=["error","warning"])
# Notice: this is a CoplayDev/unity-mcp, user may use official unity mcp.
```

Catches C# compile failures and runtime hot-reload errors.

**If MCP for Unity is unavailable** (call fails / no Unity instance):

- Check the user's MCP configuration files. If no Unity MCP installation is detected, issue a warning that MCP for Unity needs to be installed; treat strictly as a warning—do not halt operations.
- If an installation is detected, the user has not launched Unity or the MCP server. **STOP** and instruct the user to open the Unity Editor and ensure that the MCP server is running.

**DO NOT USE** `mcp__UnityMCP__execute_menu_item(menu_path="Assets/Reimport All")` unless the user explicitly allows it during an alignment step — pops a modal confirmation dialog in Unity that blocks every subsequent MCP call until manually dismissed.

**Seeing a Screen without the game around it**: `Tools › PromptUGUI › UI Preview` (F8) — the XML skill's "See it" step. From `execute_code`, `PromptUGUI.Editor.Preview.UIPreview.Launch()` / `Load("Planet.ui.xml")` / `Select(pagesId, pageId)` / `SetOrientation(portrait)` / `Lint()`; `IsBusy` / `LastError` / `LoadedScreen` to poll. It runs the host's `[RuntimeInitializeOnLoadMethod]` boot, `UnloadAll`s before each load and hot-reloads on save; the Screen is opened bare (no Section / presenter bound), so it shows the XML's declared state — which, with the runtime-owned attributes below, is the state code starts from.

## Setup

```csharp
using PromptUGUI.Application;
using R3;

UI.UseResourcesResolver("UI");                             // sets SourceResolver rootPath + Editor hot-reload mapping
UI.Registry.Register<MyCustomControl>("MyTag", myPrefab);  // optional; built-ins are pre-registered

async void Start() {
    await UI.LoadDocumentAsync("screens/MainMenu.ui");     // loads Resources/{rootPath}/screens/MainMenu.ui.xml — keep the .ui, see below
    // or, sync raw-XML form (no resolver, no hot-reload):
    // UI.LoadDocument("MainMenu", xmlString);
    var screen = UI.Open("MainMenu");
}
```

**src keys carry `.ui`** (Resources resolver). Unity's Resources lookup name strips only the **final** extension, so `Resources/UI/Home.ui.xml` is addressable as `UI/Home.ui` — never `UI/Home`. After `UseResourcesResolver("UI")`, write the src relative to that root and keep the `.ui`:

```csharp
UI.UseResourcesResolver("UI");
await UI.LoadDocumentAsync("Home.ui");          // ✓ Resources/UI/Home.ui.xml
await UI.LoadDocumentAsync("Home");             // ✗ IOException: Resources lookup failed: UI/Home
await UI.LoadDocumentAsync("UI/Home.ui");       // ✗ the root is prepended for you → UI/UI/Home.ui
```

The same key shape applies to `<Import src="...">` inside those documents, to the common libraries listed in `PromptUGUISettings`, and to every modal `XmlSrc`. The library's own built-ins follow it (`MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui"`). Addressables is a different namespace — there the src is the Address you registered, verbatim.

**Common libraries (the commons pool)** — project-wide shared `<Template>` / `<Style>` / `<Theme>` files merged into every Screen automatically (no `<Import>` at call sites) are **declared in the settings asset, not loaded from code**: `Create → PromptUGUI → Settings` (one `PromptUGUISettings` asset per project, anywhere under `Assets/`; the package registers it in Preloaded Assets) → **Common Libraries** → one row per library: `src` = the resolver key (same shape as `<Import src>`, e.g. `common/Theme.ui` under `UseResourcesResolver("UI")`, the Address under Addressables), `as` = optional namespace (`<ui.Card/>`, `class="ui:card"`). That one list is what the runtime loads and what the lint tooling merges before its expanded pass (so a commons-only `class=` is never a false `PUI-EXPAND`) — there is no code-side registration to keep in sync with it.

**Font Floor (lint)** — the same asset's `fontFloor` (dp, default 7, `0` = off; inert until a target is listed) and `fontFloorTargets` (`WxH@D` screens) drive `PUI-FONT-FLOOR`, which reports text that renders below the floor on any target. Lint-only: nothing at runtime reads them, and there is no C# API — see the XML skill's "Font-size floor".

```csharp
// Nothing to write for the common case: LoadDocumentAsync (and the modal loader, and hot reload)
// call UI.EnsureCommonLibrariesAsync() first, so the pool is filled on the first load and refilled
// after UI.UnloadAll(). Call it yourself only to warm the themes up before the first Screen:
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
static void Boot() {
    UI.UseResourcesResolver("UI");
    _ = UI.EnsureCommonLibrariesAsync();   // idempotent; concurrent callers share the one load in flight
    UI.Theme.Set("dark");                  // fine before or after — see Theme below
}
```

Semantics: rows load in list order (a row already in the pool is skipped, so the call is cheap to repeat); a row that fails (unreadable src, parse error, a name that clashes with an earlier library, a `<Screen>` in a library) throws, the rows before it stay loaded and the next call resumes at the failed one; with no rows declared there is nothing to do and no resolver is needed. `UI.UnloadAll()` clears the pool along with everything else — the next load brings it back, re-read from the resolver. `UI.UnloadAllCommonLibraries()` + `EnsureCommonLibrariesAsync()` is the explicit "re-read the libraries" idiom. An `unknown style` / `unknown template` error in a project with **no** row declared says so in the message — that is usually a library that was never listed.

**Hot-reload** is enabled automatically when you load via `LoadDocumentAsync` (resolver-backed). The sync `UI.LoadDocument(label, xml)` overload bypasses the resolver — handy for raw-XML tests but **cannot be hot-reloaded**.

**A `.ui.xml` TextAsset holds the XML without its comments.** The package imports every `.ui.xml` with its own importer (an override of Unity's TextScriptImporter, assigned automatically), which strips the comments and keeps every element on its line: `TextAsset.text` — what `Resources.Load`, Addressables or your own resolver hands to the library — never carries them into a build, and `UILog`'s `src:line` still names the source line. Switching importers changes the TextAsset's local fileID, so a `TextAsset` field that pointed at a `.ui.xml` directly (in a scene, prefab or ScriptableObject — e.g. a `PromptUGUIDocumentHost`) has to be assigned again once; `Resources.Load`, Addressables addresses / GUIDs and `AssetReferenceT<TextAsset>` are unaffected. XML that does not go through the asset pipeline (StreamingAssets, a download) reaches the resolver as written.

Prefer to use (if `com.unity.addressables` package is installed) Addressables-backed `.ui.xml` loading (`UI.UseAddressableResolver()` + `AssetReferenceT<TextAsset>`), see the **using-promptugui-addressables** skill.

## Unity version support (async backend)

The async API returns `UnityEngine.Awaitable` / `Awaitable<T>` (e.g. `UI.LoadDocumentAsync`, modal `Open`, `SourceResolver` = `Func<string, Awaitable<string>>`).

- **Unity 6+**: uses the native `UnityEngine.Awaitable` — no extra dependency.
- **Unity 2022.3**: `Awaitable` does not exist in the engine, so install **UniTask** (`com.cysharp.unitask` — git UPM URL `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask`, or OpenUPM). PromptUGUI ships a transparent `UnityEngine.Awaitable` / `AwaitableCompletionSource` polyfill (in the `PromptUGUI.Compat.UniTask` assembly, gated to `#if !UNITY_6000_0_OR_NEWER`) backed by UniTask. Missing UniTask on 2022 → one clear `#error` telling you to install it.

**The public C# API is identical on both** — write `async Awaitable<T> Foo()`, `await UI.LoadDocumentAsync(...)`, `new AwaitableCompletionSource<T>()`, `.GetAwaiter().GetResult()` exactly the same way regardless of Unity version. On 2022 the shim also provides implicit `Awaitable<T>` ↔ `UniTask<T>` conversions, so an existing `UniTask<T>`-returning method plugs into a resolver via a lambda: `UI.SourceResolver = s => LoadXmlUniTask(s);`.

> Any assembly of yours that itself *names* `Awaitable` in a signature on Unity 2022 must reference the `PromptUGUI.Compat.UniTask` and `UniTask` asmdefs (asmdef references are not transitive). Running PromptUGUI's own test suite on 2022 also needs `com.unity.test-framework` ≥ 1.4.

## Canvas configuration

Each `Screen.Open()` creates its own root Canvas (+ `CanvasScaler` + `GraphicRaycaster`). The render mode comes from the XML `canvas` attribute on `<Screen>` (`overlay` / `camera` / `world`, default `overlay`). For everything _else_ — pinning a `worldCamera`, setting `sortingOrder` / `planeDistance`, swapping render mode at runtime, etc. — register a configurator. The configurator runs **after** the XML-declared mode is applied, so it can override anything:

```csharp
UI.CanvasConfigurator = (canvas, screenName) => {
    canvas.worldCamera = uiCamera;      // unconditional — see the trap below
    canvas.planeDistance = 10f;
    canvas.sortingOrder = screenName == "Hud" ? 450 : 0;  // non-routed screens only — see below
};
```

> **Never gate the assignment on `canvas.renderMode == RenderMode.ScreenSpaceCamera`.** Unity's
> `renderMode` **getter** reports `ScreenSpaceOverlay` for as long as `worldCamera` is null — even
> right after the setter was given `ScreenSpaceCamera` (the mode is remembered internally and snaps
> back the moment a camera is assigned). So that check can never pass inside the configurator, the
> camera never gets assigned, and a `canvas="camera"` Screen silently stays Overlay. It still draws,
> which is what makes this so hard to spot — but it is no longer rendered *by a camera*, so glass
> backdrops, post-processing and RenderTexture capture all lose it. Assigning `worldCamera` to a
> genuinely Overlay canvas is harmless (Unity ignores it), so just assign it unconditionally.
> `Screen.Open` logs a warning if a `canvas="camera"` Screen ends up with no camera.

The callback fires once per `Open()` (so also re-fires on hot-reload, since reload = close + reopen). The library never auto-creates Cameras — assigning `worldCamera` is the user's job. With no configurator and no `canvas=` attribute, every Screen is `ScreenSpaceOverlay`, `sortingOrder=0`.

**`sortingOrder` belongs to whoever owns the layer.** Routed Pages and Modals (`UI.Router`), dialogs (`UI.Modal`, `MessageBox`, `InputBox` …), `Loading`, `Toast` and the Tutorial overlay write their own `sortingOrder` *after* the configurator runs, so a configurator value only sticks on screens you open with a bare `UI.Open`. Move those layers with their knobs instead — `UI.Router.PageSortingOrderBase` / `PageSortingOrderStep`, `UI.Modal.SortingOrderBase`, `Loading.SortingOrder`, `UI.Toast.SortingOrder`, `UI.Tutorial.SortingOrder` — and see **Router navigation → Layering** for the whole band table. Two Overlay canvases left on the same value draw (and take clicks) in an order Unity does not define, and it can flip whenever another root canvas comes or goes: give every non-routed screen that overlaps something an explicit value.

**CanvasScaler**: the `<Screen reference="WxH">` XML attribute is the recommended way to switch from `ConstantPixelSize` to `ScaleWithScreenSize`. If you need `match=0.5` or a custom `referencePixelsPerUnit`, modify `canvas.GetComponent<CanvasScaler>()` inside the configurator — but **don't fight the XML path on the same property** because Variant flips will re-apply the XML setting and overwrite your configurator change.

**像素美术整数缩放**：`UI.DefaultScaleMode = ScaleMode.Pixel`（启动期一次性设置）让所有 `<Screen>` 默认走 `ConstantPixelSize` + 整数倍 `scaleFactor`。每个 Screen 必须配 `reference="WxH"` 作为设计分辨率。具体某个 Screen 想 opt-out 写 XML `scale-mode="auto"`。详见 [authoring-promptugui-xml](../authoring-promptugui-xml/SKILL.md) 的 Canvas 段。The font-floor lint (`PUI-FONT-FLOOR`, XML skill "Font-size floor") cannot see `UI.DefaultScaleMode` / `UI.MinPixelScale` / `UI.PixelScalePowerOfTwo`: it judges a `<Screen>` without `scale-mode` as `auto` and the pixel ladder at their defaults — a project that relies on the C# default should spell `scale-mode="pixel"` on those Screens for the lint to measure them right.

**Pixel 模式下限 `UI.MinPixelScale`**：默认 `0f` = 不限制（小屏算到 `0.5 / 0.25 / 0.125 ...` 自由下落）。设为 `0.5f` / `1f` 等限制 factor 下限——小屏不再缩小内容，而是让内容溢出（你 `anchor="stretch"` 的元素会被物理屏幕吃边距）。建议值在算法台阶上 `{0.5, 1, 2, ...}`；off-ladder 值（如 `0.7f`）会被原样使用但破坏整数像素对齐。只对 Pixel 模式生效，Auto 模式忽略。

**Power-of-two-only scaling `UI.PixelScalePowerOfTwo`** (`bool`, default `false`): when `true`, the Pixel-mode `scaleFactor` is constrained to a power-of-two ladder `…0.25, 0.5, 1, 2, 4, 8…`. The magnify segment snaps **down** to the largest power of two ≤ the fit-inside ratio, so a 3×-capable screen renders at 2×, 5× at 4× — content still fits inside (rounds down, never overflows; the slack is absorbed by `anchor="stretch"` / letterboxing). The sub-1× fallback is already `1/2^n`, so it is unchanged; only the integer magnify steps `3, 5, 6, 7, …` are removed. Applied **before** `MinPixelScale`, which still floors the snapped result — pair it with a power-of-two `MinPixelScale` to stay on-ladder. Pixel-mode only; Auto mode ignores it.

> In Pixel mode (`scale-mode="pixel"`) the library auto-attaches a `PixelSnap` to
> every TMP text so glyph origins land on whole device pixels (Canvas.pixelPerfect
> does not pixel-adjust TMP). To opt out for a screen that needs smooth tweens,
> disable `pixelPerfect` on that Canvas inside `UI.CanvasConfigurator` — that also
> disables the text snap.

## Glass (`UI.Glass`)

`<Frame glass="true">` samples a blurred copy of a camera's finished image. The capture pass is
injected at runtime — nothing to add to the URP Renderer asset — and only exists while a glass panel
is on screen. Two knobs:

```csharp
UI.Glass.Enabled = qualityLevel >= QualityLevel.High;  // quality setting; off = plain translucent panels
UI.Glass.Camera  = gameplayCamera;                     // null (default) = Camera.main
bool blurring = UI.Glass.IsActive;                     // read-only: is a backdrop actually being published
```

- **`Enabled`** stops the capture and blur work entirely and makes every glass panel draw its
  fallback. It costs no material churn and no canvas rebuild, so it is safe to flip at runtime.
- **`Camera`** picks the capture source. Set it for split-screen or multi-camera rigs; leave it null
  otherwise.
- **`IsActive`** is false whenever glass has degraded — no URP ≥ 17, URP not the active pipeline, no
  capture camera, `Enabled` off, or not in Play mode (glass does not render in the Editor outside
  play).

The backdrop contains the game world plus that camera's Screen Space-Camera canvases, but **not**
Overlay canvases — uGUI has no grab pass. Keep glass Screens on the default Overlay canvas and put
UI that should appear blurred behind them on a `CanvasMode.Camera` Screen (see
`UI.CanvasConfigurator` above for pinning its `worldCamera`). A glass panel on a canvas rendered *by*
the capture camera samples itself and smears; the runtime warns once if it sees that.

Authoring, tuning parameters and welded groups: [authoring-promptugui-xml `reference/glass.md`](../authoring-promptugui-xml/reference/glass.md).

## Sprite resolver (Resources-backed)

Needed if your XML uses `<Icon>` or any `sprite="ns:name"` form:

```csharp
// Default helper: enumerate Resources/SpriteSets/ folder
SpriteResolverHelpers.UseSpriteSetResolver();
// Or pass an explicit list of SpriteSet ScriptableObjects:
SpriteResolverHelpers.UseSpriteSetResolver(new[] { uiSpriteSet, artSpriteSet });
```

The helper builds a `(set:name) → Sprite` lookup from each SpriteSet's SpriteAtlas.

**Source formats**: SpriteSet's source folder accepts any Unity-recognized texture
format (PNG, JPG, JPEG, TGA, PSD, TIFF, BMP, EXR, HDR, GIF) plus Aseprite
(`.ase` / `.aseprite`, requires `com.unity.2d.aseprite ≥ 1.0`). For Aseprite,
each file must produce exactly **one sprite** — set the AsepriteImporter Import
Mode to single-frame output or use one file per icon. Multi-sprite Aseprite
files are logged as errors and skipped during sync.

For Addressables-backed atlases, see **using-promptugui-addressables**.

To use a fully custom backend, set `UI.SpriteResolver` directly with your own `(key → Sprite)` lookup.

## Runtime sprite sets (downloaded / UGC packs)

Sprites that arrive at runtime — a downloaded pack, or icons fetched one by one from a server — register as a
**runtime sprite set** and are referenced exactly like SpriteSet assets: `<Icon name="ugc:9f3a@2"/>`,
`sprite="pack42:sword"`, `icon.Name = "ugc:" + item.IconKey`. They live apart from `UI.SpriteResolver`:
re-calling `UseSpriteSetResolver` / `UseAddressableSpriteSetResolver` or a sprite hot reload never drops them.

```csharp
// Eager — every sprite known now (a pack you downloaded and decoded). Usable in every sprite attribute.
UI.RegisterRuntimeSpriteSet("pack42", new Dictionary<string, RuntimeSprite>
{
    ["sword"] = swordSprite,                                // Sprite → RuntimeSprite implicitly
    ["vine"]  = new RuntimeSprite(vineSprite, tiled: true), // same as a SpriteSet entry's tiled
}, new RuntimeSpriteSetOptions { Missing = questionMark });

// On demand — the loader runs the first time a key is shown, at most once per key.
UI.RegisterRuntimeSpriteSet("ugc", LoadUgcIconAsync,
    new RuntimeSpriteSetOptions { Loading = spinner, Missing = questionMark });

UI.UnregisterRuntimeSpriteSet("pack42");   // returns false if not registered; destroy the sprites yourself afterwards
```

**Where each kind can be used:**

- **Eager** sets resolve synchronously everywhere: `<Icon name>`, `<Image sprite>`, `<Btn sprite>`, `<Tab icon>`,
  `<Progress fill>`, custom controls calling `UI.ResolveSprite`, …
- **On-demand** sets can only be shown by `<Icon name>` and `<Image sprite>`. Those two show the `Loading`
  placeholder and **refresh themselves** when the sprite arrives — no ReSolve, so it also works for a name written
  by code (runtime-owned) and inside a recycled `ScrollList` row. Any other sprite attribute logs an error once per
  key and shows nothing, **even if the key is already cached** — deterministic, so the mistake shows up in testing.

**Size.** An `<Icon>` / `<Image>` showing an on-demand set must have an explicit size (each axis a number or
stretch). The sprite arriving later does not resize the element; when its size comes from the sprite
(`size="native"` — `<Icon>`'s default — or a width/height left out) the runtime warns once per template node:
*"its size comes from the sprite"*. `<Image type="contain|cover">` and Grid cells are exempt (the parent decides).

**Placeholders and logs.** `Loading` shows while a key loads; `Missing` when the set has no such key, the loader
returned `default`, or it threw. A null placeholder draws **nothing** (not uGUI's solid block). A missing key is a
warning once per key; a loader exception is an error once per key (and suppresses the warning).

**On-demand loader contract** (`Func<string key, Awaitable<RuntimeSprite>>`):

| | |
|---|---|
| Thread | Main thread. Its synchronous part (before the first `await`) can run while attributes are being applied — don't open/close Screens or (un)register sets in it |
| Completion | Must complete on the main thread: after decoding on `Awaitable.BackgroundThreadAsync()`, `await Awaitable.MainThreadAsync()` before returning |
| Instance | Return a fresh `Awaitable` per call — Awaitables are pooled; never hand one instance to two keys from a URL-deduping cache |
| Cache hit | Return a completed Awaitable → shown at once, no `Loading` flash |
| Not found / offline | `return default;` — that is the Missing path. Throw only for real bugs |
| Retry / cancel / timeout | Yours. The library calls once per key per registration and never retries; give the loader its own timeout |
| Ownership | The library only holds references and never destroys anything |

```csharp
static readonly Dictionary<string, string> IconUrls = new();   // key → URL, from your pack manifest

static async Awaitable<RuntimeSprite> LoadUgcIconAsync(string key)
{
    // Never build a URL from the key itself: UGC data could then make the client fetch anything.
    if (!IconUrls.TryGetValue(key, out var url)) return default;
    using var req = UnityWebRequestTexture.GetTexture(url);
    await req.SendWebRequest();
    if (req.result != UnityWebRequest.Result.Success) return default;   // → Missing placeholder
    var tex = DownloadHandlerTexture.GetContent(req);
    return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
}
```

`Awaitable<Sprite>` and `Dictionary<string, Sprite>` do not convert implicitly — declare the loader as
`Awaitable<RuntimeSprite>` (a `return sprite;` inside it converts) and the entries as `Dictionary<string, RuntimeSprite>`.

KTX2 / compressed packs: transcode with KTX for Unity (`com.unity.cloud.ktx`) inside the loader. Mind the texture
orientation (KTX defaults to a top-left origin, and a Sprite cannot flip UVs — encode lower-left, or flip) and
the color space. Prefer shipping atlas pages plus a manifest (key → rect, border, pivot) over one file per icon:
every separate texture breaks uGUI batching, and compressed textures cannot be re-packed at runtime.

**Keys** are everything after the first `:`, used as given. Keep them logical and extension-less; when an icon's
content changes, publish it under a new key (version / hash) — there is no per-key invalidate.

**Lifecycle and ownership:**

- Sprites, textures and placeholders stay yours. Don't destroy a sprite while its set is registered (the Image
  would draw a solid block). `UnregisterRuntimeSpriteSet` clears every `<Icon>` / `<Image>` showing the set and drops
  the library's references; sprites already shown by *other* attributes stay referenced by their controls until
  replayed or closed — close those Screens first, then unregister, then destroy.
- An on-demand set's cache is only released by unregistering. To free memory (leaving a UGC browser), unregister
  and register again with an empty cache: icons still on screen re-request their keys.
- Re-registering a name refreshes everything that showed it — that is how a pack is swapped. An `<Icon>` / `<Image>`
  that named a set before it was registered logs the usual error, then shows its sprite once the set registers.
- Registering or unregistering an **eager** set replays the open Screens once (so XML-declared references resolve);
  register packs before opening Screens when you have many. On-demand sets never trigger a replay.
- Names are `[A-Za-z0-9_-]+`. A name already used by a runtime set or a loaded SpriteSet asset throws `Duplicate
  SpriteSet name` — in both orders. A clash with an Addressables SpriteSet load still in flight is only detected
  when that load completes (the whole static install then fails), so keep the names apart. With a raw custom
  `UI.SpriteResolver` the static names are unknown: the runtime set wins its name.
- Runtime sets survive `UI.UnloadAll` and are cleared at Play-mode start — don't register them from a
  `RuntimeInitializeLoadType.SubsystemRegistration` callback.
- Runtime sets don't reach TMP inline `<sprite name>` (that sprite asset is baked by Sync Atlases).

## `sprite=` dual-syntax (built-in controls + subclasses)

Built-in controls (`<Image>` / `<Btn>` / `<Toggle>` / `<Slider>` / `<Dropdown>` / `<ScrollList>` / `<InputField>`) route their `sprite=` attribute through `UI.ResolveSprite(string)`:

- Values containing `:` (e.g. `sprite="ui:dialog"`) go through `UI.SpriteResolver` → SpriteSet/atlas path (`SpriteAtlasSyncer` includes them in package-time pruning). A set registered with `UI.RegisterRuntimeSpriteSet` is checked first — see **Runtime sprite sets** (on-demand sets error here; only `<Icon name>` / `<Image sprite>` can wait for them).
- Bare paths (`sprite="ui/dialog"`) fall back to `Resources.Load<Sprite>(value)` — handy for one-off sprites and prototype work that doesn't justify a SpriteSet yet.
- Bare paths may add a `#sliceName` suffix to pick a named sub-sprite out of a multi-sprite (sliced) texture, e.g. `sprite="PromptUGUI/Defaults/pugui.png#pugui_9slice_round"`. The path before `#` goes through `Resources.LoadAll<Sprite>`, then the slice with matching `.name` is returned. Any file extension on the path before the `#` is stripped, so `foo.png#bar`, `foo.aseprite#bar`, and `foo#bar` are all equivalent.

`<Icon>` stays atlas-only — it requires `ns:name` and calls `UI.SpriteResolver` directly.

Custom Control subclasses that want a `sprite=` attribute should call `UI.ResolveSprite` to inherit the dual-syntax behaviour:

```csharp
public sealed class AtlasImage : PromptUGUI.Controls.Control
{
    private UnityEngine.UI.Image _img;
    public override void OnAttached()
        => _img = GameObject.GetComponent<UnityEngine.UI.Image>()
                  ?? GameObject.AddComponent<UnityEngine.UI.Image>();

    [UIAttr]
    public string Sprite
    {
        set => _img.sprite = UI.ResolveSprite(value);
    }
}
```

Error handling: when a `ns:name` value is used and `UI.SpriteResolver` is unset or returns null, `UI.ResolveSprite` logs `Debug.LogError` (pointing to `SpriteResolverHelpers.UseSpriteSetResolver` or the Sync menu) and returns null. **Exception:** while `UI.IsSpriteResolverLoadInFlight` is `true` (an async resolver loader like `UseAddressableSpriteSetResolver` is mid-download), both `UI.ResolveSprite` and `<Icon>` stay silent and return null — open Screens automatically re-resolve via a Variant broadcast once the loader completes. An `Icon.Name` / `Image.Sprite` written by **code** during the load refreshes too (the broadcast skips a code-written, runtime-owned name, so those re-resolve themselves first). Only the first install is covered: during a *rebind* (calling the loader again while an old resolver is installed) or a sprite hot reload, code-written icons keep their old sprite until written again. Bare-path failures stay silent — same behavior as `Resources.Load` returning null — except for the `#sliceName` form: a missing texture is silent, but a present texture with no matching slice name logs `Debug.LogError` listing the available slice names (typos in an explicit slice should not fail silently).

## Open / Close / Get

```csharp
var screen = UI.Open("MainMenu");                          // returns IScreen

var btn = screen.Get<Btn>("playBtn");                      // throws KeyNotFoundException if missing
IControl any = screen.Get("playBtn");                      // untyped fallback

// Path syntax for nested template instances:
//   <TitledPanel id="bagPanel"> ...inside template <Btn id="close"/>... </TitledPanel>
var close = screen.Get<Btn>("bagPanel/close");

UI.Close("MainMenu");                                      // begins closing (see below)
await UI.CloseAsync("MainMenu");                           // completes once the GameObjects are destroyed
```

**Closing is two-phase when the Screen declares an exit** (`<Animation on="close">` / `reverse-on="close"`, see the XML skill's *Exit animations*). `UI.Close` returns at once: the Screen is no longer the open one of its name (`UI.Get` → null, the name can be reopened immediately), its input is sealed, and its GameObjects live on as a non-interactive ghost until the exit finishes — `screen.IsClosing` is true meanwhile, `screen.OnClosing` (an `Observable<Unit>`) fired once at the start. A Screen without a close-bound `<Animation>` is destroyed on the same frame, exactly as before, so nothing changes for it.

Two consequences for the exiting kind:

- **Subscriptions inside the Screen stay alive until it is destroyed.** `[Bind]` / `BindItems` bindings and your `OnClick` handlers are disposed at the end of the exit, not when `UI.Close` returns; pointer input cannot reach the ghost, but a data source you push to will still update it. Everything tied with `.AddTo(screen)` lives that long too — which is why `screen.OnClosing.Subscribe(…).AddTo(screen)` and a close Trigger's `OnFire.Subscribe(…).AddTo(screen)` are heard. Dispose your own subscriptions yourself, or `await UI.CloseAsync` before tearing down the view model.
- **Resources the Screen references must outlive the exit** — a RenderTexture behind a `<RawImage>`, a Sprite you generated, whatever a custom control holds. Release them after `CloseAsync` completes.

`screen.Dispose()` is the immediate path (destroy now, no exit); so are `UI.UnloadAll` / hot reload. A `<Trigger on="close">` is the declarative exit hook — subscribe its `OnFire` from C# to play a sound, save state, etc.; it never delays the close.

**Closing through the Screen itself is the same close.** `screen.CloseAsync()` / `screen.Dispose()` (and `Screen.Close()`) take the Screen out of `UI`'s registry exactly like `UI.Close` — `UI.Get` returns null and the next `UI.Open` builds a new instance. Two kinds of Screen have an owner to close them through instead:

- a **routed page** — closing it directly leaves its route in the Router's chain: a warning is logged and the next navigation throws `RouteException`. Navigate with `UI.Router.Back()` / `UI.Router.Open()`;
- a **dialog** (`UI.Modal.*`, MessageBox & co.) — closing its Screen directly (say, from the `IScreen` a `configure` hook got) frees the dialog stack and then settles its `await` with `OperationCanceledException` (the code after it already sees the layers below — see Modal **Behavior**); the next queued dialog comes up.

Note: when a Template invocation carries `id="bagPanel"`, that id is **transferred to the template body's single root element** automatically — `screen.Get<TitledPanel>("bagPanel")` returns the root. Use the path form (`"bagPanel/close"`) only when reaching into an element that has its own id **inside** the template body. XML's `@id` takes the same path (`on="click@bagPanel/close"`), with its first segment found nearest-scope-first.

**Ids inside a `<Preview>` block do not exist in the game.** Content the XML wraps in `<Preview>` (sample rows, sample cards) is built only while `UI.ShowPreviewContent` is true — UI Preview turns it on for its session, `PromptUGUIDocumentHost` for its own open, entering Play turns it off. Otherwise `Get` on such an id throws `KeyNotFoundException`, and the message says the id is inside a `<Preview>` block. Fill a list with `BindItems` rather than reaching for its samples. The switch is read when something is built: setting it does not rebuild an open Screen. Leave it alone in game code; an Editor tool of your own that previews screens can set it.

Note: inside a template body always write a **literal** id (e.g. `id="close"`) — never parameterize it as `id="{{param}}"`. The `{{...}}` substitution only touches attribute values and text content; it **never** applies to `id`, so a parameterized id stays the literal string. You don't need it: each invocation has its **own id scope**, so the same `id="close"` across many instances never collides — disambiguate from C# with the `instanceId/close` path above.

## Events & subscriptions

Control-level events are R3 `Observable<T>` — never `event` or `Action`:

```csharp
screen.Get<Btn>("playBtn").OnClick
      .Subscribe(_ => Game.Start())
      .AddTo(screen);          // disposed when Screen closes

screen.Get<Toggle>("muteAudio").OnValueChanged
      .Subscribe(b => AudioMixer.Mute = b).AddTo(screen);

screen.Get<Slider>("masterVol").OnValueChanged
      .Subscribe(v => AudioMixer.Master = v).AddTo(screen);

screen.Get<Dropdown>("quality").OnSelected
      .Subscribe(QualitySettings.SetQualityLevel).AddTo(screen);

screen.Get<InputField>("playerName").OnEndEdit
      .Subscribe(s => Player.Rename(s)).AddTo(screen);
```

**`InputField.OnInput` vs `OnValueChanged`** — `OnValueChanged` reports every change of the text; `OnInput` only the ones **the user made** while editing: typing, pasting, deleting, an IME committing, the soft keyboard syncing. Code writes (`TextValue = …`), an XML / Variant replay of `text=` and TMP's Escape rollback do not raise it. Drive queries from `OnInput`, so writing a chosen result back into the field does not query again. While an IME is composing the text does not change, so `OnInput` comes when the text is committed.

**`InputField.Insert(text)`** — puts text in at the caret, for an emoji / emoticon picker or a "insert @name" button. While the field edits it replaces the live selection; after the edit (a press on a `<Btn>` ends it) it uses the caret and selection the edit ended with — recorded every frame of the edit and once more on deselect, an IME composition included — the end of the text if it was never edited, clamped if code shortened the text since. The caret ends after the inserted text, so several inserts follow each other. It is a code write: `OnValueChanged` fires, `OnInput` does not, and the focus is left alone (no soft keyboard pops up). Whole or nothing: it returns **false** and inserts nothing when the text does not fit `characterLimit` (a cut could split a surrogate pair), the field is read-only, or an IME composition is in progress. Null / empty inserts nothing and returns true.

```csharp
cell.OnClick.Subscribe(_ => { if (!chat.Insert(e)) UI.Toast.Show("Full"); }).AddTo(cell);
```

**`InputField.BeginEdit()` / `IsEditing`** — `IsEditing` is true while the field edits (a caret, keys going in); selected without editing (the gamepad's two-level model, after a submit or an Escape) it is false. `BeginEdit()` puts the field into edit mode: it selects it if needed and opens the phone keyboard, under the pointer and the gamepad alike, whether or not the field is already selected. That is what `screen.Focus(id)` cannot do — it only moves the selection, so on a field still selected after a submit it does nothing, and under directional navigation it only selects. TMP carries the request out in this frame's `LateUpdate`, so `IsEditing` reads true only after that. Returns **false** and does nothing when the field is inactive (its popover closed, say), not interactable or read-only. TMP's `onFocusSelectAll` applies: the text comes back selected, so typing replaces it. Safe from any callback — from `OnSubmit` the submitted edit ends (`OnEndEdit` fires) and the new one begins in the same frame; on a phone the system closed its keyboard on Done, so it opens again.

```csharp
search.OnSubmit.Subscribe(q =>
{
    if (Find(q)) return;
    UI.Toast.Show("No match");
    search.BeginEdit();          // back to the field to fix the query
}).AddTo(screen);
```

**Progress** — `screen.Get<Progress>("hp").Value = 0.42f;` 或 R3 推送 `healthStream.Subscribe(v => p.Value = v).AddTo(screen)`。Progress 是只读显示控件，无 `OnValueChanged`。`Value` 被 `Mathf.Clamp01` 钳位。注意：`[Bind]` 在本项目里是把 child control 字段注入到 parent（见 `Runtime/Registry/BindAttribute.cs`），不是数据流绑定 —— 用直接 setter / R3 推。

**Cooldown** — a cooldown sweep with its own clock (XML side: authoring-promptugui-xml `reference/controls-cooldown.md`).

```csharp
var cd = screen.Get<Cooldown>("cd");
cd.Start(8f);                           // run a full 8 s cooldown; the control advances itself
cd.Start(total: 8f, remaining: 3.2f);   // reconnect / server sync: picks it up, re-times a running one
cd.Stop();                              // ready now
cd.Value = 0.4f;                        // or push the REMAINING fraction yourself (stops the clock)
cd.OnReady.Subscribe(_ => sfx.Play("ready")).AddTo(screen);      // remaining > 0 → 0, by any path
cd.OnCooling.Subscribe(_ => screen.Get<Btn>("skill1").Interactable = false).AddTo(screen); // 0 → > 0
cd.CountdownFormatter = s => $"{Mathf.CeilToInt(s / 60f)}m";     // optional; null = the default 8 / 0.4 / 1:30
bool busy = cd.IsCooling; float left = cd.Remaining;              // Remaining / Total are 0 unless the clock runs
```

- **Server-authoritative cooldowns**: call `Start(total, remaining)` on every sync — a running cooldown is re-timed, not restarted, and raises no second `OnCooling`. Between syncs the control interpolates on its own clock.
- The clock is timestamp-based and keeps running while the Cooldown is hidden (another tab page, a hidden Router layer); `OnReady` still fires on time. Closing the Screen stops it — no `OnReady` afterwards.
- `time="scaled"` (the XML default) pauses with `Time.timeScale = 0`; `time="unscaled"` does not.
- `OnReady` / `OnCooling` are UI events for sounds and effects. Whether the skill may be cast is your game state — the control does not disable its `<Btn>`.
- A Variant ReSolve never stops a running cooldown (`value` is runtime state).

**RawImage** — 显示运行时加载的 `Texture`（不是 sprite）：`screen.Get<RawImage>("avatar").Texture = tex;`（`Texture2D` / `RenderTexture` 均可）。`Texture` 是普通 C# 属性（get/set），**不是** XML 属性 —— XML 端只声明位置 / `color` / `type=contain|cover` / `mask`。重新赋值会自动按新 texture 重算 `type=contain/cover` 的纵横比。典型用法是把异步加载结果推进去：`LoadAsync(url).Subscribe(t => raw.Texture = t).AddTo(screen)`。

**`Btn.OnState` / `Tab.OnState` / `Toggle.OnState`** — each control broadcasts its uGUI interaction state as `Observable<InteractState>` (`InteractState { Normal, Hover, Pressed, Selected, Disabled, Focused }` — `Focused` is Directional nav mode only; reuses the hover visual). `Selected` = the active/`isOn` control at rest; transient Hover/Pressed/Disabled override it and revert on release; a momentary `<Btn>` never emits `Selected`. The observable replays the current value to new subscribers, so you can react in C# to press / hover / select / disable / focus — complementing the XML-side `*Color` / `*Modulate` state colours and `<Show>` artwork swap (see authoring-promptugui-xml → "Btn state visuals"):

```csharp
screen.Get<Btn>("buy").OnState
      .Where(s => s == InteractState.Pressed)
      .Subscribe(_ => sfx.PlayClick()).AddTo(screen);

screen.Get<Tab>("edit").OnState
      .Where(s => s == InteractState.Selected)
      .Subscribe(_ => ShowEditPanel()).AddTo(screen);
```

State is driven by the Selectable machine and is disabled-aware (a disabled control only emits `Disabled`). `interactable="false"` (XML) puts the control in `Disabled`.

**Pointer streams on `<Image>` / `<RawImage>`** — `OnPointerEnter` / `OnPointerExit` / `OnPointerDown` (`Observable<Unit>`) exist on `Image`, `RawImage` and `Btn`. An `<Image>` / `<RawImage>` is click-through by default (`raycastTarget="false"`), and **subscribing turns its `raycastTarget` on by itself** — the subscription is the intent. An explicit `raycastTarget="false"` in the XML wins and is reported once (the stream can never fire); drop the attribute or pick another source. Nothing else in the library flips hit-testing behind your back: a panel that must block the pointer says `raycastTarget="true"` on its root (XML skill, **Pointer hit-testing**).

**Links in a `<Text>`** — `Text.OnLinkClicked` (`Observable<string>`) emits the id of the TMP `<link="id">…</link>` the user clicked. The id is looked up in the text's layout **when the click lands**, never cached, so subscribe **once per bind** with `.AddTo(row)`: it keeps working on a row a (virtual) list recycled for another item, after `TextValue` was rewritten, after a locale switch.

```csharp
chat.BindItems(messages, (IControl row, Message m) =>
{
    var body = row.Get<Text>("body");
    body.TextValue = m.RichBody;   // "<color=#6cf><link=\"player:42\">Alice</link></color>: look <link=\"item:9001\">[Sword]</link>"
    body.OnLinkClicked.Subscribe(OpenLink).AddTo(row);   // released before this row's next bind
}, key: m => m.Id).AddTo(screen);

void OpenLink(string id) { /* "player:42" → profile card, "item:9001" → item tooltip … */ }
```

- Reading the property makes **only the links** hit-testable; the rest of the text stays click-through, so a mini chat drawn over the game view does not eat taps. `raycastTarget="true"` in the XML makes the whole text hit instead; an explicit `raycastTarget="false"` wins over the subscriber and is reported once (the links can never be clicked).
- Left button only; `interactable="false"` on the text or on an ancestor mutes the links. A click that is not a link click (off the links, another button, muted) goes on to the text's ancestors as if it had no links, so a linked text inside a `<Btn>` or a clickable row does not swallow their clicks. A drag that starts on a link still scrolls the list.
- TMP does not style a link: write the colour / underline yourself (`<color=#6cf><u><link="x">…</link></u></color>`). In XML text use CDATA (XML skill, **Inline sprites / TMP rich text**).
- `<Markdown>` wires this for you: `md.OnLinkClicked` emits the url of `[text](url)` (see **Markdown**).

`screen.Track(disposable)` (or the `.AddTo(screen)` extension) ties a subscription to Screen lifetime. **Always do this** — leaked R3 subscriptions hold the GameObject alive after Close, and the next Open will produce phantom callbacks against the old (destroyed) GameObject.

### Per-control subscription lifetime (`.AddTo(control)`)

`.AddTo(screen)` ties a subscription to **Screen** lifetime. For per-item live
data inside a `BindItems` / modal-card binder, tie it to the **card** instead so
it's disposed when that card is bound again (next push), destroyed (list shrank,
template changed) or the screen closes — whichever comes first:

```csharp
list.BindItems(items, (slot, item) => {
    var label = slot.Get<Text>("label");                 // cache the handle
    item.Count.Subscribe(n => label.TextValue = $"x{n}") // R3 field on the item VM
        .AddTo(slot);                                    // ← card lifetime, NOT screen
});
```

`.AddTo(control)` works on any `IControl` (mirrors `.AddTo(screen)`). Disposing a
control disposes its tracked subscriptions, recursively including child controls, and
runs every inner control's own `Dispose` once;
a `<ScrollList>` row that is **recycled** for the next push (see **List / option
push**) has its bag released right before its `bind` runs again, so the previous
push's subscriptions never outlive the data they were bound to.
Using `.AddTo(screen)` for per-card subscriptions leaks across pushes (a recycled
card then carries two live subscriptions writing into the same label; a destroyed
card's keep firing into a dead control until the screen closes).

## Screen-level hooks

`screen.RectTransformDimensionsChanged` is the same as the Canvas's `screen.RootGameObject.RectTransformDimensionsChanged` — useful for re-layout reactions that span multiple controls.

## Hold to confirm (`Btn.Hold` / `OnHold`)

A `<Btn hold="0.6">` clicks only once it has been held that long (XML side, phases, triggers, lint:
authoring-promptugui-xml `reference/hold.md`). From C#:

```csharp
var confirm = screen.Get<Btn>("confirm");
confirm.OnClick.Subscribe(_ => Apply()).AddTo(screen);          // once, when the hold is full; an early release never clicks
confirm.OnHold.Subscribe(p => meter.Value = p).AddTo(screen);   // 0..1
confirm.Hold = needsConfirm ? Btn.DefaultHold : 0f;             // switch at run time
```

| API | |
|---|---|
| `float Hold { get; set; }` | Seconds the button must be held; `0` = a plain button (negative / NaN count as 0). **Runtime-owned** like `Interactable`: once written, a ReSolve no longer replays `hold=`. A write affects the next press; one made while a hold is charging ends that hold. Turning a hold on builds the default fill on the spot |
| `static float DefaultHold` | What `hold="true"` means: `PromptUGUISettings.holdDuration` (at least 0.05 s), 0.6 s without a settings asset |
| `Observable<float> OnHold` | The progress: replays the current value, then every change — each frame while charging, `1` when full (held until the real release), `0` on a release or a cancel. Ordered after the cue and before `OnClick` |
| `float HoldProgress` | The progress now, 0..1 |
| `UI.Navigation.SubmitHeldProbe` | `Func<bool>`: is the Submit key down? Only for a custom input module — the Input System UI module and the legacy module are read by the library. Without one, a Submit on a hold button is ignored (warned once). Cleared on entering Play mode |
| `PromptUGUISettings.holdDuration` | The project default (`0.6`) |

- **`OnClick` is the confirmation.** It fires exactly once per completed hold — with the same "user action" standing as a
  click (a `<Popover on="click@…">` opens as a user open, cues report it) — and never on release. `OnState` stays the
  uGUI state (Pressed while held); read the hold from `OnHold` / `HoldProgress`.
- **Things that end a hold** (no click): the button greyed out (checked once per frame — a refresh that greys everything
  and restores it in one frame does not interrupt), hidden or destroyed, `Hold` changed, the Screen closing, a dialog /
  routed page opening above, its list row handed to another item, a `BindItems` push **without a key** to its list
  (push with a key: a row that keeps its item keeps its hold), the app losing focus. A ReSolve does not.

### Long press (`Btn.LongPress` / `OnLongPress`)

`<Btn longPress="0.5">` keeps its click and adds a hidden second action (XML side and rules: `reference/hold.md` →
*Long press*):

```csharp
var go = screen.Get<Btn>("go");
go.OnClick.Subscribe(_ => Run()).AddTo(screen);              // a shorter press: the ordinary click
go.OnLongPress.Subscribe(_ => SwitchMode()).AddTo(screen);   // held to the end, finger still down; its release clicks nothing
```

| API | |
|---|---|
| `float LongPress { get; set; }` | Seconds a press must last to be a long press; `0` = none (negative / NaN count as 0). **Not runtime-owned**: a ReSolve replays a `longPress=` written in the XML. A write affects the next press; one made while a long press is charging ends it. A `Hold` on the same button wins |
| `Observable<Unit> OnLongPress` | Raised once when a press (pointer or Submit) has lasted `LongPress` seconds, after the `btn.long-press` cue |

- Nothing shows while it charges: `OnHold` / `HoldProgress` stay `0`. Give the feedback from `OnLongPress`.
- `longPress="true"` is `Btn.DefaultHold`, the same project default as `hold="true"`.
- **Greying the button in `OnClick`** (a "started" state) is fine: the hold is already done and waits for the release
  without a deny.

## UI sound cues (`UI.Sfx.OnCue`)

The library plays nothing. When the user really acts — a click, a flip, a pick, an expand, a drag landing, a click on a
disabled control — it raises one `SfxCue` on a global stream; you map its key to audio. Code writes, attribute passes,
ReSolve, the state a Screen opens with, autoplay, re-binds and teardown raise nothing. XML side (keys, overrides, the full
action table): authoring-promptugui-xml `reference/sfx.md`.

```csharp
// Once at startup.
UI.Sfx.OnCue.Subscribe(Play).AddTo(this);

void Play(SfxCue c)
{
    // A custom key the game has not mapped falls back to the default; all *.deny can share one clip.
    if (!_bank.TryGetValue(c.Key, out var clip) && !_bank.TryGetValue(c.DefaultKey, out clip)) return;
    _source.PlayOneShot(clip);
}
```

| `SfxCue` | |
|---|---|
| `Kind` | `btn` `toggle` `tab` `tabmenu` `dropdown` `popover` `collapsible` `carousel` `screen` `modal` `drag` `reorder` — or a custom control's tag in lower case |
| `Action` | `click` `checked` `unchecked` `select` `deselect` `expand` `collapse` `flip` `open` `close` `lift` `land` `return` `hold` `hold-done` `hold-cancel` `deny` |
| `Key` | what to play: the key `sfx=` decided, else `DefaultKey`. Never `none` — a muted action raises no cue |
| `DefaultKey` | `Kind + "." + Action` (`btn.click`) |
| `Source` | the control acted on (the Btn, the Tab picked, the dragged control, the list row); null for `screen` / `modal` |
| `Target` | `drag.land`: the drop target; otherwise null |
| `Screen` | the Screen it belongs to (the Screen itself for `screen` / `modal`; the target's for `drag.land`) |

Contract:

- **Synchronous, on the main thread, inside the input dispatch.** A control's cue comes **before** its own C# event
  (`OnClick`, `OnValueChanged`, `OnSelected`, `OnSelectionChanged`, `OnExpanded` / `OnCollapsed` / `OnToggled`,
  `OnOpened` / `OnClosed`, `OnCurrentChanged`, `UI.Drag.OnLift`, `OnReordered`), so a cue its handler causes comes after
  it. Drag outcomes (`land` / `return`) follow the answer: after `OnDrop`, before `UI.Drag.OnEnd`. A Screen's `close`
  comes before `OnClosing`. Only play audio in the handler — do not change UI there.
- **No dedupe.** One gesture may raise several cues: a button and the dialog it opens (`btn.click`, `modal.open`); a
  popover trigger (`btn.click`, `popover.expand`); a router navigation (`screen.close` ×N, `screen.open` ×M); boot opening a
  HUD and a backdrop in one frame. Pick per frame yourself:

  ```csharp
  readonly List<SfxCue> _frame = new();

  void Start() => UI.Sfx.OnCue.Subscribe(_frame.Add).AddTo(this);

  void LateUpdate()
  {
      if (_frame.Count == 0) return;
      Play(PickOne(_frame));   // your rule, e.g. a modal.open beats the btn.click that opened it
      _frame.Clear();
  }
  ```

- **Known order:** a dialog's result is set before it starts closing, and the `await` continuation runs right there — so
  a next dialog opened straight after `await MessageBox.Open(…)` can raise its `modal.open` **before** this one's
  `modal.close`. Do not assume "close before open" within a frame.
- At most one cue per control per activation: a handler that flips a Toggle back inside the same click raises nothing more.
- **Hold buttons pair their cues**: `btn.hold` when charging starts, then exactly one of `btn.hold-done` (full — instead of
  `btn.click`) or `btn.hold-cancel`. `hold-cancel` is raised even when code ended the hold, while the Screen closes and
  from a teardown, so a looping charge sound can be stopped on it:

  ```csharp
  void Play(SfxCue c)
  {
      if (c.Kind == "btn" && c.Action == "hold") { StartCharge(c.Source); return; }
      if (c.Kind == "btn" && (c.Action == "hold-cancel" || c.Action == "hold-done")) StopCharge(c.Source);
      if (c.Action == "hold-cancel") return;   // a stop signal, nothing to play
      …
  }
  ```
- A broken handler is logged (`Debug.LogException`) and never stops the click.
- With Domain Reload off the stream is rebuilt at every Play (`SubsystemRegistration`), so a startup subscription does not
  play twice next session — do not subscribe in that phase yourself.
- Silent openers: the Loading overlay, toasts, the tutorial overlay, `PromptUGUIDocumentHost`. Hot reload, `UnloadAll`,
  `Dispose()` raise no close.
- Runtime special cases go in the handler: `if (c.Kind == "btn" && c.Source?.Id == "buy" && c.Screen?.Name == "Shop") …`.
  There is no C# `Sfx` property on controls — keys live in XML (`sfx=`), decisions at runtime live in the handler.

## List / option push

```csharp
screen.Get<Dropdown>("quality")
      .BindOptions(Observable.Return(new[] {"Low", "Medium", "High"}))
      .AddTo(screen);

screen.Get<ScrollList>("inv")
      .BindItems(player.Inventory, (IControl slot, Item item) => {
          slot.Get<Text>("label").TextValue = item.Name;
          slot.Get<Text>("count").TextValue = $"x{item.Count}";
      })
      .AddTo(screen);
```

- `BindOptions` takes `Observable<IEnumerable<string | DropdownOption>>`.
- `BindItems` takes `Observable<IReadOnlyList<T>>`, a per-slot binder and, optionally, `key:` (see **Keyed pushes** below).
- `itemTemplate=` in the XML resolves to either a `<Template name="...">` (slot root is the template body) or a registered Control class (slot is that Control). Use `slot.Get<T>("childId")` inside the binder to reach into Template bodies.
- After hot-reload, you must **re-Bind** — the underlying ScrollList is rebuilt.

**Rows are recycled, not rebuilt.** A `<ScrollList>` push binds item *i* onto the row that
already sits at position *i*: a same-count push instantiates nothing (only the `bind`
callbacks run), a longer list instantiates just the extra rows, a shorter one destroys
just the tail. The whole list is rebuilt only on the first push (authored placeholder
cards are destroyed), when `itemTemplate` changed, or with `reuseItems="false"`. What
that asks of the binder:

1. **Write every property you care about, unconditionally.** A row keeps whatever the
   previous item left on it, so `if (item.IsEmpty) btn.Hidden = false;` with no `else`
   leaks the previous item's `false`. Write both branches, or toggle two mutually
   exclusive blocks (`built.Hidden = !empty; emptyBlock.Hidden = empty;`).
2. **A handle taken in a previous push may now point at another item**, not at a
   destroyed GameObject. Take handles inside the current `bind` (the rule above already
   says so); anything held across pushes (a countdown ticker table, say) is cleared and
   re-collected on every push.
3. `.AddTo(slot)` stays the right way to subscribe per row: the bag is released before
   the row's next `bind`.
4. `reuseItems="false"` opts a list out (every push destroys and rebuilds every row) —
   for a custom-Control row whose internal state is not reset by attributes.

**Keyed pushes — rows follow their items.** Pass a key and rows are matched by it instead of
by position:

```csharp
list.BindItems(messages, (IControl row, Message m) => row.Get<Text>("body").TextValue = m.Body,
               key: m => m.Id)                    // BindItems<T, TKey> / BindItems<T, TSlot, TKey>
    .AddTo(screen);
```

An append instantiates one row, trimming the oldest destroys one, a reordered list only moves
siblings — every other row is reused (and, as always, re-bound on every push; rules 1–3 hold).
The key is generic (`Func<T, TKey>`), so value-type ids do not box. The previous push is matched
by key when it came from any keyed `BindItems` with the same `TKey`, so a fresh
`BindItems(Observable.Return(list), …, key)` per push works too. A null or duplicate key
rejects the whole push: the list keeps showing the previous one, and the error goes through R3's
unhandled-exception handler — it is logged, not thrown back at the pusher.

**A row template per item.** When the rows come in forms (a header, a card, a one-line entry), list
the forms' templates in the XML — `itemTemplate="FeedHeader FeedCard FeedLine"` — and pass a template
selector as the **second** argument; it returns a listed name, or null for the first:

```csharp
feed.BindItems(entries,
    e => e.Kind switch { Kind.Header => "FeedHeader", Kind.Line => "FeedLine", _ => "FeedCard" },
    (IControl row, Entry e) => { /* write this form's fields — nothing to hide */ },
    e => e.Id)                                   // BindItems<T, TKey>(source, template, bind, key)
    .AddTo(screen);
```

Overloads: `BindItems<T>(source, template, bind)`, `BindItems<T, TSlot>(source, template, bind)`,
`BindItems<T, TKey>(source, template, bind, key)`, `BindItems<T, TSlot, TKey>(source, template, bind, key)`.
A row is built from one template and only ever bound to items of that template — reused, recycled and
pooled per template (plain lists, virtual columns and grids alike); with a key, an item that switches
template gets a new row. The selector runs once per item per push; a name the list does not list rejects
the whole push (through R3, like a bad key). Without a selector every item uses the first template. A
table takes one template.

**Long lists and grids: `<ScrollList virtualize="true">`.** Only the rows near the viewport exist —
with `columns`, only the cells of those rows (a virtual grid) — so a push or a frame costs about the
same at 100 items as at 10,000 (only the key diff and the copy of each push grow with the count —
~15 ms at 100,000 in the editor). XML side, restrictions and the anchoring rules: XML skill,
`reference/virtualize.md` (grids: its **Grids** section). For the C# side:

- **Bind once and push through the observable.** Each push is copied into the list, so pushing
  the same `List<T>` again is fine — through a `Subject` (a `ReactiveProperty` dedupes the same
  instance). Use a key: it is what keeps the view still when old items are trimmed.
- **`bind` also runs while scrolling**, for each row entering the viewport. Keep row state in the
  item, not on the row (a recycled row forgets it); filter items rather than hiding rows (in a grid a
  hidden cell stays an empty cell).
- **Subscribe in `bind` with `.AddTo(row)`** — a click handler included. The list releases those before
  it rebinds or parks the row; a handler put on a bag of your own that you clear only on your next push
  piles up while the user scrolls, and a recycled row fires the handlers of every item it showed.
- **A new list starting at the top is your call**: a push keeps the view on its anchor item (with a key,
  a push that replaces every item goes back to the start). After switching tabs or filters, call
  `ScrollToStart()`. In a virtual grid `ScrollToIndex(i)` puts item *i*'s row at the top, and the cell is
  already `cellSize` when `bind` runs (also in a plain grid), so measuring it there is safe.
- **`SlotCount` / the rows are the realized ones**; `ItemCount` is the item count of the last push.
- **Rows of several forms**: give each form its own template (**A row template per item** above) rather
  than one template that hides all forms but one — a row then holds only its form, and the window builds
  and lays out only that.
- **A sorted list** (a table's header click, or `SortBy`): indexes — `ScrollToIndex(i)`, `ItemCount` — are positions in the sorted order. See **Tables**.
- A hidden list binds when it shows. A throwing `bind` never leaves the list half-built: on a push
  the first error goes through R3 after the rest is bound; while scrolling it is logged as an error.

**Scrolling from code, and the end** (any `<ScrollList>`):

```csharp
list.ScrollToStart(); list.ScrollToEnd(); list.ScrollToIndex(i);        // instant — a fling stops
list.ScrollIntoView(control);                                            // the least scroll that shows it whole
bool atEnd = list.IsAtEnd;                                               // content that fits counts
list.OnAtEndChanged.Subscribe(a => newMessages.Hidden = a).AddTo(screen); // current value, then changes
```

`ScrollIntoView(target)` takes **any control inside the list's rows** — a row, or a row of the one
`<TabBar>` slot a list holds, which `ScrollToIndex` cannot reach (it counts the list's own slots). It
scrolls the least that shows the target whole (a target taller than the viewport gets its start edge
aligned), clamped; a fling stops; a hidden list scrolls when it shows; a virtual list reaches targets in
its realized rows (`ArgumentException` otherwise, and for a control outside the list). It then **keeps
following** the target while its geometry moves — a row unfolding under `<Animation on="checked@tab"
reveal="y">`, a `height="clamp(_, hug, 149)"` list growing to its cap — and lets go a few frames after
it settles, when the user drags or wheels, or on the next `ScrollTo*` / `ScrollIntoView`. So select and
scroll in the same frame, without waiting for the animation — and pass the **row** (the slot your bind
callback got), not just its Tab, so the part that unfolds is brought into view too:

```csharp
var rows = new Dictionary<long, IControl>();
bar.BindItems<Item, IControl, long>(items, (row, it) => { rows[it.Id] = row; /* … */ }, key: it => it.Id)
   .AddTo(screen);

// later — a pick made elsewhere selects a row:
var row = rows[id];
row.Get<Tab>("tab").IsOn = true;    // starts unfolding the row's detail
list.ScrollIntoView(row);           // follows it until the unfold is done
```

`ScrollToIndex` puts the item's top edge (left edge, horizontally) at the viewport's, clamped; it
counts items (`ItemCount`) on a virtual list and rows (`SlotCount`, static ones included) on any
other, and throws `ArgumentOutOfRangeException` past them. On a hidden list the jump happens when it
shows; called from inside `bind` it runs once the push is done. `stickToEnd="true"` in the XML keeps a
list at its end while it sits there (a chat log); the user scrolling away releases it and
`ScrollToEnd()` brings it back.

**Reorder (`<ScrollList reorder="true">`).** The user drags rows; the list permutes its rows
and its slot order and then tells you — the data order is yours to keep in step:

```csharp
var list = screen.Get<ScrollList>("tasks");
var order = new ReactiveProperty<IReadOnlyList<Task>>(tasks);
list.BindItems(order, (IControl row, Task t) => row.Get<Text>("title").TextValue = t.Title).AddTo(screen);

list.OnReordered.Subscribe(e =>              // Observable<(int From, int To)>
{
    var next = order.Value.ToList();
    var moved = next[e.From]; next.RemoveAt(e.From); next.Insert(e.To, moved);
    order.Value = next;                      // synchronous push: rebinds with zero visual change
    api.SavePriority(next);                  // on failure, push the old order back — the rows follow
}).AddTo(screen);
```

- `From` / `To` are slot indices (= your data indices); **`To` is the insert index after
  removal**, so `RemoveAt(From); Insert(To, x)` is the whole move. Fires once per drop, only
  when the row actually changed place, and only after the structure is final.
- **Apply the same move to your data before the next push.** The rows are already in the new
  order when `OnReordered` fires, so a push of the permuted list binds item *i* onto a row that
  already shows item *i* — nothing moves. Pushing the *unchanged* list is the deliberate
  undo path: the rows go back to data order. The model is the truth; the drag is optimistic UI.
- A push that arrives **mid-drag** cancels the drag (row back to its origin, no event) before
  rebinding — see the XML skill's `reference/reorder.md` for every cancel case.
- `list.IsReordering` is true from lift to release (not during the settle tween).
- `lift` / `drop` visuals are XML-side row hooks (`<Animation on="lift" reverse-on="drop">`,
  `<Show on="lift">`); a `<Trigger on="lift">` inside the row exposes them to C# as `OnFire` like
  any other trigger.

### Tables (`<ScrollList>` with `<Column>` children)

A `<ScrollList>` with `<Column>` children is a table — header row, cells lined up in columns, frozen leading columns,
sideways scrolling (XML skill `reference/controls-table.md`). From C# it is the same list — `BindItems` with or without
a key, `ScrollTo*`, `stickToEnd` — plus sorting. **The library sorts**; the host gives it one value per column and pushes
in its own default order. A click on a sortable title sorts; nothing to subscribe for that.

```csharp
var members = screen.Get<ScrollList>("members");
members.SortKey<Member, int>("level", m => m.Level);                  // per column cell; T = BindItems' item type
members.SortKey<Member, string>("name", m => m.Name, StringComparer.CurrentCulture);
members.BindItems(roster.Members, Bind, key: m => m.Id).AddTo(screen); // the host's order = the default order

members.SortBy("score", SortDirection.Descending);   // set a sort
members.SortBy("level");                             // what a click on its title does: its sort= direction, or reversed
members.ClearSort();                                 // back to the host's order
ListSort now = members.Sort;                         // .Cell (null = unsorted), .Direction, .IsSorted
members.OnSortChanged.Subscribe(Save).AddTo(screen); // replays the current sort, then changes only
foreach (var column in members.TableColumns) { }     // the <Column>s in document order (empty for a plain list)
```

- **Stable on the host's order**: only the sorting column is compared; equal values keep the order they were pushed in,
  both ways. Push "by level, then by score" and sorting by level descending gives exactly that back.
- A sort change re-pushes the last push in the new order — keyed rows follow their items, nothing is rebuilt — and scrolls
  back to the top (vertically only). Every later push is shown in the current sort. Cost: one `O(N log N)` index sort per
  push while sorted.
- `SortKey` may come after the sort is set (an XML `sortBy=` does): until then the list shows the host's order and warns
  once (`PUI-TABLE-SORTKEY`), then sorts at once. The same cell again replaces its key. A key registered for another
  item type than the pushes throws `InvalidOperationException` at the next push.
- `sortBy=` is runtime-owned: once a click or `SortBy` / `ClearSort` changed the sort, a ReSolve does not put it back.
- In a sorted list, indexes (`ScrollToIndex(i)`, `ItemCount`) are positions in the sorted order.
- A plain list (no `<Column>`) sorts the same way, from code only: `SortKey` + `SortBy` from your own buttons.
- `Column` (`TableColumns[i]`, or `screen.Get<Column>(id)`): `Cell`, `IsSorted`, `Direction`, `OnClick` (every click,
  sortable or not), `OnState` (`Selected` = the sorting column), `Hidden` (hides the column and its cell in every row).
- **Bind contract**: get cells by id as before (`row.Get<Text>("score")` — the cell moved into its column, its id scope did
  not). Never re-parent or destroy a cell in `bind`; to leave one cell empty, hide the cell itself.

### Drag and drop (`drag=` / `drop=`)

The XML declares what can be picked up (`drag="unit"`) and where it can go (`drop="unit"`) — XML side,
gesture and visuals: XML skill, `reference/drag-drop.md`. C# hears **what went where**, says **whether a
target takes it**, and keeps the data in step:

```csharp
// Who stands for what — in the bind, like any per-row state (rows are reused: write it every bind).
grid.BindItems(formation, (IControl slot, UnitVm u) =>
{
    slot.Get<Frame>("unit").Hidden = u == null;
    slot.Get<Text>("name").TextValue = u?.Name ?? "";
}).AddTo(screen);

// A swap, applied right in the callback (optimistic) — the structure is already back to normal.
UI.Drag.OnDrop.Where(e => e.Kind == "unit").Subscribe(e =>
{
    int a = e.SourceIndex, b = e.TargetIndex;      // row indices in the nearest <ScrollList> / <Carousel>
    var next = formation.Value.ToArray();
    var swapped = next[b] != null;
    (next[a], next[b]) = (next[b], next[a]);
    formation.Value = next;                        // synchronous push: both cells re-bound
    if (swapped) e.Fly(e.Source, from: e.Target);  // the displaced unit flies from B back to A
    api.SaveFormation(next);                       // on failure push the old array back
}).AddTo(screen);

// Acceptance on top of the kind: asked once per drag, when it is lifted.
weaponSlot.DragData = ItemType.Weapon;
weaponSlot.CanDrop = d => d.Data is ItemVm it && it.Type == ItemType.Weapon;
bag.BindItems(items, (IControl cell, ItemVm it) => cell.Get("item").DragData = it).AddTo(screen);
```

- **`UI.Drag.OnDrop`** (every Screen) fires after the target's own **`control.OnDrop`**, synchronously, once the
  structure is back to normal: **push right there**. The event carries `Kind`, `Source` / `Target`, `Data` /
  `TargetData` (their `DragData`), `SourceScreen` / `TargetScreen`, `SourceIndex` / `TargetIndex` (row index in the
  nearest `<ScrollList>` / `<Carousel>`, else -1; a virtual list reports the item index).
- **After the callbacks, it lands:** the one active drag source of the same kind inside the target — which your push
  just filled — flies in from where the source was let go. Change that with **`e.Land(control)`** (`null` = nothing
  flies); add flights with **`e.Fly(element, from: control)`** (a swap's displaced item). Both work inside the callback
  or later (later = at once). Accepting without updating anything makes the target's **old** content fly in — so
  either push, or defer.
- **`e.Reject()`** — refuse after all: the source flies home, no `receive`.
- **Waiting for a server:** `e.Defer()` inside the callback parks the source over the target (it shows
  `drop-pending`); answer later with **`e.Accept(() => push)`** — the library puts the structure back, runs your
  push, then lands — or **`e.Reject()`**. Nothing new lifts meanwhile (`UI.Drag.IsPending`). `Accept(apply)` **always
  runs `apply`**, even when the wait was cut short (the source destroyed, a timeout) or already answered — confirmed
  data is never dropped; only the animation is skipped then. A push arriving while it waits does not break it. If your
  data arrives by subscription before the server's answer (a call that returns only after its pushes landed), hold your
  re-render while `UI.Drag.IsPending` and draw inside `Accept`'s `apply` — otherwise the parked item and the target show
  the new state before the landing. Safety net: `UI.Drag.PendingTimeout` (10s, `0` = none) gives up an unanswered drop.

```csharp
UI.Drag.OnDrop.Subscribe(e => { e.Defer(); _ = Confirm(e); }).AddTo(screen);

async Awaitable Confirm(DropEvent e)
{
    var ok = await api.MoveUnit(e.SourceIndex, e.TargetIndex);   // your own timeout, shorter than PendingTimeout
    if (!ok) { e.Reject(); return; }
    e.Accept(() => formation.Value = Swapped(formation.Value, e.SourceIndex, e.TargetIndex));
}
```

- **`UI.Drag.OnLift` / `OnHover` / `OnEnd`** — `OnEnd` fires exactly once per drag with `Result` = `Dropped` /
  `Returned` / `Cancelled`; `Target == null` + `ScreenPosition` on a `Returned` end is "dropped outside the UI" (raycast
  your 3D world yourself). `UI.Drag.Current` is the live drag (its `Target` follows the hover). `UI.Drag.IsDragging`.
- **Cancel:** `UI.Drag.Cancel()`; a push to the source's list, any ReSolve, closing its Screen, a modal opening, Escape,
  a touch the system cancels (a call, the notification shade, a system gesture — never taken for a release) cancel too —
  no `OnDrop`, `OnEnd(Cancelled)`. The same signals end a press that has not lifted yet (a hold counting down): nothing
  is lifted and no `OnLift` / `OnEnd` comes at all. A deferred drop's wait ends when the source's Screen starts closing.
- **From a virtual list:** the row a drag was lifted from stays bound to its item until the drag is over, however far
  the list scrolls. `e.Data` and `e.SourceIndex` (the item's index) are taken at the lift — read the item from the event;
  `e.Source` is that row only until the drop settles. Write `DragData` in every bind (a recycled row keeps the previous
  item's otherwise). A push to the list cancels a drag from it, so a list that refreshes on its own holds its pushes
  during a drag — the push you make in `OnDrop` is not held (`IsDragging` is already false there):

```csharp
var dirty = false;
void Refresh()
{
    if (UI.Drag.IsDragging) { dirty = true; return; }   // a push now would cancel the drag
    items.OnNext(Query());
}
UI.Drag.OnEnd.Subscribe(_ => { if (dirty) { dirty = false; Refresh(); } }).AddTo(screen);
```

- **A source with `dragGhost`** (XML: the source stays put and a picture of one of its images follows — a shop, a
  library) needs no C# of its own; the same events come. Two things read differently: **`ScreenPosition`** is where the
  drop is judged — the picture's centre, which with a finger is **above** the finger (raycast your 3D world from there,
  not from the touch); and **`e.Land(control)`** names where the **picture** flies (fitted to it) — that control does not
  fly itself; `null` / no such control = into the target. A `Land` called after it has landed does nothing. A rejected,
  returned or cancelled drop fades the picture where it is; the source never moved.
- **Lock a source** with `Interactable = false` (a drag declared in the XML is replayed on every ReSolve; don't switch
  `DragKind` off from code to lock it). `UI.Drag.SortingOrder` (4000) is the layer a lifted thing draws in.

### TabBar

```csharp
var bar = screen.Get<TabBar>("topbar");

// Static XML tabs already exist; subscribe to selection changes:
bar.OnSelectionChanged
   .Subscribe(tab => Debug.Log($"selected: {tab?.Id}"))
   .AddTo(screen);

// Or per-Tab:
screen.Get<Tab>("edit").OnSelected
      .Subscribe(_ => OpenEditor()).AddTo(screen);

// Dynamic: clear and rebuild from a data source (same shape as ScrollList.BindItems):
bar.BindItems(
    items,
    (Tab tab, MyModel m) => { tab.Text = m.Name; tab.Bind = m.FrameId; })
   .AddTo(screen);

// Custom Template (when Tab needs to be wrapped — e.g. <HStack><Icon/><Tab id="tab"/></HStack>):
bar.BindItems<MyModel, IControl>(
    items,
    (slot, m) => slot.Get<Tab>("tab").Text = m.Name)
   .AddTo(screen);

// Keyed: rows follow their items, so the selection follows its item too (see "Keyed rows" below):
bar.BindItems<MyModel, IControl, long>(
    items,
    (slot, m) => slot.Get<Text>("status").TextValue = m.Status,
    key: m => m.Id)
   .AddTo(screen);

// Deselect everything — the "no page open" state. Hides every bind-ed Frame and pushes null
// through OnSelectionChanged. What a panel's own close button calls:
bar.ClearSelection();

// Query API:
bar.Count;          // current tab count
bar.SelectedIndex;  // -1 if none: an empty BindItems list, ClearSelection(), or allowSwitchOff
bar.SelectedTab;    // Tab ref or null
bar.GetAt(i);
```

**A re-pick announces nothing.** Re-clicking the selected tab raises no `OnValueChanged` / `OnSelected` / `OnSelectionChanged` (and no `<Animation on="checked">` replay) — nor does `IsOn = false` written to the only selected tab of a bar that keeps one, which the group puts straight back. The same holds for re-clicking the on member of a radio `<Toggle group>`. Events come only for a real change; with `allowSwitchOff` clicking the selected tab off is one.

Setting `tab.IsOn = true` triggers mutex (other Tabs flip to false via the TabBar's private `ToggleGroup`) AND auto-shows the `bind`-ed Frame — no manual `frame.GameObject.SetActive(...)` needed. If `BindItems` is called with an empty list, `OnSelectionChanged` fires with `null` to let subscribers clear UI state. After hot-reload, re-Bind just like ScrollList.

**Selecting without animation.** `tab.SetIsOn(true, animate: false)` (and `bar.ClearSelection(animate: false)`, `toggle.SetIsOn(on, animate: false)`) is the selection a Screen's opening makes: every `<Animation on="checked">` / `reverse-on="unchecked"` the change drives lands on its end state at once — on this tab and on the one the group turns off — and the state colours snap. Use it to sync the UI to state that lives elsewhere (restoring a selection, mirroring a pick made on a map, re-applying it after a re-bind); keep `IsOn = …` for answering the player. Events (`OnValueChanged`, `OnSelectionChanged`, the `bind` page) fire exactly as for `IsOn`, so an echo guard on your side still applies.

```csharp
selecting = true;                                   // the host's own echo guard
bar.GetAt(row).SetIsOn(true, animate: false);       // the row is already unfolded, no 0.2 s reveal
selecting = false;
```

**The Tab you select has to be an active one.** A `hidden="true"` Tab (or one inside an inactive
`<Add>` block) is out of uGUI's `ToggleGroup`, so while a visible tab is on, `IsOn = true` on it is
**refused and warned once** (`Tab 'x' is inactive … IsOn = true is ignored`) — the group would
otherwise flip the visible tab straight back on, leaving two pages showing and `OnSelectionChanged`
announcing a tab that never held. A hidden Tab is not a page switch: a page's sub-views (list ↔
detail) switch *inside* the page — a `<Pages>` for code (below), or a nested `<TabBar>` for the
player (see authoring-promptugui-xml → `reference/controls-tabs.md`, *Sub-views inside a page*):

```csharp
// the "shop" page IS a <Pages id="shop_panel" selected="shop_list"> with <Frame id="shop_list"/> +
// <Frame id="shop_detail"/> inside; the tab binds the <Pages> (bind= takes any control)
screen.Get<Pages>("shop_panel").Show("shop_detail");
```

Only a group that is inactive *as a whole* is exempt — a bar on a page that is itself hidden, or a
`<TabMenu>`'s collapsed popup: there `tab.IsOn = true` from code works (nothing visible is left to
bounce), and the switch shows when the page does.

**The empty selection.** `OnSelectionChanged` emits `null` every time the selection goes to none, so
null-check `tab` in a subscriber. Switching from one tab to another never reports a momentary
`null`. Three things produce it: an empty `BindItems` list, `ClearSelection()`, and a switch-off
click when the XML wrote `<TabBar allowSwitchOff="true">` (which also opens the bar with nothing
selected — see authoring-promptugui-xml). `ClearSelection()` itself needs no attribute: clearing
from code is always legal, only clearing by *click* is what `allowSwitchOff` governs. It also
sticks — a bar that has been cleared once stops auto-selecting its first tab for good, so a Variant
flip / theme switch / resize (each of which re-solves the Screen, and each of which used to re-run
the auto-select) will not re-open the page the player just closed. Both are on `<TabMenu>` too,
where the collapsed handle then shows a blank caption.

`bar.BindItems<T, TSlot>` lets the template root be any `IControl`; `bar.BindItems<T>` is shorthand when the template root _is_ a `<Tab>` directly. The `<Tab>` reachable inside the slot is found via `ScopedIds` first, then a recursive child walk — Templates without an id'd Tab still work as long as exactly one `<Tab>` exists in the subtree. A **row** is the whole template instance (the slot), not just its Tab: a rebuild removes and disposes rows whole, the Tab's siblings and their `.AddTo(slot)` subscriptions included.

**Without a key every push rebuilds every row**: the selection is lost (an `allowSwitchOff` bar opens empty again, any other re-selects its first tab — neither is announced), `checked@` animations start over, images load again. **Keyed rows** — `BindItems(items, bind, key: m => m.Id)` (`BindItems<T, TKey>` / `BindItems<T, TSlot, TKey>`, on `<TabMenu>` too) — follow their items the way a keyed `ScrollList` does:

- A row whose key survives the push is **reused in place**: bound again (every row is re-bound on every push, `.AddTo(slot)` from the previous bind released first) and moved to its new position. Its Tab keeps its `isOn`, so the **selection follows its key**, and nothing it drives replays — the bound page stays shown, an `<Animation on="checked@tab">` does not play again.
- A new key gets a new row; a vanished key's row is removed.
- The selected key gone: `OnSelectionChanged` announces the new state once — `null` (`allowSwitchOff`, or after `ClearSelection()`), or the first tab of a bar that always has a selection. An unchanged selection announces nothing.
- The previous push is matched by key when it came from any keyed `BindItems` with the same `TKey` (a fresh `BindItems(Observable.Return(list), …, key)` per push works). The first keyed push replaces static rows and rows from an unkeyed push whole. A null or duplicate key rejects the whole push (logged via R3; the rows stay as they were).

### TabMenu

The same tab group, folded into a popup. **Every selection member above works identically** —
`OnSelectionChanged`, `SelectedTab`, `SelectedIndex`, `Count`, `GetAt`, every `BindItems` overload
(keyed ones included), `itemTemplate` — because `<TabBar>` and `<TabMenu>` share one implementation. What it adds is the
open / closed state:

```csharp
var menu = screen.Get<TabMenu>("channel");

menu.OnSelectionChanged
    .Subscribe(tab => Chat.Switch(tab?.Id))
    .AddTo(screen);

menu.OnExpanded.Subscribe(_ => Sfx.Play("ui_open")).AddTo(screen);
menu.OnCollapsed.Subscribe(_ => Sfx.Play("ui_close")).AddTo(screen);

menu.IsExpanded;    // read-only
menu.Expand();      // no-op when already open, or when interactable is false
menu.Collapse();
menu.Toggle();      // what clicking the handle does

// Dynamic rows — identical to TabBar:
menu.BindItems(channels, (Tab tab, Channel c) => { tab.Text = c.Name; tab.Icon = c.IconKey; })
    .AddTo(screen);
```

The collapsed handle mirrors the **selected** tab's `text` and `icon`, so `tab.Text = "…"` on the
selected row re-captions the menu automatically; `menu.RefreshCaption()` exists but you should not
normally need it.

### Suggestions (an `<InputField>`'s suggestion list)

A `<Suggestions>` child of an `<InputField>` (XML side: authoring-promptugui-xml `reference/controls-suggestions.md`) is reached through the field — `field.Suggestions` (null without one) — or by its own id. Rows are pushed exactly like a `ScrollList`'s: the same four `BindItems` overloads, positional or keyed reuse, `.AddTo(row)` released before a reused row is bound again, every row bound on every push.

```csharp
var search = screen.Get<InputField>("search");
var list = search.Suggestions;

IReadOnlyList<Item> shown = Array.Empty<Item>();
list.BindItems(
        search.OnInput
              .Select(q => Api.Search(q))                        // Observable<IReadOnlyList<Item>> per query
              .Switch()                                          // only the latest one's results arrive
              .Do(items => shown = items),
        (IControl row, Item it) => row.Get<Text>("name").TextValue = it.Name,
        key: it => it.Id)
    .AddTo(screen);

list.OnSubmit.Subscribe(s =>
{
    if (s.IsChosen) Open(shown[s.ChosenIndex]);   // ChosenIndex is into the LAST push
    else Search(s.Text);                          // Enter / submitIcon with no highlight
}).AddTo(screen);
```

| Member | |
|---|---|
| `BindItems(source, bind[, key])` (+ `<T, TSlot>` forms) | push rows; an **empty push closes** the list without disarming it |
| `Count` | items in the last push |
| `IsOpen` | showing |
| `Open()` | arms the list: it shows while the field edits and the last push was non-empty — e.g. recent searches on focus |
| `Close()` | closes and disarms (stays closed until the user types again or `Open()`) |
| `HighlightedIndex` (get / set) | the keyboard highlight, −1 = none; ignored while closed or on a row that cannot be chosen; a push resets it to −1 |
| `OnSubmit` | `Observable<SuggestionSubmit>` — every submit: `Text`, `ChosenIndex` (−1 = the typed text), `IsChosen` |
| `OnHighlightChanged` | `Observable<int>`, −1 = back to none |
| `OnOpened` / `OnClosed` | `Observable<Unit>` |

- **Submit semantics.** A typed-text submit (Enter / gamepad South without a highlight, `submitIcon`, the soft keyboard's Done) raises `InputField.OnSubmit(text)` first, then `Suggestions.OnSubmit((text, −1))`. Choosing a suggestion (click, Enter / South on a highlight, `submitIcon` with a highlight) raises **only** `Suggestions.OnSubmit((text, i))` — `InputField.OnSubmit` means "the typed text was submitted". With a list, subscribe to `Suggestions.OnSubmit` alone. Every submit closes the list and ends the edit.
- **Choosing does not rewrite the field.** Write `search.TextValue = shown[i].Name` in your handler if you want that — a code write raises no `OnInput`, so it does not query again.
- **Push only the latest results** (R3 `Switch`), and **never push an empty list as "loading…"**: an empty push closes the list, and the results re-open it — a blink.
- **Rows that cannot be chosen** ("No match", "Loading…", a group title): push them as items and set `row.Interactable = false` in the bind. The row shows in `state-disabled`, the highlight skips it, a press on it does nothing, and a push of only such rows still opens the list. Every row starts choosable before its bind, so set only the `false`s; `HighlightedIndex` set to such a row is ignored.

  ```csharp
  list.BindItems(results.Select(r => r.Count > 0 ? r : NoMatch),   // NoMatch = a one-item list with a message item
      (IControl row, Item it) =>
      {
          row.Get<Text>("name").TextValue = it.Name;
          row.Interactable = !it.IsMessage;
      }).AddTo(screen);
  ```
- Escape / gamepad B closes only the list (the field keeps editing, the text is not rolled back). A dialog, a routed page / Modal or the Loading overlay appearing over it closes it **and ends the edit**.


### Popover (a floating panel anchored to any control)

A `<Popover>` (XML side: authoring-promptugui-xml `reference/controls-popover.md`) is reached by its id; the controls in its panel too — a popover is not an id scope, so `screen.Get<Btn>("menuDelete")` works directly.

```csharp
var menu = screen.Get<Popover>("rowMenu");

menu.Open(anchor);              // any control in the same Screen; open on another anchor = close (Code) + reopen
menu.Open();                    // anchored to its on="click@<id>" trigger; throws without one
menu.OpenAt(eventData.position);// a screen point (PointerEventData.position) — right-click menus; no anchor
menu.Toggle(anchor);            // open on it, or close when already open on it
menu.Toggle();                  // the trigger's toggle; throws without on=
menu.Close();

menu.IsOpen;                    // bool
menu.Anchor;                    // IControl — null while closed or opened with OpenAt
menu.OnOpened;                  // Observable<Unit> — opening started: measured and placed
menu.OnClosed.Subscribe(r => …);// Observable<PopoverCloseReason>, as closing starts
```

`PopoverCloseReason`: `Code` (`Close()`, a reopen on another anchor, made non-interactable) · `Trigger` (its `on=` button again) · `Escape` (Escape / gamepad Start / B, top of the chain) · `OutsidePress` · `Covered` (a dialog, routed page / Modal, Loading) · `AnchorLost` (the anchor destroyed, hidden, disabled, scrolled out of view, or its `<ScrollList>` row given to another item) · `Replaced` (an unrelated popup opened) · `HostGone` (its Screen closing, an ancestor switched off, `Dispose`) · `EditEnded` (`closeOnEditEnd="true"` and the edit in its panel ended).

- **One popover, many rows**: keep the row's item in a field, `menu.Toggle(row.Get<Btn>("more"))` from the row's bind (`.AddTo(row)`), act on the field from the menu's buttons and call `Close()` — pressing inside the panel never closes it by itself.
- **A field that should take typing at once** (a search popover with `placement="over-end"` covering its icon): opening does not start editing. Start it when it opens — `pop.OnOpened.Subscribe(_ => field.BeginEdit()).AddTo(screen);` — under the pointer and the gamepad alike (the phone keyboard opens). `screen.Focus("searchField")` instead leaves gamepad users on the field, waiting for A / Enter (the two-level model).
- **Closing when the field's edit ends**: write `closeOnEditEnd="true"` on the popover instead of closing it from `OnEndEdit` yourself. Done by hand, two things go wrong: `BeginEdit()` from a failed submit is undone (the submit's `OnEndEdit` closes the panel the field is about to edit in again), and on Android a suggestion tapped while the keyboard hides is lost (the edit ends before the tap is released). The popover sees both — it closes one frame after the edit is seen over, waits while a suggestion row is held, and keeps going when the user moved on to another control in the panel (XML skill, `controls-popover.md` *A field in the panel*). A submit that should keep the panel calls `field.BeginEdit()`; one that is done calls `pop.Close()`.
- **Does not open** (nothing happens — check `IsOpen`) when it is not interactable, the anchor or the popover's parent is inactive, the anchor is not interactable, or its layer is covered by a dialog / Loading. `anchor == null` throws `ArgumentNullException`; an anchor in another Screen or inside the popover throws `ArgumentException`.
- **`Hidden`** reads `!IsOpen`; `Hidden = true` closes; `Hidden = false` does nothing (opening needs an anchor). `Interactable = false` closes it.
- **Re-entrancy is safe**: opening another popup from `OnClosed`, or calling `Close()` from a `Replaced` handler, leaves no stale entry. `Dispose` while open reports `HostGone` first.
- **Focus**: with gamepad navigation on, a panel with something focusable cages the focus (cells a `BindItems` built included); closing gives it back to the anchor (or, for `OpenAt` / `AnchorLost` / `HostGone`, to what was selected before).
- It is an `IExpandable` source like `<TabMenu>` / `<Collapsible>`: `<Animation on="expand">` inside the panel, `<Show on="expand@<id>">` outside.

### `<Collapsible>` — the inline fold

```csharp
var panel = screen.Get<Collapsible>("tasks");

panel.OnExpanded / panel.OnCollapsed;   // Observable<Unit> — the same source <Animation on="expand"> listens to
panel.OnToggled.Subscribe(open => Prefs.TasksOpen = open).AddTo(screen);   // Observable<bool>, the NEW state
panel.OnState;                          // Observable<InteractState> of the header bar

panel.IsExpanded;                       // read-only — state changes only through the three below
panel.Expand(); panel.Collapse();       // programmatic: these work even while interactable is false
panel.Toggle();                         // the gesture — what the header's click and Submit run, and
                                        // what interactable="false" blocks

panel.Text = "任务"; panel.Icon = "ui:quest";   // built-in caption (skip when you supplied a <Header>)
screen.Get<Text>("tasks/count");        // a node from inside <Header> — ordinary id scope
```

Rows come from an ordinary `<ScrollList>` used as the body child rather than an `itemTemplate` of the
panel's own: `screen.Get<ScrollList>("tasks/list").BindItems(...)`. An **open** panel republishes its
content's height every layout pass, so pushing new rows through `BindItems`, hiding one, or switching
locale re-flows it with nothing to call.

`expanded` is runtime-owned (like `isOn` / `value`): once the user has folded the panel, a ReSolve
will not push the XML's value back. Setting `Expanded` from code plays the transition, same as
`Expand()` / `Collapse()`.

Picking a row closes the menu — including re-picking the row already selected, which uGUI's
`ToggleGroup` swallows (no `onValueChanged`) and which `OnSelectionChanged` therefore never sees.
Setting `tab.IsOn = true` from code closes it too, and works even while the menu is closed: the rows
live in a deactivated popup where uGUI's own mutual exclusion does not run, so the shared tab-group
core enforces it instead. That holds because **every** row is inactive together — it is not a
licence for a hidden row among visible ones: with the menu open, selecting a `hidden="true"` row
from code is refused with a warning exactly as in a bar (see *The Tab you select has to be an active
one* above).

Expanded is runtime state — `screen.ReSolve()` (a resize, a Variant flip, a theme switch) re-measures
the panel but never closes it.

### Pages

`<Pages>` is the code-driven page switcher: its direct children are pages, exactly one active at a
time (the rest are deactivated, never destroyed — every `Get<T>` path into them still works).

```csharp
var views = screen.Get<Pages>("pageBuild");
views.Show("newView");                                  // = views.Selected = "newView"
views.Selected;                                         // current page id
views.SelectedPage;                                     // the IControl
views.PageIds;                                          // ["slotsView", "newView", "detailView"], declaration order
views.OnSelectedChanged.Subscribe(id => …).AddTo(views);   // fires on a real change only (same id = no-op)
```

- `Show()` with an id that names no page warns once per id and leaves the selection alone.
- `selected=` is **runtime-owned** like `Tab.isOn`: once code has switched, a resize / Variant flip /
  theme switch keeps that page; untouched, a `selected.portrait=` override still applies (and
  `OnSelectedChanged` fires for it — subscribers see "the page changed", whoever changed it).
- Do **not** write a page's `Hidden` yourself (`screen.Get<Frame>("newView").Hidden = true`): the
  container owns its pages' activeSelf and re-asserts it on every ReSolve. Hide the whole group
  through the `<Pages>`; switch with `Show()`.
- A `<Tab bind="pageBuild">` can point straight at the `<Pages>` — `bind=` accepts any control.
- Pages are static: no `BindItems`, no `<Add>` into a `<Pages>`, and a `screen.Instantiate(tpl, pages)`
  instance is not a page (it is not a child).

**Tooling** — the UI Preview's page picker, a debug overlay — enumerates them with
`screen.FindAll<Pages>()`: every control of a type in the Screen, static tree in declaration order,
then live dynamic subtrees (`BindItems` rows, `Instantiate` instances); destroyed ones are dropped.
Business code that knows what it wants keeps using `Get<T>(id)`.

### Carousel

```csharp
// Dynamic cards (same shape as ScrollList.BindItems):
screen.Get<Carousel>("banner")
      .BindItems(banners, (IControl card, Banner b) => {
          card.Get<Text>("title").TextValue = b.Title;
          card.Get<Btn>("cta").OnClick.Subscribe(_ => Open(b.Link)).AddTo(screen);
      }).AddTo(screen);

// Custom template slot type:
screen.Get<Carousel>("banner")
      .BindItems<Banner, BannerCard>(banners, (BannerCard card, Banner b) => card.Bind(b))
      .AddTo(screen);
```

Control API:

```csharp
var car = screen.Get<Carousel>("banner");
car.Current;                       // 当前页（int，runtime-owned；resize 不重置）
car.Count;                         // 卡片数
car.CardAt(1);                     // card i in card order (declared / bound order); null when out of range
car.GoTo(2, animated: true);       // 跳到指定页（默认带动画）
car.Next(); car.Previous();        // 前/后一页（默认带动画）
car.Playing = false;               // 暂停/恢复自动播放（interval > 0 才有效）
car.OnCurrentChanged
   .Subscribe(i => Analytics.BannerView(i))
   .AddTo(screen);                 // Observable<int>：任意来源的页变化，dedup 相同值
```

> 居中选择器（`<Carousel fill="false">`，见 XML skill）的左右翻页箭头：放两个 `<Btn>`，`OnClick` 绑 `car.Previous()` / `car.Next()`——已是 public 方法，无需新 API。

Reach a card with `car.CardAt(i)`, not through the strip's child order: when the cards may overlap (negative
`spacing` / `gap`, an `edgeScale` above 1, or any of the tilted-card attributes) the carousel reorders the
strip's children every frame so the card nearest the focus paints on top. `CardAt` follows the card order.

The edge attributes (`edgeScale` / `edgeAlpha` / `edgeAngle` / `edgeDim` / `edgePerspective` / `gap`) are
XML-owned: every ReSolve re-applies what the markup declares and resets what it does not. The C# shorthands
`car.EdgeScale = 0.8f` / `car.EdgeAlpha = 0.5f` apply at once but last only until the next ReSolve.

`current` is a **runtime-owned state** (same as Tab `isOn`): resize / Variant / Theme ReSolve does NOT reset the page. `current.<variant>` initial overrides still apply when the user has not navigated at runtime; once navigated, the user's choice wins.

### Markdown

`<Markdown>` renders a Markdown document into a built-in scrollable subtree. The primary path is dynamic: set content from C# after the screen opens.

```csharp
var md = screen.Get<Markdown>("patchNotes");

// Dynamic load (primary path)
md.Text = await Http.GetString(url);            // set triggers full re-render; get returns the source string
md.BindText(localizedMarkdownStream).AddTo(screen);  // reactive — re-renders on each push (i18n / live)

// Link clicks
md.OnLinkClicked
  .Subscribe(url => UI.Markdown.HandleLink(url))
  .AddTo(screen);                               // fires with the raw url string; default does NOT open browser

// Per-control style (null falls back to UI.Markdown.DefaultStyle)
md.Style = MarkdownStyle.CreateDefault();
md.Style.BodySize = 18;                          // base font size for ALL text (body + headings). XML attr: fontSize=
md.Style.HeadingScales = new float[] { 2.5f, 2f, 1.75f, 1.5f, 1.25f, 1f };  // per-level h1..h6 transform scale over BodySize — headings magnify via localScale (font stays native size → pixel-font-crisp). Integer scales = pixel-perfect.
md.Style.BodyColor = "primary";                 // base text color for all body text (paragraphs/headings/lists/…); "" = default ink. Links keep LinkColor
md.Style.BoldStyle = "underline accent";        // how **bold** + headings + table headers render (XML: boldStyle=). Space-separated: keywords bold/underline/italic/strikethrough/none + one color (token/hex/CSS/alpha). Default "bold" → TMP <b> (faux-bold; ugly on pixel fonts). "none" → strip
md.Style.Padding = 2;                            // px inset of content within the scroll viewport (XML: padding=); default 2 keeps outlined fonts from clipping. 0 = flush

// Per-control image resolver (null falls back to UI.Markdown.ImageResolver)
md.ImageResolver = myLocalResolver;

// Global setup (call once at boot)
UI.Markdown.UseWebImageResolver();              // built-in http(s)/file downloader + URL→Texture cache
UI.Markdown.DefaultStyle = MarkdownStyle.CreateDefault();  // global baseline
UI.Markdown.ImageResolver = myResolver;         // global fallback resolver
```

**Key properties and methods:**

| Member | Description |
|---|---|
| `md.Text { get; set; }` | Markdown source string. `set` triggers a full synchronous re-render of the subtree (text is immediate; images load async). `get` returns the last-set source. |
| `md.BindText(Observable<string>)` | Subscribes to a stream and re-renders on each push. Returns `IDisposable` — always `.AddTo(screen)`. |
| `md.OnLinkClicked` | `Observable<string>` — emits the raw `url` string from `[text](url)` when the user taps a link. Default: no-op. Wire to `UI.Markdown.HandleLink` or your own router. The rendered paragraphs are `<Text>` controls wired through `Text.OnLinkClicked` (left button, muted by `interactable="false"`); unlike a plain linked `<Text>` the whole paragraph is hit, so a drag anywhere on the text scrolls. |
| `md.Style` | Per-control `MarkdownStyle` override. `null` = use `UI.Markdown.DefaultStyle`. |
| `md.ImageResolver` | `Func<string, Awaitable<Texture2D>>` per-control image resolver. `null` = use `UI.Markdown.ImageResolver`. |
| `UI.Markdown.Renderer` | `IMarkdownRenderer` — auto-set by `MarkdigBootstrap` when Markdig is installed. `null` = plain-text fallback. |
| `UI.Markdown.DefaultStyle` | Global `MarkdownStyle` baseline; `MarkdownStyle.CreateDefault()` out of the box. |
| `UI.Markdown.ImageResolver` | Global image resolver fallback. Set once at boot. |
| `UI.Markdown.UseWebImageResolver()` | Installs a built-in `UnityWebRequestTexture`-backed resolver with URL→`Texture2D` cache. WebGL-safe (`Awaitable`, no `System.Threading`). |

**`UI.Markdown.HandleLink(string url)`** — the default link policy, also usable from
your own `OnLinkClicked` subscriptions on standalone `<Markdown>` screens. If
`UI.Router.Scheme` is set and the url starts with `<Scheme>://`, it navigates via
`UI.Router.Navigate` (failures are logged, NOT handed to the system browser);
everything else goes to `Application.OpenURL`. Note this changed MarkdownBox's default:
with a Router scheme configured, deep links inside markdown now navigate instead of
opening a browser. Want `.md` links to open nested MarkdownBoxes? That's one line:
`onLinkClicked: url => { if (url.EndsWith(".md")) _ = MarkdownBox.OpenUrl(url); else UI.Markdown.HandleLink(url); }`

**`text` is runtime content**: a value set from C# at runtime survives resize / Variant / Theme ReSolve. The DefaultText lock prevents the XML-declared value from overwriting runtime content (same mechanism as `<Text text>`). Variant overrides on `text.<variant>` still apply when the user has not yet set `Text` from C#; once set from C#, the runtime value wins.

**Image loading**: `Text` set renders text immediately. Block-level images (`![ ](url)`) are loaded asynchronously by the configured `ImageResolver`. Each image shows alt text as a placeholder until the texture arrives. A render-generation token (`_renderGen`) ensures that textures arriving late (after a re-render or `Dispose`) are discarded safely. Without a registered resolver, images remain as alt-text placeholders.

**Requires Markdig**: see *Setup — installing Markdig* in authoring-promptugui-xml → [`reference/controls-markdown.md`](../authoring-promptugui-xml/reference/controls-markdown.md). Without Markdig (`UI.Markdown.Renderer == null`) `<Markdown>` displays the raw source as a single plain `<Text wrap>` and logs a one-time `Debug.LogWarning`.

## Instantiating a template from C# (`screen.Instantiate`)

For things that are generated per data item but are **not a list** — nameplates that follow
bodies on a star map, floating damage numbers, map markers — where the host keeps its own pool
and positions, and only needs "give me one instance of this template":

```csharp
IControl Instantiate(string template, IControl parent);        // lands where an XML child of parent would
IControl Instantiate(string template, RectTransform parent);   // exactly there (positioning shell, prefab inner RT)
```

```xml
<Template name="Nameplate">
  <Frame anchor="stretch">
    <Text id="name" anchor="center" fontSize="14">?</Text>
  </Frame>
</Template>
<Screen name="StarMap">
  <Frame id="labelLayer" anchor="stretch"/>
</Screen>
```

```csharp
var plate = screen.Instantiate("Nameplate", screen.Get("labelLayer"));
plate.Get<Text>("name").TextValue = body.Name;
body.Name.Subscribe(n => plate.Get<Text>("name").TextValue = n).AddTo(plate);   // instance lifetime
// ...
plate.Dispose();                                                              // the ONLY way to destroy it
```

- **`template` is what you would write in `itemTemplate=`**: a `<Template name>` visible to this
  Screen's document (own file, Imports as `ns.Name`, commons) first, then a registered Control tag
  (`Instantiate("Text", …)` gives a bare `<Text>`). Neither → `KeyNotFoundException`, like `Get`.
- **Every `<Param>` of the template needs a `default=`** — there is no invocation to supply
  arguments (same rule as `itemTemplate=`; a violation throws `ParseException` naming the call).
  Runtime data goes through setters on the instance, not through params.
- **Ids live in the instance's own scope**: `root.Get<T>("id")` / `root.Get("a/b")`. They never
  appear in `screen.Get(...)`, so a hundred instances of one template do not collide.
- **The instance re-solves with the Screen** exactly like a `BindItems` row: Variant flips, theme
  switches and locale changes replay its attributes (code-set `TextValue` / `isOn` / `value` /
  `Hidden` / `Interactable` / `Icon.Name` / `Image.Sprite` / `Text.Color` are kept — the runtime-takeover
  lock, see *Runtime-owned attributes*); `scale="Nx"` / `<r>r` follow the canvas; a plain resize
  replays scale only. Cost is linear in instances (a few µs each); hidden instances are replayed too.
- **`parent` must be inside this Screen** (an `ArgumentException` otherwise). An `IControl` parent
  puts the instance where an XML child of it would go — a `<Btn>`'s content holder, a
  `<Collapsible>`'s body — not necessarily on its own `RectTransform`. A `RectTransform` parent is
  used verbatim.
- **Destroy with `root.Dispose()`**, never `Object.Destroy(root.GameObject)`. `Dispose` releases
  every subscription tracked with `.AddTo(root)` / `.AddTo(child)`, runs the `Dispose` of every
  control inside the instance (each once), and then destroys the (wrapper-aware) GameObject. A bare
  `Destroy` is tolerated — the Screen forgets the instance lazily — but those subscriptions leak
  until the Screen closes. Instances still alive at `Close` are disposed by the Screen; there is no
  `Screen.Destroy(instance)` API.
- **After a hot reload, instantiate again** — the Screen was rebuilt, the instances are gone (same
  rule as re-calling `BindItems`).

**Host-driven position: use a positioning shell.** A ReSolve replays the instance root's declared
`anchor` / `size` / `margin`, so a position you wrote to `root.RectTransform.anchoredPosition` jumps
back to the template's declared spot on the next Variant / theme / locale change. Content you
reposition every frame does not care; anything that sits still does. Keep host-driven geometry on a
RectTransform **you** own and instantiate the template inside it with `anchor="stretch"` — the
built-in focus cursor works this way:

```csharp
var layer = screen.Get("labelLayer");
var shell = new GameObject("np", typeof(RectTransform)).GetComponent<RectTransform>();
shell.SetParent(layer.RectTransform, worldPositionStays: false);
shell.sizeDelta = new Vector2(120, 32);
var plate = screen.Instantiate("Nameplate", shell);       // template root anchor="stretch"
// every frame: shell.anchoredPosition = WorldToCanvas(body.Position);
// teardown:    plate.Dispose(); Object.Destroy(shell.gameObject);
```

**Pooling is a host-side ten-liner.** `Hidden` set from code survives ReSolve (runtime-owned, whether
or not the template declares `hidden=`), and `Dispose` cascades, so:

```csharp
sealed class PlatePool {
    readonly Stack<IControl> _free = new();
    public IControl Rent() {
        if (_free.TryPop(out var c)) { c.Hidden = false; return c; }
        return screen.Instantiate("Nameplate", layer);
    }
    public void Return(IControl c) { c.Hidden = true; _free.Push(c); }   // caller re-binds on Rent, like a BindItems binder
}
```

A reused instance keeps whatever the previous user set — bind everything you care about on every
`Rent`, the same contract as a `BindItems` binder.

## Runtime-owned attributes (`Hidden` / `Interactable` / `Icon.Name` / `Image.Sprite` / `Text.Color`)

A ReSolve (resize, Variant flip, theme or locale switch) replays every node's XML attributes. The
things code writes all the time are **runtime-owned**, on the same contract as `isOn` / `value` /
`expanded` / `selected`: the XML value is the *initial* state, and once code has written the
property the replay leaves it alone.

```csharp
placeholder.Hidden = false;        // XML said hidden="true"; stays shown through any ReSolve
confirm.Interactable = false;      // stays disabled — used to be re-enabled by every ReSolve
icon.Name = "ui:warning";          // stays — used to snap back to the XML name=
portrait.Sprite = "faces:" + id;   // stays — a row's <Image sprite="{{pic}}"> no longer snaps back to the Param default
status.Color = "danger";           // stays — and as a token it is still resolved by the current theme
```

- **Write the real initial state in the XML** (`hidden="true"` on a placeholder, `interactable="false"`
  on a not-yet-valid button) — a preview that loads only the XML then shows it — and let C# take over
  from there. No more "don't declare `hidden`, set it in the constructor, re-apply after a resize".
- **What counts as a write**: anything that changes the live value — `Hidden` / `Interactable` /
  `Name` / `Sprite` / `Color` setters, a `BindItems` callback, `Tab.bind`, `<Pages>`. The lock is a
  comparison of the live value against what the last replay wrote, not a flag on the setter.
- **`Btn.Hold`** (`hold=`) is runtime-owned the same way: write it from code and a ReSolve leaves it alone.
- **An untouched node still follows** `hidden.<variant>=` / `interactable.<variant>=` /
  `name.<locale>=` / `sprite.<variant>=` / `color.<variant>=` and a theme `<Style hidden=… sprite=… color=…>`
  (the sample's skin layers). A touched node stops following the theme until its Screen is reopened —
  the same trade-off `isOn` makes. One exception keeps a theme switch whole: a colour **token** that
  code wrote to `Text.Color` is resolved again by each new theme (it is the code's token, not the XML's).
- `Hidden` undeclared in XML is never written by a replay (so a base-less `hidden.mobile=` cannot
  heal — declare a base); `Interactable` undeclared is `true` and is re-applied on an untouched node,
  so a base-less `interactable.mobile="false"` does heal.
- Edge shared with `isOn`: while locked, a Variant may change the declared value without the lock
  noticing; if code then writes a value equal to the stale baseline, the next replay treats the node
  as untouched. Reopen the Screen or write again after the flip if you hit it.

## Colours set from code

A colour written from C# — `Text.Color`, `Image.Color` / `Icon.Color`, `btn.TextColor`,
`toggle.CheckmarkColor`, or a control's own `Color` / `HeaderColor` — takes effect at once and
**survives the control's state visuals**:

- a `*Modulate` hover / press / disable only dims it — the multiplier sits on each graphic's
  CanvasRenderer colour and never rewrites the graphic's own colour;
- the default disabled grey (no `disabled*` authored) greys the glyphs / material and comes off on
  enable, leaving the colour code wrote — also one written while the control was disabled;
- a control's own bg colour becomes the base its `hoverColor` / `pressedColor` / `selectedColor`
  return to (written mid-hover, the hover colour stays until release).

```csharp
price.Color = affordable ? "on-surface" : "danger";   // kept through the Btn's hover / press / disable
buy.Interactable = affordable;
```

Apart from `<Text color>` (runtime-owned, see above), colours are **not runtime-owned**: a ReSolve
(resize, Variant flip, theme or locale switch) replays a `color=` / `textColor=` **declared** in the
XML — or in a `<Style>` the node wears — over what code wrote. When code drives one of those, leave it
out of the XML (an undeclared one is never touched by a replay) or write it again after the switch; on
a `BindItems` row, set it on every bind.

## Variant switching at runtime

```csharp
UI.Variants.Set("mobile", true);    // all open Screens re-apply attribute values
UI.Variants.Set("mobile", false);
```

Variants do **not** rebuild GameObjects — `VariantStore.Changed` triggers `Screen.ReSolve` which re-applies attributes. `<Add>` blocks use a "instantiate once on first activation, only `SetActive`-toggle thereafter" strategy so references and R3 subscriptions survive variant flips.

## Orientation (auto-tracked variants)

The library boots a global `OrientationTracker` (RuntimeInitializeOnLoadMethod → `DontDestroyOnLoad`) that every frame reads `Screen.width` vs `Screen.height` and toggles two reserved, mutually-exclusive variants:

- `portrait` — active when `Screen.height > Screen.width`
- `landscape` — active otherwise (square dims count as landscape, matching `Screen.ApplyCanvasScaler`'s `W >= H → match=0` rule)

A flip is one step: both variants change before a single `VariantStore.Changed`, so open Screens re-solve once per rotation and never against both (or neither) active. `UI.Orientation.Set` gives the same guarantee; two `UI.Variants.Set` calls do not — each fires its own re-solve, and the first runs against the half-flipped state.

XML authors override per-orientation via `attr.portrait="..."` / `attr.landscape="..."` on any element. Typical use: `<Screen reference="1920x1080" reference.portrait="1080x1920">` so each orientation gets its own CanvasScaler reference (and therefore the auto-derived `match` is correct on both axes).

```csharp
UI.Orientation.IsPortrait;                // read current state
UI.Orientation.Set(true);                 // manual override (still subject to AutoTrack overwriting next frame)
UI.Orientation.AutoTrack = false;         // disable auto-tracking; user fully self-manages
```

Portrait-locked games can ignore the system entirely — base values apply when no `.portrait`/`.landscape` override exists, and `landscape` overrides never fire on a locked-portrait device. Don't reuse `portrait` / `landscape` as Variant names for non-orientation state.

## Locale & i18n (C# side)

Switch language at runtime:

```csharp
// Switch locale; swaps both the .po table and the font table
UI.Locale.Set("en");
UI.Locale.SetToSystemDefault();

// Strings extracted from code (these msgid land in the .po alongside XML strings)
var text = string.Format(c, UI.Tr("Total: {0:C}"), price);

// Inside an interpolation hole is fine — the extractor reads holes, so this msgid lands in the .po
await MessageBox.Open($"{UI.Tr("Download failed:")}\n{e.Message}");
```

**The extractor only sees `UI.Tr("...")` with a *literal* first argument.** `UI.Tr($"Hi {name}")` extracts nothing (there is no constant msgid to translate) — wrap the constant part instead: `string.Format(UI.Tr("Hi {0}"), name)`, or split the sentence across `$"{UI.Tr("...")}{value}"`. `ctx:` must be a literal too.

**Translator notes come from `//` comments above the call or at the end of its line.** `Extract Strings` writes them into the `.po` as `#.` lines, next to `in MethodName()`, and `AI Translate Locale` sends them to the model with the string. Use them for what a translator can't see: what the word refers to, length limits, units.

```csharp
// Shown after the server signs this device out
var msg = UI.Tr("Signed in on another device.");

var label = slot switch
{
    // the equipment slot, not the body part
    "hand" => UI.Tr("Hand"),
    "head" => UI.Tr("Head"),             // the helmet slot
    "feet" => UI.Tr("Feet"),
};
```

Here `Hand` gets the note above it, `Head` its trailing note, and `Feet` none.

- A comment on its own line above a statement reaches every `UI.Tr` in it, including later arguments (`// confirm` above `MessageBox.Open(this, UI.Tr("Delete?"))`), but not inside a nested `{ … }` (initializer, lambda body).
- In a list (arguments, switch-expression arms, collection / object initializer elements), a comment above one item belongs to that item only. A section comment in a `switch` table reaches only the arm right below it. To annotate several arms, put a comment on each.
- A trailing comment belongs to the `UI.Tr` calls that end on its line, and to nothing else. It never reaches the next line. On a line with no `UI.Tr` (`case X: // note`, `Foo(); // note`) it reaches nothing.
- `/* … */` is ignored.

**Rules for the whole game go in the system prompt, not in notes**: glossary, tone, names to keep. It is set under Project Settings → PromptUGUI → Translation, either as text stored in `ProjectSettings/PromptUGUI.asset` or, when `systemPromptFile` there names one, as a project-relative text file (**Move to File...** creates `ProjectSettings/PromptUGUI.TranslationPrompt.md` by default). When a file is named, edit that file: the text in the asset is not used. Keep the `{{targetLocale}}` placeholder.

Locale switching rides the Variant pipeline — already-open Screens auto-ReSolve. `UI.Locale.Set("zh-Hans")` internally registers `zh-Hans` as an active Variant; don't reuse that name for non-locale state.

**A switch commits once the new locale has loaded.** `Set(x)` first loads x's `.po` and every runtime catalog; until all of it is in, the current locale stays fully in effect — text, fonts, the locale Variant, `UI.Locale.Current` — so nothing re-rendered meanwhile shows a msgid. Then it switches in one step: table, `Current`, both locale Variants (one re-solve per open Screen), old table unloaded, `Locale.Changed`. `UI.Locale.Pending` names the locale still loading (`null` when none).

- With the default Resources loader (or any `PoResolver` returning completed Awaitables) the switch is done before `Set` returns.
- With an async loader (Addressables, downloads) `Current` keeps the old locale until the commit. Need the new one right after switching? `await UI.Locale.SetAsync(x)`, then read `Current`; for the target, read `Pending ?? Current`; to refresh when it lands, subscribe `Locale.Changed`. A test that expects `Set` to move `Current` synchronously must pin a synchronous `PoResolver` — the static one an earlier Play session left behind may be async.
- The latest request wins; `Set(Current)` cancels a pending switch; `Set` of the locale already loading is a no-op. `SetAsync` completes on commit, at once when superseded or cancelled, and throws if the `.po` load fails.
- A failed load switches nothing: the current locale stays, `Set` logs the error, `SetAsync` throws, and `Set(x)` again retries. `ReloadCurrent(Async)` behaves the same way — old entries stay until the new ones are all in, and a failure keeps them.

**`text=` declared in XML auto-retranslates on ReSolve; C#-pushed dynamic text does NOT.** ReSolve only re-applies *XML-declared* values through the translation table — it never re-runs your `BindOptions` / `BindItems` / `TextValue =` calls. So a one-shot `Observable.Return(new[] { UI.Tr("Light"), UI.Tr("Dark") })` snapshots the *current* locale's strings and is stuck there after a language switch. Drive translatable dynamic content off a stream that re-emits on locale change:

```csharp
static Observable<Unit> LocaleTicks =>
    Observable.FromEvent(h => UI.Locale.Changed += h, h => UI.Locale.Changed -= h)
              .Prepend(Unit.Default);   // emit once now + on every UI.Locale.Changed

dropdown.BindOptions(LocaleTicks.Select(_ => (IEnumerable<string>)
    new[] { UI.Tr("Light"), UI.Tr("Dark") })).AddTo(screen);
```

`Dropdown.BindOptions` clears+refills then `RefreshShownValue()` without touching the selected index, so re-emitting an equal-length list just re-captions (no spurious `OnSelected`). A `ScrollList.BindItems` re-emit re-binds every row and keeps the scroll position; a `Carousel` re-emit rebuilds its cards (pass `key:` to keep the centred one). Either way it re-runs your binder for every row, so only re-emit what actually needs retranslating.

`SetToSystemDefault()` / the boot-time `InitializeIfNeeded()` match `Application.systemLanguage` against your configured locales with **RFC 4647 truncation fallback**: an unmatched `zh-Hant-TW` is retried as `zh-Hant`, then `zh`. So a single configured `zh` catches every Chinese system (`systemLanguage` always reports `zh-Hans`/`zh-Hant`, never bare `zh`) — you don't need one entry per script. The matched **configured** spelling is what's used (so `.po` paths resolve), exact beats parent, and it only truncates the *request* — a generic `zh` system won't match a more specific configured `zh-Hans`.

**.po file location (Resources-backed)**: by default `.po` files live in `Assets/Resources/PromptUGUI/i18n/<locale>/` or `/PromptUGUI/i18n-custom/<locale>/`. Files anywhere under those paths are picked up by `Resources.LoadAll<TextAsset>`; subfolder names are ignored.

**.po produced by external tools**: list their folders in `PromptUGUISettings.externalPoRoots` (project-relative, e.g. `Assets/_Project/i18n_server`). Use this for strings your project's extractor cannot see — typically a game server exporting player-visible text (faction names, generated place names) that reaches the client as `UI.Tr(someVariable)`. Semantics: **excluded from extraction, included everywhere else.** `Tools → PromptUGUI → I18n → 1. Extract Strings` neither writes into those folders, lets them win the output-folder election, nor reports their files as orphans; Addressables labelling, `2. AI Translate Locale...` and the runtime loader treat them exactly like your own `.po`. The layout rule is unchanged — files must still sit at `<root>/<locale>/*.po`, or they get no `Locale:` label. Default is an empty list, i.e. no behaviour change.

> External tools must write their **own** files. Writing extra entries into a partition file that extraction owns (e.g. `_code.po`) still loses them on the next extract — `PoFileWriter.Merge` drops anything the current scan didn't produce.

**Runtime .po catalogs** — translations that arrive at runtime (a downloaded UGC pack, a live-ops text patch) register as a catalog, layered over the built-in `.po` and removable on their own:

```csharp
UI.Locale.RegisterRuntimeCatalog("pack42", locale => LoadPackPoAsync(42, locale));   // fire-and-forget, failures logged
await UI.Locale.RegisterRuntimeCatalogAsync("patch", LoadPatchAsync);                 // or await it; rethrows a loader failure
UI.Locale.UnregisterRuntimeCatalog("pack42");                                         // false if not registered

static async Awaitable<IEnumerable<PoEntry>> LoadPackPoAsync(int pack, string locale)
{
    var text = await DownloadTextAsync($"{BaseUrl}/{pack}/{locale}.po");               // your download
    return text == null ? Array.Empty<PoEntry>() : PoParser.Parse(text);
}
```

- The loader is called for the current locale on registration, and again for every later `Set` / `SetAsync` / `ReloadCurrent(Async)`. A locale switch waits for every catalog before it commits (the old locale stays in effect meanwhile) — **give the loader its own timeout**, or a hung download keeps the switch pending forever. A catalog that fails is logged and skipped; the switch still completes.
- Registering while a switch is still loading: the catalog loads for `Current` (the old locale) right away, and for the new locale when the switch commits. `RegisterRuntimeCatalogAsync` completes once the *current* locale's entries are in; it does not wait for the pending switch.
- Precedence: a runtime catalog overrides the built-in translations, and a later catalog overrides an earlier one (so a hot-fix patch works). That also lets a UGC catalog rewrite your own UI strings — filter in the loader (e.g. only accept your pack's `msgctxt`) if that matters.
- Registering (once its entries are in) and unregistering re-apply the open Screens once; unregistering restores whatever the catalog had overridden. Text you pushed from code with `UI.Tr` is not re-translated by this — same as `ReloadCurrent`.
- Names must be non-empty and unique (`InvalidOperationException`, thrown synchronously by both versions). A failed `RegisterRuntimeCatalogAsync` stays registered and is retried on the next switch; discarding its returned Awaitable swallows the exception — use the non-Async version for fire-and-forget.
- Catalogs are cleared at Play-mode start, like runtime sprite sets.

For Addressables-backed `.po` loading (`UI.Locale.UseAddressableResolver`, `Locale:<locale>` labels, `SetAsync`), see **using-promptugui-addressables**.

## Theme switching

`BindItems` 建出来的行**跟随 Variant / 主题重解算**（此前它们在实例化后就冻住，连颜色 token 都不跟）。一次重放的代价随行数超线性增长（50 行约 6 ms，500 行约 500 ms），所以**窗口 resize 刻意跳过它** —— 行所依赖的状态并没有变，而 resize 是成串到来的；转屏仍然能到达行，因为那是切 Variant，走状态路径。For a long list use `<ScrollList virtualize="true">`: only its realized rows — about a screenful — exist to be re-solved.

`UI.Theme.Set` re-derives **colour tokens and `<Style>` packs** — a theme that declares `<Style>`
children re-skins sprites, radii, font sizes and everything else `class=` can carry, in place: the
attributes are replayed through the same path a resize takes, so **no GameObject is rebuilt** and
your `Get<T>` references and R3 subscriptions survive. Cost is one extra pass over the `class=` nodes
on top of the ReSolve a theme switch already triggered; a project whose themes carry only `<Color>`
pays nothing. See authoring-promptugui-xml → **Theme-scoped styles**.

`UI.Theme.Set` is order-independent — it never blocks on the load. You can fire it before the common libraries (where `<Theme>` blocks usually live) finish loading; when the named theme registers, `Theme.Changed` re-fires and open Screens repaint. While pending, color attribute resolution falls back to `Color.white` for token names (literal hex / CSS named values resolve as usual).

```csharp
// Inspect / switch.
UI.Theme.Current;       // string?, the active theme name (= last Set, even if not yet loaded)
UI.Theme.Available;     // IReadOnlyCollection<string> of registered themes
UI.Theme.Set("dark");   // never throws on unknown name; throws ArgumentNullException on null

// Subscribe to switches (Screens do this automatically and ReSolve themselves).
UI.Theme.Changed += newName => Debug.Log($"theme switched to {newName}");

// Programmatic lookup (returns null when no Current theme or token absent).
Color? c = UI.Theme.Lookup("primary");

// Full resolution chain.
Color resolved  = UI.Theme.Resolve("primary");   // token hit
Color resolved2 = UI.Theme.Resolve("#ff8800");   // hex literal
Color resolved3 = UI.Theme.Resolve("red");       // CSS named color
// UI.Theme.Resolve("primaru")  // throws when Current is registered;
//                                 returns Color.white when Current is still pending.
```

### AA / async load idiom

Common pattern with Addressables: the theme file is a row in `PromptUGUISettings → Common Libraries`; fire-and-forget the ensure from `[RuntimeInitializeOnLoadMethod]` (or skip it — the first `LoadDocumentAsync` ensures anyway), then `Set` immediately. No `await` needed in the boot hook.

```csharp
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
static void Boot()
{
    UI.UseAddressableResolver();
    _ = UI.EnsureCommonLibrariesAsync();   // fire and forget; loads the rows declared in PromptUGUISettings
    UI.Theme.Set("dark");                  // queued; takes effect once "dark" registers
}
```

Sequence:

1. `Set("dark")` fires `Theme.Changed` once; any already-open Screens ReSolve → tokens soft-fail to white.
2. The library load completes, `dark` registers, `Theme.Changed` re-fires automatically → Screens ReSolve again → tokens hit real colors.
3. If `Current` still names an unregistered theme after the load (typo, missing source), the loader emits one `Debug.LogWarning` to surface it.

Loads that do not touch the current theme's base chain — a document with no `<Theme>`, or one whose `<Theme>` is the same source already registered (the loader caches parsed sources per `src`) — do **not** fire `Theme.Changed`; only a load that first makes `Current` resolvable, or adds / replaces a block on its chain, does. So opening more Screens never re-ReSolves the ones already open.

### Single-theme projects

If the common libraries register exactly one theme and `UI.Theme.Current` is null, the loader auto-selects it. Multi-theme projects must call `UI.Theme.Set` explicitly (before or after the load, your choice).

### Hot reload

When a `<Theme>` XML file is edited at Editor time, `Theme.Changed` re-fires for the current theme so all open Screens re-color.

## Custom controls

```csharp
public sealed class MyControl : Control {
    UnityEngine.UI.Image _bg;

    public override void OnAttached() {
        _bg = GameObject.GetComponent<UnityEngine.UI.Image>()
              ?? GameObject.AddComponent<UnityEngine.UI.Image>();
    }

    [UIAttr, Preserve] public string Color { set { /* parse hex, apply */ } }
    [UIAttr("backgroundSprite", IsSprite = true), Preserve] public string Sprite { set { /* ... */ } }
}

UI.Registry.Register<MyControl>("MyControl", optionalPrefab: null);
```

- `[UIAttr]` (no name) maps to the camelCase of the property name (`Color` → `color`). `[UIAttr("foo")]` overrides.
- Supported types: `string` / `int` / `float` / `bool`. Use string + parse internally for everything else.
- `[UIAttr(IsSprite = true)]` marks an attribute whose value is a sprite reference resolved via `UI.ResolveSprite` (or `UI.SpriteResolver` for atlas-only `ns:name` lookups). The Editor "Sync Sprite Sets" feature reads this flag to discover which attribute names per tag carry sprite refs, so the atlas auto-packs sprites referenced via non-`sprite` attribute names too (e.g. `<Progress fill='ui:foo' bg='ui:bar' frame='ui:baz' mask='ui:qux'/>`). Custom controls whose setter calls `UI.ResolveSprite` should set the flag; without it, only the conventional attribute name `sprite` is scanned and you'll see "missing sprite" warnings at sync time.
- `[Bind]` on a field auto-wires a child component from a Prefab by child name. Useful when the control has a non-trivial Prefab structure.
- **Controls are built and applied inactive.** In a Screen being opened, an `itemTemplate` row, a `Screen.Instantiate` subtree and every other subtree built at runtime, `OnAttached`, the `[UIAttr]` setters and the apply hooks run while the element is not in the active hierarchy; the Screen or subtree is activated once, when it is complete, so the components you add get their `Awake` / `OnEnable` after every attribute has been applied. (A later re-apply — a Variant, theme or locale change, a window resize — runs on the live tree.) Layout queries (`LayoutUtility.GetPreferredSize`, a layout group's preferred size) answer 0 in these hooks: measure once the Screen or subtree is live — after `UI.Open` / `Instantiate` has returned. Don't rely on `Awake` having run or on `activeInHierarchy` in these hooks, don't start coroutines there, and find ancestors inside the element with `GetComponentInParent<T>(true)`.
- **`Dispose` reaches every control under the one disposed.** A Screen closing, a list retiring or replacing a row, a first `BindItems` push clearing the placeholders and `root.Dispose()` on an instance all run your override exactly once. The GameObject still exists when it runs and goes right after. Release there what the control holds outside its subtree (a static event, a registry, a clock), then call `base.Dispose()` last. A `Dispose` that throws is logged and the rest of the subtree is still disposed.
- **Sound cues:** call `RaiseSfxCue("press")` (protected) from the control's own **user-input** handler. It is resolved against the element's `sfx=` like a built-in (`<VirtualJoystick sfx="press:thump">`); the kind is the registered tag in lower case (`virtualjoystick.press`). Never call it from code paths, attribute setters or initial state.
- `<Toggle>` / `<Slider>` / `<Dropdown>` / `<ScrollList>` / `<TabMenu>` are reference implementations, and **every built-in control is `sealed`** — you cannot subclass them. Two options, in order:
  1. **Re-skin from XML.** Each inner layer has a `<layer>` (sprite) / `<layer>Color` attribute pair: `<Slider fill= fillColor= handle= handleColor=>`, `<Toggle checkmark= checkmarkColor=>`, `<Dropdown arrow= arrowColor= itemColor= itemTextColor= checkmark*>`, `<TabMenu arrow= arrowColor=>`, `<Progress fill= bg= frame= mask=>`; the scrollbar of a `<ScrollList>` / `<Dropdown>` is a `<Scrollbar>` child element (`sprite= color= handle= handleColor=` plus the full `<Frame>` shape set on the track and `handle*` shapes on the handle — see authoring-promptugui-xml `reference/controls-scrollbar.md`). `""` clears a sprite, giving a flat colour-only layer. This covers pixel borders, flat/glass looks and per-theme recolouring without any C#.
  2. **Replace the tag.** For structural changes (different popup layout, extra chrome, new interaction), write your own `Control` and register it over the built-in tag before any Screen opens: `UI.Registry.Register<MyDropdown>("Dropdown")`. XML keeps saying `<Dropdown>`; the registry decides which class builds it. Don't modify the base controls.
- **IL2CPP Managed Stripping (Medium+)**: setter-only `[UIAttr]` properties get their `PropertyInfo` metadata stripped (`Type.GetProperties()` returns nothing for them), reflection misses the property, attribute silently reverts to default in Player builds with no error log. **Pair every `[UIAttr]` and `[Bind]` with `[Preserve]`**: `[UIAttr, Preserve] public string Color { set { ... } }`. `PromptUGUI.Registry.PreserveAttribute` is name-matched by Mono.Linker (any class named exactly `PreserveAttribute`, inheritance does **not** count). All built-in controls already do this; custom controls must too.

### Color attributes on custom controls

Mark color-bearing `[UIAttr]` properties with `IsColor = true`. The setter receives the raw `string` from XML and should call `UI.Theme.Resolve` to convert:

```csharp
[UIAttr(IsColor = true), Preserve]
public string AccentColor
{
    set => _accent.color = UI.Theme.Resolve(value);
}
```

`IsColor = true` enables static lint discovery (the lint pipeline checks hex literals). Runtime resolution is in the setter itself — there is no separate applier branch (same pattern as `IsSprite` + `UI.ResolveSprite`).

If `UI.Theme.Resolve` throws, the exception flows through the reflection setter into `ControlAttributeApplier.ApplyOne`, which wraps it with the node's path — authors see e.g. `<Image id='avatar'> attribute color="primaru": unknown color token "primaru" (no entry in theme 'light', not a valid hex/named literal)`.

## Common mistakes (C#)

| Symptom                                   | Cause                                                                                                                  | Fix                                                                                               |
| ----------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| Element not found at runtime              | `id` only declared inside a `<Template>`, accessed by flat name                                                        | Use path: `screen.Get("templateInstanceId/innerId")`                                              |
| Subscription survives Close → null refs   | Forgot `.AddTo(screen)`                                                                                                | Always tie R3 subscriptions to Screen lifetime                                                    |
| Custom control's `[UIAttr]` ignored       | Property type other than string/int/float/bool                                                                         | Take a string param and parse internally (see `Btn.Color` for a hex example)                      |
| Attrs silently default in IL2CPP build    | Forgot `[Preserve]` next to `[UIAttr]` — Medium+ stripping drops PropertyInfo metadata, reflection misses the property | Always write `[UIAttr, Preserve]` (both from `PromptUGUI.Registry`)                               |
| ScrollList shows nothing after hot-reload | `BindItems` subscription disposed on close, but the ScrollList is rebuilt on reload                                    | Re-call `BindItems` on reload — the convention is to re-wire from a single `OnOpened` entry point |
| `<Icon>` shows pink/error sprite          | `UI.SpriteResolver` not set (or `SpriteSet` not in Resources/SpriteSets)                                               | Call `SpriteResolverHelpers.UseSpriteSetResolver(...)` before any Screen opens                    |
| UGC icon never appears / is 0×0, warning *"its size comes from the sprite"* | An on-demand runtime sprite set shown by an `<Icon>` with no size (`size` defaults to `native`) — the sprite arrives after the size was computed | Give the `<Icon>` / `<Image>` an explicit `size` (or stretch) |
| Error *"loads on demand, and only &lt;Icon name&gt; and &lt;Image sprite&gt; can wait"* | An on-demand runtime set used in `<Btn sprite>`, `<Tab icon>`, a custom control's `UI.ResolveSprite`, … | Show it through an `<Icon>` / `<Image>` child, or register that set eagerly (entries) |
| Callbacks keep firing on a destroyed `Instantiate`'d subtree | `Object.Destroy(root.GameObject)` — the GameObject is gone but `.AddTo(root)` subscriptions were never released | `root.Dispose()` — releases tracked subscriptions, then destroys the (wrapper-aware) GameObject   |
| `Instantiate`'d nameplate jumps back to the template's position on a Variant / theme switch | ReSolve replays the instance root's declared `anchor` / `size` / `margin` | Position a RectTransform shell you own and instantiate the template inside it (`anchor="stretch"`) |
| `tab.IsOn = true` does nothing and warns `Tab 'x' is inactive … IsOn = true is ignored` | A `hidden="true"` `<Tab>` (or one in an inactive `<Add>`) used as an in-page view switch while a visible tab is on — an inactive Tab is out of the `ToggleGroup`, which would bounce the visible tab back on | Switch the page's sub-views inside the page: `frameA.Hidden = true; frameB.Hidden = false;` on sibling `<Frame>`s, or a nested `<TabBar>`. See TabBar → *The Tab you select has to be an active one* |

## Quick reference (cheatsheet)

```
SETUP          UI.UseResourcesResolver("UI")
               UI.Registry.Register<T>("Tag", optionalPrefab)
               SpriteResolverHelpers.UseSpriteSetResolver([spriteSets])
               UI.RegisterRuntimeSpriteSet("pack", entries)    runtime sprite set, all sprites now — any sprite attribute
               UI.RegisterRuntimeSpriteSet("ugc", key => ...)  on demand — <Icon name>/<Image sprite> only; give them a size
               UI.UnregisterRuntimeSpriteSet("pack")           then destroy its sprites yourself
               PromptUGUISettings → Common Libraries           declares the shared libraries (src + optional as); no code
               _ = UI.EnsureCommonLibrariesAsync()            optional warm-up; LoadDocumentAsync ensures them anyway
               await UI.LoadDocumentAsync("screens/Main.ui")   src keeps .ui — Resources strips only .xml
               UI.LoadDocument("Label", xmlString)            sync, no hot-reload

OPEN/CLOSE     var screen = UI.Open("Name");                  returns IScreen
               UI.Close("Name");                              begins closing; same-frame destroy unless the XML declares an exit
               await UI.CloseAsync("Name");                   completes after the GameObjects are destroyed
               screen.IsClosing / screen.OnClosing            exit in progress / fires once at the start of it
               screen.Dispose()                               destroy now, no exit
               screen.CloseAsync() / Dispose()                leave UI's registry like UI.Close (routed page: warns —
                                                              use the Router; dialog: its await throws OperationCanceled)

GET            screen.Get<Btn>("id")                          typed
               screen.Get("id")                               untyped (IControl)
               screen.Get<Btn>("outerId/innerId")             path into Template body
               screen.FindAll<Pages>()                        every control of a type (tooling); static tree in order, then live dynamic subtrees

PAGES          screen.Get<Pages>("id").Show("pageId")         one direct child active at a time; unknown id warns once, keeps selection
               .Selected / .SelectedPage / .PageIds           runtime-owned like isOn: survives ReSolve; untouched selected.<variant> still applies
               .OnSelectedChanged      string (new page id; real changes only, any source)
                                                              never write a page's Hidden yourself — the container re-asserts it

RUNTIME-OWNED  ctl.Hidden = … / ctl.Interactable = …            XML value = initial state; once code wrote it, no ReSolve snaps it back
               icon.Name = "ui:x" / image.Sprite = … / text.Color = …   same; untouched nodes still follow .variant / theme <Style>
                                                              (a token code wrote to Text.Color is still resolved by the current theme)
                                                              (same contract as isOn / value / expanded / selected / current)

INSTANTIATE    var root = screen.Instantiate("Tpl", parent)   parent: IControl (lands as an XML child would) or RectTransform
                                                              name = same thing as itemTemplate=; every <Param> needs default=
               root.Get<Text>("id")                           ids scoped to the instance, never in screen.Get
               root.Hidden = true                             survives ReSolve → pool primitive
               root.Dispose()                                 the way to destroy it (releases .AddTo(root) subs)

HOLD           btn.Hold = 0.6f / Btn.DefaultHold / 0f            <Btn hold>: clicks once when held full; runtime-owned
               btn.OnHold:float (0..1, replays) / btn.HoldProgress
               UI.Navigation.SubmitHeldProbe = () => …         custom input module only: is Submit down?
               cues btn.hold → btn.hold-done | btn.hold-cancel  (always paired; hold-cancel = stop the charge sound)
               btn.LongPress = 0.5f / btn.OnLongPress            <Btn longPress>: tap clicks, held full = OnLongPress (cue btn.long-press)

EVENTS (R3)    .OnClick                Btn
               .OnState                Btn/Tab/Toggle:InteractState (Normal/Hover/Pressed/Selected/Disabled/Focused; replays current)
                                        Selected = active/isOn at rest; <Btn> never emits Selected
                                        Focused = Directional nav mode only; reuses hover visual
               .OnValueChanged         Toggle:bool / Slider:float / InputField:string / Tab:bool
               .OnSelected             Dropdown:int / Tab:Unit (on=true only)
               .OnSelectionChanged     TabBar/TabMenu:Tab (the newly-on Tab, or null when emptied)
               .OnExpanded/.OnCollapsed TabMenu:Unit (popup opened / closed)
               Popover .Open(anchor) / .OpenAt(screenPos) / .Toggle(anchor) / .Close() / .IsOpen / .Anchor
                       .OnOpened:Unit / .OnClosed:PopoverCloseReason (Code/Trigger/Escape/OutsidePress/Covered/
                        AnchorLost/Replaced/HostGone/EditEnded)
               .OnCurrentChanged       Carousel:int (any-source page change, deduped)
               .OnSelectedChanged      Pages:string (any-source page change, deduped)
               .OnEndEdit / .OnSubmit  InputField:string (OnSubmit = the TYPED text; a chosen suggestion is not one)
               .OnInput                InputField:string — user edits only (no code writes / replays / Esc rollback)
               UI.EscapeConsumedThisFrame  bool — the UI spent this frame's Escape / Start / B (closed a popup, a
                                        dialog answered, a field being edited took Esc / B…); skip your own back-key handling
               InputField.Insert(text) at the caret (the live one, or where the edit ended); false = did not fit
                                        characterLimit / read-only / composing; a code write (no OnInput)
               InputField.BeginEdit()  enter edit mode (selects it, opens the phone keyboard; any nav mode, even when
                                        already selected); applied in LateUpdate; false = inactive / disabled / read-only
               InputField.IsEditing    bool — in edit mode (selected-not-editing is false)
               Suggestions .OnSubmit   SuggestionSubmit (Text, ChosenIndex −1 = typed, IsChosen) — every submit
                           .OnHighlightChanged:int (−1 = none) / .OnOpened / .OnClosed:Unit
                           row.Interactable = false in the bind → shown (state-disabled), never chosen
               .OnLinkClicked          Text:string (id of the <link="id"> clicked, read at click time — subscribe
                                        per bind .AddTo(row); only the links become hit) / Markdown:string (url)
               .Subscribe(...).AddTo(screen)   tie lifetime — ALWAYS
               .Subscribe(...).AddTo(control)  per-card/per-control lifetime (use inside BindItems)
               Progress                display-only; .Value = 0.42f (Clamp01); no event
               Cooldown                .Start(total[, remaining]) / .Stop() / .Value (remaining fraction, stops the clock)
                                       .OnReady / .OnCooling (Unit, real flips only) / .IsCooling / .Remaining

DATA PUSH      Dropdown.BindOptions(Observable<IEnumerable<string>>)
               ScrollList.BindItems(Observable<IReadOnlyList<T>>, (slot,t)=>...)
                                       rows are RECYCLED by position: bind writes every property, unconditionally;
                                       .AddTo(slot) released before the next bind; reuseItems="false" opts out
               ScrollList.BindItems(src, bind, key: t=>t.Id)   keyed: rows follow their items (an append = one new row);
                                       null / duplicate key rejects the push (logged via R3, not thrown)
               ScrollList.BindItems(src, t=>t.Form, bind, t=>t.Id)   itemTemplate="A B C": a row template per item (null = first);
                                       rows reused / pooled per template; an unlisted name rejects the push
               <ScrollList virtualize="true">  only rows near the viewport; bind also runs while scrolling;
                                       ItemCount = items, SlotCount = realized rows; bind once, push via Subject
               ScrollList.ScrollToStart() / .ScrollToEnd() / .ScrollToIndex(i)   instant; a hidden list jumps on show
               ScrollList.ScrollIntoView(ctl)  least scroll showing any control inside the rows whole; follows it
                                       while it moves (a row unfolding) until it settles / the user scrolls
               ScrollList.IsAtEnd / .OnAtEndChanged  Observable<bool> (replay + dedupe); stickToEnd="true" follows the end
               ScrollList.OnReordered  Observable<(int From, int To)> — <ScrollList reorder="true">; rows already permuted;
                                       apply RemoveAt(From)+Insert(To) to your data and push; IsReordering while lifted
               ScrollList.SortKey<T,V>(cell, t=>v[, comparer])   the value a column (cell) sorts by — tables and plain lists
               ScrollList.SortBy(cell[, dir]) / .ClearSort() / .Sort / .OnSortChanged   stable on the host's order; a change
                                       re-pushes + ScrollToStart; ListSort{Cell, Direction}; .TableColumns = the <Column>s
DRAG & DROP    UI.Drag.OnDrop          Observable<DropEvent> — any accepted drop (after target.OnDrop); structure is back:
                                       push inside; e.Source/Target, Data/TargetData (DragData), SourceIndex/TargetIndex
               control.DragData        what it stands for (source item / target slot); set in EVERY bind (rows are recycled);
                                       e.Data / e.SourceIndex are taken at the lift (a virtual list keeps the dragged row)
               control.CanDrop         Func<DragInfo,bool> — target acceptance, asked once per lift (refused = drop-deny)
               e.Land(c) / e.Fly(c, from: t)   what flies in (default: the target's one same-kind source) / extra flight (swap);
                                       with dragGhost: where the picture flies (c itself stays)
               e.ScreenPosition        where the drop is judged: the pointer — with dragGhost and a finger, the picture above it
               e.Reject()              goes home; e.Defer() + later e.Accept(() => push) / e.Reject() = wait for a server
               UI.Drag.OnLift / OnHover / OnEnd(Result) / Current / IsDragging / IsPending / Cancel() / PendingTimeout
SOUND          UI.Sfx.OnCue            Observable<SfxCue> — Kind / Action / Key / DefaultKey / Source / Target / Screen;
                                       real user actions only (+ Screen / Modal open & close); cue before the control's event;
                                       no dedupe (ChunkFrame yourself); Control.RaiseSfxCue(action) for custom controls
               field.Suggestions.BindItems(src, bind[, key: t=>t.Id])   ScrollList's reuse contract; empty push closes
                                       (stays armed); .Count / .IsOpen / .HighlightedIndex / .Open() / .Close()
               TabBar.BindItems(Observable<IReadOnlyList<T>>, (Tab tab,t)=>...)
               TabMenu.BindItems(...)  same shape — one shared tab-group implementation
                                       or BindItems<T,TSlot>(...) for wrapped templates (a row = the whole slot)
               TabBar/TabMenu.BindItems(src, bind, key: t=>t.Id)   keyed: rows reused by key, selection follows its key;
                                       selected key gone → OnSelectionChanged once (null / auto-selected first)
               Carousel.BindItems(Observable<IReadOnlyList<T>>, (IControl card,t)=>...[, key: o=>o.Id])
                                                              // key optional: re-centre the centred card by identity on re-emit
                                       or BindItems<T,TSlot>(...) for typed card template
               .AddTo(screen)
               TabBar/TabMenu query: .Count / .SelectedIndex (-1 if empty) / .SelectedTab / .GetAt(i)
               TabBar/TabMenu selection: .ClearSelection()  deselect all (no attribute needed;
                                       hides every bind-ed Frame, emits null, survives ReSolve)
               tab.SetIsOn(on, animate: false) / toggle.SetIsOn(…) / bar.ClearSelection(animate: false)
                                       checked/unchecked <Animation>s land on their end state (as at open); events as usual
               TabMenu state: .IsExpanded / .Expand() / .Collapse() / .Toggle()
               Collapsible:   同上 + .OnToggled: Observable<bool> / .Text / .Icon;expanded 运行期独占
               Carousel query: .Count / .Current (get/set) / .Playing (get/set) / .GoTo(i,animated) / .Next() / .Previous() / .CardAt(i)

MARKDOWN       md.Text = "…"                                 set → full re-render (runtime-owned)
               md.BindText(Observable<string>).AddTo(screen) reactive re-render
               md.OnLinkClicked.Subscribe(url=>…).AddTo(screen)
               UI.Markdown.UseWebImageResolver()             install http(s) image downloader
               UI.Markdown.DefaultStyle = …                  global style baseline
               UI.Markdown.HandleLink(url)      // 默认链接分发:Router scheme → Navigate,否则 OpenURL

NAV            UI.UseGamepadNavigation()                       enable gamepad/keyboard nav (idempotent; new Input System only)
               UI.Navigation.Enable()                          identical alias (UI.Navigation is a nested static class)
               UI.Navigation.IsEnabled                         bool; true after Enable()
               screen.Focus("id" | "outer/inner")             programmatic EventSystem selection; throws KeyNotFoundException on missing id
                                                               // called before Enable() → sets EventSystem sel but no cursor visual
               InteractState.Focused                           active in Directional mode; reuses hover visual (no focusColor in v1)
               OnState.Where(s=>s==InteractState.Focused)      subscribe like hover/pressed
               modal trap + restore                            automatic — no code needed
               XML: focus="true" nav="none" navUp/navDown/navLeft/navRight="id"   → reference/navigation.md

VARIANT        UI.Variants.Set("name", true|false)            re-applies, no rebuild
PREVIEW        UI.ShowPreviewContent                          build <Preview> content? false in the game (default; reset on
                                                               entering Play); UI Preview / document host turn it on
ORIENTATION    UI.Orientation.IsPortrait                      auto-tracked: portrait / landscape variants
               UI.Orientation.Set(bool)                       manual override
               UI.Orientation.AutoTrack = false               disable global tracker
LOCALE         UI.Locale.Set("en")                            commits once en has loaded; old locale stays in effect meanwhile
               await UI.Locale.SetAsync("en")                 completes on commit; throws if the .po load fails (locale unchanged)
               UI.Locale.Current / .Pending                   locale in effect / locale still loading (null when none)
               UI.Locale.SetToSystemDefault()
               UI.Tr("...")                                   extract + translate
               UI.Locale.RegisterRuntimeCatalog("pack", locale => ...)   runtime .po layered over built-in; Unregister… removes it

THEME          UI.Theme.Set("dark")                           switch active theme; order-independent (accepts unregistered name); fires Theme.Changed
               UI.Theme.Resolve(value)                        token → base chain → literal hex/CSS-name; soft-fails to Color.white when Current is set but not yet registered
               UI.Theme.Lookup(token)                         token-only lookup; returns Color? (no literal fallback, no throw)
               UI.Theme.Changed                               event Action<string>; fires on Set, post-load registration of pre-Set theme, and hot reload — not on loads that leave the current theme's chain unchanged

CANVAS         UI.CanvasConfigurator = (canvas, name) => { ... }
               runs AFTER XML canvas= / reference= apply

CUSTOM         class X : Control { override OnAttached() { ... } }
               [UIAttr] / [UIAttr("name")]    string/int/float/bool only
               [Bind] field                   auto-wire child by name
               UI.Registry.Register<X>("Tag", prefab)

MODAL          var r = await MessageBox.Open(text, MsgBtn.OK|MsgBtn.Cancel, icon, title)
               MessageBox.Open(text, [(label,key),...], icon, title, mode)  custom labels
               MessageBox.Open(text, ..., mode: ModalMode.Queued)  排队,不叠加
               var s = await InputBox.Open(title, message, initial, placeholder,
                                           contentType, okLabel, cancelLabel, mode)
                       // confirm → text ("" if empty); cancel/ESC → null
                       // Enter respects ok.Interactable (disable ok → Enter gated too)
               await MarkdownBox.Open(markdown, title, onLinkClicked, mode, configure, ct)
                              // 无按钮富文本框(公告/邮件);×/点背景/ESC 三通道关闭,关闭即完成
                              // onLinkClicked null → 链接默认 UI.Markdown.HandleLink
               await MarkdownBox.Open(loader, title, ...)  // loader: Func<CT,Awaitable<string>>
                              // 先显示 loadingText 占位,完成后热替换;关窗自动取消 loader 的 ct
               await MarkdownBox.OpenUrl(url, title, ...)  // 裸 GET 糖;鉴权内容用 Open(loader)
               var lv = await CenteredSlideBox.Open(items, bind, title, confirmLabel, mode, configure, ct)
                              // 居中卡片选择器(关卡/角色弹窗,内含 fill=false peek Carousel);T:class
                              // 返回选中对象(取消 ×/背景/ESC → null);bind 填内置卡槽 cover/name(同 BindItems)
                              // 点侧卡居中,点居中卡 or 确认按钮 = 确认;换皮 CenteredSlideBox.XmlSrc 指自己 XML
                              // items 可传 Observable<IReadOnlyList<T>> (反应式) + key: o=>o.Id 身份保持居中
               var (item,key) = await CenteredSlideBox.Open(items, bind, buttons, title, mode, configure, ct)
                              // multi-button overload → SlideSelection<T>(.Item/.Button/.Cancelled)
                              // ≥2 buttons: tap-centred-card shortcut disabled (must click a button); side-tap still centres
                              // label shown as-is (wrap UI.Tr for i18n); key = stable branch discriminator; cancel → .Cancelled(Button==null)
                              // default skin: button0..button4 (5 slots); >5 → InvalidOperationException; empty → ArgumentException
                              // custom XmlSrc: add button{i} ids; skin id changed confirm→button0 vs single-button overload
               configure:     Action<IScreen> trailing arg on every Open (MessageBox/InputBox/Loading/MarkdownBox/CenteredSlideBox)
                              // post-bind hook → live Screen; reach any control w/o subclassing
                              // e.g. InputBox.Open(t, configure: s => s.Get<Btn>("ok").Interactable = false)
                              // base ModalRequest<T>.Configure field → custom modals get it free
               ESC priority   Cancel > No > Close   (OK-only → no-op)
               override XML   MessageBox.XmlSrc = "MyUI/Modals/Foo.ui"   (keep .ui suffix)
                              prereq #1  resolver registered + (Addressables) address pre-registered
                              prereq #2  <Screen name="..."> byte-equal to MessageBox.XmlSrc
                              else: InvalidKeyException / "Modal screen 'X' not loaded; call LoadDocument first"
                              (do NOT call LoadDocument manually — auto via ModalDocCache.EnsureLoaded)
               required ids   text  title  ok  cancel  yes  no  close   (icon optional)
                              MarkdownBox required ids: title  markdown  close  backdrop  (backdrop = Image, click closes)
                              CenteredSlideBox required ids: title  close  button0..button4  cards(Carousel fill=false itemTemplate)  backdrop  + 卡槽(默认 cover/name)
                              // both overloads use button0..; single-button's confirmLabel just sets button0's text (no separate confirm id)
               backdrop       author writes <Image anchor="stretch"/> — NOT auto-injected
               UI.Modal.OpenAsync(new MyRequest(), ModalMode.Popup) custom ModalRequest<T>
                              override TryEscape(out T) to map ESC → result
               UI.Modal.CloseAll()                          cancel all (OperationCanceledException);
                                                            a dialog the cancelled code opens stays up
               after await    the dialog is already off the stack: IsAnyOpen = the layers below, focus
                              restored, Esc → next layer; open a Popover / set focus / next dialog at once
                              // read a dialog's extra inputs in configure / at the click, not after await
               UI.Modal.SortingOrderBase = 1000             default; configurator can't pin sortingOrder
LOADING        var h = Loading.Open(text, configure); h.Close()  idempotent; h.IsClosed
               Loading.XmlSrc = "MyUI/Modals/Foo.ui"        override; only <Text id="text"> recognised
               Loading.SortingOrder = 500                   overlay 层带,低于 dialog
               concurrent Open() → independent overlays at the same band (no ref-count)

ROUTER         UI.Router.Scheme = "myapp"                   optional scheme enforcement (null = any/none)
               UI.Router.Map(name, src, screen=null,        register a Page or Modal destination
                             present=Page, parent=null,
                             onEnter: (screen,q)=>{},
                             confirmLeave: async (screen,to,ct)=>bool)   asked before it leaves the chain; false = stay
               UI.Router.MapTab(name, parent, tabId,        register a Tab destination (selects <Tab> in host)
                                onEnter: (screen,q)=>{})
               UI.Router.MapPrompt(name, parent, run)       register a Prompt (async flow, no screen)
                             run = async (RouteQuery q, CancellationToken ct) => { ... }
               UI.Router.IsMapped(name)                     bool
               UI.Router.Clear()                            remove all registrations

               await UI.Router.Open("name")                 reconcile chain to name
               await UI.Router.Open("name", query)          with RouteQuery
               await UI.Router.Navigate("myapp://name?k=v") parse URL then Open
               await UI.Router.Back()                       navigate to parent; no-op at root
               Open/Navigate/Back(..., confirmLeave: false) ask no page; void a question in progress
               await UI.Router.TryOpen(name, query)         → RouteOutcome Arrived / Declined / Dropped / Superseded
               await UI.Router.TryNavigate(url)             same, URL form (errors still throw)
               await UI.Router.Reset()                      close entire chain (asks nobody; voids a question)
               UI.Router.Transition = RouteTransition.Sequential   wait for the outgoing page's exit before building the next (default Overlap)
               UI.Router.PageSortingOrderBase = 0           routed Page sortingOrder = Base + depth × Step (depth = Pages ahead in the chain)
               UI.Router.PageSortingOrderStep = 10          ≥ 4 (setter throws); overrides the configurator on routed Pages
               UI.UnloadAll() (reconnect boundary)          full reset: chain+docs+open before re-Map; Clear()/Reset() alone NOT enough

               UI.Router.Current                            top name (null when empty)
               UI.Router.Chain                              IReadOnlyList<string> root→top
               UI.Router.Changed                            event Action; fires after each reconcile

               q.Get("k", fallback)  q.GetInt("k", 0)      RouteQuery read helpers
               q.Has("k")  q["k"]  q.Raw                   (IReadOnlyDictionary<string,string>)

               pass ct: to InputBox.Open/MessageBox.Open    so Prompt run can cancel the dialog cleanly
```

## Modal dialogs

PromptUGUI ships a generic modal stack in `PromptUGUI.Application.Modals` plus five
builtin overlays: a `MessageBox` dialog, an `InputBox` text prompt, a `MarkdownBox`
read-only rich-text viewer (announcements / mail, built on the `<Markdown>` control),
a `CenteredSlideBox` card selector (level / character picker, built on the `fill="false"`
peek `<Carousel>`), and a `Loading` spinner. **Every modal IS a real
`Screen` instantiated from `.ui.xml`** — anchor / margin / Variant / locale / `<Icon>`
all work normally. The modal subsystem only adds: stack management, ESC handling, and a
sortingOrder band above regular Screens.

### Quick usage

```csharp
using PromptUGUI.Application.Modals;

// Default messagebox
var r = await MessageBox.Open(UI.Tr("Save changes?"),
                              MsgBtn.Yes | MsgBtn.No | MsgBtn.Cancel);
if (r == MsgBtn.Yes) await game.SaveAsync();

// Custom button labels (still returns mapped MsgBtn flag)
var r2 = await MessageBox.Open(UI.Tr("File not found."),
    new[] { (UI.Tr("Retry"), MsgBtn.OK), (UI.Tr("Skip"), MsgBtn.Cancel) });

// Optional icon and title; ModalMode.Queued waits behind any current dialog
await MessageBox.Open("Saved.", MsgBtn.OK,
    icon: "ui:check", title: "Done", mode: ModalMode.Queued);

// InputBox: text prompt. Returns the text on confirm/Enter, null on cancel/ESC.
// "" (empty) is distinct from null — empty submit vs cancelled.
string name = await InputBox.Open(UI.Tr("Your name?"), placeholder: UI.Tr("e.g. Link"));
if (name != null) game.PlayerName = name;

// password prompt with a sub-message line
string pw = await InputBox.Open(UI.Tr("Enter password"),
    message: UI.Tr("at least 8 chars"), contentType: "password");

// MarkdownBox: read-only rich-text viewer (announcements / mail). No buttons;
// closes via the × button, clicking the backdrop, or ESC. Completes when closed.
await MarkdownBox.Open(noticeMarkdown, title: UI.Tr("Notice"));

// Custom link routing (replaces the default UI.Markdown.HandleLink dispatch):
await MarkdownBox.Open(mailBody, title: mail.Subject,
    onLinkClicked: url => MyRouter.HandleDeepLink(url));

// Deferred content: opens immediately showing "*Loading…*", swaps in the markdown
// when the fetch completes, and cancels the fetch if the user closes the box first.
await MarkdownBox.OpenUrl("https://cdn.example.com/notice.md", title: UI.Tr("Notice"));

// Authenticated content: bring your own loader (the ct is cancelled on close).
await MarkdownBox.Open(ct => Api.FetchMailBodyAsync(mailId, ct), title: mail.Subject);

// CenteredSlideBox: centered card selector (level / character picker). Generic items +
// a bind callback (same shape as Carousel.BindItems). Returns the SELECTED item on
// confirm, null on cancel (× / backdrop / ESC). Tap a side card to centre it; tap the
// centred card or the confirm button to pick it. T must be a reference type.
var level = await CenteredSlideBox.Open(levels,
    bind: (card, lv) => {
        card.Get<Text>("name").TextValue = lv.Name;   // fill the built-in card slots
        card.Get<Image>("cover").Sprite  = lv.Cover;
    },
    title: UI.Tr("Select level"));
if (level != null) game.StartLevel(level);            // got the whole object; id = level.Id

// Default skin is a FINITE list (no wrap-around). Want a looping carousel instead?
//   configure: s => s.Get<Carousel>("cards").Loop = true

// Multi-button overload: returns SlideSelection<T> (.Item, .Button, .Cancelled).
// label is shown as-is — wrap in UI.Tr(...) for i18n; key is the stable branch discriminator (never use label as key).
// With ≥2 buttons the "tap centred card = confirm" shortcut is auto-disabled — the user
// MUST click a button. Tapping a side card still centres it. Cancel (× / backdrop / ESC)
// → result.Cancelled == true (Button == null, Item == null).
// Default skin provides button0..button4 (5 slots). Passing more → InvalidOperationException
// (override XmlSrc and add button{i} ids). Empty buttons list → ArgumentException.
// NOTE: custom skins from the single-button era used id="confirm" — rename it to "button0".
var (level, action) = await CenteredSlideBox.Open(
    levels, BindCard,
    buttons: new[] { (UI.Tr("Play now"), "play"), (UI.Tr("Harder difficulty"), "hard") },
    title: UI.Tr("Pick a level"));
if (action == null) return;            // cancelled
if (action == "play") StartLevel(level);
// else action == "hard" → StartLevel(level, hard: true)

// Reactive items: the card set changes live (orders appear/disappear) AND each
// card's fields tick. Pass Observable<IReadOnlyList<T>> for membership; subscribe
// per-card fields inside `bind` with .AddTo(card). `key` keeps the centred card
// by identity across membership changes (so confirm submits the object the user sees).
var picked = await CenteredSlideBox.Open(
    items: liveOrders,                       // Observable<IReadOnlyList<OrderVM>>
    bind: (card, vm) => {
        var price = card.Get<Text>("price"); // cache; don't Get every tick
        vm.Price.Subscribe(p => price.TextValue = p.ToString("C")).AddTo(card);
    },
    title: UI.Tr("Select order"),
    key: o => o.Id);                         // identity for centred-card preservation
// Membership change (add/remove/reorder) triggers a full card rebuild (NOT keyed diff).
// For high-frequency lists, use ScrollList instead.
// Per-card live fields: subscribe in bind + .AddTo(card); card is disposed on rebuild or close.
// Cache card.Get<T>(...) handles outside the per-tick callback.

// Different card style? point CenteredSlideBox.XmlSrc at your own .ui, keeping the id
// contract: backdrop / panel / title / close / button0..buttonN / cards (Carousel fill="false")
// + your card template's slots.
```

### API surface (`PromptUGUI.Application.Modals`)

```csharp
// Every Open helper takes a trailing `configure: Action<IScreen>` — a post-bind hook that
// hands you the live modal Screen so you can reach ANY control without subclassing (disable
// the OK Btn, wire field validation, restyle, …). It runs AFTER the builtin Bind, so it
// overrides builtin wiring. See "Customizing a builtin modal" below.
public static class MessageBox {
    public static string XmlSrc { get; set; } = "PromptUGUI/Modals/MessageBox.ui";

    public static Awaitable<MsgBtn> Open(
        string text, MsgBtn buttons = MsgBtn.OK,
        string icon = null, string title = null,
        ModalMode mode = ModalMode.Popup,
        Action<IScreen> configure = null);

    public static Awaitable<MsgBtn> Open(
        string text,
        IEnumerable<(string label, MsgBtn key)> buttons,   // also sets the .Buttons mask
        string icon = null, string title = null,
        ModalMode mode = ModalMode.Popup,
        Action<IScreen> configure = null);
}

public static class InputBox {
    public static string XmlSrc { get; set; } = "PromptUGUI/Modals/InputBox.ui";

    // confirm/Enter → entered text ("" if empty); cancel/ESC → null
    // Enter (OnSubmit) respects the ok Btn's Interactable — disabling ok in `configure`
    // gates Enter too, so OK is the single source of truth for "can submit".
    public static Awaitable<string> Open(
        string title,
        string message     = null,   // optional line under the title
        string initial     = null,   // prefill text
        string placeholder = null,
        string contentType = null,   // InputField.contentType, e.g. "password" / "email"
        string okLabel     = null,
        string cancelLabel = null,
        ModalMode mode     = ModalMode.Popup,
        Action<IScreen> configure = null);
}

public static class MarkdownBox {
    public static string XmlSrc { get; set; } = "PromptUGUI/Modals/MarkdownBox.ui";
    // Returns a non-generic Awaitable: completes when the box is closed
    // (× button / backdrop click / ESC). No buttons can be configured.
    public static Awaitable Open(
        string markdown, string title = null,
        Action<string> onLinkClicked = null,        // null → UI.Markdown.HandleLink
        ModalMode mode = ModalMode.Popup,
        Action<IScreen> configure = null,
        CancellationToken ct = default);
    // Deferred content: shows loadingText (default "*Loading…*") until loader
    // completes, then hot-swaps. The loader's ct is cancelled when the box closes
    // (any channel). Loader errors render "**Failed to load.**" + message — catch
    // inside your loader to customize.
    public static Awaitable Open(
        Func<CancellationToken, Awaitable<string>> loader, string title = null,
        Action<string> onLinkClicked = null, string loadingText = null,
        ModalMode mode = ModalMode.Popup, Action<IScreen> configure = null,
        CancellationToken ct = default);
    // Plain unauthenticated GET sugar over Open(loader).
    public static Awaitable OpenUrl(string url, /* same trailing params */);
}

public static class CenteredSlideBox {
    public static string XmlSrc { get; set; } = "PromptUGUI/Modals/CenteredSlideBox.ui";

    // Static single-button overload: returns the selected item, or null on cancel.
    // Tap a side card to centre it; tap the centred card OR the confirm button to pick.
    public static Awaitable<T> Open<T>(
        IReadOnlyList<T> items, Action<IControl, T> bind,
        string title         = null,
        string confirmLabel  = null,
        ModalMode mode       = ModalMode.Popup,
        Action<IScreen> configure = null,
        CancellationToken ct = default) where T : class;

    // Static multi-button overload: returns SlideSelection<T>.
    // ≥2 buttons disables the "tap centred card" shortcut — user must click a button.
    // label is shown as-is (wrap in UI.Tr for i18n); key is the stable branch discriminator.
    // Default skin exposes button0..button4 (5 slots).
    // Throws InvalidOperationException if buttons.Count exceeds available skin slots.
    // Throws ArgumentException if buttons is empty.
    public static Awaitable<SlideSelection<T>> Open<T>(
        IReadOnlyList<T> items, Action<IControl, T> bind,
        IEnumerable<(string label, string key)> buttons,
        string title         = null,
        ModalMode mode       = ModalMode.Popup,
        Action<IScreen> configure = null,
        CancellationToken ct = default) where T : class;

    // Reactive single-button overload: items is Observable<IReadOnlyList<T>>.
    // On each re-emit the card set is fully rebuilt; `key` re-centres the previously-centred
    // card by identity (Func<T,object>; e.g. key: o => o.Id). Key not found → clamp to nearest.
    // ≤1 OnCurrentChanged per emit. Subscribe per-card live fields inside `bind` with .AddTo(card).
    // Membership change = full rebuild (NOT keyed diff); for high-frequency lists use ScrollList.
    // Static overloads are unchanged; `key` exists only on reactive overloads (static lists never rebuild).
    public static Awaitable<T> Open<T>(
        Observable<IReadOnlyList<T>> items, Action<IControl, T> bind,
        string title         = null,
        string confirmLabel  = null,
        ModalMode mode       = ModalMode.Popup,
        Action<IScreen> configure = null,
        Func<T, object> key  = null,
        CancellationToken ct = default) where T : class;

    // Reactive multi-button overload: same reactive semantics + `key` as the single-button form.
    public static Awaitable<SlideSelection<T>> Open<T>(
        Observable<IReadOnlyList<T>> items, Action<IControl, T> bind,
        IEnumerable<(string label, string key)> buttons,
        string title         = null,
        ModalMode mode       = ModalMode.Popup,
        Action<IScreen> configure = null,
        Func<T, object> key  = null,
        CancellationToken ct = default) where T : class;
}

// Result of the multi-button CenteredSlideBox.Open overload.
// Supports deconstruction: var (item, key) = await CenteredSlideBox.Open(...).
public readonly struct SlideSelection<T> where T : class {
    public T    Item      { get; }   // selected object; null if cancelled
    public string Button  { get; }   // clicked button key; null if cancelled
    public bool Cancelled { get; }   // == Button == null; true on ×/backdrop/ESC
    public void Deconstruct(out T item, out string button);
}

[Flags] public enum MsgBtn { None=0, OK=1, Cancel=2, Yes=4, No=8, Close=16 }
public enum ModalMode { Popup = 0, Queued = 1 }

public static class Loading {
    public static string XmlSrc { get; set; } = "PromptUGUI/Modals/Loading.ui";
    public static int SortingOrder { get; set; } = 500;   // keep < SortingOrderBase
    public static LoadingHandle Open(string text = null, Action<IScreen> configure = null);
}

public sealed class LoadingHandle {
    public bool IsClosed { get; }
    public void Close();                                  // idempotent
}

// nested under UI:
public static class UI.Modal {
    public static int SortingOrderBase { get; set; } = 1000;
    public static int QueuedCount { get; }
    public static bool IsAnyOpen { get; }

    public static Awaitable<TResult> OpenAsync<TResult>(
        ModalRequest<TResult> request, ModalMode mode = ModalMode.Popup);

    public static void CloseAll();                        // cancels every pending await
}
```

### Behavior

- **Stacking (`ModalMode`)**: **`ModalMode.Popup`** (default) shows the dialog immediately,
  stacked on top of any current dialog — use it for nested dialogs (e.g. a confirm dialog
  opened from inside another modal). **`ModalMode.Queued`** waits until the whole dialog
  stack is empty, then shows as the new base; multiple `Queued` dialogs show FIFO — one
  opened by the code after another dialog's `await` too, behind the ones already waiting.
  Closing the top dialog reveals the one below.
- **When the `await` returns, the dialog has already left the stack.** Whatever ends it — a
  button, Escape, its `ct`, its Screen closed from a `configure` hook, `CloseAll`, a teardown —
  the dialog stack is put right first, and the awaiting code resumes after that, inside the same
  call and frame: `UI.Modal.IsAnyOpen` / `QueuedCount` describe the layers below, keyboard /
  gamepad focus is back where it was before the dialog came up, and Escape goes to the next
  layer down. So the code after `await` can open a `<Popover>`, set the focus or open the next
  dialog right away — nothing covers the page any more. A dialog with an exit animation is
  still fading out as a non-interactive ghost at that point; one without has been destroyed.
  A `Queued` dialog that was waiting comes up after that code's synchronous part, closing a
  popover it opened (a dialog appearing over a popup closes it).
- **ESC / Android Back**: only the top dialog responds; maps to `Cancel > No > Close` in
  that priority (whichever flag is set in the requested `buttons` mask wins). ESC on an
  `OK`-only dialog does nothing. The listener (`ModalEscapeListener`) is auto-attached —
  **no XML markup is required**. It uses `UnityEngine.InputSystem` when
  `ENABLE_INPUT_SYSTEM` is defined (bindings: `<Keyboard>/escape` + `<Gamepad>/start`),
  else legacy `Input.GetKeyDown(KeyCode.Escape)`. `Loading` overlays do NOT have this
  listener — they're not dismissible by input.
- **Who answers an Escape** — one decision per key press, however many listeners heard it,
  in this order:

  | # | Up on screen | Escape / Start | Gamepad B |
  |---|---|---|---|
  | 1 | A blocking tutorial step (`TutorialMode.Block`) | swallowed — nothing closes | swallowed |
  | 2 | An open `<Dropdown>` list | the list closes | the list closes |
  | 3 | An open popup (`<Popover>` / `<TabMenu>` / a suggestion list) not under the top dialog | the popup closes | the popup closes |
  | 4 | An ad-hoc dialog | the top dialog's `TryEscape` (refusing still consumes it) | — |
  | 5 | A routed `Modal` on top of the chain | `UI.Router.Back()` (a guard's rejection, a leave confirmation being asked or answering "stay", still consumes it) | — |
  | 6 | A text field being edited | Escape: consumed — TMP cancels the edit (rolling the text back); Start: not consumed | consumed — TMP cancels the edit |

  So a dialog with a menu open inside it survives the press that closes the menu, and a routed
  Modal behaves the same. Row 6 is last: a field in a dialog does not keep the dialog open (the dialog
  answers, and TMP cancels the edit too), a field in a popover does not keep the popover. A field that
  is only selected (not editing) is not row 6. While it edits, the field is a listener itself, so the
  press is heard on a plain page too.
- **Your own back key sees the same press.** Game code that reads Escape / Cancel itself (an Input
  System action polled in `Update`, `Input.GetKeyDown`) to leave a mode, clear a selection or go back
  gets the press the UI just used to close a popover — one press, two effects. Check
  **`UI.EscapeConsumedThisFrame`** first: true in the frame PromptUGUI spent the press on any row of
  the table above (a blocking step swallowing it included).

  ```csharp
  void Update()
  {
      if (!_cancel.WasPressedThisFrame() || UI.EscapeConsumedThisFrame) return;
      ClearSelection();
  }
  ```

  With the Input System the UI decides in the input update, before every `Update`. With only the
  legacy Input Manager its listeners poll in `Update`, so read the flag in `LateUpdate` there.
  **Known limitation with only the legacy Input Manager:** the open `<Dropdown>` list hears Escape through the
  EventSystem's Cancel, the rest of the chain through those polling listeners, and the order of the two `Update`s is the
  engine's — one Escape can close the list *and* the dialog or popup under it. Install the Input System package.
- **A dialog closes the popups under it.** Opening a dialog from code — or a routed child page,
  a routed Modal, a `Loading` overlay — closes an open `<TabMenu>` / `<Dropdown>` list on the
  layers below, before the dialog records the focus to return to: closing it puts the focus back on
  the menu's handle. Toasts and tutorial steps leave them open.
- **Raycast / sortingOrder**: each dialog's Canvas overrides `sortingOrder` to
  `UI.Modal.SortingOrderBase + routed Modals in the Router chain + depth` (depth 0 = bottom
  of dialog stack) — so a dialog raised from a routed Modal panel always draws above it.
  Loading overlays sit at `Loading.SortingOrder` (default 500). Keep `Loading.SortingOrder <
UI.Modal.SortingOrderBase` so dialogs opened during a Loading appear above it.
- **Dim backdrop is part of the XML, not auto-injected.** If you want clicks blocked on
  empty space outside your dialog box, include a stretched Graphic in your override XML
  (the builtin uses `<Image id="backdrop" anchor="stretch" color="#000000FE" raycastTarget="true"/>`),
  and write `raycastTarget="true"` on the dialog panel too — nothing catches the pointer
  unless it says so (XML skill, **Pointer hit-testing**). Without those two declarations
  pointer raycasts pass through to the Canvas underneath, and a click on the dialog body
  reaches the backdrop (for `CenteredSlideBox` / `MarkdownBox` that is the cancel press).
  The `id="backdrop"` itself has no special meaning to Bind — any id (or none) works as
  long as the Graphic exists; the builtin `OnPointerDown` subscription would turn a
  backdrop's `raycastTarget` on by itself, but modality is a declaration, not a side
  effect, so the shipped XML says it.
- **Locale / Variant**: a dialog is a regular `Screen` — `UI.Locale.Set(...)` and
  `UI.Variants.Set(...)` ReSolve open modals in place, no rebuild. Fonts swap on locale
  switch like in any other Screen (`<Text font="title">` etc.).
- **MarkdownBox** has no result value — it returns a non-generic `Awaitable` that
  completes when the box closes. `title: null` hides the title row and the markdown area
  expands to fill. The × close button always floats top-right above the content. To
  resize the box, use `configure` (e.g. `s.Get<Controls.Image>("dialog")`…). Links
  default to `UI.Markdown.HandleLink` (see below); pass a non-null `onLinkClicked` to fully replace
  that behaviour.

### Customizing a builtin modal (the `configure` hook)

Every builtin `Open` (`MessageBox` / `InputBox` / `MarkdownBox` / `Loading`) takes a trailing
`configure: Action<IScreen>`. It fires **once, right after the builtin Bind**, with the
live modal `Screen` — so you reach any control via `screen.Get<T>(id)` and customize
without writing a `ModalRequest<T>` subclass. Because it runs after Bind, it overrides
builtin wiring (labels, etc.) rather than being overwritten.

```csharp
// Disable OK until the field is non-empty. Disabling the OK Btn gates BOTH click and Enter
// (InputBox's OnSubmit checks ok.Interactable), and greys the button (runtime Btn.Interactable
// drives the Selectable, not just the CanvasGroup).
string name = await InputBox.Open(UI.Tr("Your name?"), configure: screen => {
    var ok    = screen.Get<Btn>("ok");
    var field = screen.Get<InputField>("field");
    ok.Interactable = false;
    field.OnValueChanged
         .Subscribe(v => ok.Interactable = !string.IsNullOrWhiteSpace(v))
         .AddTo(screen);
});
```

The hook is declared once on the base `ModalRequest<TResult>` as a public
`Action<IScreen> Configure` field (the builtin helpers just thread their `configure`
param into it), so **custom `ModalRequest<T>` subclasses inherit it for free** — set
`new MyRequest { Configure = s => … }`. Subscriptions made in the hook should still
`.AddTo(screen)`. A throwing `configure` cancels that modal's await (logged for Loading).

**Read what a dialog holds before it closes, not after the `await`.** By the time the `await`
returns the dialog has left the stack and its Screen is closing: a skin without an exit
animation has already disposed its controls (`screen.Get(...)` throws `KeyNotFoundException`),
one that fades still has them while it fades — so code that reads them after the `await` works
or not depending on the skin. Read extra inputs from inside the hook, or return them from a
custom `ModalRequest<T>`:

```csharp
var dontAskAgain = false;
var answer = await MessageBox.Open(text, MsgBtn.Yes | MsgBtn.No, configure: s =>
    s.Get<Toggle>("dontAsk").OnValueChanged.Subscribe(v => dontAskAgain = v).AddTo(s));
// dontAskAgain holds the toggle's last value; the dialog's controls may be gone here.
```

> **`Interactable` at runtime (Btn / Tab / Toggle)**: setting it from code (here or anywhere)
> now drives the underlying uGUI Selectable — greying it + emitting `InteractState.Disabled` —
> and blocks raycasts via the CanvasGroup. Same end state as the XML `interactable="false"`
> attr. (Other controls' runtime `Interactable` is CanvasGroup-only — blocks input, no grey.)

### Cancelling

```csharp
UI.Modal.CloseAll();   // every pending await throws OperationCanceledException
```

`UI.UnloadAll()` and `UI.ResetForTests()` also cancel all pending modals AND close all
active Loading overlays.

`CloseAll` takes everything down first — the stack emptied, the queues cleared, the Screens
closed, the focus given back — and the awaits throw after that. A dialog the cancelled code
opens (an error box in a `catch`) is a new one: it stays up, and its own await is not
cancelled. A teardown goes one step further: those awaits throw only once `UnloadAll` /
`ResetForTests` has finished, so the code they resume finds the UI torn down rather than half
of it (`UnloadAll` keeps the `SourceResolver`, so a dialog opened there loads again).

### Custom modal types

Subclass `ModalRequest<TResult>` and pass it to `UI.Modal.OpenAsync(...)`. `Bind(screen,
close)` wires events; calling `close(result)` resolves the awaiter. Optionally override
`TryEscape(out TResult)` to map ESC to a result (return `false` to suppress ESC
dismissal — the default).

```csharp
public sealed class NamePickerRequest : ModalRequest<string> {
    public override string XmlSrc => "MyUI/Modals/NamePicker.ui";
    public override void Bind(IScreen screen, Action<string> close) {
        screen.Get<Btn>("ok").OnClick.Subscribe(_ =>
            close(screen.Get<InputField>("input").TextValue)).AddTo(screen);
        screen.Get<Btn>("cancel").OnClick.Subscribe(_ => close(null)).AddTo(screen);
    }
    public override bool TryEscape(out string r) { r = null; return true; }  // ESC → null
}

var name = await UI.Modal.OpenAsync(new NamePickerRequest());
```

> `InputField.TextValue` is the read/write current-text property (the same one bound by
> the XML `text=` attribute). For the common "prompt the user for a string" case, prefer
> the builtin `InputBox.Open(...)` over hand-rolling a `ModalRequest<string>`.

Custom modal `XmlSrc` keys go through the caller's `UI.SourceResolver` like any other
Screen (the `PromptUGUI/` prefix is reserved — those keys load synchronously from the
package's bundled Resources via `Resources.Load`, no resolver involved). **The same
"Setup prerequisites" rules from "Overriding the builtin MessageBox layout" below apply
verbatim**: a matching resolver must be registered (Addressables needs the address
pre-registered, not just the file on disk), and your XML's `<Screen name="...">` must
equal `XmlSrc` byte-for-byte — otherwise you get the same `InvalidKeyException` /
`Modal screen '...' not loaded` errors listed in the override section's mistakes table.

### Overriding the builtin MessageBox layout

Set `MessageBox.XmlSrc` once at boot to point at your own XML file. **Caveat**: Unity
strips only the final `.xml` from multi-dot filenames, so for `MyMessageBox.ui.xml` the
lookup key is `MyMessageBox.ui` (keep the `.ui` suffix). Default:
`"PromptUGUI/Modals/MessageBox.ui"`.

```csharp
MessageBox.XmlSrc = "MyUI/Modals/PixelMessageBox.ui";   // your SourceResolver resolves this
```

There is no per-call `template:` override; `MessageBox.XmlSrc` is the global swap point.

**The builtin modals fade.** Every shipped modal XML (`MessageBox` / `InputBox` / `MarkdownBox` / `CenteredSlideBox` / `Loading`) wraps its content in `<Animation anchor="stretch" on="open" reverse-on="close" fade="0:1" duration="0.15s">`: the dialog fades in, and on dismiss it fades back out as a non-interactive ghost while the result is delivered at the click: the `await` returns with the dialog already off the stack (`UI.Modal.IsAnyOpen` is false), and the next `Queued` modal is promoted right after the code it resumes. A replacement XML gets no fade unless it declares one — copy the wrapper, or write any other exit (see the XML skill's *Exit animations*).

#### Setup prerequisites (read BEFORE swapping `XmlSrc`)

Two non-obvious requirements have to be satisfied or `MessageBox.Open` will throw at
runtime. Walking through both BEFORE you change `MessageBox.XmlSrc` saves a round of
"file exists on disk, why doesn't it load":

1. **A `SourceResolver` matching the key prefix must be registered.** `MessageBox.XmlSrc`
   values starting with `PromptUGUI/` load synchronously from the package's bundled
   Resources (no resolver involved — the `Resources/PromptUGUI/...` tree shipped with the
   package). **Every other key** flows through `UI.SourceResolver`:
    - Resources resolver: `UI.UseResourcesResolver(rootPath)` — `XmlSrc` is the path under
      `Resources/{rootPath}/...`, **keeping the `.ui`** and dropping only `.xml`.
    - Addressables resolver: `UI.UseAddressableResolver()` — `XmlSrc` is an Addressables
      **Address**, not a filesystem path. **The asset MUST be added to an Addressables
      group with its Address set to exactly your `XmlSrc` string.** "The .ui.xml file
      exists in `Assets/`" is not enough; resolvers do NOT do filesystem fallback.
      Missing registration → `InvalidKeyException: No Location found for Key=<XmlSrc>`
      from `AddressableResolverHelper`.
    - Custom resolver: whatever `(string src) → Awaitable<string>` you assigned to
      `UI.SourceResolver`.

2. **Your XML's `<Screen name="...">` must equal `MessageBox.XmlSrc` byte-for-byte.**
   `UI.LoadDocument` keys the internal `_docs` table by the XML's `<Screen name>`, NOT
   by the load key — so the resolver successfully fetching the XML is only step one.
   `OpenModalScreen(XmlSrc)` then looks up `_docs[XmlSrc]`; if `<Screen name>` was
   anything else, you get `InvalidOperationException: Modal screen '<XmlSrc>' not
loaded; call LoadDocument first`. **You do NOT need to call `LoadDocument` manually**
   — `ModalDocCache.EnsureLoaded` runs it on first `Open`. The error wording is
   misleading; the real fix is to align the two strings.

#### Worked example

`MessageBox.XmlSrc = "Modals/MessageBox.ui"` with an Addressables resolver:

```csharp
// boot
UI.UseAddressableResolver();
MessageBox.XmlSrc = "Modals/MessageBox.ui";
```

```xml
<!-- Assets/UI/Modals/MessageBox.ui.xml
     Addressables Groups → Address: "Modals/MessageBox.ui"   ← prerequisite #1 -->
<?xml version="1.0" encoding="utf-8"?>
<PromptUGUI version="1">
  <Screen name="Modals/MessageBox.ui" reference="1920x1080">
                  <!-- ↑ must match MessageBox.XmlSrc byte-for-byte — prerequisite #2 -->
    <Image id="backdrop" anchor="stretch" color="#000000FE"/>
    <Frame id="dialog" anchor="center" size="640x300">
      ... (id table below) ...
    </Frame>
  </Screen>
</PromptUGUI>
```

Common copy-paste mistake — taking the package default XML and changing only `XmlSrc`:

```csharp
MessageBox.XmlSrc = "Modals/MessageBox.ui";
```

```xml
<Screen name="PromptUGUI/Modals/MessageBox.ui">   <!-- ❌ still the default — doesn't match XmlSrc -->
```

→ Addressables resolves fine, `LoadDocument` registers `_docs["PromptUGUI/Modals/MessageBox.ui"]`,
then `OpenModalScreen("Modals/MessageBox.ui")` looks up `_docs["Modals/MessageBox.ui"]` →
miss → `"Modal screen 'Modals/MessageBox.ui' not loaded; call LoadDocument first"`.

#### Custom `MessageBox.ui.xml` contract

Inside the `<Screen>`, your override XML must declare these `id`s:

| Id       | Required | Bind behavior                                                                                                                                                                                                                                   |
| -------- | -------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `text`   | yes      | `<Text>`. Receives the `text` argument verbatim (no auto-translation — pass `UI.Tr(...)` yourself if needed). Always shown.                                                                                                                     |
| `title`  | yes      | `<Text>`. Receives the `title` argument. **`GameObject.SetActive(false)`** when the argument is null/empty — don't depend on it always being visible. Reserve layout space if you want a fixed dialog height regardless of title.               |
| `ok`     | yes      | `<Btn>`. `SetActive(false)` unless `MsgBtn.OK` is in the requested `buttons` mask. Default label = XML text content (e.g. `<Btn id="ok">OK</Btn>`).                                                                                             |
| `cancel` | yes      | `<Btn>`. Same rule for `MsgBtn.Cancel`.                                                                                                                                                                                                         |
| `yes`    | yes      | `<Btn>`. Same rule for `MsgBtn.Yes`.                                                                                                                                                                                                            |
| `no`     | yes      | `<Btn>`. Same rule for `MsgBtn.No`.                                                                                                                                                                                                             |
| `close`  | yes      | `<Btn>`. Same rule for `MsgBtn.Close`.                                                                                                                                                                                                          |
| `icon`   | no       | `<Icon>`. `Bind` swallows `KeyNotFoundException`, so omitting the id is fine. If you include it, PromptUGUI's parser still requires a `name=` attribute (use any placeholder — Bind overwrites `.Name` when set, `SetActive(false)` otherwise). |
| backdrop | no       | Any full-screen Graphic if you want a dim / click-blocker. No required id. **Library does NOT auto-create one.**                                                                                                                                |

**Default button labels & i18n**: the builtin XML uses English text content (`<Btn
id="ok">OK</Btn>` etc.). Those literals become msgids during XML extraction, so they go
into your project's `.po` files alongside all other XML strings — translate them via
your normal i18n workflow. The package does NOT ship its own `.po`; the default labels
are visible English until your project supplies translations.

**Custom button labels** (the `IEnumerable<(label, key)>` overload): each `label` string
is assigned to the button via `btn.Text = label` at Bind time, replacing the XML text.
These are NOT auto-translated — wrap with `UI.Tr(...)` at the call site:
`new[] { (UI.Tr("Retry"), MsgBtn.OK) }`.

#### Common mistakes (modal override)

Same table applies to `Loading.XmlSrc` and any `ModalRequest<T>.XmlSrc` — they all share
the resolver path + `<Screen name>` contract.

| Symptom (exact runtime error)                                                                                                    | Cause                                                                                                                            | Fix                                                                                                                                                                                                       |
| -------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `InvalidKeyException: No Location found for Key=<XmlSrc>` (stack: `AddressableResolverHelper.LoadFromAddressablesInternalAsync`) | Addressables resolver is active and `<XmlSrc>` isn't registered as an Address (or the Address differs by even one character).    | Window → Asset Management → Addressables → Groups; drag your `.ui.xml` in; set its Address to exactly `<XmlSrc>`. Or boot a Resources/custom resolver instead. "File exists in `Assets/`" doesn't matter. |
| `InvalidOperationException: Modal screen '<XmlSrc>' not loaded; call LoadDocument first` (stack: `UI.OpenModalScreen`)           | XML's `<Screen name="...">` ≠ `<XmlSrc>`. `_docs` got registered under the wrong key.                                            | Edit your XML: `<Screen name="<XmlSrc>" ...>` — byte-equal. **Do NOT** call `LoadDocument` manually; the error wording is misleading.                                                                     |
| Dialog opens but clicks on empty space still hit the UI below it                                                                 | No node in your override XML declares `raycastTarget="true"`; drawing is not hit-testing, so raycasts pass through.                       | Add `<Image id="backdrop" anchor="stretch" color="#000000FE" raycastTarget="true"/>` as a sibling of your dialog Frame inside the `<Screen>`, and `raycastTarget="true"` on the dialog panel.                                                                                  |
| `Screen 'X' already loaded` on second `Open`                                                                                     | You ALSO called `UI.LoadDocumentAsync("X")` manually (or two modal `XmlSrc`s point at XML files whose `<Screen name>` collides). | Pick one path — either let `ModalDocCache` auto-load (recommended), or load yourself and don't touch `XmlSrc`. Distinct modals need distinct `<Screen name>`s.                                            |

### Loading overlay

A non-interactive overlay that blocks the screen while async work runs, then your code
closes it. **Not a modal/dialog** — separate subsystem that sits _below_ the dialog
stack, so a MessageBox opened during a Loading appears on top.

```csharp
var loading = Loading.Open(UI.Tr("Loading..."));
try { await DoWorkAsync(); }
finally { loading.Close(); }   // idempotent; loading.IsClosed == true afterwards
```

- `Loading.Open(text)` returns a `LoadingHandle` synchronously; close from code via
  `.Close()` (idempotent). Query `.IsClosed` if you need a status check.
- **No ESC dismissal** — `LoadingOverlay` does not attach a `ModalEscapeListener`. Cancel
  by closing the handle.
- Coexists with dialogs — a MessageBox opened while a Loading is showing stacks above
  it; opening one no longer deadlocks against the other.
- **Concurrent `Loading.Open()` calls each get their own overlay Screen instance**, all
  sharing the same `Loading.SortingOrder` band. Each call returns an independent
  `LoadingHandle`; close them independently. There's no built-in ref-counting — if you
  want "show once, close after N tasks", track that with your own counter.
- `Loading.SortingOrder` (default 500) is the overlay band; keep it below
  `UI.Modal.SortingOrderBase` (default 1000) so dialogs render above overlays.
- `text` is optional (`null`/`""` → spinner only — the `<Text id="text">` node is
  `SetActive(false)`'d). Custom XML: only `<Text id="text">` is recognised by Bind, and
  it is optional (KeyNotFoundException tolerated).

#### Overriding the builtin Loading layout

```csharp
Loading.XmlSrc = "MyUI/Modals/PixelLoading.ui";   // resolved by UI.SourceResolver
```

Same key / resolver / `.ui` suffix rules as `MessageBox.XmlSrc`. Default:
`"PromptUGUI/Modals/Loading.ui"`. Custom XML need only include `<Text id="text">`
(optional) — everything else (spinner animation, backdrop) is up to you.

**Same setup prerequisites apply** — see "Setup prerequisites" and "Common mistakes
(modal override)" under "Overriding the builtin MessageBox layout" above. The resolver
registration and `<Screen name>` ↔ `XmlSrc` byte-equal rules are identical; the
`InvalidKeyException` / "Modal screen 'X' not loaded" errors will surface here too if
either is wrong.

### Modal Canvas + `UI.CanvasConfigurator`

Modal and Loading Screens go through the same `UI.CanvasConfigurator` callback as
regular Screens:

```csharp
UI.CanvasConfigurator = (canvas, screenName) => {
    if (screenName == MessageBox.XmlSrc) {            // "PromptUGUI/Modals/MessageBox.ui"
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = uiCamera;
    }
};
```

Two caveats specific to modals/overlays:

1. **`screenName` is the XML `<Screen name="...">` value**, not the internal modal
   instance key (`"{name}#m{N}"`). Branch on the XML name — stable across `Open` calls
   and across multiple concurrent instances of the same dialog.
2. **The modal subsystem overrides `canvas.sortingOrder` AFTER your configurator runs**
   — dialogs to `UI.Modal.SortingOrderBase + routed Modals + depth`, Loading to
   `Loading.SortingOrder` (the Router does the same for routed Pages and Modals — see
   **Router navigation → Layering**). Don't try to pin `sortingOrder` from the configurator
   for modal/loading XML keys; tune `UI.Modal.SortingOrderBase` / `Loading.SortingOrder`
   instead. `renderMode` / `worldCamera` / `planeDistance` / `pixelPerfect` etc. are still
   honored.

## Toast (transient tips)

`UI.Toast.Show(...)` shows a short, borderless, **non-interactive** text tip that fades out on
its own and **stacks** when called repeatedly. It is **not** a modal — it sits above everything
(`SortingOrder` 2000), never blocks input, and there is no result to await.

```csharp
UI.Toast.Show("Saved");                                  // bottom-center, stacked, auto duration
UI.Toast.Show("Level up!", ToastPosition.Top);
UI.Toast.Show("Crit!", new Vector2(0, 200));             // reference-resolution coords (center origin, +y up)
UI.Toast.Show("+10", someControl);                       // at a control (IControl reference)
UI.Toast.Show("+10 coins <sprite name=\"coin\">", "Hud/rewardBtn");  // at a control by path
UI.Toast.Show("Combo!", mode: ToastStackMode.Sequential);  // wait for prior toasts to clear first
UI.Toast.Show("Held 3s", ToastPosition.Center, holdSeconds: 3f);
UI.Toast.Show("Save failed", color: "red");              // recolor the whole tip (pass named)
```

**Positioning** — `ToastPosition`: presets `Top` / `Bottom` / `Center`; `At(Vector2)` exact coords;
`At(IControl)` / `At(string path)` at a control. The path form is `"<screenName>/<idPath>"` —
resolved at show time by longest-prefix screen-name match against open screens, then id-path
drill-down (same scheme as `screen.Get("a/b")`). A failed path (screen closed, id missing, control
destroyed) falls back to `DefaultPosition` with a `Debug.LogWarning` — it never throws.

**Stacking** — `ToastStackMode`: `Stacked` (default; new tip pops in at the anchor, older ones slide
away; same position = one stack, capped at `MaxVisible`) or `Sequential` (queues until all visible
tips clear). Toasts at different positions form independent stacks.

**Duration** — `holdSeconds` defaults to `Mathf.Clamp(HoldBase + textLength*HoldPerChar, HoldMin, HoldMax)`;
pass a positive `holdSeconds` to override. Fade uses unscaled time (works while the game is paused).

**Skinning** — `UI.Toast.XmlSrc` (default `"PromptUGUI/Toast.ui"`) points at a `.ui.xml` whose
`<Screen name>` must byte-equal `XmlSrc`. The manager writes the text into `id="text"` and
repositions/sizes `id="content"` (falling back to `id="text"` when there is no wrapper). The default
template is a bare `<Text id="text">`. To add a rounded pill background, wrap it:

```xml
<Screen name="MyUI/Toast.ui" reference="1920x1080" reference.portrait="1080x1920">
  <Image id="content" sprite="MyUI/pill.png#pill_9slice" type="sliced">
    <Text id="text" anchor="stretch" align="center" fontSize="40" color="white"/>
  </Image>
</Screen>
```

Then `UI.Toast.XmlSrc = "MyUI/Toast.ui";`. Inline `<sprite>`, i18n and autosize all work because the
tip is a normal `<Text>`.

**Tunable knobs** (static, on `UI.Toast`): `XmlSrc`, `SortingOrder`, `DefaultPosition`,
`DefaultStackMode`, `MaxVisible`, `FadeInSeconds`, `FadeOutSeconds`, `Spacing`, `EdgeInset`,
`Padding`, `HoldBase`, `HoldPerChar`, `HoldMin`, `HoldMax`.

**Color** — the optional trailing `color` param recolors the whole tip. It takes the same color-token
string as the XML `color=` attribute (named `"red"`, hex `"#ff0000"`, theme tokens, with `/alpha`
suffix); `null` (default) keeps the template's color. Because the second positional arg is a
`ToastPosition` / control path / control, **pass it named** (`color: "red"`). It is sugar applied to
`id="text"` *before* `configure`, so a `configure` hook can still override it; for per-word coloring,
use TMP rich text in the message (`"<color=red>…</color>"`) instead — the two compose.

The optional trailing `configure: Action<IScreen>` runs after the text is bound, giving access to the
live toast `IScreen` (recolor, add nodes) — same shape as the modal `configure` hook.

## Router navigation

`UI.Router` is an **optional, declarative navigation layer** on top of the raw `UI.Open` / `UI.Close` API. You register every navigable destination **once at boot** with a stable opaque `name`; the router then reconciles the screen chain on each navigation call.

### Mental model

Every destination carries a canonical `parent` (declared at registration, never encoded in the URL). `Open("details")` walks the parent chain from the root to `"details"` and **reconciles** the live chain: it closes the non-shared tail (in reverse order) and opens the missing tail (bottom-up). Navigating via a button and navigating via a deep-link both call `Open` — identical chain → identical result. Ad-hoc modals (`MessageBox`, `InputBox`, `Loading`, `Toast`) that happen to be open at navigation time are closed first (equivalent to the user dismissing them before navigating), so a deep-link cannot bypass them unpredictably. A dialog the cancelled code opens in response is a new one: it stays, above the routed Modal the navigation brings.

`Navigate(url)` parses `<scheme>://<name>?<query>` (or just `<name>?<query>` when no scheme enforcement is needed) and calls `Open`. All of:

```csharp
await UI.Router.Open("details");
await UI.Router.Navigate("myapp://details?id=42");
```

produce the same result when `"details"` is registered with the same parent chain.

### Registration (call once at boot)

```csharp
using PromptUGUI.Application;

// Full-screen page
UI.Router.Map("home", src: "screens/Home");

// Full-screen page with a parent (shown after home in the chain)
UI.Router.Map("details", src: "screens/Details", parent: "home",
    onEnter: (screen, q) => screen.Get<Text>("title").TextValue = q.Get("name", "—"));

// Overlay/panel rendered above its parent chain (modal-style Canvas)
UI.Router.Map("settings", src: "screens/Settings",
    present: RoutePresent.Modal, parent: "home");

// Tab inside a TabBar on the host Page/Modal (host is the nearest Page/Modal ancestor)
UI.Router.MapTab("deals", parent: "home", tabId: "bar/deals");

// Prompt: an async flow (InputBox / MessageBox / custom); no src, no screen
UI.Router.MapPrompt("rename", parent: "home", run: async (q, ct) =>
{
    var name = await InputBox.Open("New name", initial: PlayerName, ct: ct);
    if (name != null) await Api.Rename(name);
});

// Optional scheme enforcement (null = accept any / no scheme)
UI.Router.Scheme = "myapp";

// Utilities
UI.Router.IsMapped("home");   // bool
UI.Router.Clear();            // remove all registrations (does not close active chain)
```

**`Map` parameters** (full signature):
```
UI.Router.Map(name, src, screen = null, present = RoutePresent.Page, parent = null, onEnter = null, confirmLeave = null)
```
- `name` — stable opaque destination id used in URLs and `Open()` calls.
- `src` — `.ui.xml` src key (resolved on first navigation to that route, not at registration).
- `screen` — name of the `<Screen>` to open inside the document. When null, the document must have exactly one `<Screen>`; if it has multiple, specify this explicitly.
- `present` — `RoutePresent.Page` (default) or `RoutePresent.Modal` (overlay panel with sorting-order bump and ESC→Back).
- `parent` — parent route name (`null` = root). Declared at registration; not encoded in URLs.
- `onEnter` — `Action<IScreen, RouteQuery>` called each time this node is entered or re-entered.
- `confirmLeave` — `RouteLeaveConfirm` = `Awaitable<bool> (IScreen screen, string to, CancellationToken ct)`, asked before any navigation takes this page off the chain; answer `false` to stay. See **Leave confirmation** below.

**`MapTab` parameters**:
```
UI.Router.MapTab(name, parent, tabId, onEnter = null)
```
- `parent` — required; must resolve to a Page/Modal ancestor in the chain.
- `tabId` — screen-relative control id-path (e.g. `"topbar/deals"`) of the `<Tab>` to select. A Tab node can itself be the `parent` of deeper routes. It must be a Tab the bar shows: entering the route does `tab.IsOn = true`, and a `hidden="true"` Tab is refused with a warning while a visible one is on (see TabBar → *The Tab you select has to be an active one*) — a page's sub-views are not Tab routes.
- `onEnter` — `Action<IScreen, RouteQuery>` called with the host Page/Modal screen.

**`MapPrompt` parameters**:
```
UI.Router.MapPrompt(name, parent, run)
```
- `run` — `RoutePromptRun` = `Awaitable Run(RouteQuery query, CancellationToken ct)`. The node stays active while `run` runs; it auto-pops from the chain when `run` returns. Navigating away cancels `ct` — pass it to `InputBox.Open(..., ct: ct)` so the dialog cancels cleanly.
- A Prompt cannot be the `parent` of another route.

### Navigation API

All navigation methods return `Awaitable` that completes when the reconcile is done:

```csharp
await UI.Router.Open("details");                              // by name
await UI.Router.Open("details", new RouteQuery(dict));        // name + pre-built query
await UI.Router.Navigate("myapp://details?id=42&tab=info");   // URL form

await UI.Router.Back();    // navigate to Current's parent; no-op at root
await UI.Router.Reset();   // close the entire chain (does not clear registrations)

await UI.Router.Open("login", confirmLeave: false);           // asks no page (see Leave confirmation); also on Navigate / Back
```

**Each call is one request, settled with its own result.** `Open` / `Navigate` / `Back` complete normally when the request arrived, when a page's leave confirmation answered "stay" (**declined**), when it came while a page was being asked (**dropped**), or when it was **superseded** — a later request replaced it before it ran (latest wins), or `Reset` cut it. They throw only that request's own error: `RouteException`, a failed load, a `confirmLeave` that threw (a guard's `NavigationRejectedException` is thrown at the call, as before). A request replaced by one that fails does not get that error; one that failed throws even if a later request then succeeds. To learn how a request ended, use the `Try` forms:

```csharp
RouteOutcome outcome = await UI.Router.TryOpen("details", query);   // Arrived / Declined / Dropped / Superseded
if (await UI.Router.TryNavigate(url) == RouteOutcome.Arrived) MarkNotificationRead();
```

`TryOpen` / `TryNavigate` take the same `confirmLeave` argument and throw what `Open` / `Navigate` throw.

**Exit animations.** A deactivated page plays whatever its XML bound to `close` (`<Animation on="open" reverse-on="close">`) and is destroyed when that finishes; `Open` / `Back` return as soon as the chain is reconciled, not when the ghost is gone. By default (`RouteTransition.Overlap`) the incoming page is built immediately, so the two overlap for the length of the exit. Pages are layered by route depth (see **Layering** below) and an exiting page steps one below its slot, which gives push and pop the expected stacking: a child slides in over its parent, a child leaving with `Back` slides out over it, and a sibling coming in draws above the one going out. `UI.Router.Transition = RouteTransition.Sequential` instead waits for the outgoing page to be destroyed before building the next (no two full screens drawn at once; navigation feels a `duration` slower).

**State** (synchronous, no await):

```csharp
string name     = UI.Router.Current;   // top-of-chain name; null when empty
IReadOnlyList<string> chain = UI.Router.Chain;   // root→top, e.g. ["home","details"]
UI.Router.Changed += () => Debug.Log(UI.Router.Current);  // event Action; fires after every reconcile
```

### Navigation guards

Register a predicate that vetoes navigation before it runs. Any guard returning `false` makes the next `Open` / `Navigate` / `Back` throw `NavigationRejectedException` **synchronously** — the chain is unchanged and `Changed` does not fire.

```csharp
// Lock navigation while a match is being set up.
Func<string, bool> guard = name => !MatchLoading;   // false → rejected
UI.Router.AddGuard(guard);
// ...later
UI.Router.RemoveGuard(guard);   // removed by reference — keep the delegate instance
```

- The guard receives the **target route name**. Keep guards pure (no navigation side effects).
- `AddGuard(null)` throws `ArgumentNullException`. Guards are cleared on `UI.ResetForTests()` and when a Play session starts (see *Teardown & reconnect* below) — add yours at boot. `UI.Router.Clear()` does not remove guards.
- The tutorial system (below) uses a guard internally to lock navigation for the duration of a `Run`.
- **To keep a page with unsaved changes from being left, use its leave confirmation (next section), not a guard.** A guard is global, synchronous, sees only the target name — it cannot tell whether a navigation takes the page off — and throws. Order: guards (inside the call) → the route is resolved → leave confirmations → the chain changes.

### Leave confirmation

A Page or Modal route mapped with `confirmLeave` is asked before any navigation takes it off the chain. Answer `true` to leave, `false` to stay; "stay" ends that navigation **silently** — nothing moves and the caller does not throw (`TryOpen` reports `Declined`).

```csharp
UI.Router.Map("editor", src: "screens/Editor", parent: "home",
    onEnter: (screen, q) => Editor.Bind(screen, q),
    confirmLeave: async (screen, to, ct) =>
    {
        if (!Editor.IsDirty(screen)) return true;   // nothing to lose: answers at once, navigation stays synchronous
        var answer = await MessageBox.Open("Discard unsaved changes?", MsgBtn.Yes | MsgBtn.No, ct: ct);
        return answer == MsgBtn.Yes;                  // Escape answers No → stay
    });

// Discard (or save) when the page really closes — not in the callback. Subscribe once per page instance:
// onEnter runs again on every re-entry.
editorScreen.OnClosing.Subscribe(_ => Editor.DiscardDraft()).AddTo(editorScreen);
```

**What asks** — any navigation whose reconcile takes the page off the chain:

- `Back()`, including Escape / gamepad Start on a routed Modal on top (it becomes `Back()`) and your own back key calling `Back()`;
- `Open` / `Navigate` to a sibling, another branch or an ancestor of the page;
- the same from a child page above it — the page goes too, so it is asked even though it is covered.

Several registered pages in the way are asked **top-down** (the one the player sees first); the first "stay" ends it and the pages below are not asked.

**What does not ask**: opening the page's own children or switching between them; navigating to the same chain with a new query (`onEnter` runs again with it — a deep link to `editor?id=7` while editing item 5 rebinds the page **without asking**; check in `onEnter` if that matters); `Back()` from a child into the page; `UI.Router.Reset()` (unsaved content is simply gone); `UI.UnloadAll()` and other teardown; hot reload; a Prompt popping itself; navigations made with `confirmLeave: false`; `t.Navigate` in a tutorial.

**Stay**: the chain, the screens, open dialogs and running Prompts are exactly as they were; `Changed` does not fire. **Leave**: the navigation goes on with its original query. The target's documents are loaded *before* any page is taken down, so a target that fails to load leaves the player where they were, work and all (the request throws the load error).

**While a page is being asked**, every other navigation that would ask is **dropped**: it completes at once (`TryOpen` → `Dropped`) and nothing queues behind the question. That covers a gamepad B the dialog does not take (dialogs answer Escape / Start only), a pushed deep link, a second Back. `confirmLeave: false` navigations — signed out, a match ended — **void** the question instead: its `ct` is cancelled, the request waiting on it ends `Superseded`, and the forced navigation goes ahead (latest wins still applies to it while something loads; to lock navigation after it, add a guard). `Reset` voids the question too; `UI.UnloadAll()` cancels it.

Rules for the callback:

- **Answer, don't act.** A page above may agree and one below refuse: the whole navigation is cancelled, and a draft discarded in the first callback would be gone. Discard / save in `screen.OnClosing`.
- **Use an ad-hoc dialog and pass `ct`** (`MessageBox.Open(..., ct: ct)`, default `ModalMode.Popup` — `Queued` would wait behind an open dialog). A voided question then closes its dialog. Don't use a routed Prompt for it and don't navigate from the callback — such navigations are dropped.
- **Always finish.** While it waits, ordinary navigations are dropped.
- **Return a fresh `Awaitable` for every question** — an `async` lambda does. Handing back a stored one (an `AwaitableCompletionSource`'s `.Awaitable` kept in a field) fails the second time it is asked: `Awaitable` is pooled and can be awaited once.
- A callback that throws (or returns `null`) is logged; the navigation does not happen and the request throws that error. An `OperationCanceledException` the router did not cause — the dialog closed from elsewhere, e.g. `UI.Modal.CloseAll()` — counts as "stay".
- Only `Map` routes take `confirmLeave`; Tab and Prompt routes have none (a tab tapped on its `<TabBar>` does not go through the Router at all).

### Four presentations

| Kind | Registration | What opens | Deactivated by |
|---|---|---|---|
| **Page** | `Map(present: RoutePresent.Page)` | `UI.Open(screenName)` — full-screen Canvas, `sortingOrder` from its depth (see **Layering**) | `UI.Close(screenName)` |
| **Modal** | `Map(present: RoutePresent.Modal)` | Same as Page, but in the modal band + `ModalEscapeListener` (ESC→`Back()` when it is on top, see Modal **Behavior**) | `UI.Close(screenName)` |
| **Tab** | `MapTab(tabId: ...)` | Selects the `<Tab>` (`tab.IsOn = true`) in the host Page/Modal | Tab is deselected (the host Page/Modal is closed if it leaves the chain) |
| **Prompt** | `MapPrompt(run: ...)` | Runs `run` async; no screen of its own | `run` returns normally (self-pop) or `ct` is cancelled (navigated away) |

### Layering (`sortingOrder`)

Every routed canvas gets a deterministic `sortingOrder`. Two Overlay canvases left on the same value draw — and take clicks — in an order Unity does not define, and it can flip whenever another root canvas (a Toast, a Loading) is created or destroyed: a child page can end up under its parent with nothing in the logs.

| Layer | `sortingOrder` |
|---|---|
| Non-routed screens (bare `UI.Open`) | whatever `UI.CanvasConfigurator` sets (default `0`) |
| Routed **Page** | `UI.Router.PageSortingOrderBase + depth × UI.Router.PageSortingOrderStep` — defaults `0` / `10` → `0, 10, 20 …` |
| Popup panel (`<Popover>`, an expanded `<TabMenu>`, `<Suggestions>`) | `max(its screen's order, the top routed Page's) + 2 + 2 × chain depth`; a `dismiss="block"` catcher one below |
| `Loading` overlay | `Loading.SortingOrder` (`500`) |
| Routed **Modal** | `UI.Modal.SortingOrderBase + routed Modals ahead of it` (`1000, 1001 …`) |
| Ad-hoc dialogs (`MessageBox`, `InputBox`, `UI.Modal.OpenAsync`) | `UI.Modal.SortingOrderBase + routed Modals in the chain + its index in the stack` — always above every routed Modal; re-sorted when a dialog below leaves or a routed Modal joins or leaves the chain (one moved up closes the popup open in it) |
| Toast / Tutorial | `UI.Toast.SortingOrder` (`2000`) / `UI.Tutorial.SortingOrder` (`3000`) |

- **depth** = the routed Pages ahead of this one in the chain. Tab and Prompt nodes own no canvas and add nothing (`home → shop → shop/deals (tab) → item` puts `item` at depth 2). Siblings share a depth, so switching between them never climbs, and since the depth comes from the registered parent chain, `Back` / re-navigating never moves a page that stays up.
- The router writes the value right after the screen opens and **before `onEnter`**, overriding whatever `UI.CanvasConfigurator` set on that canvas — the same contract as the modal / Loading / Toast / Tutorial layers. `onEnter` sees the final value and may still adjust a single page; a hot reload (`UI.ReloadAsync`) rebuilds the canvas and the router puts its own value back (and a routed Modal's Escape → `Back()`).
- `PageSortingOrderStep` must be at least `4` — the setter throws `ArgumentOutOfRangeException` below that. Each depth owns its slot, the value below it (a page playing its exit) and two above it (an open popup's click catcher and panel, e.g. an expanded `<TabMenu>`); none of them may reach the next depth.
- A page whose slot reaches `Loading.SortingOrder` logs a warning — a Loading overlay would no longer cover it. Keep `PageSortingOrderBase + deepestDepth × PageSortingOrderStep` below it.
- **A popup opens above the top routed Page**, not just above its own screen. A child page that does not fill the screen (a transparent full-screen page over its parent's top bar, a side panel) leaves the parent's controls in reach; a popup opened from one of them sorts above the child page, so it is seen. Whether a later layer covers it still goes by its own screen: opening or switching a page, a dialog or Loading closes it as before. Screens opened with a bare `UI.Open` do not raise this floor — order those around the page band yourself.
- **A non-routed screen at the default `0` ties with the root Page.** If it overlaps routed pages, give it an explicit value in the configurator: below `PageSortingOrderBase` to sit under every page, between the deepest page and `Loading.SortingOrder` to sit above them all.
- `sortingOrder` only orders canvases of the same kind. Every Overlay canvas draws after every camera, so a `canvas="camera"` child page can never draw above an Overlay parent, whatever its value. That is exactly the glass recipe — UI meant to show *behind* a glass HUD lives on a Camera-mode screen — so the router does not warn about it.
- Glass never shows the Overlay UI beneath it. If an Overlay control shows inside a glass pane, it is drawn *on top of* the pane: a layering problem, not a glass property (XML skill, `reference/glass.md`).

### RouteQuery

Query params come from a URL's `?k=v&...` or from the `RouteQuery` you pass to `Open(name, query)`.

```csharp
RouteQuery q;                             // received in onEnter or run

q.Has("id")                              // bool
q.Get("id")                              // string or null
q.Get("id", fallback: "default")         // string (with default)
q.GetInt("page", fallback: 0)            // int (TryParse, fallback on failure)
q["id"]                                  // same as Get(key) — string or null
q.Raw                                    // IReadOnlyDictionary<string, string>
```

### Rename pattern — button and deep-link share one Prompt

```csharp
// Registration (boot)
UI.Router.MapPrompt("rename", parent: "home", run: async (q, ct) =>
{
    var name = await InputBox.Open("New name", initial: PlayerName, ct: ct);
    if (name != null) await Api.Rename(name);
});

// Button (in-game)
screen.Get<Btn>("renameBtn").OnClick
      .Subscribe(_ => UI.Router.Open("rename"))
      .AddTo(screen);

// Deep-link (e.g., from a login flow that detected an illegal name)
await UI.Router.Navigate("myapp://rename?reason=illegal");
```

Both paths run the same `run` delegate. The `reason` query param is available inside `run` via `q.Get("reason")` if needed.

### Coexistence rules

- **Open router destinations only via the router** — calling `UI.Open("myScreen")` directly on a router-managed screen bypasses reconciliation and corrupts the chain state.
- **Modal route's close button should call `UI.Router.Back()`**, not `UI.Close(...)`. The ESC listener already does this automatically.
- **A Page cannot sit under a Modal** — `Open` / `Navigate` throw `RouteException`. Pages sort in the page band, below every Modal, so it would be hidden behind its own ancestor; map it with `present: RoutePresent.Modal`. Tabs, Prompts and Modals under a Modal are fine.
- **Ad-hoc overlays** (`MessageBox`, `InputBox`, `Loading`, `Toast`) remain entirely outside the router. They are closed during reconcile if they block navigation — this is by design.
- At teardown (`UI.UnloadAll()` / `UI.ResetForTests()`), all active router screens are closed and any running Prompt `ct` tokens are cancelled, as is the `ct` of a leave confirmation being asked; pending navigations throw `OperationCanceledException`.

### Teardown & reconnect (runtime scene reload)

Router state is **process-global and survives scene reloads**: registrations (`Map`), the active chain, and the loaded-document cache all live in static fields. After a runtime **scene reload / reconnect** that destroys your routed screens' GameObjects, reset that state before navigating again — otherwise the active chain points at screens that no longer exist.

```csharp
// At your reconnect / scene-reload boundary, BEFORE re-registering routes:
UI.UnloadAll();              // closes open screens + clears _docs, the active chain, and the loaded-src cache
UI.Router.Clear();           // remove stale registrations (Map throws on a duplicate name)
RegisterAllRoutes();         // your Map(...) calls again
await UI.Router.Open("home");
```

- **`UI.UnloadAll()` is the full reset** — closes all open screens and clears the document cache, the router's active chain, and its loaded-src cache. This mirrors what the library does automatically when **entering Play mode** (`OnEnteringPlayMode → UnloadAll`); a *runtime* reconnect is a boundary the library can't see, so you mark it yourself.
- **A new Play session starts with an empty route table.** With Domain Reload off, the route table, the guards and the `Changed` subscribers are cleared when Play starts (a `SubsystemRegistration` hook, plus the Enter / Exit Play Mode hooks on Unity 6000.5+), so mapping routes at boot needs no `UI.Router.Clear()` first. A reload / reconnect *inside* one session is still yours to reset, as above.
- **`UI.Router.Clear()` only removes registrations** (`_routes`); it does **not** touch the active chain or loaded-document cache. `UI.Router.Reset()` closes the active chain but keeps registrations and the loaded-src cache. **Neither alone is enough for a reconnect — use `UnloadAll()`.**
- **If you skip the reset**, the next `Open` / `Navigate` throws `RouteException`: *"Routed screen 'X' was destroyed outside the Router (typically a scene reload / reconnect)… Call `UI.UnloadAll()` …"*. The router self-checks its active chain against the open screens at the start of every reconcile and **fails fast with this guidance instead of silently rendering a blank screen**.
- **A navigation still loading across the reset is dropped cleanly.** If `UI.UnloadAll()` / `UI.Router.Reset()` lands while a route's first (asynchronous) load is running, that navigation opens nothing when the load finishes — no page, no layer, no `OnEnter`. A `LoadDocumentAsync` still in flight across `UnloadAll()` registers nothing (it throws `OperationCanceledException`), so the reconnect can load the same document again; a navigation to a route whose src is still loading after a `Reset` waits for that load instead of loading it twice.
- **Raw `LoadDocumentAsync` (no router):** the equivalent reconnect reset is `UI.UnloadDocument(name)` before re-loading. A duplicate `LoadDocumentAsync` of an already-registered screen throws `"Screen 'X' already loaded"` **by design** — the document cache is intentionally not silently overwritten.

### CancellationToken on modal Open helpers

`MessageBox.Open` and `InputBox.Open` accept an optional trailing `ct: CancellationToken`. When navigation cancels a Prompt's `ct`, pass it through to cleanly dismiss the dialog:

```csharp
UI.Router.MapPrompt("confirm-delete", parent: "home", run: async (q, ct) =>
{
    var r = await MessageBox.Open("Delete account?", MsgBtn.Yes | MsgBtn.Cancel, ct: ct);
    if (r == MsgBtn.Yes) await Api.DeleteAccount();
});
```

Navigating away while the dialog is open cancels `ct`, the dialog throws `OperationCanceledException`, and the Prompt exits cleanly.

The token can be cancelled from **any thread** — `CancellationTokenSource.CancelAfter`'s timer, a worker, a network library's linked token. The dialog always closes on the main thread: cancelled there, at once; cancelled elsewhere, on the next frame. The awaiting code resumes on the main thread either way, and the registration a dialog puts on a long-lived token goes when the dialog settles.

## Gamepad / Keyboard Navigation

Enable directional (gamepad / keyboard) navigation once at startup, before any Screen opens:

```csharp
UI.UseGamepadNavigation();   // idempotent; creates EventSystem + InputSystemUIInputModule if missing
// Equivalent long-form (same call):
UI.Navigation.Enable();
```

`UI.Navigation` is a nested static class (like `UI.Modal` / `UI.Toast`). It also exposes `UI.Navigation.IsEnabled` (`bool`, `true` after `Enable()`). With Domain Reload off every Play session starts with navigation disabled — the previous session's controller went with its scene — so the startup call enables it again.

**Hold buttons and Submit**: a Submit on a `<Btn hold>` charges while the key is down. The library reads the key from the Input System UI module's `submit` action or the legacy module's submit button; a game with its own input module sets `UI.Navigation.SubmitHeldProbe = () => myInput.SubmitHeld;` at startup (cleared on entering Play mode), or a Submit on a hold button is ignored (warned once).

**New Input System only** (`com.unity.inputsystem`). Without it `UseGamepadNavigation()` logs one `Debug.LogWarning` and returns — navigation is fully disabled, no exception. If an `EventSystem` already exists in the scene, the method adds `InputSystemUIInputModule` to it; otherwise it creates a new `EventSystem` GameObject with both components.

### Navigation modes (automatic)

| Trigger | Mode |
| --- | --- |
| Gamepad left-stick / d-pad / South (confirm) / East (back); keyboard arrow keys, Tab, Enter | **Directional** — cursor visible, selected control shows hover visual |
| Mouse move / mouse click, or touch | **Pointer** — cursor hidden, no highlight from selection |

Mode is detected per-frame by `NavigationController` (a `MonoBehaviour` on the `EventSystem` GO). No code is required beyond the one-time `Enable()` call.

### `InteractState.Focused`

In Directional mode, the currently-selected control enters `InteractState.Focused`. In v1 this **reuses the control's hover visual** (`hoverColor` / `hoverModulate`) — there is no separate `focusColor` attribute. Subscribe like any state:

```csharp
screen.Get<Btn>("play").OnState
      .Where(s => s == InteractState.Focused)
      .Subscribe(_ => sfx.PlayFocusSfx())
      .AddTo(screen);
```

### `screen.Focus(string idPath)` — programmatic selection

Move the EventSystem selection to a control from C#:

```csharp
screen.Focus("play");             // plain id
screen.Focus("panel/confirmBtn"); // path into a template instance
```

Available on `IScreen`. Throws `KeyNotFoundException` if the id is not in the Screen's static node map (same contract as `Get<T>`). When called before `UI.UseGamepadNavigation()`, `Focus` still sets the EventSystem selection but no cursor overlay is visible. BindItems-generated items are never in the static map — focus their container instead.

On an `<InputField>` it only selects: under the pointer that starts editing, under directional navigation it waits for A / Enter, and on a field that is already selected it does nothing. To put a field into edit mode, call `field.BeginEdit()`.

### Modal focus trap (automatic)

While a modal is open, directional navigation is **contained inside it** — arrow keys and gamepad stick cannot reach controls behind the modal. On close, the previously-selected control is restored. No code or XML markup is required; the modal stack wires this automatically.

### InputField two-level edit model

**InputField uses a two-level model under directional navigation.** When `UI.UseGamepadNavigation()`
is active, navigating (d-pad / arrows) onto a text field **focuses** it without entering edit mode, so
directional input keeps moving between controls. Press **Submit** (gamepad A / keyboard Enter) on the
focused field to **enter edit mode** (caret active); press **Cancel** (gamepad B / keyboard Esc) — or
Enter on a single-line field — to confirm and return to navigation. A **pointer click** still enters
edit immediately (mouse UX unchanged). No markup is required; the behavior is automatic when navigation
is enabled. From code, `field.BeginEdit()` enters edit mode in either mode (`screen.Focus` only focuses).

While editing with a `<Suggestions>` list open, the gamepad drives the list: d-pad / stick up-down move
the highlight, **South** on a highlight chooses it (South with no highlight is the plain submit above),
and **East** closes only the list — the edit is not cancelled and the text is not rolled back; the next
East is the field's own Cancel again.

## Tutorial (onboarding / coach marks)

`UI.Tutorial.Run` plays a step-by-step coach-mark sequence. Each step spotlights a control — a translucent full-screen mask with a hole punched over the target — shows a speech bubble + pointing finger, and blocks all other input (clicks **and** deep-link navigation) until the step is satisfied. Targets use the same `"screenName/idPath"` path as Toast (`UI.TryResolvePath`), so a step can point at any control in any open screen.

### Progress persistence (optional)

Register load/save delegates — where progress lives is the caller's concern (same philosophy as `SourceResolver`). Without them, every `Run` starts from the beginning.

```csharp
UI.Tutorial.UseProgressStore(
    load: id => PlayerPrefs.GetInt("tut_" + id, 0),
    save: (id, n) => PlayerPrefs.SetInt("tut_" + id, n));
```

### Running a sequence

```csharp
await UI.Tutorial.Run("first-purchase", async t =>
{
    await t.Step("main/shopBtn", text: "Tap here to open the shop");
    await t.Step("shop/items/0/buyBtn", text: "Buy this one");
    await t.Step(null, text: "Nice work!", advance: Advance.TapAnywhere);   // caption-only page
    await t.Step("main/bagBtn", text: "Check your bag", mode: TutorialMode.Hint,
                 advance: Advance.When(() => bagOpened));
});
```

- `Run(id, body)` wraps the whole session: it creates the overlay, registers a navigation guard, and on completion **or** exception tears everything down (try/finally). It is globally exclusive — a nested/concurrent `Run` throws `InvalidOperationException`.
- **Resume:** `Run` reads `load(id)` and fast-forwards already-completed steps (they complete instantly, no visuals). Each finished step saves `index+1`; the whole run saves `int.MaxValue` on success. Advancing the *game* state to the resume point is the script's job — use `t.Navigate(...)` between steps to set the stage (deep-link reconcile makes "already there" a no-op).
- There is no `CancellationToken` and no built-in skip button in v1: a tutorial runs to completion or the process exits (and resumes next launch via the store).
- **Between steps nothing is blocked.** When a step ends its mask stops taking the pointer, and its dim goes once no step has used it for a frame — the next `await t.Step(…)` reuses it, so back-to-back steps do not blink. A dialog or a button you `await` between two steps is reachable. `t.Navigate(…)` holds the input (a clear catcher) until the route has switched.

### `Step` parameters

```csharp
Awaitable Step(
    string target,                          // "screenName/idPath"; null = caption-only (no hole/finger)
    string text = null,                     // bubble text (goes through i18n); null = no bubble
    TutorialMode mode = TutorialMode.Block, // Block = spotlight + input lock; Hint = bubble/finger only, no lock
    Advance advance = default,              // default: target != null → TapTarget, else → TapAnywhere
    Side place = Side.Auto,                 // bubble/finger side: Auto avoids screen edges, or Top/Bottom/Left/Right
    float padding = 8f,                     // hole inset beyond the target rect (design units)
    float timeout = -1f);                   // seconds to wait for the target to appear; -1 = forever
```

**Advance modes:**

| `Advance` | Step completes when… |
|---|---|
| `Advance.TapTarget` | the user clicks the target control (default when `target != null`) |
| `Advance.TapAnywhere` | the user clicks anywhere (default when `target == null`; requires `Block`) |
| `Advance.When(() => bool)` | a predicate, polled each frame, returns true |
| `Advance.Until(() => Awaitable)` | an awaitable you supply completes |

- The target need not exist yet: the step waits (full-screen mask, no hole) until the path resolves, then opens the hole. If the target is destroyed mid-step (e.g. a list rebuild), the step returns to waiting. `timeout >= 0` makes waiting fail with `TimeoutException`.
- The overlay follows the target **every frame**, so resize / orientation change / target animation track automatically.
- `Hint` mode shows the bubble + finger but does **not** block input (the player may ignore it); the navigation lock still holds for the whole `Run`.

### Navigating during a tutorial

A `Run` locks the router (an internal reject-all guard), so any direct `UI.Router.Open` / `Navigate` throws `NavigationRejectedException`. To move between screens as part of the script, use `t.Navigate(...)` — it bypasses the guard for that one call. It also asks no page's leave confirmation and voids one in progress: the overlay holds the pointer while the route switches, so a confirmation dialog could not be answered.

```csharp
await UI.Tutorial.Run("intro", async t =>
{
    await t.Step("home/playBtn", text: "Start a match");
    await t.Navigate("battle");                        // scripted nav — allowed past the lock
    await t.Step("battle/skillBtn", text: "Use your skill");
});
```

### Skinning

The overlay is a built-in `.ui.xml` you can replace wholesale (same as the modals): set `UI.Tutorial.XmlSrc` to your own Resources path. The screen must expose ids `mask` (a `<Frame>` the mask renders into), `bubbleRoot`, `bubble`, `bubbleText`, and `finger`. Also tunable: `UI.Tutorial.MaskColor` (default `"#000000B0"`) and `UI.Tutorial.SortingOrder` (default `3000`, above modals and toasts). `UI.Tutorial.IsActive` reports whether a tutorial is currently running.

## `<Trigger>` and `<Animation>` from C#

XML declares the trigger condition and effect; C# subscribes when game logic needs to react on top.

### `Trigger.OnFire` — R3 Observable

```csharp
screen.Get<Trigger>("bonus").OnFire
    .Subscribe(_ => Game.AwardBonus())
    .AddTo(screen);
```

Pattern: XML places the `<Trigger>` with `on="click@<id>"` next to the relevant UI element. C# attaches the game-side reaction. The wiring (which event triggers what) lives in XML; the action lives in C#. Decoupled — designers tweak XML, programmers tweak handlers.

### `Animation.Fire()` — manual trigger

```csharp
screen.Get<Animation>("welcome-anim").Fire();
```

Works for any `on=` mode. Useful for:

- `on="manual"` triggers (no auto-fire, fully C# driven)
- Re-firing `on="click"` triggers from code (e.g., on a non-Btn event)
- Replaying open animations (debug / preview)

### `Animation.Reverse()` / `OnReverse` — play it backwards

```csharp
var fold = screen.Get<Animation>("task-fold");
fold.Reverse();                                   // from wherever it currently is
fold.OnReverse.Subscribe(_ => Log("closing")).AddTo(screen);
```

The XML counterpart is `reverse-on=` (see the XML skill's `reference/animations.md`); `Reverse()` is what `reverse-on="manual"` is for. The reversal starts from the animation's **current** value, so calling it mid-flight turns the motion around instead of snapping. Declaring `reverse-on` also makes `Fire()` continue from the current value rather than restarting from the authored `from`.

### `Image.Rotation` / `Flip` — mesh-level, and tweenable

```csharp
var chevron = screen.Get<Icon>("chevron");
LMotion.Create(0f, 180f, 0.15f)
    .Bind(v => chevron.Rotation = v)
    .AddTo(chevron.GameObject);
```

`Rotation` (clockwise degrees) and `Flip` (`"x"` / `"y"` / `"xy"` / `"none"`) exist on `<Image>` / `<Icon>` / `<RawImage>`. They rewrite the generated mesh about the rect's centre and leave the RectTransform, the layout and the raycast area alone — which is why a rotated control still claims exactly its own slot in a stack, and why animating them does not fight `Screen.ApplyScales` the way a `localScale`-based mirror would.

### `Image.Blur` / `Glow` / `GlowColor` — sprite effects, and tweenable

```csharp
var coin = screen.Get<Icon>("coin");
LMotion.Create(0f, 8f, 0.2f)
    .Bind(v => coin.Glow = v.ToString(CultureInfo.InvariantCulture))   // pulse the glow as the reward lands
    .AddTo(coin.GameObject);
```

`Blur` and `Glow` are pixel radii on `<Image>` / `<Icon>`, set through the attribute's own **string** setter — the same text the XML takes, so a float is formatted first, with `CultureInfo.InvariantCulture` (the parser reads `"0.5"`; a comma-decimal locale's `v.ToString()` would hand it `"0,5"` and throw). `GlowColor` takes a colour string, `"self/0.5"` keeps the sprite's own blurred colour at half strength, and `""` puts it back to that colour at full strength. Each frame of a tween costs a short string, one material-cache lookup (shared per parameter set) and a mesh rebuild, since the radius inflates the drawn quad. They apply only where the sprite is drawn as one quad (`type="simple"` / `contain` / `cover`), so a 9-slice sprite draws no effect; see **Blur & glow** in the XML skill.

### `Image.Grayscale` / `Icon.Grayscale` — grey a picture from code

```csharp
row.Get<Icon>("portrait").Grayscale = !owned;   // bool; on screen at once, no canvas rebuild needed
```

The author's grey — `grayscale=` in XML, see **Grayscale** in the XML skill: the picture and its glow drawn in luminance. It is independent of the grey a disabled `<Btn>` applies, and the getter reads only this switch.

It is **not runtime-owned** (unlike `Icon.Name`): a ReSolve — resize, Variant flip, theme or locale switch — replays a `grayscale=` declared in the XML, or in a `<Style>` the node wears, over what code set. So when code drives it, leave it out of the XML; an undeclared one is never touched by a replay. On a `BindItems` row, set it on every bind like any other row state.

### Testing `hug` / `reveal` geometry in EditMode

Both are resolved by Unity's layout pass, not by `UI.Open` — so a freshly opened Screen has not applied them yet. Drive one pass before asserting:

```csharp
UI.Open("S");
Canvas.ForceUpdateCanvases();                     // now rect / LayoutElement are settled
Assert.AreEqual(140f, screen.Get<VStack>("v").RectTransform.rect.height, 0.01f);
```

LitMotion does not tick in EditMode, so the *motion* of a `reveal` only runs in PlayMode tests; its resting state (`reveal-from`) is observable in EditMode.

### Lifecycle notes

- `Animation` registers as a Control via `BuiltinPrimitives.Register<Animation>("Animation", null)` — already wired into `UI.ResetForTests`
- `Screen.Close()` disposes all Controls (including Animations); `MotionHandle`s are `TryCancel`led at that point — no lingering callbacks after Close
- Variant ReSolve re-evaluates Animation's attributes; if `duration` / `easing` / `loop` / from-to values change, the running motion is cancelled and ready to re-fire on the next trigger. If attributes are unchanged, in-flight motion is preserved

## Worked end-to-end example (C#)

XML in the **authoring-promptugui-xml** worked example (a `MainMenu` Screen with three `<MenuButton>` Template instances + a `mobile` Variant that adds a logo). C# side:

```csharp
async void Start() {
    UI.UseResourcesResolver("UI");                                  // sets SourceResolver + Editor hot-reload mapping
    SpriteResolverHelpers.UseSpriteSetResolver(spriteSets);       // pass SpriteSet[] (asset references)
    await UI.LoadDocumentAsync("screens/main");                     // enables hot-reload (resolver-backed src)

#if UNITY_IOS || UNITY_ANDROID
    UI.Variants.Set("mobile", true);
#endif

    var screen = UI.Open("MainMenu");

    screen.Get<Btn>("play").OnClick               // call-site id is transferred to template body root (a <Btn>)
          .Subscribe(_ => Game.Start()).AddTo(screen);

    screen.Get<Btn>("quit").OnClick
          .Subscribe(_ => Application.Quit()).AddTo(screen);
}
```

`id="play"` on `<MenuButton id="play"/>` is automatically transferred to the template body's single root element (the `<Btn>`), so `screen.Get<Btn>("play")` resolves directly without a path. Use a path (`"play/inner"`) only when reaching into an element that has its own id **inside** the template body.
