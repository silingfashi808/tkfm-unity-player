// 「回忆」板块（v2，2026-12-05）：按 UI_Memories prefab 序列化真值重做版式。
//
// 真值来源（work/out/disasm_mem/UI_Memories_nodes.{txt,json} + UI_Memories_full.json）：
//   · 设计基准 1142×2588（Timeline/Dark 的 sizeDelta 反推；CanvasScaler 按高度适配）。
//   · Background = ImgBG（1680×2688，bg1002 原图拉伸）+ Shadow（UIbak_021，340×340
//     border 169 的**径向 alpha**，黑 α=0.502：中心几乎不压暗、四周渐黑）+ Back（顶部
//     350 高 UIbak_001，黑 α=0.502）；Effect 粒子在 Shadow 之下。
//     2026-12-07 修正：此前把 Shadow 当成整屏均匀 50% 黑幕（sprite=null），导致背景暗一倍、
//     动态三角全被压掉；同时 9-slice 倍率用错（PPU=100 时应为 mult=1，不是 100）让所有
//     九宫格素材按整图拉伸——圆角/描边/阴影全部丢失。本轮两处都按 prefab 修正。
//   · 页签 BtnFemdom/BtnEvent：420×128 @ x=±275、中心距顶 280。Back 是 6px 白 α0.235；
//     只有选中页签显示 Now 组（6px 纯白下划线 + UIicon_023 纹章 α0.235 + UIbtn_012 箭头 +
//     UIbak_036 紫 #BA7EFF α0.784 铭牌）；文字 48 白、居中（Prefab Text 210,-64 pivot 0.5）。
//   · 标题条 EventTitle：全宽 122 高、中心距顶 440；UIbak_024 + 同图 α0.5 叠加；文字 48 白。
//   · 列表 GrpEventMain/GrpEventSub：1242×1858、中心 y=-115；滚动条 10 宽、
//     右边距 46、上下各 20；把手 20 宽（比轨道宽 10）白 + 蓝紫描边。
//   · 活动 banner：928×284、行距 400（间隙 116）、首行上边距 24；下层 970×340
//     UIbak_014 黑 α0.3137 右下投影（+20,-40）与 928×284 白 α0.196 底。
//   · 子剧情按钮：1000×134、行距 150（间隙 16）、首行上边距 25；UIbtn_007 白底 +
//     46 号 #4F4B71 居中；未记忆（无剧本）按钮按 Button disabled 色压暗。
//   · 返回键 BtnBack：276×120 @ (-13,-168)，UIbtn_043 自带箭头。
//
// 数据：memories.json（活动详情标题 = MemoriesStr[mainTitleID]，build_memories.py 写入）
// 素材：memories/ui/*.png + memories/ui/ui.json（真实 Sprite.m_Border）；banner/esNNN.png
// 播放：OnPlayRequested → CgPlayerBootstrap.PlayStoryPlaylist（loading → 预载 → StartScript）
// 层级：Canvas sortingOrder=1150（首页 1100 之上、设置弹窗 1200 之下）。
//
// 【2026-12-06 B1 素材兜底】根因：素材原先只从数据根读，而种子只在导入/更新管线里落地 ——
// 只升级 APK 不重新导入时，版式（代码）生效但素材（数据根）仍是旧版，新增种子（bg_raw/
// ui.json/banner_back2）永远进不来。现改为数据根优先、APK 内置种子兜底：
//   · UI 素材：memories/ui → Resources/UiSeed/memories_ui → gallery/ui|ui → UiSeed/gallery_ui|ui
//   · banner：memories/banner → Resources/MemoriesSeed/banner
//   · ui.json：数据根 memories/ui/ui.json → Resources/UiSeed/memories_ui/ui.json
//   · memories.json：数据根根级 → Resources/MemoriesSeed/memories.json
// 素材解析抽成 public static ResolveUiSprite/ResolveBannerSprite（静态缓存 + ReleaseResolvedSprites），
// 后续图鉴页可复用同款返回键/标题条/页签素材。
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
        // ---- 版式真值（UI_Memories prefab，单位 = 设计像素）
        const float DesignW = 1142f, DesignH = 2588f;
        const float ListW = 1242f, ListH = 1858f, ListCenterY = -115f;
        const float TitleBarH = 122f, TitleBarYFromTop = 440f;
        const float TabW = 420f, TabH = 128f, TabYFromTop = 280f, TabDX = 275f;
        const float BackW = 276f, BackH = 120f, BackX = -13f, BackY = -168f;
        const float BannerW = 928f, BannerH = 284f, BannerStep = 400f, BannerTopPad = 24f;
        const float SubW = 1000f, SubH = 134f, SubStep = 150f, SubTopPad = 25f;
        const float TrackW = 10f, TrackRight = 46f, TrackMarginY = 20f, HandleW = 20f;
        const int TitleFont = 48, TabFont = 48, RowFont = 46;
        const float BgW = 1680f, BgH = 2688f, TopDarkH = 350f;

        static readonly Color TitleColor = new Color(1f, 1f, 1f, 1f);
        static readonly Color RowTextColor = new Color(0.3098f, 0.2941f, 0.4431f, 1f);   // #4F4B71
        static readonly Color TabTitleColor = new Color(0.7294f, 0.4953f, 1f, 0.7843f);  // #BA7EFF 78%
        static readonly Color TabIconColor = new Color(1f, 1f, 1f, 0.2353f);
        static readonly Color TabBackColor = new Color(1f, 1f, 1f, 0.2353f);
        static readonly Color DisabledPlate = new Color(0.7843f, 0.7843f, 0.7843f, 0.502f);
        static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.502f);
        static readonly Color BannerShadowColor = new Color(0f, 0f, 0f, 0.3137f);

        public bool Visible { get; private set; }
        public Action OnCloseRequested;
        public Action<List<string>> OnPlayRequested;

        // ---- 只读探针（冒烟/出图断言）
        public int ChapterCount => chapters.Count;
        public int EventCount => events.Count;
        public int NowTab { get; private set; }          // 0=主线 1=活动
        public int NowView { get; private set; }         // 0=列表 1=章详情 2=活动详情
        public string NowTitle => titleText != null ? titleText.text : "";
        public int NowRowCount => rowCount;
        public string RowLabel(int i) => i >= 0 && i < rowLabels.Count ? rowLabels[i] : "";
        public string LastError { get; private set; }
        public bool Loaded => chapters.Count > 0 || events.Count > 0;
        /// <summary>ui.json 解析到的素材条目数（0 = 数据根与内置种子都没有；冒烟断言用）。</summary>
        public int UiManifestCount => uiManifest.Count;
        public Vector2 CanvasReference => new Vector2(DesignW, DesignH);
        public Vector2 TitleBarSize => titleBarRt != null ? titleBarRt.rect.size : Vector2.zero;
        public Vector2 TitleBarCenterFromTop => titleBarRt != null
            ? new Vector2(titleBarRt.anchoredPosition.x, -titleBarRt.anchoredPosition.y) : Vector2.zero;
        public Vector2 ListSize => listRootRt != null ? listRootRt.rect.size : Vector2.zero;
        public Vector2 ListCenterFromTop => listRootRt != null
            ? new Vector2(listRootRt.anchoredPosition.x, DesignH * 0.5f - listRootRt.anchoredPosition.y) : Vector2.zero;
        public Vector2 BannerItemSize => bannerItemSize;
        public Vector2 SubItemSize => subItemSize;
        public Vector2 TabSize => new Vector2(TabW, TabH);
        public Vector2 TabCenterFromTop(int i) => i >= 0 && i < tabBtn.Length && tabBtn[i] != null
            ? new Vector2(tabBtn[i].GetComponent<RectTransform>().anchoredPosition.x,
                          -tabBtn[i].GetComponent<RectTransform>().anchoredPosition.y)
            : Vector2.zero;
        public Vector2 BackButtonSize => new Vector2(BackW, BackH);
        public Vector2 BackButtonSizeCanvas => backGo != null ? ((RectTransform)backGo.transform).sizeDelta : Vector2.zero;
        public float BackCenterFromTop => backGo != null
            ? -((RectTransform)backGo.transform).anchoredPosition.y : -1f;
        public float BackLeft => backGo != null ? ((RectTransform)backGo.transform).anchoredPosition.x : 0f;
        public Vector2 ScrollTrackSize => scrollTrackRt != null ? scrollTrackRt.rect.size : Vector2.zero;
        public Vector2 ScrollHandleSize => scrollHandleRt != null ? scrollHandleRt.rect.size : Vector2.zero;
        public RectTransform RowForTest(int i) => contentRt != null && i >= 0 && i < contentRt.childCount
            ? contentRt.GetChild(i) as RectTransform : null;
        public bool TabNowVisible(int i) => i >= 0 && i < tabNow.Length && tabNow[i] != null && tabNow[i].activeSelf;

        // ---- 冒烟/出图入口（与真实点击同一段代码）
        public void ShowChapterForTest(int i) => OpenChapter(i);
        public void ShowEventForTest(int i) => OpenEvent(i);
        public void SwitchTabForTest(int i) => SwitchTab(i);
        public void ForceLayoutForTest()
        {
            Canvas.ForceUpdateCanvases();
            if (contentRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);
            Canvas.ForceUpdateCanvases();
            ApplyPendingScroll();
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

        GameObject canvasGo, rootGo;
        GameObject contentGo;
        RectTransform titleBarRt, listRootRt, contentRt, scrollTrackRt, scrollHandleRt;
        ScrollRect scroll;
        Text titleText;
        GameObject backGo;
        readonly Button[] tabBtn = new Button[2];
        readonly GameObject[] tabNow = new GameObject[2];
        readonly Text[] tabText = new Text[2];
        readonly Image[] tabBackStrip = new Image[2];
        bool hasRawBg;
        Vector2 bannerItemSize, subItemSize;

        /* 背景动态粒子（2026-12-06 任务 B2）：三组 uGUI 复刻 Effect（Glass/Dust/Ball），
         * 实现在 CgMemoriesFx（池化 RawImage + 固定随机种子 + prewarm）。 */
        CgMemoriesFx fx;
        /// <summary>粒子单位 → 画布 px（推断值，见 CgMemoriesFx 文件头；出图/微调用）。</summary>
        public const float FxUnit = CgMemoriesFx.FxUnit;
        public bool FxGlassAdditive => fx != null && fx.GlassAdditive;
        public int FxActiveCount(int group) => fx != null ? fx.ActiveCount(group) : 0;
        public int FxVisibleCount(int group) => fx != null ? fx.VisibleCount(group) : 0;
        public Vector2 FxSizeRange(int group) => fx != null ? fx.SizeRange(group) : Vector2.zero;
        public int FxDustFrame(int i) => fx != null ? fx.FrameOf(1, i) : -1;
        public float FxDustRotRate(int i) => fx != null ? fx.RotRateOf(1, i) : 0f;
        public List<int> FxDustFrames() => fx != null ? fx.Frames(1) : new List<int>();
        public List<float> FxDustRotRates() => fx != null ? fx.RotRates(1) : new List<float>();
        public float FxGlassAlphaAt(float t) => CgMemoriesFx.GlassAlpha(t);
        public float FxSparkleHdrAt(float t) => CgMemoriesFx.SparkleHdr(t);
        public void FxAdvanceForTest(float seconds) => fx?.Advance(seconds);

        // 数据
        sealed class StageRow { public int id; public string no, name; public List<string> scripts = new List<string>(); }
        sealed class ChapterRow { public int id; public string no, name; public List<StageRow> stages = new List<StageRow>(); }
        sealed class EventRow
        {
            public int mem, evType;
            public string name, title, desc, banner;
            public int[] date = new int[3];
            public List<SubRow> subs = new List<SubRow>();
        }
        sealed class SubRow { public int mark, titleId; public string label, quote; public List<string> scripts = new List<string>(); }

        readonly List<ChapterRow> chapters = new List<ChapterRow>();
        readonly List<EventRow> events = new List<EventRow>();
        /* 【2026-12-06 B1】素材改为「数据根优先 + APK 内置种子兜底」的**静态缓存**：
         * 只装新 APK、不重新导入时，数据根里的 memories/ui 仍是旧版（甚至没有 bg_raw/
         * ui.json），消费端必须自己回退 Resources/UiSeed/memories_ui、MemoriesSeed。
         * 静态缓存供后续图鉴页复用同款返回键/标题条/页签素材；释放走 ReleaseResolvedSprites()。 */
        static readonly Dictionary<string, Sprite> sharedSprites = new Dictionary<string, Sprite>();
        static readonly List<Texture2D> sharedTextures = new List<Texture2D>();
        readonly List<string> rowLabels = new List<string>();
        int rowCount;
        int selChapter = -1, selEvent = -1;
        string resRoot;
        List<string> rootsCache;

        // ui.json（真实九宫格 border / 素材尺寸）
        sealed class UiSpriteInfo { public string file; public Vector4 border; public int w, h; }
        readonly Dictionary<string, UiSpriteInfo> uiManifest = new Dictionary<string, UiSpriteInfo>();
        // 事件列表的滚动位置（游戏 MainEventItemClick 存 / SetEventMain 恢复）
        float savedEventScroll = 1f, pendingScroll = -1f;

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
            LoadUiManifest();
            BuildUi();
            canvasGo.SetActive(false);
        }

        // ================================================================ 数据
        void LoadData()
        {
            resRoot = null;
            rootsCache = null;
            foreach (var r in DataRoots())
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (File.Exists(Path.Combine(r, "memories.json"))) { resRoot = r; break; }
            }
            // 种子兜底时也给 banner/ui 一个根（DataRoots 里 webPublic/dataRoot 的顺序）
            if (resRoot == null && DataRoots().Count > 0) resRoot = DataRoots()[0];

            string diskText = null;
            if (resRoot != null)
            {
                string p = Path.Combine(resRoot, "memories.json");
                try { if (File.Exists(p)) diskText = File.ReadAllText(p); }
                catch (Exception e) { Debug.LogWarning("[TKFM] [memories] 读取 memories.json 失败: " + e.Message); }
            }
            if (diskText != null && ParseMemoriesJson(diskText, resRoot)) return;

            /* 【2026-12-06 B1】数据根缺 memories.json（或解析失败）→ 回退 APK 内置种子。
             * 场景：只升级 APK、不重新导入/更新的老数据根；种子只在导入管线落地，永远进不来。 */
            var seed = Resources.Load<TextAsset>("MemoriesSeed/memories.json");
            if (seed != null && ParseMemoriesJson(seed.text, "内置种子 MemoriesSeed/memories.json"))
            {
                Debug.Log("[TKFM] [memories] memories.json 回退内置种子");
                return;
            }
            LastError = "缺少 memories.json";
            Debug.LogWarning("[TKFM] [memories] 缺 memories.json（数据根与内置种子都没有）");
        }

        /// <summary>数据根候选（webPublic → dataRoot → resRoot，去重）。也供静态素材解析使用。</summary>
        List<string> DataRoots()
        {
            if (rootsCache != null) return rootsCache;
            var roots = new List<string>();
            void Add(string r) { if (!string.IsNullOrEmpty(r) && !roots.Contains(r)) roots.Add(r); }
            if (data != null) { Add(data.webPublic); Add(data.dataRoot); }
            Add(resRoot);
            rootsCache = roots;
            return roots;
        }

        bool ParseMemoriesJson(string text, string source)
        {
            try
            {
                chapters.Clear();
                events.Clear();
                var jo = JObject.Parse(text);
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
                        title = (string)e["title"] ?? "",
                        desc = (string)e["desc"] ?? "",
                        banner = (string)e["banner"] ?? "",
                    };
                    if (string.IsNullOrEmpty(ev.title)) ev.title = ev.name;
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
                Debug.Log($"[TKFM] [memories] {chapters.Count} 章 / {events.Count} 活动 root={source}");
                return true;
            }
            catch (Exception e)
            {
                LastError = "memories.json 解析失败: " + e.Message;
                Debug.LogWarning("[TKFM] [memories] " + LastError + " <- " + source);
                return false;
            }
        }

        /// <summary>测试/诊断：按「数据根优先、内置种子兜底」取 memories.json 文本；都没有返回 null。</summary>
        public static string ReadMemoriesJson(string dataRoot)
        {
            if (!string.IsNullOrEmpty(dataRoot))
            {
                string p = Path.Combine(dataRoot, "memories.json");
                try { if (File.Exists(p)) return File.ReadAllText(p); } catch { }
            }
            var seed = Resources.Load<TextAsset>("MemoriesSeed/memories.json");
            return seed != null ? seed.text : null;
        }

        bool ScriptExists(string sid)
        {
            if (string.IsNullOrEmpty(sid) || data == null) return false;
            // CgData.ScriptPath 已做「补零/不补零」归一（见其注释），别再自己拼文件名
            return data.HasScript(sid);
        }

        void LoadUiManifest()
        {
            uiManifest.Clear();
            foreach (var r in DataRoots())
            {
                foreach (var p in new[] { Path.Combine(r, "memories", "ui", "ui.json"),
                                          Path.Combine(r, "memories", "ui.json") })
                {
                    if (!File.Exists(p)) continue;
                    try
                    {
                        if (ParseUiManifest(File.ReadAllText(p), p)) return;
                    }
                    catch (Exception e) { Debug.LogWarning("[TKFM] [memories] ui.json 解析失败 " + p + ": " + e.Message); }
                }
            }
            /* 【2026-12-06 B1】数据根没有 ui.json → 回退 APK 内置种子。老数据根（12-03 批次）
             * 从来没有 ui.json，九宫格 border 只能走调用方代码缺省；新素材（banner_back2 等）
             * 的 border 也拿不到。种子兜底后只升 APK 也能拿到真值 border。 */
            var seed = Resources.Load<TextAsset>("UiSeed/memories_ui/ui.json");
            if (seed != null && ParseUiManifest(seed.text, "内置种子 UiSeed/memories_ui/ui.json")) return;
            Debug.LogWarning("[TKFM] [memories] 没有 ui.json（数据根与内置种子均缺），九宫格 border 走代码缺省");
        }

        bool ParseUiManifest(string json, string source)
        {
            var jo = JObject.Parse(json);
            var sprites = jo["sprites"] as JObject;
            var borders = jo["borders"] as JObject;
            if (sprites != null)
            {
                foreach (var kv in sprites)
                {
                    var info = new UiSpriteInfo
                    {
                        file = (string)kv.Value["file"] ?? (kv.Key + ".png"),
                        w = (int?)kv.Value["w"] ?? 0,
                        h = (int?)kv.Value["h"] ?? 0,
                    };
                    var b = borders != null ? borders[kv.Key] as JArray : null;
                    if (b != null && b.Count >= 4)
                        info.border = new Vector4((float)b[0], (float)b[1], (float)b[2], (float)b[3]);
                    uiManifest[kv.Key] = info;
                }
            }
            Debug.Log($"[TKFM] [memories] ui.json {uiManifest.Count} 项 <- {source}");
            return true;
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
            // 【2026-12-05】设计基准 = UI_Memories 的 1142×2588；按高度适配（与游戏一致：
            // 游戏截图 9:16 屏画布宽约 1455，页签间距/列表宽度全部对得上）。
            scaler.referenceResolution = new Vector2(DesignW, DesignH);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            rootGo = new GameObject("Root", typeof(RectTransform));
            rootGo.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)rootGo.transform);

            /* Background：ImgBG 1680×2688 原图拉伸（UITexture 真值），Shadow 径向暗角，
             * Back 顶部 350 高压暗。bg.png 是旧版"整屏均匀压暗"的合成图（错），
             * 有 bg_raw.png（数据根或 APK 内置种子兜底）才按游戏三层叠；没有则退回旧图且不加暗角。 */
            var bgRaw = UiSprite("bg_raw", "bg.png", Vector4.zero);
            var bgSp = bgRaw != null ? bgRaw : UiSprite("bg", null, Vector4.zero);
            hasRawBg = bgRaw != null;
            var bgGo = Panel("ImgBG", rootGo.transform, Color.white);
            var bgRt = (RectTransform)bgGo.transform;
            bgRt.anchorMin = bgRt.anchorMax = bgRt.pivot = new Vector2(0.5f, 0.5f);
            bgRt.sizeDelta = new Vector2(BgW, BgH);
            var bgImg = bgGo.GetComponent<Image>();
            bgImg.sprite = bgSp;
            bgImg.color = bgSp != null ? Color.white : new Color(0.07f, 0.06f, 0.12f, 1f);
            bgImg.type = Image.Type.Simple;
            bgImg.raycastTarget = true;

            BuildEffect(bgGo.transform);

            if (hasRawBg)
            {
                /* 【2026-12-07 修正】Shadow 真值 = UIBak_021（340×340，径向 alpha：中心 10、
                 * 边缘 255，border 169）+ 黑 α=0.502。之前把它当成"整屏均匀压暗"（sprite=null）
                 * 导致背景比游戏暗一倍、动态三角/光片全被压掉。恢复 prefab 原样：
                 * 九宫格拉伸（border 169 1:1），中心几乎不压暗、四周 50% 黑。 */
                var shadeGo = Panel("Shadow", rootGo.transform, ShadowColor);
                Stretch((RectTransform)shadeGo.transform);
                var shadeImg = shadeGo.GetComponent<Image>();
                shadeImg.sprite = UiSprite("shadow", null, new Vector4(169, 169, 169, 169));
                shadeImg.type = Image.Type.Sliced;
                shadeImg.pixelsPerUnitMultiplier = 1f;
                shadeImg.raycastTarget = false;
            }

            // Background/Back：顶部 350 设计像素再压一层黑 α0.502（游戏截图顶部更暗）
            var topGo = Panel("TopDark", rootGo.transform, ShadowColor);
            var topRt = (RectTransform)topGo.transform;
            topRt.anchorMin = new Vector2(0, 1); topRt.anchorMax = new Vector2(1, 1);
            topRt.pivot = new Vector2(0.5f, 1);
            topRt.sizeDelta = new Vector2(0, TopDarkH);
            topRt.anchoredPosition = Vector2.zero;
            var topImg = topGo.GetComponent<Image>();
            topImg.sprite = UiSprite("panel", null, new Vector4(10, 10, 10, 10));
            topImg.type = Image.Type.Sliced;
            topImg.pixelsPerUnitMultiplier = 1f;   // 素材 PPU=1 → border 1:1 设计像素
            topImg.raycastTarget = false;

            // 返回键（UIbtn_043 自带箭头；-13,-168 是 prefab 真值，左缘故意出屏一点）
            // 【2026-12-06 任务 C】几何/素材走共享页头构件（K=1 = 回忆页设计帧原值）。
            backGo = CgPageChrome.BuildBackButton(rootGo.transform,
                                                  UiSprite("btn_back", "btn_back.png", Vector4.zero),
                                                  1f, PressBack, "BtnBack");

            // 页签：主线 / 活动（游戏是 调教/活动；选中态 Now 组 = 下划线+纹章+箭头+铭牌）
            BuildTab(0, "主线", -TabDX);
            BuildTab(1, "活动", TabDX);

            // 标题条 EventTitle：全宽 122 高，中心距顶 440；同图叠加 α0.5
            // 【2026-12-06 任务 C】走共享页头构件（K=1），几何/字号/9-slice 乘数与旧实现一致。
            var tbGo = CgPageChrome.BuildTitleBand(
                rootGo.transform,
                UiSprite("title_bg", "ui_bak_panel.png", new Vector4(35, 35, 35, 35)),
                font, 1f, "主线回忆", out titleText);
            titleBarRt = (RectTransform)tbGo.transform;

            // 列表 GrpEventMain/Sub：1242×1858 @ (0,-115)
            BuildList();

            if (chapters.Count > 0) BuildMainList();
            else BuildEmpty();
            SetTabVisual();
        }

        void BuildTab(int idx, string label, float x)
        {
            var go = Panel("Tab" + idx, rootGo.transform, new Color(1, 1, 1, 0));
            var rt = (RectTransform)go.transform;
            /* prefab BtnFemdom/BtnEvent：锚点 (0.5,1)、**pivot (0.5,0.5)**、pos y=-280
             * → 中心距顶 280（不是顶边 280）。旧写法把 pivot 写成 1，整块页签低了 64。 */
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(TabW, TabH);
            rt.anchoredPosition = new Vector2(x, -TabYFromTop);
            var img = go.GetComponent<Image>();
            img.raycastTarget = true;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            int tab = idx;
            btn.onClick.AddListener(() => SwitchTab(tab));
            tabBtn[idx] = btn;

            // Back：底部 6px 白 α0.235（未选中也能看到淡线）
            var backGo = Panel("Back", go.transform, TabBackColor);
            var backRt = (RectTransform)backGo.transform;
            backRt.anchorMin = new Vector2(0, 0); backRt.anchorMax = new Vector2(1, 0);
            backRt.pivot = new Vector2(0.5f, 0);
            backRt.sizeDelta = new Vector2(0, 6);
            backRt.anchoredPosition = Vector2.zero;
            backGo.GetComponent<Image>().raycastTarget = false;
            tabBackStrip[idx] = backGo.GetComponent<Image>();

            // Now 组（只有选中页签显示）——【2026-12-06 任务 C】共享页头构件（K=1）：
            // 6 亮线 + UIicon_023 纹章 + UIbtn_012 箭头（Z 90°）+ UIBak_036 紫铭牌。
            var nowGo = CgPageChrome.BuildTabNowDecor(
                rt,
                UiSprite("tab_icon", "ui_bak_panel.png", Vector4.zero),
                UiSprite("tab_up", "ui_bak_panel.png", Vector4.zero),
                UiSprite("tab_title", "ui_bak_panel.png", Vector4.zero),
                1f, TabW, idx == 0 ? 295f : 309f);
            tabNow[idx] = nowGo;

            var t = NewText("Text", go.transform, font, TabFont, Color.white, TextAnchor.MiddleCenter);
            Anchor((RectTransform)t.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(0.5f, 0.5f), new Vector2(229, 100), Vector2.zero);
            t.text = label;
            tabText[idx] = t;
        }

        void BuildList()
        {
            var listGo = new GameObject("List", typeof(RectTransform), typeof(ScrollRect));
            listGo.transform.SetParent(rootGo.transform, false);
            listRootRt = (RectTransform)listGo.transform;
            listRootRt.anchorMin = listRootRt.anchorMax = listRootRt.pivot = new Vector2(0.5f, 0.5f);
            listRootRt.sizeDelta = new Vector2(ListW, ListH);
            listRootRt.anchoredPosition = new Vector2(0, ListCenterY);
            scroll = listGo.GetComponent<ScrollRect>();

            var viewport = Panel("Viewport", listGo.transform, new Color(0, 0, 0, 0));
            var vrt = (RectTransform)viewport.transform;
            Stretch(vrt);
            viewport.AddComponent<RectMask2D>();
            viewport.GetComponent<Image>().raycastTarget = true;

            contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentRt = (RectTransform)contentGo.transform;
            contentRt.SetParent(vrt, false);
            contentRt.anchorMin = new Vector2(0, 1); contentRt.anchorMax = new Vector2(1, 1);
            contentRt.pivot = new Vector2(0.5f, 1); contentRt.sizeDelta = new Vector2(0, 0);
            contentRt.anchoredPosition = Vector2.zero;
            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(0, 0, 0, 0);   // 每页在 ClearList 后重设真值 padding
            vlg.spacing = 0;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = false;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;
            contentGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = vrt; scroll.content = contentRt;
            scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Elastic;
            scroll.scrollSensitivity = 40;

            // Scrollbar Vertical：10 宽、右缩 46、上下 20；把手 20 宽（比轨道宽）
            var trackGo = Panel("ScrollTrack", listGo.transform, new Color(0, 0, 0, 0.2353f));
            scrollTrackRt = (RectTransform)trackGo.transform;
            scrollTrackRt.anchorMin = new Vector2(1, 0); scrollTrackRt.anchorMax = new Vector2(1, 1);
            scrollTrackRt.pivot = new Vector2(1, 1);
            scrollTrackRt.sizeDelta = new Vector2(TrackW, -2 * TrackMarginY);
            scrollTrackRt.anchoredPosition = new Vector2(-TrackRight, -TrackMarginY);
            var trackImg = trackGo.GetComponent<Image>();
            trackImg.sprite = UiSprite("scrollbar", null, new Vector4(10, 10, 10, 10));
            /* 轨道只有 10 设计像素宽，而 sprite border 左右各 10：9-slice 会把内容区挤成负宽度，
             * 这里用 Simple 直接拉伸 24×24 的圆角条（观感与游戏截图一致）。 */
            trackImg.type = Image.Type.Simple;
            trackImg.raycastTarget = true;

            var handleGo = Panel("Handle", trackGo.transform, Color.white);
            scrollHandleRt = (RectTransform)handleGo.transform;
            scrollHandleRt.anchorMin = new Vector2(0.5f, 1); scrollHandleRt.anchorMax = new Vector2(0.5f, 1);
            scrollHandleRt.pivot = new Vector2(0.5f, 1);
            scrollHandleRt.sizeDelta = new Vector2(HandleW, 100);
            scrollHandleRt.anchoredPosition = Vector2.zero;
            var handleImg = handleGo.GetComponent<Image>();
            handleImg.sprite = UiSprite("handle", null, new Vector4(10, 10, 10, 10));
            // 20 宽 = 左右 border 之和（10+10），上下 border 10 保留圆头、中段按高度拉伸。
            handleImg.type = Image.Type.Sliced;
            handleImg.pixelsPerUnitMultiplier = 1f;
            handleImg.raycastTarget = false;
            var ho = handleGo.AddComponent<Outline>();
            ho.effectColor = new Color(0.305f, 0.314f, 0.509f, 0.30f);
            ho.effectDistance = new Vector2(1, -1);
        }

        /// <summary>背景 Effect 三组粒子（真值见 CgMemoriesFx 文件头）。</summary>
        void BuildEffect(Transform parent)
        {
            var glass = UiSprite("Glass__Ef_gradient2_alpha", null, Vector4.zero);
            var dust = UiSprite("Sparkle1__Dust_001_alpha", null, Vector4.zero);
            var ball = UiSprite("Sparkle__Ball_Blur_02", null, Vector4.zero);
            fx = new CgMemoriesFx(parent, glass, dust, ball);
        }

        void OnDestroy()
        {
            fx?.Dispose();
            fx = null;
        }

        void Update()
        {
            if (!Visible) return;
            fx?.Advance(Time.unscaledDeltaTime);   // 背景 Effect（页面隐藏时随 Visible 暂停）
            TickScrollHandle();
            ApplyPendingScroll();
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
            scrollHandleRt.sizeDelta = new Vector2(HandleW, h);
            float t = 1f - Mathf.Clamp01(scroll.verticalNormalizedPosition);
            scrollHandleRt.anchoredPosition = new Vector2(0, -(trackH - h) * t);
        }

        void ApplyPendingScroll()
        {
            if (pendingScroll < 0f || scroll == null || contentRt == null) return;
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRt);
            scroll.verticalNormalizedPosition = Mathf.Clamp01(pendingScroll);
            pendingScroll = -1f;
        }

        void SetTabVisual()
        {
            for (int i = 0; i < 2; i++)
            {
                bool on = NowTab == i;
                if (tabNow[i] != null) tabNow[i].SetActive(on);
                if (tabText[i] != null) tabText[i].color = Color.white;
                if (tabBackStrip[i] != null)
                    tabBackStrip[i].color = on ? new Color(1, 1, 1, 0f) : TabBackColor;
            }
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
                if (NowTab == 0) BuildMainList(); else BuildEventList(true);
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
            if (idx == 0) BuildMainList(); else BuildEventList(false);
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
            var vlg = contentGo != null ? contentGo.GetComponent<VerticalLayoutGroup>() : null;
            if (vlg == null && contentRt != null) vlg = contentRt.GetComponent<VerticalLayoutGroup>();
            if (vlg != null) { vlg.padding = new RectOffset(0, 0, 0, 0); vlg.spacing = 0; }
        }

        VerticalLayoutGroup ContentVlg()
        {
            return contentRt != null ? contentRt.GetComponent<VerticalLayoutGroup>() : null;
        }

        void BuildEmpty()
        {
            ClearList();
            var vlg = ContentVlg();
            if (vlg != null) { vlg.padding = new RectOffset(0, 0, (int)SubTopPad, 24); vlg.spacing = (int)(SubStep - SubH); }
            var row = SubRowObject("没有可播放的剧情", false, null);
            var t = row.GetComponentInChildren<Text>();
            if (t != null) t.text = string.IsNullOrEmpty(LastError) ? "没有可播放的剧情" : LastError;
        }

        void BuildMainList()
        {
            ClearList();
            PendingEventScrollReset();
            var vlg = ContentVlg();
            if (vlg != null) { vlg.padding = new RectOffset(0, 0, (int)SubTopPad, 24); vlg.spacing = (int)(SubStep - SubH); }
            for (int i = 0; i < chapters.Count; i++)
            {
                var ch = chapters[i];
                int idx = i;
                string label = string.IsNullOrEmpty(ch.name) ? ch.no : ch.no + "　" + ch.name;
                var row = SubRowObject(label, true, () => OpenChapter(idx));
                rowLabels.Add(ch.no + " " + ch.name);
                rowCount++;
            }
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
            PendingEventScrollReset();
            var vlg = ContentVlg();
            if (vlg != null) { vlg.padding = new RectOffset(0, 0, (int)SubTopPad, 24); vlg.spacing = (int)(SubStep - SubH); }
            for (int i = 0; i < ch.stages.Count; i++)
            {
                var st = ch.stages[i];
                string label = string.IsNullOrEmpty(st.name) ? st.no : st.no + "　" + st.name;
                var scripts = st.scripts;
                var row = SubRowObject(label, scripts.Count > 0, () => Play(scripts));
                rowLabels.Add(st.no + " " + st.name);
                rowCount++;
            }
        }

        void BuildEventList(bool restore)
        {
            ClearList();
            var vlg = ContentVlg();
            if (vlg != null)
            {
                vlg.padding = new RectOffset(0, 0, (int)BannerTopPad, (int)BannerTopPad);
                vlg.spacing = (int)(BannerStep - BannerH);
            }
            if (!restore) savedEventScroll = 1f;
            pendingScroll = restore ? savedEventScroll : -1f;
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                int idx = i;
                BannerRowObject(ev, () => OpenEvent(idx));
                rowLabels.Add(ev.name);
                rowCount++;
            }
        }

        void OpenEvent(int idx)
        {
            if (idx < 0 || idx >= events.Count) return;
            if (NowTab == 1 && scroll != null) savedEventScroll = scroll.verticalNormalizedPosition;
            selEvent = idx; NowView = 2;
            var ev = events[idx];
            if (titleText != null) titleText.text = string.IsNullOrEmpty(ev.title) ? ev.name : ev.title;
            BuildSubList(ev);
        }

        void BuildSubList(EventRow ev)
        {
            ClearList();
            PendingEventScrollReset();
            var vlg = ContentVlg();
            if (vlg != null) { vlg.padding = new RectOffset(0, 0, (int)SubTopPad, 24); vlg.spacing = (int)(SubStep - SubH); }
            for (int i = 0; i < ev.subs.Count; i++)
            {
                var sub = ev.subs[i];
                bool on = sub.scripts.Count > 0;
                var scripts = sub.scripts;
                SubRowObject(sub.label, on, on ? (Action)(() => Play(scripts)) : null);
                rowLabels.Add(sub.label);
                rowCount++;
            }
        }

        void PendingEventScrollReset()
        {
            pendingScroll = -1f;
        }

        void Play(List<string> scripts)
        {
            if (scripts == null || scripts.Count == 0) return;
            if (OnPlayRequested == null) { Debug.LogWarning("[TKFM] [memories] OnPlayRequested 未注入"); return; }
            Debug.Log("[TKFM] [memories] play " + string.Join(",", scripts));
            OnPlayRequested(new List<string>(scripts));
        }

        // ================================================================ 条目
        /// <summary>活动 banner 行：投影(970×340) + 白底(928×284) + 图(928×284)。</summary>
        void BannerRowObject(EventRow ev, Action onClick)
        {
            var row = new GameObject("BannerRow", typeof(RectTransform), typeof(Image));
            row.transform.SetParent(contentRt, false);
            var rt = (RectTransform)row.transform;
            rt.sizeDelta = new Vector2(BannerW, BannerH);
            var le = row.AddComponent<LayoutElement>();
            le.preferredWidth = BannerW; le.preferredHeight = BannerH; le.minHeight = BannerH;
            var hit = row.GetComponent<Image>();
            hit.color = new Color(1, 1, 1, 0);   // 透明热区（比 banner 图大 0，图本身覆盖整行）
            hit.raycastTarget = true;
            var btn = row.AddComponent<Button>();
            btn.targetGraphic = hit;
            if (onClick != null) btn.onClick.AddListener(() => onClick());
            bannerItemSize = new Vector2(BannerW, BannerH);

            /* prefab 里 banner 下层还有 970×340 的 Back2（UIbak_014 黑 α0.3137，+20,-40 偏移）
             * 与 928×284 的 Back1（白 α0.196）。但游戏实机截图里 banner 右下只有贴着图的
             * 2~3px 细阴影、没有那块大暗板（实际运行时条目模板与 prefab 占位不同/Back2 被关）。
             * 以实机观感为准：只留 banner 图 + 自带的 GradientOutline 细描边。 */

            // banner 图 928×284（UITexture；GradientOutline 黑色 α0.058 / (2,-2)）
            var imgGo = PanelImage("MainTexture", row.transform, BannerSprite(ev.banner),
                                   Color.white, new Vector2(BannerW, BannerH), Vector2.zero);
            var img = imgGo.GetComponent<Image>();
            if (img.sprite == null) { img.color = new Color(0.85f, 0.85f, 0.9f, 0.35f); }
            img.raycastTarget = false;
            var ol = imgGo.AddComponent<Outline>();
            ol.effectColor = new Color(0, 0, 0, 0.058f);
            ol.effectDistance = new Vector2(2, -2);
        }

        /// <summary>白底按钮行（子剧情 / 主线章节 / 关卡）：1000×134，UIbtn_007，46 号 #4F4B71。</summary>
        GameObject SubRowObject(string label, bool enabled, Action onClick)
        {
            var go = Panel("Row", contentRt, enabled ? Color.white : DisabledPlate);
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = new Vector2(SubW, SubH);
            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = SubW; le.preferredHeight = SubH; le.minHeight = SubH;
            var img = go.GetComponent<Image>();
            img.sprite = UiSprite("sub_item", "ui_bak_row.png", new Vector4(50, 86, 50, 18));
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 1f;
            img.raycastTarget = enabled;
            if (enabled)
            {
                var b = go.AddComponent<Button>();
                b.targetGraphic = img;
                if (onClick != null) b.onClick.AddListener(() => onClick());
            }
            var t = NewText("Text", go.transform, font, RowFont, RowTextColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)t.transform);
            // Prefab BtnStory/Text：anchor 全拉伸、sizeDelta (-72,-10)、anchoredPosition y=+5
            ((RectTransform)t.transform).offsetMin = new Vector2(36, 10);
            ((RectTransform)t.transform).offsetMax = new Vector2(-36, 0);
            // Prefab BtnStory/Text：m_HorizontalOverflow=0 / m_VerticalOverflow=0（Wrap+Truncate）
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.text = label;
            subItemSize = new Vector2(SubW, SubH);
            return go;
        }

        // ================================================================ 素材
        Sprite UiSprite(string key, string fallbackFile, Vector4 fallbackBorder)
        {
            UiSpriteInfo info;
            uiManifest.TryGetValue(key, out info);
            var border = info != null ? info.border : fallbackBorder;
            return ResolveUiSprite(DataRoots(), key, fallbackFile, border);
        }

        Sprite BannerSprite(string banner) => ResolveBannerSprite(DataRoots(), banner);

        /// <summary>
        /// 按 key 取回忆页 UI 素材（public：后续图鉴页复用同款返回键/标题条/页签）：
        ///   ① &lt;dataRoot&gt;/memories/ui/&lt;key&gt;.png（数据根优先，手工投递的新素材生效）
        ///   ② APK 内置 Resources/UiSeed/memories_ui/&lt;key&gt;
        ///   ③ 旧数据根回退：&lt;dataRoot&gt;/gallery/ui|ui/&lt;fallbackFile&gt;
        ///   ④ 内置回退：Resources/UiSeed/gallery_ui|ui/&lt;fallbackFile&gt;
        /// 静态缓存；释放走 ReleaseResolvedSprites()。
        /// </summary>
        public static Sprite ResolveUiSprite(string dataRoot, string key, Vector4 fallbackBorder)
            => ResolveUiSprite(string.IsNullOrEmpty(dataRoot) ? null : new[] { dataRoot },
                               key, null, fallbackBorder);

        static readonly string[] FallbackSeedDirs = { "UiSeed/gallery_ui/", "UiSeed/ui/" };
        static readonly string[] EmptyRoots = new string[0];

        static Sprite ResolveUiSprite(IList<string> roots, string key, string fallbackFile, Vector4 border)
        {
            if (string.IsNullOrEmpty(key)) return null;
            foreach (var r in roots ?? EmptyRoots)
            {
                string p = Path.Combine(r, "memories", "ui", key + ".png");
                if (File.Exists(p)) return LoadSharedFile(p, border);
            }
            /* TextAsset 名带原扩展名（*.png.bytes → "xxx.png"），种子路径必须补 .png。
             * （2026-12-06 冒烟实测：漏扩展名时 Resources.Load 返回 null → 兜底失效） */
            var seed = Resources.Load<TextAsset>("UiSeed/memories_ui/" + key + ".png");
            if (seed != null) return LoadSharedBytes(seed.bytes, "UiSeed/memories_ui/" + key + ".png", border);
            if (!string.IsNullOrEmpty(fallbackFile))
            {
                foreach (var r in roots ?? EmptyRoots)
                {
                    string p = Path.Combine(r, "gallery", "ui", fallbackFile);
                    if (File.Exists(p)) return LoadSharedFile(p, border);
                    p = Path.Combine(r, "ui", fallbackFile);
                    if (File.Exists(p)) return LoadSharedFile(p, border);
                }
                foreach (var resDir in FallbackSeedDirs)
                {
                    var ta = Resources.Load<TextAsset>(resDir + fallbackFile);
                    if (ta != null) return LoadSharedBytes(ta.bytes, resDir + fallbackFile, border);
                }
            }
            return null;
        }

        /// <summary>banner 同理：数据根 memories/banner 优先，缺图回退内置 MemoriesSeed/banner。</summary>
        public static Sprite ResolveBannerSprite(string dataRoot, string banner)
            => ResolveBannerSprite(string.IsNullOrEmpty(dataRoot) ? null : new[] { dataRoot }, banner);

        static Sprite ResolveBannerSprite(IList<string> roots, string banner)
        {
            if (string.IsNullOrEmpty(banner)) return null;
            foreach (var r in roots ?? EmptyRoots)
            {
                string p = Path.Combine(r, "memories", "banner", banner + ".png");
                if (File.Exists(p)) return LoadSharedFile(p, Vector4.zero);
            }
            var seed = Resources.Load<TextAsset>("MemoriesSeed/banner/" + banner + ".png");
            return seed != null
                ? LoadSharedBytes(seed.bytes, "MemoriesSeed/banner/" + banner + ".png", Vector4.zero)
                : null;
        }

        // ---- 静态缓存（跨实例；运行期 UI 存活到进程结束，测试/显式释放走 ReleaseResolvedSprites）
        static Sprite LoadSharedFile(string path, Vector4 border)
        {
            string ck = "f|" + path + "|" + BorderKey(border);
            if (sharedSprites.TryGetValue(ck, out var cached)) return cached;
            Sprite sp = null;
            try { sp = LoadSharedSprite(File.ReadAllBytes(path), border, Path.GetFileNameWithoutExtension(path)); }
            catch (Exception e) { Debug.LogWarning("[TKFM] [memories] 素材读取失败 " + path + ": " + e.Message); }
            sharedSprites[ck] = sp;
            return sp;
        }

        static Sprite LoadSharedBytes(byte[] bytes, string id, Vector4 border)
        {
            string ck = "b|" + id + "|" + BorderKey(border);
            if (sharedSprites.TryGetValue(ck, out var cached)) return cached;
            var sp = LoadSharedSprite(bytes, border, Path.GetFileNameWithoutExtension(id));
            sharedSprites[ck] = sp;
            return sp;
        }

        static string BorderKey(Vector4 b) => b.x + "," + b.y + "," + b.z + "," + b.w;

        static Sprite LoadSharedSprite(byte[] bytes, Vector4 border, string name)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes)) { DestroyNow(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = name;
            sharedTextures.Add(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sp.name = name;
            return sp;
        }

        /// <summary>统一释放静态素材缓存（冒烟/切数据根时调用；运行期 UI 不调用）。</summary>
        public static void ReleaseResolvedSprites()
        {
            foreach (var sp in sharedSprites.Values) DestroyNow(sp);
            sharedSprites.Clear();
            foreach (var t in sharedTextures) DestroyNow(t);
            sharedTextures.Clear();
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

        GameObject MakeImage(string name, Transform parent, Sprite sp, Color color,
                             Vector2 size, Vector2 amin, Vector2 amax, Vector2 pivot,
                             Vector2 pos, Action onClick)
        {
            var go = Panel(name, parent, Color.white);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = amin; rt.anchorMax = amax; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
            var img = go.GetComponent<Image>();
            img.sprite = sp; img.color = color;
            img.type = Image.Type.Simple;
            img.raycastTarget = true;
            if (onClick != null)
            {
                var b = go.AddComponent<Button>();
                b.targetGraphic = img;
                b.onClick.AddListener(() => onClick());
            }
            return go;
        }

        /// <summary>居中锚定的图片节点（PreFab 里这些子节点都是 anchor/pivot=0.5 + anchoredPosition）。</summary>
        GameObject PanelImage(string name, Transform parent, Sprite sp, Color color, Vector2 size, Vector2 pos)
        {
            var go = Panel(name, parent, color);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;
            var img = go.GetComponent<Image>();
            img.sprite = sp;
            img.type = Image.Type.Simple;
            img.raycastTarget = false;
            return go;
        }

        GameObject NewImage(string name, Transform parent, Sprite sp, Color color, Vector2 size,
                            Vector2 amin, Vector2 amax, Vector2 pivot, Vector2 pos)
        {
            var go = Panel(name, parent, color);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = amin; rt.anchorMax = amax; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
            var img = go.GetComponent<Image>();
            img.sprite = sp;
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
