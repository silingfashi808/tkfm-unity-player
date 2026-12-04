// 「回忆」板块（v1，2026-12-03）：首页角色鉴赏下方的入口 → 主线剧情 / 活动剧情。
//
// 功能与真值依据：
//   游戏 UI_Memories（uis.bundle，2026-12-03 dump）只有 调教回忆 / 活动回忆 两个页签：
//     · 活动页 = 活动 banner 竖排（GrpEventMain，928×284 UITexture）+ 子剧情按钮竖排
//       （GrpEventSub，1000×134，Text 深紫 #4F4C72）；页顶 EventTitle 用 UIBak_024。
//     · 主线剧情在游戏里没有缩略图资源（没有对应 prefab），按用户口径用「关卡序号+名称」
//       文本代替；关卡名/章节名来自 StageStr_sc，脚本来自 Stage_C 的 avgBeforeBattle /
//       avgAfterBattle（见 work/tools/build_memories.py）。
//   数据：memories.json（PC: webPublic/memories.json；设备: dataRoot/memories.json）
//         banner: memories/banner/esNNN.png（512×128，活动图鉴缩略图）
//         UI:     memories/ui/*.png + ui.json（UI_Memories 序列化引用的原版图）
//   播放复用 CgRunner：OnPlayRequested 注入 CgPlayerBootstrap.PlayStoryPlaylist（loading →
//   预载 → StartScript），播完由 Bootstrap 按路由回本页。
//
// 层级：Canvas sortingOrder=1150（首页 1100 之上、设置弹窗 1200 之下）。
// 输入：Visible 时 Bootstrap.HandleForegroundInput 整体吞输入；Esc = PressBack（详情→列表→关闭）。
// Headless：不建画布，所有接口 no-op（批跑/冒烟用只读探针字段）。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgMemoriesUi : MonoBehaviour
    {
        // ---- 版式（720×1600 参考系，锚点比例定位，和 CgHomeUi 同口径）
        const float PanelW = 664f, PanelH = 1430f;
        const float RowW = 604f;
        const int TitleFont = 36, TabFont = 28, RowTitleFont = 28, RowSubFont = 20;
        static readonly Color TitleColor = new Color(0.302f, 0.278f, 0.522f, 1f);   // #4D4785
        static readonly Color TextColor = new Color(0.188f, 0.188f, 0.188f, 1f);    // #303030
        static readonly Color SubColor = new Color(0.357f, 0.341f, 0.478f, 1f);     // #5B577A
        static readonly Color DimColor = new Color(0.55f, 0.54f, 0.63f, 1f);
        static readonly Color RowBg = new Color(1f, 1f, 1f, 1f);
        static readonly Color RowBgAlt = new Color(0.945f, 0.941f, 0.965f, 1f);

        public bool Visible { get; private set; }
        public Action OnCloseRequested;
        public Action<List<string>> OnPlayRequested;

        // ---- 只读探针（edit-mode 冒烟断言用）
        public int ChapterCount => chapters.Count;
        public int EventCount => events.Count;
        public int NowTab { get; private set; }          // 0=主线 1=活动
        public int NowView { get; private set; }         // 0=列表 1=章详情 2=活动详情
        public string NowTitle => titleText != null ? titleText.text : "";
        public int NowRowCount => rowCount;
        public string RowLabel(int i) => i >= 0 && i < rowLabels.Count ? rowLabels[i] : "";
        public string LastError { get; private set; }
        public bool Loaded => chapters.Count > 0 || events.Count > 0;

        // ---- 冒烟/出图入口（与真实点击同一段代码）
        public void ShowChapterForTest(int i) => OpenChapter(i);
        public void ShowEventForTest(int i) => OpenEvent(i);
        public void SwitchTabForTest(int i) => SwitchTab(i);
        public void ForceLayoutForTest()
        {
            Canvas.ForceUpdateCanvases();
            if (contentRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);
            Canvas.ForceUpdateCanvases();
        }
        public RectTransform ContentForTest => contentRt;
        public int PlayableScriptCount(int chapter, int stage)
        {
            if (chapter < 0 || chapter >= chapters.Count) return -1;
            var ch = chapters[chapter];
            if (stage < 0 || stage >= ch.stages.Count) return -1;
            return ch.stages[stage].scripts.Count;
        }
        /// <summary>点击内容区第一个可点条目（真实 Button.onClick 链路）。</summary>
        public bool ClickFirstRowForTest()
        {
            if (contentRt == null) return false;
            var btns = contentRt.GetComponentsInChildren<Button>(true);
            if (btns == null || btns.Length == 0) return false;
            btns[0].onClick.Invoke();
            return true;
        }

        CgPlayerBootstrap boot;
        CgData data;
        Font font;
        bool headless;

        GameObject canvasGo, rootGo, panelGo, contentGo;
        RectTransform contentRt;
        ScrollRect scroll;
        Text titleText, hintText;
        GameObject backGo;
        Button tabMain, tabEvent;
        Image tabMainBg, tabEventBg;
        Text tabMainText, tabEventText;

        // 数据
        sealed class StageRow { public int id; public string no, name; public List<string> scripts = new List<string>(); }
        sealed class ChapterRow { public int id; public string no, name; public List<StageRow> stages = new List<StageRow>(); }
        sealed class EventRow
        {
            public int mem, evType;
            public string name, desc, banner;
            public int[] date = new int[3];
            public List<SubRow> subs = new List<SubRow>();
        }
        sealed class SubRow { public int mark, titleId; public string label, quote; public List<string> scripts = new List<string>(); }

        readonly List<ChapterRow> chapters = new List<ChapterRow>();
        readonly List<EventRow> events = new List<EventRow>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly List<Texture2D> texCache = new List<Texture2D>();
        readonly List<string> rowLabels = new List<string>();
        int rowCount;
        int selChapter = -1, selEvent = -1;
        string resRoot;

        // ================================================================ 初始化
        public static CgMemoriesUi Create(CgPlayerBootstrap boot, CgData d, Font f)
        {
            var go = new GameObject("CgMemoriesUi");
            var ui = go.AddComponent<CgMemoriesUi>();
            ui.Initialize(boot, d, f);
            return ui;
        }

        public void Initialize(CgPlayerBootstrap b, CgData d, Font f)
        {
            boot = b;
            data = d;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            headless = b != null && b.Headless;
            if (headless) return;
            LoadData();
            BuildUi();
            canvasGo.SetActive(false);
        }

        // ================================================================ 数据
        void LoadData()
        {
            resRoot = null;
            foreach (var r in new[] { data != null ? data.webPublic : null,
                                      data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (File.Exists(Path.Combine(r, "memories.json"))) { resRoot = r; break; }
            }
            if (resRoot == null) { LastError = "缺少 memories.json"; Debug.LogWarning("[TKFM] [memories] 缺 memories.json"); return; }
            try
            {
                var jo = JObject.Parse(File.ReadAllText(Path.Combine(resRoot, "memories.json")));
                foreach (var c in jo["chapters"] as JArray ?? new JArray())
                {
                    var ch = new ChapterRow
                    {
                        id = (int?)c["id"] ?? 0,
                        no = (string)c["no"] ?? "",
                        name = (string)c["name"] ?? "",
                    };
                    foreach (var s in c["stages"] as JArray ?? new JArray())
                    {
                        var st = new StageRow
                        {
                            id = (int?)s["id"] ?? 0,
                            no = (string)s["no"] ?? "",
                            name = (string)s["name"] ?? "",
                        };
                        foreach (var x in s["scripts"] as JArray ?? new JArray())
                            if (ScriptExists(x.ToString())) st.scripts.Add(x.ToString());
                        if (st.scripts.Count > 0) ch.stages.Add(st);
                    }
                    if (ch.stages.Count > 0) chapters.Add(ch);
                }
                foreach (var e in jo["events"] as JArray ?? new JArray())
                {
                    var ev = new EventRow
                    {
                        mem = (int?)e["mem"] ?? 0,
                        evType = (int?)e["evType"] ?? 0,
                        name = (string)e["name"] ?? "",
                        desc = (string)e["desc"] ?? "",
                        banner = (string)e["banner"] ?? "",
                    };
                    var da = e["date"] as JArray;
                    if (da != null && da.Count >= 3)
                        for (int i = 0; i < 3; i++) ev.date[i] = (int?)da[i] ?? 0;
                    foreach (var s in e["subs"] as JArray ?? new JArray())
                    {
                        var sub = new SubRow
                        {
                            mark = (int?)s["mark"] ?? 0,
                            titleId = (int?)s["titleId"] ?? 0,
                            label = (string)s["label"] ?? "",
                            quote = (string)s["quote"] ?? "",
                        };
                        foreach (var x in s["scripts"] as JArray ?? new JArray())
                            if (ScriptExists(x.ToString())) sub.scripts.Add(x.ToString());
                        if (sub.scripts.Count > 0) ev.subs.Add(sub);
                    }
                    if (ev.subs.Count > 0) events.Add(ev);
                }
                Debug.Log($"[TKFM] [memories] {chapters.Count} 章 / {events.Count} 活动 root={resRoot}");
            }
            catch (Exception e)
            {
                LastError = "memories.json 解析失败: " + e.Message;
                Debug.LogWarning("[TKFM] [memories] " + LastError);
            }
        }

        bool ScriptExists(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return false;
            foreach (var r in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (File.Exists(Path.Combine(r, "scripts", "savg" + sid + ".json"))) return true;
            }
            return false;
        }

        // ================================================================ UI 构建
        void BuildUi()
        {
            canvasGo = new GameObject("CgMemoriesCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1150;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            rootGo = new GameObject("Root", typeof(RectTransform));
            rootGo.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)rootGo.transform);

            var bg = Panel("Backdrop", rootGo.transform, new Color(0.10f, 0.08f, 0.13f, 1f));
            Stretch((RectTransform)bg.transform);

            panelGo = Panel("Panel", rootGo.transform, Color.white);
            var prt = (RectTransform)panelGo.transform;
            prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0.5f, 0.5f);
            prt.sizeDelta = new Vector2(PanelW, PanelH);
            var pimg = panelGo.GetComponent<Image>();
            pimg.sprite = UiSprite("panel", "ui_bak_panel.png", new Vector4(123, 123, 123, 123));
            pimg.type = Image.Type.Sliced;
            SliceTo(pimg, 1142f, 2060f);

            backGo = MakeButton("Back", panelGo.transform, UiSprite("btn_back", "btn_back.png", Vector4.zero),
                                new Color(1, 1, 1, 1), "", 26, TitleColor,
                                new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                                new Vector2(132, 58), new Vector2(18, -16), PressBack, true);

            titleText = NewText("Title", panelGo.transform, font, TitleFont, TitleColor, TextAnchor.MiddleCenter);
            titleText.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)titleText.transform, new Vector2(0.5f, 1), new Vector2(0.5f, 1),
                   new Vector2(0.5f, 1), new Vector2(420, 64), new Vector2(0, -12));
            titleText.text = "回忆";

            // 两个页签（游戏是底部 調教/活動；这里放标题下方，保持首页按钮的蓝丝带风格）
            tabMain = MakeTab("TabMain", "主线剧情", -154, 0);
            tabEvent = MakeTab("TabEvent", "活动剧情", 154, 1);

            hintText = NewText("Hint", panelGo.transform, font, 22, DimColor, TextAnchor.MiddleCenter);
            Anchor((RectTransform)hintText.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0),
                   new Vector2(0.5f, 0), new Vector2(560, 40), new Vector2(0, 26));
            hintText.text = "";

            // 列表容器（ScrollRect + 单层 VerticalLayoutGroup）
            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(panelGo.transform, false);
            var srt = (RectTransform)scrollGo.transform;
            srt.anchorMin = new Vector2(0, 0); srt.anchorMax = new Vector2(1, 1);
            srt.offsetMin = new Vector2(28, 60); srt.offsetMax = new Vector2(-28, -168);
            scroll = scrollGo.GetComponent<ScrollRect>();
            var viewport = Panel("Viewport", scrollGo.transform, new Color(0, 0, 0, 0));
            var vrt = (RectTransform)viewport.transform;
            Stretch(vrt);
            viewport.AddComponent<RectMask2D>();
            contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentRt = (RectTransform)contentGo.transform;
            contentRt.SetParent(vrt, false);
            contentRt.anchorMin = new Vector2(0, 1); contentRt.anchorMax = new Vector2(1, 1);
            contentRt.pivot = new Vector2(0.5f, 1); contentRt.sizeDelta = new Vector2(0, 0);
            contentRt.anchoredPosition = Vector2.zero;
            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(0, 0, 4, 24);
            vlg.spacing = 12;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;
            contentGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = vrt; scroll.content = contentRt;
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 40;

            if (chapters.Count > 0) BuildMainList();
            else { BuildEmpty(); }
            SetTabVisual();
        }

        Button MakeTab(string name, string label, float x, int idx)
        {
            var go = Panel(name, panelGo.transform, Color.white);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 1);
            rt.sizeDelta = new Vector2(292, 84);
            rt.anchoredPosition = new Vector2(x, -84);
            var img = go.GetComponent<Image>();
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => SwitchTab(idx));
            var t = NewText("Text", go.transform, font, TabFont, TitleColor, TextAnchor.MiddleCenter);
            t.fontStyle = FontStyle.Bold;
            t.text = label;
            Stretch((RectTransform)t.transform);
            if (idx == 0) { tabMainBg = img; tabMainText = t; }
            else { tabEventBg = img; tabEventText = t; }
            return btn;
        }

        void SetTabVisual()
        {
            if (tabMainBg == null) return;
            var on = UiSprite("tab_on", "ui_btn_apply.png", Vector4.zero);
            var off = UiSprite("tab_off", "ui_bak_row.png", new Vector4(23, 23, 23, 23));
            bool main = NowTab == 0;
            var offTint = new Color(0.925f, 0.914f, 0.973f, 1f);
            tabMainBg.sprite = main ? on : off;
            tabMainBg.type = main ? Image.Type.Simple : Image.Type.Sliced;
            tabMainBg.color = main ? Color.white : offTint;
            if (!main) SliceTo(tabMainBg, 48, 48);
            tabEventBg.sprite = main ? off : on;
            tabEventBg.type = main ? Image.Type.Sliced : Image.Type.Simple;
            tabEventBg.color = main ? offTint : Color.white;
            if (main) SliceTo(tabEventBg, 48, 48);
            tabMainText.color = main ? TextColor : SubColor;
            tabEventText.color = main ? SubColor : TextColor;
        }

        // ================================================================ 视图
        public void Open(bool reset = true)
        {
            if (headless) return;
            if (Visible) return;
            Visible = true;
            if (reset) ResetView();
            canvasGo.SetActive(true);
            Debug.Log("[TKFM] [memories] open" + (reset ? "" : "（保留上次视图）"));
        }

        public void Close()
        {
            if (headless) return;
            Visible = false;
            if (canvasGo != null) canvasGo.SetActive(false);
            Debug.Log("[TKFM] [memories] close");
        }

        void ResetView()
        {
            NowView = 0; NowTab = 0; selChapter = selEvent = -1;
            if (titleText != null) titleText.text = "回忆";
            BuildMainList();
            SetTabVisual();
        }

        /// <summary>Esc / 返回键：详情 → 列表 → 关闭（关闭回调由 Bootstrap 注入回首页）。</summary>
        public void PressBack()
        {
            if (headless) return;
            if (NowView != 0)
            {
                NowView = 0; selChapter = selEvent = -1;
                if (titleText != null) titleText.text = "回忆";
                if (NowTab == 0) BuildMainList(); else BuildEventList();
                SetTabVisual();
                return;
            }
            Close();
            if (OnCloseRequested != null) OnCloseRequested();
        }

        public void SwitchTab(int idx)
        {
            if (headless) return;
            if (idx == NowTab && NowView == 0) return;
            NowTab = idx; NowView = 0; selChapter = selEvent = -1;
            if (titleText != null) titleText.text = "回忆";
            if (idx == 0) BuildMainList(); else BuildEventList();
            SetTabVisual();
        }

        // ================================================================ 列表构建
        void ClearList()
        {
            rowLabels.Clear();
            rowCount = 0;
            for (int i = contentRt.childCount - 1; i >= 0; i--)
                DestroyNow(contentRt.GetChild(i).gameObject);
            contentRt.anchoredPosition = Vector2.zero;
        }

        void BuildEmpty()
        {
            ClearList();
            var row = ListRow(120, RowBg);
            var t = NewText("Text", row.transform, font, 24, SubColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)t.transform);
            t.text = string.IsNullOrEmpty(LastError) ? "没有可播放的剧情" : LastError;
            hintText.text = "";
        }

        void BuildMainList()
        {
            ClearList();
            for (int i = 0; i < chapters.Count; i++)
            {
                var ch = chapters[i];
                int idx = i;
                var row = ListRow(112, i % 2 == 0 ? RowBg : RowBgAlt);
                var no = NewText("No", row.transform, font, 22, SubColor, TextAnchor.MiddleLeft);
                Anchor((RectTransform)no.transform, new Vector2(0, 1), new Vector2(0, 1),
                       new Vector2(0, 1), new Vector2(140, 40), new Vector2(22, -12));
                no.text = ch.no;
                var nm = NewText("Name", row.transform, font, 30, TextColor, TextAnchor.MiddleLeft);
                nm.fontStyle = FontStyle.Bold;
                Anchor((RectTransform)nm.transform, new Vector2(0, 0), new Vector2(1, 0),
                       new Vector2(0, 0), new Vector2(-150, 52), new Vector2(22, 16));
                nm.text = ch.name;
                var cnt = NewText("Count", row.transform, font, 22, DimColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)cnt.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(1, 0.5f), new Vector2(120, 40), new Vector2(-18, 0));
                cnt.text = ch.stages.Count + " 关";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                b.onClick.AddListener(() => OpenChapter(idx));
                rowLabels.Add(ch.no + " " + ch.name);
                rowCount++;
            }
            hintText.text = $"共 {chapters.Count} 章 · 选择章节查看关卡";
        }

        void OpenChapter(int idx)
        {
            if (idx < 0 || idx >= chapters.Count) return;
            selChapter = idx;
            NowView = 1;
            var ch = chapters[idx];
            if (titleText != null) titleText.text = ch.no;
            BuildStageList(ch);
        }

        void BuildStageList(ChapterRow ch)
        {
            ClearList();
            var head = ListRow(84, new Color(0.925f, 0.918f, 0.965f, 1f));
            var ht = NewText("Text", head.transform, font, 26, TitleColor, TextAnchor.MiddleLeft);
            Stretch((RectTransform)ht.transform);
            ((RectTransform)ht.transform).offsetMin = new Vector2(20, 0);
            ht.text = ch.no + "　" + ch.name;
            ht.fontStyle = FontStyle.Bold;
            head.GetComponent<Image>().raycastTarget = false;

            for (int i = 0; i < ch.stages.Count; i++)
            {
                var st = ch.stages[i];
                var row = ListRow(96, i % 2 == 0 ? RowBg : RowBgAlt);
                var no = NewText("No", row.transform, font, 24, TitleColor, TextAnchor.MiddleLeft);
                no.fontStyle = FontStyle.Bold;
                Anchor((RectTransform)no.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(96, 40), new Vector2(18, 0));
                no.text = st.no;
                var nm = NewText("Name", row.transform, font, 26, TextColor, TextAnchor.MiddleLeft);
                Anchor((RectTransform)nm.transform, new Vector2(0, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(-140, 44), new Vector2(116, 0));
                nm.text = string.IsNullOrEmpty(st.name) ? "（无关卡名）" : st.name;
                var go = NewText("Go", row.transform, font, 24, SubColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)go.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(1, 0.5f), new Vector2(70, 40), new Vector2(-16, 0));
                go.text = "▶";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                var scripts = st.scripts;
                b.onClick.AddListener(() => Play(scripts));
                rowLabels.Add(st.no + " " + st.name);
                rowCount++;
            }
            hintText.text = $"本章 {ch.stages.Count} 关 · 点击关卡播放剧情";
        }

        void BuildEventList()
        {
            ClearList();
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                int idx = i;
                var row = ListRow(214, RowBg);
                var rt = (RectTransform)row.transform;
                var imgGo = new GameObject("Banner", typeof(RectTransform), typeof(Image));
                imgGo.transform.SetParent(row.transform, false);
                var irt = (RectTransform)imgGo.transform;
                irt.anchorMin = new Vector2(0.5f, 1); irt.anchorMax = new Vector2(0.5f, 1);
                irt.pivot = new Vector2(0.5f, 1);
                irt.sizeDelta = new Vector2(RowW - 16, 152);
                irt.anchoredPosition = new Vector2(0, -8);
                var img = imgGo.GetComponent<Image>();
                img.preserveAspect = true;
                img.raycastTarget = false;
                var sp = BannerSprite(ev.banner);
                if (sp != null) { img.sprite = sp; img.color = Color.white; }
                else { img.color = new Color(0.85f, 0.85f, 0.9f, 0.6f); }
                var nm = NewText("Name", row.transform, font, 24, TextColor, TextAnchor.MiddleLeft);
                Anchor((RectTransform)nm.transform, new Vector2(0, 0), new Vector2(1, 0),
                       new Vector2(0, 0), new Vector2(-160, 40), new Vector2(12, 6));
                nm.text = ev.name;
                var dt = NewText("Date", row.transform, font, 20, DimColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)dt.transform, new Vector2(1, 0), new Vector2(1, 0),
                       new Vector2(1, 0), new Vector2(170, 32), new Vector2(-10, 8));
                dt.text = ev.date[0] > 0 ? $"{ev.date[0]}-{ev.date[1]:D2}-{ev.date[2]:D2}" : "";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                b.onClick.AddListener(() => OpenEvent(idx));
                rowLabels.Add(ev.name);
                rowCount++;
            }
            hintText.text = $"共 {events.Count} 个活动 · 点击查看活动图鉴";
        }

        void OpenEvent(int idx)
        {
            if (idx < 0 || idx >= events.Count) return;
            selEvent = idx; NowView = 2;
            var ev = events[idx];
            if (titleText != null) titleText.text = ev.name;
            BuildSubList(ev);
        }

        void BuildSubList(EventRow ev)
        {
            ClearList();
            // 顶部横幅（活动图鉴缩略图）
            var bannerRow = ListRow(166, RowBg);
            var imgGo = new GameObject("Banner", typeof(RectTransform), typeof(Image));
            imgGo.transform.SetParent(bannerRow.transform, false);
            var irt = (RectTransform)imgGo.transform;
            irt.anchorMin = new Vector2(0.5f, 0.5f); irt.anchorMax = new Vector2(0.5f, 0.5f);
            irt.pivot = new Vector2(0.5f, 0.5f);
            irt.sizeDelta = new Vector2(RowW - 20, 146);
            var img = imgGo.GetComponent<Image>();
            img.preserveAspect = true; img.raycastTarget = false;
            var sp = BannerSprite(ev.banner);
            if (sp != null) img.sprite = sp;
            bannerRow.GetComponent<Image>().raycastTarget = false;

            if (!string.IsNullOrEmpty(ev.desc))
            {
                var d = NewText("Desc", contentRt, font, 21, SubColor, TextAnchor.MiddleLeft);
                d.text = ev.desc.Length > 180 ? ev.desc.Substring(0, 180) + "…" : ev.desc;
                d.horizontalOverflow = HorizontalWrapMode.Wrap;
                d.verticalOverflow = VerticalWrapMode.Truncate;
                var drt = (RectTransform)d.transform;
                drt.sizeDelta = new Vector2(RowW, 90);
                var le = d.gameObject.AddComponent<LayoutElement>();
                le.preferredWidth = RowW; le.preferredHeight = 90;
            }

            for (int i = 0; i < ev.subs.Count; i++)
            {
                var sub = ev.subs[i];
                bool hasQuote = !string.IsNullOrEmpty(sub.quote) && sub.label != sub.quote;
                var row = ListRow(hasQuote ? 112 : 88, i % 2 == 0 ? RowBg : RowBgAlt);
                var lab = NewText("Label", row.transform, font, 25, TextColor, TextAnchor.MiddleLeft);
                lab.fontStyle = FontStyle.Bold;
                Anchor((RectTransform)lab.transform, new Vector2(0, 1), new Vector2(1, 1),
                       new Vector2(0, 1), new Vector2(-80, 36), new Vector2(16, -10));
                lab.text = sub.label;
                if (hasQuote)
                {
                    var q = NewText("Quote", row.transform, font, 19, SubColor, TextAnchor.MiddleLeft);
                    Anchor((RectTransform)q.transform, new Vector2(0, 0), new Vector2(1, 0),
                           new Vector2(0, 0), new Vector2(-80, 42), new Vector2(16, 12));
                    q.text = sub.quote.Length > 22 ? sub.quote.Substring(0, 22) + "…" : sub.quote;
                    q.horizontalOverflow = HorizontalWrapMode.Wrap;
                    q.verticalOverflow = VerticalWrapMode.Truncate;
                }
                var go = NewText("Go", row.transform, font, 24, SubColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)go.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(1, 0.5f), new Vector2(64, 40), new Vector2(-14, 0));
                go.text = "▶";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                var scripts = sub.scripts;
                b.onClick.AddListener(() => Play(scripts));
                rowLabels.Add(sub.label);
                rowCount++;
            }
            hintText.text = ev.subs.Count + " 个剧情 · 点击播放";
        }

        void Play(List<string> scripts)
        {
            if (scripts == null || scripts.Count == 0) return;
            if (OnPlayRequested == null) { Debug.LogWarning("[TKFM] [memories] OnPlayRequested 未注入"); return; }
            Debug.Log("[TKFM] [memories] play " + string.Join(",", scripts));
            OnPlayRequested(new List<string>(scripts));
        }

        // ================================================================ 小工具
        GameObject ListRow(float h, Color color)
        {
            var go = Panel("Row", contentRt, color);
            var img = go.GetComponent<Image>();
            img.sprite = UiSprite("row_bg", "ui_bak_row.png", new Vector4(23, 23, 23, 23));
            img.type = Image.Type.Sliced;
            img.color = color;
            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = h;
            le.preferredWidth = RowW;
            SliceTo(img, 48, 48);
            return go;
        }

        GameObject MakeButton(string name, Transform parent, Sprite sp, Color color, string label,
                              int fontSize, Color textColor, Vector2 amin, Vector2 amax, Vector2 pivot,
                              Vector2 size, Vector2 pos, Action onClick, bool simple)
        {
            var go = Panel(name, parent, Color.white);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = amin; rt.anchorMax = amax; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
            var img = go.GetComponent<Image>();
            img.sprite = sp; img.color = color;
            img.type = simple ? Image.Type.Simple : Image.Type.Sliced;
            var b = go.AddComponent<Button>();
            b.targetGraphic = img;
            if (onClick != null) b.onClick.AddListener(() => onClick());
            if (!string.IsNullOrEmpty(label))
            {
                var t = NewText("Text", go.transform, font, fontSize, textColor, TextAnchor.MiddleCenter);
                t.text = label;
                Stretch((RectTransform)t.transform);
            }
            return go;
        }

        Sprite UiSprite(string key, string fallbackFile, Vector4 border)
        {
            string ck = "ui:" + key;
            Sprite sp;
            if (spriteCache.TryGetValue(ck, out sp)) return sp;
            var cands = new List<string>();
            if (resRoot != null) cands.Add(Path.Combine(resRoot, "memories", "ui", key + ".png"));
            foreach (var r in new[] { resRoot, data != null ? data.dataRoot : null, data != null ? data.webPublic : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                cands.Add(Path.Combine(r, "gallery", "ui", fallbackFile));
                cands.Add(Path.Combine(r, "ui", fallbackFile));
            }
            foreach (var p in cands)
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                sp = LoadSpriteFile(p, border);
                spriteCache[ck] = sp;
                return sp;
            }
            spriteCache[ck] = null;
            return null;
        }

        Sprite BannerSprite(string banner)
        {
            if (string.IsNullOrEmpty(banner) || resRoot == null) return null;
            string ck = "banner:" + banner;
            Sprite sp;
            if (spriteCache.TryGetValue(ck, out sp)) return sp;
            string p = Path.Combine(resRoot, "memories", "banner", banner + ".png");
            if (!File.Exists(p)) { spriteCache[ck] = null; return null; }
            sp = LoadSpriteFile(p, Vector4.zero);
            spriteCache[ck] = sp;
            return sp;
        }

        Sprite LoadSpriteFile(string p, Vector4 border)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p))) { DestroyNow(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            texCache.Add(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sp.name = Path.GetFileNameWithoutExtension(p);
            return sp;
        }

        static void SliceTo(Image img, float designW, float designH)
        {
            if (img == null || img.sprite == null) return;
            var r = img.rectTransform.rect;
            if (r.width <= 1f || r.height <= 1f) return;
            float k = Mathf.Min(r.width / designW, r.height / designH);
            img.pixelsPerUnitMultiplier = Mathf.Max(0.01f, 100f * k);
        }

        void OnDestroy()
        {
            foreach (var t in texCache) DestroyNow(t);
            texCache.Clear();
            spriteCache.Clear();
        }

        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        // ---- 通用 UI 原语（与 CgHomeUi/CgGallery 同口径）
        static GameObject Panel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = true;
            return go;
        }

        static Text NewText(string name, Transform parent, Font f, int size, Color color, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = f; t.fontSize = size; t.color = color; t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        static void Anchor(RectTransform rt, Vector2 amin, Vector2 amax, Vector2 pivot, Vector2 size, Vector2 pos)
        {
            rt.anchorMin = amin; rt.anchorMax = amax; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }
    }
}
