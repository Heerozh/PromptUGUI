# 打开 Screen 的成本

> 状态：**已对齐**（2026-11-30 作者同意按 §3 的顺序做，跳过 plan 直接实现）。分支 `perf/screen-open`。
> 相关：`2026-11-30-template-instance-build-cost-design.md`（运行期子树改成未激活时建——本文把同一件事推到整屏）；
> `2026-06-02-state-color-absolute-modulate-design.md`（`*Modulate` 的扇出）；`2026-06-13-gradient-color-design.md`（颜色解析）。

## 1. 问题

`Tests/Perf/ScreenOpenBenchmark`：一块约 220 个节点、全靠 `<Style>` 类与模板装扮的大屏（虚拟卡片网格、属性行、chips、可折叠区），打开后往网格推
100 项（首窗 48 张卡）。编辑器里（9 轮中位数）：解析 + 展开 3.8 ms、打开 79 ms、首推 125 ms、之后的画布更新 48 ms、重开 92 ms。

用临时计时器拆开（只在本地分支上，量完即删），可以去掉的有四块：

1. **整屏在激活的树上应用属性。** `Screen.Open` 先在未激活的根下建结构，`SetActive(true)` 之后才应用属性——当初是为了量字时 TMP 已经
   `Awake`。代价是每写一个属性都要标脏、沿父链找布局组：同一种控件，在整屏里 `ApplyCommon` 每个 150–260 µs，在卡片里（运行期子树，未激活时
   应用）只要 15–33 µs；设文字、设字号同理。应用占了打开的四分之三。
2. **颜色每次都重新解析。** `UI.Theme.ResolveSpec` 每次都重拆渐变、`/alpha`、查主题链，7–9 µs 一次，开屏加首推约一千次。
3. **程序化面板的重复功。** 建面板、写颜色与形状、刷材质参数（平均每块 1.4 次）合计是建卡里最大的一块。
4. **`*Modulate` 每个 Graphic 一个 reactor。** 一张卡 17 个组件、17 份订阅，装一次约 0.25 ms。

另有一块没拆开：画布更新里 Unity 的 `Layout` 占 28–39 ms，是单项最大，单独查（§3.5）。

## 2. 目标 / 非目标

**目标**：上面四块；打开后的层级、组件、属性值、交互状态与现在逐节点一致；`Screen.Open` 对外的时序不变（返回时已激活、`OnOpened` 前后关系、
初始隐藏仍在测量之后）。

**非目标**：路由保活；`new GameObject` / `SetParent` 本身（卡片里每个节点 24 µs、单测 9 µs，原因待查）；TMP 自己的建网格。

## 3. 设计

### 3.1 整屏也在未激活时应用（D1）

- `Screen.Open` 的顺序改为：建结构（根未激活）→ 激活的 Add 块 → **应用属性（根仍未激活）→ 激活根** → 算缩放（`RecomputeFactorScale` /
  `ApplyScales`）→ pixel snap → 延后的初始隐藏 → 其余照旧。只挪了「激活根」这一行。
- 激活放在「打开中」窗口（`IsOpening`）之内：触发器与 `<Show>` 在 `OnEnable` 时回放状态，看到的是「这是初态」而不是「用户刚改了」，与今天应用时
  的判断一致。
- 激活放在算缩放之前，与今天相同。激活不改根的尺寸（画布在未激活时已量好），不触发尺寸回调；在应用中途建了声明 `Nx` 的运行期子树时，
  `_hasFactorScale` 在激活前就已为真——这是唯一与今天不同的地方，有用例守着「整屏不多应用一遍」。
- **可行性**：`TmpPrimer` 之后，未激活的 TMP 量得准（`Screen` 里那段注释已写明「历史原因如此，现在延后只为顺序」）；运行期子树已经这样做了，
  对照测试兜着。
- **对照**：留一个只给测试用的内部开关（`Screen.ApplyOnActiveTreeForTests`）切回旧顺序；`ScreenOpenParityTests` 对一组整屏样本分别用新旧
  顺序打开，按运行期子树那套两段比对（建好时；把隐藏节点全部显示出来之后）逐节点比较。快照不比关闭的 Graphic 的 CanvasRenderer 色：它不绘制，
  旧顺序会在程序化 Btn 退役的宿主 Image 上留下 Unity ColorTint 的默认禁用色（应用 `interactable='false'` 时它还是目标图），新顺序不留。
