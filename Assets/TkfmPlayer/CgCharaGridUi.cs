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
//   Background = Battlebak_001 238×700（卡底板，占位态就是它）；
//   MainTexture（立绘 portrait gallery/chars/<id>.png 256×512）= 220×698 居中，
//   横比拉伸（同游戏做法，RawImage 无 preserveAspect）；
//   Line = card_deco.png（UIbak_046a 248×806 银色尖角框）居中——比底板宽 5、高 53，
//   上下菱形尖角悬出底板之外（此前把银框拉成 cell+8×cell，比例变形、尖角不悬出）；
//   Type1/Type2（属性/职业菱形 UIicon_013..017 / UIicon_008..012）= 100×100
//   @ y=+330/-338（槽位中心系），嵌在银框上下插座里；
//   rare_r/sr/ssr 卡内右下角小字样（FitSize 23 高，CgGallery 卡口径）；
//   card_choice（UIbak_035 九宫格）做选中态白色薄纱（最近返回卡）。
//
// P1 缩略图分批装载（自 CgGallery.cs 移植，竖向网格改「首可见卡」驱动）：
//   212 张 256×512 一次 LoadImage 会卡死十几秒（图鉴 P1 的原始动机），本页沿用同一套
//   thumbTex/thumbLru/thumbQueue/EnsureGridWindow/TrimThumbCache/PumpStripLoad 与常量
//   （Warm 25 / Prefetch 15 / ResidentCap 40 / FrameBudget 4ms），窗口/预取按竖向
//   「首可见卡 − 一行(4)」排布；edit-mode 同步直通（SyncStripLoad）口径与图鉴一致：
//   ForceStripSync || (!isPlaying && !ForceStripAsync)，ForceStripAsync 供冒烟手动泵。
//
// 筛选与搜索弹窗：自 CgGallery.BuildPopup/SectionBar/BuildIconSection/UpdateDlgStates
//   自包含复制（不改图鉴本体）——UIbak_039 面板 + 顶部搜索框（实时生效，运行时
//   0.18s 去抖 / edit-mode 同步生效）+ 职业/属性/稀有度三节 AND 筛选（点选即刷，
//   N 灰显）+ 恢复默认/确定 + UIbtn_029 菱形 X；入口按钮（dlg_btn_cancel 白底 +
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
            public int id;
            public string name, jp, shortName, tag, portrait;
            public int rarity, element, kind;
            public string rarityLabel, elementLabel, kindLabel;
            public List<CgEntry> cgs = new List<CgEntry>();
        }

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
        string query = "";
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

        // ---- P1 缩略图分批装载（CgGallery 同款结构，竖向窗口）
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly Dictionary<string, Vector4> dlgBorders = new Dictionary<string, Vector4>();
        readonly Dictionary<int, Texture2D> thumbTex = new Dictionary<int, Texture2D>();
        readonly List<int> thumbLru = new List<int>();
        readonly HashSet<int> thumbQueued = new HashSet<int>();
        readonly Queue<int> thumbQueue = new Queue<int>();
        readonly HashSet<int> thumbMissing = new HashSet<int>();
        readonly HashSet<int> thumbKeep = new HashSet<int>();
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

        public bool Visible => rootGo != null && rootGo.activeSelf;
        public bool IsFilterPopupOpen => popupRoot != null && popupRoot.activeSelf;
        public int TotalChars => chars.Count;
        public int CardCount => contentRt != null ? contentRt.childCount : 0;
        public int ConstraintCount => grid != null ? grid.constraintCount : 0;
        public int SelectedId => selectedId;

        // P1 只读钩子（冒烟断言用，CgGallerySmoke 同名口径）
        public int ThumbTexCount => thumbTex.Count(t => t.Value != null);
        public int ThumbPending => thumbQueue.Count;
        public int CardsWithTexture => stripPics.Count(kv => kv.Value != null && kv.Value.texture != null);
        public int ActiveElement => activeElement;
        public int ActiveRarity => activeRarity;
        public int ActiveKind => activeKind;
        public string Query => query;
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
            var jo = JObject.Parse(File.ReadAllText(Path.Combine(galleryRoot, "gallery.json")));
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
            Debug.Log($"[TKFM] [chargrid] 角色网格 {chars.Count} 人 · root={galleryRoot}");
            LoadDlgBorders();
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
            if (fsp != null) { fimg.sprite = fsp; fimg.type = Image.Type.Sliced; }
            fimg.color = Color.white;
            var filterBtn2 = filterBtn.AddComponent<Button>();
            filterBtn2.targetGraphic = fimg;
            filterBtn2.onClick.AddListener(OpenFilterPopup);
            filterBtnLabel = NewText("Label", fbrt, LoadHeavyFont(), 28, BtnDarkColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)filterBtnLabel.transform);
            filterBtnLabel.text = "筛选与搜索";

            // ---- 滚动网格：单层 GridLayoutGroup(4 列) + ContentSizeFitter
            var sv = new GameObject("GridScroll", typeof(RectTransform), typeof(ScrollRect));
            sv.transform.SetParent(root.transform, false);
            var srt = (RectTransform)sv.transform;
            Stretch(srt);
            srt.offsetMax = new Vector2(0, -HeaderH);
            scroll = sv.GetComponent<ScrollRect>();
            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            vp.transform.SetParent(sv.transform, false);
            viewportRt = (RectTransform)vp.transform;
            Stretch(viewportRt);
            vp.AddComponent<CanvasRenderer>();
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

            emptyGo = NewText("Empty", root.transform, font, 28, EmptyColor, TextAnchor.MiddleCenter).gameObject;
            var ert = (RectTransform)emptyGo.transform;
            ert.anchorMin = new Vector2(0.5f, 0.5f); ert.anchorMax = new Vector2(0.5f, 0.5f);
            ert.sizeDelta = new Vector2(400, 60);
            ert.anchoredPosition = new Vector2(0, -HeaderH / 2f);
            emptyGo.SetActive(false);
            emptyGo.GetComponent<Text>().text = "没有匹配的角色";

            BuildPopup();
        }

        /// <summary>网格页返回按钮（CgCharaViewerUi 注入：网格页 = OnCloseRequested 落点）。</summary>
        public Action OnBackClicked;

        // ================================================================ 卡片

        // 当前过滤结果重建卡片壳（贴图分批，见 P1）。CgGallery.BuildStrip 同构。
        void Refresh()
        {
            var vis = FilteredChars();
            BuildCards(vis);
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
            emptyGo.SetActive(vis.Count == 0);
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
            btn.onClick.AddListener(() => OnCardClicked?.Invoke(id));
            cardFrames[id] = fimg;

            // 底板 Battlebak_001 238×700（→138×406），居中（横向溢出槽位，同游戏）
            var backGo = new GameObject("Back", typeof(RectTransform), typeof(Image));
            backGo.transform.SetParent(rt, false);
            var brt = (RectTransform)backGo.transform;
            brt.anchorMin = new Vector2(0.5f, 0.5f); brt.anchorMax = new Vector2(0.5f, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(CardBackW, CardBackH);
            brt.anchoredPosition = Vector2.zero;
            var bimg = backGo.GetComponent<Image>();
            var bsp = LoadSpritePlain("gallery/ui/card_frame.png");
            if (bsp != null) bimg.sprite = bsp;
            bimg.raycastTarget = false;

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
            if (csp != null) { cimg.sprite = csp; cimg.type = Image.Type.Sliced; }
            cimg.color = new Color(1f, 1f, 1f, 0.30f);
            cimg.raycastTarget = false;
            choice.SetActive(false);
            cardChoices[id] = choice;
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
            if (!thumbTex.TryGetValue(id, out var t) || t == null) return null;
            TouchThumb(id);
            return t;
        }

        /// <summary>解码一张缩略图（命中缓存直接返回；缺失记入 thumbMissing，不再重试）。</summary>
        Texture2D LoadThumbNow(int id)
        {
            var hit = CachedThumb(id);
            if (hit != null) return hit;
            if (thumbMissing.Contains(id)) return null;
            string rel = stripPortrait.TryGetValue(id, out var p) ? p : null;
            if (string.IsNullOrEmpty(rel) || galleryRoot == null) { thumbMissing.Add(id); return null; }
            string path = Path.Combine(galleryRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) { thumbMissing.Add(id); return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(path)))
            {
                DestroyTex(tex);
                thumbMissing.Add(id);
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            thumbTex[id] = tex;
            TouchThumb(id);
            return tex;
        }

        void TouchThumb(int id)
        {
            thumbLru.Remove(id);
            thumbLru.Add(id);
        }

        void QueueThumb(CharEntry c)
        {
            if (c == null) return;
            if (thumbTex.TryGetValue(c.id, out var t) && t != null) { TouchThumb(c.id); return; }
            if (thumbMissing.Contains(c.id) || thumbQueued.Contains(c.id)) return;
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

            var keep = thumbKeep;
            keep.Clear();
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

        /// <summary>驻留上限：只释放保留集之外的旧贴图，并把卡上 RawImage 退回占位色。</summary>
        void TrimThumbCache(HashSet<int> keep)
        {
            if (SyncStripLoad) return;   // 同步直通是冒烟/截图路径，全量保留
            int guard = 0;
            while (thumbTex.Count > StripResidentCap && guard++ < 512)
            {
                int victim = -1;
                for (int i = 0; i < thumbLru.Count; i++)
                    if (!keep.Contains(thumbLru[i])) { victim = thumbLru[i]; thumbLru.RemoveAt(i); break; }
                if (victim < 0) break;
                if (thumbTex.TryGetValue(victim, out var t))
                {
                    thumbTex.Remove(victim);
                    if (t != null) DestroyTex(t);
                }
                if (stripPics.TryGetValue(victim, out var raw) && raw != null)
                {
                    // 贴图已销毁：RawImage 不能继续持有失效引用，退回占位色（回滚滚动时会重新入队）
                    raw.texture = null;
                    raw.color = StripPlaceholder;
                }
            }
        }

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
                if (thumbTex.Count > StripResidentCap) TrimThumbCache(thumbKeep);
                if (stripClock.ElapsedMilliseconds >= budgetMs) break;
            }
            if (thumbQueue.Count == 0) stripQueueIdle = true;
            return n;
        }

        /// <summary>首可见卡序号（竖向：按 ScrollRect 归一化位置换算，1 = 顶）。不依赖
        /// 每帧布局尺寸，viewport 尺寸拿不到时按 1600−HeaderH 兜底（编辑态安全）。</summary>
        int FirstVisibleCardIndex()
        {
            if (stripVis == null || stripVis.Count == 0) return 0;
            int total = stripVis.Count;
            int rows = Mathf.CeilToInt(total / (float)Columns);
            float viewH = viewportRt != null && viewportRt.rect.height > 1f
                ? viewportRt.rect.height : (ViewH - HeaderH);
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
                if (activeElement != 0 && c.element != activeElement) continue;
                if (activeRarity != 0 && c.rarity != activeRarity) continue;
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
            activeElement = element; activeRarity = rarity; activeKind = kind;
            query = q ?? "";
            dirty = false;
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = query;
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
            popupPanel.sizeDelta = new Vector2(660, 880);
            popupPanel.anchoredPosition = new Vector2(0, 10);
            var pimg = panel.GetComponent<Image>();
            var psp = LoadedSprite("dlg_soft");
            if (psp != null) { pimg.sprite = psp; pimg.type = Image.Type.Sliced; }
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
            if (ssp != null) { simg.sprite = ssp; simg.type = Image.Type.Sliced; }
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

            // ---- 三节：职业 / 属性 / 稀有度（游戏弹窗节序 = Class → Type → Rare）
            BuildIconSection("Kind", "职业", -196, dlgKind, 96f,
                i => $"gallery/ui/kind_{i + 1}.png", i => i + 1, v =>
                {
                    activeKind = activeKind == v ? 0 : v;
                    AfterPopupToggle();
                });
            BuildIconSection("Prop", "属性", -382, dlgProp, 88f,
                i => $"gallery/ui/prop_{i + 1}.png", i => i + 1, v =>
                {
                    activeElement = activeElement == v ? 0 : v;
                    AfterPopupToggle();
                });

            // 稀有度：字样按钮（SSR/SR/R 可点，N 灰显）
            var rareBar = SectionBar("Rare", "稀有度", -568);
            var rareRow = new GameObject("RareRow", typeof(RectTransform));
            rareRow.transform.SetParent(popupPanel, false);
            var rrrt = (RectTransform)rareRow.transform;
            rrrt.anchorMin = new Vector2(0, 1); rrrt.anchorMax = new Vector2(1, 1);
            rrrt.pivot = new Vector2(0.5f, 1);
            rrrt.sizeDelta = new Vector2(-48, 72);
            rrrt.anchoredPosition = new Vector2(0, -640);
            var rareDefs = new[] {
                ("rare_ssr", 3, false), ("rare_sr", 2, false), ("rare_r", 1, false), ("rare_n", 0, true)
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
                if (bsp2 != null) { bimg2.sprite = bsp2; bimg2.type = Image.Type.Sliced; }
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
                        activeRarity = activeRarity == vv ? 0 : vv;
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
            if (csp != null) { cimg.sprite = csp; cimg.type = Image.Type.Sliced; }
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
            if (osp != null) { oimg.sprite = osp; oimg.type = Image.Type.Sliced; }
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
            if (bsp != null) { bimg.sprite = bsp; bimg.type = Image.Type.Sliced; }
            bimg.color = DlgWash;
            var lab = NewText("Label", brt, LoadHeavyFont(), 30, DlgLabelColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)lab.transform);
            lab.text = label;
            return brt;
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

        // 选中态：图标 全色+放大 vs 灰暗缩小；稀有度按钮再加底板深浅（N 恒灰、不可点）
        void UpdateDlgStates()
        {
            UpdateGroup(dlgKind, activeKind);
            UpdateGroup(dlgProp, activeElement);
            foreach (var t in dlgRare)
            {
                bool sel = !t.disabled && t.value == activeRarity;
                if (t.icon != null)
                    t.icon.color = t.disabled ? new Color(0.62f, 0.60f, 0.66f, 0.55f)
                        : sel ? Color.white : new Color(0.72f, 0.70f, 0.76f, 0.85f);
                if (t.bg != null)
                    t.bg.color = sel ? new Color(1f, 0.92f, 0.62f, 0.95f) : new Color(1, 1, 1, t.disabled ? 0.25f : 0.5f);
                if (t.rt != null)
                    t.rt.localScale = sel ? new Vector3(1.08f, 1.08f, 1f) : Vector3.one;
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
            if (activeRarity != 0) n++;
            if (activeKind != 0) n++;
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

        /// <summary>冒烟专用：清空缩略图缓存（含"缺失"标记、队列与卡上引用），
        /// 用于断言分批路径真的在解码。</summary>
        public void ClearThumbCacheForTest()
        {
            foreach (var t in thumbTex.Values) if (t != null) DestroyTex(t);
            thumbTex.Clear();
            thumbLru.Clear();
            thumbMissing.Clear();
            thumbQueued.Clear();
            thumbQueue.Clear();
            thumbKeep.Clear();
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
            float viewH = viewportRt != null && viewportRt.rect.height > 1f ? viewportRt.rect.height : (ViewH - HeaderH);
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
            foreach (var t in thumbTex.Values) if (t != null) DestroyTex(t);
            thumbTex.Clear(); thumbLru.Clear(); thumbQueued.Clear(); thumbQueue.Clear();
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
