// 设备端导入交互：引导页（消息 + 主按钮 + Esc 取消）与进度/错误文字。
// 目录/文件选择交给系统内置选择器界面（Java 插件，tree/zip 两模式），
// 这里不再有输入框、权限引导页或任何硬编码路径。
// 【2026-11-14】抽成通用 WaitForIntro：首次导入（选择文件夹）与设置页
// 「导入/更新游戏包数据」（选择 zip → 结果页「完成」）共用同一套画布。
//
// 【2026-12-01 重做版式（用户实机反馈：字体小、没有 UI 风格）】
// 旧实现是"纯色深底 + 25/22/26 号白字 + 蓝块按钮"，而且**没有 CanvasScaler**：
// 字号直接是屏幕像素，1080 宽屏上一行正文只有 25px（游戏正文 48 号 ×0.87≈42px），
// 既小又与游戏风格不搭。
// 现在改成游戏 UI_ChaInfo/UI_Avg 那套「白色圆角卡片 + 重字标题 + 深灰正文 + 胶囊按钮」：
//   · 设计宽 1242（同 CgDialogUi/CgConfirmPopup），designRoot 按「屏宽/1242」整体缩放；
//   · 卡片 = UIBak_045（ui_bak_panel.png，m_Border=123 九宫格）；
//   · 标题 #4D4785 / 正文 #4F4C72 / 按钮字 #303030（= skin.json colors.title/label/btnText，
//     与 SKIP 确认弹窗、设置弹窗同源）；暗幕 = UIBak_001 × 黑 a=0.784（游戏日志遮罩同值）；
//   · 主按钮 UIbtn_006（ui_btn_apply.png 418×108）+ 次按钮 UIbtn_005（ui_btn_cancel.png）；
//   · 消息按首个空行拆成「标题 + 正文」，调用方文案不用改（IntroText / 结果页文案不变）。
// 素材加载：dataRoot/ui 优先（设备管线 P7 落地），缺目录时回退 APK 内置种子
// Resources/UiSeed/ui/*.bytes（首次导入时还没有数据根，必须能出图）。
// 进度阶段：正文下方是状态行（36 号），一次导入内文字频繁刷新，这里不做任何布局动画。
//
// 【2026-12-06】配套「完成并重启」：新增 Visible（CgPlayerBootstrap 用它把导入覆盖层
// 期间的输入整体吞掉，Android 返回键不会再去关设置子页/弹退出确认）；首次启动引导页
// 文案去掉 bundle / manifest.json / *.bundle 等术语（手机上也没有 Esc 键，改说返回键）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public static class AndroidImportUi
    {
        /* 【2026-12-01 参数外置】下面这些**不再是 const**：值来自
         * Resources/UiLayout/import_ui.json.bytes（改版式只改 JSON，不碰 C# → 不触发
         * IL2CPP 重编，APK 重建可省约 2 分钟）。这里保留的是缺省值：配置缺失/坏 JSON
         * 时原样回退，保证首次导入、无数据根的设备也能出图。 */
        static float DesignWidth = 1242f;          // 与 CgDialogUi / CgConfirmPopup 同设计宽
        // 卡片几何（设计单位；高度按最长文案「首次启动需要导入游戏数据」约 8 行正文留够）
        static float CardW = 1122f, CardH = 1200f, CardY = 20f;
        static float PadX = 60f;                    // 卡片左右内边距
        static float TitleH = 96f, TitleTop = 52f;  // 标题：贴上沿
        static float RuleTop = 170f, RuleH = 3f;    // 标题下分隔线
        static float BodyTop = 200f, BodyH = 500f;  // 正文块（44 号 1.35 行距 ≈ 8 行）
        static float StatusTop = 700f, StatusH = 290f;   // 状态行（按钮上方留 36px 余量）
        static float BtnW = 418f, BtnH = 108f, BtnBottom = 88f, BtnGap = 40f;
        static float BtnTextSize = 46f;
        static int TitleSize = 52, BodySize = 44, StatusSize = 34;
        static float BodyLineSpacing = 1.35f, StatusLineSpacing = 1.2f;
        static string SpriteMask = "ui_bak_white.png", SpriteCard = "ui_bak_panel.png",
                      SpriteRule = "ui_bak_white.png", SpritePrimary = "ui_btn_apply.png",
                      SpriteSecondary = "ui_btn_cancel.png";
        static Vector4 MaskBorder = new Vector4(10, 10, 10, 10),
                      CardBorder = new Vector4(123, 123, 123, 123),
                      RuleBorder = new Vector4(10, 10, 10, 10);

        static Color MaskColor = new Color(0f, 0f, 0f, 0.784f);          // 游戏 logMask
        static Color CardColor = Color.white;                            // UIBak_045 原色
        static Color TitleColor = new Color(0.3019608f, 0.2784314f, 0.5215687f, 1f);  // #4D4785
        static Color BodyColor = new Color(0.3098039f, 0.2980392f, 0.4470588f, 1f);   // #4F4C72
        static Color StatusColor = new Color(0.3098039f, 0.2980392f, 0.4470588f, 0.78f);
        static Color BtnTextColor = new Color(0.1882353f, 0.1882353f, 0.1882353f, 1f); // #303030
        static Color RuleColor = new Color(0.3019608f, 0.2784314f, 0.5215687f, 0.22f); // 紫细线

        // ---------------------------------------------------------------- 版式配置读取
        static bool layoutLoaded;

        static void LoadLayout()
        {
            if (layoutLoaded) return;
            layoutLoaded = true;
            var ta = Resources.Load<TextAsset>("UiLayout/import_ui");
            if (ta == null) return;                 // 没带配置包时全用上面的缺省值
            try
            {
                var j = JObject.Parse(ta.text);
                DesignWidth = F(j, "designWidth", DesignWidth);
                PadX = F(j, "padX", PadX);
                var mask = j["mask"] as JObject;
                if (mask != null)
                {
                    SpriteMask = S(mask, "sprite", SpriteMask);
                    MaskBorder = V4(mask, "border", MaskBorder);
                    MaskColor = C(mask, "color", MaskColor);
                }
                var card = j["card"] as JObject;
                if (card != null)
                {
                    SpriteCard = S(card, "sprite", SpriteCard);
                    CardBorder = V4(card, "border", CardBorder);
                    CardColor = C(card, "color", CardColor);
                    CardW = F(card, "width", CardW);
                    CardH = F(card, "height", CardH);
                    CardY = F(card, "offsetY", CardY);
                }
                var title = j["title"] as JObject;
                if (title != null)
                {
                    TitleSize = I(title, "size", TitleSize);
                    TitleH = F(title, "height", TitleH);
                    TitleTop = F(title, "top", TitleTop);
                    TitleColor = C(title, "color", TitleColor);
                }
                var rule = j["rule"] as JObject;
                if (rule != null)
                {
                    SpriteRule = S(rule, "sprite", SpriteRule);
                    RuleBorder = V4(rule, "border", RuleBorder);
                    RuleColor = C(rule, "color", RuleColor);
                    RuleTop = F(rule, "top", RuleTop);
                    RuleH = F(rule, "height", RuleH);
                }
                var body = j["body"] as JObject;
                if (body != null)
                {
                    BodySize = I(body, "size", BodySize);
                    BodyTop = F(body, "top", BodyTop);
                    BodyH = F(body, "height", BodyH);
                    BodyColor = C(body, "color", BodyColor);
                    BodyLineSpacing = F(body, "lineSpacing", BodyLineSpacing);
                }
                var status = j["status"] as JObject;
                if (status != null)
                {
                    StatusSize = I(status, "size", StatusSize);
                    StatusTop = F(status, "top", StatusTop);
                    StatusH = F(status, "height", StatusH);
                    StatusColor = C(status, "color", StatusColor);
                    StatusLineSpacing = F(status, "lineSpacing", StatusLineSpacing);
                }
                var button = j["button"] as JObject;
                if (button != null)
                {
                    SpritePrimary = S(button, "primarySprite", SpritePrimary);
                    SpriteSecondary = S(button, "secondarySprite", SpriteSecondary);
                    BtnW = F(button, "width", BtnW);
                    BtnH = F(button, "height", BtnH);
                    BtnBottom = F(button, "bottom", BtnBottom);
                    BtnGap = F(button, "gap", BtnGap);
                    BtnTextSize = F(button, "textSize", BtnTextSize);
                    BtnTextColor = C(button, "textColor", BtnTextColor);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AndroidImportUi] 版式配置解析失败，用内置默认值: " + e.Message);
            }
        }

        static float F(JObject j, string k, float def) { var t = j[k]; return t == null ? def : (float)t; }
        static int I(JObject j, string k, int def) { var t = j[k]; return t == null ? def : (int)t; }
        static string S(JObject j, string k, string def) { var t = j[k]; return t == null ? def : (string)t ?? def; }
        static Color C(JObject j, string k, Color def)
        {
            var s = S(j, k, null);
            Color c;
            return s != null && ColorUtility.TryParseHtmlString(s, out c) ? c : def;
        }
        static Vector4 V4(JObject j, string k, Vector4 def)
        {
            var a = j[k] as JArray;
            if (a == null || a.Count != 4) return def;
            return new Vector4((float)a[0], (float)a[1], (float)a[2], (float)a[3]);
        }

        /// <summary>编辑器/探针用：丢弃当前画布，下次 EnsureUi 重读 JSON（改配置后不重开编辑器）。</summary>
        public static void ReloadLayoutForTest()
        {
            Hide();
            layoutLoaded = false;
        }

        static GameObject root;
        static RectTransform designRoot;
        static Text titleText, bodyText, statusText, primaryLabel, secondaryLabel;
        static Button primary, secondary;
        static Font font;
        static bool confirmed;
        static int choice;   // 0=未选 1=主按钮 2=次按钮（仅 WaitForChoice 使用）
        static float lastDesignScale = -1f;
        static readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        static Dictionary<string, TextAsset> seedIndex;      // Resources/UiSeed/ui 名字索引（懒建）
        static readonly List<Texture2D> ownedTex = new List<Texture2D>();

        /// <summary>WaitForIntro/WaitForChoice 因 Esc 退出时为 true（点击按钮/Esc 之外不会置位）。</summary>
        public static bool LastCancelled { get; private set; }

        /// <summary>WaitForChoice 的选择结果："primary" / "secondary"；Esc 取消时为 null。</summary>
        public static string LastChoice { get; private set; }

        /// <summary>覆盖层是否在前台（CgPlayerBootstrap.HandleForegroundInput 据此吞掉输入，
        /// 含 Android 返回键：工作线程忙时按返回不能把设置子页关掉或弹退出确认）。</summary>
        public static bool Visible => root != null && root.activeInHierarchy;

        /* 【2026-12-06 测试钩子】edit-mode 冒烟无法注入真实按键，用一次性标记模拟
         * 「返回键按下」：下一次 WaitForChoice/WaitForIntro 的循环按 Esc 分支处理。
         * 只在显式调用后消费一次；生产代码不调用。 */
        static bool cancelInjectedForTest;

        public static void InjectCancelForTest() { cancelInjectedForTest = true; }

        public static void ResetCancelInjectionForTest() { cancelInjectedForTest = false; }

        // ================================================================ 构建
        static void EnsureUi()
        {
            if (root != null) return;
            LoadLayout();
            if (UnityEngine.Object.FindObjectOfType<EventSystem>() == null)
                new GameObject("ImportEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            font = CgPlayerBootstrap.LoadUiFont();
            root = new GameObject("TkfmImportUi");
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10000;        // 高于加载 2000 / 首页 1100 / 致命 9999 之下不需要
            root.AddComponent<GraphicRaycaster>();

            // 设计根：1242 宽 × 屏高/缩放；整体 localScale = 屏宽/1242（CgConfirmPopup 同款）
            var dr = new GameObject("Design", typeof(RectTransform));
            dr.transform.SetParent(root.transform, false);
            designRoot = (RectTransform)dr.transform;
            designRoot.anchorMin = designRoot.anchorMax = new Vector2(0.5f, 0.5f);
            designRoot.pivot = new Vector2(0.5f, 0.5f);
            designRoot.anchoredPosition = Vector2.zero;

            // 全屏暗幕（UIBak_001 白图 × 黑；吃射线，挡住底下的首页/设置页点击）
            var mask = NewPanel("Mask", designRoot);
            Stretch((RectTransform)mask.transform);
            var mimg = mask.GetComponent<Image>();
            mimg.sprite = LoadSprite(SpriteMask, MaskBorder);
            mimg.type = Image.Type.Sliced;
            mimg.color = MaskColor;
            mimg.raycastTarget = true;

            // 白色圆角卡片 UIBak_045（ui_bak_panel.png，m_Border=123）
            var card = NewPanel("Card", designRoot);
            var crt = (RectTransform)card.transform;
            crt.anchorMin = crt.anchorMax = new Vector2(0.5f, 0.5f);
            crt.pivot = new Vector2(0.5f, 0.5f);
            crt.sizeDelta = new Vector2(CardW, CardH);
            crt.anchoredPosition = new Vector2(0f, CardY);
            var cimg = card.GetComponent<Image>();
            cimg.sprite = LoadSprite(SpriteCard, CardBorder);
            cimg.type = Image.Type.Sliced;
            cimg.color = CardColor;
            cimg.raycastTarget = true;

            // 标题（重字 #4D4785）——文案由消息首个空行之前的那段给
            titleText = NewText("Title", crt, LoadHeavyFont(), TitleSize, TitleColor, TextAnchor.MiddleCenter);
            Anchor((RectTransform)titleText.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                   new Vector2(0.5f, 1f), new Vector2(CardW - PadX * 2, TitleH), new Vector2(0f, -TitleTop));

            // 标题下的细紫线（游戏弹窗分隔线口径：UIbak_001 × rgba(77,71,133,0.22)）
            var rule = NewPanel("Rule", crt);
            var rrt = (RectTransform)rule.transform;
            rrt.anchorMin = new Vector2(0.5f, 1f); rrt.anchorMax = new Vector2(0.5f, 1f);
            rrt.pivot = new Vector2(0.5f, 1f);
            rrt.sizeDelta = new Vector2(CardW - PadX * 2, RuleH);
            rrt.anchoredPosition = new Vector2(0f, -RuleTop);
            var rimg = rule.GetComponent<Image>();
            rimg.sprite = LoadSprite(SpriteRule, RuleBorder);
            rimg.type = Image.Type.Sliced;
            rimg.color = RuleColor;
            rimg.raycastTarget = false;

            // 正文（#4F4C72，1.35 行距，左上对齐）
            bodyText = NewText("Body", crt, font, BodySize, BodyColor, TextAnchor.UpperLeft);
            var brt = (RectTransform)bodyText.transform;
            brt.anchorMin = new Vector2(0.5f, 1f); brt.anchorMax = new Vector2(0.5f, 1f);
            brt.pivot = new Vector2(0.5f, 1f);
            brt.sizeDelta = new Vector2(CardW - PadX * 2, BodyH);
            brt.anchoredPosition = new Vector2(0f, -BodyTop);
            bodyText.lineSpacing = BodyLineSpacing;

            // 状态/进度行（比正文小一号、半透明）
            statusText = NewText("Status", crt, font, StatusSize, StatusColor, TextAnchor.UpperCenter);
            var srt = (RectTransform)statusText.transform;
            srt.anchorMin = new Vector2(0.5f, 1f); srt.anchorMax = new Vector2(0.5f, 1f);
            srt.pivot = new Vector2(0.5f, 1f);
            srt.sizeDelta = new Vector2(CardW - PadX * 2, StatusH);
            srt.anchoredPosition = new Vector2(0f, -StatusTop);
            statusText.lineSpacing = StatusLineSpacing;

            primary = NewButton("Primary", crt, SpritePrimary, out primaryLabel);
            secondary = NewButton("Secondary", crt, SpriteSecondary, out secondaryLabel);

            ApplyScale();
        }

        static GameObject NewPanel(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            return go;
        }

        static Text NewText(string name, Transform parent, Font f, int size, Color color, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = f != null ? f : font;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = false;
            return t;
        }

        static Button NewButton(string name, Transform parent, string sprite, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(BtnW, BtnH);
            rt.anchoredPosition = new Vector2(0f, BtnBottom);
            var img = go.GetComponent<Image>();
            img.sprite = LoadSprite(sprite, Vector4.zero);
            img.type = Image.Type.Simple;
            img.color = Color.white;
            img.raycastTarget = true;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            label = NewText("Label", rt, LoadHeavyFont(), (int)BtnTextSize, BtnTextColor, TextAnchor.MiddleCenter);
            Stretch((RectTransform)label.transform);
            return btn;
        }

        // 设计宽缩放：屏宽 / 1242（与 CgConfirmPopup.ApplyScale 同口径，高度按同一比例）
        static void ApplyScale()
        {
            if (root == null || designRoot == null) return;
            var rt = (RectTransform)root.transform;
            float w = rt.rect.width > 1f ? rt.rect.width : Screen.width;
            float h = rt.rect.height > 1f ? rt.rect.height : Screen.height;
            ApplyScaleFor(w, h);
        }

        static void ApplyScaleFor(float w, float h)
        {
            if (w <= 0f) return;
            float s = w / DesignWidth;
            if (s <= 0f) return;
            if (Mathf.Abs(s - lastDesignScale) < 1e-5f) return;
            lastDesignScale = s;
            designRoot.localScale = new Vector3(s, s, 1f);
            designRoot.sizeDelta = new Vector2(DesignWidth, h / s);   // 设计高 = 屏高/缩放
        }

        /// <summary>编辑器出图/冒烟用：按给定屏幕尺寸重算设计缩放（设备上由 ApplyScale 自取）。</summary>
        public static void ApplyScaleForTest(float screenW, float screenH)
        {
            EnsureUi();
            lastDesignScale = -1f;
            ApplyScaleFor(screenW, screenH);
        }

        // ================================================================ 素材
        /* 白色圆角卡片 / 胶囊按钮从 dataRoot/ui 读（设备管线 P7 落地），
         * 读不到再用 APK 内置种子 Resources/UiSeed/ui/<file>.bytes —— 首次导入时数据根
         * 还不存在，只靠 dataRoot 会掉回纯色块（旧实机就是白板按钮）。 */
        static Sprite LoadSprite(string file, Vector4 border)
        {
            if (string.IsNullOrEmpty(file)) return null;
            string key = file + "@" + border;
            if (spriteCache.TryGetValue(key, out var cached)) return cached;

            byte[] bytes = null;
            try
            {
                string uiDir = null;
                string dataRoot = null;
                try { dataRoot = CgData.ResolveDataRoot(); } catch { }
                if (!string.IsNullOrEmpty(dataRoot))
                {
                    string p = Path.Combine(dataRoot, "ui");
                    if (Directory.Exists(p)) uiDir = p;
                }
                if (uiDir != null)
                {
                    string p = Path.Combine(uiDir, file);
                    if (File.Exists(p)) bytes = File.ReadAllBytes(p);
                }
            }
            catch { /* 读盘失败 → 种子兜底 */ }

            if (bytes == null)
            {
                // 种子目录一次 LoadAll 建索引（TextAsset.name 不带 .bytes，但带原扩展名，
                // 如 "ui_bak_panel.png"）—— 按名字逐个 Resources.Load 对双扩展名不稳。
                if (seedIndex == null)
                {
                    seedIndex = new Dictionary<string, TextAsset>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ta in Resources.LoadAll<TextAsset>("UiSeed/ui"))
                        if (ta != null) seedIndex[ta.name] = ta;
                }
                if (seedIndex.TryGetValue(file, out var seed) && seed != null) bytes = seed.bytes;
            }
            if (bytes == null) { spriteCache[key] = null; return null; }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes))
            {
                Kill(tex);
                spriteCache[key] = null;
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = file;
            ownedTex.Add(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sp.name = file;
            spriteCache[key] = sp;
            return sp;
        }

        static Font LoadHeavyFont()
        {
            var f = Resources.Load<Font>("Fonts/SourceHanSerifCN-Heavy");
            return f != null ? f : font;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static void Anchor(RectTransform rt, Vector2 min, Vector2 max, Vector2 pivot, Vector2 size, Vector2 pos)
        {
            rt.anchorMin = min; rt.anchorMax = max;
            rt.pivot = pivot;
            rt.sizeDelta = size; rt.anchoredPosition = pos;
        }

        // ================================================================
        /* 首次启动引导页文案（2026-12-06 通俗化）：去掉 bundle / manifest.json / *.bundle
         * 这些术语，只保留用户能对上号的说法；两条路各自仍然说清「app 会自己解析生成」。 */
        public const string FirstBootIntro =
            "首次启动需要导入游戏数据\n\n"
            + "· 游戏数据包（zip）：用游戏安装目录里的数据文件打成的 zip，"
            + "app 会自己解析生成剧本/图鉴/文本。推荐。\n"
            + "· 文件夹：已解压的数据文件夹，或游戏原始数据目录（同样由 app 自己解析）。\n\n"
            + "不需要输入路径，也不需要额外权限。";

        /// <summary>
        /// 首次启动：两条路——原始数据包 zip（app 自己解析生成播放数据）/ 文件夹
        /// （已解压的 playerdata，或游戏原始数据目录）。
        /// 结果在 LastChoice（"primary"=zip，"secondary"=文件夹）；Esc 取消时 LastCancelled=true。
        /// </summary>
        public static IEnumerator WaitForPick(Action<string> log)
        {
            yield return WaitForChoice(FirstBootIntro, "选择数据包 zip", "选择文件夹", log);
        }

        /// <summary>二选一引导页：主按钮 + 次按钮，等点击或 Esc（结果写 LastChoice / LastCancelled）。</summary>
        public static IEnumerator WaitForChoice(string message, string primaryText, string secondaryText,
                                                Action<string> log)
        {
            EnsureUi();
            root.SetActive(true);
            ApplyScale();
            SetMessage(message);
            ClearStatus();
            SetBusy(false);
            primaryLabel.text = primaryText;
            secondaryLabel.text = secondaryText;
            secondary.gameObject.SetActive(true);
            LayoutButtons(twoButtons: true);
            primary.onClick.RemoveAllListeners();
            secondary.onClick.RemoveAllListeners();
            confirmed = false;
            choice = 0;
            LastCancelled = false;
            LastChoice = null;
            primary.onClick.AddListener(() => { choice = 1; confirmed = true; });
            secondary.onClick.AddListener(() => { choice = 2; confirmed = true; });
            while (!confirmed)
            {
                if (cancelInjectedForTest || Input.GetKeyDown(KeyCode.Escape))
                {
                    cancelInjectedForTest = false;
                    LastCancelled = true;
                    log(AndroidDataImporter.TAG + " 返回键取消（导入方式选择页）");
                    secondary.gameObject.SetActive(false);
                    yield break;
                }
                yield return null;
            }
            LastChoice = choice == 2 ? "secondary" : "primary";
            secondary.gameObject.SetActive(false);
            log(AndroidDataImporter.TAG + " 用户点击「" + (choice == 2 ? secondaryText : primaryText) + "」");
        }

        /// <summary>
        /// 通用引导/结果页：显示 message + 主按钮 buttonText，等点击或 Esc。
        /// 点按钮 → 正常返回；Esc → LastCancelled=true 返回（调用方据此收尾）。
        /// 进度阶段的文字用 SetStatus 叠在下方，进入本方法时先清空。
        /// </summary>
        public static IEnumerator WaitForIntro(string message, string buttonText, Action<string> log)
        {
            EnsureUi();
            root.SetActive(true);
            ApplyScale();
            SetMessage(message);
            ClearStatus();   // SetStatus("") 是 no-op，必须显式清（结果页不能残留上一步的进度文字）
            SetBusy(false);
            primaryLabel.text = buttonText;
            secondary.gameObject.SetActive(false);
            LayoutButtons(twoButtons: false);
            primary.onClick.RemoveAllListeners();
            confirmed = false;
            LastCancelled = false;
            primary.onClick.AddListener(() => confirmed = true);
            while (!confirmed)
            {
                if (cancelInjectedForTest || Input.GetKeyDown(KeyCode.Escape))
                {
                    cancelInjectedForTest = false;
                    LastCancelled = true;
                    log(AndroidDataImporter.TAG + " 返回键取消（" + buttonText + "）");
                    yield break;
                }
                yield return null;
            }
            log(AndroidDataImporter.TAG + " 用户点击「" + buttonText + "」");
        }

        // 单按钮页：主键居中；二选一：主/次左右并排（间距 40，整体居中）
        static void LayoutButtons(bool twoButtons)
        {
            if (primary == null) return;
            var prt = (RectTransform)primary.transform;
            prt.anchoredPosition = new Vector2(twoButtons ? -(BtnW * 0.5f + BtnGap * 0.5f) : 0f, BtnBottom);
            if (secondary == null) return;
            ((RectTransform)secondary.transform).anchoredPosition =
                new Vector2(BtnW * 0.5f + BtnGap * 0.5f, BtnBottom);
        }

        /// <summary>出图/冒烟用：按单/双按钮重排（WaitForChoice/WaitForIntro 内部已自动调用；
        /// 直接 SetMessage+SetBusy 拼页面的探针必须自己调，否则两个按钮叠在正中）。</summary>
        public static void LayoutButtonsForTest(bool twoButtons)
        {
            EnsureUi();
            LayoutButtons(twoButtons);
        }

        /// <summary>主消息文字：按首个空行拆「标题 / 正文」（调用方文案不用改）。</summary>
        public static void SetMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            EnsureUi();
            string title = msg, body = "";
            int split = msg.IndexOf("\n\n", StringComparison.Ordinal);
            if (split > 0)
            {
                title = msg.Substring(0, split).Trim();
                body = msg.Substring(split + 2).Trim();
            }
            titleText.text = title;
            bodyText.text = body;
            bodyText.gameObject.SetActive(body.Length > 0);
        }

        /// <summary>进度阶段入口：清掉引导页正文（数据导入说明），标题可换成当前阶段名。
        /// 【2026-12-03 实机反馈】旧版选择完 zip/文件夹后只 SetStatus，引导页的整段
        /// 「导入 / 更新游戏数据包……选 zip……选文件夹……」原样留在屏幕上，直到结果页
        /// 才被 WaitForIntro 覆盖 —— 解析/解包/跑管线整段都看着旧说明。
        /// 现在进入任何工作阶段（复制/解析/落地/管线）前调用本方法：正文清空并禁用，
        /// 标题换成阶段名（null/空 = 保留标题），下方状态行继续由 SetStatus 刷新。
        /// 结果页 WaitForIntro → SetMessage 会重新铺标题+正文，不受影响。</summary>
        public static void BeginProgress(string title = null)
        {
            EnsureUi();
            ApplyScale();
            if (!string.IsNullOrEmpty(title)) titleText.text = title;
            bodyText.text = "";
            bodyText.gameObject.SetActive(false);
        }

        /// <summary>进度/错误文字（空串忽略——进度回调里常见空帧，避免覆盖成空白闪烁）。
        /// 注意：这里**不动按钮**。工作阶段的「按钮点了没反应」由调用方用 SetBusy(true) 关闭
        /// （旧版一直是「选择数据包」按钮挂在进度页上、点了没反应，实机观感很差）。</summary>
        public static void SetStatus(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            EnsureUi();
            ApplyScale();      // 进度阶段窗口尺寸理论上不变；变了也不至于用错比例
            statusText.text = msg;
        }

        /// <summary>显式清空状态行（结果页进入时用；SetStatus("") 是 no-op，清不掉残留）。</summary>
        public static void ClearStatus()
        {
            EnsureUi();
            if (statusText != null) statusText.text = "";
        }

        /// <summary>工作阶段（复制 zip / 解包 / 跑管线）藏按钮：此时协程在等 worker，
        /// 按钮点了也不会有任何反应。引导页/结果页必须 SetBusy(false)（WaitForIntro/Choice 内部已调）。</summary>
        public static void SetBusy(bool on)
        {
            EnsureUi();
            if (primary != null && primary.gameObject.activeSelf != !on)
                primary.gameObject.SetActive(!on);
            if (on && secondary != null && secondary.gameObject.activeSelf)
                secondary.gameObject.SetActive(false);
        }

        public static void Hide()
        {
            if (root != null)
            {
                Kill(root);
                root = null;
                designRoot = null;
                titleText = bodyText = statusText = primaryLabel = secondaryLabel = null;
                primary = secondary = null;
                lastDesignScale = -1f;
                foreach (var sp in spriteCache.Values) Kill(sp);
                spriteCache.Clear();
                for (int i = 0; i < ownedTex.Count; i++) Kill(ownedTex[i]);
                ownedTex.Clear();
            }
        }

        /* 【2026-12-06】edit-mode 冒烟会反复 Show/Hide 导入页：`Object.Destroy` 在编辑模式
         * 不生效（也不走 PlayerLoop 的延迟销毁），旧根节点会留在场景里被 GameObject.Find
         * 命中 → 断言读到上一页文案。播放中用 Destroy，编辑器/无头用 DestroyImmediate。 */
        static void Kill(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }
    }
}
