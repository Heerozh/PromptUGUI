using System.Collections.Generic;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using PromptUGUI.Controls;
using R3;
using UnityEngine;

namespace PromptUGUI.Samples.CommonControls
{
    /// <summary>
    /// 全控件橱窗：TabBar 七页演示所有内置控件 + 内置模态 / Toast / UI.Tutorial 新手引导 + 行虚拟化的聊天列表 + 虚拟网格的背包
    /// + 可排序、冻结首列的表格。
    /// 使用步骤：
    ///   1. 场景里建空 GameObject，挂本组件
    ///   2. 把 FarmSpriteSet.asset 拖到 Inspector 的 Sprite Sets 字段
    ///   3. 按 Play；点右上角「新手引导」体验引导（可反复触发）
    ///   4. 右上角下拉切「农场 / 玻璃」两套皮肤 —— 同一棵 XML 树，两套 <Style> 属性包
    /// </summary>
    public sealed class CommonControlsRunner : MonoBehaviour
    {
        [SerializeField] SpriteSet[] spriteSets;   // 拖 FarmSpriteSet.asset

        // 切语言时会重发的脉冲：立即发一次 + 每次 UI.Locale.Changed 再发一次。
        // 用它驱动所有"文字需随 locale 重译"的 BindOptions / BindItems —— ReSolve 只重译 XML 里
        // 声明的 text=，不会重跑 C# 绑定 lambda，所以动态绑定里的 UI.Tr(...) 必须自己挂到这个流上，
        // 否则 Observable.Return 只发一次、永远停在第一个 locale 的字符串。
        static Observable<Unit> LocaleTicks =>
            Observable.FromEvent(h => UI.Locale.Changed += h, h => UI.Locale.Changed -= h)
                      .Prepend(Unit.Default);

        async void Start()
        {
            UI.UseResourcesResolver("UI");
            // 手柄/键盘方向导航（opt-in）：装上设备检测 + 单 EventSystem，按方向键/摇杆即进 Directional
            // 模式并显示默认焦点光标。必须在 UI.Open 之前调用——初始焦点与光标 overlay 在 Open 时按
            // IsEnabled 建立。鼠标仍照常工作（Pointer 模式），方向输入才切换。
            UI.UseGamepadNavigation();
            // canvas="camera" 的 Screen 必须拿到相机，否则静默退回 Overlay —— 它照样显示，但不再
            // 被相机渲染，玻璃就永远采不到它。**无条件**赋值：Canvas.renderMode 的 getter 在
            // worldCamera 为空时会谎报成 Overlay，拿它做条件永远不命中；给真 Overlay 画布赋相机
            // 是无害的（被忽略）。
            UI.CanvasConfigurator = (canvas, _) => canvas.worldCamera = Camera.main;
            await UI.Locale.SetToSystemDefaultAsync("en");

            if (spriteSets != null && spriteSets.Length > 0)
                SpriteResolverHelpers.UseSpriteSetResolver(spriteSets);

            await UI.LoadDocumentAsync("CommonControls.ui");
            SetSkin(glass: false);   // 注册了 farm+glass 两套皮，AutoSet 不自动选，显式设默认
            UI.Open("Backdrop");     // 相机画布：玻璃能看见的只有相机渲染出来的那张图
            var screen = UI.Open("CommonControls");

            BindSkinSwitcher(screen);
            BindFormPage(screen);
            BindDisplayPage(screen);
            BindListPage(screen);
            BindModalPage(screen);
            BindChatPage(screen);
            BindChatInput(screen);
            BindChatFind(screen);
            BindBagPage(screen);
            BindTablePage(screen);

            screen.Get<Btn>("tutorialBtn").OnClick
                  .Subscribe(_ => RunTutorial(screen)).AddTo(screen);
        }

        // 右上角皮肤下拉：农场（像素木框）/ 玻璃（磨砂）。换的是整套 <Style> 属性包 —— sprite、
        // hidden、pressedOffset、glass 参数全在里面，不只是颜色。已打开的 Screen 自动 ReSolve
        // 重新应用属性，GameObject 一个都不重建（引用与 R3 订阅全部存活）。
        static void BindSkinSwitcher(IScreen screen)
        {
            var skin = screen.Get<Dropdown>("skin");
            skin.BindOptions(LocaleTicks.Select(_ => (IEnumerable<string>)
                new[] { UI.Tr("Farm"), UI.Tr("Glass") })).AddTo(screen);
            skin.OnSelected.Subscribe(i => SetSkin(glass: i == 1)).AddTo(screen);
        }

