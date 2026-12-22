# PromptUGUI 最佳实践

[English](BEST_PRACTICES.md) | [中文](BEST_PRACTICES.zh.md)

## 1. 初始化最佳实践

用 `[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]` 把解析器、缩放、主题、语言一次性配好：

```csharp
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;

public static class UIBoot
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Init()
    {
        // ① 解析器：.ui.xml / .po / SpriteSet 全部走 Addressables
        UI.UseAddressableResolver();
        UI.Locale.UseAddressableResolver();
        _ = SpriteResolverHelpers.UseAddressableSpriteSetResolver(
            new[] { "SpriteSets-Common", $"SpriteSets-{UserConfig.Language}" });

        // ② 如果是像素游戏：整数倍像素对齐缩放 + 缩放下限
        UI.DefaultScaleMode = ScaleMode.Pixel;
        UI.MinPixelScale = 1.0f;

        // ③ 全局模板/主题库（含 <Theme>）在 PromptUGUI_Settings.asset → Common Libraries 里声明，
        //    首次 LoadDocumentAsync 会自动装载；这里预热一下让首屏前主题就能解析，再设主题（Set 可先于装载完成）
        _ = UI.EnsureCommonLibrariesAsync();
        UI.Theme.Set("dark");

        // ④ 用项目自定义对话框覆盖内置 MessageBox
        MessageBox.XmlSrc = "UI/Modals/MessageBox.ui.xml";

        // ⑤ 应用语言：同步返回，.po 后台异步加载
        UI.Locale.Set(UserConfig.Language);

        // ⑥（可选）启用手柄 / 键盘方向导航 + 焦点光标。opt-in：装上设备检测 + 确保单个
        //    EventSystem。鼠标保持 Pointer 模式；按方向键/摇杆才切到 Directional 并在焦点控件上
        //    显示光标。不调这一句，整套导航特性处于休眠。
        UI.UseGamepadNavigation();
    }
}
```
无论单机还是在线游戏，AA 都是推荐路线，方便加载和日后维护。

`Theme.Set` / `Locale.Set` / SpriteSet resolver 都是 **order-independent**：可以 fire-and-forget（`_ =`）启动加载、紧接着 `Set`，等资源加载完成会**自动重刷所有已打开的界面**。所以 boot 里无需 `await`，也不怕顺序。

**可选（`ScaleMode.Pixel`像素艺术模式）**：让 Canvas 按整数倍缩放，sprite 永远整数像素对齐。也可在XML `<Screen>` 标签里，单独写 `scale-mode="auto"`或`"pixel"`。

---

## 2. 加载、打开界面 + C# 交互

**界面用 `AssetReferenceT<TextAsset>` 槽**：Inspector 拖资源，不手敲字符串 key。

```csharp
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;

public class MainMenu : MonoBehaviour
{
    [SerializeField] private AssetReferenceT<TextAsset> _xml;   // Inspector 拖入 .ui.xml

    private async void Start()
    {
        await UI.LoadDocumentAsync(_xml);     // 解析 + 展开模板 + 注册；Editor 下自动热重载
        var screen = UI.Open("MainMenu");     // 实例化 GameObject，返回 IScreen

        // 接线：每个订阅都要 .AddTo(screen)
        screen.Get<Btn>("play").OnClick
              .Subscribe(_ => Game.Start())
              .AddTo(screen);

        screen.Get<Toggle>("mute").OnValueChanged
              .Subscribe(on => Audio.Mute = on)
              .AddTo(screen);
    }
}
```

**`.AddTo(screen)` 是硬规矩。** R3 订阅必须绑到 Screen 生命周期。漏了 → Close 后订阅仍存活、持有已销毁的 GameObject，下次 Open 产生幽灵回调。

**动态列表用 `BindItems` / `BindOptions`**（数据驱动，不要手动 new 子节点）：

```csharp
screen.Get<Dropdown>("quality")
      .BindOptions(Observable.Return(new[] { "Low", "Medium", "High" }))
      .AddTo(screen);

screen.Get<ScrollList>("inv").BindItems(player.Inventory, (slot, item) =>
{
    slot.Get<Text>("label").TextValue = item.Name;
}).AddTo(screen);
```

> 超过一两个界面，就用 `UI.Router`（§3）统一驱动开关，而不是到处直接 `UI.Open` —— 上面的 `Get` / `AddTo` / `BindItems` 接线两种方式完全一样。

---

