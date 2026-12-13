# 内联 sprite 名单 / TMP 判重 / 去回引用 实施计划

**Spec**: [`../specs/2026-12-13-inline-sprite-names-design.md`](../specs/2026-12-13-inline-sprite-names-design.md)
**分支**: `feat/inline-sprite-names`

每个任务先写红测试（`Tests/EditMode/Editor/InlineSpriteAssetBuilderTests.cs`），在宿主里经 Unity MCP 跑出失败，再实现到绿。需要编译通过才能跑红的新成员，先放一个抛 `NotImplementedException` 的桩。

## Task 1 — 测试夹具

- 测试 SpriteSet 不勾开关，资产放 `__test_inlinesprite__/sets/`，源图放 `src_<set>/`，输出放 `out/`：都不在任何源文件夹里，宿主的 AutoSync 不会因此排重烘（spec §4）。
- 源图可指定颜色（像素检查用）；`Dummy()` 造的贴图在 TearDown 里销毁。

## Task 2 — `SpriteSet.inlineNames`（INL-D1…D3）

- 测试：默认空；`SerializedObject` 写入后 `InlineNames` 读得到。
- 实现：字段紧跟 `generateTmpSpriteAsset`，注释写明语义。

## Task 3 — `SelectInlineCandidates`（INL-D4…D9, D12）

- 测试见 spec §5「选择」。
- 实现：嵌套 DTO `InlineSetSource { Set, Bare(name, path, sprite), Ambiguous(name → paths), InlineNames }`；按 `TMP_TextUtilities.GetHashCode` 分组；组里只有一个裸名、没有歧义候选才可烘；名单规整后逐条校验；输出按 `Bare` 次序过滤。

## Task 4 — `BuildInlineGlyphTable` 按 TMP 规则判重（INL-D10, D11）

- 测试见 spec §5「判重」。
- 实现：键改为 TMP 哈希；error 写明两边的套名和写法；`collisions` 仍是名字列表（先到的写法）。

## Task 5 — `CollectSources` / `Generate` / `RegenerateFromProject`（INL-D13…D16, D19）

- 测试见 spec §5「资产」。
- 实现：`CollectSources` 从 `EnumerateSpriteSources` + `BuildLookup` 取裸名、文件、歧义；`Generate(…, out bool failed)`；不写 `sprite`；`SetReadable` 翻 `m_IsReadable`；`WarnIfStale`；`SystemInfo.graphicsDeviceType == Null` 时不写；`RegenerateFromProject` 按路径排序。

## Task 6 — Inspector 与自动重烘（INL-D17）

- `SpriteSetEditor` 用自己的属性循环代替 `DrawDefaultInspector()`：开关关着时 `inlineNames` 置灰；这两个字段一变就调 `SpriteAtlasAutoSync.ScheduleInlineRegenAfterEdit()`（停手 1 秒后重烘）。
- 无自动测试（GUI + 全工程重烘会写宿主的真实资产）；编译通过 + 人工核对。

## Task 7 — 构建前重烘（INL-D18）

- `SpriteAtlasBuildHook`：`SyncAll` 之后 `RegenerateFromProject(out failed)`，`failed` 时抛 `BuildFailedException`。
- 无自动测试（同上）。

## Task 8 — 每台机器烘出同样的表（INL-D20, D21）

- 测试：未压缩源图（不可读 / 可读）逐像素精确；sprite 被打进已打包的图集后字形仍是它自己的整块矩形与源图像素（编辑态不用打包图集的编辑器里 `Assume` 跳过）；压缩来源打 warning。测试读表一律用 `AsyncGPUReadback` 直接取纹素。
- 实现：`ReadSpritePixels` 取 `SpriteUtility.GetSpriteTexture(sprite, false)` + `sprite.rect`；可读走 `GetPixels32`，不可读且未压缩走 `AsyncGPUReadback`（先查 `IsCompressedFormat` 与 `GraphicsFormatUsage.ReadPixels`，失败的读回会往 Console 打 error），其余点采样 blit；压缩来源汇成一条 warning。

## Task 9 — 文档与收尾

- `reference/icons.md` 的 "Inline sprites in text"：名单写法；不分大小写唯一、只算真正烘的；套内歧义；没烘的名字显示原样标签；字形取 sprite 自己的整块源图、源图应不压缩；表不可读、无回引用；取消勾选后旧表还在。
- `reference/controls-markdown.md`：行内图片的真实行为（不含 `/`、`:` 的 url 一律输出 `<sprite name>`，否则输出 alt 文本；没有 warning）。
- 主 `SKILL.md` 的 "Inline icons inside text" 一行提名单。
- `dotnet format` 校验；EditorOnly 全套回归；检查宿主 `git status`，把测试带出来的改动还原。
- spec 末尾补实施记录。
