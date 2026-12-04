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
        static readonly Color RowBg = new Color(0.985f, 0.985f, 0.99f, 1f);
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
        RectTransform contentRt, scrollHandleRt, scrollTrackRt;
        ScrollRect scroll;
        Text titleText, hintText;
        GameObject backGo;
        Button tabMain, tabEvent;
        Image tabMainBg, tabEventBg;
        Text tabMainText, tabEventText;
        Image tabMainLine, tabEventLine, tabMainIcon, tabEventIcon;

        /* 背景飘浮光点（≈ UI_Memories/ImgBG/Effect 的 Sparkle 粒子）：
         * 游戏是 ParticleSystem（Ball_Blur_02 / Dust_001，寿命 2~7s、速率 1~4/s）；
         * UI 层这里用 9 个软光球 Image 做上浮 + 横向漂移 + 透明度呼吸，观感等价且零渲染管线改动。 */
        sealed class Sparkle
        {
            public RectTransform rt;
            public Image img;
            public Vector2 baseUv;
            public float speed, phase, drift;
        }
        readonly List<Sparkle> sparkles = new List<Sparkle>();
        float sparkleClock;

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
            if (string.IsNullOrEmpty(sid) || data == null) return false;
            // CgData.ScriptPath 已做「补零/不补零」归一（见其注释），别再自己拼文件名
            return data.HasScript(sid);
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

            /* 背景（2026-12-04 对齐游戏 UI_Memories 截图）：
             * 真值 = bg1002（avgbg2 bundle，1024×2048）+ 全屏黑幕 α=0.502（Background/Shadow）。
             * 已由 work/tmp/probe_imgbg.py 反查到并合成好 memories/ui/bg.png（1080×1920，
             * cover 裁切 + 线性空间压暗）；这里直接铺，Image.color 必须置白（颜色是乘法）。
             * 动态部分（ImgBG/Effect 的 Sparkle/Glass 粒子）见下面 BuildSparkles：
             * 原图是静态场景，飘浮光点是 ParticleSystem，这里用少量 UI Image 近似。 */
            var backdrop = Panel("Backdrop", rootGo.transform, new Color(0.07f, 0.06f, 0.12f, 1f));
            Stretch((RectTransform)backdrop.transform);
            var backdropImg = backdrop.GetComponent<Image>();
            var bgSp = UiSprite("bg", "ui_bak_panel.png", Vector4.zero);
            if (bgSp != null)
            {
                backdropImg.sprite = bgSp;
                backdropImg.color = Color.white;   // Image.color 是乘法：不置白会把背景图染成近黑
                backdropImg.type = Image.Type.Simple;
            }
            /* 暗角层：游戏 Background/Shadow = UIBak_021（340×340，border 四边 169 = 一半），
             * 9-slice 拉伸后是「四角深、中心淡」的暗角（不是均匀黑幕 —— §十一 早期把它当均匀
             * α=0.502 算，导致底图被整体压暗两次）。这里照抄游戏：同素材 + Sliced + 半透明黑。
             * 169/340 在 1220 设计宽下占 13.8%，按 720 参考宽缩放 → 显示宽 200（border≈99）。 */
            var shadeGo = Panel("Shadow", rootGo.transform, new Color(0f, 0f, 0f, 0.30f));
            Stretch((RectTransform)shadeGo.transform);
            var shadeImg = shadeGo.GetComponent<Image>();
            var shadeSp = UiSprite("shadow", "shadow.png", new Vector4(169, 169, 169, 169));
            if (shadeSp != null)
            {
                shadeImg.sprite = shadeSp;
                shadeImg.type = Image.Type.Sliced;
                SliceTo(shadeImg, 200f, 200f);
            }
            shadeImg.raycastTarget = false;

            BuildSparkles(rootGo.transform);

            /* 内容容器保留 664×1430（≈92% 屏宽，与截图里 banner/按钮的边距一致），
             * 但不再画白面板 —— 面板底色透明，让背景图透出来。 */
            panelGo = Panel("Panel", rootGo.transform, new Color(0, 0, 0, 0));
            var prt = (RectTransform)panelGo.transform;
            prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0.5f, 0.5f);
            prt.sizeDelta = new Vector2(PanelW, PanelH);
            panelGo.GetComponent<Image>().raycastTarget = false;

            backGo = MakeButton("Back", panelGo.transform, UiSprite("btn_back", "btn_back.png", Vector4.zero),
                                new Color(1, 1, 1, 1), "", 26, TitleColor,
                                new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                                new Vector2(132, 58), new Vector2(10, -18), PressBack, true);

            // 页签：调教/活动（游戏原版在顶部，图标 + 文字 + 选中态下划线）
            tabMain = MakeTab("TabMain", "主线", -132, 0);
            tabEvent = MakeTab("TabEvent", "活动", 132, 1);

            // 标题条（EventTitle / UIBak_024）：细边框半透明深条，文字浮在上面
            var titleBarGo = Panel("TitleBar", panelGo.transform, new Color(1, 1, 1, 1));
            var tbrt = (RectTransform)titleBarGo.transform;
            tbrt.anchorMin = new Vector2(0, 1); tbrt.anchorMax = new Vector2(1, 1); tbrt.pivot = new Vector2(0.5f, 1);
            tbrt.offsetMin = new Vector2(14, 0); tbrt.offsetMax = new Vector2(-14, 0);
            tbrt.sizeDelta = new Vector2(-28, 62);
            tbrt.anchoredPosition = new Vector2(0, -216);
            var titleBg = titleBarGo.GetComponent<Image>();
            /* 截图里的标题条是「半透明深底 + 上下 1px 细亮边」的直线条；
             * UIBak_024 是八角形边框图，9-slice 拉长后边缘会呈弧线（不像），所以这里改成
             * 纯色底 + 程序化 hairline（下面两条 Edge）。 */
            titleBg.sprite = null;
            titleBg.color = new Color(0.05f, 0.05f, 0.10f, 0.42f);
            titleBg.raycastTarget = false;
            AddHairline(titleBarGo.transform, true);
            AddHairline(titleBarGo.transform, false);

            titleText = NewText("Title", titleBarGo.transform, font, 30, Color.white, TextAnchor.MiddleCenter);
            titleText.fontStyle = FontStyle.Normal;
            Stretch((RectTransform)titleText.transform);
            ((RectTransform)titleText.transform).offsetMin = new Vector2(16, 0);
            ((RectTransform)titleText.transform).offsetMax = new Vector2(-16, 0);
            titleText.text = "主线回忆";

            hintText = NewText("Hint", panelGo.transform, font, 22, DimColor, TextAnchor.MiddleCenter);
            Anchor((RectTransform)hintText.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0),
                   new Vector2(0.5f, 0), new Vector2(560, 40), new Vector2(0, 26));
            hintText.text = "";
            hintText.gameObject.SetActive(false);   // 截图版式无底部提示行

            // 列表容器（ScrollRect + 单层 VerticalLayoutGroup）
            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(panelGo.transform, false);
            var srt = (RectTransform)scrollGo.transform;
            srt.anchorMin = new Vector2(0, 0); srt.anchorMax = new Vector2(1, 1);
            srt.offsetMin = new Vector2(18, 26); srt.offsetMax = new Vector2(-18, -292);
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
            vlg.padding = new RectOffset(0, 0, 10, 28);
            vlg.spacing = 12;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;
            contentGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = vrt; scroll.content = contentRt;
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 40;

            // 右侧细滚动条（截图 UI_Memories 的 Scrollbar Vertical：10 宽，轨道 + 白色把手）
            var trackGo = Panel("ScrollTrack", panelGo.transform, new Color(1, 1, 1, 0.10f));
            scrollTrackRt = (RectTransform)trackGo.transform;
            scrollTrackRt.anchorMin = new Vector2(1, 0); scrollTrackRt.anchorMax = new Vector2(1, 1);
            scrollTrackRt.pivot = new Vector2(1, 1);
            scrollTrackRt.sizeDelta = new Vector2(5, -318);
            scrollTrackRt.anchoredPosition = new Vector2(-6, -292);
            trackGo.GetComponent<Image>().raycastTarget = false;

            var handleGo = Panel("Handle", scrollTrackRt, new Color(1, 1, 1, 0.75f));
            scrollHandleRt = (RectTransform)handleGo.transform;
            scrollHandleRt.anchorMin = new Vector2(0.5f, 1); scrollHandleRt.anchorMax = new Vector2(0.5f, 1);
            scrollHandleRt.pivot = new Vector2(0.5f, 1);
            scrollHandleRt.sizeDelta = new Vector2(5, 120);
            scrollHandleRt.anchoredPosition = Vector2.zero;
            handleGo.GetComponent<Image>().raycastTarget = false;

            if (chapters.Count > 0) BuildMainList();
            else { BuildEmpty(); }
            SetTabVisual();
        }

        /// <summary>背景飘浮光点（资源 = memories/ui/sparkle_soft.png：由 Sparkle__Ball_Blur_02 的
        /// 亮度转成「白 RGB + 亮度做 alpha」，原图 alpha 全区 255，直接画是灰方块）。</summary>
        void BuildSparkles(Transform parent)
        {
            var sp = UiSprite("sparkle_soft", "ui_bak_panel.png", Vector4.zero);
            if (sp == null || parent == null) return;
            var rnd = new System.Random(20261204);
            for (int i = 0; i < 9; i++)
            {
                var go = new GameObject("Sparkle" + i, typeof(RectTransform), typeof(Image));
                go.transform.SetParent(parent, false);
                var rt = (RectTransform)go.transform;
                float ux = 0.06f + (float)rnd.NextDouble() * 0.88f;
                float uy = 0.06f + (float)rnd.NextDouble() * 0.88f;
                rt.anchorMin = rt.anchorMax = new Vector2(ux, uy);
                rt.pivot = new Vector2(0.5f, 0.5f);
                float size = 16f + (float)rnd.NextDouble() * 34f;
                rt.sizeDelta = new Vector2(size, size);
                var img = go.GetComponent<Image>();
                img.sprite = sp;
                img.raycastTarget = false;
                img.color = new Color(0.92f, 0.95f, 1f, 0.28f + (float)rnd.NextDouble() * 0.3f);
                sparkles.Add(new Sparkle
                {
                    rt = rt, img = img, baseUv = new Vector2(ux, uy),
                    speed = 0.010f + (float)rnd.NextDouble() * 0.018f,   // 归一高度/秒（≈16~45 px/s）
                    phase = (float)rnd.NextDouble() * 6.283f,
                    drift = 4f + (float)rnd.NextDouble() * 9f,
                });
            }
        }

        /// <summary>滚动条把手跟随（不用 Scrollbar 组件：内容高度是运行时布局算出来的）。</summary>
        void Update()
        {
            if (!Visible) return;
            TickSparkles();
            TickScrollHandle();
        }

        void TickSparkles()
        {
            if (sparkles.Count == 0) return;
            sparkleClock += Time.unscaledDeltaTime;
            for (int i = 0; i < sparkles.Count; i++)
            {
                var s = sparkles[i];
                if (s.rt == null) continue;
                // 竖向上浮循环（anchor 归一，不依赖像素高度）；横向正弦漂移
                float uy = Mathf.Repeat(s.baseUv.y + sparkleClock * s.speed, 1f);
                float ux = s.baseUv.x + Mathf.Sin(sparkleClock * 0.35f + s.phase) * (s.drift / 1000f);
                s.rt.anchorMin = s.rt.anchorMax = new Vector2(
                    Mathf.Clamp01(ux), 0.04f + uy * 0.92f);
                var c = s.img.color;
                c.a = 0.18f + 0.30f * (0.5f + 0.5f * Mathf.Sin(sparkleClock * 0.8f + s.phase * 1.7f));
                s.img.color = c;
            }
        }

        void TickScrollHandle()
        {
            if (scroll == null || scrollHandleRt == null || scrollTrackRt == null) return;
            float viewH = scroll.viewport != null ? scroll.viewport.rect.height : 0f;
            float contentH = contentRt != null ? contentRt.rect.height : 0f;
            if (viewH <= 1f || contentH <= viewH + 1f)
            {
                if (scrollHandleRt.gameObject.activeSelf) scrollHandleRt.gameObject.SetActive(false);
                return;
            }
            if (!scrollHandleRt.gameObject.activeSelf) scrollHandleRt.gameObject.SetActive(true);
            float trackH = scrollTrackRt.rect.height;
            float h = Mathf.Max(60f, trackH * viewH / contentH);
            scrollHandleRt.sizeDelta = new Vector2(scrollHandleRt.sizeDelta.x, h);
            float t = 1f - Mathf.Clamp01(scroll.verticalNormalizedPosition);
            scrollHandleRt.anchoredPosition = new Vector2(0, -(trackH - h) * t);
        }

        /// <summary>水平细线（标题条上/下边框，游戏 UIBak_024 的直线边）。</summary>
        void AddHairline(Transform parent, bool top)
        {
            var go = Panel("Edge", parent, new Color(1f, 1f, 1f, 0.55f));
            var rt = (RectTransform)go.transform;
            float a = top ? 1f : 0f;
            rt.anchorMin = new Vector2(0, a); rt.anchorMax = new Vector2(1, a);
            rt.pivot = new Vector2(0.5f, a);
            rt.sizeDelta = new Vector2(0, 1.2f);
            rt.anchoredPosition = Vector2.zero;
            go.GetComponent<Image>().raycastTarget = false;
        }

        Button MakeTab(string name, string label, float x, int idx)
        {
            var go = Panel(name, panelGo.transform, new Color(1, 1, 1, 0));
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 1);
            rt.sizeDelta = new Vector2(264, 104);
            rt.anchoredPosition = new Vector2(x, -96);
            var img = go.GetComponent<Image>();
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => SwitchTab(idx));

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            var irt = (RectTransform)iconGo.transform;
            irt.anchorMin = irt.anchorMax = irt.pivot = new Vector2(0.5f, 1);
            irt.sizeDelta = new Vector2(46, 44);
            irt.anchoredPosition = new Vector2(0, -2);
            var icon = iconGo.GetComponent<Image>();
            var iconSp = UiSprite("tab_icon", "ui_bak_panel.png", Vector4.zero);
            if (iconSp != null) { icon.sprite = iconSp; icon.preserveAspect = true; }
            icon.raycastTarget = false;

            var t = NewText("Text", go.transform, font, 27, Color.white, TextAnchor.MiddleCenter);
            Anchor((RectTransform)t.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0),
                   new Vector2(0.5f, 0), new Vector2(220, 40), new Vector2(0, 18));
            t.text = label;
            t.fontStyle = FontStyle.Bold;

            var lineGo = Panel("Line", go.transform, new Color(1, 1, 1, 0.9f));
            var lrt = (RectTransform)lineGo.transform;
            lrt.anchorMin = lrt.anchorMax = lrt.pivot = new Vector2(0.5f, 0);
            lrt.sizeDelta = new Vector2(150, 3);
            lrt.anchoredPosition = new Vector2(0, 4);
            lineGo.GetComponent<Image>().raycastTarget = false;

            if (idx == 0) { tabMainBg = img; tabMainText = t; tabMainIcon = icon; tabMainLine = lineGo.GetComponent<Image>(); }
            else { tabEventBg = img; tabEventText = t; tabEventIcon = icon; tabEventLine = lineGo.GetComponent<Image>(); }
            return btn;
        }

        void SetTabVisual()
        {
            if (tabMainBg == null) return;
            bool main = NowTab == 0;
            var onIcon = new Color(0.80f, 0.74f, 1f, 1f);
            var offIcon = new Color(1f, 1f, 1f, 0.35f);
            tabMainIcon.color = main ? onIcon : offIcon;
            tabEventIcon.color = main ? offIcon : onIcon;
            tabMainText.color = main ? Color.white : new Color(1f, 1f, 1f, 0.55f);
            tabEventText.color = main ? new Color(1f, 1f, 1f, 0.55f) : Color.white;
            if (tabMainLine != null) tabMainLine.gameObject.SetActive(main);
            if (tabEventLine != null) tabEventLine.gameObject.SetActive(!main);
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
            if (titleText != null) titleText.text = "主线回忆";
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
                if (titleText != null) titleText.text = NowTab == 0 ? "主线回忆" : "活动回忆";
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
            if (titleText != null) titleText.text = idx == 0 ? "主线回忆" : "活动回忆";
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
            var t = NewText("Text", row.transform, font, 24, TitleColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)t.transform);
            t.text = string.IsNullOrEmpty(LastError) ? "没有可播放的剧情" : LastError;
            if (hintText != null) hintText.text = "";
        }

        void BuildMainList()
        {
            ClearList();
            for (int i = 0; i < chapters.Count; i++)
            {
                var ch = chapters[i];
                int idx = i;
                var row = ListRow(96, RowBg);
                var no = NewText("No", row.transform, font, 22, SubColor, TextAnchor.MiddleLeft);
                Anchor((RectTransform)no.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(120, 40), new Vector2(22, 0));
                no.text = ch.no;
                var nm = NewText("Name", row.transform, font, 28, TitleColor, TextAnchor.MiddleLeft);
                nm.fontStyle = FontStyle.Bold;
                Anchor((RectTransform)nm.transform, new Vector2(0, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(-260, 44), new Vector2(126, 0));
                nm.text = ch.name;
                var cnt = NewText("Count", row.transform, font, 20, SubColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)cnt.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(1, 0.5f), new Vector2(120, 40), new Vector2(-26, 0));
                cnt.text = ch.stages.Count + " 关";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                b.onClick.AddListener(() => OpenChapter(idx));
                rowLabels.Add(ch.no + " " + ch.name);
                rowCount++;
            }
            if (hintText != null) hintText.text = $"共 {chapters.Count} 章 · 选择章节查看关卡";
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
            for (int i = 0; i < ch.stages.Count; i++)
            {
                var st = ch.stages[i];
                var row = ListRow(92, RowBg);
                var no = NewText("No", row.transform, font, 23, SubColor, TextAnchor.MiddleLeft);
                no.fontStyle = FontStyle.Bold;
                Anchor((RectTransform)no.transform, new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(110, 40), new Vector2(20, 0));
                no.text = st.no;
                var nm = NewText("Name", row.transform, font, 26, TitleColor, TextAnchor.MiddleLeft);
                Anchor((RectTransform)nm.transform, new Vector2(0, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(0, 0.5f), new Vector2(-140, 44), new Vector2(128, 0));
                nm.text = string.IsNullOrEmpty(st.name) ? "（无关卡名）" : st.name;
                var go = NewText("Go", row.transform, font, 22, SubColor, TextAnchor.MiddleRight);
                Anchor((RectTransform)go.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                       new Vector2(1, 0.5f), new Vector2(60, 40), new Vector2(-18, 0));
                go.text = "▶";
                var b = row.AddComponent<Button>();
                b.targetGraphic = row.GetComponent<Image>();
                var scripts = st.scripts;
                b.onClick.AddListener(() => Play(scripts));
                rowLabels.Add(st.no + " " + st.name);
                rowCount++;
            }
            if (hintText != null) hintText.text = $"本章 {ch.stages.Count} 关 · 点击关卡播放剧情";
        }

        void BuildEventList()
        {
            ClearList();
            // 活动 banner 竖排（游戏 GrpEventMain：928×284，间距 400-284=116，banner 自带名称）
            const float bannerH = 190f;
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                int idx = i;
                var row = ListRowPlain(bannerH);
                var imgGo = new GameObject("Banner", typeof(RectTransform), typeof(Image));
                imgGo.transform.SetParent(row.transform, false);
                var irt = (RectTransform)imgGo.transform;
                Stretch(irt);
                var img = imgGo.GetComponent<Image>();
                img.raycastTarget = true;   // 整块 banner 就是按钮（截图里也是点图进活动）
                var sp = BannerSprite(ev.banner);
                if (sp != null) { img.sprite = sp; img.color = Color.white; }
                else { img.color = new Color(0.85f, 0.85f, 0.9f, 0.35f); }
                // 截图里每张 banner 有 1px 白色描边（游戏是 UIBak_0xx 的贴图边框，这里用 Outline 等价）
                var ol = imgGo.AddComponent<Outline>();
                ol.effectColor = new Color(1f, 1f, 1f, 0.55f);
                ol.effectDistance = new Vector2(1f, -1f);
                var b = imgGo.AddComponent<Button>();
                b.targetGraphic = img;
                b.onClick.AddListener(() => OpenEvent(idx));
                rowLabels.Add(ev.name);
                rowCount++;
            }
            if (hintText != null) hintText.text = $"共 {events.Count} 个活动 · 点击查看活动图鉴";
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
            // 截图（活动内单剧本选择）：标题条显示活动名，列表就是白色圆角按钮竖排，
            // 未解锁/无剧本的显示为灰底白字（我们这里对应「没有可播剧本」的条目）。
            for (int i = 0; i < ev.subs.Count; i++)
            {
                var sub = ev.subs[i];
                bool locked = sub.scripts.Count == 0;
                var row = ListRow(92, locked
                    ? new Color(0.60f, 0.60f, 0.63f, 0.92f)
                    : RowBg);
                var lab = NewText("Label", row.transform, font, 25,
                                  locked ? new Color(1f, 1f, 1f, 0.92f) : TitleColor,
                                  TextAnchor.MiddleCenter);
                Stretch((RectTransform)lab.transform);
                ((RectTransform)lab.transform).offsetMin = new Vector2(24, 0);
                ((RectTransform)lab.transform).offsetMax = new Vector2(-24, 0);
                lab.text = sub.label;
                if (!locked)
                {
                    var b = row.AddComponent<Button>();
                    b.targetGraphic = row.GetComponent<Image>();
                    var scripts = sub.scripts;
                    b.onClick.AddListener(() => Play(scripts));
                }
                else
                {
                    row.GetComponent<Image>().raycastTarget = false;
                }
                rowLabels.Add(sub.label);
                rowCount++;
            }
            if (hintText != null) hintText.text = ev.subs.Count + " 个剧情 · 点击播放";
        }

        void Play(List<string> scripts)
        {
            if (scripts == null || scripts.Count == 0) return;
            if (OnPlayRequested == null) { Debug.LogWarning("[TKFM] [memories] OnPlayRequested 未注入"); return; }
            Debug.Log("[TKFM] [memories] play " + string.Join(",", scripts));
            OnPlayRequested(new List<string>(scripts));
        }

        // ================================================================ 小工具
        /// <summary>白色圆角条（= 游戏 UIbtn_007 / UIBak 系列：白底 + 深紫文字，截图里的按钮样式）。</summary>
        GameObject ListRow(float h, Color color)
        {
            var go = Panel("Row", contentRt, color);
            var img = go.GetComponent<Image>();
            var sp = UiSprite("sub_item", "ui_bak_row.png", new Vector4(30, 30, 30, 30));
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Sliced;
                SliceTo(img, 1000f, 134f);
            }
            img.color = color;
            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = h;
            le.preferredWidth = RowW;
            return go;
        }

        /// <summary>透明行（活动 banner：图自己就是卡片，不需要底条）。</summary>
        GameObject ListRowPlain(float h)
        {
            var go = Panel("Row", contentRt, new Color(1, 1, 1, 0));
            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = h;
            le.preferredWidth = RowW;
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