## 3. Router 深度链接导航

**所有界面都通过 `UI.Router` 管理，不要到处散落 `UI.Open` / `UI.Close`。** 在 boot 里**一次性**用稳定的 `name` + 固定的 `parent` 注册每个可导航目标，之后一律按名字导航。每次调用 router 都会 reconcile（重整）当前界面链 —— 点按钮打开和深度链接打开走的是**同一条**代码路径，结果永远一致。

```csharp
// Boot：一次性声明整张导航图
UI.Router.Scheme = "myapp";                                    // 可选的深链 scheme

UI.Router.Map("home",     src: "screens/Home");                // 根页面
UI.Router.Map("details",  src: "screens/Details", parent: "home",
    onEnter: (s, q) => s.Get<Text>("title").TextValue = q.Get("name", "—"));
UI.Router.Map("settings", src: "screens/Settings",
    present: RoutePresent.Modal, parent: "home");              // 覆盖式面板，ESC→Back
UI.Router.MapTab("deals", parent: "home", tabId: "bar/deals"); // 选中 home 里的某个 <Tab>
UI.Router.MapPrompt("rename", parent: "home", run: async (q, ct) =>
{                                                              // 纯异步流程，没有自己的界面
    var name = await InputBox.Open("新名字", initial: PlayerName, ct: ct);
    if (name != null) await Api.Rename(name);
});
```

```csharp
// 按名导航 —— 按钮和深链结果完全一致
await UI.Router.Open("details");
await UI.Router.Navigate("myapp://details?id=42");             // 深度链接 / URL 形式
await UI.Router.Back();                                        // 回父节点；根节点时空操作
await UI.Router.Reset();                                       // 关闭整条链

UI.Router.Current;   // 链顶名字（空链时 null）
UI.Router.Chain;     // root→top，如 ["home","details"]
UI.Router.Changed += () => Persist(UI.Router.Chain);           // 每次 reconcile 后触发
```

**四种呈现方式：** `Page`（全屏）、`Modal`（覆盖式，ESC→`Back()`）、`Tab`（选中宿主 Page/Modal 里的 `<Tab>`）、`Prompt`（如 `InputBox` / `MessageBox` 的异步流程，返回即自动出栈）。

**共存硬规矩：**

- **router 管理的界面只能经 router 打开。** 直接 `UI.Open(...)` 会绕过 reconcile、破坏链状态。§2 的接线（`Get<T>` / `.AddTo` / `BindItems`）照旧 —— 写在 `onEnter` 里或 `Open` 返回之后即可。
- **Modal 路由的关闭按钮调 `UI.Router.Back()`**，不是 `UI.Close(...)`（ESC 监听已自动这么做）。
- **临时浮层**（`MessageBox` / `InputBox` / `Loading` / `Toast`）不归 router 管，reconcile 时会被自动关掉，所以深链无法从它们底下溜过去。
- **同一目标、两个入口。** 流程只注册一次（如上面的 `rename` Prompt），`OnClick` 和 `Navigate(...)` 都触发它 —— 绝不复制打开逻辑。

**Guard** 同步否决导航 —— 比如有未保存改动时禁止离开：

```csharp
Func<string, bool> guard = target => !HasUnsavedChanges;       // 返回 false → 抛 NavigationRejectedException
UI.Router.AddGuard(guard);                                     // RemoveGuard(guard) 按引用移除
```

---

## 4. 主题颜色

**颜色走主题 token，不要硬编码十六进制。** 在 `<Theme>` 里定义命名色，任意 `color=` 属性按名引用；切主题时所有界面自动重新着色。

```xml
<PromptUGUI version="1">
  <Theme name="light">
    <Color name="primary"    value="#ff8800"/>
    <Color name="on-primary" value="#ffffff"/>
    <Color name="bg"         value="#f0f0f0"/>
  </Theme>
  <Theme name="dark" base="light">
    <Color name="primary" value="#cc6600"/>
    <Color name="bg"      value="#10141c"/>
    <!-- on-primary 未重定义 → 沿 base="light" 继承 -->
  </Theme>
</PromptUGUI>
```

```xml
<Image color="bg"/>
<Text  color="on-primary">开始</Text>
<Btn   color="primary">购买</Btn>
```

```csharp
UI.Theme.Set("dark");   // 运行时切换，已打开界面自动重刷
```

