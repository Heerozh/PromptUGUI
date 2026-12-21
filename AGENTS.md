# AGENTS.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What This Is

PromptUGUI is a Unity 6+ UPM package that translates compact `.ui.xml` files into runtime uGUI hierarchies. Target use case: games that ship PC widescreen and mobile portrait from one description, with fully theme-swappable skins. Supports both **procedural high-definition surfaces** (the `<Style>`/`<Theme>` primitives drive SDF fills, glass, shaped corners and decorations — no textures required); **sprite-based aesthetics** such as pixel art (`.pxl`).

The library is **content-agnostic at runtime**: it never reads the filesystem itself. Callers register a `Func<string, Awaitable<string>> SourceResolver` that maps an opaque `src` key to XML content; how the user obtains that content (Resources, Addressables, custom paths) is their concern. Built-in helpers: `UI.UseResourcesResolver(rootPath)` and (when `com.unity.addressables` ≥ 1.0 is installed) `UI.UseAddressableResolver()`.

请始终**使用中文回答** 特别是在执行 superpowers:brainstorming 或 superpowers:writing-plans 时，请依旧使用中文。

## Canonical Design Sources

`docs~/superpowers/specs/2026-05-07-promptugui-description-language-design.md` is the master spec for the description language and C# API. Per-milestone specs and plans live alongside it. Always read the master spec before changing public API or XML semantics — section numbers (e.g. "spec §7.6") are referenced throughout the codebase and PR descriptions.

The LLM-facing authoring guide is split into three skills under `.claude/skills/`. **Any functional change or addition must be reflected in the relevant skill(s) in the same PR (in english).**

- `authoring-promptugui-xml/SKILL.md` — XML markup: built-in tag catalog, common attributes, anchor / size / margin / layout groups / Image fit / mask / Canvas-scaler / Variant / Template / Import / `if=` / `<Icon>` tag / i18n markup / Color tokens / XML parse errors. Per-control & per-feature deep dives live in `authoring-promptugui-xml/reference/*.md` (loaded on demand via pointers in the main doc): `animations.md` (`<Trigger>` / `<Animation>`), `states.md` (Btn/Tab/Toggle / suggestion-row state visuals — `*Color` / `*Modulate` / `<Show on="state-*">` / `pressedSprite` / `selectedSprite`), `navigation.md`, `controls-tabs.md`, `controls-collapsible.md`, `controls-carousel.md`, `controls-progress.md`, `controls-cooldown.md`, `controls-scrollbar.md`, `controls-table.md` (`<ScrollList>` table mode / `<Column>`), `controls-markdown.md`, `controls-suggestions.md`, `controls-popover.md`, `reorder.md`, `drag-drop.md` (`drag=` / `drop=` drag and drop), `virtualize.md`, `icons.md` (SpriteSet discovery & icon-name resolution), `glass.md`, `decor.md`, `haze.md`, `sfx.md` (`sfx=` UI sound cues), `hold.md` (`<Btn hold>` hold to confirm, `<Btn longPress>` long press).
- `scripting-promptugui-csharp/SKILL.md` — C# bridge: `UI.*`, `IScreen`, `IControl`, `ControlRegistry`, `Variants`, `[UIAttr]` / `[Bind]`, `BindItems` / `BindOptions`, Resources-backed icon / .po loading, `UI.CanvasConfigurator`.
- `using-promptugui-addressables/SKILL.md` — Addressables-backed loaders for `.ui.xml`, `.po`, and icon atlases (gated by `PROMPTUGUI_HAS_ADDRESSABLES`).

Triggers requiring a SKILL update (route to the relevant file):

