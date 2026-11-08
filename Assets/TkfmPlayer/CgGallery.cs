// CG 图鉴（Unity 侧）—— 对齐游戏内的三维筛选与原生 CG 预览
//
// 数据（web/Unity 共用 work/player/public/gallery.json）：
//   chars[]: id/name/short/portrait + rarity/element/kind（Character_C）
//            + cgs[] 槽位 1..3（前 3 个主角色剧本）
//   cgs[]:   script/page/preview/previewNative/title/lines/cast
//   filters: 属性/稀有度/职业取值表（N 稀有度 disabled：无 CG）
//
// 交互：底部角色条点击选中；上方 CG 宽卡（原生 cgs<id>_<slot> 512×128）点击播放；
// 搜索 + 属性/稀有度/职业三组筛选（AND，面板在角色条上方）。
// 关闭入口 = Esc 键 / 点击 CG 播放（2026-11-07 删除右上角返回按钮及其代码）。
// 角色卡（对齐游戏回想界面 2026-11-07 截图 + MemberSample prefab 真值 242×710→136×400）：
// 立绘满铺、职业图标左上（IconClass 100→56，左缘悬出）、稀有度字样右下（RareWord
// 78×40→44×23，游戏解包图形 gallery/ui/），左缘全高属性色竖线（UIicon_013..017 主色）；
// 星级不做（用户裁决）。卡内无文字，名字带只显示当前选中角色（游戏唯一 CJK 字体
// NotoSansCJKtc-Medium 48 号白字）。
//
// 2026-11-08 三处改版：① 加魔王寝室背景（op9 ChangeBgPic bg0009 = 凯萨的寝室，
// gallery/bg/bg0009.png，cover 等比盖满 + 45% 压暗层，缺失时退回原近黑底）；
// ② 名字带字体换思源黑体 Heavy（SourceHanSansCN-Heavy.otf，工程内 Resources——
// 游戏自带的 CJK 动态字体只有 Medium 一档）；③ 底部角色条/筛选整体上移
// BottomGap，屏幕底边露出一条背景，布局更均衡。
//
// 打开图鉴时暂停剧本（Runner.Paused + AudioListener.pause），关闭恢复。