        // 一套皮 = 一个 <Theme>（颜色 token + <Style> 属性包）+ 一个同名 Variant。
        //
        // 换皮的部分**全在 Theme 里**：颜色、贴图、圆角、玻璃参数，一个属性都没有走 Variant。
        // 同名 Variant 只为下面这一件事存在。
        //
        // 为什么要两个开关：scale-mode 写在 <Screen> 上，而 <Screen> 不接受 class= —— 它不是控件，
        // 挂不住属性包，parser 直接报错。玻璃是高清程序化图形，跟 pixel 那种整数倍缩放天生打架
        // （圆角和模糊会被整块放大），所以这一项走 Variant：XML 里 scale-mode="pixel"
        // scale-mode.glass="auto"，两个开关同名，读起来是一件事。
        //
        // 玻璃需要 URP ≥ 17 + Render Graph + 一台采集相机（默认 Camera.main）。缺任何一样都会
        // 静默降级成一块半透明板：形状 / 描边 / 发光都在，只是不模糊。UI.Glass.IsActive 一眼分辨。
        static void SetSkin(bool glass)
        {
            UI.Variants.Set("glass", glass);
            UI.Theme.Set(glass ? "glass" : "farm");
        }

        // ① 表单输入：值变化全部打 log
        static void BindFormPage(IScreen screen)
        {
            screen.Get<InputField>("username").OnValueChanged
                  .Subscribe(v => Debug.Log($"[Sample] username = {v}")).AddTo(screen);

            screen.Get<Toggle>("muteAudio").OnValueChanged
                  .Subscribe(b => Debug.Log($"[Sample] mute = {b}")).AddTo(screen);

            screen.Get<Slider>("masterVol").OnValueChanged
                  .Subscribe(v => Debug.Log($"[Sample] master vol = {v:F2}")).AddTo(screen);

            var quality = screen.Get<Dropdown>("quality");
            quality.BindOptions(LocaleTicks.Select(_ => (IEnumerable<string>)
                new[] { UI.Tr("Low"), UI.Tr("Medium"), UI.Tr("High"), UI.Tr("Ultra") })).AddTo(screen);
            quality.OnSelected.Subscribe(i => Debug.Log($"[Sample] quality = {i}")).AddTo(screen);

            BindCropSearch(screen);
        }

        // ①b 搜索框 + 候选列表。OnInput 只在用户改字时发（代码写 TextValue、语言切换重放都不发），
        // 在这里本地过滤；带 key 推送，行按作物复用。真实项目里查询是异步的 —— 用 R3 的 Switch 只留最新一次的结果，
        // 别拿空列表当「加载中」推过去（空推送会收起列表，结果回来再弹开，会闪一下）。
        // 提交只订 Suggestions.OnSubmit 一个流就覆盖了全部入口：选中候选带下标，Enter / 放大镜提交的是输入的文字（下标 −1）。
        static void BindCropSearch(IScreen screen)
        {
            var search = screen.Get<InputField>("cropSearch");
            var suggestions = search.Suggestions;
            var result = screen.Get<Text>("cropResult");
            IReadOnlyList<string> shown = System.Array.Empty<string>();

            suggestions.BindItems(
                search.OnInput.Select(q => shown = FilterCrops(q)),
                (IControl row, string crop) =>
                {
                    row.Get<Image>("icon").Sprite = "farm:" + crop;
                    row.Get<Text>("name").TextValue = CropName(crop);
                },
                key: crop => crop).AddTo(screen);

            suggestions.OnSubmit.Subscribe(s =>
            {
                if (s.IsChosen)
                {
                    // 选中候选不会自动改写输入框；要改就自己写 —— 代码赋值，不发 OnInput，不会再查一次。
                    var name = CropName(shown[s.ChosenIndex]);
                    search.TextValue = name;
                    result.TextValue = string.Format(UI.Tr("Picked #{0}: {1}"), s.ChosenIndex + 1, name);
                }
                else
                {
                    result.TextValue = string.Format(UI.Tr("Searched: {0}"), s.Text);
                }
            }).AddTo(screen);
        }

        static readonly string[] Crops =
        {
            "apple", "carrot", "corn", "eggplant", "grape", "pumpkin",
            "strawberry", "sunflower", "tomato", "turnip", "watermelon", "wheat",
        };

        // 名字走 UI.Tr 的字面量，提取工具才收得到；按当前语言的名字和作物 key 都能搜到。
        static string CropName(string crop) => crop switch
        {
            "apple" => UI.Tr("Apple"),
            "carrot" => UI.Tr("Carrot"),
            "corn" => UI.Tr("Corn"),
            "eggplant" => UI.Tr("Eggplant"),
            "grape" => UI.Tr("Grape"),
            "pumpkin" => UI.Tr("Pumpkin"),
            "strawberry" => UI.Tr("Strawberry"),
            "sunflower" => UI.Tr("Sunflower"),
            "tomato" => UI.Tr("Tomato"),
            "turnip" => UI.Tr("Turnip"),
            "watermelon" => UI.Tr("Watermelon"),
            _ => UI.Tr("Wheat"),
        };

