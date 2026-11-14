// 首页（CgHomeUi）+ 内嵌设置子页（2026-11-14 新增）。
//
// 定位：播放器的起始界面。CgPlayerBootstrap 在 OpenGalleryOnStart=true 时以首页开场
//（不再自动开图鉴）；=false（编辑器菜单「播放指定剧本」直接看片）时不建本组件。
// 三个入口：
//   CG鉴赏   → 触发 OnOpenGallery（Bootstrap 注入：Home.Hide + Gallery.Open + 菜单键联动照旧）
//   设置     → 打开同一画布内的设置子页：4 条音轨（主音量/BGM/音效/角色声 =
//              CgAudioSys track 0..3 的 master/bgm/se/voice）；环绕音效(track 4)不进首页，
//              仍是 CgSettingsUi 弹窗（5 轨 + 静音）的职责。改动即时生效
//              audio.SetVolume；确定 = PlayerPrefs 持久化，取消 = snapshot 回滚
//             （audio.LoadState，与 CgSettingsUi.Open/Close 同一套）。
//   播放小节（F3/F4，2026-11-14）：音轨行下面两行 —— 帧率（30/60/120 三段式按钮，
//              选中档 skin blue 填充）与「自动时点击推进」（右侧 toggle 开关，
//              复用 CgSettingsUi 静音行的 ui_btn_toggle/ui_btn_toggle_on + ON/OFF 文字做法）。
//              这两行没有「取消回滚」语义：按下即经 Bootstrap 注入的回调立即生效并
//              持久化（见 OnFpsChanged / OnClickAdvanceChanged），打开子页时从
//              PlayerPrefs 回填（音量行仍走 CgAudioSys + snapshot）。播放中的
//              CgSettingsUi 弹窗是游戏复刻件，不加这两项。
//   数据小节（2026-11-14）：「游戏数据包」行 —— label 左 + 右侧「导入/更新」丝带按钮
//              （ui_btn_apply 整图拉伸，同首页大按钮做法）。点击 → PressDataImport：
//              冒烟/外部注入走 OnDataImportRequested，运行时内置协程
//              CgUpdateImportFlow.Run（系统文件选择器选 zip → 解包/换入 → 结果页，
//              沿用首次导入的 SAF 链路与 AndroidImportUi 覆盖层）。
//   角色鉴赏 → 未实现：Android 真机用系统 Toast（com.unity3d.player.UnityPlayer.currentActivity
//              + android.widget.Toast，runOnUiThread + LENGTH_SHORT）；编辑器/PC 退化为
//              本画布内的小横幅（白底圆角、深色字、1.6s 后 0.4s 淡出，unscaled time），
//              两种路径都 Debug.Log。
//
// 层级：自带 Canvas sortingOrder=1100 —— 图鉴(1000)之上、CgSettingsUi 设置弹窗(1200)之下
//       （M 键/菱形菜单键唤出的设置弹窗盖在首页上属预期），加载提示(2000)/致命错误(9999)仍在其上。
//
// 输入契约（实现在 CgPlayerBootstrap.HandleInput，本类不读键盘）：
//   Home.Visible 时输入整体不透传；Esc 无操作（不退出程序）；
//   设置子页打开（SettingsVisible）时 Esc = 取消（回滚 snapshot）。
//
// 皮肤：与 CgSettingsUi.FindUiRoot 同口径 —— data.webPublic/ui 优先、data.dataRoot/ui 兜底，
//       skin.json 的 colors/sprites（ui_bak_panel/ui_bak_row/ui_bak_white/ui_btn_apply/
//       ui_btn_cancel/ui_bak_handle）；白底面板、淡蓝点缀（skin 的 blue/title 色），按钮文字深色。
//       9-slice 口径照抄 CgSettingsUi.SliceTo：sprite 以 PPU=100 创建，
//       pixelsPerUnitMultiplier = 100k，k = min(控件宽/设计宽, 控件高/设计高)；
//       ui_bak_panel 的设计尺寸与设置弹窗同源（1142×2060，游戏 1242 设计宽口径）。
//
// 持久化：PlayerPrefs 键必须与 CgSettingsUi 成套一致：
//   "tkfm.cg.settings.v1" + ".vol." + CgAudioSys.TrackKeys[i]（i=0..3） 与 ".muted"。
//   CgSettingsUi.PrefKey 是 private 常量，这里只能用同样字面量 —— 两处需同步，不要改 CgSettingsUi。
//   muted 标志本页不读不写（CgSettingsUi.LoadPrefs 在 Bootstrap 里先于本组件把完整状态
//   灌进同一个 CgAudioSys，首页只需保证音量键成套写入）。
//   F3/F4 的播放配置用独立命名空间（与音量键分开，键名常量 public 给 Bootstrap 读/写）：
//   "tkfm.cg.player.v1.fps"（int 30/60/120，默认 60）、"tkfm.cg.player.v1.clickAdv"（int 1/0，默认 1）。
//
// 版式：首页不用嵌套 LayoutGroup（CgSettingsUi 的坑：嵌套布局组首帧只算外层，子级停在
//       RectTransform 默认的 100x100），标题与 3 个大按钮全部锚点比例定位，版式确定性优先；
//       设置子页结构与 CgSettingsUi 相同（Content → Rows 纵向布局 + 底部按钮 SliceIn 锚定），
//       重建用两遍 LayoutRebuilder.ForceRebuildLayoutImmediate。
// Headless：不建任何画布（不参入批跑），所有显隐/设置接口均为 no-op。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgHomeUi : MonoBehaviour
    {
        // ---- 常量（版式以 720×1600 参考分辨率推导，锚点比例定位）----
        static readonly string[] TrackLabels = { "主音量", "BGM", "音效", "角色声" };   // = CgSettingsUi.TrackLabels[0..3]；环绕音效(4)不进首页
        static readonly string[] HomeButtonNames = { "BtnGallery", "BtnSettings", "BtnChara" };
        static readonly string[] HomeButtonLabels = { "CG鉴赏", "设置", "角色鉴赏" };
        // 3 个大按钮中心的纵向锚点（首页白面板高度比例）
        static readonly float[] BtnAnchorY = { 0.66f, 0.48f, 0.30f };
        // PlayerPrefs 键前缀：与 CgSettingsUi.PrefKey（private）字面量完全一致，两处需同步。
        const string PrefKey = "tkfm.cg.settings.v1";
        // ---- F3/F4 播放配置（独立命名空间，与音量键 tkfm.cg.settings.v1.* 分开）：
        //      fps = 目标帧率档位（30/60/120，默认 60；120 是游戏原本没有的档位）；
        //      clickAdv = 自动播放时点击是否仍推进（1=是[默认]/0=否）。
        //      Bootstrap 负责读键应用（targetFrameRate / Runner.ClickAdvancesInAuto），
        //      并在注入的回调里持久化 —— 本类只建 UI、回填与转发。
        public const string PrefPlayerKey = "tkfm.cg.player.v1";
        public const string PrefFps = PrefPlayerKey + ".fps";
        public const string PrefClickAdv = PrefPlayerKey + ".clickAdv";
        public const int DefaultFps = 60;
        public const int DefaultClickAdv = 1;
        public static readonly int[] FpsChoices = { 30, 60, 120 };
        const string HomeTitle = "天下布魔 CG 播放器";
        const string NotImplementedText = "功能暂时未实现";
        const float PanelW = 620f, PanelH = 920f;    // 首页白面板（画布 720×1600 参考系下的尺寸）
        const float BtnW = 460f, BtnH = 128f;        // 首页大按钮
        const float ROW_H = 88f, ROW_GAP = 14f;      // 设置子页行尺寸（同 CgSettingsUi）
        const float TRACK_H = 10f;                   // 音量轨道/填充条的高度（胶囊直径，同 CgSettingsUi）
        const float BannerHoldSeconds = 1.6f;        // 横幅全亮显示时长（unscaled）
        const float BannerFadeSeconds = 0.4f;        // 之后的淡出时长（共 ~2.0s 消失）
        // ui_bak_panel 的设计尺寸（游戏 1242 设计宽口径；CgSettingsUi.SliceTo 对 CanvasSetting
        // 面板用的同一对数值，9-slice 边框随控件尺寸等比换算）
        const float PanelDesignW = 1142f, PanelDesignH = 2060f;

        // ================================================================ 对外状态
        public bool Visible => canvasGo != null && canvasGo.activeSelf;
        public bool SettingsVisible => settingsRoot != null && settingsRoot.activeSelf;
        public bool IsHeadless { get; private set; }
        public bool CanvasCreated => canvasGo != null;
        public int CanvasOrder => canvasGo != null ? canvasGo.GetComponent<Canvas>().sortingOrder : -1;

        /// <summary>Bootstrap 注入的「进 CG 图鉴」回调（Home.Hide + Gallery.Open + 菜单键联动）。</summary>
        public Action OnOpenGallery;

        /// <summary>
        /// F3：Bootstrap 注入的「帧率档位变更」回调 —— 立即应用 targetFrameRate 并持久化
        /// 到 PrefFps（CgPlayerBootstrap.SetTargetFps）。
        /// </summary>
        public Action<int> OnFpsChanged;

        /// <summary>
        /// F4：Bootstrap 注入的「自动时点击推进」开关回调 —— 立即写 Runner.ClickAdvancesInAuto
        /// 并持久化到 PrefClickAdv（CgPlayerBootstrap.SetClickAdvancesInAuto）。
        /// </summary>
        public Action<bool> OnClickAdvanceChanged;

        /// <summary>
        /// 「导入/更新游戏数据包」入口的注入点（冒烟用 flag 拦截）。null 时 PressDataImport
        /// 走内置协程 CgUpdateImportFlow.Run。
        /// </summary>
        public Action OnDataImportRequested;

        public int SliderCount => sliders.Count;
        public string TitleLabel => titleText != null ? titleText.text : "";
        public string ButtonLabel(int i) => i >= 0 && i < homeBtnTexts.Count ? homeBtnTexts[i].text : "";
        public int HomeButtonCount => homeButtons.Count;
        public string SliderLabel(int i) => i >= 0 && i < TrackLabels.Length ? TrackLabels[i] : "";
        public Slider SliderAt(int i) => i >= 0 && i < sliders.Count ? sliders[i] : null;
        public float SliderValue(int i) => i >= 0 && i < sliders.Count ? sliders[i].value : -1f;

        // ---- F3/F4 验收接口（edit-mode 冒烟断言用）
        public int FpsButtonCount => fpsButtons.Count;
        public string FpsButtonLabel(int i) => i >= 0 && i < fpsTexts.Count ? fpsTexts[i].text : "";
        public int FpsSelectedIndex => fpsSelected;
        public int FpsSelectedValue => fpsSelected >= 0 && fpsSelected < FpsChoices.Length
            ? FpsChoices[fpsSelected] : -1;
        public bool ClickAdvancesUi => clickAdvOn;                  // 「自动时点击推进」的 UI 态
        public string ClickAdvToggleText => clickAdvText != null ? clickAdvText.text : "";

        // ---- 数据小节验收接口（edit-mode 冒烟断言用）
        public bool DataImportRowBuilt => dataImportText != null;
        public string DataImportButtonLabel => dataImportText != null ? dataImportText.text : "";
        public bool DataImportFlowRunning => dataFlowRunning;

        // 最近一次「未实现」提示的文案（Toast/横幅共用）；横幅当前透明度（edit-mode 冒烟断言用）
        public string ToastShownText { get; private set; }
        public bool ToastActive => bannerGo != null && bannerGo.activeSelf;
        public float ToastAlpha => bannerImage != null && bannerGo != null && bannerGo.activeSelf
            ? bannerImage.color.a : 0f;

        CgData data;
        CgAudioSys audio;
        Font font;
        string uiRoot;
        JObject skin;
        readonly Dictionary<string, Color> skinColors = new Dictionary<string, Color>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly List<Texture2D> texCache = new List<Texture2D>();
        readonly List<Slider> sliders = new List<Slider>();
        readonly List<Text> valueTexts = new List<Text>();
        readonly List<Button> homeButtons = new List<Button>();
        readonly List<Text> homeBtnTexts = new List<Text>();
        readonly List<Button> fpsButtons = new List<Button>();      // F3：帧率三段按钮
        readonly List<Image> fpsImages = new List<Image>();         // 选中态改色用
        readonly List<Text> fpsTexts = new List<Text>();            // 档位文字（30/60/120）
        Image clickAdvBg;                                           // F4：toggle 底图（toggle/toggleOn 换图）
        Text clickAdvText;
        bool clickAdvOn = true;                                     // 「自动时点击推进」UI 态（默认 ON）
        int fpsSelected = 1;                                        // FpsChoices 的索引（默认 60）
        Text dataImportText;                                        // 数据小节：按钮文字
        bool dataFlowRunning;                                       // 导入/更新流程进行中（防重复拉起）

        GameObject canvasGo, panelGo, settingsRoot, settingsPanelGo, rowsGo, playbackRowsGo, bannerGo;
        Text titleText, bannerText;
        Image bannerImage;
        Sprite circleSprite;
        float[] snapshotVol;
        bool snapshotMuted;
        bool building;                   // 构建 UI 期间屏蔽 Slider 回调（CgSettingsUi 同款闸门）
        float bannerShownAt = -1f;

        // ================================================================ 初始化
        public static CgHomeUi Create(CgPlayerBootstrap boot, CgData d, CgAudioSys a, Font f)
        {
            var go = new GameObject("CgHomeUi");
            var ui = go.AddComponent<CgHomeUi>();
            ui.Initialize(boot, d, a, f);
            return ui;
        }

        public void Initialize(CgPlayerBootstrap boot, CgData d, CgAudioSys a, Font f)
        {
            data = d;
            audio = a;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            IsHeadless = boot != null && boot.Headless;
            if (IsHeadless) return;      // 无头批跑不建画布，显隐/设置接口全部 no-op
            uiRoot = FindUiRoot();
            LoadSkin();
            BuildUi();
            LoadPrefs();
            SyncSliders();
            SyncPlaybackPrefs();         // F3/F4：播放两行初始态（键缺省 = 60 / ON）
            canvasGo.SetActive(false);   // 默认隐藏，由 Bootstrap 的 Show() 显式打开
        }

        // 与 CgSettingsUi.FindUiRoot 同口径：PC 优先 webPublic，APK 用 dataRoot
        string FindUiRoot()
        {
            foreach (var r in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var p = Path.Combine(r, "ui");
                if (Directory.Exists(p)) return p;
            }
            return null;
        }

        void LoadSkin()
        {
            if (uiRoot == null) return;
            var p = Path.Combine(uiRoot, "skin.json");
            if (!File.Exists(p)) return;
            try
            {
                skin = JObject.Parse(File.ReadAllText(p));
                var colors = skin["colors"] as JObject;
                if (colors != null)
                    foreach (var kv in colors) skinColors[kv.Key] = ParseCss(kv.Value.ToString());
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [home] skin.json 解析失败: " + e.Message); }
        }

        Color C(string key, Color fallback)
        {
            Color c;
            return skinColors.TryGetValue(key, out c) ? c : fallback;
        }

        static Color ParseCss(string s)
        {
            if (string.IsNullOrEmpty(s)) return Color.white;
            s = s.Trim();
            if (s.StartsWith("#"))
            {
                Color c;
                return ColorUtility.TryParseHtmlString(s, out c) ? c : Color.white;
            }
            if (s.StartsWith("rgba"))
            {
                int a = s.IndexOf('('), b = s.LastIndexOf(')');
                if (a < 0 || b <= a) return Color.white;
                var p = s.Substring(a + 1, b - a - 1).Split(',');
                if (p.Length < 4) return Color.white;
                return new Color(
                    float.Parse(p[0], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[1], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[2], CultureInfo.InvariantCulture) / 255f,
                    float.Parse(p[3], CultureInfo.InvariantCulture));
            }
            return Color.white;
        }

        // ================================================================ 皮肤资源（CgSettingsUi 同款）
        Sprite Get(string key)
        {
            Sprite cached;
            if (spriteCache.TryGetValue(key, out cached)) return cached;
            string file = null;
            var arr = skin != null ? skin["sprites"]?[key]?["border"] as JArray : null;
            var node = skin != null ? skin["sprites"]?[key] : null;
            if (node != null) file = (string)node["file"];
            if (string.IsNullOrEmpty(file)) file = FallbackFile(key);
            Vector4 border = arr != null && arr.Count >= 4
                ? new Vector4((float)arr[0], (float)arr[1], (float)arr[2], (float)arr[3])
                : FallbackBorder(key);
            var tex = LoadTex(file);
            if (tex == null) { spriteCache[key] = null; return null; }
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sp.name = key;
            spriteCache[key] = sp;
            return sp;
        }

        Texture2D LoadTex(string file)
        {
            if (uiRoot == null || string.IsNullOrEmpty(file)) return null;
            var p = Path.Combine(uiRoot, file);
            if (!File.Exists(p)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p))) { DestroyNow(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = file;
            texCache.Add(tex);
            return tex;
        }

        static string FallbackFile(string key)
        {
            switch (key)
            {
                case "panel": return "ui_bak_panel.png";
                case "row": return "ui_bak_row.png";
                case "white": return "ui_bak_white.png";
                case "handle": return "ui_bak_handle.png";
                case "apply": return "ui_btn_apply.png";
                case "cancel": return "ui_btn_cancel.png";
                case "toggle": return "ui_btn_toggle.png";
                case "toggleOn": return "ui_btn_toggle_on.png";
                default: return null;
            }
        }

        static Vector4 FallbackBorder(string key)   // [left, bottom, right, top]，抄自 UI_Avg
        {
            switch (key)
            {
                case "panel": return new Vector4(123, 123, 123, 123);
                case "row": return new Vector4(23, 23, 23, 23);
                case "white": return new Vector4(10, 10, 10, 10);
                case "apply": case "cancel": return new Vector4(230, 0, 180, 0);
                case "toggle": case "toggleOn": return new Vector4(50, 86, 50, 18);   // 抄自 CgSettingsUi
                default: return Vector4.zero;
            }
        }

        // ================================================================ 构建
        void BuildUi()
        {
            building = true;
            canvasGo = new GameObject("CgHomeCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1100;   // 图鉴 1000 < 首页 1100 < 设置弹窗 1200（加载 2000 / 致命错误 9999 仍在其上）
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;      // 与 CgGallery/CgSettingsUi 一致：以高度为基准
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgHomeEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            BuildHomePage();
            BuildSettingsPage();
            BuildBanner();
            ApplySlicing();              // 子页按 active 状态建好、切好 9-slice 再关
            settingsRoot.SetActive(false);
            building = false;
        }

        void BuildHomePage()
        {
            // 背景：近黑底（与设置截图背景同色系），挡住下层的播放画面残影
            var bg = Panel("Backdrop", canvasGo.transform, new Color(0.10f, 0.08f, 0.13f, 1f));
            Stretch((RectTransform)bg.transform);

            // 白面板：ui_bak_panel 9-slice（设计尺寸见 PanelDesignW/H 注释）
            panelGo = Panel("Panel", canvasGo.transform, Color.white);
            var prt = (RectTransform)panelGo.transform;
            prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0.5f, 0.5f);
            prt.sizeDelta = new Vector2(PanelW, PanelH);
            var pi = panelGo.GetComponent<Image>();
            pi.sprite = Get("panel"); pi.type = Image.Type.Sliced;

            // 标题：居中，skin title 色（淡蓝紫 #4D4785）
            titleText = NewText("Title", panelGo.transform, font, 46,
                                C("title", new Color(0.302f, 0.278f, 0.522f)), TextAnchor.MiddleCenter);
            titleText.text = HomeTitle;
            titleText.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)titleText.transform,
                   new Vector2(0.5f, 0.84f), new Vector2(0.5f, 0.84f), new Vector2(0.5f, 0.5f),
                   new Vector2(PanelW - 60f, 80f), Vector2.zero);

            // 3 个大按钮：丝带整图拉伸（同 CgSettingsUi.Bottom 的 ui_btn_apply 口径），文字深色。
            // 不用嵌套 LayoutGroup：锚点比例定位（面板高度 0.66/0.48/0.30），版式确定性优先。
            for (int i = 0; i < HomeButtonNames.Length; i++)
            {
                var go = Panel(HomeButtonNames[i], panelGo.transform, Color.white);
                var brt = (RectTransform)go.transform;
                var ay = new Vector2(0.5f, BtnAnchorY[i]);
                brt.anchorMin = ay; brt.anchorMax = ay; brt.pivot = new Vector2(0.5f, 0.5f);
                brt.sizeDelta = new Vector2(BtnW, BtnH);
                var img = go.GetComponent<Image>();
                img.sprite = Get("apply"); img.type = Image.Type.Simple;   // 丝带整图拉伸，不做 9-slice
                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                int idx = i;
                btn.onClick.AddListener(() => PressHomeButton(idx));
                var t = NewText("Text", go.transform, font, 36,
                                C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
                t.text = HomeButtonLabels[i];
                t.fontStyle = FontStyle.Bold;
                Stretch((RectTransform)t.transform);
                homeButtons.Add(btn);
                homeBtnTexts.Add(t);
            }
        }

        void BuildSettingsPage()
        {
            // 全屏遮罩（显示时盖住首页按钮层）+ 白面板（宽=屏宽、高=80% 屏高，同 CgSettingsUi 弹窗）
            settingsRoot = Panel("SettingsPage", canvasGo.transform, C("mask", new Color(0, 0, 0, 0.502f)));
            Stretch((RectTransform)settingsRoot.transform);
            settingsPanelGo = Panel("Panel", settingsRoot.transform, Color.white);
            var prt = (RectTransform)settingsPanelGo.transform;
            prt.anchorMin = new Vector2(0, 0.10f);
            prt.anchorMax = new Vector2(1, 0.90f);
            prt.offsetMin = prt.offsetMax = Vector2.zero;
            var pi = settingsPanelGo.GetComponent<Image>();
            pi.sprite = Get("panel"); pi.type = Image.Type.Sliced;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(settingsPanelGo.transform, false);
            var crt = (RectTransform)content.transform;
            Stretch(crt);
            crt.offsetMin = new Vector2(30, 20); crt.offsetMax = new Vector2(-30, -20);
            var vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(40, 40, 34, 20);
            vlg.spacing = 14;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;

            var title = NewText("Title", content.transform, font, 40,
                                C("title", new Color(0.302f, 0.278f, 0.522f)), TextAnchor.MiddleCenter);
            title.text = "设置"; title.fontStyle = FontStyle.Bold;
            AddLayout(title.gameObject, 72);

            // 4 条音轨（track 0..3，无环绕音效）
            rowsGo = new GameObject("Rows", typeof(RectTransform), typeof(VerticalLayoutGroup));
            rowsGo.transform.SetParent(content.transform, false);
            AddLayout(rowsGo, TrackLabels.Length * ROW_H + (TrackLabels.Length - 1) * ROW_GAP);
            var rlg = rowsGo.GetComponent<VerticalLayoutGroup>();
            rlg.spacing = ROW_GAP;
            rlg.childAlignment = TextAnchor.UpperCenter;
            rlg.childControlWidth = true; rlg.childForceExpandWidth = true;
            rlg.childControlHeight = true; rlg.childForceExpandHeight = false;
            for (int i = 0; i < TrackLabels.Length; i++) NewTrackRow(i);

            // ---- F3/F4「播放」小节：帧率（30/60/120 三段按钮）+ 自动时点击推进（toggle）。
            //      加在 4 条音轨行下面，行高/间距与音轨行同款；单独一个纵向容器，
            //      高度先算死（2 行 + 1 间距），与 Rows 同一套版式确定性优先。
            playbackRowsGo = new GameObject("PlaybackRows", typeof(RectTransform), typeof(VerticalLayoutGroup));
            playbackRowsGo.transform.SetParent(content.transform, false);
            AddLayout(playbackRowsGo, 2 * ROW_H + ROW_GAP);
            var plg = playbackRowsGo.GetComponent<VerticalLayoutGroup>();
            plg.spacing = ROW_GAP;
            plg.childAlignment = TextAnchor.UpperCenter;
            plg.childControlWidth = true; plg.childForceExpandWidth = true;
            plg.childControlHeight = true; plg.childForceExpandHeight = false;
            NewFpsRow(playbackRowsGo.transform);
            NewClickAdvRow(playbackRowsGo.transform);

            // ---- 数据小节：「游戏数据包」行（label 左 + 「导入/更新」按钮右），2026-11-14。
            //      直接挂 content（单行，无需独立容器），与 CgSettingsUi 的静音行同款做法。
            NewDataImportRow(content.transform);

            var sep = Panel("Sep", content.transform, C("lineTint", new Color(0.439f, 0.439f, 0.439f, 0.502f)));
            sep.GetComponent<Image>().raycastTarget = false;
            AddLayout(sep, 2);

            // ---- 取消 / 确定：整枚「丝带」按钮整图拉伸（= CgSettingsUi.Bottom 的做法）。
            //      底部两键不用 HorizontalLayoutGroup：嵌套布局组首帧只算外层，子级会停在
            //      RectTransform 默认的 100x100。按比例锚定，版式确定性更好。
            var bottom = new GameObject("Bottom", typeof(RectTransform));
            bottom.transform.SetParent(content.transform, false);
            AddLayout(bottom, 84);
            var cancelBtn = MakeSkinButton("BtnCancel", bottom.transform, "cancel", "取消", 84, 0, CancelSettings);
            var applyBtn = MakeSkinButton("BtnApply", bottom.transform, "apply", "确定", 84, 0, ApplySettings);
            SliceIn((RectTransform)bottom.transform, cancelBtn, 0f, 0.46f);
            SliceIn((RectTransform)bottom.transform, applyBtn, 0.54f, 1f);
        }

        GameObject NewRowBackground(string name, Transform parent)
        {
            var row = Panel(name, parent, C("rowTint", new Color(0.302f, 0.278f, 0.522f, 0.071f)));
            var img = row.GetComponent<Image>();
            img.sprite = Get("row"); img.type = Image.Type.Sliced;
            img.raycastTarget = false;
            AddLayout(row, ROW_H);
            return row;
        }

        // 与 CgSettingsUi.NewTrackRow 同款：label 左 / 胶囊 Slider 中 / 数值右
        void NewTrackRow(int track)
        {
            var row = NewRowBackground("Track_" + CgAudioSys.TrackKeys[track], rowsGo.transform);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = TrackLabels[track];
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            var sgo = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
            sgo.transform.SetParent(row.transform, false);
            var srt = (RectTransform)sgo.transform;
            srt.anchorMin = new Vector2(0, 0.5f); srt.anchorMax = new Vector2(1, 0.5f);
            srt.pivot = new Vector2(0.5f, 0.5f);
            srt.sizeDelta = new Vector2(-380, 48);
            srt.anchoredPosition = new Vector2(48, 0);

            // 轨道：固定 10 高的胶囊，两端圆角；raycastTarget=true 让点轨道也能拖动
            var bg = Panel("Background", sgo.transform, Color.clear);
            var bgi = bg.GetComponent<Image>(); bgi.raycastTarget = true; bgi.color = Color.clear;
            var brt = (RectTransform)bg.transform;
            brt.anchorMin = new Vector2(0, 0.5f); brt.anchorMax = new Vector2(1, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(-46, TRACK_H);
            brt.anchoredPosition = Vector2.zero;
            MakeCapsule(brt, C("trackTint", new Color(0, 0, 0, 0.196f)), TRACK_H);

            var fa = new GameObject("Fill Area", typeof(RectTransform));
            fa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)fa.transform);
            ((RectTransform)fa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)fa.transform).offsetMax = new Vector2(-23, 0);
            // Fill 只当容器：Slider 会把它的 anchorMax.x 拉成当前值，真正画条的是子节点 Bar
            var fill = new GameObject("Fill", typeof(RectTransform));
            fill.transform.SetParent(fa.transform, false);
            var frt = (RectTransform)fill.transform;
            frt.anchorMin = Vector2.zero; frt.anchorMax = Vector2.one;
            frt.offsetMin = frt.offsetMax = Vector2.zero;
            var bar = Panel("Bar", fill.transform, Color.clear);
            var fi = bar.GetComponent<Image>(); fi.raycastTarget = false;
            var bart = (RectTransform)bar.transform;
            bart.anchorMin = new Vector2(0, 0.5f); bart.anchorMax = new Vector2(1, 0.5f);
            bart.pivot = new Vector2(0.5f, 0.5f);
            bart.sizeDelta = new Vector2(0, TRACK_H); bart.anchoredPosition = Vector2.zero;
            MakeCapsule(bart, C("blue", new Color(0.180f, 0.729f, 0.973f)), TRACK_H);

            var hsa = new GameObject("Handle Slide Area", typeof(RectTransform));
            hsa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)hsa.transform);
            ((RectTransform)hsa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)hsa.transform).offsetMax = new Vector2(-23, 0);
            // 手柄：Slider 会把 handleRect 上下 anchor 拉满（正圆会被拉成椭圆），
            // 所以 handleRect 只当容器，正圆由里面的 Dot 固定 26x26 画。
            var handle = Panel("Handle", hsa.transform, Color.clear);
            var hi0 = handle.GetComponent<Image>(); hi0.raycastTarget = false;
            var hrt = (RectTransform)handle.transform;
            hrt.anchorMin = new Vector2(0, 0); hrt.anchorMax = new Vector2(0, 1);
            hrt.pivot = new Vector2(0.5f, 0.5f);
            hrt.sizeDelta = Vector2.zero; hrt.anchoredPosition = Vector2.zero;

            var dot = Panel("Dot", handle.transform, Color.white);
            var hi = dot.GetComponent<Image>();
            hi.sprite = Get("handle"); hi.type = Image.Type.Simple; hi.preserveAspect = true;
            var drt = (RectTransform)dot.transform;
            drt.anchorMin = new Vector2(0.5f, 0.5f); drt.anchorMax = new Vector2(0.5f, 0.5f);
            drt.pivot = new Vector2(0.5f, 0.5f);
            drt.sizeDelta = new Vector2(26, 26); drt.anchoredPosition = Vector2.zero;
            dot.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.35f);

            var sl = sgo.GetComponent<Slider>();
            sl.fillRect = frt;
            sl.handleRect = hrt;
            sl.targetGraphic = hi;
            sl.direction = Slider.Direction.LeftToRight;
            sl.minValue = 0f; sl.maxValue = 1f; sl.wholeNumbers = false;
            int idx = track;
            sl.onValueChanged.AddListener(v => OnSliderChanged(idx, v));
            sliders.Add(sl);

            var val = NewText("Val", row.transform, font, 30,
                              C("value", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleRight);
            Anchor((RectTransform)val.transform, new Vector2(1, 0), new Vector2(1, 1),
                   new Vector2(1, 0.5f), new Vector2(90, 0), new Vector2(-24, 0));
            val.text = "100";
            valueTexts.Add(val);
        }

        // F3：帧率行 —— label 左（同音轨行）+ 右侧三段式按钮 30/60/120。
        // 选中档用 skin blue 色填充 + 白字，未选中用 rowTint 浅底 + label 色字（同行风格）。
        void NewFpsRow(Transform parent)
        {
            var row = NewRowBackground("Fps", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "帧率";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            // 三段按钮容器：从 label 右缘（214）拉伸到行右缘 -24，高 56 垂直居中
            var group = new GameObject("Choices", typeof(RectTransform));
            group.transform.SetParent(row.transform, false);
            var grt = (RectTransform)group.transform;
            grt.anchorMin = new Vector2(0, 0.5f); grt.anchorMax = new Vector2(1, 0.5f);
            grt.pivot = new Vector2(0.5f, 0.5f);
            grt.sizeDelta = new Vector2(-(190 + 24) - 24, 56);   // 左缩进 214、右缩进 24
            grt.anchoredPosition = new Vector2(((190 + 24) - 24) / 2f, 0);

            for (int i = 0; i < FpsChoices.Length; i++)
            {
                var b = Panel("Fps" + FpsChoices[i], group.transform, Color.white);
                var brt = (RectTransform)b.transform;
                // 三等分 + 4px 缝隙（首尾贴边不留外缝）
                brt.anchorMin = new Vector2(i / (float)FpsChoices.Length, 0f);
                brt.anchorMax = new Vector2((i + 1) / (float)FpsChoices.Length, 1f);
                brt.offsetMin = new Vector2(i == 0 ? 0f : 4f, 0f);
                brt.offsetMax = new Vector2(i == FpsChoices.Length - 1 ? 0f : -4f, 0f);
                var img = b.GetComponent<Image>();
                var btn = b.AddComponent<Button>();
                btn.targetGraphic = img;
                var t = NewText("Text", b.transform, font, 28, Color.white, TextAnchor.MiddleCenter);
                t.text = FpsChoices[i].ToString();
                Stretch((RectTransform)t.transform);
                int idx = i;
                btn.onClick.AddListener(() => PressFpsButton(idx));
                fpsButtons.Add(btn);
                fpsImages.Add(img);
                fpsTexts.Add(t);
            }
            SetFpsSelected(fpsSelected);   // 构建期先按默认（60）上色
        }

        // F4：「自动时点击推进」行 —— label 左 + 右侧 toggle 开关，
        // 复用 CgSettingsUi 静音行的做法（ui_btn_toggle/ui_btn_toggle_on 换图 + ON/OFF 文字）。
        void NewClickAdvRow(Transform parent)
        {
            var row = NewRowBackground("ClickAdv", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "自动时点击推进";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(240, 0), new Vector2(24, 0));

            var mb = Panel("BtnClickAdv", row.transform, Color.white);
            clickAdvBg = mb.GetComponent<Image>();
            clickAdvBg.sprite = Get("toggle"); clickAdvBg.type = Image.Type.Sliced;
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(220, 64), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = clickAdvBg;
            btn.onClick.AddListener(PressClickAdvToggle);
            clickAdvText = NewText("TextClickAdv", mb.transform, font, 26,
                                   C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            clickAdvText.text = "ON";
            Stretch((RectTransform)clickAdvText.transform);
        }

        // 数据小节：「游戏数据包」行 —— label 左（同音轨行）+ 右侧「导入/更新」丝带按钮
        // （ui_btn_apply 整图拉伸，尺寸/锚点同 F4 toggle 行的 220×64）。
        void NewDataImportRow(Transform parent)
        {
            var row = NewRowBackground("DataPkg", parent);
            var lab = NewText("Label", row.transform, font, 30,
                              C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            lab.text = "游戏数据包";
            Anchor((RectTransform)lab.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(190, 0), new Vector2(24, 0));

            var mb = Panel("BtnDataImport", row.transform, Color.white);
            var img = mb.GetComponent<Image>();
            img.sprite = Get("apply"); img.type = Image.Type.Simple;   // 丝带整图拉伸，不做 9-slice
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(220, 64), new Vector2(-24, 0));
            var btn = mb.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(PressDataImport);
            dataImportText = NewText("TextDataImport", mb.transform, font, 26,
                                     C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            dataImportText.text = "导入 / 更新";
            Stretch((RectTransform)dataImportText.transform);
        }

        void BuildBanner()
        {
            // 「未实现」横幅：白底圆角（ui_bak_white 9-slice）+ 深色字，画布内底部居中；
            // raycastTarget=false 不挡点击，仅编辑器/PC 使用（Android 走系统 Toast）
            bannerGo = Panel("Banner", canvasGo.transform, Color.white);
            bannerImage = bannerGo.GetComponent<Image>();
            bannerImage.sprite = Get("white"); bannerImage.type = Image.Type.Sliced;
            bannerImage.raycastTarget = false;
            var brt = (RectTransform)bannerGo.transform;
            brt.anchorMin = new Vector2(0.5f, 0.14f); brt.anchorMax = new Vector2(0.5f, 0.14f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(440, 76);
            bannerText = NewText("Text", bannerGo.transform, font, 30,
                                 C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            bannerText.text = NotImplementedText;
            Stretch((RectTransform)bannerText.transform);
            bannerGo.SetActive(false);
        }

        // ================================================================ 显隐与入口
        public void Show()
        {
            if (IsHeadless || canvasGo == null) return;
            canvasGo.SetActive(true);
            HideBanner();
            if (settingsRoot != null) settingsRoot.SetActive(false);   // 回到纯首页（无待回滚的改动）
            ApplySlicing();
            Debug.Log("[TKFM] [home] show");
        }

        public void Hide()
        {
            if (IsHeadless || canvasGo == null) return;
            canvasGo.SetActive(false);
            Debug.Log("[TKFM] [home] hide");
        }

        public void OpenGallery()
        {
            if (OnOpenGallery == null) { Debug.LogWarning("[TKFM] [home] OnOpenGallery 未注入"); return; }
            OnOpenGallery();
        }

        // 首页 3 个按钮的统一落点（Button.onClick 与冒烟直接调用共用）
        public void PressHomeButton(int i)
        {
            switch (i)
            {
                case 0: OpenGallery(); break;
                case 1: OpenSettingsPage(); break;
                case 2: ShowNotImplemented(); break;
            }
        }

        // ================================================================ 设置子页
        public void OpenSettingsPage()
        {
            if (IsHeadless || settingsRoot == null || SettingsVisible) return;
            snapshotVol = audio != null ? audio.VolumesCopy() : null;   // 取消回滚的 snapshot（CgSettingsUi.Open 同款）
            snapshotMuted = audio != null && audio.IsMuted;
            HideBanner();
            settingsRoot.SetActive(true);
            ApplySlicing();
            SyncSliders();
            SyncPlaybackPrefs();   // F3/F4：播放两行从 PlayerPrefs 回填（音量行走 CgAudioSys）
            Debug.Log("[TKFM] [home] settings open");
        }

        public void ApplySettings()
        {
            if (!SettingsVisible) return;
            SavePrefs();
            settingsRoot.SetActive(false);
            Debug.Log("[TKFM] [home] settings apply");
        }

        public void CancelSettings()
        {
            if (!SettingsVisible) return;
            if (audio != null && snapshotVol != null) audio.LoadState(snapshotVol, snapshotMuted);
            settingsRoot.SetActive(false);
            SyncSliders();               // 回填滑条，下次打开显示回滚后的值
            Debug.Log("[TKFM] [home] settings cancel");
        }

        /// <summary>关闭设置子页（Esc / 通用关闭入口）。本页只有取消语义，等价于 CancelSettings。</summary>
        public void CloseSettingsPage() => CancelSettings();

        void OnSliderChanged(int track, float v)
        {
            // 构建期闸门：Canvas 首次布局重建会让 Slider 以 0 回调一次，
            // 不挡住就会把 4 条轨道的音量全写成 0（CgSettingsUi 同款坑）。
            if (building) return;
            if (audio != null) audio.SetVolume(track, v);   // 即时生效到分轨总线
            if (track < valueTexts.Count) valueTexts[track].text = Mathf.RoundToInt(v * 100).ToString();
        }

        public void SyncSliders()
        {
            if (audio == null) return;
            for (int i = 0; i < sliders.Count; i++)
            {
                sliders[i].SetValueWithoutNotify(audio.VolumeOf(i));
                if (i < valueTexts.Count) valueTexts[i].text = Mathf.RoundToInt(audio.VolumeOf(i) * 100).ToString();
            }
        }

        // PlayerPrefs 键与 CgSettingsUi 成套一致（见文件头注释）：.vol.master/.vol.bgm/.vol.se/.vol.voice + .muted
        void SavePrefs()
        {
            if (audio == null) return;
            for (int i = 0; i < TrackLabels.Length; i++)   // i=0..3（环绕音效不在本页，键留给 CgSettingsUi）
                PlayerPrefs.SetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], audio.VolumeOf(i));
            PlayerPrefs.SetInt(PrefKey + ".muted", audio.IsMuted ? 1 : 0);
            PlayerPrefs.Save();
        }

        void LoadPrefs()
        {
            // 只读音量、不覆盖 muted（muted 由 CgSettingsUi.LoadPrefs 负责，见文件头注释）
            if (audio == null || !PlayerPrefs.HasKey(PrefKey + ".muted")) return;
            for (int i = 0; i < TrackLabels.Length; i++)
            {
                float v = PlayerPrefs.GetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], 1f);
                audio.SetVolume(i, v);
            }
        }

        // ================================================================ 播放小节（F3/F4）

        // 把任意整数吸附到 {30,60,120} 里最近的一档（手改 PlayerPrefs 出现脏值时的兜底）。
        public static int SnapFps(int v)
        {
            int best = FpsChoices[0];
            foreach (int f in FpsChoices)
                if (Math.Abs(f - v) < Math.Abs(best - v)) best = f;
            return best;
        }

        // F3/F4：从 PlayerPrefs 回填播放两行（音量行由 SyncSliders 从 CgAudioSys 回填）。
        // 这两行没有「取消回滚」语义 —— 按下即生效即持久化，所以直接读键；
        // 打开设置子页与 Initialize 各调用一次，保证 UI 恒等于持久化状态。
        public void SyncPlaybackPrefs()
        {
            if (IsHeadless || fpsImages.Count == 0) return;
            int idx = Array.IndexOf(FpsChoices, SnapFps(PlayerPrefs.GetInt(PrefFps, DefaultFps)));
            SetFpsSelected(idx < 0 ? 1 : idx);   // 兜底索引 1 = 默认 60
            SetClickAdvUi(PlayerPrefs.GetInt(PrefClickAdv, DefaultClickAdv) != 0);
        }

        // 帧率三段按钮的统一落点（Button.onClick 与冒烟共用）：更新选中态 → 通知 Bootstrap。
        // 立即应用 targetFrameRate 与 PlayerPrefs 持久化都在回调里（CgPlayerBootstrap.SetTargetFps）。
        public void PressFpsButton(int i)
        {
            if (building || i < 0 || i >= FpsChoices.Length) return;
            SetFpsSelected(i);
            Debug.Log($"[TKFM] [home] 帧率档位 -> {FpsChoices[i]}");
            OnFpsChanged?.Invoke(FpsChoices[i]);
        }

        void SetFpsSelected(int idx)
        {
            fpsSelected = idx;
            for (int i = 0; i < fpsImages.Count; i++)
            {
                bool on = i == idx;
                // 选中档：skin blue 填充 + 白字；未选中：rowTint 浅底 + label 色字
                if (fpsImages[i] != null)
                    fpsImages[i].color = on ? C("blue", new Color(0.180f, 0.729f, 0.973f))
                                            : C("rowTint", new Color(0.302f, 0.278f, 0.522f, 0.071f));
                if (i < fpsTexts.Count && fpsTexts[i] != null)
                    fpsTexts[i].color = on ? Color.white : C("label", new Color(0.310f, 0.298f, 0.447f));
            }
        }

        // 「自动时点击推进」开关的统一落点：翻转 UI 态 → 通知 Bootstrap
        //（立即写 Runner.ClickAdvancesInAuto + 持久化，见 CgPlayerBootstrap.SetClickAdvancesInAuto）。
        public void PressClickAdvToggle()
        {
            if (building) return;
            SetClickAdvUi(!clickAdvOn);
            Debug.Log($"[TKFM] [home] 自动时点击推进 -> {(clickAdvOn ? "ON" : "OFF")}");
            OnClickAdvanceChanged?.Invoke(clickAdvOn);
        }

        void SetClickAdvUi(bool on)
        {
            clickAdvOn = on;
            if (clickAdvBg != null) clickAdvBg.sprite = Get(on ? "toggleOn" : "toggle");
            if (clickAdvText != null)
            {
                clickAdvText.text = on ? "ON" : "OFF";
                clickAdvText.color = on ? Color.white : C("btnText", new Color(0.188f, 0.188f, 0.188f));
            }
        }

        // ================================================================ 数据小节（导入/更新游戏包数据）

        // 「导入/更新」按钮的统一落点（Button.onClick 与冒烟共用）：
        // 注入了 OnDataImportRequested 就交给外部（冒烟拦截），否则起内置导入流程。
        // 流程进行中不重复拉起（覆盖层全屏，正常点不到按钮，防的是脚本/连点）。
        public void PressDataImport()
        {
            if (building) return;
            Debug.Log("[TKFM] [home] 导入/更新游戏数据包");
            if (OnDataImportRequested != null)
            {
                OnDataImportRequested();
                return;
            }
            StartDataImportFlow();
        }

        void StartDataImportFlow()
        {
            if (IsHeadless || dataFlowRunning) return;
            dataFlowRunning = true;
            StartCoroutine(CgUpdateImportFlow.Run(data,
                s => Debug.Log("[TKFM] [home] " + s),
                () => dataFlowRunning = false));
        }

        // ================================================================ 角色鉴赏（未实现提示）
        void ShowNotImplemented()
        {
            Debug.Log("[TKFM] [home] 角色鉴赏：" + NotImplementedText);
            ToastShownText = NotImplementedText;
            if (Application.platform == RuntimePlatform.Android)
            {
                ShowAndroidToast(NotImplementedText);   // 真机：系统 Toast，不再画横幅
                return;
            }
            ShowBanner(NotImplementedText);             // 编辑器/PC：首页画布内横幅
        }

        // 系统 Toast：UnityPlayer.currentActivity.runOnUiThread + LENGTH_SHORT。
        // 只在 Android 运行时调用（ShowNotImplemented 的平台分支保证）；任何 JNI 失败都只告警不抛。
        // 关键：runOnUiThread 的回调在 UI 线程**异步**执行，外层 using 的 activity 句柄在方法返回
        // 时就 Dispose 了，闭包进去回调里就是已释放对象（Toast 永远弹不出）——
        // 回调内部重新取 currentActivity，用完即弃。
        void ShowAndroidToast(string msg)
        {
            try
            {
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = up.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                    {
                        try
                        {
                            using (var up2 = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                            using (var act2 = up2.GetStatic<AndroidJavaObject>("currentActivity"))
                            using (var toastClass = new AndroidJavaClass("android.widget.Toast"))
                            using (var toast = toastClass.CallStatic<AndroidJavaObject>("makeText",
                                act2, msg, toastClass.GetStatic<int>("LENGTH_SHORT")))
                            {
                                toast.Call("show");
                            }
                        }
                        catch (Exception e) { Debug.LogWarning("[TKFM] [home] toast 失败: " + e.Message); }
                    }));
                }
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [home] toast 失败: " + e.Message); }
        }

        void ShowBanner(string msg)
        {
            if (bannerGo == null) return;
            bannerText.text = msg;
            bannerShownAt = Time.unscaledTime;   // unscaled：快进 timeScale=10 / 暂停都不影响倒计时
            SetBannerAlpha(1f);
            bannerGo.SetActive(true);
        }

        void HideBanner()
        {
            if (bannerGo == null || !bannerGo.activeSelf) return;
            bannerGo.SetActive(false);
        }

        void SetBannerAlpha(float a)
        {
            var c = bannerImage.color; c.a = a; bannerImage.color = c;
            if (bannerText != null) { c = bannerText.color; c.a = a; bannerText.color = c; }
        }

        void TickBanner(float now)
        {
            float elapsed = Mathf.Max(0f, now - bannerShownAt);
            if (elapsed <= BannerHoldSeconds) { SetBannerAlpha(1f); return; }
            if (elapsed >= BannerHoldSeconds + BannerFadeSeconds) { HideBanner(); return; }
            SetBannerAlpha(1f - (elapsed - BannerHoldSeconds) / BannerFadeSeconds);
        }

        // edit-mode 无 PlayerLoop，Update 不跑：冒烟/诊断显式推进横幅相位
        public void TickToastForTest(float unscaledNow)
        {
            if (IsHeadless || bannerGo == null || !bannerGo.activeSelf) return;
            TickBanner(unscaledNow);
        }

        Vector2 lastScreen;
        void Update()
        {
            if (bannerGo != null && bannerGo.activeSelf) TickBanner(Time.unscaledTime);
            // 分辨率变化后重新切 9-slice（窗口拉伸时边框不变形，同 CgSettingsUi）
            var s = new Vector2(Screen.width, Screen.height);
            if (s == lastScreen) return;
            lastScreen = s;
            if (Visible) ApplySlicing();
        }

        // 9-slice 的切片宽度按「控件尺寸 / 游戏设计尺寸」等比缩放，与 CgSettingsUi.SliceTo 同一口径。
        // sprite 以 PPU=100 创建，Image.pixelsPerUnitMultiplier 取 100k 时，上屏边框像素正好是
        // m_Border*k（k = min(宽比, 高比)，只缩竖不缩横会把内容区挤成 0）。
        void ApplySlicing()
        {
            if (panelGo == null) return;
            Canvas.ForceUpdateCanvases();
            // 嵌套布局组（Content → Rows → 按钮）一次重建只能算完外层，子级要等下一帧；
            // 连推两遍，保证首帧就是最终版式（CgSettingsUi.ApplySkinSlicing 同款）。
            if (settingsPanelGo != null && settingsRoot.activeSelf)
            {
                var content = settingsPanelGo.transform.Find("Content") as RectTransform;
                if (content != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                    if (rowsGo != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)rowsGo.transform);
                    if (playbackRowsGo != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)playbackRowsGo.transform);
                    LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                }
                SliceTo(settingsPanelGo.GetComponent<Image>(), PanelDesignW, PanelDesignH);
            }
            SliceTo(panelGo.GetComponent<Image>(), PanelDesignW, PanelDesignH);
        }

        static void SliceTo(Image img, float designW, float designH)
        {
            if (img == null || img.sprite == null) return;
            var r = img.rectTransform.rect;
            if (r.width <= 1f || r.height <= 1f) return;
            float k = Mathf.Min(r.width / designW, r.height / designH);
            img.pixelsPerUnitMultiplier = Mathf.Max(0.01f, 100f * k);
        }

        // ================================================================ 验收接口
        // 验收用：9-slice 实际用的 pixelsPerUnitMultiplier（应随控件尺寸等比变化）
        public Dictionary<string, float> SliceMultipliers()
        {
            var d = new Dictionary<string, float>();
            Canvas.ForceUpdateCanvases();
            var pi = panelGo != null ? panelGo.GetComponent<Image>() : null;
            if (pi != null) d["homePanel"] = pi.pixelsPerUnitMultiplier;
            var si = settingsPanelGo != null && settingsRoot.activeSelf ? settingsPanelGo.GetComponent<Image>() : null;
            if (si != null) d["settingsPanel"] = si.pixelsPerUnitMultiplier;
            return d;
        }

        // 验收用：画布/首页面板/设置面板的 rect（canvas 单位，不随屏幕 DPI 变）
        public Dictionary<string, Rect> LayoutRects()
        {
            var d = new Dictionary<string, Rect>();
            Canvas.ForceUpdateCanvases();
            void Add(string k, GameObject go)
            {
                if (go == null) return;
                var r = ((RectTransform)go.transform).rect;
                d[k] = new Rect(r.x, r.y, r.width, r.height);
            }
            Add("canvas", canvasGo);
            Add("homePanel", panelGo);
            if (settingsRoot != null && settingsRoot.activeSelf) Add("settingsPanel", settingsPanelGo);
            if (rowsGo != null) Add("rows", rowsGo);
            return d;
        }

        // ================================================================ 工具（CgSettingsUi 同款）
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

        GameObject MakeSkinButton(string name, Transform parent, string spriteKey,
                                  string label, float h, float w, Action onClick)
        {
            var go = Panel(name, parent, Color.white);
            var img = go.GetComponent<Image>();
            img.sprite = Get(spriteKey);
            img.type = Image.Type.Simple;     // 丝带按钮整图拉伸，不做 9-slice（见 BuildSettingsPage 注释）
            AddLayout(go, h, w);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            var t = NewText("Text", go.transform, font, 32,
                            C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            t.text = label;
            Stretch((RectTransform)t.transform);
            return go;
        }

        // 程序生成圆角白块（32x32，圆角 15）做 9-slice：轨道/填充两端是圆的。
        // 胶囊 = 左半圆 + 中段 + 右半圆（整张圆角图 9-slice 会压成楔形，CgSettingsUi 同款结论）。
        void MakeCapsule(RectTransform parent, Color color, float h)
        {
            var circle = CircleSprite();
            for (int i = 0; i < 2; i++)
            {
                var cap = Panel(i == 0 ? "CapL" : "CapR", parent, color);
                var ci = cap.GetComponent<Image>();
                ci.sprite = circle; ci.type = Image.Type.Simple; ci.raycastTarget = false;
                var crt = (RectTransform)cap.transform;
                float ax = i == 0 ? 0f : 1f;
                crt.anchorMin = new Vector2(ax, 0.5f); crt.anchorMax = new Vector2(ax, 0.5f);
                crt.pivot = new Vector2(0.5f, 0.5f);
                crt.sizeDelta = new Vector2(h, h);
                crt.anchoredPosition = new Vector2(i == 0 ? h / 2f : -h / 2f, 0f);
            }
            var mid = Panel("Mid", parent, color);
            var mi = mid.GetComponent<Image>();
            mi.sprite = Get("white"); mi.type = Image.Type.Sliced; mi.raycastTarget = false;
            var mrt = (RectTransform)mid.transform;
            mrt.anchorMin = new Vector2(0, 0.5f); mrt.anchorMax = new Vector2(1, 0.5f);
            mrt.pivot = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(-h, h); mrt.anchoredPosition = Vector2.zero;
        }

        // 程序生成实心圆（16x16），做胶囊两端；Simple 绘制，尺寸由 RectTransform 定
        Sprite CircleSprite()
        {
            if (circleSprite != null) return circleSprite;
            const int n = 16;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color32[n * n];
            float r = n / 2f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    px[y * n + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(r - d + 0.5f) * 255f));
                }
            tex.SetPixels32(px);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply();
            texCache.Add(tex);
            circleSprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 1f, 0,
                                         SpriteMeshType.FullRect);
            circleSprite.name = "circle";
            return circleSprite;
        }

        // 把 child 水平切到 parent 的 [x0,x1] 区间并铺满高度
        static void SliceIn(RectTransform parent, GameObject child, float x0, float x1)
        {
            var rt = (RectTransform)child.transform;
            rt.anchorMin = new Vector2(x0, 0f);
            rt.anchorMax = new Vector2(x1, 1f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static void Anchor(RectTransform rt, Vector2 min, Vector2 max, Vector2 pivot, Vector2 size, Vector2 pos)
        {
            rt.anchorMin = min; rt.anchorMax = max; rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
        }

        static void AddLayout(GameObject go, float h, float w = -1f)
        {
            var le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.preferredHeight = h; le.minHeight = h;
            if (w > 0) { le.preferredWidth = w; le.minWidth = w; }
            else { le.preferredWidth = 100f; le.flexibleWidth = 1f; }   // 交给父级均分
        }

        // edit-mode 冒烟用 DestroyImmediate 销毁组件，OnDestroy 里不能用 Destroy
        // （CgGallery/CgLoadingUi 的项目口径）。
        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            foreach (var sp in spriteCache.Values) if (sp != null) DestroyNow(sp);
            foreach (var t in texCache) if (t != null) DestroyNow(t);
            spriteCache.Clear(); texCache.Clear();
            if (canvasGo != null) DestroyNow(canvasGo);
        }
    }
}