- New / removed / renamed XML elements (e.g. adding a `<Toggle>` builtin, retiring `<Btn>`) → XML skill
- New / removed / renamed attributes on any built-in tag, including type changes → XML skill
- Changes to anchor / size / margin / Variant / Template / Import / `if=` semantics → XML skill
- Public C# API surface changes (anything callers touch: `UI.*`, `IScreen`, `IControl`, `ControlRegistry`, `Variants`, `[UIAttr]` / `[Bind]`) → C# skill (Addressables skill if the change is `PROMPTUGUI_HAS_ADDRESSABLES`-gated)
- Changes to the `id` path / scoping rules → both XML (declaration) and C# (`Get<T>` path) skills
- New / changed parser-time errors that authors will hit → XML skill
- Changes to a control / feature that has its own `reference/*.md` → edit **that file**, not (only) the main `SKILL.md`: `<Trigger>` / `<Animation>` → `reference/animations.md`; Btn/Tab/Toggle state visuals (`*Color` / `*Modulate` / `<Show on="state-*">` / `pressedSprite` / `selectedSprite`) → `reference/states.md`; `<TabBar>` / `<Tab>` / `<TabMenu>` → `reference/controls-tabs.md`; `<Collapsible>` / `<Header>` → `reference/controls-collapsible.md`; `<Pages>`（`selected` / 页规则 / `PUI-PAGES-*`）→ 主 `SKILL.md` 的 `### <Pages>` 小节（无 reference 文件），页内子视图配方在 `reference/controls-tabs.md`「Sub-views inside a page」; `<Carousel>` → `reference/controls-carousel.md`; `<Progress>` → `reference/controls-progress.md`; `<Cooldown>`（径向扫掠 / 环 / `cap`、时钟 `Start` / `OnReady`、`countdown`、就近解析、`PUI-CD-*`）→ `reference/controls-cooldown.md`（`ready` / `cooling` 在 `animations.md` 的 `on=` 表里也要同步，C# API 同时改 C# skill）; `<Scrollbar>`（`<ScrollList>` / `<Dropdown>` / `<Suggestions>` 的滚动条部件：`thickness` / `overlay` / `spacing` / `padding` / `handle*`，宿主认领与默认条）→ `reference/controls-scrollbar.md`; `<ScrollList>` 表格模式 / `<Column>`（列声明、行模板与格子、冻结 `frozenColumns`、`grow`、表头 `headerHeight`、横向滚动与锁轴、排序 `sort` / `sortBy`、`sort-*` 状态与默认箭头、成本、`PUI-TABLE-*`）→ `reference/controls-table.md`（`sort-*` 在 `animations.md` 的 `on=` 表与 `states.md` 也要同步；`axis` 与表格的两根条在 `controls-scrollbar.md`；`SortKey` / `SortBy` / `ClearSort` / `Sort` / `OnSortChanged` / `TableColumns` / `Column` 的 C# API 同时改 C# skill 的 **Tables** 小节与速查表）; `<Suggestions>`（`<InputField>` 的候选列表部件：属性 / 行模板与状态 / 键盘·手柄·指针 / 提交表 / 显示条件 / 定位 / `PUI-SUGGEST-*`）→ `reference/controls-suggestions.md`（行状态在 `states.md` 也要同步；`InputField.OnInput` / `submitIcon` / `Suggestions` 的 C# API 同时改 C# skill 的 Suggestions 小节与速查表）; `<Popover>`（属性 / 开合 / 关闭原因 / 定位与跟随 / 尺寸 / 焦点 / 嵌套 / 配方 / `PUI-POPOVER-*`）→ `reference/controls-popover.md`（`expand` / `collapse` 的源在 `animations.md` 的 `on=` 表、`<Show on="expand|collapse">` 在 `states.md` 也要同步；`Popover` 的 C# API 同时改 C# skill 的 Popover 小节与速查表）; `InputField.Insert` → C# skill（`OnInput` 段旁与速查表）; `<ScrollList>` 拖动排序（`reorder` / `reorderHold` / `reorderHandle` / `reorderDuration`、行内 `on="lift"` / `on="drop"` 挂钩、`OnReordered` 契约、取消规则）→ `reference/reorder.md`（`lift` / `drop` 在 `animations.md` 的 `on=` 表里也要同步）; 通用拖放（`drag` / `drop` / `dragHold` / `dragHandle` / `dragDuration`、手势与长按、原地抬层、武装 / 悬停 / 结算飞行、等确认、取消、跨 Screen、`PUI-DRAG-*` / `PUI-DROP-NO-SOURCE`）→ `reference/drag-drop.md`（`lift` / `drop` / `drop-*` / `receive` 在 `animations.md` 的 `on=` 表、`<Show>` 取值在 `states.md` 也要同步；`UI.Drag` / `DragData` / `CanDrop` / `OnDrop` / `DropEvent` 的 C# API 同时改 C# skill 的 **Drag and drop** 小节与速查表）; `<ScrollList>` 行虚拟化与贴底（`virtualize` / `stickToEnd`、虚拟网格（`virtualize` + `columns`）、`PUI-SCROLL-VIRTUAL-*`、锚点 / 粘边规则、虚拟模式下 bind 回调的契约）→ `reference/virtualize.md`，带 key 的 `BindItems` / `ScrollToStart` / `ScrollToEnd` / `ScrollToIndex` / `ScrollIntoView` / `IsAtEnd` / `OnAtEndChanged` / `ItemCount` 同时改 C# skill 的 **List / option push**; icon-name / SpriteSet discovery → `reference/icons.md`; glass fill (`glass` / `frost` / `depth` / `dispersion` / `lightAngle` / `lightIntensity` / `saturation` / `noise` / `weld`) → `reference/glass.md`；`<Decor>`（角/边装饰：`kind` / `at` / `extent` / `thickness` / `inset` / `offset` / `mirror`）→ `reference/decor.md`；噪声雾（`haze` / `hazeColor` / `hazeDensity` / `hazeDrift` / `hazeSpace`：覆盖率色阶、Canvas 空间采样与钉在面板上的 `self` 种子、时钟、玻璃上的叠层 / 焊接组排除）→ `reference/haze.md`；UI 音效钩子（`sfx=` 语法 / 动作表与默认键 `kind.action` / 查找链 / 只认用户操作的规则 / 模板·样式·主题·变体 / `<Screen>` 的 `screen` · `modal` 角色 / `PUI-SFX-*`）→ `reference/sfx.md`（各控件 reference 里的 **Sound cues** 小节、主 `SKILL.md` 的 `sfx` 通用属性行与 Btn / Toggle / Dropdown / Pages 的 Sound 句也要同步；`UI.Sfx.OnCue` / `SfxCue` / `Control.RaiseSfxCue` 的 C# API 同时改 C# skill 的 **UI sound cues** 小节与速查表；新的可交互控件要发 cue 时，`Core/Lint/SfxRules.cs` 的动作词表与 sfx.md 的动作表一起改）；`<Btn hold>` 长按确认与 `<Btn longPress>` 长按（`hold` / `holdColor` / `holdFill` / `holdShake` / `longPress`、阶段与结束原因、作废条件、缺省填充 / 抖动、`holding` / `hold-*` 触发、cue 配对、Submit 长按、与拖放 / 排序 / 列表推送的关系、`PUI-HOLD-*`）→ `reference/hold.md`（`holding` / `hold-*` 在 `animations.md` 的 `on=` 表、`<Show>` 取值与 Submit 长按的 Pressed 在 `states.md`、`hold` / `hold-done` / `hold-cancel` 在 `sfx.md` 的动作表、Submit 在 `navigation.md`、按钮让位在 `drag-drop.md` / `reorder.md`、推送作废在 `virtualize.md` 也要同步；`Btn.Hold` / `DefaultHold` / `OnHold` / `HoldProgress` / `LongPress` / `OnLongPress` / `UI.Navigation.SubmitHeldProbe` 的 C# API 同时改 C# skill 的 **Hold to confirm** 小节与速查表；`long-press` 在 `sfx.md` 的动作表）. Keep the main-doc primitive-catalog row + stub pointer in sync when attributes are added/removed.