        static IReadOnlyList<string> FilterCrops(string query)
        {
            var hits = new List<string>();
            if (string.IsNullOrWhiteSpace(query)) return hits;   // 空推送：收起列表（不解除武装，再打字就回来）
            var q = query.Trim();
            foreach (var crop in Crops)
                if (crop.Contains(q, System.StringComparison.OrdinalIgnoreCase)
                    || CropName(crop).Contains(q, System.StringComparison.OrdinalIgnoreCase))
                    hits.Add(crop);
            return hits;
        }

        // ② 展示反馈：Progress 按钮驱动；RawImage 喂 C# 生成的渐变纹理
        static void BindDisplayPage(IScreen screen)
        {
            var progress = screen.Get<Progress>("progress");
            var current = 0.3f;   // Progress 是只读显示控件，当前值由调用方持有
            screen.Get<Btn>("progMinus").OnClick.Subscribe(_ =>
            {
                current = Mathf.Clamp01(current - 0.1f);
                progress.Value = current;
            }).AddTo(screen);
            screen.Get<Btn>("progPlus").OnClick.Subscribe(_ =>
            {
                current = Mathf.Clamp01(current + 0.1f);
                progress.Value = current;
            }).AddTo(screen);

            screen.Get<RawImage>("gradient").Texture = MakeGradientTexture();

            // Cooldown 自己走表：Start 之后不用每帧推 value，转完发 OnReady（XML 侧的 on="ready" 同时弹一下按钮）
            var skillCd = screen.Get<Cooldown>("skillCd");
            screen.Get<Btn>("skillBtn").OnClick.Subscribe(_ =>
            {
                if (!skillCd.IsCooling) skillCd.Start(5f);
            }).AddTo(screen);
            // 一个反复续上的 buff：每次走完立刻重新开始
            var buff = screen.Get<Cooldown>("buffRing");
            buff.OnReady.Subscribe(_ => buff.Start(8f)).AddTo(screen);
            buff.Start(8f);
        }

        // ③ 列表轮播：Carousel / ScrollList 均走 BindItems
        static void BindListPage(IScreen screen)
        {
            screen.Get<Carousel>("banner").BindItems(
                LocaleTicks.Select(_ => (IReadOnlyList<(string title, string color)>)new[]
                {
                    (UI.Tr("欢迎使用 PromptUGUI"), "#F2B24C"),
                    (UI.Tr("XML 直接生成 uGUI"), "#8FCF6A"),
                    (UI.Tr("轮播卡自动播放"), "#F28C6A"),
                }),
                (IControl card, (string title, string color) item) =>
                {
                    card.Get<Text>("title").TextValue = item.title;
                    card.Get<Image>("bg").Color = item.color;
                }).AddTo(screen);

            // 可拖动排序的列表（<ScrollList reorder="true" reorderHandle="grip">）：数据顺序归宿主 ——
            // 行拖完，OnReordered 给出 (From, To)，我们对同一份列表做同一个 move 再推送；推送按位置重绑，
            // 行已经在新位置上，视觉零变化。顺序放在 ReactiveProperty 里、只存 key，翻译放进 bind 回调：
            // 若像从前那样在 LocaleTicks 里重发一个写死顺序的数组，切一次语言就会把用户排好的顺序打回去。
            var list = screen.Get<ScrollList>("list");
            var order = new ReactiveProperty<IReadOnlyList<string>>(new[]
            {
                "VSync", "Anti-Aliasing", "Shadows", "Texture Quality", "Particles",
                "Reflections", "Post Processing", "Bloom", "Motion Blur", "Depth of Field",
            });
            list.BindItems(
                LocaleTicks.CombineLatest(order, (_, keys) => keys),
                (IControl slot, string key) => slot.Get<Text>("label").TextValue = UI.Tr(key)).AddTo(screen);
            list.OnReordered.Subscribe(e =>
            {
                var next = new List<string>(order.Value);
                var moved = next[e.From];
                next.RemoveAt(e.From);
                next.Insert(e.To, moved);
                order.Value = next;
                UI.Toast.Show(string.Format(UI.Tr("{0} 移到第 {1} 位"), UI.Tr(moved), e.To + 1));
            }).AddTo(screen);

            // 作物橱窗的拖放（<CropPlot>：格子 drop="crop"、格里的作物 drag="crop"）。DragData 记着每张图是什么作物
            // （与 XML 里的顺序一致）；放到另一格 = 两边交换。放下时结构已经复位，就在回调里改：
            // 目标格换上拖来的作物（库让它从松手处飞进去），原格换上被换走的那个，e.Fly 让它从目标格飞回来。
            string[] crops =
            {
                "farm:carrot", "farm:tomato", "farm:wheat", "farm:apple", "farm:corn", "farm:pumpkin",
                "farm:strawberry", "farm:eggplant", "farm:sunflower", "farm:grape", "farm:watermelon", "farm:turnip",
            };
            var plots = screen.Get<PromptUGUI.Controls.Grid>("crops").Children;
            for (var i = 0; i < plots.Count && i < crops.Length; i++)
                plots[i].Get<PromptUGUI.Controls.Image>("crop").DragData = crops[i];
            UI.Drag.OnDrop.Where(e => e.Kind == "crop").Subscribe(e =>
            {
                var from = (PromptUGUI.Controls.Image)e.Source;
                var to = e.Target.Get<PromptUGUI.Controls.Image>("crop");
                var carried = (string)from.DragData;
                var displaced = (string)to.DragData;
                to.DragData = carried;
                to.Sprite = carried;
                from.DragData = displaced;
                from.Sprite = displaced;
                e.Fly(from, from: e.Target);
            }).AddTo(screen);
        }