- 主题文件作为公共库注册（`PromptUGUI_Settings.asset → Common Libraries`，§1）或用 `<Import src="themes/main"/>` 引入。
- **token 优先于字面量**：注册了名为 `red` 的 token，`color="red"` 就解析成它。
- 单主题项目可省略 `Theme.Set`，加载后自动选中那一个。

---

## 5. 精灵：用 .pxl 制作 + SpriteSet 打包

**共享图标和 UI 切片建 SpriteSet**（`Create → PromptUGUI → Sprite Set`，设 `setName` + 源目录），XML 里按名引用，打包时**只含被 XML 引用到的图**（package-time pruning）：

```xml
<Icon name="Solar16Bold:Essentional, UI/Crown" color="primary" size="16x16"/>
<Image sprite="UI:Button-Small"/>
```

- `<Icon>` 只能用 `setName:icon-name` 格式
- `<Image sprite=>` 等控件：
    - **`setName:icon-name`格式** 走SpriteSet图集
    - **`ui/dialog` 格式** 走 `Resources.Load`（适合一次性 / 原型）。
- 改完跑 `Tools → PromptUGUI → Sprite → Sync Atlases` 打包引用到的图。

**所有 UI 美术（图标、9-slice 边框、按钮皮肤、徽标）优先用 `.pxl` 像素网格文本来制作。** `.pxl` 是纯文本：一份调色板 + 一张字符网格，一个字符一个像素。把它丢进 SpriteSet 的源目录，Unity 就把它导入成点采样 Sprite，**Sync Atlases 打包方式和 PNG 完全一样**，XML 也用同样的 `set:key` 引用。

```
# Frames/panel.pxl —— 8×8 圆角边框，3px 9-slice
palette: @ui
ppu: 16
chars:
  K: night
  H: cloud
border: 3,3,3,3
grid:
  .KKKKKK.
  KHHHHHHK
  KHHHHHHK
  KHHHHHHK
  KHHHHHHK
  KHHHHHHK
  KHHHHHHK
  .KKKKKK.
```

```xml
<Image sprite="UI:Frames/panel" mask="self"/>
```

为什么 `.pxl` 是制作精灵的首选：

- **是大模型能写、能自查的纯文本** —— 可逐行重读网格、逐像素修；导入报错带行号。
- **9-slice `border:`、`ppu:`、`tiled: true` 提示都写在文件里。** `tiled` 会让 sprite 自动用 `Image.Type.Tiled` 渲染（四角固定、边/中心重复）—— 正是有方向纹理的边框（藤蔓、木纹、锁链）需要的。
- **`.gpl` 调色板强制全项目配色一致** —— 改一次调色板，所有引用它的 `.pxl` 一起换色。
- **可与美术工具往返** —— `.pxl` 的 Inspector 有 *Export PNG* / *Sync from PNG*（`.pxl` 文本始终是 `border` / `ppu` / palette 的事实来源）。
- **甜区 ≤48×48** —— UI 装饰件，不是大插画。用能看清的最小尺寸画，显示大小交给 `ppu` / 缩放。

> 完整格式、调色板工作流和像素画规范见 **authoring-promptugui-pxl** skill。

**依然是推荐使用AA包** ：把 SpriteSet 设为Addressable，给 SpriteSet 资源打 Addressables label，Addressables 自动拉取依赖的 SpriteAtlas：

```csharp
// 多 label 默认 Union（并集）：通用图集 + 当前语言图集
await SpriteResolverHelpers.UseAddressableSpriteSetResolver(
    new[] { "SpriteSets-Common", $"SpriteSets-{lang}" });
```

> 一个 label 可对应多个 SpriteSet。可 `await`（无空图闪烁），也可 fire-and-forget（加载中 `<Icon>` 静默留空、下完自动重刷）。

**Sprite命名最佳实践：** 大模型选 sprite 时看不到图，只看得到那个字符串名字。因此命名要按语义角色/意图起，绝不要按外观（蓝、圆、3号、frame_02）起。
比如低存在感的图标按钮： `UI:Button/SmallIcon-Ghost-Frame` / `UI:Button/SmallIcon-Ghost-MaskBg`.

---

## 6. 多国语言 & 字体

始终设置多国语言，PromptUGUI 支持自动翻译，多国语言是免费的。

Project 右键 → Create → PromptUGUI → Settings，设置有哪些语言和对应的字体Type 。

**源文本即 key，零键名。** XML 里写什么，什么就是 msgid；代码里用 `UI.Tr(...)` 包裹：