Internal refactors, test-only changes, performance work, and Editor tooling that doesn't affect XML or the public API do **not** require a SKILL update.

## Project Layout

| Asmdef | Where | Compiled into Player? |
|---|---|---|
| `PromptUGUI.Runtime` | `Runtime/` | yes |
| `PromptUGUI.Editor` | `Editor/` | no (Editor-only) |
| `PromptUGUI.Tests.EditMode` | `Tests/EditMode/` | no |
| `PromptUGUI.Tests.EditorOnly` | `Tests/EditMode/Editor/` | no (tests for `PromptUGUI.Editor`) |
| `PromptUGUI.Tests.PlayMode` | `Tests/PlayMode/` | no |
| `PromptUGUI.Tests.Perf` | `Tests/Perf/` | no (EditMode benchmarks — kept out of the regression, run by test name) |
| `PromptUGUI.Tests.EditMode.Addressables` | `Tests/EditMode/Addressables/` | no (gated by `PROMPTUGUI_HAS_ADDRESSABLES`) |

`Editor/` extras worth knowing: `UiXmlLocator.cs` is the one Editor-side answer to "which file is this src / asset path" (Addressables address / GUID → asset path, Resources walk, `Packages/…` ↔ disk) — the lint menu (`UIXmlLintMenu.cs`) and the UI Preview share it; `Editor/Preview/` holds the Play-mode UI Preview tool (`UIPreview.cs` session + public statics, `UIPreviewOverlay.cs` IMGUI panel, `UIPreviewResolver.cs` / `UIPreviewRules.cs` pure logic, the built-in `UIPreview.unity`, the two settings singletons) — its component shell `UIPreviewHost` lives in `Runtime/Application/` under `#if UNITY_EDITOR` because Unity will not attach an Editor-assembly MonoBehaviour. Spec: `docs~/superpowers/specs/2026-09-18-ui-preview-tool-design.md`.

`UiXmlImporter.cs` imports every `.ui.xml` through `XmlCommentStripper.cs`: `TextAsset.text` has no comments, yet every element keeps its line, so runtime locations still match the source. It is an override of Unity's native `.xml` importer (the `PoFileImporter` arrangement), put on exactly the `*.ui.xml` files by `UiXmlImporterAssigner` — on import / rename, plus a sweep once per domain reload for files imported before it existed; the package's own `.ui.xml.meta` files carry the override. Editor tools that need the source as written (lint, i18n extraction, XSD, UI Preview) read the file from disk, not the TextAsset. Spec: `docs~/superpowers/specs/2026-09-27-ui-xml-comment-stripping-design.md`.