        // ④ 模态提示：四种内置模态 + Toast，结果用 Toast 回显
        static void BindModalPage(IScreen screen)
        {
            screen.Get<Btn>("msgBoxBtn").OnClick.Subscribe(async _ =>
            {
                var r = await MessageBox.Open(UI.Tr("要保存更改吗？"), MsgBtn.OK | MsgBtn.Cancel, title: UI.Tr("确认"));
                UI.Toast.Show(string.Format(UI.Tr("MessageBox 返回 {0}"), r));
            }).AddTo(screen);

            screen.Get<Btn>("inputBoxBtn").OnClick.Subscribe(async _ =>
            {
                var s = await InputBox.Open(UI.Tr("你的名字？"), placeholder: UI.Tr("e.g. Link"));
                UI.Toast.Show(s == null ? UI.Tr("已取消") : string.Format(UI.Tr("你好，{0}！"), s));
            }).AddTo(screen);

            screen.Get<Btn>("mdBoxBtn").OnClick.Subscribe(async _ =>
            {
                if (UI.Markdown.Renderer == null)   // 没装 Markdig（NuGetForUnity: Markdig.Signed）时会退化成纯文本
                {
                    await MessageBox.Open(
                        UI.Tr("未检测到 Markdig，Markdown 富文本功能不可用。\n请通过 NuGetForUnity 安装 Markdig.Signed 后重试。"),
                        MsgBtn.OK, title: UI.Tr("MarkdownBox"));
                    return;
                }

                await MarkdownBox.Open(
                    UI.Tr("# 富文本\n\n支持 **加粗** / *斜体* / [链接](https://example.com)\n\n- 列表项一\n- 列表项二"),
                    title: UI.Tr("MarkdownBox"));
            }).AddTo(screen);

            screen.Get<Btn>("loadingBtn").OnClick.Subscribe(async _ =>
            {
                var h = Loading.Open(UI.Tr("加载中…"));
                await Awaitable.WaitForSecondsAsync(2f);
                h.Close();
            }).AddTo(screen);

            screen.Get<Btn>("toastBtn").OnClick
                  .Subscribe(_ => UI.Toast.Show(UI.Tr("这是一条 Toast！"))).AddTo(screen);

            // 退场演示：ExitDemo 的入场声明了 reverse-on="close"，UI.Close 会把它倒放、播完才销毁。
            // UI.Open 返回的是已注册的同名实例：退场中的幽灵已经不在 UI.Get 里，可以立刻再开一个。
            screen.Get<Btn>("exitDemoBtn").OnClick.Subscribe(_ =>
            {
                var demo = UI.Open("ExitDemo");
                demo.Get<Btn>("close").OnClick.Subscribe(_ => UI.Close("ExitDemo")).AddTo(demo);
            }).AddTo(screen);
        }

        // ⑤ 聊天：<ScrollList virtualize="true" stickToEnd="true">。1000 条消息只为视口附近的十几条建行，
        // 推一条的开销与总条数无关。只 BindItems 一次（带 key），之后每条新消息都把整份列表推进同一个
        // Subject —— 列表会把它拷走，所以这里一直复用同一个 List（ReactiveProperty 会把同一个实例去重掉）。
        const int ChatCap = 1000;
        readonly List<ChatMsg> _chat = new();
        readonly Subject<IReadOnlyList<ChatMsg>> _chatFeed = new();
        long _chatNextId;
        float _chatNextAt;
        ScrollList _chatList;
        Text _chatCount;

