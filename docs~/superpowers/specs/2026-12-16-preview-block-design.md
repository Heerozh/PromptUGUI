# `<Preview>`：只在预览里建的内容

> 状态：**已实现**。分支 `feat/preview-block`。
> 相关：XML skill「Static children」（列表的静态子节点 = 不跑 C# 也能预览的占位）；
> `2026-09-18-ui-preview-tool-design.md`（UI Preview）；`2026-12-16-progress-slim-design.md`（同一轮打开耗时分析）。

## 1. 问题

带 `itemTemplate` 的列表，文档推荐的预览办法是在 XML 里直接写几条静态示例行：UI Preview 不跑 C# 也能看到列表长什么样，第一次
`BindItems` 再把它们销毁、换成真数据。

在游戏里，这些示例行照样在打开 Screen 时全部建出来，紧接着 `OnEnter` 的第一次推送又把它们全部销毁——建和拆都是白做的。一条示例行
就是一整棵模板实例：一个列表摆上七八条把各种状态都演示到的示例卡片，节点数常常比界面其余部分加起来还多。作者又不想删：删了，
UI Preview 里就只剩一个空列表。

## 2. 目标 / 非目标

**目标**：作者能把一段内容标成「只在预览里建」——UI Preview 和场景内的文档预览照常显示；游戏里（编辑器 Play、真机）一个节点都不建，
没有任何开销。示例行原地保留，写法不变；解析结果、展开缓存、lint 都不分模式。

**非目标**：

- 自动认出示例行。列表的静态子节点也可能是真内容，或者等异步数据时的骨架屏，库分不出来。
- 推迟建造（首帧前没等到推送才建）。那是延迟实例化：打开后同步 `Get` 会拿到空，按内容撑开的列表在这一帧里量到的是空的。
- 预览数据源（给示例行喂假数据的 C# 钩子）。

## 3. 设计

### 3.1 语法

```xml
<ScrollList id="reports" itemTemplate="ReportItem" virtualize="true">
  <Scrollbar class="thin" overlay="true"/>
  <Preview>
    <ReportItem headHidden="false" cardHidden="true"/>
    <ReportItem selHidden="false"/>
  </Preview>
</ScrollList>
```

- `<Preview>` 是结构元素，不是节点。不接受任何属性，只接受子元素（不能有文字）；能放在任何允许子元素的地方：Screen 下、任何控件下、
  `<Add>` 里、模板体（根以下）里，也能嵌套。不能当模板的根（整个模板都只在预览里存在，应该把调用包起来），也不能出现在文档顶层。
  空的 `<Preview/>` 允许，什么也不加。
- **子节点原地拼进父节点**，打上 `PreviewOnly` 标记（IR）。父子结构因此不变：`<Scrollbar>` / `<Column>` / `<Header>` / `<Tab>` 这些「必须是
  直接子节点」的规则看到的仍是直接子节点，预览里建出来的层级与今天一字不差。
- id 与兄弟节点同一个作用域，重复照样报。
- 展开时标记跟着走：模板体里的 `<Preview>`；包在 `<Preview>` 里的模板调用（实例根带上标记）；`<Preview><Slot/></Preview>`（填进来的
  内容带上标记）；`class=` 合并出来的副本。

### 3.2 什么时候建

- **`UI.ShowPreviewContent`**（公开，静态 bool，默认 `false`）。`ScreenInstantiator` 在实例化递归里逐个子节点检查：带标记且开关关着就跳过
  整棵子树。所有建造路径——`Screen.Open`、运行期子树（列表行、`Screen.Instantiate`、Carousel 卡片）、`<Add>` 块、Collapsible 的表头——
  都过这一处，所以行为一致。
- 在**建造时**判断：改开关不会重建已经打开的 Screen，只影响之后建的东西。
- **UI Preview** 在会话挂上 overlay 时打开，会话结束时关掉；运行时进入 Play 时（关了域重载也一样）再关一次兜底，预览会话的状态不会
  漏进正常 Play。
- **`PromptUGUIDocumentHost`**（编辑器专用的场景内预览）在自己 `Open` 的那一刻打开，用完恢复原值。
- 表格模式的判断（看有没有 `<Column>` 子节点）忽略被跳过的节点，和实际建出来的东西一致。

### 3.3 游戏里引用不到

预览内容在游戏里不存在，块外的东西不能依赖它。`Screen.Get` 找不到这样的 id 时照旧抛 `KeyNotFoundException`，但信息里会说明「它在
`<Preview>` 块里，只在预览时建」（只在失败路径上查 IR，不影响正常开销）。显式导航用的是不抛异常的 `TryGet`，目标缺席时那个方向退回几何导航。