```xml
<Text>开始游戏</Text>                <!-- 文本本身即 msgid，自动提取 -->
<Text tr="false">{{playerName}}</Text>   <!-- 玩家名等不翻译 -->
<Btn ctx="door">Open</Btn>           <!-- ctx 给「同字不同义」消歧 -->
```

```csharp
var label = string.Format(c, UI.Tr("Total: {0:C}"), price);   // 代码里的字符串也进 .po
```

**翻译用的 System Prompt 放进文件。** 术语表、语气、命名规则都写在 System Prompt 里，会跟着游戏一直改。在 Project Settings → PromptUGUI → Translation 点 **Move to File...**，prompt 就搬到一个文本文件里（默认 `ProjectSettings/PromptUGUI.TranslationPrompt.md`），git 里能逐行看修改历史。

**给译文留余地。** 中文 2 个字译成英文常有 8–12 个字母。三件事分开做：译文先写短（System Prompt 里写上长度上限和缩写表）；按钮样式统一写 `wrap="false" autosize="true"`、单行 `<Text>` 写 `wrap="false" autosize="true"`，超一点的自己缩、超太多的断在省略号上；还放不下的个别地方用语言变体（`fontSize.en="6"`、`width.en="60"`），别的语言不受影响。

**字体走 Settings 注册的 font type，不是文件路径。** 切语言时也会自动切换 `TMP_FontAsset`：

```xml
<Text font="title">设置</Text>
```

**`.po` 走 AA是最佳实践**：执行一遍 `Tools → PromptUGUI → I18n → Setup Addressables for Locale PO Files` ，它会自动给.po打 `Locale:<locale>` label，打完后整个目录即可移出Resource目录。运行时：

```csharp
UI.Locale.Set("en");              // 同步；下载中先显示 msgid，下完自动重刷
await UI.Locale.SetAsync("en");   // 等下载 + 重刷完成（之后要立刻读 UI.Tr 时用这个）
```

> **带文字的 SpriteSet 按语言拆 label**（`SpriteSets-zh-Hans` / `SpriteSets-en`），启动时只挂当前语言那份 —— 即 §1 里的 `$"SpriteSets-{lang}"`。

---

## 7. XML 书写最佳实践

**`<Screen>`：用 `reference` + `reference.portrait` 让一份 XML 同时供横竖屏。** `reference` 是设计分辨率，CanvasScaler 切到按屏缩放的 Expand 模式：按更吃紧的那条边缩放（`min(屏宽/参考宽, 屏高/参考高)`），整份设计在任何宽高比下都完整放得下、永不被裁，富余空间落在更宽松的那条边上——交给边缘锚定和 `<SafeArea>` 吸收。`portrait` / `landscape` 是库**自动跟踪**的朝向变体（见下方 Variant）。

```xml
<Screen name="MainMenu" reference="640x360" reference.portrait="360x640">
```

**正常内容始终用 `<SafeArea>` 打头，** 全屏内容比如背景图可放在SafeArea外面。

内容统一套一层 `<SafeArea>` 并给 `margin`；刘海屏会吸收这个 margin：实际margin=max(margin, 非安全区空间)。比如：在 PC 这种没安全区的设备，你写的margin生效，内容不会紧贴窗口边框；在刘海屏则部分margin自动被刘海吸收，不会让刘海显得异常大，自动根据屏幕朝向判断。

```xml
<Screen name="MainMenu" reference="640x360">
  <Image anchor="stretch" color="bg"/>      <!-- 出血底图：SafeArea 同级 -->
  <SafeArea margin="6,_,6,_">
    ...内容...
  </SafeArea>
</Screen>
```

**布局经验**：

1. **要背景就直接拿 `<Image>` 当容器**（它能放子节点，少一层）。
2. **Flow 布局可使用`HStack`/`VStack`**，且支持stretch权重，反之就是自由定位。
3. **各种stretch：** Flow 布局用 `width="stretch"`（`stretch*2` 加权）；自由定位用 `anchor="X-stretch"` + margin，或 `width="50%"`。
4. **由代码切换的几个视图（列表 ↔ 详情、表单 ↔ 结果）放进 `<Pages selected="…">`**——直接子节点即页、同一时刻只有一页 active，C# 用 `screen.Get<Pages>("id").Show("detail")` 切。别用几个兄弟 `<Frame>` 叠着切 `Hidden`：声明的 `hidden` 每次 ReSolve 都会被重放，预览 XML 时还全叠在一起。