        sealed class ChatMsg
        {
            public readonly long Id;
            public readonly string Time;
            public readonly string Body;

            public ChatMsg(long id, string time, string body)
            {
                Id = id;
                Time = time;
                Body = body;
            }
        }

        void BindChatPage(IScreen screen)
        {
            _chatList = screen.Get<ScrollList>("chat");
            _chatCount = screen.Get<Text>("chatCount");
            _chatList.BindItems(_chatFeed, (IControl row, ChatMsg m) =>
            {
                row.Get<Text>("time").TextValue = m.Time;
                row.Get<Text>("body").TextValue = m.Body;
            }, key: m => m.Id).AddTo(screen);

            for (var i = 0; i < ChatCap; i++) AddChat();
            PushChat();

            // 不在底部时才露出「↓ 新消息」：OnAtEndChanged 订阅即回放当前值，之后只在变化时发
            var more = screen.Get<Btn>("chatMore");
            _chatList.OnAtEndChanged.Subscribe(atEnd => more.Hidden = atEnd).AddTo(screen);
            more.OnClick.Subscribe(_ => _chatList.ScrollToEnd()).AddTo(screen);

            screen.Get<Btn>("chatBurst").OnClick.Subscribe(_ =>
            {
                for (var i = 0; i < 50; i++) AddChat();
                PushChat();
            }).AddTo(screen);
        }

        // 每秒来一条。停在底部 → 跟着走；往上翻着看 → 画面不动，连裁掉最老那条也不动。
        void Update()
        {
            UpdateBagCount();
            UpdateTableCount();
            if (_chatList == null || Time.time < _chatNextAt) return;
            _chatNextAt = Time.time + 1f;
            AddChat();
            PushChat();
        }

        // ⑥ 背包：<ScrollList virtualize="true" columns="6" columns.portrait="4">。1000 件物品只为视口附近的几行建格子，
        // 带 key 只 BindItems 一次：洗牌 = 同一批 key 换顺序（格子跟着物品走，锚住的那件不动）；只看稀有 = 筛选后 ScrollToStart ——
        // 新列表要不要从头看是宿主的决定。点格子选中；点击订阅挂在格子上（.AddTo(card)），因为格子会被回收给别的项。
        const int BagSize = 1000;   // 作物图用上面候选列表那份 Crops
        readonly List<BagItem> _bag = new();
        readonly Subject<IReadOnlyList<BagItem>> _bagFeed = new();
        ScrollList _bagList;
        Text _bagCount;
        bool _bagRareOnly;
        int _bagSelected = -1;
        int _bagShownItems = -1;
        int _bagShownCells = -1;

        sealed class BagItem
        {
            public readonly int Id;
            public readonly string Crop;
            public readonly int Count;
            public readonly bool Rare;

            public BagItem(int id)
            {
                Id = id;
                Crop = Crops[id % Crops.Length];
                Count = 1 + id * 37 % 99;
                Rare = id % 7 == 0;
            }
        }

