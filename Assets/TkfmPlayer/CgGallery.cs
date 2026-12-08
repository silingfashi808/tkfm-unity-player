// CG 图鉴（Unity 侧）—— 对齐游戏内的三维筛选与原生 CG 预览
//
// 数据（web/Unity 共用 work/player/public/gallery.json）：
//   chars[]: id/name/short/portrait + rarity/element/kind（Character_C）
//            + cgs[] 槽位 1..3（前 3 个主角色剧本）
//   cgs[]:   script/page/preview/previewNative/title/lines/cast
//   filters: 属性/稀有度/职业取值表（N 稀有度 disabled：无 CG）
//
// 交互：底部角色条点击选中；上方 CG 宽卡（原生 cgs<id>_<slot> 512×128）点击播放；
// 搜索 + 分类/属性/稀有度/职业筛选（AND，面板在角色条上方）。
// 2026-11-29：筛选弹窗与角色图鉴 CgCharaGridUi 统一版式（分类 → 职业 → 属性 → 稀有度
//   四节、面板 660×1000、节坐标/按钮几何/条数逐项相同）。CG 侧取不到值的档位灰禁：
//   稀有度 N（N 稀有度无 CG）、分类的 敌人/换装·双人·未归类（只存在于 spines[]，无 CG 数据）；
//   分类仅「全部 / 单人」可点，「全部」为默认态。
// 关闭入口 = Esc 键 / 点击 CG 播放（2026-11-07 删除右上角返回按钮及其代码）。
// 角色卡（对齐游戏回想界面 2026-11-07 截图 + MemberSample prefab 真值 242×710→136×400）：
// 立绘满铺、职业图标左上（IconClass 100→56，左缘悬出）、稀有度字样右下（RareWord
// 78×40→44×23，游戏解包图形 gallery/ui/），左缘全高属性色竖线（UIicon_013..017 主色）；
// 星级不做（用户裁决）。卡内无文字，名字带只显示当前选中角色（游戏唯一 CJK 字体
// NotoSansCJKtc-Medium 48 号白字）。
//
// 2026-11-08 第 12 轮（大改版）：
//   ① 魔王寝室背景（op9 ChangeBgPic bg0009 = 凯萨的寝室，gallery/bg/bg0009.png，
//      cover 等比盖满 + 45% 压暗层，缺失时退回原近黑底）；
//   ② 名字带字体 = 思源宋体 CN Heavy（SourceHanSerifCN-Heavy.otf，工程内 Resources——
//      第 11 轮误用思源黑体，按用户指正换成宋体；游戏自带 CJK 动态字体只有 Medium）；
//   ③ 底部角色条/筛选整体上移 BottomGap，屏幕底边露出一条背景；
//   ④ 筛选+搜索合并弹窗（对齐游戏 UI_FilterSort"筛选排序"弹窗）：
//      原顶部搜索框、底部三行筛选 chips 全部删除，原筛选位置只留右侧"筛选与搜索"
//      按钮（UIbtn_007 暗色 9-slice）；点击弹窗 = 背板 + UIbak_045 面板 + 顶部搜索
//      + 职业/属性/稀有度三节（UIicon_008..012 菱形职业、UIicon_013..017 属性、
//      UIicon_055 家族稀有度字样，N 灰显不可点），底部 恢复默认/确定（UIbtn_005/006）、
//      面板下方 UIbtn_029 菱形 X 关闭。节标题横条 = UIbak_032 × 游戏 tint
//      rgba(0.302,0.278,0.522,0.118)（prefab 序列化真值）；面板文字全用思源宋体 Heavy。
//      交互 = 实时生效（点选即筛选，确定仅关闭；恢复默认清空全部）。
//      同日追补（用户截图对齐）：入口按钮改白底深字（游戏"稀有度"按钮配色，UIbtn_005）；
//      CG 卡行距 12→20；剧本标题字号 24→26；角色条面板底色去除，卡与名字直接浮在
//      背景上（名字带去灰框、透明背景）。
//      同日布局均衡（用户指出"视觉中心空、疏密不均"）：删除独立筛选按钮带（112 空
//      行）——按钮浮到角色条右上角（主区底缘预留 76，同游戏回想界面按钮位置）；
//      网格内容不足一屏时垂直居中（CenterGridIfNeeded，3 卡角色的卡群推向视口中央）；
//      总数计数文本移到头部右侧，头部左右均衡。
//
// 打开图鉴时暂停剧本（Runner.Paused + AudioListener.pause），关闭恢复。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgGallery : MonoBehaviour
    {
        class CgEntry
        {
            public string script, page, preview, title;
            public int lines, cmds, slot;
            public bool previewNative;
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

        class FilterOption
        {
            public int value;
            public string label;
            public bool disabled;
            public string note;
        }

        // 弹窗里的一枚筛选按钮（职业/属性 = 菱形图标，稀有度 = 字样按钮）
        class DlgToggle
        {
            public int value;
            public RectTransform rt;
            public RawImage icon;       // 字样/图标
            public Image bg;            // 稀有度按钮底板（图标类为 null）
            public bool disabled;
        }

        CgPlayerBootstrap boot;
        CgData data;
        CgRunner runner;
        Font font;
        Font gameFont;
        Font heavyFont;
        string galleryRoot;

        // 角色条面板总高 = 卡 400 + 顶 padding 8 + viewport 偏移 6 + 名字带 90 ≈ 504
        const float StripHeight = 504f;
        // 底部露背景边距：角色条从屏幕底边上移这么多（2026-11-08 布局均衡）
        const float BottomGap = 48f;

        readonly List<CharEntry> chars = new List<CharEntry>();
        readonly Dictionary<int, CharEntry> byId = new Dictionary<int, CharEntry>();
        readonly Dictionary<string, List<FilterOption>> filters = new Dictionary<string, List<FilterOption>>();
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly Dictionary<string, Vector4> dlgBorders = new Dictionary<string, Vector4>();
        readonly List<DlgToggle> dlgKind = new List<DlgToggle>();
        readonly List<DlgToggle> dlgProp = new List<DlgToggle>();
        readonly List<DlgToggle> dlgRare = new List<DlgToggle>();

        int selectedId = -1;
        int activeElement, activeRarity, activeKind;
        string query = "";
        bool dirty;
        float rebuildAt;
        float lastMainWidth = -1f;
        bool suppressSearchEvent;

        /// <summary>左上返回按钮回调（CgPlayerBootstrap 注入：与 Esc 同一条「关闭→回首页」路径）。</summary>
        public Action OnBackRequested;

        // UI
        GameObject canvasGo, root;
        RawImage bgImage;
        RectTransform bgRect;
        RectTransform mainRect, gridContent, stripContent;
        RectTransform headRect, titleRect, filterBtnRect, stripPanelRect, backRect;
        RectTransform popupPanel, popupSearchRect;
        RectTransform gridViewportRt;
        GameObject popupRoot;
        InputField popupSearch;
        ScrollRect gridScroll, stripScroll;
        GridLayoutGroup grid;
        Text charNameText, charMetaText, countText, emptyText;
        Text selNameText, filterBtnLabel;
        readonly Dictionary<int, Image> stripCards = new Dictionary<int, Image>();

        // ---- P1 角色条缩略图分批装载（2026-11-17，见 TODO「P1+P2 合并实现」） ----
        // 卡壳（底板/属性竖线/职业图标/稀有度字样）仍然一次建满，保证布局、滚动、点击选人
        // 与旧实现一模一样；只有**立绘贴图**改成按窗口解码，避免 212×256×512 PNG 一口气
        // 同步 LoadImage 把首帧卡住十几秒（实机 16:23:08 open → 16:23:25 才出图）。
        const int StripWarmCount = 25;        // 打开/选中变化时立即保证的窗口张数（含选中卡）
        const int StripPrefetchStep = 15;     // 每滚过这么多张，再补一批
        const int StripResidentCap = 40;      // 同一条带最多同时驻留的解码贴图数（超出按 LRU 释放）
        const int StripFrameBudgetMs = 4;     // Update 每帧解码预算（毫秒）
        const int StripOpenWaitMs = 1200;     // 打开时在 loading 覆盖下等首批的上限
        const int StripOpenWaitFrames = 40;   // …同时限制帧数，别把 loading 拖太久
        const float StripCardW = 136f;        // 卡宽（BuildStrip 的 sizeDelta）
        const float StripCardGap = 1f;        // HorizontalLayoutGroup.spacing
        static readonly Color StripPlaceholder = new Color(0.16f, 0.15f, 0.18f);

        // 【2026-11-26 复用】已解码贴图移到共享仓库 CgThumbStore（与角色图鉴 CgCharaGridUi
// 同一份数据源：gallery.json 的 chars[].portrait → gallery/chars/<id>.png）。本类只保留
// 横向条带自己的窗口/队列/预算；跨界面复用同一张解码结果，不再各存一份。
        CgThumbStore thumbStore;
        readonly Dictionary<int, RawImage> stripPics = new Dictionary<int, RawImage>();     // 角色 id → 卡内立绘槽
        readonly Dictionary<int, string> stripPortrait = new Dictionary<int, string>();     // 角色 id → portrait 相对路径
        readonly HashSet<int> thumbQueued = new HashSet<int>();                             // 已入队未解码
        readonly Queue<int> thumbQueue = new Queue<int>();
        readonly System.Diagnostics.Stopwatch stripClock = new System.Diagnostics.Stopwatch();
        List<CharEntry> stripVis;          // 当前条带顺序（= 最近一次 BuildStrip 的入参）
        int stripScrollAnchor = -1;        // 上次触发预取时的首可见索引
        int stripLastFirst = -1;           // 上一帧的首可见索引（避免每帧重算窗口）
        bool stripQueueIdle = true;        // 队列空 → Update 早退

        /// <summary>本类在共享仓库里的持有者键（与 CgCharaGridUi 区分开）。</summary>
        const string OwnerKey = "gallery";

        /// <summary>冒烟/截图专用：强制同步解码全部缩略图（edit-mode 默认就是同步）。</summary>
        public bool ForceStripSync;
        /// <summary>冒烟专用：edit-mode 下也走异步窗口路径（配合 PumpStripForTest 手动泵）。</summary>
        public bool ForceStripAsync;

        public bool Visible { get; private set; }
        public bool IsFilterPopupOpen => popupRoot != null && popupRoot.activeSelf;

        // ================================================================ 初始化

        public void Initialize(CgPlayerBootstrap boot, CgData data, CgRunner runner, Font font)
        {
            this.boot = boot;
            this.data = data;
            this.runner = runner;
            this.font = font;
            LoadData();
            BuildUi();
            if (root != null) root.SetActive(false);
        }

        void LoadData()
        {
            galleryRoot = null;
            foreach (var rootDir in new[] { data.webPublic, data.dataRoot })
            {
                if (string.IsNullOrEmpty(rootDir)) continue;
                if (File.Exists(Path.Combine(rootDir, "gallery.json"))) { galleryRoot = rootDir; break; }
            }
            if (galleryRoot == null)
            {
                Debug.LogWarning("[TKFM] [gallery] 找不到 gallery.json（先跑 work/tools/build_gallery.py）");
                return;
            }
            // 共享贴图仓库：按数据根取同一实例（与角色图鉴 CgCharaGridUi 共用解码结果）
            thumbStore = CgThumbStore.For(galleryRoot);
            var jo = JObject.Parse(File.ReadAllText(Path.Combine(galleryRoot, "gallery.json")));
            foreach (var gname in new[] { "element", "rarity", "kind" })
            {
                var list = new List<FilterOption>();
                if (jo["filters"]?[gname] is JArray arr)
                {
                    foreach (var t in arr)
                    {
                        list.Add(new FilterOption
                        {
                            value = (int?)t["value"] ?? 0,
                            label = (string)t["label"] ?? "",
                            disabled = (bool?)t["disabled"] ?? false,
                            note = (string)t["note"] ?? "",
                        });
                    }
                }
                filters[gname] = list;
            }
            foreach (var c in jo["chars"] as JArray ?? new JArray())
            {
                var ch = new CharEntry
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
                        script = (string)g["script"] ?? "",
                        page = (string)g["page"] ?? "",
                        preview = (string)g["preview"] ?? "",
                        title = (string)g["title"] ?? "",
                        lines = (int?)g["lines"] ?? 0,
                        cmds = (int?)g["cmds"] ?? 0,
                        slot = (int?)g["slot"] ?? 0,
                        previewNative = (bool?)g["previewNative"] ?? false,
                    };
                    foreach (var x in g["cast"] as JArray ?? new JArray())
                        cg.cast.Add((string)x ?? "");
                    ch.cgs.Add(cg);
                }
                ch.cgs.Sort((a, b) => a.slot.CompareTo(b.slot));
                chars.Add(ch);
                byId[ch.id] = ch;
            }
            Debug.Log($"[TKFM] [gallery] {chars.Count} 角色 / {TotalSlots} CG · root={galleryRoot}");
            LoadDlgBorders();
        }

        // 弹窗 9-slice 边距（export_gallery_ui.py 写入 gallery/ui/ui.json 的 borders，
        // Unity border 语义 = (l, b, r, t)；缺文件时用 panel/bar 的手工定值兜底）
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
                Debug.LogWarning("[TKFM] [gallery] ui.json 解析失败，弹窗 9-slice 用默认边距: " + e.Message);
            }
        }

        // ================================================================ UI 构建

        void BuildUi()
        {
            canvasGo = new GameObject("CgGalleryCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;   // 以高度为基准：横屏时宽度变宽

            if (UnityEngine.Object.FindObjectOfType<EventSystem>() == null)
                new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            root = new GameObject("GalleryRoot", typeof(RectTransform));
            root.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)root.transform);

            // 背景：魔王寝室（bg0009，op9 ChangeBgPic 同源贴图，avgbg 解包 PNG）。
            // 竖图 1024×2048，窗口横竖不定 → cover 等比盖满、居中裁边（见 UpdateBgSize）。
            var bgGo = new GameObject("Bg", typeof(RectTransform), typeof(RawImage));
            bgGo.transform.SetParent(root.transform, false);
            bgRect = (RectTransform)bgGo.transform;
            bgImage = bgGo.GetComponent<RawImage>();
            bgImage.raycastTarget = true;   // 与原 root Image 同职责：挡住对底层的点击
            var bgTex = LoadBgTexture();
            bgImage.texture = bgTex;

            // 压暗层：替代原 root 的近黑底色，保证标题/筛选/网格文字可读；背景缺失时全量兜底
            var scrim = Panel("Scrim", root.transform,
                bgTex != null ? new Color(0.02f, 0.02f, 0.035f, 0.45f) : new Color(0.035f, 0.035f, 0.05f, 1f));
            Stretch((RectTransform)scrim.transform);

            // ---- 顶部：返回 / 标题 / 计数（搜索已并入弹窗，2026-11-08）
            // 【2026-12-07】格局回退到页头统一之前，只保留左上返回按钮（回忆页同款箭头胶囊）。
            var head = Panel("Head", root.transform, new Color(0.09f, 0.08f, 0.11f, 0.98f));
            var hrt = (RectTransform)head.transform;
            headRect = hrt;
            hrt.anchorMin = new Vector2(0, 1); hrt.anchorMax = new Vector2(1, 1);
            hrt.pivot = new Vector2(0.5f, 1); hrt.sizeDelta = new Vector2(0, 76); hrt.anchoredPosition = Vector2.zero;

            var back = Panel("GalleryBtnBack", hrt, Color.white);
            backRect = (RectTransform)back.transform;
            backRect.anchorMin = backRect.anchorMax = new Vector2(0, 1);
            backRect.pivot = new Vector2(0, 1);
            backRect.sizeDelta = new Vector2(150, 65);
            backRect.anchoredPosition = new Vector2(12, -5);
            var backImg = back.GetComponent<Image>();
            backImg.sprite = CgPageChrome.BackSprite(data, key => LoadedSprite(key));
            backImg.type = Image.Type.Simple;
            backImg.raycastTarget = true;
            var backBtn = back.AddComponent<Button>();
            backBtn.targetGraphic = backImg;
            backBtn.onClick.AddListener(() => OnBackRequested?.Invoke());

            var title = NewText("Title", hrt, font, 28, new Color(0.95f, 0.92f, 0.86f, 1f), TextAnchor.MiddleLeft);
            var trt = (RectTransform)title.transform;
            titleRect = trt;
            trt.anchorMin = new Vector2(0, 0.5f); trt.anchorMax = new Vector2(0, 0.5f);
            trt.pivot = new Vector2(0, 0.5f); trt.sizeDelta = new Vector2(200, 36); trt.anchoredPosition = new Vector2(176, 10);
            title.text = "CG 图鉴";
            countText = NewText("Count", hrt, font, 14, new Color(0.55f, 0.56f, 0.60f, 1f), TextAnchor.MiddleRight);
            var crt = (RectTransform)countText.transform;
            crt.anchorMin = new Vector2(1, 0.5f); crt.anchorMax = new Vector2(1, 0.5f);
            crt.pivot = new Vector2(1, 0.5f); crt.sizeDelta = new Vector2(320, 22);
            crt.anchoredPosition = new Vector2(-24, 10);   // 头部右侧（2026-11-08 布局均衡：填头部右空）
            countText.text = $"{chars.Count} 角色 · {TotalSlots} CG";

            // ---- 主区
            var main = Panel("Main", root.transform, new Color(0, 0, 0, 0.15f));
            mainRect = (RectTransform)main.transform;
            Stretch(mainRect);
            // 角色条顶 = 48 + 504 = 552；其上留 76 给筛选入口按钮（浮在主区底缘，同游戏
            // 回想界面把"稀有度"按钮放在卡列表正上方），主区底 = 552 + 76 = 628
            mainRect.offsetMin = new Vector2(0, StripHeight + BottomGap + 76);
            mainRect.offsetMax = new Vector2(0, -76);
            main.AddComponent<RectMask2D>();

            var gridGo = new GameObject("GridScroll", typeof(RectTransform), typeof(ScrollRect));
            gridGo.transform.SetParent(main.transform, false);
            Stretch((RectTransform)gridGo.transform);
            gridScroll = gridGo.GetComponent<ScrollRect>();
            var gridViewport = Panel("Viewport", gridGo.transform, new Color(0, 0, 0, 0));
            var gvrt = (RectTransform)gridViewport.transform;
            gridViewportRt = gvrt;
            Stretch(gvrt);
            gridViewport.AddComponent<RectMask2D>();
            gridContent = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            gridContent.SetParent(gvrt, false);
            gridContent.anchorMin = new Vector2(0, 1); gridContent.anchorMax = new Vector2(1, 1);
            gridContent.pivot = new Vector2(0.5f, 1); gridContent.sizeDelta = new Vector2(0, 0); gridContent.anchoredPosition = Vector2.zero;
            grid = gridContent.gameObject.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(672, 242); grid.spacing = new Vector2(0, 20);   // 2026-11-08 12→20（适当放大间距）
            grid.padding = new RectOffset(16, 16, 12, 12);
            grid.childAlignment = TextAnchor.UpperCenter;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 1;
            gridContent.gameObject.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            gridScroll.viewport = gvrt; gridScroll.content = gridContent;
            gridScroll.horizontal = false; gridScroll.vertical = true;
            gridScroll.movementType = ScrollRect.MovementType.Elastic;
            gridScroll.scrollSensitivity = 40; gridScroll.inertia = true;

            charNameText = NewText("CharName", main.transform, font, 26, new Color(0.97f, 0.95f, 0.90f), TextAnchor.MiddleLeft);
            var cnrt = (RectTransform)charNameText.transform;
            cnrt.anchorMin = new Vector2(0, 1); cnrt.anchorMax = new Vector2(1, 1);
            cnrt.pivot = new Vector2(0, 1); cnrt.sizeDelta = new Vector2(0, 40); cnrt.anchoredPosition = new Vector2(26, -4);
            charMetaText = NewText("CharMeta", main.transform, font, 16, new Color(0.55f, 0.56f, 0.60f), TextAnchor.MiddleLeft);
            var cmrt = (RectTransform)charMetaText.transform;
            cmrt.anchorMin = new Vector2(0, 1); cmrt.anchorMax = new Vector2(1, 1);
            cmrt.pivot = new Vector2(0, 1); cmrt.sizeDelta = new Vector2(0, 28); cmrt.anchoredPosition = new Vector2(26, -42);
            var gvrt2 = (RectTransform)gridViewport.transform;
            gvrt2.offsetMax = new Vector2(0, -70);
            emptyText = NewText("Empty", main.transform, font, 22, new Color(0.48f, 0.49f, 0.53f), TextAnchor.MiddleCenter);
            var ert = (RectTransform)emptyText.transform;
            ert.anchorMin = new Vector2(0, 0.5f); ert.anchorMax = new Vector2(1, 0.5f);
            ert.sizeDelta = new Vector2(0, 60); ert.anchoredPosition = Vector2.zero;
            emptyText.text = "没有匹配的角色";

            // ---- 底部角色条（对齐游戏回想界面：上方卡列表 + 下方选中角色名字带）。
            //      2026-11-08：面板底色去除（用户要求名字带去灰框、透明背景）——
            //      卡与名字直接浮在魔王寝室背景上，同游戏截图。
            var stripPanel = new GameObject("Strip", typeof(RectTransform));
            stripPanel.transform.SetParent(root.transform, false);
            var sprt = (RectTransform)stripPanel.transform;
            stripPanelRect = sprt;
            sprt.anchorMin = new Vector2(0, 0); sprt.anchorMax = new Vector2(1, 0);
            sprt.pivot = new Vector2(0.5f, 0); sprt.sizeDelta = new Vector2(0, StripHeight);
            sprt.anchoredPosition = new Vector2(0, BottomGap);   // 底边上移，露出一条背景

            // 名字带：只显示当前选中角色（思源宋体 Heavy 48 白字，左对齐；原为游戏 Medium）
            var selName = NewText("SelName", sprt, LoadHeavyFont(), 48, Color.white, TextAnchor.LowerLeft);
            var snrt = (RectTransform)selName.transform;
            snrt.anchorMin = new Vector2(0, 0); snrt.anchorMax = new Vector2(1, 0);
            snrt.pivot = new Vector2(0, 0); snrt.sizeDelta = new Vector2(-52, 84); snrt.anchoredPosition = new Vector2(26, 12);
            selName.horizontalOverflow = HorizontalWrapMode.Overflow;
            selName.resizeTextForBestFit = false;
            selNameText = selName;

            var stripGo = new GameObject("StripScroll", typeof(RectTransform), typeof(ScrollRect));
            stripGo.transform.SetParent(sprt, false);
            Stretch((RectTransform)stripGo.transform);
            stripScroll = stripGo.GetComponent<ScrollRect>();
            var svp = Panel("Viewport", stripGo.transform, new Color(0, 0, 0, 0));
            var svrt = (RectTransform)svp.transform;
            svrt.anchorMin = new Vector2(0, 0); svrt.anchorMax = new Vector2(1, 1);
            svrt.offsetMin = new Vector2(0, 0); svrt.offsetMax = new Vector2(0, -6);
            svp.AddComponent<RectMask2D>();
            stripContent = new GameObject("Content", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            stripContent.SetParent(svrt, false);
            stripContent.anchorMin = new Vector2(0, 0); stripContent.anchorMax = new Vector2(0, 1);
            stripContent.pivot = new Vector2(0, 0.5f); stripContent.sizeDelta = new Vector2(0, 0); stripContent.anchoredPosition = Vector2.zero;
            var shlg = stripContent.gameObject.GetComponent<HorizontalLayoutGroup>();
            // 顶部对齐：MiddleLeft 会把卡垂直居中，卡底压住下方名字带（2026-11-07 修复）
            shlg.childAlignment = TextAnchor.UpperLeft; shlg.spacing = 1;   // 游戏卡距 ≈ 卡宽（几乎无缝）
            shlg.padding = new RectOffset(20, 20, 8, 8);
            shlg.childControlWidth = false; shlg.childControlHeight = false;
            shlg.childForceExpandWidth = false; shlg.childForceExpandHeight = false;
            stripContent.gameObject.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            stripScroll.viewport = svrt; stripScroll.content = stripContent;
            stripScroll.horizontal = true; stripScroll.vertical = false;
            stripScroll.movementType = ScrollRect.MovementType.Elastic;
            stripScroll.scrollSensitivity = 40; stripScroll.inertia = true;

            // ---- 筛选与搜索入口按钮：浮在角色条右上角（主区底缘之下、条带之上），
            //      同游戏回想界面"稀有度"按钮的位置；白底深字（UIbtn_005）
            var filterBtn = Panel("FilterOpenBtn", root.transform, Color.white);
            var fbrt = (RectTransform)filterBtn.transform;
            filterBtnRect = fbrt;
            fbrt.anchorMin = new Vector2(1, 0); fbrt.anchorMax = new Vector2(1, 0);
            fbrt.pivot = new Vector2(1, 0);
            fbrt.sizeDelta = new Vector2(240, 64);
            fbrt.anchoredPosition = new Vector2(-24, StripHeight + BottomGap + 6);
            var fimg = filterBtn.GetComponent<Image>();
            var fsp = LoadedSprite("dlg_btn_cancel");
            if (fsp != null)
            {
                fimg.sprite = fsp;
                fimg.type = Image.Type.Sliced;
            }
            fimg.color = new Color(1f, 1f, 1f, 1f);
            var filterBtn2 = filterBtn.AddComponent<Button>();
            filterBtn2.targetGraphic = fimg;
            filterBtn2.onClick.AddListener(OpenFilterPopup);
            filterBtnLabel = NewText("Label", fbrt, LoadHeavyFont(), 28,
                new Color32(0x13, 0x10, 0x1F, 0xFF), TextAnchor.MiddleCenter);
            Stretch((RectTransform)filterBtnLabel.transform);
            filterBtnLabel.text = "筛选与搜索";

            if (chars.Count > 0) selectedId = chars[0].id;
            BuildPopup();
            UpdateFilterBtnLabel();
        }

        // ================================================================ 筛选与搜索弹窗
        // 对齐游戏 UI_FilterSort"筛选排序"弹窗（uifiltersort_dump.json 序列化真值）：
        // UIbak_045 面板、UIbak_032 节标题横条（×紫 tint 0.302/0.278/0.522/0.118）、
        // UIicon_008..012 职业 / UIicon_013..017 属性菱形按钮、UIicon_055 家族稀有度字样
        // （N 灰显不可点）、UIbtn_005/006 底部 恢复默认/确定、UIbtn_029 菱形 X 关闭。
        // 交互 = 实时生效：点选即筛选（再点取消），确定只关弹窗；恢复默认清空全部。
        // 面板文字全用思源宋体 Heavy（游戏该弹窗为宋体版式，2026-11-08 用户指正）。

        // 游戏真值 tint：TitleBack/ScrollView = 紫 rgba(0.302,0.278,0.522,0.118)
        static readonly Color DlgWash = new Color(0.302f, 0.278f, 0.522f, 0.118f);
        static readonly Color DlgTitleColor = new Color32(0x4B, 0x44, 0x6F, 0xFF);   // 截图标题字色
        static readonly Color DlgLabelColor = new Color32(0x53, 0x4B, 0x5E, 0xFF);   // 节标题字色
        static readonly Color DlgTextColor = new Color32(0x3A, 0x34, 0x48, 0xFF);    // 正文/输入字色
        static readonly Color DlgPlaceholderColor = new Color32(0x9A, 0x93, 0xA8, 0xFF);

        // ---- 分类（2026-11-29）：与 CgCharaGridUi 弹窗的 5 档分类节逐项对齐
        // 顺序/标签与角色图鉴 CategoryOrder/CategoryLabel 同序（全部→单人→敌人换装→双人→未归类）。
        // CG 侧只有「全部 / 单人」有值 —— 本类数据源 = gallery.json 的 chars[]（单人 214 人带 CG），
        // 敌人/换装、双人、未归类只存在于 spines[]，没有 CG 数据 → 灰禁（用户口径"取不到值"）。
        public const string CategoryAll = "all";
        public const string CategorySolo = "solo";
        public const string CategoryEnemy = "enemy";
        public const string CategoryTwins = "twins";
        public const string CategoryUnclassified = "unclassified";
        static readonly string[] CategoryOrder =
            { CategoryAll, CategorySolo, CategoryEnemy, CategoryTwins, CategoryUnclassified };
        static readonly string[] CategoryLabel =
            { "全部", "单人", "敌人/换装", "双人", "未归类" };
        static readonly string[] CategoryDisabled = { CategoryEnemy, CategoryTwins, CategoryUnclassified };
        string activeCategory = CategoryAll;
        readonly Dictionary<string, (RectTransform rt, Image bg, Text label)> dlgCategory =
            new Dictionary<string, (RectTransform, Image, Text)>();

        void BuildPopup()
        {
            popupRoot = new GameObject("FilterPopup", typeof(RectTransform));
            popupRoot.transform.SetParent(canvasGo.transform, false);   // 独立画布子级，盖过图鉴
            Stretch((RectTransform)popupRoot.transform);

            // 背板：点空白关弹窗
            var backdrop = Panel("Backdrop", popupRoot.transform, new Color(0, 0, 0, 0.55f));
            Stretch((RectTransform)backdrop.transform);
            var backdropBtn = backdrop.AddComponent<Button>();
            backdropBtn.targetGraphic = backdrop.GetComponent<Image>();
            backdropBtn.onClick.AddListener(CloseFilterPopup);

            // 面板：UIbak_039（dlg_soft）9-slice 白面板 × 米白色。
            // 不用 UIbak_045——它中央带装饰图案，9-slice 会把图案横拉成"屋顶"（2026-11-08 抓帧实测）。
            var panel = Panel("Panel", popupRoot.transform, Color.white);
            popupPanel = (RectTransform)panel.transform;
            popupPanel.anchorMin = new Vector2(0.5f, 0.5f); popupPanel.anchorMax = new Vector2(0.5f, 0.5f);
            popupPanel.pivot = new Vector2(0.5f, 0.5f);
            // 2026-11-29：与角色图鉴 CgCharaGridUi.BuildPopup 统一版式（新增「分类」节 →
            // 880 → 1000，节序 = 分类 → 职业 → 属性 → 稀有度，y 坐标两处逐项相同）
            popupPanel.sizeDelta = new Vector2(660, 1000);
            popupPanel.anchoredPosition = new Vector2(0, 10);
            var pimg = panel.GetComponent<Image>();
            var psp = LoadedSprite("dlg_soft");
            if (psp != null) { pimg.sprite = psp; pimg.type = Image.Type.Sliced; }
            pimg.color = new Color(0.955f, 0.952f, 0.962f, 1f);   // ≈游戏面板 #F3F3F5

            // 标题（游戏该弹窗标题 = 深紫宋体居中）；左右拉伸锚点 + 负 sizeDelta = 内缩 24
            var ttl = NewText("Title", popupPanel, LoadHeavyFont(), 40, DlgTitleColor, TextAnchor.MiddleCenter);
            var trt2 = (RectTransform)ttl.transform;
            trt2.anchorMin = new Vector2(0, 1); trt2.anchorMax = new Vector2(1, 1);
            trt2.pivot = new Vector2(0.5f, 1); trt2.sizeDelta = new Vector2(-48, 52);
            trt2.anchoredPosition = new Vector2(0, -18);
            ttl.text = "筛选与搜索";

            // 搜索（弹窗顶部；UIbak_039 软面板 × 游戏 ScrollView 紫 wash）
            var searchBg = Panel("Search", popupPanel, Color.white);
            popupSearchRect = (RectTransform)searchBg.transform;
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
            ph.text = "搜索角色 / CG 标题 / 编号";
            popupSearch.textComponent = stext;
            popupSearch.placeholder = ph;
            popupSearch.lineType = InputField.LineType.SingleLine;
            popupSearch.onValueChanged.AddListener((v) =>
            {
                if (suppressSearchEvent) return;
                query = v ?? "";
                dirty = true;
                rebuildAt = Time.unscaledTime + 0.18f;
                UpdateFilterBtnLabel();
            });

            // ---- 分类节（2026-11-29）：与角色图鉴弹窗逐项对齐（节序/坐标/按钮几何/条数）。
            // CG 图鉴的数据源只有 gallery.json 的 chars[]（单人 214 人带 CG），
            // 敌人/换装、双人、未归类在 spines[] 里**没有 CG 数据** —— 用户口径"取不到值"，
            // 故这三枚灰禁；「全部」（= 不筛）与「单人」（= 全集）保留可点。
            BuildCategorySection(-164);

            // ---- 三节：职业 / 属性 / 稀有度（游戏弹窗节序 = Class → Type → Rare）
            BuildIconSection("Kind", "职业", -316, dlgKind, 96f,
                i => new[] { "kind_1", "kind_2", "kind_3", "kind_4", "kind_5" }[i],
                i => i + 1, v =>
                {
                    activeKind = activeKind == v ? 0 : v;
                    AfterPopupToggle();
                });
            BuildIconSection("Prop", "属性", -502, dlgProp, 88f,
                i => new[] { "prop_1", "prop_2", "prop_3", "prop_4", "prop_5" }[i],
                i => i + 1, v =>
                {
                    activeElement = activeElement == v ? 0 : v;
                    AfterPopupToggle();
                });

            // 稀有度：字样按钮（SSR/SR/R 可点，N 灰显 —— N 稀有度角色没有 CG，取不到值）
            var rareBar = SectionBar("Rare", "稀有度", -688);
            var rareRow = new GameObject("RareRow", typeof(RectTransform));
            rareRow.transform.SetParent(popupPanel, false);
            var rrrt = (RectTransform)rareRow.transform;
            rrrt.anchorMin = new Vector2(0, 1); rrrt.anchorMax = new Vector2(1, 1);
            rrrt.pivot = new Vector2(0.5f, 1);
            rrrt.sizeDelta = new Vector2(-48, 72);
            rrrt.anchoredPosition = new Vector2(0, -760);
            var rareDefs = new[] {
                ("rare_ssr", 3, false), ("rare_sr", 2, false), ("rare_r", 1, false), ("rare_n", 0, true)
            };
            float rstep = rrrt.rect.width > 0 ? 612f : 612f;   // 4 枚等距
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

        // 节标题横条（UIbak_032 × 游戏 wash tint + 深紫宋体标签），返回横条 RectTransform
        RectTransform SectionBar(string name, string label, float yTop)
        {
            var bar = Panel("Bar_" + name, popupPanel, Color.white);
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

        // 分类节（2026-11-29）：横条 + 5 枚字数按钮，几何/条数口径同 CgCharaGridUi。
        // 灰禁分类不挂 Button（点不动、也不参与选中态），底板 ×0.25、字压暗 —— 与稀有度 N 同观感。
        void BuildCategorySection(float yTop)
        {
            SectionBar("Category", "分类", yTop);
            var row = new GameObject("Row_Category", typeof(RectTransform));
            row.transform.SetParent(popupPanel, false);
            var rrt = (RectTransform)row.transform;
            rrt.anchorMin = new Vector2(0, 1); rrt.anchorMax = new Vector2(1, 1);
            rrt.pivot = new Vector2(0.5f, 1);
            rrt.sizeDelta = new Vector2(-48, 72);
            rrt.anchoredPosition = new Vector2(0, yTop - 70);

            for (int i = 0; i < CategoryOrder.Length; i++)
            {
                string cat = CategoryOrder[i];
                bool disabled = Array.IndexOf(CategoryDisabled, cat) >= 0;
                int n = CategoryCount(cat);
                float cx = -306f + 612f * ((i + 0.5f) / CategoryOrder.Length);
                var btn = Panel("Cat_" + cat, rrt, Color.white);
                var brt = (RectTransform)btn.transform;
                brt.anchorMin = new Vector2(0.5f, 0.5f); brt.anchorMax = new Vector2(0.5f, 0.5f);
                brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(116, 64);
                brt.anchoredPosition = new Vector2(cx, 0);
                var bimg = btn.GetComponent<Image>();
                var bsp = LoadedSprite("dlg_rarebg");
                if (bsp != null) { bimg.sprite = bsp; bimg.type = Image.Type.Sliced; }
                bimg.color = new Color(1, 1, 1, disabled ? 0.25f : 0.5f);
                var lab = NewText("Label", brt, LoadHeavyFont(), 24, DlgTextColor, TextAnchor.MiddleCenter);
                Stretch((RectTransform)lab.transform);
                lab.text = n > 0 ? $"{CategoryLabel[i]}\n{n}" : CategoryLabel[i];
                if (disabled) lab.color = DlgPlaceholderColor;
                if (!disabled)
                {
                    var b = btn.AddComponent<Button>();
                    b.targetGraphic = bimg;
                    string picked = cat;
                    b.onClick.AddListener(() => SelectCategory(picked));
                }
                dlgCategory[cat] = (brt, bimg, lab);
            }
        }

        /// <summary>分类条数：CG 侧只有单人（chars[] 全集），其余分类无 CG 数据恒 0。</summary>
        int CategoryCount(string cat)
        {
            switch (cat)
            {
                case CategoryAll:
                case CategorySolo: return chars.Count;
                default: return 0;
            }
        }

        /// <summary>切分类（弹窗节 / 冒烟直调）。灰禁分类与"当前已是该分类"直接忽略。</summary>
        public void SelectCategory(string cat)
        {
            if (string.IsNullOrEmpty(cat)) cat = CategoryAll;
            if (Array.IndexOf(CategoryDisabled, cat) >= 0 || cat == activeCategory) return;
            activeCategory = cat;
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            // 分类在 CG 侧是结构性的（全部 ≡ 单人，其余无数据）→ 结果集恒不变，
            // 只走 Refresh(false) 保持选中卡/网格口径统一，不白重建 26 张条带缩略图。
            Refresh(false);
        }

        // 图标节（职业/属性）：横条 + 5 枚菱形图标按钮等距排布
        void BuildIconSection(string name, string label, float yTop, List<DlgToggle> sink,
            float iconSize, Func<int, string> texKey, Func<int, int> valueOf, Action<int> onPick)
        {
            SectionBar(name, label, yTop);
            var row = new GameObject("Row_" + name, typeof(RectTransform));
            row.transform.SetParent(popupPanel, false);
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
                var tex = LoadTex("gallery/ui/" + texKey(i) + ".png");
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
            Refresh(true);
        }

        void ResetFilters()
        {
            activeElement = activeRarity = activeKind = 0;
            activeCategory = CategoryAll;        // 分类一并回「全部」（同 CgCharaGridUi.ResetFilters）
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

        // 选中态：图标 全色+放大1.12 vs 灰暗缩小；稀有度按钮再加底板深浅（N 恒灰、不可点）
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
            // 分类按钮：选中 = 金色底 + 放大，未选 = 白底半透明，灰禁 = 底板 ×0.25 且永不选中
            //（2026-11-29，与 CgCharaGridUi.UpdateDlgStates 分类节同款）
            foreach (var kv in dlgCategory)
            {
                bool dis = Array.IndexOf(CategoryDisabled, kv.Key) >= 0;
                bool sel = !dis && kv.Key == activeCategory;
                if (kv.Value.bg != null)
                    kv.Value.bg.color = sel ? new Color(1f, 0.92f, 0.62f, 0.95f)
                        : new Color(1, 1, 1, dis ? 0.25f : 0.5f);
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

        // 入口按钮显示当前生效的筛选数（搜索有词 + 三组各计 1 + 分类非「全部」计 1）
        void UpdateFilterBtnLabel()
        {
            if (filterBtnLabel == null) return;
            int n = 0;
            if (activeElement != 0) n++;
            if (activeRarity != 0) n++;
            if (activeKind != 0) n++;
            if (activeCategory != CategoryAll) n++;
            if (!string.IsNullOrEmpty(query)) n++;
            filterBtnLabel.text = n > 0 ? $"筛选与搜索（{n}）" : "筛选与搜索";
        }

        // gallery/ui/<key>.png → 带边距 Sprite（9-slice；ui.json 的 borders，LoadDlgBorders 已载入）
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

        // ================================================================ 数据筛选

        static string Norm(string s) => (s ?? "").ToLowerInvariant()
            .Replace(" ", "").Replace("\u3000", "").Replace("\t", "");

        List<CharEntry> FilteredChars()
        {
            // 分类：全部 ≡ 单人（本类数据源 chars[] 全是单人）。灰禁分类点不到，若外部直调
            // 设成别的值 → 空集（该分类在 CG 侧没有数据，用户口径"取不到值"）。
            if (activeCategory != CategoryAll && activeCategory != CategorySolo)
                return new List<CharEntry>();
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

        List<CgEntry> GridCgs(CharEntry c)
        {
            string q = Norm(query);
            if (q.Length == 0) return c.cgs;
            if (Norm(c.name).Contains(q) || Norm(c.shortName).Contains(q) || Norm(c.jp).Contains(q)
                || Norm(c.rarityLabel).Contains(q) || Norm(c.elementLabel).Contains(q) || Norm(c.kindLabel).Contains(q))
                return c.cgs;
            return c.cgs.Where(cg => CgMatch(cg, q)).ToList();
        }

        // ================================================================ 刷新

        void Refresh(bool rebuildStrip)
        {
            var vis = FilteredChars();
            /* 【2026-12-01】「从角色鉴赏跳过来」的选中请求：Open() 在 Play 模式是分帧协程，
             * 调用方紧接着的 Select(id) 会早于 BuildStrip/Refresh 落地 → 被这里的
             * "selectedId 不在 vis 就回第一张"覆盖掉。所以跳转改走 OpenAtCharacter(id)，
             * 把目标 id 挂到 pendingSelectId，由**第一次 Refresh** 消费（无论落到哪条分帧路径）。 */
            if (pendingSelectId > 0)
            {
                if (vis.Any(c => c.id == pendingSelectId)) selectedId = pendingSelectId;
                pendingSelectId = -1;
            }
            if (selectedId < 0 || !vis.Any(c => c.id == selectedId))
                selectedId = vis.Count > 0 ? vis[0].id : -1;
            if (rebuildStrip) BuildStrip(vis);
            UpdateBgSize();
            BuildGrid();
        }

        /// <summary>待消费的跳转选中（见 Refresh 注释）。</summary>
        int pendingSelectId = -1;

        /// <summary>从角色鉴赏跳进来：打开图鉴并定位到该角色（分帧 Open 也生效）。
        /// 跳转语义 = "找到这个角色就选中"，所以先把筛选/搜索清回全量
        /// （用户上一次在图鉴里筛过某项时，目标角色可能不在 FilteredChars 里 →
        /// pending 会被 Refresh 的"不在 vis 就回第一张"吞掉，看起来像跳错人）。</summary>
        public void OpenAtCharacter(int id)
        {
            if (id > 0) pendingSelectId = id;
            if (!Visible && popupRoot != null) ResetFilters();   // 已打开（首段同步置好状态后）不再动筛选
            Open();
        }

        /// <summary>冒烟：待消费的跳转选中（-1 = 无）。</summary>
        public int PendingSelectForTest => pendingSelectId;

        void BuildStrip(List<CharEntry> vis)
        {
            if (stripContent == null) return;
            for (int i = stripContent.childCount - 1; i >= 0; i--)
            {
                var go = stripContent.GetChild(i).gameObject;
                go.SetActive(false);
                DestroyNow(go);
            }
            stripCards.Clear();
            stripPics.Clear();
            stripPortrait.Clear();
            // 队列里的 id 属于上一批过滤结果，重建时一并丢掉（贴图缓存保留，命中即秒出）
            thumbQueue.Clear();
            thumbQueued.Clear();
            stripQueueIdle = true;
            stripVis = vis;
            stripLastFirst = -1;
            stripScrollAnchor = -1;   // 显式复位：同步直通路径不走 EnsureStripWindow，别留旧锚点
            bool sync = SyncStripLoad;
            foreach (var c in vis)
            {
                var card = Panel("C_" + c.id, stripContent, new Color(0.05f, 0.045f, 0.06f, 1f));
                var rt = (RectTransform)card.transform;
                // 卡尺寸：游戏回想界面 prefab 真值 242×710（MemberSample.Background）
                // × 720/242×(242/242)…即 k=0.562 → 136×400；卡距 137（游戏渲染几乎无缝）
                rt.sizeDelta = new Vector2(136, 400);
                var btn = card.AddComponent<Button>();
                var bg = card.GetComponent<Image>();
                btn.targetGraphic = bg;
                int id = c.id;
                btn.onClick.AddListener(() => Select(id));

                // 立绘满铺整卡（游戏卡无卡内文字，名字在条带下方）
                var imgGo = new GameObject("Pic", typeof(RectTransform), typeof(RawImage));
                imgGo.transform.SetParent(rt, false);
                var irt = (RectTransform)imgGo.transform;
                Stretch(irt);
                var raw = imgGo.GetComponent<RawImage>();
                raw.raycastTarget = false;
                stripPics[id] = raw;
                stripPortrait[id] = c.portrait;
                var tex = sync ? LoadThumbNow(id) : CachedThumb(id);
                if (tex != null) raw.texture = tex;
                else raw.color = StripPlaceholder;

                // 属性竖线（复刻游戏：缩略图左缘全高一道属性色竖线，色 = 游戏属性图标主色；
                // 游戏实测 火#DA582E 暗#AC77DA，取图标主色略深，方向一致）
                if (ElementColor(c.element) is Color ecol)
                {
                    var lineGo = new GameObject("ElemLine", typeof(RectTransform), typeof(Image));
                    lineGo.transform.SetParent(rt, false);
                    var lrt = (RectTransform)lineGo.transform;
                    lrt.anchorMin = new Vector2(0, 0); lrt.anchorMax = new Vector2(0, 1);
                    lrt.pivot = new Vector2(0, 0.5f); lrt.sizeDelta = new Vector2(5, 0);
                    lrt.anchoredPosition = Vector2.zero;
                    var limg = lineGo.GetComponent<Image>();
                    limg.color = ecol;
                    limg.raycastTarget = false;
                }

                // 职业 = 游戏解包图标（UIicon_008..012），左上角、左缘悬出 4px
                // （prefab IconClass 100×100 @(-78,305) → ×0.562 = 56，中心距左缘 24）
                var kindTex = LoadTex(KindSpritePath(c.kind));
                if (kindTex != null)
                {
                    var kgo = new GameObject("KindIcon", typeof(RectTransform), typeof(RawImage));
                    kgo.transform.SetParent(rt, false);
                    var krt = (RectTransform)kgo.transform;
                    krt.anchorMin = new Vector2(0, 1); krt.anchorMax = new Vector2(0, 1);
                    krt.pivot = new Vector2(0, 1); krt.anchoredPosition = new Vector2(-4, 0);
                    krt.sizeDelta = new Vector2(56, 56);
                    var kraw = kgo.GetComponent<RawImage>();
                    kraw.texture = kindTex;
                    kraw.raycastTarget = false;
                }

                // 稀有度 = 游戏解包字样（UIicon_055b/a/055 = R/SR/SSR），右下角
                // （prefab RareWord 78×40 @(+76,-328)，右边距/底距 ≈ 3.4/4）
                var rareTex = LoadTex(RaritySpritePath(c.rarity));
                if (rareTex != null)
                {
                    var rgo = new GameObject("RareWord", typeof(RectTransform), typeof(RawImage));
                    rgo.transform.SetParent(rt, false);
                    var rrt2 = (RectTransform)rgo.transform;
                    rrt2.anchorMin = new Vector2(1, 0); rrt2.anchorMax = new Vector2(1, 0);
                    rrt2.pivot = new Vector2(1, 0); rrt2.anchoredPosition = new Vector2(-3, 4);
                    rrt2.sizeDelta = FitSize(rareTex, 23f);
                    var rraw = rgo.GetComponent<RawImage>();
                    rraw.texture = rareTex;
                    rraw.raycastTarget = false;
                }

                stripCards[id] = bg;
            }
            if (stripContent.childCount > 0)
                LayoutRebuilder.ForceRebuildLayoutImmediate(stripContent);
            UpdateStripSelection();
            ScrollToSelected();
            UpdateSelName();
            // 同步直通（edit-mode 冒烟/截图）已在上面解完全部；运行时只排「选中卡周围 25 张」，
            // 其余等滚动预取（见 EnsureStripWindow）。
            if (!sync) EnsureStripWindow(FirstVisibleStripIndex(), resetAnchor: true);
        }

        // ================================================================ P1 缩略图分批装载

        /// <summary>同步直通：edit-mode（无 PlayerLoop）/ 冒烟 / 截图，行为与旧实现一字不差；
        /// ForceStripAsync 可在 edit-mode 下强制走异步窗口路径供冒烟手动泵。</summary>
        bool SyncStripLoad => ForceStripSync || (!Application.isPlaying && !ForceStripAsync);

        Texture2D CachedThumb(int id)
        {
            return thumbStore != null ? thumbStore.TryGet(id) : null;
        }

        /// <summary>解码一张缩略图（命中共享仓库直接返回；缺失记入仓库 missing，不再重试）。</summary>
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
        /// 保证「首可见卡 −1 起 25 张」能出图，并在滚过 15 张后向前补一批；
        /// 保留集 = 窗口 25 + 前向 15（正好等于驻留上限 40），窗口内的贴图永不释放。
        /// </summary>
        void EnsureStripWindow(int first, bool resetAnchor = false)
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
            int start = Mathf.Max(0, first - 1);
            int end = Mathf.Min(total - 1, start + StripWarmCount - 1);
            for (int i = start; i <= end; i++) { QueueThumb(stripVis[i]); keep.Add(stripVis[i].id); }

            // 预取段：始终并入保留集（否则下一帧 keep 只装窗口 → 刚预取的 15 张被 LRU 淘汰、
            // 滚到那里又要重解一遍，等于白做）；真正入队只在「滚过 15 张」那一刻。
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

        /// <summary>驻留上限：把本类保留集登记给共享仓库，再按「各持有者并集」淘汰，
        /// 被淘汰的卡上 RawImage 退回占位色（回滚滚动时会重新入队）。</summary>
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
            for (int i = 0; i < evicted.Count; i++) ResetCardPic(evicted[i]);
        }

        /// <summary>贴图已被仓库淘汰：RawImage 不能持有失效引用，退回占位色。</summary>
        void ResetCardPic(int id)
        {
            if (stripPics.TryGetValue(id, out var raw) && raw != null)
            {
                raw.texture = null;
                raw.color = StripPlaceholder;
            }
        }

        /// <summary>按毫秒预算解码队列里的若干张；返回本帧解码张数（0 = 队列空）。
        /// 每解一张就查一次驻留上限 —— 否则「停止滚动、队列还在消化」时只泵不 Trim，
        /// 驻留会冲到窗口 25 + 前向 15 之外（用户口径：同一时刻最多 40 张）。</summary>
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

        /// <summary>首可见卡序号（按 ScrollRect 归一化位置换算，不依赖每帧布局尺寸）。</summary>
        int FirstVisibleStripIndex()
        {
            if (stripVis == null || stripVis.Count == 0) return 0;
            int total = stripVis.Count;
            float viewW = stripScroll != null && stripScroll.viewport != null
                ? stripScroll.viewport.rect.width : 720f;
            int visible = Mathf.Max(1, Mathf.CeilToInt(viewW / (StripCardW + StripCardGap)));
            int maxFirst = Mathf.Max(0, total - visible);
            float norm = stripScroll != null ? Mathf.Clamp01(stripScroll.horizontalNormalizedPosition) : 0f;
            return Mathf.Clamp(Mathf.RoundToInt(norm * maxFirst), 0, Mathf.Max(0, total - 1));
        }

        // 名字带：只显示当前选中角色（最多一个）
        void UpdateSelName()
        {
            if (selNameText == null) return;
            selNameText.text = selectedId >= 0 && byId.TryGetValue(selectedId, out var c)
                ? (string.IsNullOrEmpty(c.name) ? c.shortName : c.name)
                : "";
        }

        Font LoadGameFont()
        {
            // 游戏唯一 CJK 动态字体（font_assets_all bundle 解包，工程内 Resources）
            if (gameFont == null) gameFont = CgPlayerBootstrap.LoadDialogueFont();
            return gameFont != null ? gameFont : font;
        }

        // 名字带/弹窗：思源宋体 CN Heavy（Source Han Serif CN Heavy，工程内 Resources/Fonts）。
        // 游戏自带只有 NotoSansCJKtc-Medium 一档，Heavy 是外加资源；缺失退回游戏字体。
        // （2026-11-08 用户指正：是宋体不是黑体——游戏 UI_FilterSort 弹窗即宋体版式）
        Font LoadHeavyFont()
        {
            if (heavyFont == null) heavyFont = Resources.Load<Font>("Fonts/SourceHanSerifCN-Heavy");
            return heavyFont != null ? heavyFont : LoadGameFont();
        }

        // 背景：魔王寝室（bg0009）。gallery/bg/ 是图鉴随包资产（webPublic / playerdata 各一份），
        // 兜底 avgbg/bg0009.png（playerdata 的 op9 背景全集，export_unity.py 产物）。
        Texture2D LoadBgTexture()
            => LoadTex("gallery/bg/bg0009.png") ?? LoadTex("avgbg/bg0009.png");

        // 背景 cover 缩放：等比放大盖满根画布、居中裁边（RawImage 无 preserveAspect，自己算）。
        // 画布 match-height，设计空间里只有宽度会变 → 跟着主区宽度 watcher 重算即可。
        void UpdateBgSize()
        {
            if (bgImage == null || bgRect == null || bgImage.texture == null) return;
            var prt = bgRect.parent as RectTransform;
            if (prt == null) return;
            float w = prt.rect.width, h = prt.rect.height;
            if (w <= 1f || h <= 1f) return;
            float tw = bgImage.texture.width, th = bgImage.texture.height;
            float s = Mathf.Max(w / tw, h / th);
            bgRect.anchorMin = new Vector2(0.5f, 0.5f);
            bgRect.anchorMax = new Vector2(0.5f, 0.5f);
            bgRect.pivot = new Vector2(0.5f, 0.5f);
            bgRect.sizeDelta = new Vector2(tw * s, th * s);
            bgRect.anchoredPosition = Vector2.zero;
        }

        static Color RarityColor(int rarity)
        {
            switch (rarity)
            {
                case 1: return new Color(0.22f, 0.40f, 0.24f, 0.55f);   // R 绿
                case 2: return new Color(0.20f, 0.32f, 0.52f, 0.60f);   // SR 蓝
                case 3: return new Color(0.48f, 0.38f, 0.16f, 0.62f);   // SSR 金
                default: return new Color(1, 1, 1, 0.035f);
            }
        }

        // ---- 角色卡属性图形（游戏真值，work/tools/export_gallery_ui.py 提取与采样） ----

        // 属性色 = uis.bundle 属性图标 UIicon_013..017（火/水/风/光/暗）饱和像素主色
        static readonly Dictionary<int, Color> ElementColors = new Dictionary<int, Color>
        {
            { 1, new Color32(0xBE, 0x42, 0x30, 0xFF) },   // 火 #BE4230
            { 2, new Color32(0x2F, 0x7B, 0xB4, 0xFF) },   // 水 #2F7BB4
            { 3, new Color32(0x3B, 0x94, 0x58, 0xFF) },   // 风 #3B9458
            { 4, new Color32(0xB7, 0x7F, 0x49, 0xFF) },   // 光 #B77F49
            { 5, new Color32(0x7B, 0x4A, 0xB8, 0xFF) },   // 暗 #7B4AB8
        };

        static Color? ElementColor(int element)
            => ElementColors.TryGetValue(element, out var c) ? c : (Color?)null;

        // 稀有度字样：UI_FilterSort rare_1/2/3 → UIicon_055b/055a/055（N 不进图鉴）
        static string RaritySpritePath(int rarity)
        {
            switch (rarity)
            {
                case 1: return "gallery/ui/rare_r.png";
                case 2: return "gallery/ui/rare_sr.png";
                case 3: return "gallery/ui/rare_ssr.png";
                default: return null;
            }
        }

        // 职业图标：UI_FilterSort Class Icon1..5 → UIicon_008..012（ECharKind 1..5）
        static string KindSpritePath(int kind)
            => kind >= 1 && kind <= 5 ? $"gallery/ui/kind_{kind}.png" : null;

        // 按目标高算 RawImage 尺寸（保持纹理纵横比；RawImage 无 preserveAspect）
        static Vector2 FitSize(Texture2D tex, float height)
        {
            if (tex == null || tex.height <= 0) return new Vector2(height, height);
            return new Vector2(height * tex.width / tex.height, height);
        }

        void UpdateStripSelection()
        {
            foreach (var kv in stripCards)
            {
                var c = byId.TryGetValue(kv.Key, out var e) ? e : null;
                bool sel = kv.Key == selectedId;
                kv.Value.color = sel ? new Color(0.42f, 0.70f, 0.92f, 0.45f)
                    : (c != null ? RarityColor(c.rarity) : new Color(1, 1, 1, 0.035f));
            }
        }

        void ScrollToSelected()
        {
            if (stripScroll == null || stripContent == null) return;
            Canvas.ForceUpdateCanvases();
            /* 分母必须是“过滤后的角色总数”。旧实现 foreach 找到选中项就 break，
             * n 只数到选中项本身：idx=1 时 1/(1-1) → ∞/Clamp=1，idx>1 时 idx/(idx)=1，
             * 所以除了首位，任意角色都被归一化成“最右”。 */
            var vis = FilteredChars();
            int idx = vis.FindIndex(c => c.id == selectedId);
            if (idx < 0 || vis.Count <= 1) return;
            stripScroll.horizontalNormalizedPosition = Mathf.Clamp01((float)idx / (vis.Count - 1));
        }

        void BuildGrid()
        {
            if (gridContent == null) return;
            grid.padding.top = 12;   // 视觉居中会在尾部改写，先复位（见 CenterGridIfNeeded）
            for (int i = gridContent.childCount - 1; i >= 0; i--)
            {
                var go = gridContent.GetChild(i).gameObject;
                go.SetActive(false);
                DestroyNow(go);
            }
            CharEntry c = selectedId >= 0 && byId.TryGetValue(selectedId, out var ce) ? ce : null;
            if (c == null)
            {
                charNameText.text = "选择角色";
                charMetaText.text = "";
                emptyText.gameObject.SetActive(true);
                emptyText.text = "没有匹配的角色";
                return;
            }
            var shown = GridCgs(c);
            charNameText.text = c.name;
            var bits = string.Join(" · ", new[] { c.rarityLabel, c.elementLabel, c.kindLabel }
                .Where(x => !string.IsNullOrEmpty(x)));
            charMetaText.text = (query.Length > 0 && shown.Count != c.cgs.Count)
                ? $"{bits} · {shown.Count}/{c.cgs.Count} 个 CG"
                : $"{bits} · {c.cgs.Count} 个 CG";
            bool empty = shown.Count == 0;
            emptyText.gameObject.SetActive(empty);
            emptyText.text = "没有匹配的 CG";

            float mainW = mainRect.rect.width > 0 ? mainRect.rect.width : 720f;
            float cellW = Mathf.Min(900f, mainW - 32f);
            float imgH = cellW / 4f;
            // 卡高 = 预览图 + 标题下半外露(18) + 底距(10)：标题一半压在预览图上、一半在外
            float cellH = imgH + 28f;
            grid.cellSize = new Vector2(cellW, cellH);
            grid.constraintCount = 1;

            // 游戏"调教房间"空位（build_gallery 槽位对账 cgpack 原生预览房间号）：
            // 剧本按房间号落位后，缺失的中间槽位（如第二房间只有道具奖励的角色的 h2）
            // 渲染空位占位卡——h2 标为空，h3 正常显示；首尾之外的空槽不渲染。
            for (int i = 0; i < shown.Count; i++)
            {
                if (i > 0)
                    for (int s = shown[i - 1].slot + 1; s < shown[i].slot; s++)
                        BuildGridEmptyCell(s, cellW, cellH);
                var cg = shown[i];
                var card = Panel("G_" + cg.script, gridContent, new Color(1, 1, 1, 0.04f));
                var rt = (RectTransform)card.transform;
                rt.sizeDelta = new Vector2(cellW, cellH);
                var btn = card.AddComponent<Button>();
                btn.targetGraphic = card.GetComponent<Image>();

                if (cg.previewNative)
                {
                    var imgGo = new GameObject("Pic", typeof(RectTransform), typeof(RawImage));
                    imgGo.transform.SetParent(rt, false);
                    var irt = (RectTransform)imgGo.transform;
                    irt.anchorMin = new Vector2(0, 1); irt.anchorMax = new Vector2(1, 1);
                    irt.pivot = new Vector2(0.5f, 1); irt.sizeDelta = new Vector2(-2, imgH); irt.anchoredPosition = new Vector2(0, -1);
                    var raw = imgGo.GetComponent<RawImage>();
                    raw.raycastTarget = false;
                    var tex = LoadTex(cg.preview);
                    if (tex != null) raw.texture = tex;
                    else
                    {
                        raw.color = new Color(0.13f, 0.12f, 0.15f);
                        var miss = NewText("NoPreview", irt, font, 16, new Color(0.55f, 0.52f, 0.60f), TextAnchor.MiddleCenter);
                        Stretch((RectTransform)miss.transform);
                        miss.text = "预览缺失";
                    }
                }
                else
                {
                    // 兜底：竖版渲染预览放在左侧，右侧标题/元信息
                    var imgGo = new GameObject("Pic", typeof(RectTransform), typeof(RawImage));
                    imgGo.transform.SetParent(rt, false);
                    var irt = (RectTransform)imgGo.transform;
                    irt.anchorMin = new Vector2(0, 0); irt.anchorMax = new Vector2(0, 1);
                    irt.pivot = new Vector2(0, 0.5f); irt.sizeDelta = new Vector2(92, -2); irt.anchoredPosition = new Vector2(1, 0);
                    var raw = imgGo.GetComponent<RawImage>();
                    raw.raycastTarget = false;
                    var tex = LoadTex(cg.preview);
                    if (tex != null) raw.texture = tex;
                    else raw.color = new Color(0.13f, 0.12f, 0.15f);
                }

                // 标题：右下角、字号 26（2026-11-08 用户要求 +2）、一半压住预览图一半露在外（对齐游戏回想列表样式），
                // 黑描边保证图上可读；剧本编号/句数/共演说明已去除（2026-11-07 用户要求）
                var tt = NewText("Title", rt, LoadGameFont(), 26, new Color(0.95f, 0.93f, 0.88f), TextAnchor.MiddleRight);
                var trt = (RectTransform)tt.transform;
                trt.anchorMin = new Vector2(0, 0); trt.anchorMax = new Vector2(1, 0);
                trt.pivot = new Vector2(0.5f, 0.5f);
                trt.sizeDelta = new Vector2(-26, 36);
                trt.anchoredPosition = new Vector2(0, cg.previewNative ? cellH - 1f - imgH : 22f);
                var toutline = tt.gameObject.AddComponent<Outline>();
                toutline.effectColor = new Color(0, 0, 0, 0.85f);
                toutline.effectDistance = new Vector2(1.5f, -1.5f);
                tt.text = string.IsNullOrEmpty(cg.title) ? cg.page : cg.title;
                tt.horizontalOverflow = HorizontalWrapMode.Wrap;

                // 灰色半透明底条（游戏原样 #302C2E @ 黑盒 ⇒ 半透明灰），贴文字宽度、与标题同中心
                var tbg = new GameObject("TitleBg", typeof(RectTransform), typeof(Image));
                tbg.transform.SetParent(rt, false);
                var brt = (RectTransform)tbg.transform;
                brt.anchorMin = new Vector2(1, 0); brt.anchorMax = new Vector2(1, 0);
                brt.pivot = new Vector2(1, 0.5f);
                brt.sizeDelta = new Vector2(tt.preferredWidth + 28f, 36f);   // 高随字号 26 调 36
                brt.anchoredPosition = new Vector2(-13, cg.previewNative ? cellH - 1f - imgH : 22f);
                var bimg = tbg.GetComponent<Image>();
                bimg.color = new Color(0.32f, 0.30f, 0.31f, 0.6f);
                bimg.raycastTarget = false;
                tbg.transform.SetSiblingIndex(tt.transform.GetSiblingIndex());   // 垫在标题下、预览图上

                string sid = cg.script;
                btn.onClick.AddListener(() => Play(sid));
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(gridContent);
            CenterGridIfNeeded();
            gridScroll.verticalNormalizedPosition = 1f;
        }

        // 网格内容不足一屏时上下均分留白（2026-11-08：修复"视觉中心空"——
        // 常见角色只有 3 个槽，卡片原先顶在一头，主区下半是大片空背景）。
        // 做法 = 加大 GridLayoutGroup 顶 padding 把内容推向视口垂直中央；
        // 内容超屏时不动（padding.top 已在 BuildGrid 开头复位为 12）。
        void CenterGridIfNeeded()
        {
            if (gridViewportRt == null || gridContent == null) return;
            float vh = gridViewportRt.rect.height;
            float contentH = gridContent.rect.height;
            if (vh <= 1f || contentH <= 0f) return;
            float childrenH = contentH - grid.padding.top - grid.padding.bottom;
            float free = vh - childrenH - grid.padding.bottom;
            if (free <= 48f) return;   // 内容基本占满（或超出），保持顶对齐可滚动
            grid.padding.top = Mathf.Max(12, (int)(free / 2f));
            LayoutRebuilder.ForceRebuildLayoutImmediate(gridContent);
        }

        void BuildGridEmptyCell(int slot, float cellW, float cellH)
        {
            var card = Panel("G_empty_" + slot, gridContent, new Color(1, 1, 1, 0.018f));
            var rt = (RectTransform)card.transform;
            rt.sizeDelta = new Vector2(cellW, cellH);
            var t = NewText("Empty", rt, font, 17, new Color(0.40f, 0.41f, 0.46f), TextAnchor.MiddleCenter);
            Stretch((RectTransform)t.transform);
            t.text = $"房间 {slot} · 空（无 CG 剧本）";
        }

        void Select(int id)
        {
            if (!byId.ContainsKey(id)) return;
            selectedId = id;
            UpdateStripSelection();
            UpdateSelName();
            /* 2026-11-22 需求：点选角色不再自动滚动/重定位条带，保持用户当前滚动位置
             * （打开/切筛选的初始定位仍由 BuildStrip 里的 ScrollToSelected 负责）。
             * 预取窗口照旧按视口排（点选的卡必然可见、落进窗口 25 张）；
             * 另按选中卡的索引直接入队兜底，不依赖滚动位置——超宽视口点最右可见卡
             * （可见卡数 > 25 时窗口盖不到）、或程序化选人（不滚动）时，选中卡也不会
             * 停在占位色白块。 */
            if (!SyncStripLoad)
            {
                EnsureStripWindow(FirstVisibleStripIndex(), resetAnchor: true);
                int selIdx = stripVis != null ? stripVis.FindIndex(c => c.id == id) : -1;
                if (selIdx >= 0) QueueThumb(stripVis[selIdx]);
            }
            BuildGrid();
        }

        Coroutine playRoutine;
        public bool IsPreloading => playRoutine != null;

        /* 点击 CG 预览图 → 关闭图鉴 → 底部显示原版 loading（旋转图标 + LOADING）
         * → 分帧预载本剧本全部 op16 页 → 隐藏 loading → 才 StartScript 起播。
         * 资源装载被严格限定在「点击预览图之后、进入 CG 之前」这个窗口里，
         * 剧本播放期间 op16 只从 pageCache 取现成页面，不再有任何临时加载。
         *
         * edit-mode 冒烟（CgGallerySmoke）不走 PlayerLoop，协程永不推进 → 保留同步直通，
         * 断言 play-closes-gallery / play-script-id 保持不变。Headless 同理。 */
        void Play(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return;
            /* F5「CG自动播放」：图鉴卡片点击是「选好剧本」的主入口 —— 置一次性 pending，
             * 由 runner.StartScript 消费一次（与 CgPlayerBootstrap.RequestScript 双入口互补：
             * 那边覆盖开场剧本 / R / N / B，这边覆盖点击预览图）。
             * boot == null 的 edit-mode 冒烟装配、无头会话、图鉴浏览都不置位。 */
            if (runner != null && boot != null && boot.AutoPlayOnStart && !runner.Headless)
                runner.PendingAutoStart = true;
            Debug.Log("[TKFM] [gallery] play savg" + sid);
            if (!Application.isPlaying || boot == null || boot.Headless || boot.Loading == null)
            {
                Close();
                if (boot != null) boot.ScriptId = sid;
                runner?.StartScript(sid, true);
                return;
            }
            if (playRoutine != null) StopCoroutine(playRoutine);   // 连点：只认最后一次
            playRoutine = StartCoroutine(PlayRoutine(sid));
        }

        IEnumerator PlayRoutine(string sid)
        {
            Close();
            boot.ScriptId = sid;
            var loading = boot.Loading;
            loading.Show();
            /* 起手先让 Y 轴翻转展开一段再开始阻塞式装载：否则点击后第一帧几乎没动，
             * 紧接着 bundle 反序列化会把画面冻住 0.5~2s，观感仍然像「没在转」。 */
            const float SpinInSeconds = 0.18f;
            while (loading.Visible && loading.ShownFor < SpinInSeconds) yield return null;

            // 手动迭代 IEnumerator（不依赖 yield return IEnumerator 的调度语义）。
            // PrepareScript 每页之间 yield 一帧，图标才有机会转。
            var it = runner.PrepareScript(sid);
            while (true)
            {
                bool more;
                try { more = it.MoveNext(); }
                catch (Exception e)
                {
                    Debug.LogWarning("[TKFM] [gallery] 预载异常: " + e);
                    break;                           // 仍要隐藏 loading 并起播，由 StartScript 降级
                }
                if (!more) break;
                yield return it.Current;
            }

            /* 资源全命中缓存时预载可能只花两三帧，loading 一闪而过、图标看不出在转。
             * 补足最短显示 0.55s（纯逐帧等待，不做任何加载），保证至少转过 1/3 圈且流畅。 */
            const float MinLoadingSeconds = 0.55f;
            while (loading.Visible && loading.ShownFor < MinLoadingSeconds) yield return null;

            // StartScript 自己的同步开场（读剧本、粒子/角色 bundle、initBg、initBgm）
            // 也属于「进入 CG 之前」，loading 要一直盖到它返回；
            // 之后剧本已起播，op16 只会命中预载缓存，播放全程不再加载资源。
            runner.StartScript(sid, true);
            loading.Hide();
            playRoutine = null;
        }

        // ================================================================ 开关/暂停

        /* 【2026-11-15 二修：把 Open 的长加载真正分帧，否则 loading 根本不会显示】
         * 引擎事实（验收审查指出的功能缺陷）：
         *   ① CgLoadingUi 的 scope 计时靠 Update() 每帧喂 Time.unscaledDeltaTime —— 单个同步
         *      阻塞帧里没有第二次 Update()，TickScope 推不动；
         *   ② SetActive(true) 要等帧尾渲染才上屏，Show+Hide 挤在一帧 = 永远看不见；
         *   ③ 阻塞帧的「下一帧」Update 会拿到该帧的墙钟大 delta（0.5~2s，正是 AdvanceSpin
         *      要钳 0.05 的那个大 dt）→ 这才是 TickScope 跨过 0.3s 阈值、Show 的时机。
         * 旧实现把 ReleaseForGallery + Refresh(true) 压在一帧、BeginScope/EndScope 同帧收尾，
         * 于是这三处最主要落点的长加载期间 loading 一律不显示。
         * 修法 = 照 PlayRoutine 起协程，用 yield return null 把重活摊到多帧：
         *   BeginScope → [首段：状态 + ReleaseForGallery] → yield×N → Refresh(true) → yield → EndScope。
         * 状态（root.SetActive/Visible/Paused/AudioListener.pause）在首段同步置好（StartCoroutine
         * 会把协程体执行到第一个 yield），不把图鉴变成"异步半初始化"；只把重活分帧。
         * 0.3s 阈值仍生效：分帧后短加载累计不到阈值 → 全程不闪；长加载的某个阻塞帧让下一帧
         * Update 一次跨阈值 → Show，且 Show 之后必有帧尾渲染才轮到 Hide（≥2 帧可见）。
         * edit-mode（!Application.isPlaying / boot==null / 无 Loading）走同步直通路：手动泵同一个
         * 迭代器到结束（yield null 被忽略），CgGallerySmoke 的立即断言与旧行为一字不变。 */
        Coroutine openRoutine;
        CgLoadingUi.Scope openScope;
        bool openScopeActive;

        // 冒烟/诊断只读钩子（不依赖 PlayerLoop；ForceAsyncOpen 是 edit-mode 注入开关）
        public bool ForceAsyncOpen;
        public bool LastOpenWasAsync { get; private set; }        // 上次 Open 是否「判定」该走分帧路径
        public bool LastOpenUsedCoroutine { get; private set; }   // 上次 Open 是否真的 StartCoroutine（仅 Play）
        public bool LastOpenDone { get; private set; }            // 上次 Open 的迭代器是否跑完
        public int LastOpenFrameYields { get; private set; }      // 上次 Open 迭代器的 yield return null 个数

        public void Open()
        {
            if (root == null || chars.Count == 0) return;
            if (Visible) return;   // 状态在首段同步置好 → 连点/重复 Open 直接挡掉，不会并发 Refresh
            var loading = Application.isPlaying && boot != null && !boot.Headless ? boot.Loading : null;
            // 运行时且确有 Loading → 分帧协程；ForceAsyncOpen 供 edit-mode 冒烟模拟该「判定」
            bool async = loading != null || ForceAsyncOpen;
            LastOpenWasAsync = async;
            LastOpenUsedCoroutine = false;
            LastOpenDone = false;
            LastOpenFrameYields = 0;

            if (!Application.isPlaying || !async)
            {
                // edit-mode / 无 Loading：手动泵同一个迭代器到结束（yield null 被忽略 → 全同步）。
                // 绝不 StartCoroutine（编辑态没有 PlayerLoop，起了也不会推进）。
                PumpOpenSteps(OpenScoped(loading));
                return;
            }

            // 真机 / Play：由 PlayerLoop 分帧驱动（不改 Bootstrap，直接用 boot.Loading 公有属性）
            if (openRoutine != null) StopCoroutine(openRoutine);
            EndOpenScope();                         // 收掉上一次被中断协程可能悬挂的 scope
            LastOpenUsedCoroutine = true;
            openRoutine = StartCoroutine(OpenScoped(loading));
        }

        // Open 的全部步骤写成迭代器：yield return null = 运行时分帧点 / 同步直通时被忽略。
        const int OpenPreFrames = 2;    // ReleaseForGallery 之后、Refresh 之前的分帧数
        const int OpenSettleFrames = 3; // Refresh 之后的沉降帧数（保证 Show 上屏 ≥2 帧才 Hide）

        // 重活步骤（纯迭代器，不含 try/finally）。拆出这两层是为了让 scope 收尾放在
        // finally 里、而 finally 块本身不含 yield（C# 允许「try 里 yield + finally」，
        // 但不允许「finally 里 yield」；拆开后异常/早退都能 EndScope，结构最清晰）。
        IEnumerator OpenSteps(CgLoadingUi loading)
        {
            // ---- 首段（StartCoroutine 调用帧同步执行到第一个 yield）：状态先置好 + 重活 1
            /* 【F1】图鉴加载时的批量清理：只在**没有播放态**时做（播放结束/跳过/启动）。
             * 播放中按 G/Esc 打开图鉴仍保持"暂停可恢复"的旧语义：页面实例和 pngCache
             * 都留给 Close() 后继续播放；此时清场会破坏恢复。 */
            if (runner != null && !runner.IsPlaybackActive) runner.ReleaseForGallery();
            runner?.SetFastForward(false);
            if (runner != null) runner.Paused = true;
            AudioListener.pause = true;
            root.SetActive(true);
            Visible = true;
            lastMainWidth = -1f;

            // ① ReleaseForGallery 是同步阻塞帧：它的墙钟耗时体现在「下一帧」的
            //    unscaledDeltaTime 上 → 那一帧 CgLoadingUi.Update() 的 TickScope 一次跨过 0.3s
            //    → Show()，并在该帧尾渲染上屏。这里先垫 2 帧，让 Show 确实画出来再进 Refresh。
            for (int i = 0; i < OpenPreFrames; i++)
            {
                LastOpenFrameYields++;
                yield return null;
            }

            Refresh(true);       // ---- 重活 2：重建角色条卡壳 + 选中角色的 CG 网格（贴图分批，见 P1）

            // P1：首批 25 张缩略图在 loading 覆盖下解完（上限 ~1.2 s / 40 帧），
            // 之后剩余窗口由 Update 继续补 —— 不再出现「整屏空卡 + 没有匹配的角色」的十几秒空窗。
            if (!SyncStripLoad)
            {
                int frames = 0;
                float until = Time.realtimeSinceStartup + StripOpenWaitMs / 1000f;
                while (thumbQueue.Count > 0 && frames < StripOpenWaitFrames
                       && Time.realtimeSinceStartup < until)
                {
                    PumpStripLoad(6f);
                    LastOpenFrameYields++;
                    frames++;
                    yield return null;
                }
            }

            // ② 若阈值直到 Refresh 这个阻塞帧之后的下一帧才跨过，Show 会在这里的某一帧
            //    触发；沉降帧保证 Show 之后至少还有 ≥2 次帧尾渲染，loading 才轮到 Hide。
            for (int i = 0; i < OpenSettleFrames; i++)
            {
                LastOpenFrameYields++;
                yield return null;
            }

            UpdateFilterBtnLabel();
            Debug.Log("[TKFM] [gallery] open");
        }

        // 外层包裹迭代器：try/finally 包住「手动泵 OpenSteps」（finally 里不含 yield，合法）。
        // 这样异常与早退都能 EndScope；yield return 透传 work.Current → 运行时由 PlayerLoop
        // 分帧、同步直通时被忽略。
        IEnumerator OpenScoped(CgLoadingUi loading)
        {
            if (loading != null && !openScopeActive)
            {
                openScope = loading.BeginScope();
                openScopeActive = true;
            }
            var work = OpenSteps(loading);
            try
            {
                while (work.MoveNext()) yield return work.Current;
            }
            finally
            {
                LastOpenDone = true;
                EndOpenScope();      // 最外层 EndScope 才 Hide（scopeOwnsVisible 语义）；绝不碰 PlayRoutine 的 Show
            }
        }

        // edit-mode 无 PlayerLoop：手动把迭代器泵到结束（yield return null 被忽略 → 全同步，finally 照跑）
        static void PumpOpenSteps(IEnumerator it)
        {
            while (it.MoveNext()) { }
        }

        // 幂等收尾：StopCoroutine 不保证跑迭代器 finally，故 Open/Close 都显式调用它防 Begin/End 失配
        void EndOpenScope()
        {
            if (openScopeActive)
            {
                openScopeActive = false;
                openScope.End();     // → CgLoadingUi.EndScope：引用计数归零才 Hide
                openScope = default(CgLoadingUi.Scope);
            }
            openRoutine = null;
        }

        public void Close()
        {
            if (!Visible) return;
            // 分帧 Open 协程未跑完就被 Esc 关闭：Stop 掉并收掉悬挂 scope
            // （StopCoroutine 不跑迭代器 finally，必须在这里显式 EndOpenScope 兜底）
            if (openRoutine != null) { StopCoroutine(openRoutine); openRoutine = null; }
            EndOpenScope();
            CloseFilterPopup();   // 弹窗挂canvas不挂root，关图鉴必须连带关（否则盖住播放画面）
            root.SetActive(false);
            Visible = false;
            if (runner != null) runner.Paused = false;
            AudioListener.pause = false;
            Debug.Log("[TKFM] [gallery] close");
        }

        public void Toggle()
        {
            if (Visible) Close(); else Open();
        }

        void Update()
        {
            if (!Visible) return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (IsFilterPopupOpen) { CloseFilterPopup(); return; }
                Close();
                return;
            }
            if (dirty && Time.unscaledTime >= rebuildAt)
            {
                dirty = false;
                Refresh(true);
            }
            // P1：滚动窗口 + 按帧预算补缩略图（每帧 4ms，滚动不卡顿）。
            // Open 协程未跑完时由它自己泵首批（6ms/帧），这里让路，避免同一帧双泵（10ms）。
            if (openRoutine == null)
            {
                if (stripVis != null && stripVis.Count > 0)
                {
                    int first = FirstVisibleStripIndex();
                    if (first != stripLastFirst) EnsureStripWindow(first);
                }
                if (!stripQueueIdle) PumpStripLoad(StripFrameBudgetMs);
            }
            if (mainRect != null && Mathf.Abs(mainRect.rect.width - lastMainWidth) > 2f)
            {
                lastMainWidth = mainRect.rect.width;
                UpdateBgSize();
                if (gridContent != null && gridContent.childCount > 0) BuildGrid();
            }
        }

        void OnDestroy()
        {
            foreach (var t in texCache.Values) if (t != null) Destroy(t);
            texCache.Clear();
            // 共享仓库里属于本页的保留集注销（贴图本身留给其他持有者/仓库淘汰）
            thumbStore?.Release(OwnerKey);
            thumbQueued.Clear(); thumbQueue.Clear();
            foreach (var s in spriteCache.Values) if (s != null) Destroy(s);
            spriteCache.Clear();
            if (canvasGo != null) Destroy(canvasGo);
        }

        static void DestroyNow(GameObject go)
        {
            if (Application.isPlaying) Destroy(go); else DestroyImmediate(go);
        }

        // ================================================================ 测试/诊断接口

        public int TotalCharacters => chars.Count;
        public int TotalSlots => chars.Sum(c => c.cgs.Count);
        public int UniqueCgs => chars.SelectMany(c => c.cgs).Select(c => c.script).Distinct().Count();
        public int StripCardCount => stripContent != null ? stripContent.childCount : 0;
        public int GridCardCount => gridContent != null ? gridContent.childCount : 0;
        public int SelectedCharacter => selectedId;
        public string SelectedCharacterName => selNameText != null ? selNameText.text : "";
        public Texture2D BackgroundTexture => bgImage != null ? bgImage.texture as Texture2D : null;
        public string SelNameFontName => selNameText != null && selNameText.font != null ? selNameText.font.name : "";
        public int PopupKindCount => dlgKind.Count;
        public int PopupPropCount => dlgProp.Count;
        public int PopupRareCount => dlgRare.Count;
        public int PopupCategoryCount => dlgCategory.Count;
        /// <summary>弹窗面板参考系尺寸（断言与角色图鉴同版式：660×1000）。</summary>
        public Vector2 PopupPanelSize => popupPanel != null ? popupPanel.sizeDelta : Vector2.zero;
        public string ActiveCategory => activeCategory;
        /// <summary>该分类按钮是否灰禁（冒烟断言：只禁 敌人/换装、双人、未归类）。</summary>
        public bool CategoryDisabledOf(string cat) =>
            Array.IndexOf(CategoryDisabled, cat ?? CategoryAll) >= 0;
        /// <summary>稀有度按钮是否灰禁（N = true：N 稀有度没有 CG）。</summary>
        public bool RarityDisabledOf(int value)
        {
            var t = dlgRare.Find(x => x.value == value);
            return t != null && t.disabled;
        }
        public string PopupSearchText => popupSearch != null ? popupSearch.text : null;
        public int LoadedTextureCount => texCache.Count(t => t.Value != null) + ThumbTexCount;
        // 注：自 2026-11-26 起贴图在共享仓库里，**按本页角色 id 集切片计数** ——
        // 直接报仓库总数会把角色图鉴解码的图也算进来，断言口径就变了。
        public int ThumbTexCount => stripPortrait.Keys.Count(id => thumbStore != null && thumbStore.Has(id));
        public int ThumbPending => thumbQueue.Count;
        public int StripCardsWithTexture => stripPics.Count(kv => kv.Value != null && kv.Value.texture != null);

        /// <summary>冒烟用：本页解析出的 gallery 数据根（跨界面复用断言取同一仓库实例）。</summary>
        public string DataRootForTest => galleryRoot;

        // ---- 页头只读钩子（2026-12-07：仅返回键保留页头统一样式，其余回退旧格局）
        public Vector2 BackButtonSize => backRect != null ? backRect.sizeDelta : Vector2.zero;
        public float BackCenterFromTop => backRect != null ? -backRect.anchoredPosition.y + backRect.rect.height * 0.5f : -1f;
        public float BackLeft => backRect != null ? backRect.anchoredPosition.x : 0f;

        /// <summary>冒烟用：条带首卡的角色 id（-1 = 空）。</summary>
        public int FirstStripCharIdForTest =>
            stripVis != null && stripVis.Count > 0 ? stripVis[0].id : -1;
        public int ActiveElement => activeElement;
        public int ActiveRarity => activeRarity;
        public int ActiveKind => activeKind;
        public string Query => query;

        public void SelectCharacter(int id) => Select(id);

        /// <summary>该角色在 CG 图鉴里是否有条目（gallery.json chars[]；角色鉴赏的
        /// 「跳 CG」入口用它决定显隐 —— N 卡/敌人/双人骨架没有 CG 剧本）。</summary>
        public bool HasCharacter(int id) => id > 0 && chars.Exists(c => c.id == id);

        /// <summary>冒烟专用：清空缩略图缓存（含“缺失”标记、队列与卡上引用），
        /// 用于断言分批路径真的在解码。
        /// 注意：贴图在共享仓库里，这里**只清本页角色 id 范围的贴图**——整仓清空会把
        /// 角色图鉴已经解码的图一并销毁（另一个持有者的状态不该被本页测试影响）。</summary>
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

        /// <summary>冒烟专用：把队列泵到空（或解到 max 张为止），返回解码张数。
        /// 运行时由 Update 按帧预算驱动，这里只给 edit-mode 的异步路径断言用。</summary>
        public int PumpStripForTest(int max = 1000)
        {
            int n = 0;
            while (thumbQueue.Count > 0 && n < max) n += PumpStripLoad(0f);   // 预算 0 = 每次只解 1 张
            return n;
        }

        /// <summary>冒烟专用：角色条当前归一化滚动位置（2026-11-22「选人不重定位」断言用）。</summary>
        public float StripNormalizedPos
            => stripScroll != null ? stripScroll.horizontalNormalizedPosition : -1f;

        /// <summary>冒烟专用：模拟把角色条滚到第 firstIndex 张卡为首可见。运行时是拖动改
        /// horizontalNormalizedPosition、Update 轮询 EnsureStripWindow；edit-mode 没有
        /// PlayerLoop，这里一步到位（镜像 Update 的滚动处理），返回实际生效的首可见序号。</summary>
        public int ScrollStripForTest(int firstIndex)
        {
            if (stripScroll == null || stripVis == null || stripVis.Count == 0) return -1;
            float viewW = stripScroll.viewport != null ? stripScroll.viewport.rect.width : 720f;
            int visible = Mathf.Max(1, Mathf.CeilToInt(viewW / (StripCardW + StripCardGap)));
            int maxFirst = Mathf.Max(0, stripVis.Count - visible);
            stripScroll.horizontalNormalizedPosition =
                maxFirst > 0 ? Mathf.Clamp01((float)firstIndex / maxFirst) : 0f;
            int first = FirstVisibleStripIndex();
            if (first != stripLastFirst) EnsureStripWindow(first);
            return first;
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
            if (!string.IsNullOrEmpty(category)) activeCategory = category;
            query = q ?? "";
            dirty = false;
            suppressSearchEvent = true;
            if (popupSearch != null) popupSearch.text = query;
            suppressSearchEvent = false;
            UpdateDlgStates();
            UpdateFilterBtnLabel();
            Refresh(true);
        }

        public void PlayScript(string sid) => Play(sid);

        /// <summary>冒烟用：弹窗各节在**面板局部空间**的包围盒（键 = 节点名）。
        /// 用来钉"新增分类节后面板够高：四节 + 底部按钮全在面板内、且互不重叠"。</summary>
        public Dictionary<string, Bounds> PopupSectionBounds()
        {
            var d = new Dictionary<string, Bounds>();
            if (popupPanel == null) return d;
            Canvas.ForceUpdateCanvases();
            d["Panel"] = new Bounds(popupPanel.rect.center, popupPanel.rect.size);
            foreach (var name in new[] { "Search", "Bar_Category", "Row_Category", "Bar_Kind", "Row_Kind",
                     "Bar_Prop", "Row_Prop", "Bar_Rare", "RareRow", "BtnReset", "BtnOk" })
            {
                var t = popupPanel.Find(name) as RectTransform;
                if (t == null) continue;
                d[name] = RectTransformUtility.CalculateRelativeRectTransformBounds(popupPanel, t);
            }
            return d;
        }

        public Dictionary<string, Rect> LayoutRects()
        {
            var d = new Dictionary<string, Rect>();
            Canvas.ForceUpdateCanvases();
            void Add(string k, RectTransform rt)
            {
                if (rt == null) return;
                var c = new Vector3[4];
                rt.GetWorldCorners(c);
                var a = RectTransformUtility.WorldToScreenPoint(null, c[0]);
                var b = RectTransformUtility.WorldToScreenPoint(null, c[2]);
                d[k] = Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            }
            Add("head", headRect);
            Add("back", backRect);
            Add("title", titleRect);
            Add("filterBtn", filterBtnRect);
            Add("main", mainRect);
            Add("strip", stripPanelRect);
            if (IsFilterPopupOpen)
            {
                Add("popup", popupPanel);
                Add("popupSearch", popupSearchRect);
            }
            if (gridContent != null && gridContent.childCount > 0)
                Add("gridCard0", (RectTransform)gridContent.GetChild(0));
            if (stripContent != null && stripContent.childCount > 0)
                Add("stripCard0", (RectTransform)stripContent.GetChild(0));
            return d;
        }

        // ================================================================ 资源/控件工具

        Texture2D LoadTex(string rel)
        {
            if (string.IsNullOrEmpty(rel) || galleryRoot == null) return null;
            if (texCache.TryGetValue(rel, out var cached)) return cached;
            string p = Path.Combine(galleryRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(p)) { texCache[rel] = null; return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p)))
            {
                Destroy(tex);
                texCache[rel] = null;
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            texCache[rel] = tex;
            return tex;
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
    }
}