`Runtime/AssemblyInfo.cs` exposes internals to `PromptUGUI.Tests.EditMode`, `PromptUGUI.Tests.PlayMode`, `PromptUGUI.Tests.Perf`, `PromptUGUI.Editor`, and `PromptUGUI.Tests.EditMode.Addressables` via `InternalsVisibleTo`.

`Runtime/` is split into:
- `Core/IR/` — pure POCOs (`UIDocument`, `ScreenDef`, `TemplateDef`, `ElementNode`, `ImportRef`, `VariantBlock`, `AddDirective`, `StyleDef`, `ThemeBlock`) + 合并产物 `LoadedDoc` 与它的键 `TemplateKey` / `StyleKey`
- `Core/Parser/` — `UIDocumentParser` (XML → IR) + `ParseException`
- `Core/Template/` — `DocumentAssembler` (Import 闭包合并 → `LoadedDoc`) + `TemplateExpander` (inlines Template invocations；并为 `itemTemplate=` 预展开一份 per-Screen 的 `ScreenDef.Templates`) + `StyleMerger` (`class=` 属性包合并 + 切主题重算) + `ThemeStyleResolver` / `ThemeStyleApplier` + `Substitution` / `Truthy`
- `Core/Variants/` — `VariantResolver` (last-active-wins for `attr.var` overrides)
- `Core/Layout/` — `AnchorResolver` / `MarginResolver` / `SizeSpec`
- `Controls/` — built-in primitives (`Frame`, `Image`, `Text`, `VStack`, `HStack`, `Grid`, `Btn`) + the `Control` base class
- `Registry/` — `ControlRegistry` + `ControlMeta` (reflects `[UIAttr]` / `[Bind]`)
- `Application/` — `UI` static facade (loading/lifecycle), `Screen`, `ScreenInstantiator`, `DocumentLoader`, `DepGraph`, `VariantStore`, `BuiltinPrimitives`

**Core 的 CLI 编译子集必须保持纯 C#。** `Core/IR` / `Core/Parser` / `Core/Template` / `Core/Lint` 这四个目录被 UIXmlLint 直接编译进一个在 Unity 之外运行的 exe —— **不得引用 `UnityEngine`，也不得反向依赖 `PromptUGUI.Application`**。一旦破例，CLI 的编译集就得缩水，规则与运行时的「单一实现」保证随之破裂。

不在该子集内、因此不受此限的：`Core/Layout`（用 `Vector2` / `Vector4`）、`Core/Variants`（依赖 `VariantStore`）。

这条约束决定了 IO 与语义的切线：异步取源（`Awaitable` + `SourceResolver`）留在 `Application/DocumentLoader`，Import 闭包的**合并语义**在 `Core/Template/DocumentAssembler` —— 两条路径（Unity 异步预取 / CLI 文件系统预取）都落到同一份合并实现上。

Write Red test first, and then write implementation. Always use Unity MCP to run tests in the host Unity project.
If MCP is unavailable, try reconnect or tell user to restart MCP.

Always check lint after write code. `.lint/` 放了 stub csproj + `Directory.Build.props`，让 `dotnet format` 能在 Unity 外面跑（Roslyn 工作区独立于 Unity 的编译流程）。从仓库根：

```bash
cd .lint && dotnet restore PromptUGUI.Lint.slnx
dotnet format whitespace PromptUGUI.Lint.slnx                  # 安全
dotnet format style       PromptUGUI.Lint.slnx                 # 默认 warn 级，安全
dotnet format analyzers   PromptUGUI.Lint.slnx                 # 默认 warn 级，安全
dotnet format --verify-no-changes --severity warn PromptUGUI.Lint.slnx
```

**不要用 `dotnet format analyzers --severity info`**——Roslyn 的 info 级 fixer 会做下面这些"自动修复"，每一条在这个 Unity 项目里都会炸编译或破坏 Unity 反射契约：

| 规则 | 自动改成 | 为何在 Unity 里炸 |
|---|---|---|
| CA1822 | 方法标 `static` | 误判：方法调用了同类的实例方法 → CS0120；或方法是接口实现 → CS0736 |
| CA1846 | `value.Substring(...)` → `value.AsSpan(...)` | Unity Mono 没有 `float.Parse(ReadOnlySpan<char>, IFormatProvider)` 重载 → CS1503 |
| CA2016 | 给 `Async` 调用补 `CancellationToken` | Unity 的 `HttpContent.ReadAsStringAsync()` 没有 CT 重载 → CS1501 |
| IDE0032 | `[SerializeField] T _x;` + `T X => _x;` 折叠成 `[field: SerializeField] T X { get; }` | `SerializedObject.FindProperty("oldFieldName")` 找不到字段 → 运行时 NRE |
| IDE0044 | 给私有字段加 `readonly` | 构造函数外还有赋值时 → CS0191 |

