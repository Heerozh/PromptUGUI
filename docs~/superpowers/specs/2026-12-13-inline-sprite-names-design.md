# 内联 sprite：只烘点名的几张、按 TMP 规则判重、不再拖住源图 设计

**日期**: 2026-12-13
**状态**: 已定稿，进入实施（分支 `feat/inline-sprite-names`）
**承接**: [`../plans/2026-06-08-inline-tmp-sprite-asset.md`](../plans/2026-06-08-inline-tmp-sprite-asset.md)（`generateTmpSpriteAsset` 首版）。决策编号用 `INL-Dxx`。

**一句话**: SpriteSet 加一张可选的内联名单 `inlineNames`，开关打开时只烘名单里的裸名；名字按 TMP 查 `<sprite name>` 的规则匹配、判重（不分大小写）；生成的表不再引用源 sprite、贴图存成不可读，不再把源图和它所在的图集挂进常驻内存；每个字形从 sprite 自己的源贴图精确复制，同样的源图在哪台机器上烘都逐字节相同。

**作用域**:

1. `Runtime/Application/SpriteSet.cs`：新字段 `inlineNames` + 只读属性 `InlineNames`。
2. `Editor/InlineSpriteAssetBuilder.cs`：逐套收集（`CollectSources`）→ 纯函数 `SelectInlineCandidates`（名单、套内歧义、setName 重复）→ `BuildInlineGlyphTable` 按 TMP 规则判重 → 从每张 sprite 自己的源贴图精确复制像素 → 打包写资产（不写回引用、贴图不可读）；`RegenerateFromProject` 按资产路径排序，没东西可烘时提示旧表还在；没有图形设备时不写。
3. `Editor/SpriteSetEditor.cs`：开关关着时名单置灰；改了开关或名单，停手约一秒后自动重烘。
4. `Editor/SpriteAtlasAutoSync.cs`：上一条的防抖调度。
5. `Editor/SpriteAtlasBuildHook.cs`：构建前也重烘，烘失败让构建失败。
6. 文档：`authoring-promptugui-xml` 的 `reference/icons.md`、`reference/controls-markdown.md`、主 `SKILL.md` 一行。

---

## 1. 背景

勾了 `generateTmpSpriteAsset` 的套，现在会把这一套**全部**可用的裸名 sprite 烘进全局 TMP sprite asset（`Assets/PromptUGUI.Generated/InlineSprites.asset`），并设成 TMP Settings 的 default sprite asset。

1. **只能整套烘。** 为了一两张图要把整套一起烘。表是无压缩 RGBA32、没有 mip；TMP Settings 在 Resources 里，表从第一次用 TMP 起就一直在内存里。
2. **判重规则和 TMP 查名不一致。** `BuildInlineGlyphTable` 用 `StringComparer.Ordinal` 判重，TMP 查名却不分大小写：`TMP_TextUtilities.GetHashCode` 对每个字符先 `ToUpperFast`；`TMP_SpriteAsset.UpdateLookupTables` 用这个哈希建 `m_NameLookup`，同一个哈希只留第一个；`<sprite name>` 标签的 `valueHashCode` 同样经过 `ToUpperFast`。一套里有 `coin`、另一套里有 `Coin` 时，两张都烘进去，`<sprite name="Coin">` 画哪张取决于烘的先后，而且不报错。
3. **表拖着源图。** 每个字形写了 `TMP_SpriteGlyph.sprite = 源 sprite`，这是序列化字段。TMP 运行时不读它（只有旧资产升级和编辑器菜单用）。TMP 自己的流程里 sprite sheet 就是源贴图，这个引用不多花钱；本库的表是一份像素拷贝，这个引用就把源 sprite 和它所在的贴图（打进图集时是那一整页）挂到 TMP Settings 的依赖链上：一起进包，一起常驻；源图集如果另由 Addressables 管理，包里还会多一份。
4. **贴图可读。** 表的贴图 `m_IsReadable: 1`，播放器里 CPU、GPU 各存一份。
5. **取消全部勾选后旧表留着**，而且仍是 TMP 默认 sprite asset，没有任何提示。
6. **改了开关或名单不会重烘。** AutoSync 只看 `.ui.xml` 和各套 sourceFolder 下的导入，SpriteSet 资产通常和它的文件夹并列放；构建前钩子只跑 `SyncAll`，不重烘内联表。改了忘点 Sync，就会把旧表打进包。
7. **换机器重烘结果不同。** 旧代码用 `sprite.texture` + `sprite.textureRect` 读像素。sprite 一旦被打进已打包的 SpriteAtlas，这两个就指向图集页：页按构建目标压缩（默认 DXT5 一类），而且只存 sprite 网格覆盖的部分（打包总是裁到网格的外接矩形，与 tight packing 无关）。于是字形的尺寸和像素取决于烘的那一刻、那台机器上图集有没有打包、怎么打包、为哪个目标压缩；同一套里被 XML 引用（进了图集）和没被引用的 sprite，字形也一个裁过边一个没裁。