- **读激活树的工作等树激活。** `TmpPrimer` 让未激活的 TMP 量得准，但布局组（VStack 等）的首选尺寸在未激活时一律是 0，未激活的 TMP 也没有
  生成字形。应用属性时要读这些的是 `<Animation>` 的首次 Fire / 建立状态：`hug` 端点要量内容（静止的 `reveal-from='hug'`、`checked` 初始为开、
  默认的 `reveal-to='hug'`），`char-*` 通道要读字形。新增 `Screen.WhenLive(control, action)`：整屏打开时排到 `SetActive(true)` 之后立刻执行
  （在缩放与推迟的初始隐藏之前，和旧顺序在应用中途读的时机一致，被绑定隐藏的页此时仍显示）；运行期子树里排到建完、激活之后（`DeferAfterBuild`，
  若它本身在一块还在打开的屏里，再排到屏激活之后）；其余情况立即执行。`Animation` 在树未激活时应用，就把「静止状态 + 触发器订阅」按原顺序一起
  交给它；打开时的 Fire 仍在打开窗口内，补间照样扣到下一帧。运行期子树从 #191 起就在未激活时应用，`itemTemplate` 行里的 `reveal-from='hug'`、
  `char-color` 一直不对（无用例覆盖），这一改一并修好。
- **出生前的状态变化也算初态。** `BornFrame` 在 `OnEnable` 记出生帧，出生帧内的状态变化直接到位、之后的才淡入。应用属性时 Toggle 还没启用，
  作者写的 `isOn='true'` 被当成后来的勾选、勾淡入（运行期子树同样从 #191 起如此）。`BornFrame.IsCurrent` 把「还没记出生帧」也算作出生帧：
  控件出生前发生的事就是它的初态。其余用 `BornFrame` 的地方（Selectable 的状态过渡只在激活后发生、reactor 首次配置即记、ScrollList 在
  `OnAttached` 记）不受影响。
- **焊接组按块自己的开关数成员。** `GlassGroupPanel` 打包时跳过 `!isActiveAndEnabled` 的成员，本意是去掉被 Variant 隐藏的块；应用属性时整屏
  未激活，一个都打包不上（画布重建时才补上，打开后材质不就绪）。成员都是组的兄弟节点，改看 `activeSelf && enabled`：组在画时与原判断等价。

### 3.2 颜色解析缓存（D2）

- `ResolveSpec(value)` 的结果按原串缓存；主题库有任何变化（切主题、注册 / 重载主题、改颜色 token）都整表作废（`ThemeStore` 加一个版本号）。
- 解析失败（抛异常）不进缓存。`ColorSpec` 是 `readonly struct`，只有定长字段、没有数组，缓存安全（已核实）；解析只依赖当前主题、
  `ThemeStore` 和不可变的具名颜色表。`ThemeStore.Version` 在注册 / 替换、按 src 重载、重解 base 链、清空时递增。表满 4096 条整表清空，
  防代码里逐帧拼出来的颜色把它撑大。

### 3.3 程序化面板（D3）

实现时先用计时器把建面板、写属性、刷材质拆细，再去掉其中的重复功。以基准量出来的为准，每一刀单独记录。

**实测（D1、D2 之后，首推 48 张卡）**：Frame 懒挂面板 384 次共 10 ms（每次 26 µs）；程序化 Btn 建 `__Surface` 48 次共 3.7 ms（每次 75 µs）；
真正重建材质 432 次共 5.7 ms，其中材质缓存 `Acquire` 4.6 ms（每次 10 µs）、`BuildParams` 0.9 ms；面板 `OnEnable` 258 次共 1.9 ms；标脏
1200 次只有 0.4 ms。「平均刷 1.4 次」是调用次数，多出来的都是空返回（几乎为零）：每块面板只真重建一次。所以预期里的三条都不用做。

