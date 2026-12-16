# 列表行：按项选模板、行自己布局、运行期子树先建结构

> 状态：**已实现**（作者同意三项全做；实施记录见 §7）。分支 `perf/virtual-list-rows`。
> 相关：`2026-09-29-scrolllist-virtualization-design.md`（虚拟列）、`2026-11-30-scrolllist-grid-virtualization-design.md`（虚拟网格）、
> `2026-12-12-virtual-list-drag-design.md`（拖动中的行）、`2026-11-30-template-instance-build-cost-design.md`（运行期子树未激活建造）、
> `2026-12-09-scrolllist-table-design.md`（表格模式）。

## 1. 问题

一个数据量大的列表，打开之后的开销在三处。

1. **一个列表只能有一个行模板。** 行有几种形态（分组头、卡片、子项……）时，作者只能把几种形态都写进同一个模板，在 bind 里藏掉用不到的。
   每建一行都把所有形态建全，虚拟列表回收时也不分形态，节点数和建造时间按「形态数」倍增；被藏起来的子树还在每次布局时被 uGUI 逐层走一遍。
2. **虚拟列表滚动时整片重排。** Content 上的布局组让每一行都挂在同一个布局根上：一行进窗口，同步里先强制重排整片 Content（所有已实现的行的
   每个节点），canvas update 又因为 `Leading` / `Trailing` 变了、新行 bind 改了字，再把整片重排一遍。真正需要布局的只有刚绑上的那一两行。
3. **运行期子树逐节点挂进屏幕层级。** `InstantiateNode` 在目标父节点下建根，再把子节点一个个建进去，每建一个节点就当场应用它的属性。
   屏幕层级大、又在 Canvas 下，每个新节点的挂入与写入都比在一棵独立的小树里贵；建和应用交错进行，又比「先建完、再应用」慢。

## 2. 目标 / 非目标

**目标**：

- `<ScrollList itemTemplate="A B C">` 列出多个模板，`BindItems` 按项选模板；行只在同一模板的项之间复用。虚拟列、虚拟网格、普通列表都支持。
- 虚拟列表（列与网格）里，行（格）是自己的布局根：同步只布局刚绑上的行，其余行只挪位置；行里的东西变了只重排这一行。
- 运行期子树（列表行、`Screen.Instantiate`、Carousel 的卡、Tab 绑定的页……所有 `InstantiateNode`）先在层级外建好结构，一次挂回，再应用属性。
- 对外行为不变：行的尺寸、位置、拖动、锚定、贴底、表格、hug、隐藏行的规则、bind 契约全部照旧；建出的层级、组件、属性值与现在逐节点一致。

**非目标**：

- 表格模式的多模板：表格的列按行模板的格子对齐，多模板没有意义，列出多个是错误（§4）。
- 非虚拟列表的布局：它本来就要排所有行，不动。
- 整屏打开（`InstantiateInto`）：本来就是先建结构、再应用属性，不动。
- 延迟实例化、保活、预开界面——作者明确不要。

## 3. 设计

### 3.1 按项选模板（D1）

**XML**：`itemTemplate` 写一个或多个模板名，空白分隔；第一个是默认模板。每个名字照旧按「本文档可见的 `<Template>` → 已注册控件」解析，
任一解析不到照旧报错；同一个名字写两遍是错误。只有 `<ScrollList>` 接受多个名字；`TabBar` / `Carousel` / `Suggestions` 照旧一个。

```xml
<ScrollList id="feed" itemTemplate="FeedHeader FeedCard FeedLine" virtualize="true"/>
```

**C#**：四个新重载，模板选择器是第二个参数（与 key 选择器错开位置，lambda 的参数个数就能区分重载）：

```csharp
list.BindItems(items, item => item.Kind switch
{
    Kind.Header => "FeedHeader",
    Kind.Line => "FeedLine",
    _ => "FeedCard",
}, BindRow, item => item.Id);
```

- 返回 `null` / 空串 = 默认模板。返回一个 `itemTemplate` 没列出的名字，整次推送被拒绝（`ArgumentException`，与 key 为空 / 重复同一路径：
  在列表任何状态改变之前抛出，列表继续显示上一次推送）。选择器每次推送对每项只调一次。
- 不带选择器的 `BindItems` 对多模板列表照旧可用：每项都用默认模板。
- bind 回调照旧对每一行调用；`TSlot` 是所有模板根共同的类型（通常是 `IControl`），某一行的根不是 `TSlot` 时报错与今天相同。

**行**：每行记住自己的模板。

- 虚拟列 / 网格：窗口里保留的行，若它的项（推送之后）要的是另一个模板，就停到池里，换一行。新进窗口的项先从「正在离开窗口」的行里找
  同模板的，再从该模板的池里取，最后才建。池按模板分开。