        void BindBagPage(IScreen screen)
        {
            for (var i = 0; i < BagSize; i++) _bag.Add(new BagItem(i));
            _bagList = screen.Get<ScrollList>("bag");
            _bagCount = screen.Get<Text>("bagCount");
            _bagList.BindItems(_bagFeed, (IControl card, BagItem it) =>
            {
                // 每一样都写：这个格子上一次可能显示的是别的物品
                card.Get<Image>("crop").Sprite = "farm:" + it.Crop;
                card.Get<Text>("count").TextValue = "×" + it.Count;
                card.Get<Text>("name").TextValue = "#" + it.Id;
                card.Get<Frame>("rare").Hidden = !it.Rare;
                card.Get<Frame>("sel").Hidden = it.Id != _bagSelected;
                if (card is Btn btn)
                    btn.OnClick.Subscribe(_ =>
                    {
                        _bagSelected = it.Id;
                        PushBag();
                    }).AddTo(card);
            }, key: it => it.Id).AddTo(screen);
            PushBag();

            screen.Get<Btn>("bagShuffle").OnClick.Subscribe(_ =>
            {
                var rng = new System.Random();
                for (var i = _bag.Count - 1; i > 0; i--)
                {
                    var j = rng.Next(i + 1);
                    (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
                }
                PushBag();
            }).AddTo(screen);
            screen.Get<Toggle>("bagRare").OnValueChanged.Subscribe(on =>
            {
                _bagRareOnly = on;
                PushBag();
                _bagList.ScrollToStart();
            }).AddTo(screen);
        }

        void PushBag() => _bagFeed.OnNext(_bagRareOnly ? _bag.FindAll(it => it.Rare) : _bag);

        // 「N 件 · 只建了 M 格」：一个隐藏的列表只存数据，页签切过来、它同步之后 SlotCount 才是真的，所以每帧看一眼、变了才写
        void UpdateBagCount()
        {
            if (_bagList == null) return;
            var items = _bagList.ItemCount;
            var cells = _bagList.SlotCount;
            if (items == _bagShownItems && cells == _bagShownCells) return;
            _bagShownItems = items;
            _bagShownCells = cells;
            _bagCount.TextValue = string.Format(UI.Tr("{0} 件 · 只建了 {1} 格"), items, cells);
        }

        // ⑦ 表格：<ScrollList> 写了 <Column> 就是表格。排序在库里做 —— 这里只登记每一列的取值（SortKey），
        // 按自己的默认顺序推数据（等级降序、同级积分降序：所以按等级降序排正好就是它，同级的照推来的先后）。
        // 列头点了就排、再点反过来，换排序会回到顶部；「默认顺序」= ClearSort。带 key 只 BindItems 一次：
        // 升级 / 移除改了数据就再推一次 —— 表格按当前排序显示，行跟着成员走。点击订阅挂在行上（.AddTo(row)）。
        const int TableSize = 500;
        static readonly string[] Syllables =
            { "An", "Bo", "Cai", "Di", "En", "Fu", "Gao", "Hua", "Jin", "Kai", "Lan", "Ming", "Ning", "Ou", "Pei", "Qin", "Rui", "Yu" };
        readonly List<Member> _members = new();
        readonly Subject<IReadOnlyList<Member>> _membersFeed = new();
        ScrollList _memberList;
        Text _tableCount;
        int _memberSelected = -1;
        int _tableShownItems = -1;
        int _tableShownRows = -1;
        ListSort _tableShownSort;
        bool _tableCountDirty = true;

        sealed class Member
        {
            public readonly int Id;
            public readonly string Name;
            public int Level;
            public readonly long Score;
            public readonly int Recent;
            public readonly int Region;

            public Member(int id)
            {
                Id = id;
                Name = Syllables[id % Syllables.Length] + Syllables[id * 7 % Syllables.Length].ToLowerInvariant() + " " + id % 97;
                Level = 1 + id * 37 % 60;
                Score = id * 7919L % 50000;
                Recent = id * 131 % 2000;
                Region = id * 3 % 4;
            }
        }

        static string RegionName(int region) => region switch
        {
            0 => UI.Tr("北境"),
            1 => UI.Tr("南岭"),
            2 => UI.Tr("东海"),
            _ => UI.Tr("西原"),
        };

        void BindTablePage(IScreen screen)
        {
            for (var i = 0; i < TableSize; i++) _members.Add(new Member(i));
            _memberList = screen.Get<ScrollList>("members");
            _tableCount = screen.Get<Text>("tableCount");
            // 每一列的取值（按列的 cell 登记）：名字按当前语言的顺序，其余是数字。地区 / 操作两列不写 sort=，列头点了不排。
            _memberList.SortKey<Member, string>("name", m => m.Name, System.StringComparer.CurrentCulture);
            _memberList.SortKey<Member, int>("level", m => m.Level);
            _memberList.SortKey<Member, long>("score", m => m.Score);
            _memberList.SortKey<Member, int>("recent", m => m.Recent);
            _memberList.BindItems(_membersFeed, (IControl row, Member m) =>
            {
                // 每一样都写：这一行上一次可能显示的是别的成员
                row.Get<Text>("name").TextValue = m.Name;
                row.Get<Text>("level").TextValue = m.Level.ToString();
                row.Get<Text>("score").TextValue = m.Score.ToString("N0");
                row.Get<Text>("recent").TextValue = m.Recent.ToString();
                row.Get<Text>("region").TextValue = RegionName(m.Region);
                row.Get<Frame>("pick").Hidden = m.Id != _memberSelected;
                var promote = row.Get<Btn>("promote");
                promote.Interactable = m.Level < 60;
                promote.OnClick.Subscribe(_ =>
                {
                    m.Level++;
                    PushMembers();
                }).AddTo(row);
                row.Get<Btn>("remove").OnClick.Subscribe(_ =>
                {
                    _members.Remove(m);
                    PushMembers();
                }).AddTo(row);
                // 行根是 <Btn>：点行选中；行里的两颗钮压在上面，各自照常点
                if (row is Btn btn)
                    btn.OnClick.Subscribe(_ =>
                    {
                        _memberSelected = m.Id;
                        PushMembers();
                    }).AddTo(row);
            }, key: m => m.Id).AddTo(screen);
            // 地区名随语言换：切语言时再推一次（LocaleTicks 先立即发一次，这就是第一次推送）
            LocaleTicks.Subscribe(_ => PushMembers()).AddTo(screen);

            screen.Get<Btn>("tableReset").OnClick.Subscribe(_ => _memberList.ClearSort()).AddTo(screen);
        }

        // 宿主的默认顺序：等级降序、同级积分降序
        void PushMembers()
        {
            _members.Sort((a, b) => a.Level != b.Level ? b.Level.CompareTo(a.Level) : b.Score.CompareTo(a.Score));
            _membersFeed.OnNext(_members);
            _tableCountDirty = true;
        }

        // 「500 人 · 只建了 N 行 · 当前排序」：同背包，隐藏的列表要等显示、同步之后 SlotCount 才是真的，所以每帧看一眼、变了才写
        void UpdateTableCount()
        {
            if (_memberList == null) return;
            var items = _memberList.ItemCount;
            var rows = _memberList.SlotCount;
            var sort = _memberList.Sort;
            if (!_tableCountDirty && items == _tableShownItems && rows == _tableShownRows && sort == _tableShownSort) return;
            _tableCountDirty = false;
            _tableShownItems = items;
            _tableShownRows = rows;
            _tableShownSort = sort;
            var order = sort.IsSorted
                ? string.Format(UI.Tr("按「{0}」{1}"), ColumnTitle(sort.Cell),
                                sort.Direction == SortDirection.Ascending ? UI.Tr("升序") : UI.Tr("降序"))
                : UI.Tr("默认顺序");
            _tableCount.TextValue = string.Format(UI.Tr("{0} 人 · 只建了 {1} 行 · {2}"), items, rows, order);
        }

        static string ColumnTitle(string cell) => cell switch
        {
            "name" => UI.Tr("名字"),
            "level" => UI.Tr("等级"),
            "score" => UI.Tr("积分"),
            "recent" => UI.Tr("近 7 天"),
            _ => cell,
        };

        void AddChat(string body = null)
        {
            var id = _chatNextId++;
            var clock = System.TimeSpan.FromSeconds(9 * 3600 + id * 7);   // 编一个时钟
            _chat.Add(new ChatMsg(id, $"{clock.Hours:00}:{clock.Minutes:00}", body ?? ChatLine(id)));
            if (_chat.Count > ChatCap) _chat.RemoveAt(0);   // 裁掉最老的
        }

        void PushChat()
        {
            _chatFeed.OnNext(_chat);
            // 虚拟列表的 SlotCount 是实际建出来的行数（页没显示时为 0：隐藏的列表只存数据）
            _chatCount.TextValue = string.Format(UI.Tr("{0} 条消息 · 只建了 {1} 行"), _chatList.ItemCount, _chatList.SlotCount);
        }

        // 聊天输入行：表情钮的 <Popover on="click@chatEmote"> 在 XML 里就接好了，这里只填格子、接发送。
        // 点格子时输入框早已失焦（焦点在格子上），InputField.Insert 用的是失焦那一刻记下的光标 ——
        // 插进去的颜文字落在原来打字的位置，不是末尾；连点几个就一个接一个。浮层保持打开，可以连着挑。
        static readonly string[] Emotes = { ":)", ":D", ";)", ":P", "^_^", "T_T", "o_O", "-_-", ">_<", "XD", "<3", ":(" };

        void BindChatInput(IScreen screen)
        {
            var input = screen.Get<InputField>("chatInput");
            screen.Get<ScrollList>("emoteGrid").BindItems(
                Observable.Return<IReadOnlyList<string>>(Emotes),
                (Btn cell, string emote) =>
                {
                    cell.Text = emote;
                    // 每次 bind 都重新订阅，.AddTo(cell) 在下一次 bind 前释放
                    cell.OnClick.Subscribe(_ =>
                    {
                        if (!input.Insert(emote)) UI.Toast.Show(UI.Tr("输入框放不下了"));
                    }).AddTo(cell);
                }).AddTo(screen);

            void Send()
            {
                var text = input.TextValue?.Trim();
                if (string.IsNullOrEmpty(text)) return;
                AddChat(string.Format(UI.Tr("我：{0}"), text));
                PushChat();
                _chatList.ScrollToEnd();
                input.TextValue = "";
            }
            screen.Get<Btn>("chatSend").OnClick.Subscribe(_ => Send()).AddTo(screen);
            input.OnSubmit.Subscribe(_ => Send()).AddTo(screen);
        }

        // 聊天搜索：顶行的放大镜钮由 <Popover placement="over-end"> 盖住整行、就地展开成输入框（XML 里接好）。
        // 打开不会自动进编辑 —— 在 OnOpened 里 BeginEdit：点开就能直接打字（手机弹键盘），手柄也一样。
        // closeOnEditEnd：输入框一结束编辑（点开别处、收起键盘、提交后没回到输入框）浮层就收起。
        // 候选列出命中的消息（新的在前）；选一条，或 Enter / 放大镜提交（取第一条），就滚到那条消息并收起；
        // 一条都没命中就 BeginEdit 回到输入框接着改。
        void BindChatFind(IScreen screen)
        {
            var pop = screen.Get<Popover>("findPop");
            var input = screen.Get<InputField>("chatFindInput");
            IReadOnlyList<ChatMsg> hits = System.Array.Empty<ChatMsg>();

            input.Suggestions.BindItems(
                input.OnInput.Select(q => hits = FindChat(q)),
                (IControl row, ChatMsg m) =>
                {
                    row.Get<Text>("time").TextValue = m.Time;
                    row.Get<Text>("body").TextValue = m.Body;
                },
                key: m => m.Id).AddTo(screen);

            pop.OnOpened.Subscribe(_ => input.BeginEdit()).AddTo(screen);

            input.Suggestions.OnSubmit.Subscribe(s =>
            {
                var pick = s.IsChosen ? hits[s.ChosenIndex] : hits.Count > 0 ? hits[0] : null;
                var index = pick != null ? _chat.IndexOf(pick) : -1;   // 搜的时候还在，这会儿可能已被裁掉
                if (index < 0)
                {
                    input.BeginEdit();
                    return;
                }
                _chatList.ScrollToIndex(index);
                pop.Close();
            }).AddTo(screen);
        }

        IReadOnlyList<ChatMsg> FindChat(string query)
        {
            var q = query?.Trim();
            var found = new List<ChatMsg>();
            if (string.IsNullOrEmpty(q)) return found;
            for (var i = _chat.Count - 1; i >= 0 && found.Count < 20; i--)
                if (_chat[i].Body.Contains(q, System.StringComparison.OrdinalIgnoreCase)) found.Add(_chat[i]);
            return found;
        }

        // 消息正文在「收到」那一刻按当前语言定稿 —— 跟真聊天一样，切语言不回头改旧消息
        static string ChatLine(long id) => (id % 6) switch
        {
            0 => UI.Tr("有人组队打副本吗？"),
            1 => UI.Tr("刚种下一片南瓜，等着收成。"),
            2 => UI.Tr("收到！"),
            3 => UI.Tr("这条消息比较长，用来演示自动换行：虚拟列表逐行实测高度，长短不一的消息也能排得严丝合缝。"),
            4 => UI.Tr("往上翻看历史的时候，新消息不会把画面拽走。"),
            _ => UI.Tr("点下面的按钮回到最新。"),
        };

        // 新手引导：七步跨页脚本。不注册 UseProgressStore —— 每次点按钮都从头跑，可反复体验。
        static async void RunTutorial(IScreen screen)
        {
            if (UI.Tutorial.IsActive) return;   // 嵌套 Run 会抛 InvalidOperationException

            var username = screen.Get<InputField>("username");
            var vol = screen.Get<Slider>("masterVol");

            await UI.Tutorial.Run("common-controls-intro", async t =>
            {
                // 非激活页的控件路径解析不到 —— 第一步先把表单页带出来
                await t.Step("CommonControls/tabForm", text: UI.Tr("先切到「表单输入」页"));
                await t.Step("CommonControls/username", text: UI.Tr("在这里输入你的名字"),
                             advance: Advance.When(() => !string.IsNullOrEmpty(username.TextValue)));
                await t.Step("CommonControls/muteAudio", text: UI.Tr("勾选静音开关"));
                var v0 = vol.Value;
                await t.Step("CommonControls/masterVol", text: UI.Tr("拖动滑杆调整音量"),
                             advance: Advance.When(() => Mathf.Abs(vol.Value - v0) > 0.01f));
                await t.Step("CommonControls/tabModal", text: UI.Tr("切到「弹窗」页"));
                await t.Step("CommonControls/toastBtn", text: UI.Tr("点这里弹一条 Toast"));
                await t.Step(null, text: UI.Tr("引导完成，尽情探索吧！"), advance: Advance.TapAnywhere);
            });
        }

        // 128x32 HSV 横向渐变，演示 RawImage 显示运行时生成的 Texture
        static Texture2D MakeGradientTexture()
        {
            const int w = 128, h = 32;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    tex.SetPixel(x, y, Color.HSVToRGB(x / (float)w, 0.6f, 1f));
            tex.Apply();
            return tex;
        }
    }
}