## 2. 决策一览

| # | 决策 | 选择 | 理由 |
|---|---|---|---|
| INL-D1 | 名单放哪 | SpriteSet 上的 `List<string> inlineNames`，运行时忽略，不包 `#if UNITY_EDITOR` | 与 `generateTmpSpriteAsset` 同处同写法；老资产没有这个字段 = 空名单 |
| INL-D2 | 名单语义 | 开关关：不烘，名单不起作用；开 + 空：烘这一套全部可用裸名（老行为）；开 + 非空：只烘名单里的 | 向后兼容 |
| INL-D3 | 字段名 | `inlineNames`，不叫 `inlineKeys` | 本库的 key 包含路径形，名单只收裸名 |
| INL-D4 | 两个名字何时算同一个 | `TMP_TextUtilities.GetHashCode` 相等 | 与 TMP 完全一致：除了大小写，`"` `'` `\` 和控制字符也被折成 `-`（`it's` 与 `it-s` 是同一个名字）；非 ASCII 字母不折叠（`OrdinalIgnoreCase` 会折，误报）；`m_NameLookup` 只以 32 位哈希为键，真碰撞 TMP 也会吞掉 |
| INL-D5 | 条目规整 | 去首尾空白；空白条目忽略；「空名单」= 没有非空白条目；重复条目（含只差大小写）算一个 | 免得一个空行把语义从「全部」翻成「什么都不烘」 |
| INL-D6 | 条目报错 | 含 `:`（照 `<Icon name>` 写了套前缀）、含 `/`（路径形）、本套没有、本套有歧义 → 报错（写明套名和条目），整次中止、什么都不写 | 与跨套重名一样 fail loud。「只有路径形 key 的名字」实际只能是条目含 `/`：唯一的子目录裸名一定会被 `BuildLookup` 提升成别名，提升不了的就是歧义 |
| INL-D7 | 字形名写法 | 用这一套里原来的写法 | 名单的写法只用来匹配 |
| INL-D8 | 字形次序 | 沿用收集次序（逐套；套内是 `BuildLookup` 的次序）；名单的写法次序不影响结果 | 改名单次序不让资产在 git 里抖动 |
| INL-D9 | 套内歧义 | 一组 TMP 同名的裸名里只要牵涉不止一个文件，就整组不进表：只差大小写的几个裸名，或 `BuildLookup` 因多个子目录同名而拒绝提升的名字，以及两者混在一起。名单点到这组则报错；烘全部时打一条 warning 列出被丢的名字。完全同名时「根目录文件优先」照旧 | 属性那边把只差大小写的当成两个 key，TMP 分不开；根目录优先时属性和内联解析到同一张，没有歧义。warning 也盖住「A 套因歧义被丢、B 套的同名静默顶上」 |
| INL-D10 | 跨套判重 | 只看过滤后真正要烘的名字；TMP 同名即冲突，报错列出两边的套名和写法，整次中止 | 一套只点了 `gem` 时，它里面的 `coin` 不该和别的套的 `Coin` 冲突 |
| INL-D11 | `BuildInlineGlyphTable` 同套同名 | TMP 同名而写法或 sprite 不同也算冲突；完全相同的条目重复出现则忽略 | 上游已滤掉套内歧义；直接调用时宁可报错，也不要静默先到先得 |
| INL-D12 | 同 setName 的两套都勾了 | 报错中止 | 归属按 setName 记，同名套之间的重名会静默先到先得 |
| INL-D13 | 套的次序 | 按 SpriteSet 资产路径排序（Ordinal） | `AssetDatabase.FindAssets` 不保证次序 |
| INL-D14 | 源 sprite 回引用 | 不再写 `TMP_SpriteGlyph.sprite` | 见 §1 第 3 条 |
| INL-D15 | 贴图可读 | 存成不可读；原地覆盖时先临时改成可读再写像素，存盘前改回 | TMP 自己生成静态字体图集也是这么做的（`FontEngineEditorUtilities.SetAtlasTextureIsReadable`） |
| INL-D16 | 没东西可烘 | 旧表在的话打一条 warning，说明它没重建、是否仍是 TMP 默认 sprite asset | 不自动删：删资产不可逆 |
| INL-D17 | 自动重烘 | Inspector 里改了开关或名单，停手约一秒后重烘一次 | 逐字输入名字时，不至于每敲一个键都烘一遍、报一遍「找不到」 |
| INL-D18 | 构建 | 构建前钩子在 `SyncAll` 之后重烘；烘失败（名字错误、冲突、setName 重复）抛 `BuildFailedException` | 改了名单忘点 Sync，也不会把旧表打进包 |
| INL-D19 | 没有图形设备 | 不写资产，打 warning；名字校验照跑，错误照样让构建失败 | 读源像素靠 GPU blit，`-nographics` 下会读出空白，把表写坏 |
| INL-D20 | 字形从哪读 | sprite 自己的源贴图（`SpriteUtility.GetSpriteTexture(sprite, false)`）里的 `sprite.rect`，整块（含透明边） | 与图集是否打包、怎么打包、压成什么无关；也是 TMP 自己建 sprite asset 的取法 |
| INL-D21 | 怎么读 | 贴图可读：CPU `GetPixels32`；不可读且未压缩：`AsyncGPUReadback` 直接取纹素（不经着色器、不过滤、不做色彩空间换算）；其余（压缩格式等）：点采样 blit 兜底，并对压缩的来源打一条 warning | 未压缩的源图逐字节精确；压缩格式在导入出的贴图里本就没有原始像素，而且随构建目标变 |