- 普通列表：第 j 项复用 `remap` 指向的那一行，前提是同模板；否则建新行，旧行退役。
- 模板名列表本身变了（变体）：今天的「模板变了就整表重建」照旧，判据是整串名字（规范成单空格）。选择器在新的名字表里返回未列出的名字时，
  这一项用默认模板并警告一次（ReSolve 里没有推送可拒绝）。

**估高**：虚拟列的估高按模板分开：未量过的项先用同模板已量过的平均高，该模板一个都没量过再用全体平均。一个模板量过的高度不会被当成
另一个模板的估计；一项换了模板，它量过的高度作废。单模板列表的估高与今天完全相同。

### 3.2 虚拟列表的行自己布局（D2）

虚拟列表（`virtualize` 且已 `BindItems`）在第一次推送时进入「行自己布局」：

- **Content 的布局组与 ContentSizeFitter 停用。** 布局组留在 Content 上：行根的 `ApplyCommon`、运行期 lint、包装层判断照旧看到
  「父节点是布局组」（停用的也算，这与列表的池是同一个安排）；它也照旧是摆放的算法——列表直接调用它的四个布局方法
  （`CalculateLayoutInputHorizontal` / `SetLayoutHorizontal` / `CalculateLayoutInputVertical` / `SetLayoutVertical`），这几个方法只读
  各行根上缓存的布局量、写各行根的 RectTransform，不递归进行里。Content 的高度由列表按组算出的首选高写入。`Leading` / `Trailing` /
  `Held` 的语义不变（它们的 `SetDirty` 在停用的组上本来就什么都不做，摆放由列表自己触发）。
- **行是自己的布局根。** uGUI 找布局根时只穿过启用的布局组：行里的任何改动只会重排这一行，不再上溯到 Content。
- **同步只布局新行**：每一轮先横向摆放（定下各行宽度），对刚绑上的行、以及宽度变了的行逐行 `ForceRebuildLayoutImmediate`，
  再纵向摆放（定位置），然后量高。其余行不重排，只被挪到新位置。
- **列的行保持首选高**：虚拟列的每个行根挂一个 `VirtualRowFitter`（`ILayoutSelfController`）。uGUI 重排这一行时（它现在是布局根），
  它先把行高设为行的首选高（与 Content 的布局组原来给它的高度相同：`childControlHeight`、无剩余空间），行内再按新高度排。高度变了，
  或行被单独显示 / 隐藏，它通知列表：列表在本次 canvas update 的 PostLayout 里重新摆放一次（同一帧，后面的行跟着挪，与原来整片重排的
  可见结果相同），模型（估高、`Leading` / `Trailing`）在下一次 tick 照旧追上。
- **网格不需要 fitter**：格子的尺寸就是 `cellSize`，由组的摆放给定；格子里的改动只重排这一格。
- **其他摆放入口**：拖动结束把行放回、落地飞行算终点时，原来对行的父节点 `ForceRebuildLayoutImmediate`；父节点是「行自己布局」的
  Content 时改为让列表摆放一次。`HoldRow` 放手时列表摆放一次。`padding` / `spacing` 等改了（ReSolve），列表立刻摆放一次并在下一次 tick 重新量。
- **hug**：列表 hug 时读的「内容尺寸」改为组算出的首选尺寸（停用的组不再被 `LayoutUtility` 读到）。

### 3.3 运行期子树先建结构（D3）

`InstantiateNode` 改为三段：

1. **建结构。** 根节点照旧建在目标父节点下（它的 `OnAttached` 看到真正的祖先：Tab 的 ToggleGroup、包装层判断都靠这个），
   然后把根（未激活）从父节点上摘下，在层级外建它的所有后代；建完挂回原来的兄弟位。这一段只建 GameObject、挂组件、跑 `OnAttached` 与
   建造期的结构准备（`PreConfigureContent`、承载层、拖放组件、部件收养），不应用任何属性。
2. **应用属性。** 子树已在原位：按 DFS 后序逐节点应用——与原来交错建造时的顺序相同，也与整屏打开的应用顺序相同。所有向上查找
   （所属 Screen、Canvas、列表的 Content 标记、状态源）照旧走真实层级。
3. 登记到 Screen、激活根（`HeldInactive`），延后动作照旧在最外层建造结束时跑。

- 根是 `<Popover>` / `<Show>`（不停用的根）或带 scale 包装层时不摘下：照旧在原位建，但同样先建结构、再应用属性。
- 建造中抛错：根照旧被挂回原位并激活，与今天「半成品留在原处」一致；已建出的节点不再有一部分已应用属性——异常发生前一个属性都没应用。
- 嵌套建造（应用属性时某个 setter 又建了子树）走同样的三段；内层的根挂在外层已在原位的树上。
- `Tab` 的 ToggleGroup：根节点的 Tab 在 `OnAttached` 时已在原位，照旧找到；嵌套在行里的 Tab（建结构时在层级外）找不到时改到第一次应用属性
  再找一次，警告也挪到那时。