仓库配置里已固化的护栏：

- `.lint/Directory.Build.props`: `<LangVersion>9.0</LangVersion>`——跟 Unity 6 一致，挡掉 primary constructor、collection expression `[]`、`[field: SerializeField]` 等 C# 10+ 特性建议
- `.editorconfig`: `dotnet_diagnostic.CA1846.severity = none`

`Local.props`（gitignored）放每个开发者本机的 Unity 安装路径 + host 工程 `Library/ScriptAssemblies`。没填会出 CS0246 噪音，但 style/IDE/CA 分析器照常工作。

剩下的 info 级诊断（命名 `s_`/`_` 前缀、`var` 偏好等）`NamingStyleCodeFixProvider` 不支持 FixAll，需要时在 IDE 里手动 Quick-Fix。

### `.ui.xml` 内容校验（UIXmlLint CLI）

写完或编辑任何 `.ui.xml` 之后，跑一遍 lint CLI 把 layout-group 子节点上的非法 `anchor` / `margin` 等问题暴露成 error（Unity 跑时是 `Debug.LogWarning`，容易漏看；这个工具升级为非零 exit code）：

```bash
dotnet run --project .lint/UIXmlLint -- Runtime/Resources/PromptUGUI/Modals/MessageBox.ui.xml
dotnet run --project .lint/UIXmlLint -- Runtime/Resources/                   # 整个目录递归
```

规则代码在 `Runtime/Core/Lint/`（纯 C#），跟 `ScreenInstantiator` 的 warning 路径共用同一份实现 —— 新增规则时只改一处。

CLI 对每份文档跑**两遍**（`Core/Lint/DocumentLinter.cs`，按 issue 去重）：**raw**（作者写的原样，能看到 `if="false"` 背后和没人调用的模板）+ **expanded**（`ScreenInstantiator` 真正构建的那棵树，能看到模板调用的真实父子关系、`class=` 带来的属性、以及 `GlassRules` 这类规则开口前必须知道的最终形态）。两者互不包含。它会跟着 `<Import>` 读盘（按「导入方所在目录 → 逐级上溯到 `Resources/`」猜 `src`）；**解析不到的 import 不算错误**，那份文档只是跳过展开遍、退回今天的行为（Addressables / 自定义 resolver 的工程没有磁盘形态）。展开失败（未知模板/样式名、Import 循环）报 `PUI-EXPAND`。输出是 `file:line: [CODE] msg`；**归属按 `ElementNode.OriginSrc` + `Line`**（`Parse(xml, src)` 打戳、展开期逐层传递）—— 问题出在被 import 的库里就报那个库的文件行号，不是入口文件。模板参与时追一段 `(via file:line)` 指出是哪一次调用（记最外层，内层每个实例都一样、区分不了）。跨入口文件去重。详见 `.lint/UIXmlLint/README.md`。

**commons 也参与展开遍**：`PromptUGUISettings.commonLibraries` 的每一行都被当作每份文档隐含的 `<Import>`，按运行时 `AddCommonLibrary` / `MergeCommons` 同一份实现合并（`DocumentLinter.Walk(..., commons)`）。CLI 自己在入口文件所在的 `Assets/` 下找 settings 资产（`SettingsAssetReader`，纯 C#），也可显式 `--settings <file.asset>` / `--commons <src>[@<as>]`；短地址（Addressables / `UseResourcesResolver(root)`）解析不到时给 `--src-root <dir>`。**读、解析、格式化、跨文件去重都在 `Core/Lint/LintRun.cs` + `ImportClosure.cs`**，`Program.cs` 只剩参数与打印 —— 宿主 Unity 里的 **`Tools › PromptUGUI › Lint All UI XML`**（`Editor/UIXmlLintMenu.cs`）跑的是同一个 `LintRun`：扫 `Assets/` + embedded 包里的全部 `.ui.xml`，`<Import src>` 先查 Addressables 的地址 / GUID 表再退回磁盘猜测，commons 直接读 `PromptUGUISettings.Instance`，每条 finding 一行 Console（文件 TextAsset 作 context，可点 ping）。新前端只该改「文件从哪来、src 怎么变文件、行往哪打」，不要在前端里再写一遍规则或去重。