### 3.4 工具

- **lint**（CLI 与菜单）：预览内容照常检查——原样遍历和展开遍历都看得到，示例行写错了照样报。
- **i18n 提取**：跳过预览内容。它不会发布给玩家，示例里的假数据不该进翻译目录。
- **XSD**：声明 `<Preview>`（内容是 `controlGroup`），并列入 `controlGroup`。
- **SpriteSet 同步**：不变。示例行引用的图标照样收进图集：UI Preview 要画它们，真数据也常常用同一批图标（由代码设置，XML 里只有示例
  提到它们）。

## 4. 测试

- 解析：子节点原地拼接并带标记、不产生 `Preview` 节点；Screen 下 / `<Add>` 里 / 嵌套；属性、文字、当模板根时报错；空块；id 同一作用域。
- 展开：模板体内、调用被包住、`<Slot>` 被包住、`class=` 合并后，标记都在。
- 实例化：默认什么都不建、`Get` 的信息点名 `<Preview>`；打开开关后原地建出、顺序不变；列表示例行（含 `virtualize`）游戏里为空、推送照常；
  运行期 `Screen.Instantiate`、`<Add>` 块、Collapsible 表头、表格模式判断都遵守开关；`ResetForTests` / 进入 Play 时复位。
- 文档宿主：示例行建出来，开关在 `Refresh` 之后恢复原值。
- EditorOnly：i18n 提取跳过预览内容；XSD 含 `<Preview>`。

## 5. 文档

- XML skill：新的 `<Preview>` 小节；「Static children」与卡片网格示例改成用 `<Preview>` 包示例；`reference/virtualize.md` 的示例；
  UI Preview 小节提到它会打开预览内容。
- C# skill：`UI.ShowPreviewContent`（含速查表）。

## 6. 实施记录

- **解析**：Screen 的子节点、`<Add>` 的子节点、元素的子节点三处都经过 `UIDocumentParser.ParseChild`；`<Preview>` 在这里拼进父节点，
  并给子节点打上 `ElementNode.PreviewOnly`。另外拒绝两种写法：`<Template name="Preview">`（这样的模板调用不到）、块里的 `<FocusCursor>`
  （它是 Screen 级声明）。
- **展开**：`TemplateExpander` 的每个复制点和 `StyleMerger.CloneForMerge` 都带上标记；被包住的调用标记实例根；被包住的 `<Slot>`
  标记填进来的内容。
- **实例化**：只有 `ScreenInstantiator.SkipsPreview` 一处判断，在递归入口和子节点循环里各查一次。子节点循环里的检查放在 `<Header>`
  这类特例之前，因为它们会直接建孙节点。`HasChild`（用来判断是不是表格）忽略被跳过的节点。根被跳过时 `InstantiateNode` 返回 null：
  如果 `<FocusCursor>` 的视觉写在块里，光标就是空的，不会出错。
- **`Screen.Get` 的提示**：只在失败路径上、开关关着时才去查 `Def.Root` 和各个 `<Add>`，不进模板实例（实例内的 id 有自己的作用域）。
- **开关**：`UI.ShowPreviewContent`，在 `ResetForTests` 和 `[OnEnteringPlayMode]` 里复位。
  - UI Preview 在挂 overlay **之前**打开它，因为 overlay 可能立刻重开上次记住的文件；`ClearSession` 和 overlay 销毁时关掉。
  - `PromptUGUIDocumentHost.Refresh` 在 `OpenCore` 前后打开它，并在 `finally` 里恢复原值。
- **工具**：
  - i18n 提取跳过预览内容。
  - XSD 声明 `<Preview>`，并把它列入 `controlGroup`。
  - lint 规则不用改：预览节点在 IR 里就是普通子节点。
  - `BuiltinTags` 不用改：`<Preview>` 解析后不留下节点。
- **测试**：
  - `PreviewBlockParseTests`（12 条）、`PreviewBlockTests`（14 条）。
  - EditorOnly 加了两条：`XmlStringScannerTests.Scan_SkipsPreviewContent`、`XsdGeneratorTests.Preview_is_declared_and_listed_among_the_controls`。
  - 全量结果：EditMode 6735/6735、PlayMode 387/387、EditorOnly 544/545。EditorOnly 唯一的失败是一个依赖 Windows 路径的
    fixture，main 上同样失败。
- 在宿主工程中跑通：示例行用 `<Preview>` 包起来以后，UI Preview 里照常显示，游戏里不建。