## 4. 错误与 lint

| 情况 | 时机 | 结果 |
|---|---|---|
| 选择器返回未列出的名字 | 推送 | `ArgumentException`，整次推送被拒绝（经 R3 记录），列表保持上一次推送 |
| `itemTemplate` 同一个名字写两遍 | setter | `ParseException` |
| 表格（有 `<Column>`）列出多个模板 | setter / CLI | `ParseException`；CLI `PUI-TABLE-TEMPLATE` |
| 变体切换后选择器返回未列出的名字 | 同步 | 该项用默认模板，警告一次 |

Lint 里读 `itemTemplate` 找行模板的规则（拖动柄、拖放、字号下限、表格行）改为对列出的每个名字分别检查。

## 5. 测试

- 多模板：行是所选模板的实例；滚动 / 推送后每个已实现的行与它的项同模板，没有任何一个行对象先后服务过两个模板；未列出的名字拒绝推送且
  列表不变；`null` 用默认；带 key 推送中项换模板，换行；普通列表、网格同样；表格与重名报错；估高按模板。
- 行自己布局：推送后 Content 的组与 fitter 停用；滚动一步只布局进窗口的行（行上挂计数探针，旧行计数不变，canvas update 之后也不变）；
  行内容从外部变高 / 行被外部隐藏，在同一次 canvas update 里后面的行跟着挪；hug、拖动放回、贴底、表格、网格的既有用例不变。
- 运行期子树：后代的 `OnAttached` 在层级外、属性应用在原位；应用开始时整棵结构已经在；建造失败时根挂回原位并激活；`RuntimeSubtreeParityTests`
  的逐节点对照照旧通过；嵌套的 Tab 照旧入组。
- 基准（`PromptUGUI.Tests.Perf`）：多形态行用一个模板 vs 按形态分模板的推送与滚动；记录在 §7。

## 6. 文档

- XML skill：`<ScrollList>` 的 `itemTemplate` 行（多个名字）；`reference/virtualize.md`（多模板、按模板估高、行自己布局对外不可见的部分只写结论）；
  `reference/controls-table.md`（表格只能一个模板）。
- C# skill：**List / option push** 的新重载与速查表。

## 7. 实施记录

三个提交，顺序 D3 → D1 → D2。

**基准**：`ScrollListRowFormsBenchmark`（`PromptUGUI.Tests.Perf`）。300×500 的虚拟列，四种形态的行：分组头、卡片（约三十个节点）、
单行、分组摘要。滚动一步 37 px，前 80 步不计，等各池攒满。桌面编辑器 EditMode，取三轮中位数，单位 ms。

| | 首推（含 canvas update） | 滚一步：列表同步 | 滚一步：canvas update |
|---|---|---|---|
| main，一个模板、bind 里藏三种形态 | 231–242 | 4.27 | 4.70 |
| 本分支，同一写法 | 94–124 | 0.65 | 0.17 |
| 本分支，每种形态一个模板 | 44 | 0.52 | 0.10 |

条数 200 与 2000 的结果相同。滚一步省下的主要是 D2：原来每一步都把整个窗口重排两遍。首推省下的来自 D3 与 D2；D1 又把每行的节点数
降到它自己那一种形态。

**偏离 / 补充**：

- D3 的收益比设计时估的小。属性应用必须回到真实层级里做（所属 Screen、Canvas、列表标记、状态源都要向上找），只有建结构这一段在层级外。
  在一个约两百节点的行上，比原来的交错建造快约 15%。全部放到层级外更快，但要改写每一处向上查找，没做。
- 列表自己摆放时，要先把 Content 的高度设成组算出的首选高，再让组纵向摆放：组按 Content 当前的高度分配主轴。原来由 ContentSizeFitter 先做这一步，它是 self controller。
- `VirtualRowFitter` 带 `[ExecuteAlways]`：UI Preview、EditMode 下也要收到 `OnEnable` / `OnDisable`（行被单独显示 / 隐藏）。
- 两处测试原来用 `ForceRebuildLayoutImmediate(Content)` 模拟「一次布局」，组停用后这一步什么都不做，断言会空过。现在改为走列表自己的摆放：
  拖放测试用 `ScrollList.RelayoutFlow`，网格的变体测试用 `Canvas.ForceUpdateCanvases`。
- 在宿主工程中跑通 EditMode / EditorOnly / PlayMode 全量回归。