**字号下限（`PUI-FONT-FLOOR`）也从 settings 来**：`fontFloor`（dp，默认 7，0 = 关；没列目标时不生效、也不提示）+ `fontFloorTargets`（`WxH@D` 目标屏幕），`LintRun.FontFloor` 带进 `DocumentLinter.Walk(..., fontFloor)`，只在展开遍 / 主题遍跑（`Core/Lint/FontFloorRules.cs`）。它按目标屏幕重算画布系数与 `scale` 链，公式与运行时共用 `Core/Parser/CanvasScaleMath` / `ScaleSyntax` 和 `Core/IR/VariantLookup` —— 改 `Screen` 的缩放或变体解析时，改这三处，lint 自动跟上。控件默认字号表 `FontFloorRules.TextTags` 由 `FontFloorDefaultsTests` 对着真控件钉住。CLI 另有 `--font-floor` / `--target` / `--text-default-size`。Spec：`docs~/superpowers/specs/2026-10-12-font-floor-lint-design.md`。

### `.pxl` 渲染预览（PxlPreview CLI）

写完或编辑任何 `.pxl` 之后，渲染成 PNG **然后真的去看那张图**——像素画的明暗、斜面方向、9-slice 边条是否均匀，逐行读字符是判断不出来的：

```bash
dotnet run --project .lint/PxlPreview -- Runtime/Resources/PromptUGUI/Defaults/pugui.pxl
dotnet run --project .lint/PxlPreview -- Assets/UI/Buttons/ok.pxl --scale 16 --guides
dotnet run --project .lint/PxlPreview -- Assets/UI/ --out-dir /tmp/pxl-check    # 整个目录递归
```

每个 `.pxl` 出一张 PNG（各 section 横向并排 + 透明棋盘格 + 标签），路径打到 stdout；`--guides` 叠加 9-slice 分割线。同时它也是 `.pxl` 的 linter：直接编译 `Editor/Pxl/` 里导入器自己的 `PxlParser` / `GplPalette` / `PxlColorResolver`，所以报错信息和行号跟 Unity 导入完全一致，exit code 非零。

那三个共享源文件只依赖 `Color32` / `Vector4` 两个 UnityEngine 值类型，由 `.lint/PxlPreview/UnityValueShims.cs` 顶替 —— **改这三个文件时别引入新的 Unity 类型**，否则 CLI 编译不过（届时应该把该文件提纯，而不是往 shim 里加东西）。详见 `.lint/PxlPreview/README.md`。

## Pipeline (mental model)

```
src key ──[SourceResolver]──> xml string
                                  │
                              UIDocumentParser.Parse
                                  │
                                  ▼
                         UIDocument (raw IR)
                                  │
       (commons pool + recursive Imports merge here)
                                  │
                       DocumentLoader.LoadAndMerge
                                  │
                                  ▼
                            LoadedDoc
                                  │
                       TemplateExpander.Expand
                                  │  (Template invocations inlined; (ns,name) lookup)
                                  ▼
                       UIDocument (expanded)
                                  │
                          ScreenInstantiator
                                  │
                                  ▼
                         live Screen (GameObjects, _byId, _nodeMap)
```

Two entry points to this pipeline:
- `await UI.LoadDocumentAsync(src)` — full pipeline; populates DepGraph for hot reload; returns `Awaitable<IReadOnlyList<string>>`
- `UI.LoadDocument(label, xmlString)` — sync; bypasses resolver/DepGraph; raw XML; **cannot be hot-reloaded**

## Critical Conventions

**Templates are inlined at expansion time.** After `TemplateExpander.Expand`, no `<TitledPanel>` invocations remain — they've been replaced with their bodies. Don't try to look up Templates at runtime; the only post-expansion artifact is the `IsTemplateInstanceRoot` flag + `ScopedIds` for id-path resolution.

