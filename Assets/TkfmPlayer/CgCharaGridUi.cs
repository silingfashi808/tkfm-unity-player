// 角色网格窗口（CgCharaGridUi）—— 角色鉴赏的「选人页」（2026-11-22 界面重构）。
//
// 定位：CgCharaViewerUi 画布（sortingOrder=1050）内的全屏网格根节点，取代旧版右侧
// 236px 纯文字列表。选人 = 一排 4 个角色缩略图卡片、上下滑动；点击卡片回调
// OnCardClicked(charId) 由 viewer 进入单角色鉴赏页（网格随之隐藏，spine 才装载）。
// 本类不持有画布/事件系统（viewer 建好传入），不读键盘（输入契约在 Bootstrap）。
//
// 数据：与 CgCharaViewerUi.LoadChars / CgGallery.LoadData 同口径 —— gallery.json 的
// chars[]（webPublic → dataRoot 兜底解析 dataRoot），本页取
// id/name/jp/short/tag/portrait/rarity(±Label)/element(±Label)/kind(±Label) 共 212 人，
// 另解析每个角色 cgs[] 的 title/script/cast 三个字段（仅搜索用，2026-11-22 补齐与
// CgGallery.FilteredChars 的口径对齐：搜 CG 标题/剧本号/共演者也能过滤出角色）。
// 不做「全部/已获得/未获得」标签页（用户指定）。
//
// 卡片（gallery/ui/ 游戏解包图形，LoadTex = CgGallery 同款 File.ReadAllBytes+LoadImage）。
// 2026-11-25 全部换成 prefab 序列化真值（uis.bundle UI_TestPlayList / UI_Material 的
// Sample1..7 —— 与"角色图鉴"截图同一卡面构成，截图逐项实测吻合）：
//   Background = Battlebak_00<prop> 242×710 —— **按属性取色**（2026-11-29 修：此前固定
//   001=火色，用户报"所有缩略图背景都是红的"）：001 火/002 水/003 风/004 光/005 暗
//   与 Character_C.prop 1..5 一一对应；prop=0（无属性）**不铺底**（用户口径）；
//   006 是中性灰备用、本页未用。素材 gallery/ui/card_frame[_2..5].png。
//   MainTexture（立绘 portrait gallery/chars/<id>.png 256×512）= 220×698 居中，
//   横比拉伸（同游戏做法，RawImage 无 preserveAspect）；portrait 为空的条目
//   （charpics 里根本没有该 id 的图，见 work/out/角色鉴赏四项修复_2026-11-29.md §3b）
//   不再用 spine 现烤凑图，卡面直接写 "NO IMAGE"（2026-11-29 用户口径）；
//   Line = card_deco.png（UIbak_046a 248×806 银色尖角框）居中——比底板宽 5、高 53，
//   上下菱形尖角悬出底板之外（此前把银框拉成 cell+8×cell，比例变形、尖角不悬出）；
//   Type1/Type2（属性/职业菱形 UIicon_013..017 / UIicon_008..012）= 100×100
//   @ y=+330/-338（槽位中心系），嵌在银框上下插座里；
//   rare_r/sr/ssr 卡内右下角小字样（FitSize 23 高，CgGallery 卡口径）；
//   card_choice（UIbak_035 九宫格）做选中态白色薄纱（最近返回卡）。
//
// P1 缩略图分批装载（竖向网格按「首可见卡」驱动）：
//   212 张 256×512 一次 LoadImage 会卡死十几秒（图鉴 P1 的原始动机），本页沿用同一套
//   thumbQueue/EnsureGridWindow/TrimThumbCache/PumpStripLoad 与常量
//   （Warm 25 / Prefetch 15 / ResidentCap 40 / FrameBudget 4ms），窗口/预取按竖向
//   「首可见卡 − 一行(4)」排布；edit-mode 同步直通（SyncStripLoad）口径与图鉴一致：
//   ForceStripSync || (!isPlaying && !ForceStripAsync)，ForceStripAsync 供冒烟手动泵。
//   【2026-11-26 复用】已解码贴图改由共享仓库 CgThumbStore 持有（与 CG 图鉴同一份，
//   同图只解码一次）；本页只保留窗口/队列/预算，见字段区注释。
//
// 筛选与搜索弹窗：自 CgGallery.BuildPopup/SectionBar/BuildIconSection/UpdateDlgStates
//   自包含复制（不改图鉴本体）——UIbak_039 面板 + 顶部搜索框（实时生效，运行时
//   0.18s 去抖 / edit-mode 同步生效）+ 分类/职业/属性/稀有度四节 AND 筛选（点选即刷；
//   稀有度 N 可选 —— 敌人/NPC 段大量 rare=0 条目；2026-11-29 修"弹窗一打开 N 就亮"：
//   轴是否生效另存 rarityOn，默认全不选中）+ 恢复默认/确定 + UIbtn_029 菱形 X；入口按钮（dlg_btn_cancel 白底 +
//   思源宋体 Heavy 深字 #13101F）在网格右上角，文案带当前生效筛选数。
//   搜索口径与 CgGallery.FilteredChars/CgMatch 逐字段同构：角色字段
//   name/jp/short/三组 label，或 cgs[] 的 title/script/cast 任一命中
//   （2026-11-22 补齐：此前只匹配角色字段，搜"监禁惩罚"/"10091"漏人）。
//
// 版式：单层 GridLayoutGroup + ContentSizeFitter（工程禁嵌套 LayoutGroup，见
// CgHomeUi 头注释）；其余锚点比例定位。Headless 不由本类负责（viewer 不建画布就
// 不会建本类）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgCharaGridUi : MonoBehaviour
    {
        // CG 条目（仅供搜索：title/script/cast，与 CgGallery.CgEntry 的搜索字段同集）
        class CgEntry
        {
            public string title, script;
            public List<string> cast = new List<string>();
        }

        class CharEntry
        {
            public int id;                       // = cb 号（spines[] 口径）；chars[] 口径 = charID
            public string name, jp, shortName, tag, portrait;
            public int rarity, element, kind;
            public string rarityLabel, elementLabel, kindLabel;
            public List<CgEntry> cgs = new List<CgEntry>();
            // ---- 分类页字段（2026-11-26，gallery.json spines[]）
            public string category = CategorySolo;   // solo / enemy / twins / unclassified
            public int sortVal;
            public List<string> prefabs = new List<string>();
            public List<int> twinsMembers = new List<int>();   // twins：合并骨成员 ID
            public int innerCb;                                // bundle 号≠prefab 号时的装载号
            public bool hasSpineRow;                           // false = 由 chars[] 合成的旧数据兜底
        }

        // 分类常量（与 build_gallery.py SPINE_CATEGORIES / CgGalleryBuilder.SpineCategoryOrder 同序）
        public const string CategoryAll = "all";
        // 9-slice 倍率（2026-12-01 统一补上）：上屏边框 = sprite.border ÷ pixelsPerUnitMultiplier
        // （PPU=100、canvas referencePixelsPerUnit=100；同 CgHomeUi.PillMultiplier）。
        // 设计稿 1242 宽 → 720 画布 k=0.5797，要让边框落到 border×0.5797 就必须 mult=1/k=1.725。
        // 旧代码不设该值（默认 1）→ 边框按 1:1 原尺寸上屏，圆角半径在弹窗上被放大约 1.7 倍，
        // 与游戏静帧对不上（弹窗/按钮看起来"圆角过大、像自绘"）。
        const float SliceMul = 1242f / 720f;                   // 1.725 = 1/(720/1242)，见注释

        public const string CategorySolo = "solo";
        public const string CategoryEnemy = "enemy";
        public const string CategoryTwins = "twins";
        public const string CategoryUnclassified = "unclassified";
        static readonly string[] CategoryOrder =
            { CategoryAll, CategorySolo, CategoryEnemy, CategoryTwins, CategoryUnclassified };
        /* 【2026-12-02 实机反馈 #4】顶部分类标签只留文字、且要短：
         *   原先「敌人/换装 88」这类"名字+条数"在 5 等分槽（step≈129.6、Text 宽 119.6）里
         *   放不下（5+1 字 ≈ 160px），会压到隔壁标签上；现在条数只在「筛选与搜索」弹窗的
         *   分类节显示（BuildIconSection 的 lab.text = "名字\n条数"，那里有 116×64 两行位），
         *   顶部只显示 2~3 字的名字。 */
        static readonly string[] CategoryLabel =
            { "全部", "单人", "敌人", "双人", "未归类" };

        // 弹窗里的一枚筛选按钮（职业/属性 = 菱形图标，稀有度 = 字样按钮）——CgGallery.DlgToggle 同款
        class DlgToggle
        {
            public int value;
            public RectTransform rt;
            public RawImage icon;
            public Image bg;
            public bool disabled;
        }

        // ---- 几何常量（画布 720×1600 参考系）
        // 2026-11-25：换成游戏"角色图鉴"页 prefab 序列化真值（uis.bundle
        // UI_TestPlayList / UI_Material 的 ScrollView/Sample1..7，两处完全一致）：
        //   槽位 200×720；列 pos x = -454/-172/110/392 → 列步 282（列距 82）；
        //   行 pos y = -397/-1217 → 行步 820（行距 100）；
        //   padding 左 67（1242 − 67×2 − 4×200 − 3×82 = 66 右侧余量，截图右侧是滚动条）。
        // 换算 ×720/1242（=0.5797）→ 槽位 116×417、列距 47.6、行距 58、左 pad 39。
        const float ViewW = 720f, ViewH = 1600f;
        const float HeaderH = 104f;                  // 顶部按钮带高（同 viewer 顶栏）
        // ---- 顶部分类标签栏（2026-11-26 建，2026-11-28 按截图实测校正）
        // 游戏真值（uis.bundle UI_Material/GrpFilter 序列化，1242×2688 空间）：
        //   每个标签 = 1 个 GameObject（UISprite 底板 alpha=0 透明热区 + Button）360×128，
        //   anchor=(0.5,1)、pivot=中心、pos y=-280、x=-406/0/+406；
        //   子 Text：anchor=(0.5,1)、pivot=(0.5,0.5)、pos y=-64、size 200×100、48 号
        //   —— 即文字中心 = 按钮垂直中心（216+64=280）；点击热区就是这整块 360×128。
        //   子 Back/Now：anchor=(0,0)-(1,0)、pivot=(0.5,0)、pos(0,0)、size (0,6) ——
        //   底缘装饰线，自按钮底边(344)向上 6px（占 338..344），全标签宽；
        //   未选 Back alpha=0.235、选中 Now alpha=1（UISprite=UIbak_001 白）。
        // 【2026-11-28 截图实测复核】game_charlist_ref.jpg（864×1920 = 1080×2400 真机截图
        //   ×0.8；设计宽铺满屏宽 → scale=0.69565，画布垂直居中 → letterbox 上沿 24.9px，
        //   实测内容恰从第 25 行开始，映射 image_y = 24.9 + 0.69565×设计y）：
        //   · 三标签文字墨水中心 image y=221.0 → 设计 281.8（真值 280，±2 吻合）→
        //     "文字中心=按钮中心" 成立；
        //   · 横线中心 image 262.3 → 设计 341.3（真值 338..344 中心 341，精确吻合）
        //     → 线确实在按钮底缘，不是紧贴文字下方；
        //   · Now 线宽 image 252 → 设计 362 ≈ 槽位 360 全宽（x 25..274 ↔ 槽位 35..395）；
        //   · 未选暗线 alpha 实测 0.235/0.267（真值 0.235）；线高实测 ~6 设计（含 JPEG 晕）；
        //   · 选中/未选中文字墨水亮度 mean 226/230 → 游戏两态同白、不加暗。
        //   → 标签行纵向位置维持 prefab 真值 TabBarTop=166.6，指示线维持按钮底缘。
        // 换算 720×1600（×0.5797 / ×0.5952）：高 74、距顶 166.6、指示条高 3.6。
        // 本页 5 个标签（全部/单人/敌人换装/双人/未归类），真值只有 3 个 → 横向等距压缩
        // （既定决策）：可用宽 = 720 − 2×24 − 24 = 648，5 槽步进 129.6；热区 = 整槽矩形。
        // 【2026-11-29 修：顶部大面积空白】真值 166.6 是游戏那个"有货币条/标题区"的页面
        // 位置；本页顶栏只有返回/标题/筛选（y 18..84），照搬真值的绝对位置就在 84..338
        // 之间留下 254px 纯背景（2026-11-28 截图逐行实测：82..151 与 204..337 两段全空，
        // 卡片首行从 y=338 才开始）。现按"标签紧跟顶栏、网格紧跟标签"重排：
        //   TabBarTop 166.6 → 138（文字中心，标签上沿 101，距返回按钮下沿 84 留 17px）；
        //   网格 offsetMax 只让出 TabBarBandH（旧式再叠一次 HeaderH = 重复扣 104px，是空白主因）。
        // → 首行卡顶从 y≈338 提到 ≈197（收回约 141px ≈ 屏高 8.8%）。
        const float TabBarTop = 138f;                // 标签中心距顶（原真值 166.6，见上）
        const float TabH = 74f;                      // 128×0.5797…
        const float TabBarSide = 24f;                // 两侧留白
        // 右侧无需再让位：筛选按钮在顶栏带内（y=-20..-84），标签栏在 y=138，
        // 纵向完全不重叠（2026-11-26 截图核对）。原先让 92px 导致 5 槽被压到 114/槽。
        const float TabBarRightPad = 24f;
        const float TabHitGutter = 4f;               // 热区宽 = 槽位步进 − 4（相邻热区留 4px 缝）
        const float TabUnderH = 3.6f;                // Back/Now 指示条 6×0.5952
        /// <summary>标签栏占的竖向带宽（屏幕顶 → 网格上沿）：TabBarTop + TabH/2 + 余量。
        /// 【2026-11-29】这是**绝对**量（从屏幕顶算），网格 offsetMax 直接用它，
        /// 不要再加 HeaderH（旧式 `HeaderH + TabBarBandH` 把 104px 的顶栏带算了两遍）。</summary>
        const float TabBarBandH = TabBarTop + TabH * 0.5f + 8f;   // 138 + 37 + 8 = 183
        const int Columns = 4;                       // 一排 4 卡
        const float CellW = 116f;                    // 槽位 200 × 0.5797（4×116+3×47.6+39+39=720 恰好铺满）
        const float CellH = 417f;                    // 槽位 720 × 0.5797
        const float GapX = 47.6f;                    // 列距 82 × 0.5797
        const float GapY = 58f;                      // 行距 100 × 0.5797
        const int PadSide = 39;                      // 左边距 67 × 0.5797（右同样，铺满由 childAlignment 吸收）
        const int PadEdge = 39;                      // 顶/底同普通边距（菱形悬出在卡内，不占行距）
        // 卡内子件（均为槽位中心系真值 × 0.5797）：
        const float CardBackW = 138f;                // Battlebak_001 238×700 → 138×406（比槽位宽 22×0.58）
        const float CardBackH = 406f;
        const float PortraitW = 128f;                // MainTexture 220×698 → 128×405
        const float PortraitH = 405f;
        const float DecoW = 144f;                    // UIbak_046a 248×806 → 144×467（上下悬出底板）
        const float DecoH = 467f;
        const float EdgeIconSize = 58f;              // 菱形 100×100 → 58
        const float PropIconY = 191f;                // 属性 @ y=330 × 0.58（嵌银框上插座）
        const float KindIconY = -196f;               // 职业 @ y=-338 × 0.58（嵌银框下插座）
        const float ChoiceExtend = 4f;               // 选中框外扩

        // ---- P1 分批装载常量（CgGallery 原值照搬）
        const int StripWarmCount = 25;
        const int StripPrefetchStep = 15;
        const int StripResidentCap = 40;
        const int StripFrameBudgetMs = 4;
        static readonly Color StripPlaceholder = new Color(0.16f, 0.15f, 0.18f);

        // ---- 配色
        static readonly Color GridBgColor = new Color(0.10f, 0.08f, 0.13f, 0.97f);
        static readonly Color TextColor = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color EmptyColor = new Color(0.62f, 0.62f, 0.70f, 1f);
        static readonly Color BtnDarkColor = new Color32(0x13, 0x10, 0x1F, 0xFF);   // 白底按钮深字

        // ---- 数据 / 筛选状态
        Transform canvasParent;     // viewer 画布（GridRoot 与弹窗都挂画布下）
        CgData data;
        Font font;
        Font heavyFont;
        string galleryRoot;
        readonly List<CharEntry> chars = new List<CharEntry>();
        int activeElement, activeRarity, activeKind;
        // 【2026-11-29 修：稀有度默认选中 N】稀有度 N 的真实值就是 0，而 activeRarity == 0
        // 一直被当作"该轴不筛"的哨兵 → 弹窗一打开 N 就被点亮（用户报的 bug）。
        // 现用独立布尔区分两件事：rarityOn = 该轴是否生效，activeRarity = 生效时的档位
        //（0 = N / 1 = R / 2 = SR / 3 = SSR）。其余三轴（属性/职业/分类）的值域不含 0，
        // 不需要这层区分。
        bool rarityOn;
        string query = "";
        // 分类标签（2026-11-26）："" = 全部。与筛选弹窗的分类节双向同步。
        string activeCategory = CategoryAll;
        bool dirty;
        float rebuildAt;
        bool suppressSearchEvent;
        int selectedId = -1;

        // ---- UI
        GameObject rootGo, popupRoot, emptyGo;
        RectTransform popupPanelRt;
        RectTransform contentRt, viewportRt;
        ScrollRect scroll;
        GridLayoutGroup grid;
        Text filterBtnLabel;
        InputField popupSearch;
        readonly List<DlgToggle> dlgKind = new List<DlgToggle>();
        readonly List<DlgToggle> dlgProp = new List<DlgToggle>();
        readonly List<DlgToggle> dlgRare = new List<DlgToggle>();
        readonly Dictionary<int, Image> cardFrames = new Dictionary<int, Image>();   // id → 卡底板（选中态 tint 备用）
        readonly Dictionary<int, GameObject> cardChoices = new Dictionary<int, GameObject>();
        readonly Dictionary<int, RawImage> stripPics = new Dictionary<int, RawImage>();   // id → 立绘槽
        readonly Dictionary<int, string> stripPortrait = new Dictionary<int, string>();
        bool built;
        int noImageCards;                            // 本次重建里"无缩略图 → NO IMAGE"的卡数（冒烟用）
        // 卡底板真值（冒烟断言用）：id → Battlebak 文件名（"" = 无属性不铺底）、是否启用
        readonly Dictionary<int, string> cardBackFiles = new Dictionary<int, string>();
        readonly Dictionary<int, bool> cardBackEnabled = new Dictionary<int, bool>();

        // ---- P1 缩略图分批装载（竖向窗口）
        // 【2026-11-26 复用】已解码贴图移到共享仓库 CgThumbStore（与 CG 图鉴同一份）：
        // 本页只保留「自己的滚动窗口 + 入队队列 + 每帧预算」，贴图存取/淘汰交给仓库。
        // 队列与窗口状态必须留在这里 —— 竖向网格的窗口是「首可见卡 − 一行」，与图鉴的
        // 横向条带（first−1）不同，节奏与排版耦合，不能共享。
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly Dictionary<string, Vector4> dlgBorders = new Dictionary<string, Vector4>();
        CgThumbStore thumbStore;
        readonly HashSet<int> thumbQueued = new HashSet<int>();
        readonly Queue<int> thumbQueue = new Queue<int>();
        readonly System.Diagnostics.Stopwatch stripClock = new System.Diagnostics.Stopwatch();
        List<CharEntry> stripVis;
        int stripScrollAnchor = -1;
        int stripLastFirst = -1;
        bool stripQueueIdle = true;

        /// <summary>冒烟/截图专用：强制同步解码全部缩略图（edit-mode 默认就是同步）。</summary>
        public bool ForceStripSync;
        /// <summary>冒烟专用：edit-mode 下也走异步窗口路径（配合 PumpStripForTest 手动泵）。</summary>
        public bool ForceStripAsync;

        /// <summary>卡片点击回调（CgCharaViewerUi 注入：SelectChar(id) 进鉴赏页）。</summary>
        public Action<int> OnCardClicked;

        /// <summary>分类条目点击回调（2026-11-26）：viewer 用它区分装载路径 ——
        /// 单人走原 ShowChar(charID=cb) 流程；敌人/换装/未归类也是 cb 号直载；
        /// 双人需要按 twinsMembers 建合并骨（CgActors 支持 model_ 子节点渲染）。</summary>
        public Action<int, string> OnSpineCardClicked;

        public bool Visible => rootGo != null && rootGo.activeSelf;
        public bool IsFilterPopupOpen => popupRoot != null && popupRoot.activeSelf;
        public int TotalChars => chars.Count;
        public int CardCount => contentRt != null ? contentRt.childCount : 0;
        public int ConstraintCount => grid != null ? grid.constraintCount : 0;
        public int SelectedId => selectedId;

        // P1 只读钩子（冒烟断言用，CgGallerySmoke 同名口径）。
        // 注：自 2026-11-26 起贴图在共享仓库里，**按本页角色 id 集切片计数** ——
        // 直接报仓库总数会把 CG 图鉴解码的图也算进来，断言口径就变了。
        public int ThumbTexCount => stripPortrait.Keys.Count(id => thumbStore != null && thumbStore.Has(id));
        public int ThumbPending => thumbQueue.Count;
        public int CardsWithTexture => stripPics.Count(kv => kv.Value != null && kv.Value.texture != null);
        /// <summary>当前结果里标了 NO IMAGE 的卡数（2026-11-29：charpics 无源的条目不再凑图）。</summary>
        public int NoImageCards => noImageCards;
        /// <summary>该卡用的底板文件（"" = 无属性、不铺底；不在当前结果为 null）。</summary>
        public string CardBackFileOf(int id) => cardBackFiles.TryGetValue(id, out var f) ? f : null;
        /// <summary>该卡的底板 Image 是否启用（无属性 = false）。</summary>
        public bool CardBackEnabledOf(int id) => cardBackEnabled.TryGetValue(id, out var b) && b;
        public int ActiveElement => activeElement;
        public int ActiveRarity => activeRarity;
        public int ActiveKind => activeKind;
        /// <summary>稀有度轴是否生效（2026-11-29：与 activeRarity 分开 —— N=0 时两者才能区分）。
        /// 断言"默认无选择"用它是 false + RareToggleSelected 全 false。</summary>
        public bool RarityFilterActive => rarityOn;
        /// <summary>该档稀有度按钮当前是否高亮（冒烟断言默认态 = 全 false）。</summary>
        public bool RareToggleSelected(int value)
        {
            var t = dlgRare.Find(x => x.value == value);
            return t != null && !t.disabled && rarityOn && t.value == activeRarity;
        }
        public string Query => query;
        // ---- 分类页只读钩子（2026-11-26 冒烟断言）
        public string ActiveCategory => activeCategory;
        public string[] CategoryTabs => CategoryOrder;
        public int CategoryCount(string cat) => categoryCounts.TryGetValue(cat ?? CategoryAll, out var n) ? n : 0;
        /// <summary>顶部标签当前文字（冒烟断言：只有分类名、不含条数）。</summary>
        public string CategoryTabText(string cat)
            => tabTexts.TryGetValue(cat ?? CategoryAll, out var t) && t != null ? t.text : "";
        /// <summary>条目的分类（-1 = 无此 id）；冒烟核对四类归属用。</summary>
        public string CategoryOf(int id) => chars.Find(c => c.id == id)?.category ?? "";
        /// <summary>条目的显示名（含双人合成名）。</summary>
        public string NameOfSpine(int id) => chars.Find(c => c.id == id)?.name ?? "";
        /// <summary>条目的稀有度档位（0=N/1=R/2=SR/3=SSR；-1 = 不在列表）。语音页
        /// n=14..17 的「非 N 卡才显示」判定用它（Character_C.rare 同源）。</summary>
        public int RarityOf(int id) => chars.Find(c => c.id == id)?.rarity ?? -1;

        /// <summary>条目的双人成员（空 = 非双人）。</summary>
        public int[] TwinsMembersOf(int id) => chars.Find(c => c.id == id)?.twinsMembers.ToArray() ?? new int[0];
        /// <summary>条目是否为"无属性/无职业"（筛选兜底断言用）。</summary>
        public bool IsAxislessOf(int id, string axis)
        {
            var c = chars.Find(x => x.id == id);
            if (c == null) return false;
            return axis == "element" ? c.element == 0 : c.kind == 0;
        }
        public InputField PopupSearch => popupSearch;
        public int PopupKindCount => dlgKind.Count;
        public int PopupPropCount => dlgProp.Count;
        public int PopupRareCount => dlgRare.Count;

        // ================================================================ 初始化

        // canvasParent = viewer 画布（GridRoot 与弹窗都挂画布下，弹窗在网格根之后建 → 盖上层）。
        public void Initialize(Transform canvasParentTf, CgData d, Font f, Action<int> onCardClicked)
        {
            canvasParent = canvasParentTf;
            data = d;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            OnCardClicked = onCardClicked;
            LoadData();
            // 延迟到首次 Show() 再建 UI：canvas 在 Open 前是 inactive，编辑态建时布局尺寸拿不到
        }

        // 数据源与 CgCharaViewerUi.LoadChars / CgGallery.LoadData 同口径。
        void LoadData()
        {
            galleryRoot = null;
            foreach (var rootDir in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(rootDir)) continue;
                if (File.Exists(Path.Combine(rootDir, "gallery.json"))) { galleryRoot = rootDir; break; }
            }
            if (galleryRoot == null)
            {
                Debug.LogWarning("[TKFM] [chargrid] 找不到 gallery.json（先跑 work/tools/build_gallery.py），网格为空");
                return;
            }
            // 共享贴图仓库：按数据根取同一实例（与 CG 图鉴共用已解码的 gallery/chars/<id>.png）
            thumbStore = CgThumbStore.For(galleryRoot);
            var jo = JObject.Parse(File.ReadAllText(Path.Combine(galleryRoot, "gallery.json")));

            // 分类真值 = spines[]（310 个 cb bundle，2026-11-26）。本页现在收**全部四类**
            //（单人 214 + 敌人/NPC/换装 88 + 双人 5 + 未归类 3），旧版只收 chars[] 的 214 人。
            var spines = jo["spines"] as JArray;
            if (spines != null && spines.Count > 0)
            {
                // chars[] 的 cgs 按 id 索引（分类页里单人条目也带 CG，供搜索用）
                var cgsById = new Dictionary<int, List<CgEntry>>();
                foreach (var c in jo["chars"] as JArray ?? new JArray())
                {
                    int cid = (int?)c["id"] ?? 0;
                    if (cid <= 0) continue;
                    var list = new List<CgEntry>();
                    foreach (var g in c["cgs"] as JArray ?? new JArray())
                    {
                        var cg = new CgEntry
                        {
                            title = (string)g["title"] ?? "",
                            script = (string)g["script"] ?? "",
                        };
                        foreach (var x in g["cast"] as JArray ?? new JArray())
                            cg.cast.Add((string)x ?? "");
                        list.Add(cg);
                    }
                    cgsById[cid] = list;
                }

                foreach (var s in spines)
                {
                    var it = new CharEntry
                    {
                        id = (int?)s["cb"] ?? (int?)s["id"] ?? 0,
                        name = (string)s["name"] ?? "",
                        rarity = (int?)s["rarity"] ?? 0,
                        rarityLabel = (string)s["rarityLabel"] ?? "N",
                        element = (int?)s["element"] ?? 0,
                        elementLabel = (string)s["elementLabel"] ?? "无",
                        kind = (int?)s["kind"] ?? 0,
                        kindLabel = (string)s["kindLabel"] ?? "无",
                        sortVal = (int?)s["sortVal"] ?? 0,
                        portrait = (string)s["thumbnail"] ?? "",
                        category = (string)s["category"] ?? CategoryEnemy,
                        innerCb = (int?)s["innerCb"] ?? 0,
                        hasSpineRow = true,
                    };
                    foreach (var p in s["prefabs"] as JArray ?? new JArray())
                        it.prefabs.Add((string)p ?? "");
                    foreach (var m in s["twinsMembers"] as JArray ?? new JArray())
                        it.twinsMembers.Add((int)m);
                    // 短名/标签：单人条目沿用 chars[] 的 tag/short（搜索体验一致）；
                    // 其余按全名切（与 CgGalleryBuilder.ShortName 同口径）
                    if (cgsById.TryGetValue(it.id, out var cgList)) it.cgs = cgList;
                    if (string.IsNullOrEmpty(it.tag) && it.name.Contains("\u3000"))
                        it.tag = it.name.Substring(0, it.name.IndexOf('\u3000'));
                    it.shortName = it.name.Contains("\u3000")
                        ? it.name.Substring(it.name.LastIndexOf('\u3000') + 1)
                        : it.name;
                    if (it.id > 0) chars.Add(it);
                }
                Debug.Log($"[TKFM] [chargrid] 分类条目 {chars.Count}（solo/enemy/twins/unclassified 全覆盖）· root={galleryRoot}");
                BuildCategoryCounts();
                LoadDlgBorders();
                return;
            }

            // ---- 兜底：旧数据根没有 spines[]（未跑 build_gallery.py / 设备端未升级）
            // 只收 chars[] 的 R+ 214 人，分类恒为 solo，并显式提示分类不完整。
            Debug.LogWarning("[TKFM] [chargrid] gallery.json 缺 spines[]（先跑 work/tools/build_gallery.py）：" +
                             "分类页只有单人类，敌人/换装/双人/未归类为空");
            foreach (var c in jo["chars"] as JArray ?? new JArray())
            {
                var it = new CharEntry
                {
                    id = (int?)c["id"] ?? 0,
                    name = (string)c["name"] ?? "",
                    jp = (string)c["jp"] ?? "",
                    shortName = (string)c["short"] ?? "",
                    tag = (string)c["tag"] ?? "",
                    portrait = (string)c["portrait"] ?? "",
                    rarity = (int?)c["rarity"] ?? 0,
                    rarityLabel = (string)c["rarityLabel"] ?? "",
                    element = (int?)c["element"] ?? 0,
                    elementLabel = (string)c["elementLabel"] ?? "",
                    kind = (int?)c["kind"] ?? 0,
                    kindLabel = (string)c["kindLabel"] ?? "",
                    category = CategorySolo,
                };
                foreach (var g in c["cgs"] as JArray ?? new JArray())
                {
                    var cg = new CgEntry
                    {
                        title = (string)g["title"] ?? "",
                        script = (string)g["script"] ?? "",
                    };
                    foreach (var x in g["cast"] as JArray ?? new JArray())
                        cg.cast.Add((string)x ?? "");
                    it.cgs.Add(cg);
                }
                if (it.id > 0) chars.Add(it);
            }
            Debug.Log($"[TKFM] [chargrid] 角色网格 {chars.Count} 人（无分类数据）· root={galleryRoot}");
            BuildCategoryCounts();
            LoadDlgBorders();
        }

        /// <summary>分类 → 条数（标签栏显示用；含"全部"）。</summary>
        readonly Dictionary<string, int> categoryCounts = new Dictionary<string, int>();
        void BuildCategoryCounts()
        {
            categoryCounts.Clear();
            categoryCounts[CategoryAll] = chars.Count;
            foreach (var c in chars)
                categoryCounts[c.category] = (categoryCounts.TryGetValue(c.category, out var n) ? n : 0) + 1;
        }

        // 弹窗 9-slice 边距（gallery/ui/ui.json 的 borders，Unity 语义 (l,b,r,t)）——
        // CgGallery.LoadDlgBorders 同款（键与兜底值一致）。
        void LoadDlgBorders()
        {
            Vector4 Fallback(string key) => key switch
            {
                "dlg_panel" => new Vector4(24, 24, 24, 24),
                "dlg_bar" => new Vector4(20, 20, 20, 20),
                "dlg_soft" => new Vector4(16, 16, 16, 16),
                "dlg_rarebg" => new Vector4(8, 8, 8, 8),
                "dlg_btn_dark" => new Vector4(30, 30, 30, 30),
                "dlg_btn_ok" => new Vector4(24, 12, 24, 12),
                "dlg_btn_cancel" => new Vector4(24, 12, 24, 12),
                _ => new Vector4(0, 0, 0, 0),
            };
            foreach (var k in new[] { "dlg_panel", "dlg_bar", "dlg_soft", "dlg_rarebg",
                     "dlg_btn_dark", "dlg_btn_ok", "dlg_btn_cancel" })
                dlgBorders[k] = Fallback(k);
            if (galleryRoot == null) return;
            var p = Path.Combine(galleryRoot, "gallery/ui/ui.json");
            if (!File.Exists(p)) return;
            try
            {
                var jo = JObject.Parse(File.ReadAllText(p));
                if (jo["borders"] is JObject bs)
                    foreach (var kv in bs)
                    {
                        var a = kv.Value as JArray;
                        if (a != null && a.Count == 4)
                            dlgBorders[kv.Key] = new Vector4((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
                    }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TKFM] [chargrid] ui.json 解析失败，弹窗 9-slice 用默认边距: " + e.Message);
            }
        }

        // ================================================================ 显隐 / 构建

        public void Show()
        {
            if (rootGo == null)
            {
                BuildUi();
                Refresh();
            }
            rootGo.SetActive(true);
            // 重开/回网格：按当前视口重排窗口（缓存命中秒出，被 Trim 掉的重新入队）
            if (!SyncStripLoad && stripVis != null && stripVis.Count > 0)
                EnsureGridWindow(FirstVisibleCardIndex(), resetAnchor: true);
        }

        public void Hide()
        {
            if (rootGo != null) rootGo.SetActive(false);
            CloseFilterPopup();
        }

        void BuildUi()
        {
            if (built) return;
            built = true;

            // 全屏根：自身 Image 挡射线 —— 网格页时 TouchArea（viewer 侧）收不到点击，
            // 点卡不会触发 spine 触摸分区（重构要求）。
            var root = new GameObject("GridRoot", typeof(RectTransform), typeof(Image));
            root.transform.SetParent(canvasParent, false);   // 与 ViewerRoot 平级（canvas 直子级）
            rootGo = root;
            Stretch((RectTransform)root.transform);
            var rimg = root.GetComponent<Image>();
            rimg.color = GridBgColor;
            rimg.raycastTarget = true;

            // ---- 顶部：左上 btn_back（UIbtn_043 白胶囊）+ 居中标题 + 右上「筛选与搜索」
            var back = Panel("GridBtnBack", root.transform, Color.white);
            var brt = (RectTransform)back.transform;
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(0, 1);
            brt.pivot = new Vector2(0, 1);
            brt.sizeDelta = new Vector2(150, 65);
            brt.anchoredPosition = new Vector2(16, -18);
            var bimg = back.GetComponent<Image>();
            var bsp = LoadSpritePlain("gallery/ui/btn_back.png");
            if (bsp != null) bimg.sprite = bsp;
            bimg.raycastTarget = true;
            var backBtn = back.AddComponent<Button>();
            backBtn.targetGraphic = bimg;
            backBtn.onClick.AddListener(() => OnBackClicked?.Invoke());
            var btxt = NewText("Text", brt, LoadHeavyFont(), 28, BtnDarkColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)btxt.transform);
            btxt.text = "返回";

            var title = NewText("GridTitle", root.transform, LoadHeavyFont(), 36, TextColor, TextAnchor.MiddleCenter);
            var trt = (RectTransform)title.transform;
            trt.anchorMin = new Vector2(0.5f, 1); trt.anchorMax = new Vector2(0.5f, 1);
            trt.pivot = new Vector2(0.5f, 1);
            trt.sizeDelta = new Vector2(300, 56);
            trt.anchoredPosition = new Vector2(0, -12);
            title.text = "角色鉴赏";
            title.fontStyle = FontStyle.Bold;

            var filterBtn = Panel("FilterOpenBtn", root.transform, Color.white);
            var fbrt = (RectTransform)filterBtn.transform;
            fbrt.anchorMin = new Vector2(1, 1); fbrt.anchorMax = new Vector2(1, 1);
            fbrt.pivot = new Vector2(1, 1);
            fbrt.sizeDelta = new Vector2(240, 64);
            fbrt.anchoredPosition = new Vector2(-24, -20);
            var fimg = filterBtn.GetComponent<Image>();
            var fsp = LoadedSprite("dlg_btn_cancel");
            if (fsp != null) { fimg.sprite = fsp; fimg.type = Image.Type.Sliced; fimg.pixelsPerUnitMultiplier = SliceMul; }
            fimg.color = Color.white;
            var filterBtn2 = filterBtn.AddComponent<Button>();
            filterBtn2.targetGraphic = fimg;
            filterBtn2.onClick.AddListener(OpenFilterPopup);
            filterBtnLabel = NewText("Label", fbrt, LoadHeavyFont(), 28, BtnDarkColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)filterBtnLabel.transform);
            filterBtnLabel.text = "筛选与搜索";

            // ---- 分类标签栏（真值 UI_Material/GrpFilter，见 TabBarTop 注释）
            // 放在顶部按钮带下方、网格之上；网格 viewport 的 offsetMax 相应下压。
            BuildCategoryTabs(root.transform);

            // ---- 滚动网格：单层 GridLayoutGroup(4 列) + ContentSizeFitter
            var sv = new GameObject("GridScroll", typeof(RectTransform), typeof(ScrollRect));
            sv.transform.SetParent(root.transform, false);
            var srt = (RectTransform)sv.transform;
            Stretch(srt);
            // 【2026-11-29】只让出标签栏带宽（TabBarBandH 已是从屏幕顶算的绝对量；
            // 旧式 `-(HeaderH + TabBarBandH)` 把顶栏带重复算了 104px，是顶部大空白主因）。
            srt.offsetMax = new Vector2(0, -TabBarBandH);
            scroll = sv.GetComponent<ScrollRect>();
            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            vp.transform.SetParent(sv.transform, false);
            viewportRt = (RectTransform)vp.transform;
            Stretch(viewportRt);
            /* 【2026-11-29 修：上下滑动不跟手】
             * 症状 = "要滑好几下才响应"。根因是**可拖拽表面只有卡片本身**：
             *   ScrollRect 的拖拽事件靠射线命中的 Graphic 沿父链冒泡，落点是卡片槽位的
             *   Image（116×417）—— 列距 47.6、行距 58、四周 padding 39 全是空档，
             *   命中空档时射线打到 GridRoot 的全屏底图（在 ScrollRect **之外**）→
             *   事件根本到不了 ScrollRect → 这次滑动被吞。银框 Deco 是 144 宽且
             *   raycastTarget=false，视觉上卡更宽，可拖区域却更窄，空档率实测 ≈26%。
             * 修法 = 给 Viewport 铺一张全屏透明 Raycast 图（alpha=0 也吃射线，uGUI 不看
             * alpha），它在本层最底（Content 之后建 ⇒ 卡片仍优先命中），于是视口内
             * 任何位置起手都能冒泡到 ScrollRect。
             */
            var vpImg = vp.AddComponent<Image>();      // 自带 CanvasRenderer（RectMask2D 亦已满足）
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;
            contentRt = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            contentRt.SetParent(viewportRt, false);
            contentRt.anchorMin = new Vector2(0, 1); contentRt.anchorMax = new Vector2(1, 1);
            contentRt.pivot = new Vector2(0.5f, 1);
            contentRt.sizeDelta = new Vector2(0, 0);
            contentRt.anchoredPosition = Vector2.zero;
            grid = contentRt.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(CellW, CellH);
            grid.spacing = new Vector2(GapX, GapY);              // 列步 282 / 行步 820（prefab 真值 ×0.5797）
            grid.padding = new RectOffset(PadSide, PadSide, PadEdge, PadEdge);
            grid.childAlignment = TextAnchor.UpperCenter;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = Columns;
            contentRt.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = viewportRt;
            scroll.content = contentRt;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 40;
            scroll.inertia = true;
            // 【2026-11-29】惯性手感：默认 decelerationRate=0.135 衰减偏快，310 条（≈78 行、
            // 内容高 ≈3.7 万）甩一下只走半屏，用户体感就是"滑不动/要滑好几下"。
            // 0.07 = 阻尼更慢、单次甩动行程约 2 倍；elasticity 收紧避免端头回弹过大。
            scroll.decelerationRate = 0.07f;
            scroll.elasticity = 0.12f;

            emptyGo = NewText("Empty", root.transform, font, 28, EmptyColor, TextAnchor.MiddleCenter).gameObject;
            var ert = (RectTransform)emptyGo.transform;
            ert.anchorMin = new Vector2(0.5f, 0.5f); ert.anchorMax = new Vector2(0.5f, 0.5f);
            ert.sizeDelta = new Vector2(560, 120);
            ert.anchoredPosition = new Vector2(0, -HeaderH / 2f);
            emptyGo.SetActive(false);
            emptyGo.GetComponent<Text>().text = "";   // 文案由 UpdateEmptyHint 按状态写

            BuildPopup();
        }

        /// <summary>网格页返回按钮（CgCharaViewerUi 注入：网格页 = OnCloseRequested 落点）。</summary>
        public Action OnBackClicked;

        // ================================================================ 分类标签栏
        // 真值 = uis.bundle UI_Material/GrpFilter（2026-11-26 序列化取证，2026-11-28 截图
        // 复核，两来源逐项吻合——详见常量区注释）：
        //   按钮底板 UISprite=UIbak_001，m_Color alpha=0（不可见，只作点击热区，
        //   热区 = 整个标签矩形，文字主体必然落在热区内）；
        //   子节点 Back / Now 是底缘 6px 指示条（同一 UISprite，全标签宽），未选
        //   Back alpha=0.235、选中 Now alpha=1；Text anchor=(0.5,1)/y=-64 →
        //   文字中心 = 按钮中心，48 号 + GradientOutline(effectColor=(0.729,0.498,1,0.235),
        //   distance (1,-1)) 描边。
        // 本页 5 个标签（全部/单人/敌人换装/双人/未归类）—— 真值 prefab 只有 3 个槽位，
        // 故按真值的**视觉语法**（透明热区 + 底缘指示条 + 描边文字）等距重排，不做像素照抄。
        // 【2026-11-28 修复（用户报告：响应区域小且偏下）】旧实现把 Text 锚在按钮中心
        //   (0.5,0.5) 再加 y=TabTextY(-38)——文字中心被顶到热区中心上方 38 画布px，点文字
        //   打不到按钮；且热区宽 min(TabW,step-6) 缩水。现按真值语义复刻：Text
        //   anchor=(0.5,1)/pivot=(0.5,0.5)/y=-TabH/2（=游戏 (0.5,1)/y=-64×0.5952≈38），
        //   文字中心与热区中心重合；热区放开为整槽矩形（步进-4）。
        readonly Dictionary<string, GameObject> tabNow = new Dictionary<string, GameObject>();
        readonly Dictionary<string, Text> tabTexts = new Dictionary<string, Text>();

        void BuildCategoryTabs(Transform parent)
        {
            var bar = new GameObject("CategoryTabs", typeof(RectTransform));
            bar.transform.SetParent(parent, false);
            var brt = (RectTransform)bar.transform;
            // 几何只用 sizeDelta 一处定义（不再叠加 offsetMax —— 两者会互相抵消，
            // 之前让 5 槽整体左偏 13px）：左右各留 TabBarSide，右侧再让出筛选按钮宽度。
            float barW = ViewW - TabBarSide * 2 - TabBarRightPad;
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(1, 1);
            brt.pivot = new Vector2(0.5f, 1);
            brt.sizeDelta = new Vector2(-(TabBarSide * 2 + TabBarRightPad), TabH);
            brt.anchoredPosition = new Vector2(-TabBarRightPad * 0.5f, -TabBarTop + TabH * 0.5f);

            float usable = barW;
            float step = usable / CategoryOrder.Length;
            for (int i = 0; i < CategoryOrder.Length; i++)
            {
                string cat = CategoryOrder[i];
                float cx = -usable / 2f + step * (i + 0.5f);

                // 热区：透明 UISprite（真值 m_Color alpha=0），点击不显示任何底板。
                // 【2026-11-28】热区 = 整槽矩形（step−4，相邻标签留 4px 缝）——游戏里点
                // 文字主体的矩形就能响应，不再用 min(TabW, step−6) 缩水。
                var btnGo = Panel("Tab_" + cat, bar.transform, PlateColor);
                var rt = (RectTransform)btnGo.transform;
                rt.anchorMin = new Vector2(0.5f, 0.5f); rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(step - TabHitGutter, TabH);
                rt.anchoredPosition = new Vector2(cx, 0);
                var btn = btnGo.AddComponent<Button>();
                btn.targetGraphic = btnGo.GetComponent<Image>();
                string picked = cat;
                btn.onClick.AddListener(() => SelectCategory(picked));

                // 底缘指示条 Back（常驻，暗）/ Now（选中，亮）。
                // 宽度：锚 (0,0)-(1,0) + sizeDelta.x=0 → 自动铺满整个热区槽位宽
                //（2026-11-28 热区放开为 step−4 后线随之全槽宽；截图实测 Now 线=槽位 360 全宽）；
                // 位置 = 按钮底缘（真值 pos(0,0)/pivot(0.5,0)，截图实测线中心设计 341.3 vs 真值 341）。
                var back = Panel("Back", rt, TabUnderOffColor);
                var backRt = (RectTransform)back.transform;
                backRt.anchorMin = new Vector2(0, 0); backRt.anchorMax = new Vector2(1, 0);
                backRt.pivot = new Vector2(0.5f, 0);
                backRt.sizeDelta = new Vector2(0, TabUnderH);
                backRt.anchoredPosition = Vector2.zero;
                back.GetComponent<Image>().raycastTarget = false;

                var now = Panel("Now", rt, TabUnderOnColor);
                var nowRt = (RectTransform)now.transform;
                nowRt.anchorMin = new Vector2(0, 0); nowRt.anchorMax = new Vector2(1, 0);
                nowRt.pivot = new Vector2(0.5f, 0);
                nowRt.sizeDelta = new Vector2(0, TabUnderH);
                nowRt.anchoredPosition = Vector2.zero;
                now.GetComponent<Image>().raycastTarget = false;
                tabNow[cat] = now;

                // 文字：48 号 → 画布 28（48×0.5797≈27.8）。
                // 【2026-11-28 修复】锚点复刻游戏真值：Text anchor=(0.5,1)、pivot=(0.5,0.5)、
                // pos y=-TabH/2（游戏真值 (0.5,1)/y=-64，即从按钮顶下移半个按钮高）→
                // 文字中心精确落在按钮垂直中心 = 热区中心（166.6），点文字即命中。
                // 旧实现锚按钮中心再加 y=-38，把文字顶出热区（根因）。
                // 两态颜色：截图实测选中/未选中墨水亮度 mean 226/230 → 游戏恒白不加暗，
                // 选中态只由 Now 亮线区分（TabTextColor 两态同值）。
                var txt = NewText("Text", rt, LoadHeavyFont(), 28, TabTextColor, TextAnchor.MiddleCenter);
                var trt = (RectTransform)txt.transform;
                trt.anchorMin = new Vector2(0.5f, 1f); trt.anchorMax = new Vector2(0.5f, 1f);
                trt.pivot = new Vector2(0.5f, 0.5f);
                trt.sizeDelta = new Vector2(step - 10f, 60);
                trt.anchoredPosition = new Vector2(0f, -TabH * 0.5f);
                // 标签只显示分类名（2026-12-02 #4：条数移出顶部、只留在筛选弹窗的分类节）。
                // 仍用 Overflow 单行居中：真值 Text(200×100) 是单行，Wrap 会把长名折成两行错版。
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                // 描边：游戏是 UIEffect GradientOutline（effectColor (0.729,0.498,1,0.235)、
                // distance (1,-1)）。用两个 Outline 叠出"上白下紫"的渐变近似：
                // 下右 = 真值紫，上左 = 低透明白（近似分量，非真值实现）。
                var outlineLo = txt.gameObject.AddComponent<Outline>();
                outlineLo.effectColor = TabOutlineColor;
                outlineLo.effectDistance = new Vector2(1f, -1f);
                outlineLo.useGraphicAlpha = true;
                var outlineHi = txt.gameObject.AddComponent<Outline>();
                outlineHi.effectColor = TabOutlineHiColor;
                outlineHi.effectDistance = new Vector2(-1f, 1f);
                outlineHi.useGraphicAlpha = true;
                tabTexts[cat] = txt;
            }
            SyncCategoryTabs();
        }

        // 标签栏配色（真值：指示条 UIbak_001 白 × 0.235/1；GradientOutline effectColor
        // (0.729,0.498,1,0.235) distance (1,-1)）。文字两态恒白——2026-11-28 截图实测
        // 选中/未选中墨水亮度 mean 226/230，游戏不加暗，选中态由 Now 亮线区分。
        static readonly Color PlateColor = new Color(1f, 1f, 1f, 0f);          // 透明热区（真值 alpha=0）
        static readonly Color TabUnderOffColor = new Color(1f, 1f, 1f, 0.235f);
        static readonly Color TabUnderOnColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color TabTextColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color TabOutlineColor = new Color(0.729f, 0.498f, 1f, 0.235f);  // 下右描边（真值色）
        static readonly Color TabOutlineHiColor = new Color(1f, 1f, 1f, 0.20f);         // 上左白描边（渐变近似）

        /// <summary>切分类（标签栏点击 / 筛选弹窗分类节共用同一入口）。</summary>
        public void SelectCategory(string cat)
        {
            if (string.IsNullOrEmpty(cat)) cat = CategoryAll;
            if (cat == activeCategory) return;
            activeCategory = cat;
            SyncCategoryTabs();
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh();
        }

        void SyncCategoryTabs()
        {
            foreach (var cat in CategoryOrder)
            {
                bool sel = cat == activeCategory;
                if (tabNow.TryGetValue(cat, out var now) && now != null) now.SetActive(sel);
                if (tabTexts.TryGetValue(cat, out var t) && t != null)
                {
                    // 顶部只显示分类名（用户口径：条数只在「筛选与搜索」的分类节显示）
                    t.text = CategoryLabel[Array.IndexOf(CategoryOrder, cat)];
                    // 两态恒白（截图实测游戏不加暗，见 TabTextColor 注释）；sel 只用于 Now 线
                    t.color = TabTextColor;
                }
            }
        }

        // ================================================================ 卡片

        // 当前过滤结果重建卡片壳（贴图分批，见 P1）。CgGallery.BuildStrip 同构。
        void Refresh()
        {
            // 结构性空轴先收口（分类 + 搜索词之外的三个轴；搜索词不清，那是用户明确输入）
            PruneEmptyAxes();
            var vis = FilteredChars();
            BuildCards(vis);
            UpdateEmptyHint(vis.Count);
        }

        /// <summary>空态提示：区分「筛选组合互斥」与「该分类本来就没有条目」，
        /// 后者给出"清除筛选"可点的入口（2026-11-26 分类页要求）。</summary>
        void UpdateEmptyHint(int visCount)
        {
            if (emptyGo == null) return;
            bool empty = visCount == 0;
            emptyGo.SetActive(empty);
            if (!empty) return;
            int catTotal = categoryCounts.TryGetValue(activeCategory, out var ct) ? ct : 0;
            var t = emptyGo.GetComponent<Text>();
            if (t == null) return;
            t.text = catTotal == 0
                ? $"{CategoryLabelOf(activeCategory)}分类没有条目"
                : "没有匹配的条目\n（点「筛选与搜索」→「恢复默认」清除条件）";
        }

        static string CategoryLabelOf(string cat)
        {
            int i = Array.IndexOf(CategoryOrder, cat);
            return i >= 0 ? CategoryLabel[i] : cat;
        }

        void BuildCards(List<CharEntry> vis)
        {
            if (contentRt == null) return;
            for (int i = contentRt.childCount - 1; i >= 0; i--)
            {
                var go = contentRt.GetChild(i).gameObject;
                go.SetActive(false);
                DestroyNow(go);
            }
            cardFrames.Clear();
            cardChoices.Clear();
            stripPics.Clear();
            stripPortrait.Clear();
            noImageCards = 0;
            cardBackFiles.Clear();
            cardBackEnabled.Clear();
            // 队列里的 id 属于上一批过滤结果，重建时一并丢掉（贴图缓存保留，命中即秒出）
            thumbQueue.Clear();
            thumbQueued.Clear();
            stripQueueIdle = true;
            stripVis = vis;
            stripLastFirst = -1;
            stripScrollAnchor = -1;
            bool sync = SyncStripLoad;
            foreach (var c in vis)
                BuildCard(c, sync);
            if (contentRt.childCount > 0)
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);
            // 空态文案由 Refresh 的 UpdateEmptyHint 统一写（此处不再改 SetActive，
            // 否则 Refresh → BuildCards 的顺序会二次覆盖）
            SetSelectedId(selectedId);
            // 同步直通（edit-mode 冒烟/截图）已解完全部；运行时只排「首可见卡 − 一行起 25 张」
            if (!sync && vis.Count > 0)
                EnsureGridWindow(FirstVisibleCardIndex(), resetAnchor: true);
        }

        void BuildCard(CharEntry c, bool sync)
        {
            // 卡 = 槽位 cell（点击区）；底板/立绘/银框各自按 prefab 真值居中叠放。
            // 槽位本体透明（游戏的 Sample RectTransform 无 graphic），底板即占位态。
            var card = new GameObject("Card_" + c.id, typeof(RectTransform), typeof(Image));
            card.transform.SetParent(contentRt, false);
            var rt = (RectTransform)card.transform;
            var fimg = card.GetComponent<Image>();
            fimg.color = new Color(0, 0, 0, 0.35f);   // 贴图未到时的暗色占位
            fimg.raycastTarget = true;
            var btn = card.AddComponent<Button>();
            btn.targetGraphic = fimg;
            int id = c.id;
            {
                var entry = c;                        // 分类与 id 一起捕获（双人装载分流用）
                btn.onClick.AddListener(() =>
                {
                    OnCardClicked?.Invoke(entry.id);
                    OnSpineCardClicked?.Invoke(entry.id, entry.category);
                });
            }
            cardFrames[id] = fimg;

            // 底板 Battlebak_00<prop> 242×710（→138×406），居中（横向溢出槽位，同游戏）。
            // 【2026-11-29 修用户报"缩略图背景全是红的"】底板不是单张：uis.bundle 里
            // Battlebak_001..005 是五个属性的配色（实测主色 火(224,80,62)/水(102,163,224)/
            // 风(104,196,112)/光(233,158,79)/暗(134,97,208)），与 Character_C.prop 1..5
            // 一一对应；此前所有卡都固定用 001（=火色）→ 全红。Battlebak_006 是中性灰，
            // 本页不用：用户口径"无属性的角色不填充背景" ⇒ prop=0 直接不铺底板。
            var backGo = new GameObject("Back", typeof(RectTransform), typeof(Image));
            backGo.transform.SetParent(rt, false);
            var brt = (RectTransform)backGo.transform;
            brt.anchorMin = new Vector2(0.5f, 0.5f); brt.anchorMax = new Vector2(0.5f, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(CardBackW, CardBackH);
            brt.anchoredPosition = Vector2.zero;
            var bimg = backGo.GetComponent<Image>();
            bimg.raycastTarget = false;
            if (c.element >= 1 && c.element <= 5)
            {
                var bsp = LoadSpritePlain("gallery/ui/" + CardFrameFile(c.element));
                if (bsp == null) bsp = LoadSpritePlain("gallery/ui/card_frame.png");   // 缺素材回退火色
                if (bsp != null) bimg.sprite = bsp;
                bimg.color = Color.white;
                cardBackFiles[id] = CardFrameFile(c.element);
                cardBackEnabled[id] = true;
            }
            else
            {
                bimg.enabled = false;                 // 无属性（prop=0）：不填充背景
                cardBackFiles[id] = "";
                cardBackEnabled[id] = false;
            }

            // 立绘 MainTexture 220×698（→128×405）居中；贴图分批：同步直通即解，
            // 运行时先占位色/底板
            var imgGo = new GameObject("Pic", typeof(RectTransform), typeof(RawImage));
            imgGo.transform.SetParent(rt, false);
            var irt = (RectTransform)imgGo.transform;
            irt.anchorMin = new Vector2(0.5f, 0.5f); irt.anchorMax = new Vector2(0.5f, 0.5f);
            irt.pivot = new Vector2(0.5f, 0.5f);
            irt.sizeDelta = new Vector2(PortraitW, PortraitH);
            irt.anchoredPosition = Vector2.zero;
            var raw = imgGo.GetComponent<RawImage>();
            raw.raycastTarget = false;
            stripPics[id] = raw;
            stripPortrait[id] = c.portrait;
            var tex = sync ? LoadThumbNow(id) : CachedThumb(id);
            if (tex != null) { raw.texture = tex; raw.color = Color.white; }
            else raw.color = StripPlaceholder;

            // 银色尖角装饰框 Line=UIbak_046a 248×806（→144×467）居中：比底板宽 5、
            // 高 53，上下菱形尖角悬出底板之外；叠在立绘之上盖住帧缘。
            var decoGo = new GameObject("Deco", typeof(RectTransform), typeof(Image));
            decoGo.transform.SetParent(rt, false);
            var drt = (RectTransform)decoGo.transform;
            drt.anchorMin = new Vector2(0.5f, 0.5f); drt.anchorMax = new Vector2(0.5f, 0.5f);
            drt.pivot = new Vector2(0.5f, 0.5f);
            drt.sizeDelta = new Vector2(DecoW, DecoH);
            drt.anchoredPosition = Vector2.zero;
            var dimg = decoGo.GetComponent<Image>();
            var dsp = LoadSpritePlain("gallery/ui/card_deco.png");
            if (dsp != null) dimg.sprite = dsp;
            dimg.raycastTarget = false;

            // 【2026-11-29】无缩略图的条目（charpics 里根本没有该 id 的立绘）不再用 spine
            // 渲染凑图 —— 用户口径：直接标"缺图"，卡面写 NO IMAGE。
            if (string.IsNullOrEmpty(c.portrait)) { BuildNoImageHint(rt); noImageCards++; }

            // 属性菱形 Type1：100×100 @ y=+330（→58 @ y=191），嵌银框上插座
            var propTex = LoadTex("gallery/ui/prop_" + c.element + ".png");
            if (propTex != null)
            {
                var pgo = new GameObject("PropIcon", typeof(RectTransform), typeof(RawImage));
                pgo.transform.SetParent(rt, false);
                var prt = (RectTransform)pgo.transform;
                prt.anchorMin = new Vector2(0.5f, 0.5f); prt.anchorMax = new Vector2(0.5f, 0.5f);
                prt.pivot = new Vector2(0.5f, 0.5f);
                prt.sizeDelta = new Vector2(EdgeIconSize, EdgeIconSize);
                prt.anchoredPosition = new Vector2(0, PropIconY);
                var praw = pgo.GetComponent<RawImage>();
                praw.texture = propTex;
                praw.raycastTarget = false;
            }

            // 职业菱形 Type2：100×100 @ y=-338（→58 @ y=-196），嵌银框下插座
            var kindTex = LoadTex("gallery/ui/kind_" + c.kind + ".png");
            if (kindTex != null)
            {
                var kgo = new GameObject("KindIcon", typeof(RectTransform), typeof(RawImage));
                kgo.transform.SetParent(rt, false);
                var krt = (RectTransform)kgo.transform;
                krt.anchorMin = new Vector2(0.5f, 0.5f); krt.anchorMax = new Vector2(0.5f, 0.5f);
                krt.pivot = new Vector2(0.5f, 0.5f);
                krt.sizeDelta = new Vector2(EdgeIconSize, EdgeIconSize);
                krt.anchoredPosition = new Vector2(0, KindIconY);
                var kraw = kgo.GetComponent<RawImage>();
                kraw.texture = kindTex;
                kraw.raycastTarget = false;
            }

            // 稀有度字样：本页不显示——游戏 prefab 真值（UI_TestPlayList / UI_Material
            // Sample）没有 RareWord 节点，卡面只有 属性/职业 两枚菱形（2026-11-25 移除，
            // 此前从 CgGallery 卡口径带过来的 SSR 字样会与底部职业菱形相挤）。

            // 选中态：UIbak_035 九宫格白色薄纱（最近返回/选中的卡；可选件，低强度不抢视觉）
            var choice = new GameObject("Choice", typeof(RectTransform), typeof(Image));
            choice.transform.SetParent(rt, false);
            var crt = (RectTransform)choice.transform;
            Stretch(crt);
            crt.offsetMin = new Vector2(-ChoiceExtend, -ChoiceExtend);
            crt.offsetMax = new Vector2(ChoiceExtend, ChoiceExtend);
            var cimg = choice.GetComponent<Image>();
            var csp = LoadedSprite("card_choice");
            if (csp != null) { cimg.sprite = csp; cimg.type = Image.Type.Sliced; cimg.pixelsPerUnitMultiplier = SliceMul; }
            cimg.color = new Color(1f, 1f, 1f, 0.30f);
            cimg.raycastTarget = false;
            choice.SetActive(false);
            cardChoices[id] = choice;
        }

        /// <summary>属性 → 卡底文件名（Battlebak_001..005；prop=1 沿用 card_frame.png 旧名）。</summary>
        static string CardFrameFile(int prop) =>
            prop <= 1 ? "card_frame.png" : "card_frame_" + prop + ".png";

        static readonly Color NoImageColor = new Color(0.80f, 0.80f, 0.86f, 0.90f);

        /// <summary>缺图卡面标记（不参与射线，点卡照旧进鉴赏页）。</summary>
        void BuildNoImageHint(RectTransform cardRt)
        {
            var t = NewText("NoImage", cardRt, font, 20, NoImageColor, TextAnchor.MiddleCenter);
            var trt = (RectTransform)t.transform;
            trt.anchorMin = new Vector2(0.5f, 0.5f); trt.anchorMax = new Vector2(0.5f, 0.5f);
            trt.pivot = new Vector2(0.5f, 0.5f);
            trt.sizeDelta = new Vector2(PortraitW - 6, 56);
            trt.anchoredPosition = new Vector2(0f, -18f);
            t.text = "NO IMAGE";
            t.fontStyle = FontStyle.Bold;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
        }

        /// <summary>选中态刷新（viewer 换角色/回网格时同步；-1 = 无）。</summary>
        public void SetSelectedId(int id)
        {
            selectedId = id;
            foreach (var kv in cardChoices)
                if (kv.Value != null) kv.Value.SetActive(kv.Key == id);
        }

        // ================================================================ P1 缩略图分批装载
        // CgGallery.P1 的竖向移植：窗口按「首可见卡 − 一行(4)」排，预取向下方 15 张。

        /// <summary>同步直通：edit-mode（无 PlayerLoop）/ 冒烟 / 截图；ForceStripAsync 可在
        /// edit-mode 强制走异步窗口路径供冒烟手动泵（CgGallery.SyncStripLoad 同口径）。</summary>
        bool SyncStripLoad => ForceStripSync || (!Application.isPlaying && !ForceStripAsync);

        Texture2D CachedThumb(int id)
        {
            return thumbStore != null ? thumbStore.TryGet(id) : null;
        }

        /// <summary>解码一张缩略图（命中共享仓库直接返回；缺失记入仓库的 missing，不再重试）。</summary>
        Texture2D LoadThumbNow(int id)
        {
            if (thumbStore == null) return null;
            string rel = stripPortrait.TryGetValue(id, out var p) ? p : null;
            return thumbStore.Load(id, rel, galleryRoot, OwnerKey);
        }

        void QueueThumb(CharEntry c)
        {
            if (c == null || thumbStore == null) return;
            if (thumbStore.Has(c.id)) { thumbStore.TryGet(c.id); return; }   // 命中顺手 touch LRU
            if (thumbStore.IsMissing(c.id) || thumbQueued.Contains(c.id)) return;
            thumbQueued.Add(c.id);
            thumbQueue.Enqueue(c.id);
            stripQueueIdle = false;
        }

        /// <summary>
        /// 保证「首可见卡 − 一行起 25 张」能出图，并在滚过 15 张后向下补一批；
        /// 保留集 = 窗口 25 + 前向 15（正好等于驻留上限 40），窗口内的贴图永不释放。
        /// </summary>
        void EnsureGridWindow(int first, bool resetAnchor = false)
        {
            if (stripVis == null || stripVis.Count == 0) return;
            int total = stripVis.Count;
            first = Mathf.Clamp(first, 0, total - 1);
            // 快速甩动：跨度超过一批预取时丢掉旧队列（否则可见卡要等旧任务解码完才轮到）
            if (stripLastFirst >= 0 && Mathf.Abs(first - stripLastFirst) > StripPrefetchStep)
            {
                thumbQueue.Clear();
                thumbQueued.Clear();
            }
            stripLastFirst = first;

            var keep = new HashSet<int>();
            int start = Mathf.Max(0, first - Columns);        // 上方垫一行（竖向回滚预取）
            int end = Mathf.Min(total - 1, start + StripWarmCount - 1);
            for (int i = start; i <= end; i++) { QueueThumb(stripVis[i]); keep.Add(stripVis[i].id); }

            // 预取段：始终并入保留集（否则刚预取的 15 张被 LRU 淘汰、滚到那里又要重解一遍）；
            // 真正入队只在「滚过 15 张」那一刻。
            int aheadEnd = Mathf.Min(total - 1, end + StripPrefetchStep);
            for (int i = end + 1; i <= aheadEnd; i++) keep.Add(stripVis[i].id);

            if (resetAnchor || stripScrollAnchor < 0) stripScrollAnchor = first;
            else if (Mathf.Abs(first - stripScrollAnchor) >= StripPrefetchStep)
            {
                stripScrollAnchor = first;
                for (int i = end + 1; i <= aheadEnd; i++) QueueThumb(stripVis[i]);
            }

            TrimThumbCache(keep);
        }

        /// <summary>驻留上限：把本页保留集登记给共享仓库，再统一淘汰超出部分
        ///（仓库按「各持有者 keep 并集」判断，跨界面复用的图不会被另一界面挤掉）。</summary>
        void TrimThumbCache(HashSet<int> keep)
        {
            if (thumbStore == null) return;
            thumbStore.SetKeepAll(OwnerKey, SyncStripLoad);   // 同步直通是冒烟/截图路径，全量保留
            thumbStore.SetKeep(OwnerKey, keep);
            TrimThumbOnly();
        }

        /// <summary>只淘汰不重设保留集（泵循环里用：keep 已在窗口移动时登记过）。</summary>
        void TrimThumbOnly()
        {
            if (thumbStore == null) return;
            var evicted = thumbStore.Trim(OwnerKey, StripResidentCap);
            for (int i = 0; i < evicted.Count; i++)
                ResetCardPic(evicted[i]);
        }

        /// <summary>贴图已被仓库淘汰：RawImage 不能持有失效引用，退回占位色
        ///（回滚滚动时会重新入队）。</summary>
        void ResetCardPic(int id)
        {
            if (stripPics.TryGetValue(id, out var raw) && raw != null)
            {
                raw.texture = null;
                raw.color = StripPlaceholder;
            }
        }

        /// <summary>本页在共享仓库里的持有者键（与 CgGallery 区分开）。</summary>
        const string OwnerKey = "chargrid";

        /// <summary>按毫秒预算解码队列里的若干张；返回本帧解码张数（0 = 队列空）。
        /// 每解一张查一次驻留上限（CgGallery.PumpStripLoad 同口径）。</summary>
        int PumpStripLoad(float budgetMs)
        {
            if (thumbQueue.Count == 0) { stripQueueIdle = true; return 0; }
            stripClock.Restart();
            int n = 0;
            while (thumbQueue.Count > 0)
            {
                int id = thumbQueue.Dequeue();
                thumbQueued.Remove(id);
                var tex = LoadThumbNow(id);
                if (stripPics.TryGetValue(id, out var raw) && raw != null)
                {
                    if (tex != null) { raw.texture = tex; raw.color = Color.white; }
                    else raw.color = StripPlaceholder;
                }
                n++;
                // 每解一张就查一次上限（规则见 CgThumbStore.Trim：本持有者 40 / 全局 80）
                TrimThumbOnly();
                if (stripClock.ElapsedMilliseconds >= budgetMs) break;
            }
            if (thumbQueue.Count == 0) stripQueueIdle = true;
            return n;
        }

        /// <summary>首可见卡序号（竖向：按 ScrollRect 归一化位置换算，1 = 顶）。不依赖
        /// 每帧布局尺寸，viewport 尺寸拿不到时按 1600−TabBarBandH 兜底（编辑态安全）。</summary>
        int FirstVisibleCardIndex()
        {
            if (stripVis == null || stripVis.Count == 0) return 0;
            int total = stripVis.Count;
            int rows = Mathf.CeilToInt(total / (float)Columns);
            float viewH = viewportRt != null && viewportRt.rect.height > 1f
                ? viewportRt.rect.height : (ViewH - TabBarBandH);
            int visibleRows = Mathf.Max(1, Mathf.CeilToInt(viewH / (CellH + GapY)));
            int maxFirstRow = Mathf.Max(0, rows - visibleRows);
            float norm = scroll != null ? Mathf.Clamp01(scroll.verticalNormalizedPosition) : 1f;
            int firstRow = Mathf.Clamp(Mathf.RoundToInt((1f - norm) * maxFirstRow), 0, maxFirstRow);
            return Mathf.Clamp(firstRow * Columns, 0, Mathf.Max(0, total - 1));
        }

        // ================================================================ 数据筛选
        // 与 CgGallery.FilteredChars/CgMatch 逐字段同构（2026-11-22 补齐 cgs 搜索）：
        // 角色字段 name/jp/short/三组 label，或 cgs[] 的 title/script/cast 任一命中。
        // 注意：不含 tag（图鉴口径也不含，保证两处过滤结果恒一致）。

        static string Norm(string s) => (s ?? "").ToLowerInvariant()
            .Replace(" ", "").Replace("\u3000", "").Replace("\t", "");

        List<CharEntry> FilteredChars()
        {
            string q = Norm(query);
            var list = new List<CharEntry>();
            foreach (var c in chars)
            {
                if (activeCategory != CategoryAll && c.category != activeCategory) continue;
                if (activeElement != 0 && c.element != activeElement) continue;
                if (rarityOn && c.rarity != activeRarity) continue;
                if (activeKind != 0 && c.kind != activeKind) continue;
                if (q.Length == 0) { list.Add(c); continue; }
                if (Norm(c.name).Contains(q) || Norm(c.shortName).Contains(q)
                    || Norm(c.jp).Contains(q) || Norm(c.rarityLabel).Contains(q)
                    || Norm(c.elementLabel).Contains(q) || Norm(c.kindLabel).Contains(q))
                {
                    list.Add(c);
                    continue;
                }
                foreach (var cg in c.cgs)
                    if (CgMatch(cg, q)) { list.Add(c); break; }
            }
            return list;
        }

        // ---- 结构性空轴（2026-11-26，分类页新增的"无法命中"处理）
        // 敌人/NPC/换装与未归类条目大量 prop=0 / kind=0 / rare=0：
        //   · 若把属性=火 + 职业=攻击 + 分类=未归类 一起选上，结果必然为空 —— 这不是 bug，
        //     而是该分类里没有任何条目带这两个属性；
        //   · 旧弹窗把 N 档灰禁、且没有"无属性/无职业"图标，这批条目**永远筛不到**。
        // 处理口径（三层）：
        //   ① 稀有度 N 在分类页可选（不再 disabled）；属性/职业的 0 值项可显式选中「无」；
        //   ② 每次筛选变化后做一次"轴可行性"检查：某轴在当前其他轴约束下**只剩 0 个候选**
        //      时，自动清掉该轴并在控制台说明（避免用户看到"莫名空网格"）；
        //   ③ 仍为空（多轴互斥造成）→ 空态提示写明当前分类/筛选组合，并给出"清除筛选"入口。
        /// <summary>某轴在当前分类 + 其他轴约束下还剩多少候选（用于判定"结构性空轴"）。</summary>
        int CountWith(string axis, int ignoreValue)
        {
            int n = 0;
            foreach (var c in chars)
            {
                if (activeCategory != CategoryAll && c.category != activeCategory) continue;
                if (axis != "element" && activeElement != 0 && c.element != activeElement) continue;
                if (axis != "rarity" && rarityOn && c.rarity != activeRarity) continue;
                if (axis != "kind" && activeKind != 0 && c.kind != activeKind) continue;
                n++;
            }
            _ = ignoreValue;
            return n;
        }

        /// <summary>清掉会把结果压成 0 的轴（只清最早让结果为 0 的那一个，逐个复核）。</summary>
        void PruneEmptyAxes()
        {
            for (int guard = 0; guard < 3; guard++)
            {
                if (CountWith("none", 0) > 0) return;
                // 依次尝试放开某一个轴
                if (activeKind != 0 && CountWith("kind", 0) > 0) { activeKind = 0; continue; }
                if (activeElement != 0 && CountWith("element", 0) > 0) { activeElement = 0; continue; }
                if (rarityOn && CountWith("rarity", 0) > 0) { rarityOn = false; activeRarity = 0; continue; }
                // 单轴都救不回来（分类本身为空）
                if (activeKind != 0) { activeKind = 0; continue; }
                if (activeElement != 0) { activeElement = 0; continue; }
                if (rarityOn) { rarityOn = false; activeRarity = 0; continue; }
                return;
            }
        }

        static bool CgMatch(CgEntry cg, string q)
        {
            if (q.Length == 0) return true;
            if (Norm(cg.title).Contains(q) || Norm(cg.script).Contains(q)) return true;
            foreach (var x in cg.cast) if (Norm(x).Contains(q)) return true;
            return false;
        }

        // 稀有度字样：本页已移除（prefab 真值无 RareWord，2026-11-25）。

        // 按目标高算 RawImage 尺寸（保持纹理纵横比；RawImage 无 preserveAspect）
        static Vector2 FitSize(Texture2D tex, float height)
        {
            if (tex == null || tex.height <= 0) return new Vector2(height, height);
            return new Vector2(height * tex.width / tex.height, height);
        }

        public void ApplyFilter(int element, int rarity, int kind, string q)
        {
            ApplyFilter(element, rarity, kind, q, null);
        }

        /// <summary>含分类的完整筛选入口（冒烟/外部直调）。category 传 null = 不改分类；
        /// 传 CategoryAll = 回到全部（复位用）。</summary>
        public void ApplyFilter(int element, int rarity, int kind, string q, string category)
        {
            activeElement = element; activeRarity = rarity; activeKind = kind;
            // 0 在这里沿用旧语义 = 不筛稀有度（N 档请用 ApplyRarityFilter(0, true) 直调）
            rarityOn = rarity > 0;
            if (!string.IsNullOrEmpty(category)) { activeCategory = category; SyncCategoryTabs(); }
            query = q ?? "";
            dirty = false;
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = query;
            suppressSearchEvent = false;
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh();
        }

        /// <summary>稀有度轴直调（含 N=0 这一档）：ApplyFilter 的 rarity 参数 0 表示"不筛"，
        /// 与 N 的值同为 0，故 N 只能从这里显式指定。on=false = 清空该轴。</summary>
        public void ApplyRarityFilter(int rarity, bool on)
        {
            rarityOn = on;
            activeRarity = on ? rarity : 0;
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh();
        }

        /// <summary>复位到全量视图（分类=全部 + 三轴清空 + 搜索清空）。与弹窗「恢复默认」同义，
        /// 供 viewer 回网格页/冒烟用。</summary>
        public void ResetAllFilters()
        {
            activeElement = activeRarity = activeKind = 0;
            rarityOn = false;
            activeCategory = CategoryAll;
            query = "";
            dirty = false;
            SyncCategoryTabs();
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = "";
            suppressSearchEvent = false;
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh();
        }

        // ================================================================ 筛选与搜索弹窗
        // 自 CgGallery.BuildPopup/SectionBar/BuildIconSection/UpdateDlgStates 自包含复制
        // （不改图鉴本体）；几何/素材/交互口径一致：实时生效、恢复默认清空、确定仅关闭。

        // 游戏真值 tint：TitleBack/ScrollView = 紫 rgba(0.302,0.278,0.522,0.118)
        static readonly Color DlgWash = new Color(0.302f, 0.278f, 0.522f, 0.118f);
        static readonly Color DlgTitleColor = new Color32(0x4B, 0x44, 0x6F, 0xFF);
        static readonly Color DlgLabelColor = new Color32(0x53, 0x4B, 0x5E, 0xFF);
        static readonly Color DlgTextColor = new Color32(0x3A, 0x34, 0x48, 0xFF);
        static readonly Color DlgPlaceholderColor = new Color32(0x9A, 0x93, 0xA8, 0xFF);

        void BuildPopup()
        {
            popupRoot = new GameObject("FilterPopup", typeof(RectTransform));
            popupRoot.transform.SetParent(canvasParent, false);   // 挂画布、盖过 GridRoot
            Stretch((RectTransform)popupRoot.transform);

            // 背板：点空白关弹窗
            var backdrop = Panel("Backdrop", popupRoot.transform, new Color(0, 0, 0, 0.55f));
            Stretch((RectTransform)backdrop.transform);
            var backdropBtn = backdrop.AddComponent<Button>();
            backdropBtn.targetGraphic = backdrop.GetComponent<Image>();
            backdropBtn.onClick.AddListener(CloseFilterPopup);

            // 面板：UIbak_039（dlg_soft）9-slice 白面板（CgGallery 同款：不用 UIbak_045——
            // 中央装饰图案 9-slice 会横拉成"屋顶"）
            var panel = Panel("Panel", popupRoot.transform, Color.white);
            popupPanelRt = (RectTransform)panel.transform;
            var popupPanel = popupPanelRt;
            popupPanel.anchorMin = new Vector2(0.5f, 0.5f); popupPanel.anchorMax = new Vector2(0.5f, 0.5f);
            popupPanel.pivot = new Vector2(0.5f, 0.5f);
            popupPanel.sizeDelta = new Vector2(660, 1000);   // 2026-11-26：新增「分类」节 → 加高 120
            popupPanel.anchoredPosition = new Vector2(0, 10);
            var pimg = panel.GetComponent<Image>();
            var psp = LoadedSprite("dlg_soft");
            if (psp != null) { pimg.sprite = psp; pimg.type = Image.Type.Sliced; pimg.pixelsPerUnitMultiplier = SliceMul; }
            pimg.color = new Color(0.955f, 0.952f, 0.962f, 1f);

            // 标题
            var ttl = NewText("Title", popupPanel, LoadHeavyFont(), 40, DlgTitleColor, TextAnchor.MiddleCenter);
            var trt2 = (RectTransform)ttl.transform;
            trt2.anchorMin = new Vector2(0, 1); trt2.anchorMax = new Vector2(1, 1);
            trt2.pivot = new Vector2(0.5f, 1); trt2.sizeDelta = new Vector2(-48, 52);
            trt2.anchoredPosition = new Vector2(0, -18);
            ttl.text = "筛选与搜索";

            // 搜索（弹窗顶部；UIbak_039 软面板 × 游戏 ScrollView 紫 wash）
            var searchBg = Panel("Search", popupPanel, Color.white);
            var popupSearchRect = (RectTransform)searchBg.transform;
            popupSearchRect.anchorMin = new Vector2(0, 1); popupSearchRect.anchorMax = new Vector2(1, 1);
            popupSearchRect.pivot = new Vector2(0.5f, 1);
            popupSearchRect.sizeDelta = new Vector2(-48, 88);
            popupSearchRect.anchoredPosition = new Vector2(0, -84);
            var simg = searchBg.GetComponent<Image>();
            var ssp = LoadedSprite("dlg_soft");
            if (ssp != null) { simg.sprite = ssp; simg.type = Image.Type.Sliced; simg.pixelsPerUnitMultiplier = SliceMul; }
            simg.color = DlgWash;
            popupSearch = searchBg.AddComponent<InputField>();
            popupSearch.targetGraphic = simg;
            var stext = NewText("Text", popupSearchRect, LoadHeavyFont(), 28, DlgTextColor, TextAnchor.MiddleLeft);
            var strt2 = (RectTransform)stext.transform;
            strt2.anchorMin = Vector2.zero; strt2.anchorMax = Vector2.one;
            strt2.offsetMin = new Vector2(24, 6); strt2.offsetMax = new Vector2(-16, -6);
            stext.supportRichText = false;
            var ph = NewText("Placeholder", popupSearchRect, LoadHeavyFont(), 26, DlgPlaceholderColor, TextAnchor.MiddleLeft);
            var phrt2 = (RectTransform)ph.transform;
            phrt2.anchorMin = Vector2.zero; phrt2.anchorMax = Vector2.one;
            phrt2.offsetMin = new Vector2(24, 6); phrt2.offsetMax = new Vector2(-16, -6);
            ph.text = "搜索角色 / 称号 / 属性";
            popupSearch.textComponent = stext;
            popupSearch.placeholder = ph;
            popupSearch.lineType = InputField.LineType.SingleLine;
            popupSearch.onValueChanged.AddListener((v) =>
            {
                if (suppressSearchEvent) return;
                query = v ?? "";
                UpdateFilterBtnLabel();
                // edit-mode 没有 Update 去 TickScope/去抖：同步生效（图鉴冒烟同款直通口径）
                if (!Application.isPlaying) { dirty = false; Refresh(); }
                else { dirty = true; rebuildAt = Time.unscaledTime + 0.18f; }
            });

            // ---- 分类节（2026-11-26）：全部/单人/敌人换装/双人/未归类，与标签栏双向同步
            // 位置在搜索框之下、职业节之上；每个按钮直接显示该分类条数（0 = 必然空网格，
            // 用户一眼能看出来，不用点进去才发现）。
            BuildCategorySection(-164);

            // ---- 三节：职业 / 属性 / 稀有度（游戏弹窗节序 = Class → Type → Rare）
            BuildIconSection("Kind", "职业", -316, dlgKind, 96f,
                i => $"gallery/ui/kind_{i + 1}.png", i => i + 1, v =>
                {
                    activeKind = activeKind == v ? 0 : v;
                    AfterPopupToggle();
                });
            BuildIconSection("Prop", "属性", -502, dlgProp, 88f,
                i => $"gallery/ui/prop_{i + 1}.png", i => i + 1, v =>
                {
                    activeElement = activeElement == v ? 0 : v;
                    AfterPopupToggle();
                });

            // 稀有度：字样按钮（SSR/SR/R/N 全可选 —— 2026-11-26 分类页放开 N：
            // 敌人/NPC/未归类段大量 rare=0 条目，灰禁 N 会让这批条目永远筛不到）
            var rareBar = SectionBar("Rare", "稀有度", -688);
            var rareRow = new GameObject("RareRow", typeof(RectTransform));
            rareRow.transform.SetParent(popupPanel, false);
            var rrrt = (RectTransform)rareRow.transform;
            rrrt.anchorMin = new Vector2(0, 1); rrrt.anchorMax = new Vector2(1, 1);
            rrrt.pivot = new Vector2(0.5f, 1);
            rrrt.sizeDelta = new Vector2(-48, 72);
            rrrt.anchoredPosition = new Vector2(0, -760);
            var rareDefs = new[] {
                ("rare_ssr", 3, false), ("rare_sr", 2, false), ("rare_r", 1, false), ("rare_n", 0, false)
            };
            for (int i = 0; i < rareDefs.Length; i++)
            {
                var (texKey, value, disabled) = rareDefs[i];
                float cx = -306f + 612f * ((i + 0.5f) / rareDefs.Length);
                var btn = Panel("Rare_" + value, rrrt, Color.white);
                var brt = (RectTransform)btn.transform;
                brt.anchorMin = new Vector2(0.5f, 0.5f); brt.anchorMax = new Vector2(0.5f, 0.5f);
                brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(138, 64);
                brt.anchoredPosition = new Vector2(cx, 0);
                var bimg2 = btn.GetComponent<Image>();
                var bsp2 = LoadedSprite("dlg_rarebg");
                if (bsp2 != null) { bimg2.sprite = bsp2; bimg2.type = Image.Type.Sliced; bimg2.pixelsPerUnitMultiplier = SliceMul; }
                bimg2.color = new Color(1, 1, 1, 0.5f);
                var wgo = new GameObject("Word", typeof(RectTransform), typeof(RawImage));
                wgo.transform.SetParent(brt, false);
                var wrt = (RectTransform)wgo.transform;
                wrt.anchorMin = new Vector2(0.5f, 0.5f); wrt.anchorMax = new Vector2(0.5f, 0.5f);
                wrt.pivot = new Vector2(0.5f, 0.5f);
                var wtex = LoadTex("gallery/ui/" + texKey + ".png");
                if (wtex != null) wrt.sizeDelta = FitSize(wtex, 40f);
                var wraw = wgo.GetComponent<RawImage>();
                if (wtex != null) wraw.texture = wtex;
                wraw.raycastTarget = false;
                var t2 = new DlgToggle { value = value, rt = brt, icon = wraw, bg = bimg2, disabled = disabled };
                if (!disabled)
                {
                    var b2 = btn.AddComponent<Button>();
                    b2.targetGraphic = bimg2;
                    var vv = value;
                    b2.onClick.AddListener(() =>
                    {
                        // N=0 与"不筛"共用 0 → 必须看 rarityOn（2026-11-29 修"默认选中 N"）
                        if (rarityOn && activeRarity == vv) { rarityOn = false; activeRarity = 0; }
                        else { rarityOn = true; activeRarity = vv; }
                        AfterPopupToggle();
                    });
                }
                dlgRare.Add(t2);
            }
            _ = rareBar;

            // 底部：恢复默认 / 确定（游戏 UIbtn_005 / UIbtn_006）
            var cancel = Panel("BtnReset", popupPanel, Color.white);
            var crt2 = (RectTransform)cancel.transform;
            crt2.anchorMin = new Vector2(0.5f, 0); crt2.anchorMax = new Vector2(0.5f, 0);
            crt2.pivot = new Vector2(0.5f, 0.5f);
            crt2.sizeDelta = new Vector2(300, 86);
            crt2.anchoredPosition = new Vector2(-166, 52);
            var cimg = cancel.GetComponent<Image>();
            var csp = LoadedSprite("dlg_btn_cancel");
            if (csp != null) { cimg.sprite = csp; cimg.type = Image.Type.Sliced; cimg.pixelsPerUnitMultiplier = SliceMul; }
            var cbtn = cancel.AddComponent<Button>();
            cbtn.targetGraphic = cimg;
            cbtn.onClick.AddListener(ResetFilters);
            var ctxt = NewText("Text", crt2, LoadHeavyFont(), 32, new Color32(0x2F, 0x2D, 0x2C, 0xFF), TextAnchor.MiddleCenter);
            Stretch((RectTransform)ctxt.transform);
            ctxt.text = "恢复默认";

            var ok = Panel("BtnOk", popupPanel, Color.white);
            var ort = (RectTransform)ok.transform;
            ort.anchorMin = new Vector2(0.5f, 0); ort.anchorMax = new Vector2(0.5f, 0);
            ort.pivot = new Vector2(0.5f, 0.5f);
            ort.sizeDelta = new Vector2(300, 86);
            ort.anchoredPosition = new Vector2(166, 52);
            var oimg = ok.GetComponent<Image>();
            var osp = LoadedSprite("dlg_btn_ok");
            if (osp != null) { oimg.sprite = osp; oimg.type = Image.Type.Sliced; oimg.pixelsPerUnitMultiplier = SliceMul; }
            var obtn = ok.AddComponent<Button>();
            obtn.targetGraphic = oimg;
            obtn.onClick.AddListener(CloseFilterPopup);
            var otxt = NewText("Text", ort, LoadHeavyFont(), 32, Color.white, TextAnchor.MiddleCenter);
            Stretch((RectTransform)otxt.transform);
            otxt.text = "确定";

            // 关闭 X（UIbtn_029 菱形，面板下方居中，同游戏）
            var close = Panel("BtnClose", popupPanel, Color.white);
            var xrt = (RectTransform)close.transform;
            xrt.anchorMin = new Vector2(0.5f, 0); xrt.anchorMax = new Vector2(0.5f, 0);
            xrt.pivot = new Vector2(0.5f, 1);
            xrt.sizeDelta = new Vector2(104, 104);
            xrt.anchoredPosition = new Vector2(0, -18);
            var ximg = close.GetComponent<Image>();
            var xsp = LoadedSprite("dlg_btn_close");
            if (xsp != null) ximg.sprite = xsp;
            var xbtn = close.AddComponent<Button>();
            xbtn.targetGraphic = ximg;
            xbtn.onClick.AddListener(CloseFilterPopup);

            popupRoot.SetActive(false);
            UpdateDlgStates();
        }

        // 节标题横条（UIbak_032 × 游戏 wash tint + 深紫宋体标签）
        RectTransform SectionBar(string name, string label, float yTop)
        {
            var bar = Panel("Bar_" + name, popupPanelRt, Color.white);
            var brt = (RectTransform)bar.transform;
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(1, 1);
            brt.pivot = new Vector2(0.5f, 1);
            brt.sizeDelta = new Vector2(-48, 54);
            brt.anchoredPosition = new Vector2(0, yTop);
            var bimg = bar.GetComponent<Image>();
            var bsp = LoadedSprite("dlg_bar");
            if (bsp != null) { bimg.sprite = bsp; bimg.type = Image.Type.Sliced; bimg.pixelsPerUnitMultiplier = SliceMul; }
            bimg.color = DlgWash;
            var lab = NewText("Label", brt, LoadHeavyFont(), 30, DlgLabelColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)lab.transform);
            lab.text = label;
            return brt;
        }

        // 分类节（2026-11-26）：横条 + 5 个字数按钮（全部/单人/敌人换装/双人/未归类），
        // 每个按钮带该分类条数；与顶部标签栏共用 activeCategory → 双向同步。
        readonly Dictionary<string, (RectTransform rt, Image bg, Text label)> dlgCategory =
            new Dictionary<string, (RectTransform, Image, Text)>();

        void BuildCategorySection(float yTop)
        {
            SectionBar("Category", "分类", yTop);
            var row = new GameObject("Row_Category", typeof(RectTransform));
            row.transform.SetParent(popupPanelRt, false);
            var rrt = (RectTransform)row.transform;
            rrt.anchorMin = new Vector2(0, 1); rrt.anchorMax = new Vector2(1, 1);
            rrt.pivot = new Vector2(0.5f, 1);
            rrt.sizeDelta = new Vector2(-48, 72);
            rrt.anchoredPosition = new Vector2(0, yTop - 70);

            for (int i = 0; i < CategoryOrder.Length; i++)
            {
                string cat = CategoryOrder[i];
                int n = categoryCounts.TryGetValue(cat, out var c) ? c : 0;
                float cx = -306f + 612f * ((i + 0.5f) / CategoryOrder.Length);
                var btn = Panel("Cat_" + cat, rrt, Color.white);
                var brt = (RectTransform)btn.transform;
                brt.anchorMin = new Vector2(0.5f, 0.5f); brt.anchorMax = new Vector2(0.5f, 0.5f);
                brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(116, 64);
                brt.anchoredPosition = new Vector2(cx, 0);
                var bimg = btn.GetComponent<Image>();
                var bsp = LoadedSprite("dlg_rarebg");
                if (bsp != null) { bimg.sprite = bsp; bimg.type = Image.Type.Sliced; bimg.pixelsPerUnitMultiplier = SliceMul; }
                bimg.color = new Color(1, 1, 1, 0.5f);
                var lab = NewText("Label", brt, LoadHeavyFont(), 24, DlgTextColor, TextAnchor.MiddleCenter);
                Stretch((RectTransform)lab.transform);
                lab.text = n > 0 ? $"{CategoryLabel[i]}\n{n}" : CategoryLabel[i];
                var b = btn.AddComponent<Button>();
                b.targetGraphic = bimg;
                string picked = cat;
                b.onClick.AddListener(() => SelectCategory(picked));
                dlgCategory[cat] = (brt, bimg, lab);
            }
        }

        // 图标节（职业/属性）：横条 + 5 枚菱形图标按钮等距排布
        void BuildIconSection(string name, string label, float yTop, List<DlgToggle> sink,
            float iconSize, Func<int, string> texPath, Func<int, int> valueOf, Action<int> onPick)
        {
            SectionBar(name, label, yTop);
            var row = new GameObject("Row_" + name, typeof(RectTransform));
            row.transform.SetParent(popupPanelRt, false);
            var rrt = (RectTransform)row.transform;
            rrt.anchorMin = new Vector2(0, 1); rrt.anchorMax = new Vector2(1, 1);
            rrt.pivot = new Vector2(0.5f, 1);
            rrt.sizeDelta = new Vector2(-48, iconSize + 8);
            rrt.anchoredPosition = new Vector2(0, yTop - 62);
            for (int i = 0; i < 5; i++)
            {
                float cx = -306f + 612f * ((i + 0.5f) / 5f);
                var go = new GameObject(name + "_" + (i + 1), typeof(RectTransform), typeof(RawImage), typeof(Button));
                go.transform.SetParent(rrt, false);
                var irt = (RectTransform)go.transform;
                irt.anchorMin = new Vector2(0.5f, 0.5f); irt.anchorMax = new Vector2(0.5f, 0.5f);
                irt.pivot = new Vector2(0.5f, 0.5f);
                irt.sizeDelta = new Vector2(iconSize, iconSize);
                irt.anchoredPosition = new Vector2(cx, 0);
                var raw = go.GetComponent<RawImage>();
                var tex = LoadTex(texPath(i));
                if (tex != null) raw.texture = tex;
                raw.raycastTarget = true;
                var v = valueOf(i);
                go.GetComponent<Button>().onClick.AddListener(() => onPick(v));
                sink.Add(new DlgToggle { value = v, rt = irt, icon = raw });
            }
        }

        void AfterPopupToggle()
        {
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh();
        }

        void ResetFilters()
        {
            activeElement = activeRarity = activeKind = 0;
            rarityOn = false;
            activeCategory = CategoryAll;        // 分类一并回「全部」——否则"恢复默认"仍被分类卡住
            SyncCategoryTabs();
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = "";
            suppressSearchEvent = false;
            query = "";
            dirty = false;
            AfterPopupToggle();
        }

        public void OpenFilterPopup()
        {
            if (popupRoot == null || !Visible) return;
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = query;
            suppressSearchEvent = false;
            UpdateDlgStates();
            popupRoot.SetActive(true);
            UpdateFilterBtnLabel();
        }

        public void CloseFilterPopup()
        {
            if (popupRoot == null) return;
            popupRoot.SetActive(false);
            UpdateFilterBtnLabel();
        }

        // 选中态：图标 全色+放大 vs 灰暗缩小；稀有度/分类按钮再加底板深浅
        //（2026-11-26：N 档不再 disabled —— 分类页里 rare=0 的条目占多数）
        void UpdateDlgStates()
        {
            UpdateGroup(dlgKind, activeKind);
            UpdateGroup(dlgProp, activeElement);
            foreach (var t in dlgRare)
            {
                // 默认态（rarityOn=false）任何一档都不亮 —— N 的值是 0，不能拿 0 当"没选"比对
                bool sel = rarityOn && !t.disabled && t.value == activeRarity;
                if (t.icon != null)
                    t.icon.color = sel ? Color.white : new Color(0.72f, 0.70f, 0.76f, 0.85f);
                if (t.bg != null)
                    t.bg.color = sel ? new Color(1f, 0.92f, 0.62f, 0.95f) : new Color(1, 1, 1, 0.5f);
                if (t.rt != null)
                    t.rt.localScale = sel ? new Vector3(1.08f, 1.08f, 1f) : Vector3.one;
            }
            // 分类按钮：选中 = 金色底 + 深字，未选 = 白底半透明
            foreach (var kv in dlgCategory)
            {
                bool sel = kv.Key == activeCategory;
                if (kv.Value.bg != null)
                    kv.Value.bg.color = sel ? new Color(1f, 0.92f, 0.62f, 0.95f) : new Color(1, 1, 1, 0.5f);
                if (kv.Value.rt != null)
                    kv.Value.rt.localScale = sel ? new Vector3(1.06f, 1.06f, 1f) : Vector3.one;
            }
        }

        void UpdateGroup(List<DlgToggle> group, int active)
        {
            foreach (var t in group)
            {
                bool sel = t.value == active;
                if (t.icon != null)
                    t.icon.color = sel ? Color.white : new Color(0.55f, 0.55f, 0.58f, 0.8f);
                if (t.rt != null)
                    t.rt.localScale = sel ? new Vector3(1.12f, 1.12f, 1f) : Vector3.one;
            }
        }

        // 入口按钮显示当前生效的筛选数（搜索有词 + 三组各计 1）
        void UpdateFilterBtnLabel()
        {
            if (filterBtnLabel == null) return;
            int n = 0;
            if (activeElement != 0) n++;
            if (rarityOn) n++;
            if (activeKind != 0) n++;
            if (activeCategory != CategoryAll) n++;
            if (!string.IsNullOrEmpty(query)) n++;
            filterBtnLabel.text = n > 0 ? $"筛选与搜索（{n}）" : "筛选与搜索";
        }

        // ================================================================ 每帧

        void Update()
        {
            if (!Visible) return;
            // 搜索去抖（运行时；edit-mode 在 onValueChanged 里同步生效）
            if (dirty && Time.unscaledTime >= rebuildAt)
            {
                dirty = false;
                Refresh();
            }
            // P1：滚动窗口 + 按帧预算补缩略图（每帧 4ms，滚动不卡顿）
            if (stripVis != null && stripVis.Count > 0)
            {
                int first = FirstVisibleCardIndex();
                if (first != stripLastFirst) EnsureGridWindow(first);
            }
            if (!stripQueueIdle) PumpStripLoad(StripFrameBudgetMs);
        }

        // ================================================================ 测试/诊断接口

        public float GridNormalizedPos => scroll != null ? scroll.verticalNormalizedPosition : -1f;

        // ---- 版式/命中面只读钩子（2026-11-29，冒烟用）
        /// <summary>网格视口上沿距屏幕顶（画布单位）。旧版因重复扣 HeaderH 是 319.6，
        /// 现为 TabBarBandH（183）。断言"顶部无谓空白"直接钉这个数。</summary>
        public float GridViewportTop
        {
            get
            {
                var sv = scroll != null ? scroll.transform as RectTransform : null;
                return sv != null ? -sv.offsetMax.y : -1f;
            }
        }

        /// <summary>视口是否有可接受射线的全屏 Graphic（拖拽命中面真值：
        /// 缺它时列距/行距/padding 的空档滑动会被 GridRoot 底图吃掉，见 BuildUi 注释）。</summary>
        public bool ScrollHitSurface
        {
            get
            {
                var g = viewportRt != null ? viewportRt.GetComponent<UnityEngine.UI.Graphic>() : null;
                return g != null && g.raycastTarget;
            }
        }

        /// <summary>滚动惯性/回弹参数（冒烟断言手感口径）。</summary>
        public float ScrollDecelerationRate => scroll != null ? scroll.decelerationRate : -1f;

        /// <summary>冒烟专用：清空缩略图缓存（含"缺失"标记、队列与卡上引用），
        /// 用于断言分批路径真的在解码。
        /// 注意：贴图在共享仓库里，这里**只清本页角色 id 范围的贴图**——整仓清空会把
        /// CG 图鉴已经解码的图一并销毁（另一个持有者的状态不该被本页测试影响）。</summary>
        public void ClearThumbCacheForTest()
        {
            foreach (var id in stripPortrait.Keys.ToList())
                thumbStore?.Drop(id);
            thumbQueued.Clear();
            thumbQueue.Clear();
            stripQueueIdle = true;
            stripLastFirst = -1;
            stripScrollAnchor = -1;
            foreach (var kv in stripPics)
            {
                if (kv.Value == null) continue;
                kv.Value.texture = null;
                kv.Value.color = StripPlaceholder;
            }
        }

        /// <summary>冒烟专用：把队列泵到空（或解到 max 张为止），返回解码张数。</summary>
        public int PumpStripForTest(int max = 1000)
        {
            int n = 0;
            while (thumbQueue.Count > 0 && n < max) n += PumpStripLoad(0f);   // 预算 0 = 每次只解 1 张
            return n;
        }

        /// <summary>冒烟专用：模拟把网格滚到第 firstCardIndex 张卡为首可见（edit-mode 一步
        /// 到位，镜像 Update 的滚动处理），返回实际生效的首可见卡序号。</summary>
        public int ScrollGridForTest(int firstCardIndex)
        {
            if (scroll == null || stripVis == null || stripVis.Count == 0) return -1;
            int total = stripVis.Count;
            int rows = Mathf.CeilToInt(total / (float)Columns);
            float viewH = viewportRt != null && viewportRt.rect.height > 1f ? viewportRt.rect.height : (ViewH - TabBarBandH);
            int visibleRows = Mathf.Max(1, Mathf.CeilToInt(viewH / (CellH + GapY)));
            int maxFirstRow = Mathf.Max(0, rows - visibleRows);
            int firstRow = Mathf.Clamp(firstCardIndex / Columns, 0, maxFirstRow);
            scroll.verticalNormalizedPosition = maxFirstRow > 0
                ? Mathf.Clamp01(1f - (float)firstRow / maxFirstRow) : 1f;
            int first = FirstVisibleCardIndex();
            if (first != stripLastFirst) EnsureGridWindow(first);
            return first;
        }

        public int FirstVisibleCardIndexForTest() => FirstVisibleCardIndex();

        /// <summary>编辑态布局直通（viewer.CapturePng / 冒烟断言前手动重建网格布局）。</summary>
        public void RebuildLayoutForEdit()
        {
            if (contentRt != null && contentRt.childCount > 0)
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);
        }

        void OnDestroy()
        {
            foreach (var t in texCache.Values) if (t != null) DestroyTex(t);
            texCache.Clear();
            // 共享仓库里属于本页的保留集注销（贴图本身留给其他持有者/仓库淘汰）
            thumbStore?.Release(OwnerKey);
            thumbQueued.Clear(); thumbQueue.Clear();
            foreach (var s in spriteCache.Values) if (s != null) DestroySprite(s);
            spriteCache.Clear();
        }

        // ================================================================ 资源/控件工具
        // LoadTex / LoadedSprite / LoadHeavyFont = CgGallery 同款（galleryRoot 相对路径）。

        Texture2D LoadTex(string rel)
        {
            if (string.IsNullOrEmpty(rel) || galleryRoot == null) return null;
            if (texCache.TryGetValue(rel, out var cached)) return cached;
            string p = Path.Combine(galleryRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(p)) { texCache[rel] = null; return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p)))
            {
                DestroyTex(tex);
                texCache[rel] = null;
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            texCache[rel] = tex;
            return tex;
        }

        // gallery/ui/<key>.png → 带边距 Sprite（9-slice；ui.json 的 borders）
        Sprite LoadedSprite(string key)
        {
            if (spriteCache.TryGetValue(key, out var s) && s != null) return s;
            var tex = LoadTex("gallery/ui/" + key + ".png");
            if (tex == null) return null;
            dlgBorders.TryGetValue(key, out var border);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            spriteCache[key] = sp;
            return sp;
        }

        // 整图 Sprite（不 9-slice：card_frame / btn_back）
        Sprite LoadSpritePlain(string rel)
        {
            string key = "plain:" + rel;
            if (spriteCache.TryGetValue(key, out var s) && s != null) return s;
            var tex = LoadTex(rel);
            if (tex == null) return null;
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            spriteCache[key] = sp;
            return sp;
        }

        Font LoadHeavyFont()
        {
            if (heavyFont == null) heavyFont = Resources.Load<Font>("Fonts/SourceHanSerifCN-Heavy");
            return heavyFont != null ? heavyFont : font;
        }

        GameObject Panel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = true;
            return go;
        }

        Text NewText(string name, Transform parent, Font f, int size, Color color, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = f;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static void DestroyNow(GameObject go)
        {
            if (Application.isPlaying) Destroy(go); else DestroyImmediate(go);
        }

        static void DestroyTex(Texture2D tex)
        {
            if (tex == null) return;
            if (Application.isPlaying) Destroy(tex); else DestroyImmediate(tex);
        }

        static void DestroySprite(Sprite sp)
        {
            if (sp == null) return;
            if (Application.isPlaying) Destroy(sp); else DestroyImmediate(sp);
        }
    }
}
