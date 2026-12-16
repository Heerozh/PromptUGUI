# 列表行：按项选模板、行自己布局、运行期子树先建结构 —— 实施计划

> Spec：`docs~/superpowers/specs/2026-12-16-virtual-list-rows-design.md`。分支 `perf/virtual-list-rows`（从 main 切出）。
> 每一步：先写测试并确认红，再实现到绿；改完代码跑 `.lint` 的 `dotnet format --verify-no-changes --severity warn`。
> 三项各自一个提交，顺序 D3 → D1 → D2（D3 最独立；D2 改动面最大，放最后，跑全量时前两项已稳定）。

## 1. D3 运行期子树先建结构

- 红：`Tests/EditMode/Application/RuntimeSubtreeStructureFirstTests.cs`——探针控件记录 `OnAttached` 时是否在目标父节点之下、setter 时是否在原位、
  setter 时后面的兄弟节点是否已建；建造失败时根挂回原位并激活；嵌套在行里的 Tab 入组。
- 实现：`ScreenInstantiator.InstantiateRecursive` 加「摘下根」的开关；`InstantiateNodeCore` 收集 DFS 后序、挂回后逐节点应用；
  `Tab` 找不到组时推到第一次应用。
- 回归：`RuntimeSubtreeParityTests` / `RuntimeSubtreeBuiltInactiveTests` / `InstantiateNodeTests` / 全量 EditMode。

## 2. D1 按项选模板

- 红：`Tests/EditMode/Controls/ScrollListRowTemplatesTests.cs`（虚拟列、网格、普通列表、错误）、`VirtualLayoutModelTests` 加按模板估高、
  `TableRulesTests` 加多模板。
- 实现：Core 里一个拆名字的小工具（lint 与运行期共用）；`ItemBinding` 带选择器与每项模板下标；`ScrollList` 的工厂数组、按模板的池、
  `Reconcile` / `TakeRow` / `Rebuild` 认模板；`VirtualLayoutModel` 的按模板估高；表格 / 重名报错；lint 规则逐名检查。

## 3. D2 行自己布局

- 红：`Tests/EditMode/Controls/ScrollListRowLayoutTests.cs`——推送后组与 fitter 停用；滚动一步只布局新行（计数探针）；外部改高 / 隐藏在同一次
  canvas update 里生效；hug。
- 实现：`ScrollList` 的「行自己布局」入口与浅层摆放；`VirtualRowFitter`；PostLayout 重摆（`ICanvasElement`）；拖动 / 落地飞行的摆放入口；
  hug 的内容尺寸；网格同样。
- 回归：全部虚拟列表 / 拖放 / 表格 / hug 用例，EditMode / EditorOnly / PlayMode 全量。

## 4. 基准、文档、PR

- `PromptUGUI.Tests.Perf` 加基准：多形态行一个模板 vs 分模板，推送与滚动。
- 文档：XML skill、`reference/virtualize.md`、`reference/controls-table.md`、C# skill；spec §7。
- `UIXmlLint` CLI 跑 `Runtime/Resources/`；开 PR（不写宿主的任何具体内容）。
- 宿主：拆分行模板、改 bind、改 `<Preview>` 示例、跑宿主测试与 lint；结果只在对话里汇报。