**Common (auto-imported) Templates / Styles live in `_commonsPool` / `_commonsStyles` keyed by `(ns, name)`.** Which libraries are common is declared ONCE, in `PromptUGUISettings.commonLibraries` (rows of `CommonLibraryEntry { src, as }` — src is a resolver key, same shape as `<Import src>`); `UI.EnsureCommonLibrariesAsync()` loads the rows not yet in the pool, idempotently and in order, and `LoadDocumentAsync` / `LoadDocumentWithCommonsAsync` (modals) / `ReloadAsync` call it first. `LoadCommonLibraryAsync(src, as)` is **internal** (tests + Ensure). The pool staging — namespace rebase, same-name conflict, `OriginSrc` stamp — is `DocumentAssembler.AddCommonLibrary` (Core, pure C#) so the linter merges commons exactly the way the runtime does: `DocumentLinter.Walk(..., commons)` treats each row as the `<Import>` every document implicitly has. `ResetForTests` hides the host project's rows behind `UI.CommonLibrariesForTests` (empty by default) — a test that wants commons assigns its own rows. Spec: `docs~/superpowers/specs/2026-09-18-commons-settings-design.md`.

**Async-by-default load pipeline.** `SourceResolver` is `Func<string, Awaitable<string>>`. `LoadDocumentAsync` / `EnsureCommonLibrariesAsync` / `ReloadAsync` / `ReloadCommonLibraryAsync` are all `async Awaitable<...>`. EditMode tests synchronously unwrap with `.GetAwaiter().GetResult()` — `AwaitableHelpers.Completed(value)` (internal) produces a sync-completed `Awaitable<T>` so there's no real yield point and the call returns on the test thread. The sync `LoadDocument(label, xml)` overload remains for raw-XML callers. `HotReload.NotifyAssetChanged` stays `void`; internally it fires `_ = ReloadAsyncLogged(...)` / `_ = ReloadCommonLibraryAsyncLogged(...)` with try/catch + `Debug.LogError` because AssetPostprocessor is a sync context.

**Do not use .Net Threading.** for WebGL support purpose. Specifically, not use `Task` async return value, use Unity's `Awaitable` instead, and also TCS use `AwaitableCompletionSource`.

**Static state is annotated `[NoAutoStaticsCleanup]`.** With domain reload off, Unity 6.7 runs a static-state analyzer (UAL0010) on packages referenced by path: every type with static fields, auto-properties or events must carry `[AutoStaticsCleanup]` or `[NoAutoStaticsCleanup]` (`Unity.Scripting.LifecycleManagement`). This package puts `[NoAutoStaticsCleanup]` on the type and resets its own state (`[OnEnteringPlayMode]` → `UnloadAll`, `SubsystemRegistration` hooks). The attribute is only a marker: new static state still needs its reset, and the analyzer stays silent about new statics added to an annotated type. Unity < 6000.5 has no public attribute — `Runtime/NoAutoStaticsCleanupAttribute.cs` is an internal polyfill (Editor and tests see it through `InternalsVisibleTo`, UIXmlLint compiles it explicitly) and `PromptUGUI.Markdown` keeps its own copy in `Runtime/MarkdigBackend/`. Don't use `[AutoStaticsCleanup]`: it requires `partial` types without a static constructor, and on 6.7 a single invalid use drops the generated cleanup for the whole assembly.

**Variants don't rebuild GameObjects.** `VariantStore.Changed` triggers `Screen.ReSolve` which re-applies attribute values via `ControlAttributeApplier`. Add blocks use Strategy C: instantiate once on first activation and only toggle `SetActive`. Never `Destroy` an Add block while the Screen is open — references and R3 subscriptions must survive variant toggles.

**Editor-only code goes through `PromptUGUI.Editor` asmdef OR `#if UNITY_EDITOR`.** The `UI.HotReload` nested class is wrapped in `#if UNITY_EDITOR` so Player builds don't see it. `Editor/UIAssetPostprocessor.cs` is the AssetPostprocessor that calls `UI.HotReload.NotifyAssetChanged`.

**`Screen.Close()` branches on `Application.isPlaying`** to use `DestroyImmediate` in EditMode (so EditMode tests don't log "Destroy may not be called from edit mode"). Don't revert this back to a single `Object.Destroy` call.

**Runtime warnings / errors about a node go through `UILog`, not bare `Debug.Log*`.** `UILog.Warn(this, …)` from a Control, `UILog.Warn(component, …)` from an internal MonoBehaviour (walks up the transforms to the owning Control), `UILog.Error(msg)` from a static with no node in hand (uses the node `ControlAttributeApplier` is applying), `UILog.Warn(node, issue)` for a lint finding in `ScreenInstantiator`. It appends `\n  at <Tag id='x'> src:line (via …)` — spelled by `Core/Lint/SourceLocation` so it greps like the CLI's output — and passes the GameObject as the Console context. `Control.SourceNode` is where the place comes from; `ScreenInstantiator` stamps it before `AttachTo`.

**`Screen.Close()` is two-phase.** Begin unregisters the Screen (`UI.Get` → null), seals input, fires `OnClosing` and collects the motions that `<Animation on="close">` / `reverse-on="close"` hand back through `Screen.NotifyMotions` (the same hand-over point that parks `on="open"` motions for one tick while opening); Finish awaits them, hops a frame, then runs the destroy body (`CloseImmediate`). A Screen that collects nothing is destroyed synchronously — every existing "Close then assert the GameObject is gone" expectation still holds for it. Teardown paths must call the immediate variant (`UI.CloseImmediate` / `Screen.CloseImmediate` / `Dispose`): `UnloadAll`, `ResetForTests`, hot reload, `PromptUGUIDocumentHost.Clear`, the Router's orphan close. `_destroyed` is set before any handle is cancelled — LitMotion invokes `OnCancel` synchronously and a pending Finish continuation sits on it. Spec: `docs~/superpowers/specs/2026-09-16-close-transition-design.md`.

**`anchor` has hard structural rules.** `anchor="stretch"` (or `stretch-X` / `X-stretch`) means the corresponding axis is pulled by margin, not size. Setting `size`/`width`/`height` on a stretched axis is a parse error, not a layout suggestion. See spec §6.2.

## Build & Test

The host Unity project is at `C:\xsoft\PromptUGUIDev`; this repo is referenced as a UPM package via `file://`. R3 (Cysharp) is provided by NuGetForUnity in the host project.

**Always test via UnityMCP, not batch-mode Unity.** Tools (deferred — load with `ToolSearch(query="select:mcp__UnityMCP__run_tests,mcp__UnityMCP__get_test_job,mcp__UnityMCP__refresh_unity,mcp__UnityMCP__read_console", max_results=4)` — `select:` matches on the **full** `mcp__UnityMCP__*` names; the short form won't resolve):

```
mcp__UnityMCP__refresh_unity(compile="request", mode="force", scope="all", wait_for_ready=true)
mcp__UnityMCP__run_tests(mode="EditMode", assembly_names=["PromptUGUI.Tests.EditMode"])
mcp__UnityMCP__run_tests(mode="EditMode", assembly_names=["PromptUGUI.Tests.EditorOnly"])
mcp__UnityMCP__run_tests(mode="PlayMode", assembly_names=["PromptUGUI.Tests.PlayMode"])
mcp__UnityMCP__read_console(action="get", types=["error"])
```

`run_tests` is **async**: it returns a `job_id` immediately — poll `mcp__UnityMCP__get_test_job(job_id=...)` until it completes to read pass/fail counts. Filter to a single test class with `group_names=["ClassName"]` (or specific tests via `test_names=[...]`); there is **no** `filter` parameter.

Benchmarks live in `PromptUGUI.Tests.Perf` and are **not** part of the regression above. `[Explicit]` alone would not keep them out: an `assembly_names` filter counts as an explicit match to the test framework, so an `[Explicit]` test inside a regression assembly runs with it. Run one by its full name — `run_tests(mode="EditMode", assembly_names=["PromptUGUI.Tests.Perf"], test_names=["PromptUGUI.Tests.Perf.<Class>.<Test>"])` — it logs its table to the console. A long one holds the editor: the MCP bridge disconnects meanwhile, and `get_test_job` answers again when it is done.

After any source edit, refresh first, then check console for compile errors before running tests.

**Forbidden MCP calls** (do not invoke unless the user explicitly allows it during an alignment step):

- `mcp__UnityMCP__execute_menu_item(menu_path="Assets/Reimport All")` — pops a modal confirmation dialog in Unity ("Are you sure you want to reimport all assets..."). The MCP call itself returns immediately, but **every subsequent MCP call will be blocked by the unclosed modal** until someone manually dismisses it in the Unity window. Recovering from an accidental trigger requires user intervention. For routine full refreshes, use `refresh_unity(mode="force", scope="all")` — it goes through `AssetDatabase.Refresh(ForceUpdate)`, no dialog, no editor restart.

## Test Conventions

EditMode test classes that touch `UI` must call `UI.ResetForTests()` in `[SetUp]` and `[TearDown]`. `ResetForTests` rebuilds the registry with built-ins pre-registered — tests don't need to register them manually. The fake-files pattern for resolver-driven tests is established in `DocumentLoaderTests.cs` and `HotReloadTests.cs`.

XSD generator tests use substring assertions (`StringAssert.Contains`) rather than byte-exact snapshots — small XSD changes won't trigger fixture churn.

## Workflow

`docs~/superpowers/specs/<date>-<topic>-design.md` is the spec format; `docs~/superpowers/plans/<date>-<topic>.md` is the implementation plan format. New milestones go through brainstorming → spec → plan → feature branch → PR → merge to main. Recent merges (PR #1 M3, PR #3 M4) used merge commits with `--delete-branch`.

DO NOT Commit any file to main branch!

**本仓库是开源库；用来跑测试 / 试用的宿主工程和下游项目可能是闭源的私人项目。** 不要把它们的任何具体内容写进本仓库或它的公开渠道：PR 标题与描述、commit message、spec / plan、skill、README、代码注释、测试数据 —— 包括工程名、路径、文件 / 界面 / 样式名、试跑结果与统计、截图。需要拿真实工程验证时，仓库里只写与具体工程无关的结论（「在宿主工程中跑通」），具体情况只在对话里汇报。