**做的一刀**：`PanelParams` 约 700 字节，`Acquire` 命中时查两次字典（`TryGetValue` + 写回新的值类型 `Slot`）、每次重算哈希（0.8 µs）、
拷贝大结构体；`Release` 同样。改为构造时算好哈希存在结构体里，`Slot` 改成类、引用计数原地加减：命中与释放都只查一次。微测（同一组参数
反复取放）：`Acquire` 4.1–5.6 → 1.1–1.2 µs，`Release` 3.9–5.9 → 1.1–1.2 µs。挂组件与建节点是 Unity 原生开销，库这一层不动。

### 3.4 `*Modulate` 扇出合成一个组件（D4）

- 控件的底图（`targetGraphic`）上那一个 reactor 同时持有扇出列表：一份订阅、一条乘色补间驱动整张列表；不再给每个后代 Graphic 挂组件。
- 行为不变：底图的填充（绝对色 / 选中底色）、乘色、首帧直接到位、渐变与跨透明直接切、TMP 子网格同步、目标被销毁时的补间安全、`SetBase` /
  `SetSelected`；离开扇出的 Graphic（被剪枝、被别的 Selectable 接管）照旧把乘色复位到白。
- **实现**：`Configure` 的 `ownsFill` 换成 `fanOut`（本轮安装找到的后代列表，安装器用一张静态临时表传入，reactor 自己拷一份）。`SetFanOut`
  在订阅之前做：离开的复位到白，新加入的先取目标图当前的乘色，然后订阅时的重放把整组画到当前状态。乘色写入（`WriteTint`）一次写目标图与整个
  扇出，补间绑在 reactor 上，逐个 Graphic 判空。安装器在遍历后代时，把任何不在目标图上的 reactor（程序化面板接管或交还目标图之前留下的）
  `Detach`——它的扇出随之复位，由新目标的 reactor 接手。`GetComponent ?? AddComponent` 改成 `TryGetComponent`。
- **实测**：每张卡的 reactor 从 17 个（§1）降到 1 个，基准首推后整屏共 69 个（打开时 21 个 + 每张卡 1 个）。同时段交替两轮，首推 48 张卡 改前 120.5 / 115.9 ms、
  改后 113.6 / 96.4 ms；打开与重开分不出差别（整屏里带 `*Modulate` 的按钮少）。

### 3.5 画布更新里的 Layout（调查）

做完上面四项后单独拆：布局组里 TMP 的尺寸查询、嵌套布局组、库自己的 `ILayoutElement`（hug / clamp / LayoutLink）各占多少。结论另记，不在本文实现。

## 4. 行为变化

1. 自定义控件在整屏里的 `[UIAttr]` setter、`OnAfterApply` 也在未激活状态下运行（运行期子树已经如此），组件的 `Awake` / `OnEnable` 在应用完之后；
   这些钩子里查布局（`LayoutUtility` 等）得 0。C# skill 的 Custom controls 一节改成「整屏与运行期子树都这样」。
2. 关屏时 reveal 补间还在跑：取消补间也会走结算回调，回调访问已销毁的宿主抛 `MissingReferenceException`（原有 bug，对照样本里编辑器版 Toggle
   在画布更新时补发 `onValueChanged` 才暴露）。结算回调在宿主已销毁时直接返回。
3. 其余三项不改外部行为。

## 5. 测试

- D1：测试控件记录整屏打开时 setter / `OnAfterApply` 的 `activeInHierarchy`（改后为 false，打开后为 true）；声明了 `Nx` scale 的屏打开时不多跑一遍
  ReSolve；`ScreenOpenParityTests`（新旧顺序，样本覆盖各类控件、绑定页的 TabBar、Pages、Toggle 组、禁用的 Btn、开场 Animation、带 scale 的 Text、
  hug 的栈、基准里那块大屏）。
- D2：同一原串第二次不再解析；切主题、改 token 后重新解析；解析失败照抛。
- D3、D4：现有的面板 / 状态视觉用例全绿；D4 加「一张卡只有一个 reactor」「离开扇出的 Graphic 复位」等。
- 每项之后跑 `ScreenOpenBenchmark` / `TemplateInstanceBuildBenchmark`；最后 main ↔ 分支交替比两轮。

## 6. 提交

1. test(perf)：`ScreenOpenBenchmark`（已提交）。 2. docs：本 spec。 3. D1。 4. D2。 5. D3。 6. D4。 7. Layout 调查结论与实施记录。
