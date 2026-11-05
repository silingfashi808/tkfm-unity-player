// 右上角菱形菜单键 + 游戏原版「设置」弹窗（UI_Avg.CanvasSetting 的 uGUI 复刻）。
//
// 皮肤来源：work/player/public/ui/ 下的 PNG 与 skin.json，由
// work/tools/export_ui_skin.py 从 uis.bundle 的 UI_Avg 预制体精确导出
//（ETC1 RGB + _alpha 合成、Sprite.textureRect 裁剪、m_Border 做 9-slice）。
// Web 侧 src/settings.js 读同一份 skin.json，两端不各自维护配色与切片数值。
//
// 弹窗：宽 = 屏宽，高 = 80% 屏高（anchorMin.y=0.1 / anchorMax.y=0.9）。
// 内容：5 条音轨 Slider（主音量/BGM/音效/角色声/环绕音效）、静音模式、回到图鉴、
//       取消/确定；改动即时作用于 CgAudioSys 的分轨音量总线。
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
    public class CgSettingsUi : MonoBehaviour
    {
        static readonly string[] TrackLabels = { "主音量", "BGM", "音效", "角色声", "环绕音效" };
        const string PrefKey = "tkfm.cg.settings.v1";
        const float ROW_H = 88f, ROW_GAP = 14f;      // 行的视觉尺寸（参考图里行高约占面板 6%）
        const float TRACK_H = 10f;                   // 音量轨道/填充条的高度（胶囊直径）

        public bool Visible { get; private set; }
        public bool SkinLoaded => skin != null;
        public int SpriteCount => spriteCache.Count;
        public int SliderCount => sliders.Count;
        public Action BackToGalleryHandler;      // 默认由 CgPlayerBootstrap 指向 Gallery.Open()

        CgData data;
        CgAudioSys audio;
        CgGallery gallery;
        Font font;
        string uiRoot;
        JObject skin;
        readonly Dictionary<string, Color> skinColors = new Dictionary<string, Color>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly List<Texture2D> texCache = new List<Texture2D>();
        readonly List<Slider> sliders = new List<Slider>();
        readonly List<Text> valueTexts = new List<Text>();

        GameObject canvasGo, menuGo, rootGo, panelGo, rowsGo, muteMaskGo;
        Sprite circleSprite;
        RectTransform menuRect, panelRect;
        Image muteBg;
        Text muteText;
        float[] snapshotVol;
        bool snapshotMuted;
        bool building;                   // 构建 UI 期间屏蔽 Slider 回调

        // ================================================================ 初始化
        public void Initialize(CgPlayerBootstrap boot, CgData d, CgAudioSys a, CgGallery g, Font f)
        {
            data = d; audio = a; gallery = g; font = f;
            uiRoot = FindUiRoot();
            LoadSkin();
            if (g != null && BackToGalleryHandler == null) BackToGalleryHandler = () => g.Open();
            BuildUi();
            LoadPrefs();
            SyncUi();
            rootGo.SetActive(false);
        }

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
            catch (Exception e) { Debug.LogWarning("[TKFM] [settings] skin.json 解析失败: " + e.Message); }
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

        // ================================================================ 资源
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
                case "menu": return "ui_btn_menu.png";
                case "panel": return "ui_bak_panel.png";
                case "row": return "ui_bak_row.png";
                case "white": return "ui_bak_white.png";
                case "handle": return "ui_bak_handle.png";
                case "toggle": return "ui_btn_toggle.png";
                case "toggleOn": return "ui_btn_toggle_on.png";
                case "apply": return "ui_btn_apply.png";
                case "cancel": return "ui_btn_cancel.png";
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
                case "toggle": case "toggleOn": return new Vector4(50, 86, 50, 18);
                case "apply": case "cancel": return new Vector4(230, 0, 180, 0);
                default: return Vector4.zero;
            }
        }

        // ================================================================ 构建 UI
        void BuildUi()
        {
            building = true;
            canvasGo = new GameObject("CgSettingsCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1200;   // 图鉴是 1000，设置弹窗要在它之上
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;      // 与 CgGallery 一致：以高度为基准
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgSettingsEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            // ---- 菜单键（常驻，图鉴打开时由 CgPlayerBootstrap 隐藏）
            menuGo = new GameObject("BtnMenu", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Shadow));
            menuGo.transform.SetParent(canvasGo.transform, false);
            menuRect = (RectTransform)menuGo.transform;
            menuRect.anchorMin = menuRect.anchorMax = new Vector2(1, 1);
            menuRect.pivot = new Vector2(1, 1);
            menuRect.anchoredPosition = new Vector2(-24, -24);
            menuRect.sizeDelta = new Vector2(96, 96);
            var mi = menuGo.GetComponent<Image>();
            mi.sprite = Get("menu"); mi.color = Color.white; mi.preserveAspect = true;
            menuGo.GetComponent<Button>().targetGraphic = mi;
            menuGo.GetComponent<Button>().onClick.AddListener(Toggle);
            var sh = menuGo.GetComponent<Shadow>();
            sh.effectColor = new Color(0, 0, 0, 0.55f); sh.effectDistance = new Vector2(2, -2);

            // ---- 全屏遮罩 + 面板
            rootGo = Panel("SettingsRoot", canvasGo.transform, C("mask", new Color(0, 0, 0, 0.502f)));
            Stretch((RectTransform)rootGo.transform);
            panelGo = Panel("Panel", rootGo.transform, Color.white);
            panelRect = (RectTransform)panelGo.transform;
            panelRect.anchorMin = new Vector2(0, 0.10f);   // 宽=屏宽、高=80% 屏高
            panelRect.anchorMax = new Vector2(1, 0.90f);
            panelRect.offsetMin = panelRect.offsetMax = Vector2.zero;
            var pi = panelGo.GetComponent<Image>();
            pi.sprite = Get("panel"); pi.type = Image.Type.Sliced;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(panelGo.transform, false);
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

            // ---- 5 条音轨
            rowsGo = new GameObject("Rows", typeof(RectTransform), typeof(VerticalLayoutGroup));
            rowsGo.transform.SetParent(content.transform, false);
            AddLayout(rowsGo, 5 * ROW_H + 4 * ROW_GAP);
            var rlg = rowsGo.GetComponent<VerticalLayoutGroup>();
            rlg.spacing = ROW_GAP;
            rlg.childAlignment = TextAnchor.UpperCenter;
            rlg.childControlWidth = true; rlg.childForceExpandWidth = true;
            rlg.childControlHeight = true; rlg.childForceExpandHeight = false;
            for (int i = 0; i < TrackLabels.Length; i++) NewTrackRow(i);

            muteMaskGo = Panel("MuteMask", rowsGo.transform, new Color(0, 0, 0, 0.627f));
            var mle = muteMaskGo.AddComponent<LayoutElement>();
            mle.ignoreLayout = true;    // 覆盖在 5 行之上，不参与纵向布局
            Stretch((RectTransform)muteMaskGo.transform);
            var mt = NewText("Text", muteMaskGo.transform, font, 22, Color.white, TextAnchor.MiddleCenter);
            mt.text = "已开启静音模式。\n如需调整音量，请先关闭静音。";
            Stretch((RectTransform)mt.transform);
            muteMaskGo.SetActive(false);

            // ---- 分隔线 / 静音 / 回图鉴 / 确定取消
            var sep = Panel("Sep", content.transform, C("lineTint", new Color(0.439f, 0.439f, 0.439f, 0.502f)));
            sep.GetComponent<Image>().raycastTarget = false;
            AddLayout(sep, 2);

            var muteRow = NewRowBackground("Mute", content.transform);
            var ml = NewText("Label", muteRow.transform, font, 30,
                             C("label", new Color(0.310f, 0.298f, 0.447f)), TextAnchor.MiddleLeft);
            ml.text = "静音模式";
            Anchor((RectTransform)ml.transform, new Vector2(0, 0), new Vector2(0, 1),
                   new Vector2(0, 0.5f), new Vector2(220, 0), new Vector2(24, 0));
            var mb = Panel("BtnMute", muteRow.transform, Color.white);
            muteBg = mb.GetComponent<Image>();
            muteBg.sprite = Get("toggle"); muteBg.type = Image.Type.Sliced;
            Anchor((RectTransform)mb.transform, new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                   new Vector2(1, 0.5f), new Vector2(220, 64), new Vector2(-24, 0));
            var mbtn = mb.AddComponent<Button>();
            mbtn.targetGraphic = muteBg;
            mbtn.onClick.AddListener(ToggleMute);
            muteText = NewText("TextMute", mb.transform, font, 26,
                               C("btnText", new Color(0.188f, 0.188f, 0.188f)), TextAnchor.MiddleCenter);
            muteText.text = "OFF";
            Stretch((RectTransform)muteText.transform);

        // ---- 回图鉴 / 取消 / 确定：整枚「丝带」按钮，整图拉伸（= web 的 background-size:100% 100%）。
        //      Sprite 的 m_Border（230/180）几乎等于整张图宽，做 9-slice 会把文字区压成 0，
        //      这正是 web 第一版把「回到图鉴」挤成竖排的原因，两端统一走 Simple。
        MakeSkinButton("BtnBack", content.transform, "apply", "回到图鉴", 84, 0,
                       () => BackToGallery());
        // 底部两键不用 HorizontalLayoutGroup：嵌套布局组首帧只算外层，子级会停在
        // RectTransform 默认的 100x100。这里按比例锚定，版式确定性更好。
        var bottom = new GameObject("Bottom", typeof(RectTransform));
        bottom.transform.SetParent(content.transform, false);
        AddLayout(bottom, 84);
        var cancelBtn = MakeSkinButton("BtnCancel", bottom.transform, "cancel", "取消", 84, 0, () => Close(true));
        var applyBtn = MakeSkinButton("BtnApply", bottom.transform, "apply", "确定", 84, 0, () => Close(false));
        SliceIn((RectTransform)bottom.transform, cancelBtn, 0f, 0.46f);
        SliceIn((RectTransform)bottom.transform, applyBtn, 0.54f, 1f);
            ApplySkinSlicing();
            building = false;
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

            // 轨道：固定 9 高的胶囊，两端圆角；raycastTarget=true 让点轨道也能拖动
            const float trackH = TRACK_H;
            var bg = Panel("Background", sgo.transform, C("trackTint", new Color(0, 0, 0, 0.196f)));
            var bgi = bg.GetComponent<Image>(); bgi.raycastTarget = true; bgi.color = Color.clear;
            var brt = (RectTransform)bg.transform;
            brt.anchorMin = new Vector2(0, 0.5f); brt.anchorMax = new Vector2(1, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.sizeDelta = new Vector2(-46, trackH);
            brt.anchoredPosition = Vector2.zero;
            MakeCapsule(brt, C("trackTint", new Color(0, 0, 0, 0.196f)), trackH);

            var fa = new GameObject("Fill Area", typeof(RectTransform));
            fa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)fa.transform);
            ((RectTransform)fa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)fa.transform).offsetMax = new Vector2(-23, 0);
            // Fill 只当容器：Slider 会把它的 anchorMax.x 拉成当前值，真正画条的是它的子节点，
            // 这样填充条能保持固定高度（直接画在 Fill 上会随 Slider 变成整行高）。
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
            bart.sizeDelta = new Vector2(0, trackH); bart.anchoredPosition = Vector2.zero;
            MakeCapsule(bart, C("blue", new Color(0.180f, 0.729f, 0.973f)), trackH);

            var hsa = new GameObject("Handle Slide Area", typeof(RectTransform));
            hsa.transform.SetParent(sgo.transform, false);
            Stretch((RectTransform)hsa.transform);
            ((RectTransform)hsa.transform).offsetMin = new Vector2(23, 0);
            ((RectTransform)hsa.transform).offsetMax = new Vector2(-23, 0);
            // 手柄：Slider 会把 handleRect 的上下 anchor 拉满（正圆会被拉成椭圆），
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

        // 9-slice 的切片宽度按「控件尺寸 / 游戏设计尺寸」等比缩放，与 web settings.js 的 border()
        // 同一口径。sprite 以 PPU=100 创建，Image.pixelsPerUnitMultiplier 取 100k 时，
        // 上屏边框像素正好是 m_Border*k（k = min(宽比, 高比)，只缩竖不缩横会把内容区挤成 0）。
        void ApplySkinSlicing()
        {
            if (panelGo == null) return;
            Canvas.ForceUpdateCanvases();
            // 嵌套布局组（Content → Rows/Bottom → 按钮）一次重建只能算完外层，
            // 子级要等下一帧；这里连推两遍，保证首帧就是最终版式。
            var content = panelGo.transform.Find("Content") as RectTransform;
            if (content != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                if (rowsGo != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)rowsGo.transform);
                LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            }
            SliceTo(panelGo.GetComponent<Image>(), 1142f, 2060f);
            if (muteBg != null) SliceTo(muteBg, 276f, 108f);
        }

        static void SliceTo(Image img, float designW, float designH)
        {
            if (img == null || img.sprite == null) return;
            var r = img.rectTransform.rect;
            if (r.width <= 1f || r.height <= 1f) return;
            float k = Mathf.Min(r.width / designW, r.height / designH);
            img.pixelsPerUnitMultiplier = Mathf.Max(0.01f, 100f * k);
        }

        GameObject MakeSkinButton(string name, Transform parent, string spriteKey,
                                  string label, float h, float w, Action onClick)
        {
            var go = Panel(name, parent, Color.white);
            var img = go.GetComponent<Image>();
            img.sprite = Get(spriteKey);
            img.type = Image.Type.Simple;     // 丝带按钮整图拉伸，不做 9-slice（见 BuildUi 注释）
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

        // ================================================================ 行为
        void OnSliderChanged(int track, float v)
        {
            // 构建期闸门：Canvas 首次布局重建会让 Slider 以 0 回调一次，
            // 不挡住就会把 5 条轨道的音量全写成 0（等于一进播放器就静音）。
            if (building) return;
            if (audio != null) audio.SetVolume(track, v);
            if (track < valueTexts.Count) valueTexts[track].text = Mathf.RoundToInt(v * 100).ToString();
        }

        public void SyncUi()
        {
            if (audio == null) return;
            for (int i = 0; i < sliders.Count; i++)
            {
                sliders[i].SetValueWithoutNotify(audio.VolumeOf(i));
                sliders[i].interactable = !audio.IsMuted;
                if (i < valueTexts.Count) valueTexts[i].text = Mathf.RoundToInt(audio.VolumeOf(i) * 100).ToString();
            }
            if (muteBg != null) muteBg.sprite = Get(audio.IsMuted ? "toggleOn" : "toggle");
            if (muteText != null)
            {
                muteText.text = audio.IsMuted ? "ON" : "OFF";
                muteText.color = audio.IsMuted ? Color.white : C("btnText", new Color(0.188f, 0.188f, 0.188f));
            }
            if (muteMaskGo != null) muteMaskGo.SetActive(audio.IsMuted);
        }

        public void Open()
        {
            if (Visible) return;
            snapshotVol = audio != null ? audio.VolumesCopy() : new float[CgAudioSys.TrackCount];
            snapshotMuted = audio != null && audio.IsMuted;
            Visible = true;
            rootGo.SetActive(true);
            menuGo.SetActive(false);
            ApplySkinSlicing();
            SyncUi();
            Debug.Log("[TKFM] [settings] open");
        }

        public void Close(bool cancel = true)
        {
            if (!Visible) return;
            if (cancel)
            {
                if (audio != null) audio.LoadState(snapshotVol, snapshotMuted);
            }
            else SavePrefs();
            Visible = false;
            rootGo.SetActive(false);
            menuGo.SetActive(gallery == null || !gallery.Visible);
            SyncUi();
            Debug.Log("[TKFM] [settings] close " + (cancel ? "(cancel)" : "(apply)"));
        }

        Vector2 lastScreen;
        void Update()
        {
            // 分辨率/画幅变化后重新按比例切 9-slice（窗口拉伸时边框不会变形）
            var s = new Vector2(Screen.width, Screen.height);
            if (s == lastScreen) return;
            lastScreen = s;
            if (Visible) ApplySkinSlicing();
        }

        public void Toggle() { if (Visible) Close(true); else Open(); }        public void ToggleMute() { SetMuted(audio == null || !audio.IsMuted); }
        public void SetVolume(int track, float v)
        {
            if (audio != null) audio.SetVolume(track, v);
            SyncUi();
        }
        public void SetMuted(bool m)
        {
            if (audio != null) audio.SetMuted(m);
            SyncUi();
        }
        public void BackToGallery()
        {
            Close(false);
            if (BackToGalleryHandler != null) BackToGalleryHandler();
            else if (gallery != null) gallery.Open();
        }

        public void HideMenu(bool hidden) { if (menuGo != null) menuGo.SetActive(!hidden); }

        void SavePrefs()
        {
            if (audio == null) return;
            for (int i = 0; i < CgAudioSys.TrackCount; i++)
                PlayerPrefs.SetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], audio.VolumeOf(i));
            PlayerPrefs.SetInt(PrefKey + ".muted", audio.IsMuted ? 1 : 0);
            PlayerPrefs.Save();
        }
        void LoadPrefs()
        {
            if (audio == null || !PlayerPrefs.HasKey(PrefKey + ".muted")) return;
            var v = new float[CgAudioSys.TrackCount];
            for (int i = 0; i < CgAudioSys.TrackCount; i++)
                v[i] = PlayerPrefs.GetFloat(PrefKey + ".vol." + CgAudioSys.TrackKeys[i], 1f);
            audio.LoadState(v, PlayerPrefs.GetInt(PrefKey + ".muted", 0) != 0);
        }
        public static void ClearPrefs()
        {
            for (int i = 0; i < CgAudioSys.TrackCount; i++)
                PlayerPrefs.DeleteKey(PrefKey + ".vol." + CgAudioSys.TrackKeys[i]);
            PlayerPrefs.DeleteKey(PrefKey + ".muted");
        }

        // ================================================================ 验收接口
        public Vector2 PanelAnchorMin => panelRect != null ? panelRect.anchorMin : Vector2.zero;
        public Vector2 PanelAnchorMax => panelRect != null ? panelRect.anchorMax : Vector2.one;
        public Vector2 MenuAnchorMax => menuRect != null ? menuRect.anchorMax : Vector2.zero;
        public float SliderValue(int i) => i < sliders.Count ? sliders[i].value : -1f;
        public string MuteLabel => muteText != null ? muteText.text : "";
        public Rect ScreenRect(RectTransform rt)
        {
            Canvas.ForceUpdateCanvases();
            var c = new Vector3[4];
            rt.GetWorldCorners(c);
            var a = RectTransformUtility.WorldToScreenPoint(null, c[0]);
            var b = RectTransformUtility.WorldToScreenPoint(null, c[2]);
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }
        public Rect MenuScreenRect() => ScreenRect(menuRect);
        public Rect PanelScreenRect() => ScreenRect(panelRect);
        public Dictionary<string, Rect> LayoutRects()
        {
            var d = new Dictionary<string, Rect>();
            d["menu"] = MenuScreenRect();
            d["panel"] = PanelScreenRect();
            d["rows"] = ScreenRect((RectTransform)rowsGo.transform);
            return d;
        }

        // 验收用：把当前弹窗渲染成 PNG。Overlay 画布在 batchmode 下抓不到，这里临时切成
        // ScreenSpaceCamera 用一台 1:1 正交相机渲染（CanvasScaler 口径不变），抓完还原。
        public bool CapturePng(string path, int w = 1080, int h = 1920)
        {
            if (canvasGo == null || !Visible) return false;
            var canvas = canvasGo.GetComponent<Canvas>();
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            var crt = (RectTransform)canvasGo.transform;

            var camGo = new GameObject("CgSettingsCaptureCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
            cam.orthographic = true;
            cam.orthographicSize = h / 2f;          // 1 canvas unit = 1 px
            cam.transform.position = new Vector3(0, 0, -100f);
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 1000f;

            // 用 WorldSpace 画布把版式钉死在 w×h（等于真机竖屏），
            // 不再受 batchmode 屏幕分辨率影响；抓完还原 Overlay + Scaler。
            var prevMode = canvas.renderMode;
            var prevCam = canvas.worldCamera;
            var prevSize = crt.sizeDelta;
            var prevPos = crt.localPosition;
            bool prevScaler = scaler != null && scaler.enabled;

            if (scaler != null) scaler.enabled = false;
            canvas.renderMode = RenderMode.WorldSpace;
            crt.SetParent(null, false);
            crt.sizeDelta = new Vector2(w, h);
            crt.localPosition = Vector3.zero;
            Canvas.ForceUpdateCanvases();
            ApplySkinSlicing();

            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;

            bool ok = true;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [settings] 截图失败: " + e.Message); ok = false; }

            cam.targetTexture = null;
            DestroyNow(tex); DestroyNow(rt); DestroyNow(camGo);
            crt.SetParent(transform, false);
            crt.sizeDelta = prevSize;
            crt.localPosition = prevPos;
            canvas.renderMode = prevMode;
            canvas.worldCamera = prevCam;
            if (scaler != null) scaler.enabled = prevScaler;
            Canvas.ForceUpdateCanvases();
            ApplySkinSlicing();
            return ok;
        }

        // 验收用：画布/内容区/按钮在 canvas 坐标系里的尺寸（不随屏幕 DPI 变，便于断言）
        public Dictionary<string, Vector2> LocalRects()
        {
            Canvas.ForceUpdateCanvases();
            var d = new Dictionary<string, Vector2>();
            void Add(string k, Transform t)
            {
                if (t == null) return;
                var r = (RectTransform)t;
                d[k] = new Vector2(r.rect.width, r.rect.height);
            }
            Add("canvas", canvasGo != null ? canvasGo.transform : null);
            Add("panel", panelGo != null ? panelGo.transform : null);
            Add("content", panelGo != null ? panelGo.transform.Find("Content") : null);
            Add("rows", rowsGo != null ? rowsGo.transform : null);
            if (rowsGo != null && rowsGo.transform.childCount > 0)
            {
                var row0 = rowsGo.transform.GetChild(0);
                Add("row0", row0);
                var sl0 = row0.Find("Slider");
                Add("slider0", sl0);
                if (sl0 != null)
                {
                    Add("bg0", sl0.Find("Background"));
                    Add("fill0", sl0.Find("Fill Area/Fill"));
                    Add("bar0", sl0.Find("Fill Area/Fill/Bar"));
                    Add("handle0", sl0.Find("Handle Slide Area/Handle"));
                }
            }
            if (panelGo != null)
            {
                var bottom = panelGo.transform.Find("Content/Bottom");
                Add("bottom", bottom);
                if (bottom != null)
                {
                    Add("cancel", bottom.Find("BtnCancel"));
                    Add("apply", bottom.Find("BtnApply"));
                }
            }
            return d;
        }

        // 验收用：9-slice 实际用的 pixelsPerUnitMultiplier（应随控件尺寸等比变化）
        public Dictionary<string, float> SliceMultipliers()
        {
            var d = new Dictionary<string, float>();
            var pi = panelGo != null ? panelGo.GetComponent<Image>() : null;
            if (pi != null) d["panel"] = pi.pixelsPerUnitMultiplier;
            if (muteBg != null) d["toggle"] = muteBg.pixelsPerUnitMultiplier;
            return d;
        }

        // 验收用：按钮文字排了几行。边框把内容区挤成 0 时这里会 >1（竖排）。
        public Dictionary<string, int> ButtonTextLines()
        {
            var d = new Dictionary<string, int>();
            foreach (var t in GetComponentsInChildren<Text>(true))
            {
                var p = t.transform.parent;
                if (p == null || !p.name.StartsWith("Btn")) continue;
                Canvas.ForceUpdateCanvases();
                d[p.name] = t.cachedTextGenerator != null ? t.cachedTextGenerator.lineCount : -1;
            }
            return d;
        }

        // ================================================================ 工具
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

        // 程序生成圆角白块（32x32，圆角 15）做 9-slice：轨道/填充两端是圆的，
        // 对齐网页 .set-slider 的 border-radius:999px。不依赖解包里没有的胶囊图。
        // 胶囊 = 左半圆 + 中段 + 右半圆。9-slice 一条 32x10 的圆角图在 uGUI 里会被
        // 压成楔形/梭形（切片比例随控件宽高变），三段拼装几何完全确定。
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

        void OnDestroy()
        {
            foreach (var sp in spriteCache.Values) if (sp != null) DestroyNow(sp);
            foreach (var t in texCache) if (t != null) DestroyNow(t);
            spriteCache.Clear(); texCache.Clear();
            if (canvasGo != null) DestroyNow(canvasGo);
        }

        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }
    }
}
