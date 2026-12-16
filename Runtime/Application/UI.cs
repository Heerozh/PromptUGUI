using System;
using System.Collections.Generic;
using PromptUGUI.IR;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Application
{
    [NoAutoStaticsCleanup]
    public static partial class UI
    {
        private static readonly Dictionary<string, ScreenDef> _docs = new();
        private static readonly Dictionary<string, Screen> _open = new();
        private static readonly System.Collections.Generic.Dictionary<TemplateKey, IR.TemplateDef> _commonsPool = new();
        private static readonly System.Collections.Generic.Dictionary<StyleKey, IR.StyleDef> _commonsStyles = new();
        private static readonly DepGraph _depGraph = new();

        public static System.Func<string, UnityEngine.Awaitable<string>> SourceResolver { get; set; }
        public static System.Func<string, UnityEngine.Sprite> SpriteResolver { get; set; }

        /// <summary>
        /// Whether the content of <c>&lt;Preview&gt;</c> blocks is built. Off by default: in the game it does not exist —
        /// no GameObject, no id, no cost. UI Preview turns it on for its session and the scene document host for its own
        /// open; entering Play turns it off again. Read when something is built, so changing it leaves open Screens as
        /// they are.
        /// </summary>
        public static bool ShowPreviewContent { get; set; }

        // Populated by SpriteResolverHelpers.BuildLookup so resolution-failure
        // diagnostics can tell apart "set never registered" from "set registered
        // but key missing". Empty if the user installed a raw SpriteResolver
        // delegate without going through UseSpriteSetResolver — in that case the
        // diagnostic falls back to the "set not loaded" branch with an empty list.
        internal static readonly System.Collections.Generic.HashSet<string> LoadedSpriteSetNames
            = new(System.StringComparer.Ordinal);

        private static int _spriteResolverLoadCount;

        /// <summary>
        /// True while at least one async sprite-resolver loader (typically
        /// <c>SpriteResolverHelpers.UseAddressableSpriteSetResolver</c>) has called
        /// <see cref="BeginSpriteResolverLoad"/> and not yet called
        /// <see cref="EndSpriteResolverLoad"/>. Lets fire-and-forget callers start
        /// the resolver and immediately <c>UI.Open</c> Screens containing
        /// <c>&lt;Icon&gt;</c>: while the flag is set the icons stay empty silently
        /// instead of logging "SpriteResolver is not registered", and when the
        /// counter drops back to zero a Variant broadcast triggers
        /// <c>Screen.ReSolve</c> so all open icons re-render.
        /// </summary>
        public static bool IsSpriteResolverLoadInFlight => _spriteResolverLoadCount > 0;

        /// <summary>
        /// Marks the start of an async sprite-resolver install. Mirrors
        /// <see cref="EndSpriteResolverLoad"/>; the pair must be balanced (Addressable
        /// helper wraps its await in try/finally). Multiple loaders may overlap —
        /// the counter is nested, so the broadcast happens only when the outermost
        /// load finishes.
        /// </summary>
        internal static void BeginSpriteResolverLoad() => _spriteResolverLoadCount++;

        /// <summary>
        /// Marks the end of an async sprite-resolver install. When the counter drops
        /// to zero, broadcasts a Variant change so open Screens re-resolve and any
        /// <c>&lt;Icon&gt;</c> nodes that rendered empty during the load pick up the
        /// now-installed resolver.
        /// </summary>
        internal static void EndSpriteResolverLoad()
        {
            if (_spriteResolverLoadCount == 0) return;
            _spriteResolverLoadCount--;
            if (_spriteResolverLoadCount == 0)
            {
                // Icons / Images whose value was written by code while the resolver loaded: the broadcast
                // below would skip them (a code-written Icon name is runtime-owned), so they re-resolve
                // themselves first (spec 2026-10-01-runtime-sprite-sets-design §7.7). The broadcast then
                // replays XML-written values exactly as before, and re-sizes both from the new sprites.
                RuntimeSpriteSets.NotifyStaticResolverInstalled();
                VariantStore.NotifyChangedInternal();
            }
        }

        /// <summary>
        /// Dual-syntax sprite resolver entry point used by built-in controls'
        /// `sprite=` setters and recommended for custom Control subclasses.
        /// Values containing `:` are routed to <see cref="SpriteResolver"/>
        /// (SpriteSet/atlas path); bare paths fall through to
        /// <c>Resources.Load&lt;Sprite&gt;</c>. Bare paths may include
        /// <c>#sliceName</c> to pick a named sub-sprite from a multi-sprite
        /// (sliced) texture via <c>Resources.LoadAll&lt;Sprite&gt;</c>; any
        /// file extension on the path before the <c>#</c> is stripped so
        /// <c>foo.png#bar</c> and <c>foo#bar</c> both work. Null/empty input
        /// returns null. A value whose set was registered with
        /// <see cref="RegisterRuntimeSpriteSet(string, IReadOnlyDictionary{string, RuntimeSprite}, RuntimeSpriteSetOptions)"/>
        /// resolves from that set first.
        /// </summary>
        public static UnityEngine.Sprite ResolveSprite(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (RuntimeSpriteSets.TryResolveSync(value, out var runtime)) return runtime;
            return ResolveSpriteStatic(value);
        }

        /// <summary>
        /// <see cref="ResolveSprite"/> minus the runtime sets: SpriteSet assets through
        /// <see cref="SpriteResolver"/>, Resources paths, <c>#slice</c>. <c>&lt;Image sprite&gt;</c>'s slot calls it
        /// directly once it knows the value is not a runtime set.
        /// </summary>
        internal static UnityEngine.Sprite ResolveSpriteStatic(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;

            if (value.IndexOf(':') >= 0)
            {
                if (SpriteResolver == null)
                {
                    if (IsSpriteResolverLoadInFlight) return null;
                    UILog.Error(
                        $"sprite '{value}': UI.SpriteResolver is not registered. " +
                        $"Call SpriteResolverHelpers.UseSpriteSetResolver(spriteSets) " +
                        $"before opening Screens that reference sprite='ns:name'." + RuntimeSetsHint());
                    return null;
                }
                var sprite = SpriteResolver(value);
                if (sprite == null)
                    UILog.Error(BuildSpriteResolutionFailureMessage("sprite", value));
                return sprite;
            }

            int hashIdx = value.IndexOf('#');
            if (hashIdx < 0)
            {
                RegisterPxlHints(value);
                return UnityEngine.Resources.Load<UnityEngine.Sprite>(value);
            }

            var path = value.Substring(0, hashIdx);
            var sliceName = value.Substring(hashIdx + 1);
            // Resources virtual paths don't carry extensions; strip any trailing
            // extension on the value side so sprite="ui/dialog.png#slice" and
            // sprite="ui/dialog.aseprite#slice" both resolve via LoadAll("ui/dialog").
            // dotIdx > slashIdx guards "v2.0/dialog" where the dot is in a folder name.
            var slashIdx = path.LastIndexOf('/');
            var dotIdx = path.LastIndexOf('.');
            if (dotIdx > slashIdx && dotIdx > 0)
                path = path.Substring(0, dotIdx);
            RegisterPxlHints(path);
            var all = UnityEngine.Resources.LoadAll<UnityEngine.Sprite>(path);
            if (all == null || all.Length == 0)
                return null;
            for (int i = 0; i < all.Length; i++)
                if (all[i].name == sliceName) return all[i];

            var names = new string[all.Length];
            for (int i = 0; i < all.Length; i++) names[i] = all[i].name;
            UILog.Error(
                $"sprite '{value}': slice '{sliceName}' not found in '{path}'. " +
                $"Available: {string.Join(", ", names)}");
            return null;
        }

        // .pxl 导入的 tiled 提示子资产与 Sprite 同 Resources 路径；LoadAll 有 Unity 资源缓存，重复调用廉价。
        private static void RegisterPxlHints(string resourcesPath)
        {
            var hints = UnityEngine.Resources.LoadAll<PxlSpriteHints>(resourcesPath);
            for (int i = 0; i < hints.Length; i++)
                Internal.SpriteRenderHints.Register(hints[i]);
        }

        // Appended to the "UI.SpriteResolver is not registered" errors: a project that only uses runtime sets has
        // no resolver at all, and the failing name is then most likely a runtime set registered too late or misspelt.
        internal static string RuntimeSetsHint() =>
            RuntimeSpriteSets.Count == 0
                ? ""
                : $" Runtime sets registered: [{string.Join(", ", RuntimeSpriteSets.DescribeNames())}].";

        // Shared between UI.ResolveSprite and Icon.Name. Splits the `set:key` form
        // and branches the hint on whether the set was ever registered, so the
        // author gets actionable advice instead of the generic "Sync Atlases" line.
        // <paramref name="prefix"/> is "sprite" for ResolveSprite, "Icon" for Icon.
        internal static string BuildSpriteResolutionFailureMessage(string prefix, string value)
        {
            int colon = value.IndexOf(':');
            if (colon <= 0)
                return $"{prefix} '{value}': resolver returned null. " +
                       $"Check the name spelling.";

            var setName = value.Substring(0, colon);
            if (!LoadedSpriteSetNames.Contains(setName))
            {
                // Runtime sets are listed too: a value naming one never reaches this message, so the list tells
                // the author which names do resolve (spec 2026-10-01-runtime-sprite-sets-design §6.8).
                var names = new List<string>(LoadedSpriteSetNames);
                names.AddRange(RuntimeSpriteSets.DescribeNames());
                var loaded = names.Count == 0 ? "none" : string.Join(", ", names);
                return $"{prefix} '{value}': resolver returned null because SpriteSet '{setName}' is not loaded. " +
                       $"Currently loaded sets: [{loaded}]. " +
                       $"If you registered via UseAddressableSpriteSetResolver, ensure the '{setName}' SpriteSet asset has the matching Addressables label. " +
                       $"If via UseSpriteSetResolver(resourcesSubpath), ensure the asset lives under that Resources subfolder. " +
                       $"If it is a runtime set, register it with UI.RegisterRuntimeSpriteSet before it is shown.";
            }

            var key = value.Substring(colon + 1);
            return $"{prefix} '{value}': resolver returned null. SpriteSet '{setName}' is loaded but doesn't contain '{key}'. " +
                   $"Add the sprite to the '{setName}' SpriteSet's source folder, then run " +
                   $"Tools → PromptUGUI → Sprite → Sync Atlases (Selected Set).";
        }

        // Optional override for locale → translation entries. Default (null) loads
        // .po TextAssets from `Resources/PromptUGUI/i18n/{locale}/` and
        // `Resources/PromptUGUI/i18n-custom/{locale}/`. Set to an in-memory resolver
        // (e.g. `_ => System.Linq.Enumerable.Empty<PoEntry>()`) to isolate tests from
        // the host project's PO assets.
        public static System.Func<string, UnityEngine.Awaitable<IEnumerable<I18n.PoEntry>>> PoResolver { get; set; }

        // Invoked from Screen.Open() right after the Canvas + CanvasScaler + GraphicRaycaster
        // are added and renderMode is set to ScreenSpaceOverlay. Use to switch renderMode,
        // assign worldCamera, set sortingOrder, etc. Per-Screen behavior keys off the second arg.
        public static System.Action<UnityEngine.Canvas, string> CanvasConfigurator { get; set; }

        // Project-level default for <Screen> scale-mode. Per-Screen XML override
        // (scale-mode="auto|pixel") wins when present. See ScaleMode.cs for semantics.
        public static ScaleMode DefaultScaleMode { get; set; } = ScaleMode.Auto;

        // Hard floor for the Pixel-mode scaleFactor. Default 0 = no floor (algorithm
        // can fall through 0.5 / 0.25 / 0.125 / ... toward zero on small screens).
        // Set to 0.5 / 1 / etc. to clamp the lower fallback — useful when small
        // screens shouldn't shrink content below a readable threshold (content will
        // overflow instead, and your anchor=stretch elements absorb the slack).
        // Off-ladder values like 0.7 are honored verbatim but defeat integer pixel
        // alignment — stick to {0.5, 1, 2, ...}. No effect on Auto mode.
        public static float MinPixelScale { get; set; } = 0f;

        // When true, constrains the Pixel-mode scaleFactor to a power-of-two ladder
        // (...0.25, 0.5, 1, 2, 4, 8...): the magnify segment snaps DOWN to the largest
        // power of two <= the fit-inside ratio (so a 3x-capable screen renders at 2x,
        // 5x at 4x), keeping content fit-inside. The sub-1x fallback is already 1/2^n,
        // so it is unchanged. Default false = the full integer ladder (1, 2, 3, 4, ...).
        // Applied before MinPixelScale (which still floors the result). No effect on
        // Auto mode. Pair with a power-of-two MinPixelScale to stay on-ladder.
        public static bool PixelScalePowerOfTwo { get; set; } = false;

        // Test seam: when non-null, Screen.ApplyCanvasScaler (Pixel branch) reads canvas
        // size from this override instead of the Canvas RectTransform. Mirrors the pattern
        // used by Internal.OrientationTracker.ScreenSizeOverride.
        internal static System.Func<UnityEngine.Vector2> CanvasSizeOverride { get; set; }

        public static ControlRegistry Registry { get; private set; } = CreateRegistryWithBuiltins();

        internal static VariantStore VariantStore { get; } = new();

        public static class Variants
        {
            public static void Set(string name, bool active) =>
                VariantStore.Set(name, active);
            public static bool IsActive(string name) =>
                VariantStore.IsActive(name);
        }

        /// <summary>
        /// 自动管理 reserved variant <c>portrait</c> / <c>landscape</c>。包内
        /// <see cref="Internal.OrientationTracker"/> 全局单例每帧根据
        /// <c>Screen.width/height</c> 切换这对互斥 variant。用户也可显式调
        /// <see cref="Set"/> 手动覆盖；想完全自管时把 <see cref="AutoTrack"/>
        /// 置 false。等宽高视为 landscape，与 CanvasScaler `match` 自动推断
        /// 的 W&gt;=H 锁宽逻辑保持一致。一次切换只发一次 Changed：打开的 Screen
        /// 每次转屏只重解算一遍，看不到两个都激活 / 都不激活的中间态。
        /// </summary>
        [NoAutoStaticsCleanup]
        public static class Orientation
        {
            public static bool AutoTrack { get; set; } = true;
            public static bool IsPortrait => VariantStore.IsActive("portrait");

            public static void Set(bool isPortrait) =>
                VariantStore.Set("portrait", isPortrait, "landscape", !isPortrait);

            internal static void ResetForTestsInternal()
            {
                AutoTrack = true;
                Internal.OrientationTracker.ScreenSizeOverride = null;
            }
        }

        [NoAutoStaticsCleanup]
        public static partial class Locale
        {
            // The locale in effect: TrResolver, the font table and the locale variant all follow it. A switch
            // (Set / SetAsync, UI.Locale.Switch.cs) moves it only once the new locale has loaded.
            public static string Current { get; private set; }
            public static event System.Action Changed;

            public static void SetToSystemDefault(string fallback = null) =>
                SetToSystemDefaultCore(
                    UnityEngine.Application.systemLanguage, Configured, fallback);

            public static UnityEngine.Awaitable SetToSystemDefaultAsync(string fallback = null) =>
                SetToSystemDefaultAsyncCore(
                    UnityEngine.Application.systemLanguage, Configured, fallback);

            internal static void SetToSystemDefaultCore(
                UnityEngine.SystemLanguage systemLanguage,
                System.Collections.Generic.IReadOnlyList<string> configured,
                string fallback) =>
                Set(ResolveSystemDefault(systemLanguage, configured, fallback));

            internal static UnityEngine.Awaitable SetToSystemDefaultAsyncCore(
                UnityEngine.SystemLanguage systemLanguage,
                System.Collections.Generic.IReadOnlyList<string> configured,
                string fallback) =>
                SetAsync(ResolveSystemDefault(systemLanguage, configured, fallback));

            internal static string ResolveSystemDefault(
                UnityEngine.SystemLanguage systemLanguage,
                System.Collections.Generic.IReadOnlyList<string> configured,
                string fallback)
            {
                var sysBcp47 = LocaleHelpers.MapSystemLanguage(systemLanguage);
                var matched = LocaleHelpers.MatchWithFallback(sysBcp47, configured);
                if (matched != null) return matched;
                return fallback ?? sysBcp47;
            }

            public static void InitializeIfNeeded() =>
                InitializeIfNeededCore(UnityEngine.Application.systemLanguage, Configured);

            internal static void InitializeIfNeededCore(
                UnityEngine.SystemLanguage systemLanguage,
                System.Collections.Generic.IReadOnlyList<string> configured)
            {
                // A switch still loading (the player's saved choice, say) is a decision already made.
                if (Current != null || Pending != null) return;
                if (configured == null || configured.Count == 0) return;
                var sysBcp47 = LocaleHelpers.MapSystemLanguage(systemLanguage);
                var matched = LocaleHelpers.MatchWithFallback(sysBcp47, configured);
                if (matched != null)
                {
                    Set(matched);
                    return;
                }
                var displayName = sysBcp47 ?? systemLanguage.ToString();
                UnityEngine.Debug.LogWarning(
                    $"[PromptUGUI] 丢失 '{displayName}', falling back to '{configured[0]}'");
                Set(configured[0]);
            }

            public static System.Collections.Generic.IReadOnlyList<string> Configured
            {
                get
                {
                    var s = PromptUGUISettings.Instance;
                    if (s == null) return System.Array.Empty<string>();
                    var list = new System.Collections.Generic.List<string>();
                    foreach (var lc in s.locales) if (!string.IsNullOrEmpty(lc.locale)) list.Add(lc.locale);
                    return list;
                }
            }

            internal static void ResetForTestsInternal()
            {
                // Settles any waiting SetAsync; a load still in flight is dropped when it lands.
                CancelPending();
                if (Current != null) VariantStore.Set(Current, false);
                Current = null;
                Changed = null;
                Controls.Internal.LocaleFonts.ResetForTests();
            }
        }

        [NoAutoStaticsCleanup]
        public static partial class Theme
        {
            public static string Current { get; private set; }
            public static IReadOnlyCollection<string> Available => ThemeStore.Instance.Available;

            public static event System.Action<string> Changed;

            /// <summary>
            /// Set the active theme. Order-independent: accepts any name, including
            /// one not yet registered (e.g. the user fires Set before the async
            /// LoadCommonLibraryAsync completes). If the name later registers,
            /// Theme.Changed re-fires automatically so open Screens repaint.
            /// While pending, color attribute resolution falls back to
            /// <see cref="UnityEngine.Color.white"/> for token values (literal
            /// hex/named values still resolve normally). See <see cref="Resolve"/>.
            /// </summary>
            public static void Set(string name)
            {
                if (name == null) throw new System.ArgumentNullException(nameof(name));
                if (Current == name) return;
                Current = name;
                Changed?.Invoke(name);
            }

            /// <summary>
            /// Looks up a color token in the current theme.
            /// For gradient tokens, returns the Top stop (the public surface always returns
            /// a single <see cref="UnityEngine.Color"/>). Internal callers that need a
            /// <see cref="ColorSpec"/> with both stops should use
            /// <c>UI.Theme.ResolveSpec</c>.
            /// </summary>
            public static UnityEngine.Color? Lookup(string token)
            {
                if (Current == null) return null;
                var spec = ThemeStore.Instance.LookupChained(Current, token);
                return spec.HasValue ? spec.Value.Start : (UnityEngine.Color?)null;
            }

            /// <summary>
            /// Resolve a colour value that may be a gradient (spec 2026-09-17 §3): an optional
            /// direction, then two to four colour stops with optional positions and hints. Each
            /// stop independently supports theme tokens, hex/named literals and the /alpha suffix.
            /// A whole-value token may itself BE a gradient token; "/alpha" on it replaces EVERY
            /// stop's alpha. A gradient token used as ONE stop of another gradient is an error
            /// (no nested gradients).
            /// </summary>
            internal static ColorSpec ResolveSpec(string value)
            {
                if (string.IsNullOrEmpty(value))
                    throw new System.Exception("empty color value");
                var version = ThemeStore.Instance.Version;
                if (version != _specCacheVersion || !string.Equals(Current, _specCacheTheme, System.StringComparison.Ordinal))
                {
                    _specCache.Clear();
                    _specCacheVersion = version;
                    _specCacheTheme = Current;
                }
                if (_specCache.TryGetValue(value, out var cached)) return cached;

                var spec = ParseSpec(value);
                ParsesForTests++;
                if (_specCache.Count >= SpecCacheLimit) _specCache.Clear();
                _specCache.Add(value, spec);
                return spec;
            }

            // What ResolveSpec answered, by the raw value (spec 2026-11-30 screen-open-cost §3.2). A value resolves the
            // same until the theme does — the current theme, or anything the store holds (its Version) — so the cache
            // is dropped whole when either moves. Parsing costs several µs (the gradient split, the /alpha suffix, the
            // token chain) and a screen resolves the same few dozen values hundreds of times. A value that does not
            // resolve throws and is not kept. Bounded, for a colour built in code every frame.
            private static readonly System.Collections.Generic.Dictionary<string, ColorSpec> _specCache = new();
            private static int _specCacheVersion = -1;
            private static string _specCacheTheme;
            private const int SpecCacheLimit = 4096;

            /// <summary>Test seam: how many values <see cref="ResolveSpec"/> has actually parsed (cache misses).</summary>
            internal static int ParsesForTests;

            private static ColorSpec ParseSpec(string value)
            {
                if (!Parser.ColorParser.TrySplitGradient(value, out var parts, out var gErr))
                    throw new System.Exception(gErr);

                if (!parts.IsGradient)
                    return ResolveSingle(parts.Colours[0], allowGradientToken: true);

                var colours = new UnityEngine.Color[parts.Count];
                for (var i = 0; i < colours.Length; i++)
                    colours[i] = ResolveSingle(parts.Colours[i], allowGradientToken: false).Start;
                return ColorSpec.Gradient(parts.Direction, colours, parts.EffectiveStops(), parts.CurveExponents());
            }

            /// <summary>Resolve one segment: token / literal + optional /alpha. Returns a gradient only
            /// when the resolved token is itself a gradient AND <paramref name="allowGradientToken"/> is
            /// true; if it's a gradient token but nesting isn't allowed, throws.</summary>
            private static ColorSpec ResolveSingle(string value, bool allowGradientToken)
            {
                if (!Parser.ColorParser.TrySplitAlpha(value, out var baseValue, out var alpha, out var err))
                    throw new System.Exception(err);

                var spec = ResolveBaseSpec(baseValue);
                if (spec.IsGradient && !allowGradientToken)
                    throw new System.Exception(
                        $"color segment \"{value}\": token resolves to a gradient — gradients cannot nest inside a gradient");
                return alpha.HasValue ? spec.WithAlpha(alpha.Value) : spec;
            }

            public static UnityEngine.Color Resolve(string value)
            {
                var spec = ResolveSpec(value);
                if (spec.IsGradient)
                    throw new System.Exception(
                        $"color \"{value}\": this attribute does not support gradient colors");
                return spec.Start;
            }

            private static ColorSpec ResolveBaseSpec(string value)
            {
                if (Current != null)
                {
                    var hit = ThemeStore.Instance.LookupChained(Current, value);
                    if (hit.HasValue) return hit.Value;
                }
                if (UnityEngine.ColorUtility.TryParseHtmlString(value, out var c))
                    return ColorSpec.Solid(c);
                // Soft-fail for the in-flight load case: Current was Set but its
                // named theme isn't registered yet (e.g. Theme.Set("dark") fired
                // before LoadCommonLibraryAsync completed, or the user pre-Set a
                // theme that will register from a subsequent load). Return white
                // as a placeholder; ReSolve will recompute once the registering
                // pass calls RaiseChangedIfCurrent and fires Theme.Changed.
                if (Current != null
                    && !System.Linq.Enumerable.Contains(ThemeStore.Instance.Available, Current))
                    return ColorSpec.Solid(UnityEngine.Color.white);
                throw new System.Exception(
                    $"unknown color token \"{value}\" (no entry in theme " +
                    $"'{Current ?? "(none)"}', not a valid hex/named literal)");
            }

            internal static void ResetForTestsInternal()
            {
                Current = null;
                Changed = null;
                ThemeStore.Instance.Clear();
            }

            /// <summary>Called by DocumentLoader after loading commons; if only one
            /// theme is registered and Current is unset, auto-select it (single-theme
            /// projects work without explicit Set).</summary>
            internal static void AutoSetIfSingleAvailable()
            {
                if (Current != null) return;
                var available = ThemeStore.Instance.Available;
                if (available.Count != 1) return;
                var only = System.Linq.Enumerable.First(available);
                Current = only;
                Changed?.Invoke(only);
            }

            /// <summary>Fire Theme.Changed for the current theme. Used by hot reload
            /// after a theme block was replaced — if the affected theme is currently
            /// active, re-emit Changed so open Screens ReSolve with new token values.
            /// No-op when Current is null or doesn't match.</summary>
            internal static void RaiseChangedIfCurrent(string themeName)
            {
                if (Current != null && Current == themeName)
                    Changed?.Invoke(Current);
            }
        }

        public static string Tr(string msgid, string ctx = null) =>
            TrResolver.Resolve(msgid, null, ctx);

        // 重复 load 已存在的 screen 是有意拒绝(显式生命周期管理,不静默替换旧定义)。报错带上正确操作,
        // 否则作者(尤其在 reconnect / 每次场景加载都 load 的流程里)只看到 "already loaded" 无从下手。
        private static string AlreadyLoadedMessage(string screenName) =>
            $"Screen '{screenName}' already loaded. You likely loaded it on a previous scene without unloading. " +
            $"Call UI.UnloadDocument(\"{screenName}\") (or UI.UnloadAll()) " +
            "before LoadDocument(Async). Also, best to use UI.Router instead of UI.LoadDocument. ";

        public static void LoadDocument(string label, string xml)
        {
            var raw = UIDocumentParser.Parse(xml, label);
            var doc = PromptUGUI.Template.TemplateExpander.Expand(raw);
            foreach (var s in doc.Screens)
            {
                if (_docs.ContainsKey(s.Name))
                    throw new System.InvalidOperationException(AlreadyLoadedMessage(s.Name));
                _docs[s.Name] = s;
            }
        }

        /// <summary>
        /// 用已取到的 xml 文本装一份文档，但走和 <see cref="LoadDocumentAsync"/> 同一条合并路径：
        /// 沿 <c>&lt;Import&gt;</c> 链（经 <see cref="SourceResolver"/>）取依赖、合并 commons 池
        /// （全局 Template / Style）、注册 Theme 块，再展开模板。
        /// 给模态框 / 加载遮罩（<c>ModalDocCache</c>）用——它们的源文由 <c>ModalSourceLoader</c>
        /// 先取到手（内置皮走 Resources，不经 SourceResolver），所以不能直接按 src 走
        /// <see cref="LoadDocumentAsync"/>；而原先的同步 <see cref="LoadDocument(string, string)"/>
        /// 只做 Parse + Expand，模态 XML 里既用不了 Import 也用不了 commons 里的共享模板。
        /// <para>不入 depGraph：模态不参与 <see cref="ReloadAsync"/>，编辑器里由
        /// <c>ModalDocCache.Invalidate</c> 重载。没有 Import 的文档全程不碰 SourceResolver，
        /// 内置皮在 EditMode（无 PlayerLoop）下照样同步完成。</para>
        /// </summary>
        internal static async UnityEngine.Awaitable LoadDocumentWithCommonsAsync(string label, string xml)
        {
            // 入口文档已在手上：只替 Import 链取源（走 DocumentCache）。没有 Import 时永远不会走到 SourceResolver。
            // 入口绕过缓存：label 未必是真 src，同一个字符串在别的 resolver 下语义不同（spec §2.D）。
            Func<string, UnityEngine.Awaitable<IR.UIDocument>> fetch = s =>
            {
                if (s == label) return AwaitableHelpers.Completed(DocumentLoader.ParseSource(xml, label));
                if (SourceResolver == null)
                    throw new System.InvalidOperationException(
                        $"UI.SourceResolver must be set to resolve <Import src=\"{s}\"> of '{label}'");
                return DocumentCache.GetOrFetchAsync(s, SourceResolver);
            };

            // Commons first (a no-op, and synchronous, when none are declared — the built-in modal
            // skins keep loading without a resolver or a PlayerLoop).
            await EnsureCommonLibrariesAsync();
            var loaded = await DocumentLoader.LoadAndMergeParsedAsync(label, fetch, _commonsPool, _commonsStyles);
            RegisterThemesAndAutoSet(loaded);
            var expanded = ExpandOrExplain(loaded);
            foreach (var s in expanded.Screens)
            {
                if (_docs.ContainsKey(s.Name))
                    throw new System.InvalidOperationException(AlreadyLoadedMessage(s.Name));
                _docs[s.Name] = s;
            }
        }

        /// <summary>
        /// <c>TemplateExpander.Expand</c>, with one hint added: an unknown style / template name in a
        /// project that declares NO common library is most often a library that was never listed in
        /// <see cref="PromptUGUISettings.commonLibraries"/> — say so, instead of leaving the author to
        /// suspect the resolver (spec §4.10). With libraries declared the name is genuinely unknown and
        /// the expander's own message (which lists what IS known) stands.
        /// </summary>
        private static IR.UIDocument ExpandOrExplain(IR.LoadedDoc loaded)
        {
            try
            {
                return PromptUGUI.Template.TemplateExpander.Expand(loaded);
            }
            catch (PromptUGUI.Template.TemplateException e)
                when (ConfiguredCommonLibraries().Count == 0
                      && (e.Message.Contains("unknown style") || e.Message.Contains("unknown template")))
            {
                throw new PromptUGUI.Template.TemplateException(
                    e.Message + " — no common library is configured (PromptUGUISettings.commonLibraries is " +
                    "empty, or there is no settings asset); if this name lives in a shared library, list " +
                    "that library there.", e);
            }
        }

        internal static void UnloadDocument(string screenName)
        {
            _docs.Remove(screenName);
        }

        // Moves on with every UnloadAll / ResetForTests: a LoadDocumentAsync still in flight then registers nothing.
        private static int _loadGeneration;

        public static async UnityEngine.Awaitable<IReadOnlyList<string>> LoadDocumentAsync(string src)
        {
            if (SourceResolver == null)
                throw new System.InvalidOperationException(
                    "UI.SourceResolver must be set before LoadDocumentAsync");

            var generation = _loadGeneration;
            await EnsureCommonLibrariesAsync();
            var loaded = await DocumentLoader.LoadAndMergeParsedAsync(src, CachedFetch, _commonsPool, _commonsStyles);
            // UnloadAll ran meanwhile (a reconnect): what this load fetched belongs to the state that was thrown away, and
            // registering it would make loading it again fail as "already loaded" (spec 2026-11-23-close-reliability §5).
            if (generation != _loadGeneration)
                throw new System.OperationCanceledException(
                    $"UI.UnloadAll ran while '{src}' was loading; nothing of it was registered.");
            RegisterThemesAndAutoSet(loaded);
            var expanded = ExpandOrExplain(loaded);

            var added = new List<string>();
            foreach (var s in expanded.Screens)
            {
                if (_docs.ContainsKey(s.Name))
                    throw new System.InvalidOperationException(AlreadyLoadedMessage(s.Name));
                _docs[s.Name] = s;
                added.Add(s.Name);
                _depGraph.ScreenDeps[s.Name] = new DepGraph.ScreenDep
                {
                    EntrySrc = src,
                    AllDeps = new System.Collections.Generic.HashSet<string>(loaded.AllSrcs),
                };
            }
            _depGraph.SrcToDeps[src] = new System.Collections.Generic.HashSet<string>(loaded.AllSrcs);
            return added;
        }

        public static async UnityEngine.Awaitable ReloadAsync(string screenName)
        {
            if (!_depGraph.ScreenDeps.TryGetValue(screenName, out var dep))
                throw new System.InvalidOperationException(
                    $"Screen '{screenName}' was not loaded by src; cannot reload " +
                    $"(use LoadDocumentAsync instead of LoadDocument(label, xml))");

            if (SourceResolver == null)
                throw new System.InvalidOperationException(
                    "UI.SourceResolver must be set before ReloadAsync");

            // reload = 重读：入口与上次记录的整个闭包都从缓存里摘掉（热重载只改一个文件也走这里，
            // 编辑器专属，多取几个文件无所谓；直接调本方法的调用方没有经过 NotifyAssetChanged 的失效）
            InvalidateClosure(dep.EntrySrc, dep.AllDeps);
            await EnsureCommonLibrariesAsync();   // a library added to settings mid-Play is seen by the reload
            var loaded = await DocumentLoader.LoadAndMergeParsedAsync(dep.EntrySrc, CachedFetch, _commonsPool, _commonsStyles);
            // Re-register Theme blocks on reload. Mirror LoadDocumentAsync's
            // RegisterThemesAndAutoSet call but route through ReplaceFromSrc so a
            // theme DELETED from the edited XML disappears too (Register only ever
            // adds / replaces) and Theme.Changed fires if the current theme was
            // among the replaced ones.
            ReplaceThemesAndNotify(loaded);
            var expanded = ExpandOrExplain(loaded);

            PromptUGUI.IR.ScreenDef newDef = null;
            foreach (var s in expanded.Screens)
            {
                if (s.Name == screenName) { newDef = s; break; }
            }

            // Never an exit here: the reopened instance would overlap its own ghost on every save.
            var wasOpen = _open.TryGetValue(screenName, out var previous);
            // A rebuild is not an open: the new instance takes the old one's sound-cue role, silently
            // (spec 2026-11-23-ui-sfx-cues §7.10), so its later close still sounds like that Screen's.
            var sfxRole = previous?.SfxRole ?? ScreenSfxRole.Screen;
            var sfxOpened = previous != null && previous.SfxOpened;
            if (wasOpen) CloseImmediate(screenName);

            _docs.Remove(screenName);
            _depGraph.ScreenDeps.Remove(screenName);

            _docs[screenName] = newDef ?? throw new System.InvalidOperationException(
                    $"Screen '{screenName}' no longer present in src='{dep.EntrySrc}' after reload");
            _depGraph.ScreenDeps[screenName] = new DepGraph.ScreenDep
            {
                EntrySrc = dep.EntrySrc,
                AllDeps = new System.Collections.Generic.HashSet<string>(loaded.AllSrcs),
            };
            _depGraph.SrcToDeps[dep.EntrySrc] = new System.Collections.Generic.HashSet<string>(loaded.AllSrcs);

            if (wasOpen)
            {
                var reopened = OpenCore(screenName, sfxRole, cue: false);
                if (sfxOpened) reopened.MarkSfxOpened();
                Router.OnScreenReopened(screenName, reopened);
            }
        }

        // ── common libraries (2026-09-18 commons-settings spec §4.2–4.5) ─────────────────────────
        //
        // Which libraries are common is declared ONCE, in PromptUGUISettings.commonLibraries, and
        // read from there by the runtime, the Editor lint menu and (through the asset's YAML) the
        // UIXmlLint CLI. Loading is idempotent and keyed on the pool itself — there is no "already
        // loaded" flag to go stale when Domain Reload is off and [OnEnteringPlayMode] empties the pool.

        private static bool _ensuringCommons;
        private static System.Collections.Generic.List<UnityEngine.AwaitableCompletionSource> _commonsWaiters;

        /// <summary>
        /// Test seam: where <see cref="EnsureCommonLibrariesAsync"/> reads its rows (null = the
        /// settings asset). <see cref="ResetForTests"/> points it at an empty list so a test never
        /// loads the host project's real libraries through its fake resolver; a
        /// <c>SubsystemRegistration</c> hook clears it again for a Play session that follows a test
        /// run without a domain reload.
        /// </summary>
        internal static Func<IReadOnlyList<IR.CommonLibraryEntry>> CommonLibrariesForTests;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCommonsStatics()
        {
            CommonLibrariesForTests = null;
            _ensuringCommons = false;
            _commonsWaiters = null;
        }

        /// <summary>The declared rows as import refs: blank src rows dropped, whitespace trimmed, blank as = no namespace.</summary>
        private static List<IR.ImportRef> ConfiguredCommonLibraries()
        {
            var rows = CommonLibrariesForTests != null
                ? CommonLibrariesForTests()
                : PromptUGUISettings.Instance?.commonLibraries;
            var refs = new List<IR.ImportRef>();
            if (rows == null) return refs;
            foreach (var row in rows)
            {
                if (row == null || row.IsBlank) continue;
                refs.Add(row.ToImportRef());
            }
            return refs;
        }

        /// <summary>
        /// Loads every common library declared in <see cref="PromptUGUISettings.commonLibraries"/>
        /// that is not in the commons pool yet, in declared order — each exactly as a
        /// <c>LoadCommonLibraryAsync(src, as)</c> call would. Idempotent: a second call with nothing
        /// new to load returns synchronously without touching the resolver, and concurrent callers
        /// wait on the one load in flight (and share its exception). <see cref="LoadDocumentAsync"/>,
        /// the modal loader and <see cref="ReloadAsync"/> call this first, so a host never has to;
        /// call it explicitly to warm the themes up before the first Screen, or right after
        /// <see cref="UnloadAll"/>.
        ///
        /// <para>A failing entry throws (unreadable src, parse error, name conflict, a
        /// <c>&lt;Screen&gt;</c> in a library); the entries before it stay loaded, the ones after are
        /// not attempted, and the next call resumes at the failed one. With no entries declared there
        /// is nothing to do and no resolver is required.</para>
        /// </summary>
        public static async UnityEngine.Awaitable EnsureCommonLibrariesAsync()
        {
            var entries = ConfiguredCommonLibraries();
            var pending = false;
            foreach (var e in entries)
                if (!_depGraph.IsCommons(e.Src)) { pending = true; break; }
            if (!pending) return;

            if (_ensuringCommons)
            {
                var waiter = new UnityEngine.AwaitableCompletionSource();
                (_commonsWaiters ??= new System.Collections.Generic.List<UnityEngine.AwaitableCompletionSource>()).Add(waiter);
                await waiter.Awaitable;
                return;
            }

            if (SourceResolver == null)
                throw new System.InvalidOperationException(
                    "UI.SourceResolver must be set before the common libraries listed in " +
                    "PromptUGUISettings can be loaded (EnsureCommonLibrariesAsync / LoadDocumentAsync)");

            _ensuringCommons = true;
            try
            {
                foreach (var e in entries)
                {
                    if (_depGraph.IsCommons(e.Src)) continue;
                    await LoadCommonLibraryAsyncInternal(e.Src, e.Namespace, isReload: false);
                }
            }
            catch (Exception ex)
            {
                _ensuringCommons = false;
                ReleaseCommonsWaiters(ex);
                throw;
            }
            // The flag comes down BEFORE the waiters are released: their continuations run
            // synchronously, and one that unloads and ensures again (the UI Preview's injection
            // sequence) must find nothing in flight and start its own load — not park itself on a
            // waiter list that this call, already past its release, would never drain.
            _ensuringCommons = false;
            ReleaseCommonsWaiters(null);
        }

        private static void ReleaseCommonsWaiters(Exception error)
        {
            var waiters = _commonsWaiters;
            _commonsWaiters = null;
            if (waiters == null) return;
            foreach (var w in waiters)
            {
                if (error == null) w.SetResult();
                else w.SetException(error);
            }
        }

        /// <summary>
        /// Loads one library into the commons pool under an optional namespace. Internal: the public
        /// way to declare a common library is <see cref="PromptUGUISettings.commonLibraries"/>, so
        /// that the Editor lint menu and the CLI see the same list the runtime loads.
        /// </summary>
        internal static UnityEngine.Awaitable LoadCommonLibraryAsync(string src, string @as = null) =>
            LoadCommonLibraryAsyncInternal(src, @as, isReload: false);

        private static async UnityEngine.Awaitable LoadCommonLibraryAsyncInternal(
            string src, string @as, bool isReload)
        {
            if (SourceResolver == null)
                throw new System.InvalidOperationException(
                    "UI.SourceResolver must be set before LoadCommonLibraryAsync");

            var loaded = await DocumentLoader.LoadParsedAsync(src, CachedFetch, allowScreens: false);

            // Namespace rebase + conflict + OriginSrc stamp: one implementation, shared with the lint
            // front ends so a library folds in identically there (spec §4.6).
            PromptUGUI.Template.DocumentAssembler.AddCommonLibrary(
                loaded, @as, src, _commonsPool, _commonsStyles);

            // Register or replace <Theme> blocks. On first load, Register is used
            // (adds / replaces per (name, src), throws on cross-src duplicate;
            // Theme.Changed only when the current theme's chain really changed).
            // On reload, everything previously from this src is dropped first via
            // ReplaceFromSrc so a deleted theme disappears and Changed always fires
            // for the current theme.
            if (isReload)
                ReplaceThemesAndNotify(loaded);
            else
                RegisterThemesAndAutoSet(loaded);
            WarnIfPendingThemeUnloaded();

            _depGraph.CommonsSources[src] = @as;
            _depGraph.SrcToDeps[src] = new System.Collections.Generic.HashSet<string>(loaded.AllSrcs);
        }

        /// <summary>
        /// Re-reads one loaded common library (hot reload) and reloads every Screen. It goes back in
        /// under the namespace it was loaded with; a failed re-read restores the previous pool.
        /// </summary>
        public static async UnityEngine.Awaitable ReloadCommonLibraryAsync(string src)
        {
            if (!_depGraph.CommonsSources.TryGetValue(src, out var ns))
                throw new System.InvalidOperationException(
                    $"src='{src}' is not a registered common library");

            if (SourceResolver == null)
                throw new System.InvalidOperationException(
                    "UI.SourceResolver must be set before ReloadCommonLibraryAsync");

            var stashed = new System.Collections.Generic.List<
                System.Collections.Generic.KeyValuePair<TemplateKey, IR.TemplateDef>>();
            foreach (var kv in _commonsPool)
                if (kv.Value.OriginSrc == src) stashed.Add(kv);
            foreach (var kv in stashed) _commonsPool.Remove(kv.Key);

            var stashedStyles = new System.Collections.Generic.List<
                System.Collections.Generic.KeyValuePair<StyleKey, IR.StyleDef>>();
            foreach (var kv in _commonsStyles)
                if (kv.Value.OriginSrc == src) stashedStyles.Add(kv);
            foreach (var kv in stashedStyles) _commonsStyles.Remove(kv.Key);

            var prevDeps = _depGraph.SrcToDeps.TryGetValue(src, out var d)
                ? new System.Collections.Generic.HashSet<string>(d) : null;
            _depGraph.CommonsSources.Remove(src);
            _depGraph.SrcToDeps.Remove(src);
            InvalidateClosure(src, prevDeps);   // reload = 重读整个闭包（同 ReloadAsync）

            try
            {
                await LoadCommonLibraryAsyncInternal(src, ns, isReload: true);
            }
            catch
            {
                foreach (var kv in stashed) _commonsPool[kv.Key] = kv.Value;
                foreach (var kv in stashedStyles) _commonsStyles[kv.Key] = kv.Value;
                _depGraph.CommonsSources[src] = ns;
                if (prevDeps != null) _depGraph.SrcToDeps[src] = prevDeps;
                throw;
            }

            var names = new System.Collections.Generic.List<string>(_depGraph.ScreenDeps.Keys);
            foreach (var name in names) await ReloadAsync(name);
        }

        public static Screen Open(string screenName) => OpenCore(screenName, ScreenSfxRole.Screen, cue: true);

        /// <summary>
        /// <see cref="Open"/> with the Screen's sound-cue role (spec 2026-11-23-ui-sfx-cues §7.10). An opener that puts the
        /// Screen on a layer first (the Router) passes <paramref name="cue"/> false and raises the open cue itself, after
        /// the layer. A Screen already open is returned as it is: no second open.
        /// </summary>
        internal static Screen OpenCore(string screenName, ScreenSfxRole role, bool cue)
        {
            if (_open.TryGetValue(screenName, out var existing)) return existing;
            if (!_docs.TryGetValue(screenName, out var def))
                throw new System.InvalidOperationException(
                    $"Screen '{screenName}' not loaded; call LoadDocument first");

            var inst = new ScreenInstantiator(Registry, VariantStore);
            var screen = new Screen(def, inst, Registry, VariantStore);
            // 直接关掉(screen.Close / CloseAsync / Dispose)或 root 被外部销毁(场景重载)时把本 Screen 从 _open
            // 注销,避免 _open 残留已死的 Screen(下次 Open 同名会返回死 Screen)以及静态事件对它的强引用泄漏。
            screen.OnLeftOpen = (s, rootDestroyed) => OnScreenLeftOpen(screenName, s, rootDestroyed, dialog: false);
            // 在 Open() 之前登记到 _open，让 controls 在 OnAttached / setter 阶段
            // 通过 UI.OwnerScreenOf 反查到本 Screen（例如 Toggle.Group 的 Group 解析）。
            _open[screenName] = screen;
            try
            {
                screen.Open();
            }
            catch
            {
                _open.Remove(screenName);
                throw;
            }
            screen.SfxRole = role;
            if (cue) screen.RaiseSfxOpen();
            return screen;
        }

        // Screens between Begin and their destroy body (spec 2026-09-16-close-transition §5.4).
        // They left _open at Begin — UI.Get returns null, the name is free to reopen — but stay
        // reachable for OwnerScreenOf so the controls inside a ghost keep their owner.
        private static readonly System.Collections.Generic.HashSet<Screen> _closing = new();
        internal static int ClosingCountForTests => _closing.Count;

        /// <summary>
        /// Begins closing <paramref name="screenName"/>. Returns at once: a Screen with no exit
        /// animation is destroyed on this frame, one with an exit (<c>on="close"</c> /
        /// <c>reverse-on="close"</c>) lives on as a non-interactive ghost until it finishes.
        /// <see cref="Get"/> returns null from here on either way. No-op for unknown names.
        /// </summary>
        public static void Close(string screenName)
        {
            if (_open.TryGetValue(screenName, out var s)) BeginClose(screenName, s);
        }

        /// <summary><see cref="Close"/>, completing once the GameObjects are destroyed.</summary>
        public static UnityEngine.Awaitable CloseAsync(string screenName)
        {
            if (!_open.TryGetValue(screenName, out var s)) return AwaitableHelpers.Completed();
            _open.Remove(screenName);
            TrackClosing(s);
            return s.CloseAsync();
        }

        /// <summary>Destroys now, playing no exit: teardown, hot reload, a host going away.</summary>
        internal static void CloseImmediate(string screenName)
        {
            if (!_open.TryGetValue(screenName, out var s)) return;
            _open.Remove(screenName);
            s.CloseImmediate();
        }

        private static void BeginClose(string key, Screen s)
        {
            _open.Remove(key);
            TrackClosing(s);
            s.Close();
        }

        private static void TrackClosing(Screen s)
        {
            s.OnClosed = sc => _closing.Remove(sc);
            _closing.Add(s);   // removed again by OnClosed — synchronously when there is no exit
        }

        // Every Screen the destroy loops must reach: the open ones and the ghosts. Snapshotted,
        // because OnClosing hooks may open or close Screens while we iterate.
        private static System.Collections.Generic.List<Screen> SnapshotAllScreens()
        {
            var all = new System.Collections.Generic.List<Screen>(_open.Count + _closing.Count);
            all.AddRange(_open.Values);
            all.AddRange(_closing);
            return all;
        }

        // 仅当当前登记的仍是它本身才摘,避免误删一个已用同名 key 重新 Open 的新 Screen。
        private static bool RemoveFromOpenIfSame(string key, Screen screen)
        {
            if (!_open.TryGetValue(key, out var current) || !ReferenceEquals(current, screen)) return false;
            _open.Remove(key);
            return true;
        }

        // Teardown closes everything while it is still in _open; what a direct close would set off does not apply.
        private static bool _tearingDown;

        /// <summary>
        /// A Screen stopped being open by a path that did not go through <c>UI</c> (spec 2026-11-23-close-reliability §3):
        /// <c>screen.Close()</c> / <c>CloseAsync()</c> / <c>Dispose()</c>, or its root destroyed under us. It leaves
        /// <c>_open</c> like one closed through <see cref="Close"/>: a ghost playing its exit stays in the closing set, so
        /// its controls still find their Screen. A dialog settles and leaves the dialog stack; a routed page warns. UI's own
        /// paths take the Screen out of <c>_open</c> first, which makes this a no-op for them.
        /// </summary>
        private static void OnScreenLeftOpen(string key, Screen s, bool rootDestroyed, bool dialog)
        {
            if (_tearingDown || !RemoveFromOpenIfSame(key, s)) return;
            TrackClosing(s);   // OnClosed takes it out again once the destroy body ran — at once when there is no exit
            if (dialog) Modal.OnScreenClosedOutside(s);
            else if (!rootDestroyed) Router.WarnIfRouted(key, s);
        }

        private static int _modalInstanceSeq;

        /// <summary>
        /// modal / overlay 专用:从已加载的 _docs 实例化一份 Screen,登记进 _open
        /// 用唯一 key(`{docName}#m{n}`),使同一份 XML 可叠多份实例。
        /// 普通 Screen 仍走 Open(name)。
        /// </summary>
        internal static (Screen screen, string key) OpenModalScreen(string docName)
        {
            if (!_docs.TryGetValue(docName, out var def))
                throw new System.InvalidOperationException(
                    $"Modal screen '{docName}' not loaded; call LoadDocument first");
            var key = docName + "#m" + (++_modalInstanceSeq);
            var inst = new ScreenInstantiator(Registry, VariantStore);
            var screen = new Screen(def, inst, Registry, VariantStore);
            screen.OnLeftOpen = (s, rootDestroyed) => OnScreenLeftOpen(key, s, rootDestroyed, dialog: true);
            _open[key] = screen;                 // Open() 前登记,让 OwnerScreenOf 反查得到
            try { screen.Open(); }
            catch { _open.Remove(key); throw; }
            return (screen, key);
        }

        internal static void CloseModalScreen(string key) => Close(key);

        public static Screen Get(string screenName) =>
            _open.TryGetValue(screenName, out var s) ? s : null;

        /// <summary>
        /// 解析 "&lt;screenName&gt;/&lt;idPath&gt;" → 控件 RectTransform。screen 名按 _open 实际注册键
        /// 做"最长前缀匹配"（screen 名本身可含斜杠，故不能数斜杠），其后 / 起为 id-path。
        /// idPath 为空 → 该 Screen root。任一步未命中 → false（Toast 控件定位据此退回默认位）。
        /// </summary>
        internal static bool TryResolvePath(string path, out UnityEngine.RectTransform rect)
            => TryResolvePath(path, out _, out rect);

        /// <summary>同 TryResolvePath，但回传 IControl（path==screen 名时 control=null、rect=root）。</summary>
        internal static bool TryResolvePath(string path, out PromptUGUI.Controls.IControl control,
            out UnityEngine.RectTransform rect)
        {
            control = null; rect = null;
            if (string.IsNullOrEmpty(path)) return false;

            string bestKey = null;
            foreach (var key in _open.Keys)
            {
                bool match = path == key
                    || path.StartsWith(key + "/", System.StringComparison.Ordinal);
                if (match && (bestKey == null || key.Length > bestKey.Length))
                    bestKey = key;
            }
            if (bestKey == null) return false;

            var screen = _open[bestKey];
            if (path.Length == bestKey.Length)   // path == screen 名，无 id-path → root
            {
                rect = screen.RootGameObject.GetComponent<UnityEngine.RectTransform>();
                return rect != null;
            }

            string idPath = path.Substring(bestKey.Length + 1);
            try
            {
                control = screen.Get(idPath);
                rect = control?.RectTransform;
                return rect != null;
            }
            catch (System.Collections.Generic.KeyNotFoundException) { return false; }
        }

        /// <summary>
        /// Clears all commons-pool entries and dep-graph commons sources.
        /// Loaded Screens, depGraph.ScreenDeps, SourceResolver, Registry are preserved.
        /// Use when re-bootstrapping commons (e.g., to swap as= namespace).
        /// </summary>
        public static void UnloadAllCommonLibraries()
        {
            _commonsPool.Clear();
            _commonsStyles.Clear();
            _depGraph.CommonsSources.Clear();
            // Remove commons srcs from _srcToDeps; leave screen-related entries intact.
            var commonsSrcs = new System.Collections.Generic.List<string>();
            foreach (var src in _depGraph.SrcToDeps.Keys)
            {
                var stillUsedByScreen = false;
                foreach (var sd in _depGraph.ScreenDeps.Values)
                {
                    if (sd.AllDeps.Contains(src)) { stillUsedByScreen = true; break; }
                }
                if (!stillUsedByScreen) commonsSrcs.Add(src);
            }
            foreach (var s in commonsSrcs)
            {
                // unload = 忘掉：连它们的源缓存一起摘，下一次 LoadCommonLibraryAsync 重读
                if (_depGraph.SrcToDeps.TryGetValue(s, out var deps)) InvalidateClosure(s, deps);
                _depGraph.SrcToDeps.Remove(s);
            }
        }

        /// <summary>
        /// 组合给 <see cref="DocumentLoader"/> 的取源函数：经 <see cref="SourceResolver"/> 的 src 一律过
        /// <see cref="DocumentCache"/>。resolver 在取源那一刻读取（不是组合时），所以宿主换 resolver 后
        /// 进行中的 Load 不受影响、下一次取源用新的。
        /// </summary>
        private static UnityEngine.Awaitable<IR.UIDocument> CachedFetch(string src) =>
            DocumentCache.GetOrFetchAsync(src, SourceResolver);

        private static void InvalidateClosure(string entrySrc, System.Collections.Generic.IEnumerable<string> deps)
        {
            DocumentCache.Invalidate(entrySrc);
            if (deps == null) return;
            foreach (var s in deps) DocumentCache.Invalidate(s);
        }

        /// <summary>
        /// Clears all loaded state — commons + Screens + open + dep graph + source cache (DocumentCache).
        /// Preserves SourceResolver, HotReload.AssetPathToSrc (Editor), and Registry.
        /// </summary>
        public static void UnloadAll()
        {
            _loadGeneration++;
            Router.CancelAllForTeardown();
            Modal.CancelAllForTeardown();
            Modals.LoadingOverlay.CancelAllForTeardown();
            Toasts.ToastOverlay.CancelAllForTeardown();
            Tutorial.CancelAllForTeardown();
            Modals.ModalDocCache.Clear();
            _tearingDown = true;
            try { foreach (var s in SnapshotAllScreens()) s.CloseImmediate(); }
            finally { _tearingDown = false; }
            _open.Clear();
            _closing.Clear();
            _docs.Clear();
            _commonsPool.Clear();
            _commonsStyles.Clear();
            _depGraph.Clear();
            // 源缓存跟着 loaded state 走：切场景 / Play→Stop→Play（[OnEnteringPlayMode] 也走这里）后重读
            DocumentCache.Clear();
            // Last: the code those dialogs' awaits resume finds a UI that is torn down, not half of one
            // (spec 2026-12-12-modal-settle-after-close §4.2).
            Modal.SettleTornDown();
        }

        internal static void NotifyVariantChangedForReSolve() =>
            VariantStore.NotifyChangedInternal();

        /// <summary>测试与 ScrollList 用：取已加载的 ScreenDef（含 Templates）。</summary>
        internal static IR.ScreenDef GetScreenDef(string screenName) =>
            _docs.TryGetValue(screenName, out var d) ? d : null;

        /// <summary>测试与 ScrollList 用：拿到一个共享的 ScreenInstantiator（按需 new 一个新的）。</summary>
        internal static ScreenInstantiator GetInstantiator() =>
            new(Registry, VariantStore);

        /// <summary>
        /// 通过 Control 的 GameObject transform 沿树向上找到所属 Screen。
        /// 用于 Toggle / ScrollList 等需要在 attribute setter 里触达 Screen 级 state 的控件。
        /// </summary>
        internal static Screen OwnerScreenOf(Controls.IControl control)
        {
            if (control?.GameObject == null) return null;
            var t = control.GameObject.transform;
            while (t != null)
            {
                var go = t.gameObject;
                foreach (var s in _open.Values)
                {
                    if (s.RootGameObject == go) return s;
                }
                foreach (var s in _closing)
                {
                    if (s.RootGameObject == go) return s;
                }
                t = t.parent;
            }
            return null;
        }

        /// <summary>
        /// Parses a raw color string (hex, named, or "top,bottom" gradient) from a
        /// <c>&lt;Color value="…"/&gt;</c> attribute into a <see cref="ColorSpec"/>.
        /// Called from both <see cref="RegisterThemesAndAutoSet"/> and
        /// <see cref="ReplaceThemesAndNotify"/> so the two theme-registration paths
        /// share identical parsing logic and can't silently diverge.
        /// </summary>
        private static ColorSpec ParseThemeColor(string raw)
        {
            Parser.ColorParser.TrySplitGradient(raw, out var parts, out _);
            var colours = new UnityEngine.Color[parts.Count];
            for (var i = 0; i < colours.Length; i++)
                UnityEngine.ColorUtility.TryParseHtmlString(parts.Colours[i], out colours[i]);
            if (!parts.IsGradient) return ColorSpec.Solid(colours[0]);
            return ColorSpec.Gradient(parts.Direction, colours, parts.EffectiveStops(), parts.CurveExponents());
        }

        /// <summary>
        /// Shared helper: parse colors from <paramref name="loaded"/>.Themes,
        /// register each into <see cref="ThemeStore"/>, resolve base-chains, and
        /// auto-select when exactly one theme is available. Called from both
        /// <see cref="LoadCommonLibraryAsync"/> and <see cref="LoadDocumentAsync"/>
        /// so that &lt;Theme&gt; blocks work regardless of which file they live in.
        /// </summary>
        private static void RegisterThemesAndAutoSet(LoadedDoc loaded)
        {
            var current = Theme.Current;
            var wasResolvable = current != null
                && System.Linq.Enumerable.Contains(ThemeStore.Instance.Available, current);
            // 这次加载新增 / 替换了哪些主题块（同 src 同一个解析块实例 = Unchanged，不算）
            var touched = new System.Collections.Generic.HashSet<string>();
            foreach (var (theme, themeSrc) in loaded.Themes)
            {
                var colors = new System.Collections.Generic.Dictionary<string, ColorSpec>(
                    theme.Colors.Count);
                foreach (var ce in theme.Colors)
                    colors[ce.Name] = ParseThemeColor(ce.Value);
                var outcome = ThemeStore.Instance.Register(
                    theme.Name, theme.BaseName, colors, theme.Styles, themeSrc, theme);
                if (outcome != ThemeStore.RegisterOutcome.Unchanged) touched.Add(theme.Name);
            }
            ThemeStore.Instance.ResolveBases();

            // Three paths to drive Theme.Changed after this load:
            //   1. Single-theme auto-select (Current was null, exactly one theme
            //      registered → AutoSet picks it and fires Changed).
            //   2. Order-independent pre-Set: user called Theme.Set("dark")
            //      before this load completed and this load is what makes it
            //      resolvable → fire Changed so open Screens repaint via the
            //      soft-fail (white) → real-color transition. A pre-Set name that
            //      STILL isn't registered keeps soft-failing until the user Sets a
            //      valid name; nothing to repaint yet.
            //   3. A block on the current theme's base chain was added or
            //      replaced (new parse of the same src after UnloadAll /
            //      invalidation; an ancestor re-registered from another src) —
            //      the current theme resolves differently now.
            // Anything else — a document with no <Theme>, or one whose <Theme>
            // is the very same parsed block already registered (DocumentCache
            // hit) — changes nothing and must NOT broadcast: every open Screen
            // ReSolves on Theme.Changed, which used to cost the host ~40 ms per
            // document load with a big HUD open. 2026-09-14 document-load spec §6.
            Theme.AutoSetIfSingleAvailable();
            if (current == null || Theme.Current != current) return;

            var raise = !wasResolvable
                && System.Linq.Enumerable.Contains(ThemeStore.Instance.Available, current);
            if (!raise)
            {
                foreach (var name in ThemeStore.Instance.ChainOf(current))
                {
                    if (!touched.Contains(name)) continue;
                    raise = true;
                    break;
                }
            }
            if (raise) Theme.RaiseChangedIfCurrent(current);
        }

        /// <summary>
        /// Called from the boot loader paths after register/replace finishes.
        /// If <see cref="Theme.Current"/> points at a theme name nobody actually
        /// loaded, log a one-line warning so authors don't get stuck wondering
        /// why their pre-<see cref="Theme.Set"/> never produced colors.
        /// </summary>
        private static void WarnIfPendingThemeUnloaded()
        {
            var current = Theme.Current;
            if (current == null) return;
            if (System.Linq.Enumerable.Contains(ThemeStore.Instance.Available, current))
                return;
            UnityEngine.Debug.LogWarning(
                $"UI.Theme.Current is '{current}' but that theme is not registered " +
                $"(no <Theme name=\"{current}\"> was loaded by the time " +
                "LoadCommonLibraryAsync completed). Typo, missing source file, " +
                "or load not yet finished?");
        }

        /// <summary>
        /// Hot-reload sibling of <see cref="RegisterThemesAndAutoSet"/>: groups
        /// themes by their originating src and routes each group through
        /// <see cref="ThemeStore.ReplaceFromSrc"/> so everything previously from that
        /// src is dropped first (a theme deleted from the edited XML disappears; Register
        /// alone only adds / replaces). After replacement, fires <see cref="Theme.Changed"/>
        /// for the current theme if it was among the replaced ones so all open
        /// Screens re-color via <see cref="Screen.ReSolve"/>. Theme.Current is
        /// preserved (no AutoSetIfSingleAvailable on reload).
        /// </summary>
        private static void ReplaceThemesAndNotify(LoadedDoc loaded)
        {
            // Group themes by their originating src so ReplaceFromSrc gets a
            // per-src complete replacement (any theme deleted from the new XML
            // for that src will correctly disappear from the store too).
            var bySrc = new System.Collections.Generic.Dictionary<
                string,
                System.Collections.Generic.List<(string name, string baseName,
                    System.Collections.Generic.IReadOnlyDictionary<string, ColorSpec> colors,
                    System.Collections.Generic.IReadOnlyDictionary<string, IR.StyleDef> styles)>>();
            foreach (var (theme, themeSrc) in loaded.Themes)
            {
                var colors = new System.Collections.Generic.Dictionary<string, ColorSpec>(
                    theme.Colors.Count);
                foreach (var ce in theme.Colors)
                    colors[ce.Name] = ParseThemeColor(ce.Value);
                if (!bySrc.TryGetValue(themeSrc, out var list))
                    bySrc[themeSrc] = list = new();
                list.Add((theme.Name, theme.BaseName, colors, theme.Styles));
            }
            foreach (var kv in bySrc)
                ThemeStore.Instance.ReplaceFromSrc(kv.Key, kv.Value);

            // Re-emit Changed for the current theme if any of the replaced themes
            // are it. Open Screens are subscribed to Theme.Changed and will ReSolve.
            if (Theme.Current != null)
            {
                foreach (var list in bySrc.Values)
                {
                    foreach (var (themeName, _, _, _) in list)
                    {
                        if (themeName == Theme.Current)
                        {
                            Theme.RaiseChangedIfCurrent(Theme.Current);
                            return;
                        }
                    }
                }
            }
        }

        // ResetForTests 末尾触发；let helpers (e.g. AddressableSpriteResolverHelper)
        // 释放 Addressables 句柄等外部资源。订阅者必须在 ResetForTests 自身把状态
        // 清空之后再跑，所以 Invoke 放在方法尾部。
        public static event System.Action OnReset;

        // 仅测试使用
        internal static void ResetForTests()
        {
            _loadGeneration++;
            ShowPreviewContent = false;
            Screen.ApplyOnActiveTreeForTests = false;
            Locale.ResetForTestsInternal();
            Orientation.ResetForTestsInternal();
            Theme.ResetForTestsInternal();
            Markdown.ResetForTestsInternal();
            Internal.SpriteRenderHints.Clear();
            Controls.Internal.ProceduralBuilders.ResetDefaultSpriteCacheForTests();
            TranslationStore.Instance.UnloadAll();
            Router.ResetForTestsInternal();
            Tutorial.ResetForTestsInternal();
            Navigation.ResetForTestsInternal();
            // Before any Screen is torn down: a live drag puts its source back first.
            Controls.Internal.DragSession.ResetForTests();
            // Likewise silent: a hold in progress must not report its end from the teardown below.
            Controls.Internal.HoldRegistry.ResetForTests();
            Controls.Internal.PopupChain.ResetForTests();
            Controls.Internal.PopupCore.ResetDepthWarningForTests();
            Controls.Internal.OutsidePressProbe.ResetForTests();
            ScreenInstantiator.ResetBuildForTests();
            Controls.Internal.PuiDropdown.ResetForTests();
            Controls.Internal.PopupBounds.ResetForTests();
            EscapeChain.ResetForTests();
            Modal.CancelAllForTeardown();
            Modal.OnTakeOffForTests = null;
            Modals.ModalTokenRegistrations.Live = 0;
            Modals.LoadingOverlay.CancelAllForTeardown();
            Toasts.ToastOverlay.CancelAllForTeardown();
            Modals.ModalDocCache.Clear();
            _tearingDown = true;
            try { foreach (var s in SnapshotAllScreens()) s.CloseImmediate(); }
            finally { _tearingDown = false; }
            _open.Clear();
            _closing.Clear();
            Sfx.ResetForTestsInternal();
            _modalInstanceSeq = 0;
            _docs.Clear();
            VariantStore.Reset();
            Registry = CreateRegistryWithBuiltins();
            _commonsPool.Clear();
            _commonsStyles.Clear();
            // After the _open loop above: closing Screens destroys their panels, which is what
            // decrements the glass panel count — resetting before that would leave it negative.
            GlassRuntime.ResetForTestsInternal();
            Controls.Internal.ProceduralMaterialCache.ResetForTests();
            Controls.Internal.HazeClock.ResetForTests();
            Controls.Internal.CooldownClock.ResetForTests();
            Controls.Internal.FxMaterialCache.ResetForTests();
            Controls.Internal.FxImage.ResetDiagnostics();
            Controls.Internal.ImageFxApplier.ResetDiagnostics();
            _depGraph.Clear();
            DocumentCache.Clear();
            PromptUGUISettings.ResetInstanceCache();
            // Never the host project's real common libraries: a test's fake resolver could not serve
            // them. Tests that want commons assign their own rows (spec §4.5).
            CommonLibrariesForTests = () => System.Array.Empty<IR.CommonLibraryEntry>();
            _ensuringCommons = false;
            _commonsWaiters = null;
            SourceResolver = null;
            SpriteResolver = null;
            LoadedSpriteSetNames.Clear();
            _spriteResolverLoadCount = 0;
            ClearRuntimeRegistrations();
            PoResolver = null;
            CanvasConfigurator = null;
            DefaultScaleMode = ScaleMode.Auto;
            MinPixelScale = 0f;
            PixelScalePowerOfTwo = false;
            CanvasSizeOverride = null;
#if UNITY_EDITOR
            HotReload.AssetPathToSrc = null;
            HotReload.SpriteResolverRebuilder = null;
            HotReload.Enabled = true;
#endif
            OnReset?.Invoke();
            // Last, like UnloadAll (spec 2026-12-12-modal-settle-after-close §4.2).
            Modal.SettleTornDown();
        }

        private static ControlRegistry CreateRegistryWithBuiltins()
        {
            var r = new ControlRegistry();
            BuiltinPrimitives.Register(r);
            return r;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(
            UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoInitializeLocale() => Locale.InitializeIfNeeded();

#if UNITY_6000_5_OR_NEWER
        // Clears stale Screens/docs/commons/dep-graph that survive Play→Stop→Play
        // when "Reload Domain" is disabled in Enter Play Mode Options. SourceResolver,
        // SpriteResolver and Registry (with built-ins) are intentionally preserved.
        // Runtime sprite sets, .po catalogs, Router routes / guards and gamepad
        // navigation are Play-session state (set up by game code at boot), unlike the
        // resolvers: cleared too, so a second session can set them up again
        // (ClearRuntimeRegistrations).
        [UnityEngine.OnEnteringPlayMode]
        private static void OnEnteringPlayMode()
        {
            UnloadAll();
            ClearRuntimeRegistrations();
            // A UI Preview session turns it on for itself; an ordinary Play must not inherit it.
            ShowPreviewContent = false;
        }

        // Symmetric cleanup on play exit. Without this, Screens whose GameObjects
        // Unity tears down still sit in _open; later Editor work (e.g. icon sync's
        // ReSolve broadcast) walks them and hits destroyed RectTransforms.
        [UnityEngine.OnExitingPlayMode]
        private static void OnExitingPlayMode()
        {
            UnloadAll();
            ClearRuntimeRegistrations();
        }

        // Test seam for the [OnEnteringPlayMode] handler above.
        internal static void OnEnteringPlayModeForTests() => OnEnteringPlayMode();
#endif

#if UNITY_EDITOR
        [NoAutoStaticsCleanup]
        public static class HotReload
        {
            public static System.Func<string, string> AssetPathToSrc { get; set; }
            public static bool Enabled { get; set; } = true;

            public static void NotifyAssetChanged(string assetPath)
            {
                if (!Enabled || AssetPathToSrc == null) return;
                var src = AssetPathToSrc(assetPath);
                if (string.IsNullOrEmpty(src)) return;

                // 文件变了就不能再从缓存给——无论有没有 Screen 依赖它（模态框的 Import 不入 dep graph，
                // 宿主的预览工具也可能之后自己重新 Load）
                DocumentCache.Invalidate(src);

                if (_depGraph.IsCommons(src))
                {
                    _ = ReloadCommonLibraryAsyncLogged(src);
                    return;
                }

                var affected = new System.Collections.Generic.List<string>();
                foreach (var name in _depGraph.ScreensDependingOn(src))
                    affected.Add(name);
                foreach (var name in affected) _ = ReloadAsyncLogged(name);
            }

            private static async UnityEngine.Awaitable ReloadAsyncLogged(string screenName)
            {
                try { await ReloadAsync(screenName); }
                catch (System.Exception e)
                {
                    UnityEngine.Debug.LogError(
                        $"[PromptUGUI] hot reload failed for screen '{screenName}': {e}");
                }
            }

            private static async UnityEngine.Awaitable ReloadCommonLibraryAsyncLogged(string src)
            {
                try { await ReloadCommonLibraryAsync(src); }
                catch (System.Exception e)
                {
                    UnityEngine.Debug.LogError(
                        $"[PromptUGUI] hot reload commons failed for src '{src}': {e}");
                }
            }

            public static System.Action SpriteResolverRebuilder { get; set; }

            public static void NotifySpriteAssetsChanged()
            {
                if (!Enabled) return;
                SpriteResolverRebuilder?.Invoke();
                foreach (var s in _open.Values) s.ReSolve();
            }
        }
#endif
    }
}