## 3. 行为变化

- **老资产**（名单为空、套内和跨套都没有 TMP 同名的名字）：烘出的字形和次序不变。资产与改动前的差别只有三处：`sprite:` 回引用变成空引用；贴图 `m_IsReadable` 变成 0；同时勾了多套时可能按资产路径换一次次序。
- **两套之间只差大小写的重名**：以前两张都烘、画哪张看先后；现在报错并中止，旧表原样保留。
- **一套里只差大小写的裸名、没设名单**：以前两张都烘；现在两张都不烘，并打 warning。文字里这些名字会原样露出 `<sprite name="…">`（TMP 找不到名字、又没有缺字 sprite 时就是这样）。
- **SpriteSet 资产**：下次被保存（比如一次 Sync）时多出一行 `inlineNames: []`，新序列化字段的正常表现。
- **被打进已打包图集的 sprite**：字形从图集里裁过边、压缩过的那块，变成 sprite 自己的整块源图（含透明边），像素精确。字形变大，带透明边的图标在文字里看起来会小一些、左右留白多一些，表也跟着变大（透明边同样占位）；想要原来的观感和更小的表，就把源图的透明边裁掉。没进图集（或烘时图集没打包）的 sprite 不变。
- **来自压缩贴图的 sprite**：照烘，并打 warning，建议把源图的 Compression 设为 None。

## 4. 实现要点

- 结构：`CollectSources`（读资产：每套的裸名及其文件、歧义名及其候选、名单）→ `SelectInlineCandidates`（纯，返回要烘的候选，并把错误和 warning 写进调用方给的列表）→ `BuildInlineGlyphTable`（纯，按 TMP 哈希判重，冲突时自己打 error）→ 打包写资产。
- `Generate` 把名字错误汇成一条 error 打出（「not rebuilt」+ 每条问题），不写任何东西；warning 逐条打。公开的 `CollectCandidates` 保留：返回要烘的候选，出错时打日志、返回空表。
- `Generate(sets, path, out bool failed)` / `RegenerateFromProject(out bool failed)`：`failed` 只在作者的错误（名字、冲突、setName 重复）时为真；没东西可烘、没有图形设备都不算。公开的原签名保留。
- 测试里的 SpriteSet **不勾开关**，资产放在源文件夹外面：宿主编辑器开着 AutoSync 时，勾了开关的测试套会被它排进一次全工程重烘，写到工程真正的 `InlineSprites.asset`。`Generate` 本身不看开关。

