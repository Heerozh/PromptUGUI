# `<Progress>` 瘦身 —— 实施计划

> Spec：`docs~/superpowers/specs/2026-12-16-progress-slim-design.md`。分支 `perf/progress-slim`（从 main 切出）。
> 每一步：先写 / 改测试并确认红，再实现到绿；改完代码跑 `.lint` 的 `dotnet format --verify-no-changes --severity warn`。

## 1. 基准（不改行为）

- `Tests/Perf/ProgressBuildBenchmark.cs`：七种形态，每种一个以 `<Progress>` 为根的模板，`Screen.Instantiate` ×200、7 轮中位数，
  输出 GameObject / 组件数与每条的建造、画布更新耗时。在改动前跑一次，数字记进 spec §1。

## 2. 红：结构测试

- `Tests/EditMode/Controls/ProgressStructureTests.cs`，覆盖 spec §4 列的各条：形态 → 节点集合；面互为兄弟、只激活一张；
  `MaskWrapper` 只在有遮罩时出现、首建不挪；运行期第一次要遮罩时按顺序挪入；乱序建面后的绘制顺序；框没开时 `frameRadius` 不画；
  后建的面带上 `tint` 与渐变；Variant 来回只切显隐；首个 pass 的原生尺寸来自 sprite。
- 只通过 `Progress` 上的 internal 只读访问器（各层两张面、`MaskWrapper`）与节点名找节点，不依赖 `transform` 路径以外的实现细节。

## 3. `ProceduralSurface` 面模式

- 新构造 `(Func<ProceduralPanel> create, Func<ColorSpec> restingFill)`；`EnsurePanel` 走工厂；`Reconcile` 在面模式下不拉回第 0 位、
  默认填充取静止色；没有宿主 Image，`Retire` / `Restore` 自然是空操作。
- `ProceduralControl`：`private protected virtual ProceduralSurface CreateSurface()`；`AddInnerSurface(Func<ProceduralPanel>, Func<ColorSpec>)`。

## 4. `Progress` 重写层管理

- 状态字段：各层 sprite 与「声明了」标志、`ColorSpec`、`tint`；面字段：三个 Image 面、三个面板、`MaskWrapper`。
- `OnAttached` 不再建任何子节点。
- setter：记状态 → 推给已有的面 → pass 外立即 reconcile。
- `OnAfterApply`：遮罩判断（必要时建 `MaskWrapper`）→ 路由 `radius` / `frameRadius`（框开着才声明）→ 表面 reconcile（建 / 切 SDF 面）
  → 位图面的建 / 切 → 值的 rect 或 cut。
- 建面后按固定顺序重排兄弟；`EnsureMaskWrapper` 把已有的底 / 填充面按顺序挪入。
- `GetNativeSize` 读记着的 sprite。

## 5. 迁移老测试

- 换路径：`ProgressTests`、`ProgressFillSurfaceTests`、`InnerLayerRadiusTests`、`AttributeReversibilityTests`、`GradientColorAttrTests`、
  `ImageTintTests`；`ProgressTests.Empty_Progress_Has_MaskWrapper_Fill_Frame_Children` 改成新结构的断言。
- `ProceduralSurfaceRolloutTests`：Progress 单列（面模式），补一条面模式契约。

## 6. 回归与文档

- EditMode / EditorOnly / PlayMode 全量；宿主工程里打开带大量属性条的界面量一次（结果只在对话里汇报）。
- 文档：XML skill 组件表、`reference/controls-progress.md` 的遮罩表；spec §6 实施记录。