```xml
<HStack anchor="top-stretch" height="24" margin="_,6,_,_"
        spacing="4" childAlign="middle-right">
  <Btn size="22x22" sprite="UI:Button-Small">
    <Icon anchor="center" name="Solar16Bold:Settings, Fine Tuning/Settings" size="16x16"/>
  </Btn>
</HStack>
```

**自定义控件**：

**结构复用 = `<Template>`：** 重复结构抽成模板：`<Param>` 收参、`{{var}}` 字符串替换、`<Slot/>` 收子节点。展开发生在解析期（运行时看不到模板调用，按内置标签一样用）。

```xml
<Template name="IconTab">
  <Param name="text"/>
  <Param name="icon"/>
  <Param name="isOn" default="false"/>
  <Tab text="{{text}}" icon="{{icon}}" isOn="{{isOn}}"/>
</Template>

<TabBar id="topbar" itemTemplate="IconTab">
  <IconTab text="战力" icon="Solar16Bold:Security/Shield Minimalistic" isOn="true"/>
  <IconTab text="胜率" icon="Solar16Bold:Business"/>
</TabBar>
```

**要写「行为」= Control 子类（C#）。** 模板只复用视觉/布局（无代码）；需要新组件或新交互时，继承 `Control` 重写 `OnAttached`，用 `[UIAttr]` 暴露属性。
**硬规矩：`[UIAttr]` / `[Bind]` 必须配 `[Preserve]`** —— 否则 IL2CPP（Medium+ 裁剪）下 Player 包里属性会静默失效、无报错。

```csharp
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Registry;

public sealed class Badge : Control
{
    private UnityEngine.UI.Image _img;
    public override void OnAttached()
        => _img = GameObject.GetComponent<UnityEngine.UI.Image>()
               ?? GameObject.AddComponent<UnityEngine.UI.Image>();

    [UIAttr(IsColor = true), Preserve]      // ← 两个特性都要写
    public string Color { set => _img.color = UI.Theme.Resolve(value); }
}
// UI.Registry.Register<Badge>("Badge", optionalPrefab: null);
```

**Variant 变体**：

**运行时动态响应式布局** C# 端 `UI.Variants.Set("mobile", true)` 切换；任意属性追加 `.变体名` 即覆写，切换时只重新应用属性值（订阅、引用全部存活不变）。

```xml
<VStack anchor="center" size="480x320"
        anchor.mobile="bottom-stretch"
        size.mobile="" height.mobile="400" margin.mobile="_,16,80,16">
```

- 要按变体**插入元素**用 `<Variant when="mobile"><Add into="#id">...</Add></Variant>`（无 Remove/Replace；要隐藏写 `hidden.mobile="true"`）。
- **保留变体名**：`portrait` / `landscape`（朝向，自动跟踪）和 `<locale>`（比如 `sprite.zh-Hans`）是库的保留变体，会自动设置True/False。
- **代码写过的状态归代码。** `Hidden` / `Interactable` / `Icon.Name`（同 `isOn` / `value` / `text`）在 resize / Variant / Theme 的 ReSolve 里保持代码写的值；没动过的节点照常跟 `.变体` 覆写。所以初态直接写在 XML 里（占位符 `hidden="true"`），之后交给 C#——不用再「XML 不写 hidden、resize 后重设」。

**其他**:

**`tint="linear"`：像素图全程域变色。** 把要变色的 sprite **预先按灰度绘制**（128 灰为中性），运行时用 Linear Light 混合 —— 既能压暗也能提亮，一张灰度图变出整套配色。默认的 `multiply` 只能压暗。

```xml
<Image sprite="UI:TabBar-Frame" color="primary-light" tint="linear"/>
```

**圆角 / 头像裁切用 `mask="self"`** 可用 Image 自身 sprite 当裁切形状，不让内容超出圆角边框：

```xml
<Image sprite="UI:Frame-Mask" anchor="stretch" mask="self">
  <Image id="avatar" anchor="stretch" margin="3" color="primary"/>
</Image>
```

**XML 编辑器自动补全（XSD schema）**

让 Rider / VS Code 写 `.ui.xml` 时实时列出标签和属性候选。

PromptUGUI 把所有内置控件 + 反射注册的自定义控件 + 扫描到的 `<Template>` 标签导出成一份 XSD。