## 5. 测试

`Tests/EditMode/Editor/InlineSpriteAssetBuilderTests.cs`。纯函数部分不读写资产：

- 字段：`inlineNames` 默认为空、序列化名不变。
- 选择：名单为空时输出与输入同序同项（老资产不变的依据）；只烘名单里的；不分大小写匹配、保留原写法；名单的次序、重复、空白条目不影响结果；全是空白条目 = 空名单；本套没有 / 路径形 / 套前缀 / 本套有歧义（完全同名、只差大小写各一）都报错并写明套名和条目；烘全部时只差大小写的两张被丢并打 warning、点了名单则不提；setName 重复报错。
- 判重：只差大小写算冲突，报错写明两边；按 TMP 的折叠规则（`it's` ≡ `it-s`）；非 ASCII 只差大小写不算冲突；判重只看要烘的名字（A 套只点 `gem`，B 套 `Coin` 与 A 套的 `coin` 不冲突）。
- 读源：未压缩的源图（不可读、可读两种）逐像素精确；sprite 被打进已打包的图集后，字形仍是它自己的整块矩形和源图像素（编辑器不在编辑态用打包图集时该测试不判定）；来自压缩贴图的 sprite 打 warning。
- 资产：只烘名单里的名字；名单有错时不写文件、`failed` 为真；不再引用源 sprite（字形 `sprite` 为空、资产依赖里没有源图）；贴图不可读、卸载后从盘上重载像素仍对；源图变了再烘，原地改写像素、子资产 ID 不变；老形态资产（可读 + 回引用）原地升级；原有的「两次烘逐字节一致」「子资产 ID 稳定」「外来形状重建」照旧。

## 6. 不做

- 不改表的格式和采样（点采样、RGBA32、无 mip）。
- 不改图集和属性侧（`sprite=` / `<Icon name>`）的查名规则，它们照旧区分大小写。
- 不自动删除旧表。

## 7. 实施记录

- 先写红测试：`InlineSpriteAssetBuilderTests` 36 条里 27 条失败（新成员先放抛 `NotImplementedException` 的桩），实现后 36 条全绿。
- INL-D20/D21 另起一轮红绿：新增 4 条，其中「打包后仍读源图」（旧代码烘出 36×36 的裁边字形，sprite 本身 64×64）与「压缩来源打 warning」先红；两条精确性测试在当前机器上用旧代码也能过，留作防回归。合计 40 条全绿。
- 回归：EditorOnly 541/542（第一轮 537/538），唯一失败是 `UIPreviewResolverTests` 里依赖 Windows 路径写法的夹具，在 Linux 宿主上 main 也一样失败；EditMode 6526/6526。运行时只多了一个序列化字段和只读属性，PlayMode 未跑。
- 贴图不可读（INL-D15）照 TMP 生成静态字体图集的做法翻 `m_IsReadable`：首次创建在 `AddObjectToAsset` 之后、存盘前翻成不可读；原地覆盖时先翻成可读再 `Reinitialize` / `SetPixels32`。测试从盘上重载贴图、经 GPU 读回像素，覆盖首次创建、源图变化后原地改写、老形态资产（可读 + 回引用）原地升级三条路径；子资产 ID 不变、两次烘逐字节一致照旧成立。
- 在宿主工程中跑通：一次整套同步触发的重烘，对已有内联表产生的差异正是 §3 所述（`m_IsReadable` 1→0、回引用清空），SpriteSet 资产多出 `inlineNames: []`。
- 换机重烘不一致（§1 第 7 条）是在宿主工程里查出来的：同一份源图重烘，像素和另一环境提交的那份差 1～4 个色阶。逐项排除：同一台机器上重复读、双线性与点采样读都逐字节相同，差异来自读到的是按 DXT5 压缩、裁过边的图集页，而非源图。改为 INL-D20/D21 后，同一批 sprite 即使已被打包，读出的也是整块源图，与直接取源贴图纹素逐字节相同。
- 跨机器一致的前提：各机器导入出的源贴图相同（同一 Unity 版本、同样的导入设置；Unity 的导入缓存共享也依赖这一点）。压缩格式的源图不在保证之内，由 warning 提示。
