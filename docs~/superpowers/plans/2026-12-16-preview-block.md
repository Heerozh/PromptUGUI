# `<Preview>` —— 实施计划

> Spec：`docs~/superpowers/specs/2026-12-16-preview-block-design.md`。分支 `feat/preview-block`（从 main 切出）。
> 每一步：先写测试并确认红，再实现到绿；改完代码跑 `.lint` 的 `dotnet format --verify-no-changes --severity warn`。

## 1. 桩

- `ElementNode.PreviewOnly`（只有属性，没有行为）、`UI.ShowPreviewContent`（同上），让测试能编译。

## 2. 红

- `Tests/EditMode/Parser/PreviewBlockParseTests.cs`：解析与展开（spec §4 前两条）。
- `Tests/EditMode/Application/PreviewBlockTests.cs`：实例化、`Get` 的信息、复位、文档宿主。
- EditorOnly：`XmlStringScannerTests` 加一条跳过预览内容；`XsdGeneratorTests` 加一条 `<Preview>`。

## 3. 实现

- 解析器：一个共用的 `ParseChild`（Screen 子节点、`<Add>`、`ParseElement` 的子节点三处都走它）；`<Preview>` 的校验；模板根、
  `<FocusCursor>` 的拒绝。
- 展开器与 `StyleMerger`：每个复制点带上标记；调用被包住时标记实例根；`<Slot>` 被包住时标记填入的内容。
- 实例化器：递归入口与子节点循环各一处跳过；`HasChild` 忽略被跳过的节点。
- `Screen.Get` 失败路径的提示；`UI.ShowPreviewContent` 的复位（`ResetForTests`、进入 Play）。
- UI Preview：overlay 挂上时打开、会话结束时关掉；文档宿主在 `OpenCore` 周围打开并恢复。
- i18n 提取跳过；XSD 加元素。

## 4. 回归与文档

- EditMode / EditorOnly / PlayMode 全量；UIXmlLint CLI 编译通过、能读带 `<Preview>` 的文件。
- 文档：XML skill、`reference/virtualize.md`、C# skill；spec §6。
- 宿主：用 `<Preview>` 包住示例行，lint 通过；UI Preview 里显示示例、关掉开关时一个都不建（结果只在对话里汇报）。