- XSD 由 `Tools → PromptUGUI → Schema → Generate XSD` 生成到工程的 `Assets/PromptUGUI.gen.xsd`，并且**每次保存 `.ui.xml` 都会自动重生成**；只有新增/改名 C# 控件后才需手动跑一次菜单刷新。

**VS Code**（先装 Red Hat 的 **XML** 扩展 `redhat.vscode-xml`）。在 Unity 工程根打开 VS Code，编辑 `.vscode/settings.json`：

```json
{
  "xml.fileAssociations": [
    { "pattern": "**/*.ui.xml", "systemId": "Assets/PromptUGUI.gen.xsd" }
  ]
}
```

`systemId` 相对当前打开的工作区根（即 Unity 工程根，`Assets/` 在此存在）。可把 `redhat.vscode-xml` 加进 `.vscode/extensions.json` 的 `recommendations`，团队一键安装。

**Rider**（内置 XML 支持，无需插件）：

在 `Settings → Languages & Frameworks → Schemas and DTDs -> External Schemas and DTDs` 中添加，URI填写文件路径。

**验证补全生效**：打 `<` 候选应该会自动弹出。

> 💡 写完任何 `.ui.xml` 后跑一遍 lint CLI（`dotnet run --project .lint/UIXmlLint -- <file>`），大模型写时每次都会执行此命令来验证。它会捕获大量运行时为了性能而忽略的错误。

---

## 8. 模态对话框

**请使用内置的 MessageBox， 天然异步阻塞式，直接 `await` 拿结果：**

```csharp
using PromptUGUI.Application.Modals;

var r = await MessageBox.Open(UI.Tr("保存修改？"), MsgBtn.Yes | MsgBtn.No | MsgBtn.Cancel);
if (r == MsgBtn.Yes) await game.SaveAsync();
```

**自定义外观：`MessageBox.XmlSrc = "..."`（§1 里设一次）。** 模态本质就是普通 `<Screen>`，anchor / margin / Variant / locale 全照常工作。**必须满足**的前置条件（否则运行时抛异常）：

- 文件里的 **`<Screen name="...">` `name` 必须与 `XmlSrc` 逐字节相等**。

自定义 XML 需带固定 id：`text` / `title` / `ok` / `cancel` / `yes` / `no` / `close`（`icon` 可选）

**Loading 遮罩**：非交互、代码自己关，幂等：

```csharp
var loading = Loading.Open(UI.Tr("加载中..."));
try { await DoWorkAsync(); }
finally { loading.Close(); }
```

**排队 vs 叠加**（`mode` 参数）：

- `ModalMode.Popup`（默认）—— 立即叠在当前对话框上方，用于「从一个弹窗里再开确认框」。
- `ModalMode.Queued` —— 堵塞，直到等整个对话框栈清空（没有其他模态窗时）再显示；多个 Queued 按 FIFO 依次弹出，避免互相覆盖。**注意，此模式用`await`调用2次会导致死锁。**

---

## 9. 触发器

目前有2种触发器，`<Animation>` 负责动画，和 `<Show>` 负责隐藏/展示子节点。

**入场动画：`<Animation>` 包住元素，`on="open"` 时自动播。**

```xml
<Animation type="fadein" duration="0.3s">
  <Text>Welcome</Text>
</Animation>
```

菜单逐项错峰（v1 无 stagger 糖，写多个兄弟带递增 `delay`）：

```xml
<VStack>
  <Animation type="slidein-left" delay="0.0s"><Btn>开始</Btn></Animation>
  <Animation type="slidein-left" delay="0.05s"><Btn>设置</Btn></Animation>
  <Animation type="slidein-left" delay="0.10s"><Btn>退出</Btn></Animation>
</VStack>
```

**按钮手感**：用 preset `type="pulse"` 配 `on="click@<id>"` 做点击反馈（`<Animation>` 还支持低层 `translate`/`scale`/`rotate`/`fade` 组合 + 各种 easing）：

```xml
<Animation type="pulse" on="click@buy">
  <Btn id="buy">购买</Btn>
</Animation>
```

> C# 端可订阅 `Get<Trigger>("x").OnFire`，或 `Get<Animation>("x").Fire()` 手动触发（`on="manual"` / 重播入场动画）。

** `<Show on="state-hover">` 支持uGUI状态 `state-hover` / `state-pressed` / `state-selected` 之类，当状态符合时自动显示子节点（不符合时自动隐藏）。** 适合做按钮的 hover/pressed 效果，或选项卡的选中状态。