using System;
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

        class Chip
        {
            public string group;
            public int value;
            public Button button;
            public Text text;
            public Image bg;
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
        // 底部露背景边距：角色条 + 筛选整体从屏幕底边上移这么多（2026-11-08 布局均衡）
        const float BottomGap = 48f;

        readonly List<CharEntry> chars = new List<CharEntry>();
        readonly Dictionary<int, CharEntry> byId = new Dictionary<int, CharEntry>();
        readonly Dictionary<string, List<FilterOption>> filters = new Dictionary<string, List<FilterOption>>();
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly List<Chip> chips = new List<Chip>();

        int selectedId = -1;
        int activeElement, activeRarity, activeKind;
        string query = "";
        bool dirty;
        float rebuildAt;
        float lastMainWidth = -1f;

        // UI
        GameObject canvasGo, root;
        RawImage bgImage;
        RectTransform bgRect;
        RectTransform mainRect, gridContent, stripContent;
        RectTransform headRect, titleRect, searchRect, filtersRect, stripPanelRect;
        ScrollRect gridScroll, stripScroll;
        GridLayoutGroup grid;
        Text charNameText, charMetaText, countText, emptyText;
        Text selNameText;
        InputField searchInput;
        readonly Dictionary<int, Image> stripCards = new Dictionary<int, Image>();

        public bool Visible { get; private set; }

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

            // ---- 顶部：标题 / 计数 / 搜索 / 关闭
            var head = Panel("Head", root.transform, new Color(0.09f, 0.08f, 0.11f, 0.98f));
            var hrt = (RectTransform)head.transform;
            headRect = hrt;
            hrt.anchorMin = new Vector2(0, 1); hrt.anchorMax = new Vector2(1, 1);
            hrt.pivot = new Vector2(0.5f, 1); hrt.sizeDelta = new Vector2(0, 76); hrt.anchoredPosition = Vector2.zero;

            var title = NewText("Title", hrt, font, 28, new Color(0.95f, 0.92f, 0.86f, 1f), TextAnchor.MiddleLeft);
            var trt = (RectTransform)title.transform;
            titleRect = trt;
            trt.anchorMin = new Vector2(0, 0.5f); trt.anchorMax = new Vector2(0, 0.5f);
            trt.pivot = new Vector2(0, 0.5f); trt.sizeDelta = new Vector2(200, 36); trt.anchoredPosition = new Vector2(24, 10);
            title.text = "CG 图鉴";
            countText = NewText("Count", hrt, font, 14, new Color(0.55f, 0.56f, 0.60f, 1f), TextAnchor.MiddleLeft);
            var crt = (RectTransform)countText.transform;
            crt.anchorMin = new Vector2(0, 0.5f); crt.anchorMax = new Vector2(0, 0.5f);
            crt.pivot = new Vector2(0, 0.5f); crt.sizeDelta = new Vector2(320, 22); crt.anchoredPosition = new Vector2(24, -22);
            countText.text = $"{chars.Count} 角色 · {TotalSlots} CG";

            var searchBg = Panel("Search", hrt, new Color(1, 1, 1, 0.07f));
            var srt = (RectTransform)searchBg.transform;
            searchRect = srt;
            srt.anchorMin = new Vector2(0, 0.5f); srt.anchorMax = new Vector2(1, 0.5f);
            srt.offsetMin = new Vector2(240, -24); srt.offsetMax = new Vector2(-24, 24);
            searchInput = searchBg.AddComponent<InputField>();
            searchInput.targetGraphic = searchBg.GetComponent<Image>();
            var stext = NewText("Text", srt, font, 22, new Color(0.92f, 0.92f, 0.94f), TextAnchor.MiddleLeft);
            var strt = (RectTransform)stext.transform;
            strt.offsetMin = new Vector2(18, 4); strt.offsetMax = new Vector2(-12, -4);
            stext.supportRichText = false;
            var ph = NewText("Placeholder", srt, font, 20, new Color(0.45f, 0.46f, 0.50f), TextAnchor.MiddleLeft);
            var phrt = (RectTransform)ph.transform;
            phrt.offsetMin = new Vector2(18, 4); phrt.offsetMax = new Vector2(-12, -4);
            ph.text = "搜索角色 / CG 标题 / 编号";
            searchInput.textComponent = stext;
            searchInput.placeholder = ph;
            searchInput.lineType = InputField.LineType.SingleLine;
            searchInput.onValueChanged.AddListener((v) =>
            {
                query = v ?? "";
                dirty = true;
                rebuildAt = Time.unscaledTime + 0.18f;
            });

            // ---- 三组筛选（属性 / 稀有度 / 职业）—— 放在底部角色条（角色缩略图）上方
            var filtersGo = new GameObject("Filters", typeof(RectTransform));
            filtersGo.transform.SetParent(root.transform, false);
            filtersRect = (RectTransform)filtersGo.transform;
            filtersRect.anchorMin = new Vector2(0, 0); filtersRect.anchorMax = new Vector2(1, 0);
            filtersRect.pivot = new Vector2(0.5f, 0); filtersRect.sizeDelta = new Vector2(0, 138);
            filtersRect.anchoredPosition = new Vector2(0, StripHeight + BottomGap);
            BuildFilterRows(filtersRect);

            // ---- 主区
            var main = Panel("Main", root.transform, new Color(0, 0, 0, 0.15f));
            mainRect = (RectTransform)main.transform;
            Stretch(mainRect);
            // 角色条 = 卡 400 + 顶 padding 8 + viewport 偏移 6 + 名字带 ~90 = 504
            // 主区底 = 角色条 504 + 筛选面板 138 + 底部露背景边距 48 = 690
            mainRect.offsetMin = new Vector2(0, StripHeight + 138 + BottomGap);
            mainRect.offsetMax = new Vector2(0, -76);
            main.AddComponent<RectMask2D>();

            var gridGo = new GameObject("GridScroll", typeof(RectTransform), typeof(ScrollRect));
            gridGo.transform.SetParent(main.transform, false);
            Stretch((RectTransform)gridGo.transform);
            gridScroll = gridGo.GetComponent<ScrollRect>();
            var gridViewport = Panel("Viewport", gridGo.transform, new Color(0, 0, 0, 0));
            var gvrt = (RectTransform)gridViewport.transform;
            Stretch(gvrt);
            gridViewport.AddComponent<RectMask2D>();
            gridContent = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
            gridContent.SetParent(gvrt, false);
            gridContent.anchorMin = new Vector2(0, 1); gridContent.anchorMax = new Vector2(1, 1);
            gridContent.pivot = new Vector2(0.5f, 1); gridContent.sizeDelta = new Vector2(0, 0); gridContent.anchoredPosition = Vector2.zero;
            grid = gridContent.gameObject.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(672, 242); grid.spacing = new Vector2(0, 12);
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

            // ---- 底部角色条（对齐游戏回想界面：上方卡列表 + 下方选中角色名字带）
            var stripPanel = Panel("Strip", root.transform, new Color(0.075f, 0.07f, 0.09f, 0.99f));
            var sprt = (RectTransform)stripPanel.transform;
            stripPanelRect = sprt;
            sprt.anchorMin = new Vector2(0, 0); sprt.anchorMax = new Vector2(1, 0);
            sprt.pivot = new Vector2(0.5f, 0); sprt.sizeDelta = new Vector2(0, StripHeight);
            sprt.anchoredPosition = new Vector2(0, BottomGap);   // 底边上移，露出一条背景

            // 名字带：只显示当前选中角色（思源黑体 Heavy 48 白字，左对齐；原为游戏 Medium）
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

            if (chars.Count > 0) selectedId = chars[0].id;
            RefreshChips();
        }

        void BuildFilterRows(RectTransform parent)
        {
            var groups = new[] {
                ("element", "属性"), ("rarity", "稀有度"), ("kind", "职业")
            };
            for (int i = 0; i < groups.Length; i++)
            {
                var (gname, glabel) = groups[i];
                var row = new GameObject("Row_" + gname, typeof(RectTransform));
                row.transform.SetParent(parent, false);
                var rrt = (RectTransform)row.transform;
                rrt.anchorMin = new Vector2(0, 1); rrt.anchorMax = new Vector2(1, 1);
                rrt.pivot = new Vector2(0.5f, 1); rrt.sizeDelta = new Vector2(0, 42);
                rrt.anchoredPosition = new Vector2(0, -4 - i * 42);

                var lab = NewText("Label", rrt, font, 16, new Color(0.55f, 0.56f, 0.60f), TextAnchor.MiddleLeft);
                var lrt = (RectTransform)lab.transform;
                lrt.anchorMin = new Vector2(0, 0); lrt.anchorMax = new Vector2(0, 1);
                lrt.pivot = new Vector2(0, 0.5f); lrt.sizeDelta = new Vector2(54, 0); lrt.anchoredPosition = new Vector2(24, 0);
                lab.text = glabel;

                var content = new GameObject("Chips", typeof(RectTransform), typeof(HorizontalLayoutGroup));
                content.transform.SetParent(rrt, false);
                var crt = (RectTransform)content.transform;
                crt.anchorMin = new Vector2(0, 0); crt.anchorMax = new Vector2(1, 1);
                crt.offsetMin = new Vector2(80, 2); crt.offsetMax = new Vector2(-20, -2);
                var hlg = content.GetComponent<HorizontalLayoutGroup>();
                hlg.childAlignment = TextAnchor.MiddleLeft; hlg.spacing = 6;
                hlg.childControlWidth = false; hlg.childControlHeight = false;
                hlg.childForceExpandWidth = false; hlg.childForceExpandHeight = false;

                AddChip(crt, gname, 0, "全部", false, "");
                var opts = filters.TryGetValue(gname, out var list) ? list : new List<FilterOption>();
                foreach (var o in opts)
                    AddChip(crt, gname, o.value, o.label, o.disabled, o.note);
            }
        }

        void AddChip(RectTransform parent, string group, int value, string label, bool disabled, string note)
        {
            var go = Panel("Chip_" + group + "_" + value, parent, new Color(1, 1, 1, 0.06f));
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = new Vector2(Mathf.Max(58, 20 + label.Length * 17), 32);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();
            btn.interactable = !disabled;
            var txt = NewText("T", rt, font, 17, new Color(0.78f, 0.79f, 0.82f), TextAnchor.MiddleCenter);
            Stretch((RectTransform)txt.transform);
            txt.text = label;
            if (disabled)
            {
                txt.color = new Color(0.45f, 0.45f, 0.48f);
                go.GetComponent<Image>().color = new Color(1, 1, 1, 0.025f);
            }
            btn.onClick.AddListener(() =>
            {
                if (group == "element") activeElement = value;
                else if (group == "rarity") activeRarity = value;
                else activeKind = value;
                RefreshChips();
                Refresh(true);
            });
            chips.Add(new Chip
            {
                group = group, value = value, button = btn, text = txt,
                bg = go.GetComponent<Image>(),
            });
        }

        void RefreshChips()
        {
            foreach (var c in chips)
            {
                int active = c.group == "element" ? activeElement
                    : c.group == "rarity" ? activeRarity : activeKind;
                bool sel = c.value == active;
                if (c.bg != null)
                    c.bg.color = sel ? new Color(0.95f, 0.72f, 0.36f, 0.20f) : new Color(1, 1, 1, c.button.interactable ? 0.06f : 0.025f);
                if (c.text != null)
                    c.text.color = !c.button.interactable ? new Color(0.45f, 0.45f, 0.48f)
                        : sel ? new Color(1f, 0.88f, 0.66f) : new Color(0.78f, 0.79f, 0.82f);
            }
        }

        // ================================================================ 数据筛选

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
            if (selectedId < 0 || !vis.Any(c => c.id == selectedId))
                selectedId = vis.Count > 0 ? vis[0].id : -1;
            if (rebuildStrip) BuildStrip(vis);
            UpdateBgSize();
            BuildGrid();
        }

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
                var tex = LoadTex(c.portrait);
                if (tex != null) raw.texture = tex;
                else raw.color = new Color(0.16f, 0.15f, 0.18f);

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

        // 名字带：思源黑体 Heavy（Source Han Sans CN Heavy，工程内 Resources/Fonts）。
        // 游戏自带只有 NotoSansCJKtc-Medium 一档，Heavy 是外加资源；缺失退回游戏字体。
        Font LoadHeavyFont()
        {
            if (heavyFont == null) heavyFont = Resources.Load<Font>("Fonts/SourceHanSansCN-Heavy");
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

                // 标题：右下角、字号 24、一半压住预览图一半露在外（对齐游戏回想列表样式），
                // 黑描边保证图上可读；剧本编号/句数/共演说明已去除（2026-11-07 用户要求）
                var tt = NewText("Title", rt, LoadGameFont(), 24, new Color(0.95f, 0.93f, 0.88f), TextAnchor.MiddleRight);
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
                brt.sizeDelta = new Vector2(tt.preferredWidth + 28f, 34f);
                brt.anchoredPosition = new Vector2(-13, cg.previewNative ? cellH - 1f - imgH : 22f);
                var bimg = tbg.GetComponent<Image>();
                bimg.color = new Color(0.32f, 0.30f, 0.31f, 0.6f);
                bimg.raycastTarget = false;
                tbg.transform.SetSiblingIndex(tt.transform.GetSiblingIndex());   // 垫在标题下、预览图上

                string sid = cg.script;
                btn.onClick.AddListener(() => Play(sid));
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(gridContent);
            gridScroll.verticalNormalizedPosition = 1f;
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
            ScrollToSelected();
            UpdateSelName();
            BuildGrid();
        }

        void Play(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return;
            Debug.Log("[TKFM] [gallery] play savg" + sid);
            Close();
            if (boot != null) boot.ScriptId = sid;
            runner?.StartScript(sid, true);
        }

        // ================================================================ 开关/暂停

        public void Open()
        {
            if (root == null || chars.Count == 0) return;
            if (Visible) return;
            runner?.SetFastForward(false);
            if (runner != null) runner.Paused = true;
            AudioListener.pause = true;
            root.SetActive(true);
            Visible = true;
            lastMainWidth = -1f;
            Refresh(true);
            RefreshChips();
            Debug.Log("[TKFM] [gallery] open");
        }

        public void Close()
        {
            if (!Visible) return;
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
            if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
            if (dirty && Time.unscaledTime >= rebuildAt)
            {
                dirty = false;
                Refresh(true);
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
        public int LoadedTextureCount => texCache.Count(t => t.Value != null);
        public int ActiveElement => activeElement;
        public int ActiveRarity => activeRarity;
        public int ActiveKind => activeKind;
        public string Query => query;

        public void SelectCharacter(int id) => Select(id);

        public void ApplyFilter(int element, int rarity, int kind, string q)
        {
            activeElement = element; activeRarity = rarity; activeKind = kind;
            query = q ?? "";
            dirty = false;
            RefreshChips();
            Refresh(true);
        }

        public void PlayScript(string sid) => Play(sid);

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
            Add("title", titleRect);
            Add("search", searchRect);
            Add("filters", filtersRect);
            Add("main", mainRect);
            Add("strip", stripPanelRect);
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
