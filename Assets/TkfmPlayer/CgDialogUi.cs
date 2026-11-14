// 对白框 + 已播放剧本（CanvasLog 等价物）的 uGUI 复刻。
//
// 素材与几何全部来自 uis.bundle 的 UI_Avg.prefab（work/tools/export_ui_dialogue.py）：
//   CanvasTextBack  UIbak_002 60x548 竖向黑渐变；TextName 54 #E5A9D3；TextTalk 48 白 + 黑描边
//   BtnAuto/BtnSkip/BtnLog 图标 UIbtn_002 / UIbtn_049 / UIbtn_004
//   CanvasLog 的遮罩 alpha 0.784 / 语音按钮 UIbtn_028
// 设计基准 1242 宽：CanvasTextBack 实际 1844x800（两侧 overscan），
// 整个 designRoot 按「屏宽/1242」缩放 —— 修复旧实现 640px 固定宽度导致的提前换行，
// 以及 34px 固定字号在 1080/1920 屏上偏小的问题（图鉴/设置的 CanvasScaler 口径同源）。
//
// 下拉隐藏对白框（2026-11-09）：真值来自 UI_Avg 反汇编
//   OnGestureDragStart @0x2172C78 / OnGestureDragging @0x2172C9C /
//   TweenCloseTalk @0x216DF54 / TweenCloseTalkEnd @0x216E07C /
//   TweenOpenTalk @0x216E088 / TweenOpenTalkEnd @0x216E134 / NextStepClick @0x21714AC。
// 隐藏只动 UI（对白框下移 + 按钮组隐藏），不碰 Runner 的推进/音频/spine/粒子；
// 自动播放与快进走 DoAvgEvt，不经过 NextStepClick，因此不会强制重新显示。
//
// SKIP 确认弹窗（2026-11-14）：原版 UI_Avg/CanvasSkipMsg 复刻（白/淡蓝、简洁清爽、带入场动画）。
// 真值出处见 BuildSkipConfirm 注释（dump 脚本 work/tools/dump_ui_skipmsg.py →
// work/out/UI_SkipMsg_typetree.json；反汇编 disasm_talk_hide/dis_UI_Avg__{SkipAvgClick,DoSkipClick}.asm）。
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
    public class CgDialogUi : MonoBehaviour
    {
        // UI_Avg.prefab 序列化值（typetree），别按截图目测改。
        public const float DesignWidth = 1242f;
        const float TalkW = 1844f, TalkH = 800f;
        const float NameX = -520f, NameY = 106f, NameW = 400f, NameH = 60f, NameSize = 54f;
        const float TalkX = -520f, TalkY = 40f, TalkTextW = 1050f, TalkTextH = 220f, TalkSize = 48f;
        const float BtnAutoX = 230f, BtnSkipX = 360f, BtnLogX = 490f, BtnY = 104f;
        const float BtnW = 100f, BtnH = 90f;
        const float IconW = 58f, IconH = 48f, IconScale = 1.2f;
        const float SkipIconW = 127f, SkipIconH = 58f;
        const float LogLeft = 89f, LogRight = 103f, LogTop = 200f, LogBottom = 140f;
        const float LogEntryGap = 64f, LogVoiceW = 96f;

        /* ---- CanvasSkipMsg（SKIP 确认弹窗）几何真值（设计单位，1242 基准宽）----
         * 出处：work/tools/dump_ui_skipmsg.py → work/out/UI_SkipMsg_typetree.json
         *（uis.bundle / UI_Avg.prefab / CanvasSkipMsg 子树全量 typetree，节点树见
         * work/out/ui_avg_dump.txt 21~32 行）。调用链反汇编 work/out/disasm_talk_hide/：
         *   SkipAvgClick @0x2171484：mIsLock(@0xC9)=true + SetGobjActive(mSkipMsgObj@0x148, true)
         *     —— 只激活子画布，入场动画由其自带 PlayableDirector 播放；
         *   DoSkipClick @0x217165C：SetGobjActive(mSkipMsgObj,false) → 尾调 FadeDoStop @0x216CE94；
         *   CloseSkipMsgClick @0x2171638：只隐藏弹窗。关闭 = SetGobjActive(false) 瞬时，无出场动画。 */
        const float SkipMaskW = 1844f, SkipMaskH = 2956f;   // Mask sizeDelta（中心锚点，全屏暗幕）
        const float SkipPanelH = 800f;                      // Background sizeDelta.y（横向拉伸到满宽）
        const float SkipTitleW = 600f, SkipTitleH = 110f, SkipTitleY = -86f, SkipTitleSize = 60f;
        const float SkipBodyW = 1242f, SkipBodyH = 200f, SkipBodyY = 30f, SkipBodySize = 48f;
        const float SkipBtnW = 416f, SkipBtnH = 108f, SkipBtnX = 275f, SkipBtnY = 126f;
        const float SkipBtnTextSize = 48f;
        const float SkipBtnTextDY = -14f, SkipBtnTextY = 7f; // 按钮文字 stretch：sizeDelta.y=-14、pos.y=7
        const int SkipSortingOrder = 20;                     // CanvasSkipMsg Canvas m_SortingOrder（overrideSorting）

        /* UI_Avg 常量与 rodata 真值（反汇编）：
         * AVG_TALK_CLOSE_VALUE  = -200  : OnGestureDragging @0x2172CA4 的 f32 -200，
         *   累加的是 EventListener.onDragging 的屏幕像素增量（EventListener.OnDrag @0x25B7338），
         *   低于 -200 才触发关闭；TALK_OBJ_HIDE_OFFSET = 100 是 @0x216E020 的 f32 -100。
         * 时长 0.2s：TweenClose/OpenTalk 都读 rodata 0xBE1A38；
         * DOTweentUtil.UILocalMoveY 的 easeType 默认 1 = Ease.Linear（methods.tsv 签名）。 */
        public const float TalkCloseDragValue = -200f;
        public const float TalkHideOffset = 100f;
        public const float TalkTweenSecs = 0.2f;

        static readonly Color NameColor = new Color(0.8980392f, 0.6627451f, 0.8274510f, 1f); // #E5A9D3
        static readonly Color BodyColor = Color.white;
        static readonly Color OutlineColor = new Color(0f, 0f, 0f, 0.5f);
        /* 自动键的开关态 = 同一个三角图标的颜色，不是换图：
         * UI_Avg.AutoSwitchClick @0x2171378 —— 开→ (1,1,1,1)，关→ GColor.CLR_HALF_WHITE
         * （静态色表 0x220，rodata 0xBE3660 实测 = (1,1,1,0.5)）。
         * 半透明白落在黑色渐变底上就是"三角发灰"，与游戏目视一致。 */
        static readonly Color AutoOnColor = Color.white;
        public static readonly Color AutoOffColor = new Color(1f, 1f, 1f, 0.5f);

        /* CanvasSkipMsg 的 UISprite/Text 序列化色（dump 原值，线性 0..1）：
         * Mask UISprite m_Color=(0,0,0,0.5019608)（UIbak_001 白图 × 黑，Sliced）；
         * TitleText #4D4785 / 正文 #4F4C72（与 skin.json colors.title/label 同源）；
         * 按钮文字 #303030（skin.json colors.btnText）。 */
        static readonly Color SkipMaskColor = new Color(0f, 0f, 0f, 0.5019608f);
        static readonly Color SkipTitleColor = new Color(0.3019608f, 0.2784314f, 0.5215687f, 1f);   // #4D4785
        static readonly Color SkipBodyColor = new Color(0.3098039f, 0.2980392f, 0.4470588f, 1f);    // #4F4C72
        static readonly Color SkipBtnTextColor = new Color(0.1882353f, 0.1882353f, 0.1882353f, 1f); // #303030

        /* 文案：prefab m_Text 原文（dump）—— TitleText '確認@11001@'、正文 Text '@30181@'、
         * BtnClose '取消@11311\r@'、BtnOk '確定@11310@'。@n@ 是游戏 UI 字符串表键（stringdata 包），
         * text/*.json 是剧本台词表（无 30181）。
         * 标题：'確認@11001@' 是开发期残留文本 + 表键 —— 实际游戏运行时标题不显示
         * （编辑器 Simulator 实测我们照翻"确认"后弹窗多出一行大字，与游戏不符），
         * 节点保留、文本置空。其余 literal 部分（取消/確定）按语义翻成简体中文，
         * 正文表键不可得按语义补。 */
        const string SkipTitleStr = "";
        const string SkipBodyStr = "要跳过本段剧情吗？";
        const string SkipCloseStr = "取消";
        const string SkipOkStr = "确定";

        /* ---- 入场动画（PlayableDirector UI_Avg/CanvasSkipMsg/Timeline/In → TimelineAsset UI_AVG_In）----
         * 场景绑定（uis.bundle m_SceneBindings，已按 GO 链核对）：
         *   AnimationTrack "Mask"       → CanvasSkipMsg/Mask（clip "Recorded (4)", pid 2357650571853650383）
         *   AnimationTrack "Backgrount" → CanvasSkipMsg/Background（clip "Recorded (3)", pid -2449757218545749637）
         *   "Event"（EventClip 0.5s，事件载体）、"Dark"（仅顶层 UI_Avg/Timeline/In/Dark 绑定）、
         *   "DarkAct"（activation 0..0.25s）对本弹窗无视觉，忽略。
         * 流式关键帧 = (index, coeff[4])，是三次多项式系数 p(t)=c0·t³+c1·t²+c2·t+c3（AssetStudio
         * StreamedCurveKey 口径：coeff[2]=outSlope、coeff[3]=value；下一键 inSlope 由 p'(Δt) 重建，
         * 并不独立存储）——work/out/UI_Avg_transitions.json 把 coeff[0]/coeff[1] 误标成 in/out slope，
         * 且其 CanvasSkipMsg 条目只含共享 timeline 的顶层轨道（restore_transitions.py 不下钻
         * GroupTrack），那条 "sizeDelta 400→0 / 暗幕 1→0" 是顶层 UI_Avg 的开场（整个 AVG 从屏下
         * 滑入 + 黑幕闪出），不是本弹窗的动画。下面两条曲线按重建后的 Keyframe 原值构造，逐帧
         * Evaluate 与 Unity 关键帧插值完全一致（多项式与 Hermite 端点斜率一一对应）：
         *   Recorded (4)：Mask alpha 0 → 0.5019608（0.25s；p(t)=-64.250984t³+24.094120t²，
         *     p'(0)=0、p'(0.25)=0 = smoothstep 淡入；终值 = Mask 序列化 m_Color.a，动画后停留）；
         *   Recorded (3)：Background scale.y 0 → 1.2 → 1.0（0.4s；p1(t)=-150t³+30t²+6t 起步线性
         *     out=6=1.2/0.2、峰值两端斜率 0；p2(t)=50t³-15t²+1.2 平滑回落；scale.x/z 常值 1 不动画）。
         *   验算：p1(0.2)=1.2、p2(0.2 位移)=1.0、p_alpha(0.25)=0.501961，均与关键帧值吻合。 */
        static readonly Keyframe[] SkipMaskAlphaKeys =
        {
            new Keyframe(0f, 0f, 0f, 0f),
            new Keyframe(0.25f, 0.5019608f, 0f, 0f),
        };
        static readonly Keyframe[] SkipPanelScaleKeys =
        {
            new Keyframe(0f, 0f, 6f, 6f),
            new Keyframe(0.2f, 1.2f, 0f, 0f),
            new Keyframe(0.4f, 1f, 0f, 0f),
        };
        const float SkipPanelPopSecs = 0.4f;    // Recorded (3) stop = 入场动画总时长（暗幕 0.25s 内先到位）
        static readonly AnimationCurve SkipMaskAlphaCurve = new AnimationCurve(SkipMaskAlphaKeys);
        static readonly AnimationCurve SkipPanelScaleCurve = new AnimationCurve(SkipPanelScaleKeys);

        public bool Headless { get; private set; }
        public bool LogVisible { get; private set; }
        public bool SkipConfirmVisible { get; private set; }
        public Text BodyText { get; private set; }
        public Text SpeakerText { get; private set; }
        public Action OnSkipRequest;          // SKIP 键 / X 键 → 先确认（CgRunner.RequestSkipConfirm）
        public Action OnSkipConfirmed;        // 确认 → CgRunner.ConfirmSkip（→ Bootstrap.SkipScript）
        public Action OnSkipCancelled;        // 取消 → CgRunner.CancelSkipConfirm（恢复现场）
        public Action OnLogOpen, OnLogClose; // CgRunner（暂停/恢复自动推进）
        public int LogCount => logEntries.Count;
        public int ButtonCount => buttons.Count;
        public string LogTitle => logTitle != null ? logTitle.text : "";
        public string LogCountText => logCount != null ? logCount.text : "";
        public Sprite AutoSprite => autoIcon != null ? autoIcon.sprite : null;
        public Color AutoIconColor => autoIcon != null ? autoIcon.color : new Color(0, 0, 0, 0);
        public Sprite DialogBackSprite => dialogBack != null ? dialogBack.sprite : null;
        public Sprite SkipSprite => skipIcon != null ? skipIcon.sprite : null;
        public Sprite LogSprite => logIcon != null ? logIcon.sprite : null;
        public float DesignScale => designScale;

        public struct LogEntry
        {
            public string speaker, text, voice;
        }

        readonly List<LogEntry> logEntries = new List<LogEntry>();
        readonly List<ChipButton> buttons = new List<ChipButton>();
        readonly List<Texture2D> textures = new List<Texture2D>();
        readonly List<Sprite> sprites = new List<Sprite>();

        class ChipButton { public GameObject root; public Image icon; public Button button; public string key; }

        // ---- 下拉隐藏对白框状态（对应 UI_Avg 的 mDragDelta / Draggable / mIsTalkClosed / mIsTweening）
        float dragDelta;            // 屏幕像素累计，OnGestureDragStart 清零
        bool dragEnabled;           // EventListener.Draggable：触发关闭后关掉，下次起手再开
        bool talkClosed;            // mIsTalkClosed
        bool talkTweening;          // mIsTweening
        float talkOriY;             // mTalkObjOriY（OnLoadComplete @0x21738E8 记 anchoredPosition.y）
        float talkFromY, talkToY, talkTweenT;
        bool talkTweenOpening;

        CgStage stage;
        CgData data;
        CgAudioSys audioSys;
        Font font;
        string uiRoot;
        JObject skin;
        float designScale = 1f;

        RectTransform canvasRect, dialogRoot, logRoot, logDesignRoot, logViewport, logContent;
        RectTransform skipConfirmRoot, skipDesignRoot, skipPanelRect;
        Image dialogBack, autoIcon, skipIcon, logIcon;
        Image skipMaskImg, skipCloseImg, skipOkImg;
        Text logTitle, logCount, logEmpty;
        Text skipTitle, skipBody;
        ScrollRect logScroll;
        Scrollbar logBar;
        Sprite spBack, spAuto, spLog, spSkip, spVoice, spCancel, spWhite, spHandle, spApply, spPanel;
        Button closeButton;
        float skipAnimT;          // 入场动画时钟（unscaled 秒，ShowSkipConfirm 时清零）
        bool skipAnimPlaying;

        // ================================================================ 创建

        public static CgDialogUi Create(CgStage stage, CgData data, CgAudioSys audio, Font font, bool headless)
        {
            var go = new GameObject("CgDialogUi", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(stage.UiRoot, false);
            var ui = go.AddComponent<CgDialogUi>();
            ui.Headless = headless;
            ui.stage = stage;
            ui.data = data;
            ui.audioSys = audio;
            ui.font = font;
            if (headless) ui.BuildHeadless();
            else ui.BuildUi();
            return ui;
        }

        void BuildHeadless()
        {
            // 无头只保留打字机落点，不建任何画布/贴图（不影响 dump 与批跑速度）。
            var bodyGo = new GameObject("DialogHeadlessTalk", typeof(RectTransform));
            bodyGo.layer = CgStage.LayerUi;
            bodyGo.transform.SetParent(transform, false);
            BodyText = bodyGo.AddComponent<Text>();
            BodyText.font = font;
            BodyText.fontSize = (int)TalkSize;
            BodyText.color = BodyColor;
            BodyText.supportRichText = false;
            BodyText.raycastTarget = false;
            bodyGo.SetActive(false);

            var nameGo = new GameObject("DialogHeadlessName", typeof(RectTransform));
            nameGo.layer = CgStage.LayerUi;
            nameGo.transform.SetParent(transform, false);
            SpeakerText = nameGo.AddComponent<Text>();
            SpeakerText.font = font;
            SpeakerText.fontSize = (int)NameSize;
            SpeakerText.color = NameColor;
            SpeakerText.raycastTarget = false;
            nameGo.SetActive(false);
        }

        void BuildUi()
        {
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgDialogEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            canvasRect = (RectTransform)transform;
            Stretch(canvasRect);
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 6;          // UI_Avg/CanvasTextBack 的原版 sortingOrder
            gameObject.AddComponent<GraphicRaycaster>();

            LoadSkin();
            BuildDialog();
            BuildLog();
            BuildSkipConfirm();
            ApplyScale(true);
        }

        // ================================================================ 皮肤

        void LoadSkin()
        {
            foreach (var root in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var p = Path.Combine(root, "ui");
                if (File.Exists(Path.Combine(p, "dialogue_skin.json"))) { uiRoot = p; break; }
            }
            if (uiRoot == null)
            {
                Debug.LogWarning("[TKFM] [dialog] 缺 ui/dialogue_skin.json（先跑 work/tools/export_ui_dialogue.py）");
                return;
            }
            try { skin = JObject.Parse(File.ReadAllText(Path.Combine(uiRoot, "dialogue_skin.json"))); }
            catch (Exception e) { Debug.LogWarning("[TKFM] [dialog] dialogue_skin.json 解析失败: " + e.Message); }

            spBack = LoadSprite("dialogBack", "ui_avg_talk_back.png", Vector4.zero);
            spAuto = LoadSprite("btnAuto", "ui_avg_btn_auto.png", Vector4.zero);
            spLog = LoadSprite("btnLog", "ui_avg_btn_log.png", Vector4.zero);
            spSkip = LoadSprite("btnSkip", "ui_avg_btn_skip.png", Vector4.zero);
            spVoice = LoadSprite("btnVoice", "ui_avg_btn_voice.png", Vector4.zero);
            spHandle = LoadSprite("scrollHandle", "ui_avg_scroll_handle.png", new Vector4(10, 10, 10, 10));
            spCancel = LoadSpriteRaw("ui_btn_cancel.png", Vector4.zero);
            spApply = LoadSpriteRaw("ui_btn_apply.png", Vector4.zero);
            spWhite = LoadSpriteRaw("ui_bak_white.png", new Vector4(10, 10, 10, 10));
            // CanvasSkipMsg 复用皮肤：Mask=UIbak_001（spWhite）、Background=UIbak_045、
            // BtnClose=UIbtn_005（spCancel）、BtnOk=UIbtn_006（spApply）——弹窗节点的 UISprite
            // m_Sprite path_id 与 export_ui_skin.py 的 TARGETS 完全一致（dump_ui_skipmsg.py 核对），
            // 不重复导出贴图。panel 的 9-slice 边框 = skin.json sprites.panel.border。
            spPanel = LoadSpriteRaw("ui_bak_panel.png", new Vector4(123f, 123f, 123f, 123f));
            if (spBack == null) spBack = MakeGradientSprite();
        }

        Sprite LoadSprite(string key, string fallbackFile, Vector4 fallbackBorder)
        {
            string file = fallbackFile;
            var border = fallbackBorder;
            var node = skin != null ? skin["sprites"]?[key] : null;
            if (node != null)
            {
                file = (string)node["file"] ?? file;
                var b = node["border"] as JArray;
                if (b != null && b.Count >= 4)
                    border = new Vector4((float)b[0], (float)b[1], (float)b[2], (float)b[3]);
            }
            return LoadSpriteRaw(file, border);
        }

        Sprite LoadSpriteRaw(string file, Vector4 border)
        {
            if (uiRoot == null || string.IsNullOrEmpty(file)) return null;
            var p = Path.Combine(uiRoot, file);
            if (!File.Exists(p)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p)))
            {
                DestroyNow(tex);
                return null;
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = file;
            textures.Add(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f),
                                   100f, 0, SpriteMeshType.FullRect, border);
            sp.name = file;
            sprites.Add(sp);
            return sp;
        }

        // 数据目录缺 UI 素材时的兜底：还原 UIbak_002 的黑→透明渐变（RGB 黑，alpha 0→216/255）。
        Sprite MakeGradientSprite()
        {
            const int h = 256;
            var tex = new Texture2D(1, h, TextureFormat.RGBA32, false);
            var px = new Color32[h];
            for (int y = 0; y < h; y++)
            {
                // Texture2D 行 0 = 底部。底部最深，顶部透明。
                float t = 1f - y / (h - 1f);
                float a = Mathf.Lerp(0f, 216f, Mathf.SmoothStep(0.15f, 1f, t));
                px[y] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(a));
            }
            tex.SetPixels32(px);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply();
            textures.Add(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, 1, h), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            sprites.Add(sp);
            return sp;
        }

        // ================================================================ 对白框

        void BuildDialog()
        {
            var root = NewUi("CanvasTextBack", canvasRect);
            dialogRoot = (RectTransform)root.transform;
            dialogRoot.anchorMin = dialogRoot.anchorMax = new Vector2(0.5f, 0f);
            dialogRoot.pivot = new Vector2(0.5f, 0f);
            dialogRoot.sizeDelta = new Vector2(TalkW, TalkH);
            dialogRoot.anchoredPosition = Vector2.zero;

            var bg = root.AddComponent<Image>();
            bg.sprite = spBack;
            bg.color = Color.white;
            bg.type = Image.Type.Simple;          // UIbak_002 是整条竖向渐变，9-slice 会破坏曲线
            bg.raycastTarget = false;
            dialogBack = bg;

            SpeakerText = NewText("TextName", dialogRoot, NameSize, NameColor, TextAnchor.MiddleLeft,
                                  new Vector2(NameX, NameY), new Vector2(NameW, NameH), new Vector2(0, 0.5f));
            SpeakerText.horizontalOverflow = HorizontalWrapMode.Overflow;
            SpeakerText.verticalOverflow = VerticalWrapMode.Overflow;
            AddOutline(SpeakerText.gameObject);

            BodyText = NewText("TextTalk", dialogRoot, TalkSize, BodyColor, TextAnchor.UpperLeft,
                               new Vector2(TalkX, TalkY), new Vector2(TalkTextW, TalkTextH), new Vector2(0, 1));
            BodyText.lineSpacing = 1.2f;
            BodyText.supportRichText = false;
            AddOutline(BodyText.gameObject);

            buttons.Clear();
            autoIcon = MakeIconButton("BtnAuto", BtnAutoX, BtnY, BtnW, BtnH,
                                      spAuto, IconW, IconH, IconScale, ToggleAuto);
            skipIcon = MakeIconButton("BtnSkip", BtnSkipX, BtnY, BtnW, BtnH,
                                      spSkip, SkipIconW, SkipIconH, 1f, SkipScript);
            logIcon = MakeIconButton("BtnLog", BtnLogX, BtnY, BtnW, BtnH,
                                     spLog, IconW, IconH, IconScale, OpenLog);
            SetAuto(false);
            // 真值 OnLoadComplete @0x21738E8：把对白框初始 anchoredPosition.y 存进 mTalkObjOriY，
            // TweenOpenTalk 就是补间回这个值。
            talkOriY = dialogRoot.anchoredPosition.y;
            ResetTalkHidden();
        }

        void AddOutline(GameObject go)
        {
            var o = go.AddComponent<Outline>();
            o.effectColor = OutlineColor;
            o.effectDistance = new Vector2(1f, -1f);   // GradientOutline m_EffectDistance，Size=1
            o.useGraphicAlpha = true;
        }

        Image MakeIconButton(string name, float x, float y, float w, float h,
                             Sprite icon, float iw, float ih, float iconScale, Action onClick)
        {
            var go = NewUi(name, dialogRoot);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, y);
            var hit = go.AddComponent<Image>();
            hit.color = Color.clear;                  // 只做点击区域（原版底图 alpha=0）
            hit.raycastTarget = true;

            var iconGo = NewUi("Icon", rt);
            var irt = (RectTransform)iconGo.transform;
            irt.anchorMin = irt.anchorMax = new Vector2(0.5f, 0.5f);
            irt.pivot = new Vector2(0.5f, 0.5f);
            irt.sizeDelta = new Vector2(iw, ih);
            irt.localScale = new Vector3(iconScale, iconScale, 1f);
            var img = iconGo.AddComponent<Image>();
            img.sprite = icon;
            img.preserveAspect = false;
            img.raycastTarget = false;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            buttons.Add(new ChipButton { root = go, icon = img, button = btn, key = name });
            return img;
        }

        public void SetAuto(bool on)
        {
            if (autoIcon == null) return;
            autoIcon.sprite = spAuto;                 // 始终是 UIbtn_002 单个三角
            autoIcon.color = on ? AutoOnColor : AutoOffColor;
        }

        void ToggleAuto() { if (OnAutoToggle != null) OnAutoToggle(); }

        public Action OnAutoToggle;      // CgRunner.ToggleAuto

        // SKIP 图标点击 → 统一走确认（不直接终止）。X 键由 Bootstrap 调同一个 RequestSkipConfirm。
        void SkipScript() { OnSkipRequest?.Invoke(); }

        // ================================================================ 日志面板

        void BuildLog()
        {
            var mask = NewUi("CanvasLog", canvasRect);
            logRoot = (RectTransform)mask.transform;
            Stretch(logRoot);
            var mi = mask.AddComponent<Image>();
            mi.color = new Color(0f, 0f, 0f, 0.784f);   // CanvasLog/Mask UISprite.m_Color
            mi.raycastTarget = true;
            var mb = mask.AddComponent<Button>();
            mb.transition = Selectable.Transition.None;
            mb.targetGraphic = mi;
            mb.onClick.AddListener(CloseLog);

            var design = NewUi("LogDesign", logRoot);
            logDesignRoot = (RectTransform)design.transform;
            logDesignRoot.anchorMin = logDesignRoot.anchorMax = new Vector2(0.5f, 0.5f);
            logDesignRoot.pivot = new Vector2(0.5f, 0.5f);
            logDesignRoot.sizeDelta = new Vector2(DesignWidth, 2760f);
            logDesignRoot.anchoredPosition = Vector2.zero;

            logTitle = NewText("Title", logDesignRoot, 54f, NameColor, TextAnchor.MiddleLeft,
                               new Vector2(LogLeft, -70f), new Vector2(620f, 70f), new Vector2(0, 1),
                               new Vector2(0, 1));
            logTitle.text = "已播放剧本";
            logCount = NewText("Count", logDesignRoot, 30f, new Color(1f, 1f, 1f, 0.55f), TextAnchor.MiddleLeft,
                               new Vector2(LogLeft, -140f), new Vector2(700f, 40f), new Vector2(0, 1),
                               new Vector2(0, 1));
            logCount.text = "";

            // 关闭：沿用设置弹窗的丝带按钮（UIbtn_005），整图拉伸
            var closeGo = NewUi("Close", logDesignRoot);
            var crt = (RectTransform)closeGo.transform;
            crt.anchorMin = crt.anchorMax = new Vector2(1f, 1f);
            crt.pivot = new Vector2(1f, 1f);
            crt.sizeDelta = new Vector2(208f, 54f);
            crt.anchoredPosition = new Vector2(-LogRight, -70f);
            var ci = closeGo.AddComponent<Image>();
            ci.sprite = spCancel;
            ci.type = Image.Type.Simple;
            ci.raycastTarget = true;
            closeButton = closeGo.AddComponent<Button>();
            closeButton.targetGraphic = ci;
            closeButton.onClick.AddListener(CloseLog);
            var ct = NewText("T", crt, 26f, new Color(0.19f, 0.19f, 0.19f), TextAnchor.MiddleCenter,
                             Vector2.zero, new Vector2(-40f, -10f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            ct.text = "关闭";

            // 滚动区（CanvasLog/Viewport + Scrollbar Vertical 的等价物）
            var scrollGo = NewUi("Scroll", logDesignRoot);
            var srt = (RectTransform)scrollGo.transform;
            srt.anchorMin = new Vector2(0, 0); srt.anchorMax = new Vector2(1, 1);
            srt.offsetMin = new Vector2(LogLeft, LogBottom);
            srt.offsetMax = new Vector2(-LogRight, -LogTop);

            var viewport = NewUi("Viewport", srt);
            logViewport = (RectTransform)viewport.transform;
            Stretch(logViewport);
            var vimg = viewport.AddComponent<Image>();
            vimg.color = Color.clear;
            vimg.raycastTarget = true;
            viewport.AddComponent<RectMask2D>();

            logContent = (RectTransform)NewUi("Content", logViewport).transform;
            logContent.anchorMin = new Vector2(0, 1); logContent.anchorMax = new Vector2(1, 1);
            logContent.pivot = new Vector2(0.5f, 1); logContent.sizeDelta = new Vector2(0, 0);
            logContent.anchoredPosition = Vector2.zero;

            var sbGo = NewUi("Scrollbar", srt);
            var sbrt = (RectTransform)sbGo.transform;
            sbrt.anchorMin = new Vector2(1, 0); sbrt.anchorMax = new Vector2(1, 1);
            sbrt.pivot = new Vector2(0, 0.5f);
            sbrt.sizeDelta = new Vector2(20f, 0);
            sbrt.anchoredPosition = new Vector2(26f, 0);
            var track = sbGo.AddComponent<Image>();
            track.color = new Color(1f, 1f, 1f, 0.10f);
            track.sprite = spWhite; track.type = Image.Type.Sliced;
            logBar = sbGo.AddComponent<Scrollbar>();
            logBar.direction = Scrollbar.Direction.BottomToTop;
            logBar.targetGraphic = track;
            var slide = NewUi("Sliding Area", sbrt);
            Stretch((RectTransform)slide.transform);
            var handle = NewUi("Handle", slide.transform);
            var hrt = (RectTransform)handle.transform;
            hrt.anchorMin = new Vector2(0, 0); hrt.anchorMax = new Vector2(1, 1);
            hrt.offsetMin = new Vector2(2, 2); hrt.offsetMax = new Vector2(-2, -2);
            var hi = handle.AddComponent<Image>();
            hi.sprite = spHandle; hi.type = Image.Type.Simple;
            hi.color = new Color(1f, 1f, 1f, 0.75f);
            logBar.handleRect = hrt;
            logBar.size = 0.2f;
            logBar.value = 0f;

            logScroll = scrollGo.AddComponent<ScrollRect>();
            logScroll.viewport = logViewport;
            logScroll.content = logContent;
            logScroll.horizontal = false;
            logScroll.vertical = true;
            logScroll.movementType = ScrollRect.MovementType.Clamped;
            logScroll.scrollSensitivity = 40f;
            logScroll.inertia = true;
            logScroll.verticalScrollbar = logBar;
            logScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

            logEmpty = NewText("Empty", logDesignRoot, 34f, new Color(1f, 1f, 1f, 0.45f), TextAnchor.MiddleCenter,
                               new Vector2(0, -300f), new Vector2(1100f, 80f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            logEmpty.text = "本剧本还没有已播放的台词";

            logRoot.gameObject.SetActive(false);
        }

        /* ---- SKIP 确认弹窗 = 原版 CanvasSkipMsg 复刻（2026-11-14）--------------------
         * 节点名与 prefab 一致（CanvasSkipMsg/Mask/Background/TitleText/Text/BtnClose/BtnOk，
         * 方便对照 work/out/UI_SkipMsg_typetree.json）。几何/颜色/文字/动画全部按 dump 真值
         * （见文件头 Skip* 常量与曲线注释），按 1242 设计宽随 designScale 缩放。
         * Mask raycastTarget=true 常开：弹窗期间挡住透传点击（原版 Mask UISprite m_RaycastTarget=1），
         * 按钮只调 OnSkipConfirmed / OnSkipCancelled，冻结/恢复由 CgRunner 负责（RequestSkipConfirm
         * 的去重 = 原版 SkipAvgClick 的 mIsLock 门）。BlurMaskMgr（模糊管理器）无数据可复刻，忽略。 */
        void BuildSkipConfirm()
        {
            var root = NewUi("CanvasSkipMsg", canvasRect);
            skipConfirmRoot = (RectTransform)root.transform;
            Stretch(skipConfirmRoot);
            // 原版 CanvasSkipMsg 自带 Canvas（renderMode=2 ScreenSpaceOverlay、overrideSorting=true、
            // m_SortingOrder=20，dump 原值）+ GraphicRaycaster —— 嵌套画布保证盖在对白框(order 6)上。
            var cv = root.AddComponent<Canvas>();
            cv.overrideSorting = true;
            cv.sortingOrder = SkipSortingOrder;
            root.AddComponent<GraphicRaycaster>();

            var design = NewUi("SkipDesign", skipConfirmRoot);
            skipDesignRoot = (RectTransform)design.transform;
            skipDesignRoot.anchorMin = skipDesignRoot.anchorMax = new Vector2(0.5f, 0.5f);
            skipDesignRoot.pivot = new Vector2(0.5f, 0.5f);
            skipDesignRoot.sizeDelta = new Vector2(DesignWidth, 1600f);
            skipDesignRoot.anchoredPosition = Vector2.zero;

            // Mask：全屏暗幕（UIbak_001 白图 × 黑 0.5019608、Sliced、1844×2956 中心锚点）。
            // alpha 由入场动画 0 → 0.5019608 淡入（0.25s）并停在终值（= 序列化静息值）。
            var mask = NewUi("Mask", skipDesignRoot);
            var mrt = (RectTransform)mask.transform;
            mrt.anchorMin = mrt.anchorMax = new Vector2(0.5f, 0.5f);
            mrt.pivot = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(SkipMaskW, SkipMaskH);
            mrt.anchoredPosition = Vector2.zero;
            skipMaskImg = mask.AddComponent<Image>();
            skipMaskImg.sprite = spWhite;
            skipMaskImg.type = Image.Type.Sliced;      // UISprite m_Type=1、m_FillCenter=1
            skipMaskImg.color = SkipMaskColor;
            skipMaskImg.raycastTarget = true;

            // Background：白/淡蓝面板（UIbak_045 = ui_bak_panel.png，与设置弹窗同素材），
            // 横向拉伸到满宽、竖向 800 居中（anchorMin=(0,0.5)/anchorMax=(1,0.5)/sizeDelta=(0,800)）；
            // scale.y 由入场动画 0 → 1.2 → 1 弹性展开（0.4s，横带展开到满）。
            var bg = NewUi("Background", skipDesignRoot);
            skipPanelRect = (RectTransform)bg.transform;
            skipPanelRect.anchorMin = new Vector2(0f, 0.5f);
            skipPanelRect.anchorMax = new Vector2(1f, 0.5f);
            skipPanelRect.pivot = new Vector2(0.5f, 0.5f);
            skipPanelRect.sizeDelta = new Vector2(0f, SkipPanelH);
            skipPanelRect.anchoredPosition = Vector2.zero;
            var bi = bg.AddComponent<Image>();
            bi.sprite = spPanel;
            bi.type = Image.Type.Sliced;               // UISprite m_Type=1
            bi.color = Color.white;                    // UISprite m_Color (1,1,1,1)
            bi.raycastTarget = true;

            // TitleText：顶部中心锚点(0.5,1) 600×110 @(0,-86)，60 号 #4D4785，MiddleCenter（dump 原值）。
            // 2026-11-14 修正：此前漏传 anchorPoint 落在默认 (0.5,0.5)，标题掉到面板中部
            //（截图可见"确认"悬在正文下方）——虽然文本已置空不可见，锚点仍按 dump 对齐。
            skipTitle = NewText("TitleText", skipPanelRect, SkipTitleSize, SkipTitleColor,
                                TextAnchor.MiddleCenter, new Vector2(0f, SkipTitleY),
                                new Vector2(SkipTitleW, SkipTitleH), new Vector2(0.5f, 1f),
                                new Vector2(0.5f, 1f));
            skipTitle.text = SkipTitleStr;
            // 正文 Text：中心 1242×200 @(0,30)，48 号 #4F4C72，m_LineSpacing=1.35。
            skipBody = NewText("Text", skipPanelRect, SkipBodySize, SkipBodyColor,
                               TextAnchor.MiddleCenter, new Vector2(0f, SkipBodyY),
                               new Vector2(SkipBodyW, SkipBodyH), new Vector2(0.5f, 0.5f));
            skipBody.text = SkipBodyStr;
            skipBody.lineSpacing = 1.35f;
            // 字体注：prefab 里 TitleText/按钮 Text 的 font pid 9055909708535192519、正文 pid
            // -6266439097423492187（= dialogue_skin.json 的 NotoSansCJKtc-Medium）。前者不在
            // uis.bundle（游戏侧另一字体 bundle），工程只带 Noto → 四条文字统一用正文字体。

            MakeSkipButton("BtnClose", spCancel, SkipCloseStr, new Vector2(-SkipBtnX, SkipBtnY),
                           () => OnSkipCancelled?.Invoke());
            MakeSkipButton("BtnOk", spApply ?? spCancel, SkipOkStr, new Vector2(SkipBtnX, SkipBtnY),
                           () => OnSkipConfirmed?.Invoke());

            skipConfirmRoot.gameObject.SetActive(false);
        }

        // 按钮：416×108 @底部中心锚点(0.5,0)；UIbtn_005/006（ui_btn_cancel/apply.png，与设置弹窗
        // 底键同素材）整图拉伸（UISprite m_Type=0 Simple）；Button transition=ColorTint（序列化
        // colors = uGUI 默认值）；文字 stretch inset (0,-14) @(0,7)、48 号 #303030。
        void MakeSkipButton(string name, Sprite sprite, string label, Vector2 pos, Action onClick)
        {
            var go = NewUi(name, skipPanelRect);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(SkipBtnW, SkipBtnH);
            rt.anchoredPosition = pos;
            var img = go.AddComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Simple;
            img.raycastTarget = true;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick());
            if (name == "BtnClose") skipCloseImg = img; else skipOkImg = img;
            var t = NewText("Text", rt, SkipBtnTextSize, SkipBtnTextColor, TextAnchor.MiddleCenter,
                            new Vector2(0f, SkipBtnTextY), new Vector2(0f, SkipBtnTextDY),
                            new Vector2(0.5f, 0.5f));
            var trt = (RectTransform)t.transform;      // 拉伸铺满按钮（NewText 只支持点锚点）
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            t.text = label;
        }

        public void ShowSkipConfirm()
        {
            if (Headless || skipConfirmRoot == null) return;
            if (SkipConfirmVisible) return;    // 对齐 SkipAvgClick 的 mIsLock 门：重复调用不重置入场动画
            SkipConfirmVisible = true;
            skipAnimT = 0f;
            skipAnimPlaying = true;
            ApplySkipAnim();                   // t=0 状态：暗幕 alpha=0、面板 scale.y=0（横带未展开）
            skipConfirmRoot.gameObject.SetActive(true);
            SetButtonsActive(false);           // 确认期间不再响应对白框三键
            Canvas.ForceUpdateCanvases();
            Debug.Log("[TKFM] [dialog] skip confirm open");
        }

        public void HideSkipConfirm()
        {
            SkipConfirmVisible = false;
            skipAnimPlaying = false;
            // 原版 DoSkipClick/CloseSkipMsgClick 都是 SetGobjActive(false)：瞬时隐藏，无出场动画
            if (skipConfirmRoot != null) skipConfirmRoot.gameObject.SetActive(false);
            // 没被手势隐藏时恢复三键（确认/取消都会回到原对白状态）
            if (!talkClosed) SetButtonsActive(true);
            Debug.Log("[TKFM] [dialog] skip confirm close");
        }

        /* 入场动画驱动（两个 AnimationCurve 逐帧 Evaluate）。用 unscaledDeltaTime —— 与对白框
         * 补间（Time.deltaTime，与原版 DOTween 默认受 Time.timeScale 影响的口径一致）相反：
         * SKIP 弹窗打开时 CgRunner.Frozen 会把 Time.timeScale 置 0（原版只用 mIsLock 锁输入、
         * 不动 timeScale），scaled 时间在冻结期不走表，而原版 PlayableDirector 的入场动画
         * 照播 —— 所以这里必须走 unscaled 时间，播完停在终值（暗幕 0.5019608、scale.y=1）。 */
        void StepSkipAnim(float dt)
        {
            if (!skipAnimPlaying) return;
            skipAnimT = Mathf.Min(skipAnimT + dt, SkipPanelPopSecs);
            ApplySkipAnim();
            if (skipAnimT >= SkipPanelPopSecs - 1e-4f) skipAnimPlaying = false;
        }

        void ApplySkipAnim()
        {
            if (skipMaskImg != null)
            {
                var c = SkipMaskColor;
                c.a = SkipMaskAlphaCurve.Evaluate(skipAnimT);
                skipMaskImg.color = c;
            }
            if (skipPanelRect != null)
                skipPanelRect.localScale = new Vector3(1f, SkipPanelScaleCurve.Evaluate(skipAnimT), 1f);
        }

        public void AddLog(string speaker, string text, string voice)
        {
            logEntries.Add(new LogEntry { speaker = speaker ?? "", text = text ?? "", voice = voice });
            if (LogVisible) RebuildLog();
        }

        public void ClearLog()
        {
            logEntries.Clear();
            if (LogVisible) RebuildLog();
        }

        public void OpenLog()
        {
            if (Headless || logRoot == null) return;
            if (LogVisible) return;
            OnLogOpen?.Invoke();
            LogVisible = true;
            logRoot.gameObject.SetActive(true);
            RebuildLog();
            Canvas.ForceUpdateCanvases();
            if (logScroll != null) logScroll.verticalNormalizedPosition = 0f;   // 最新一句在底部
            Debug.Log("[TKFM] [dialog] log open");
        }

        public void CloseLog()
        {
            if (!LogVisible) return;
            LogVisible = false;
            if (logRoot != null) logRoot.gameObject.SetActive(false);
            OnLogClose?.Invoke();
            Debug.Log("[TKFM] [dialog] log close");
        }

        void RebuildLog()
        {
            if (logContent == null) return;
            for (int i = logContent.childCount - 1; i >= 0; i--)
            {
                var go = logContent.GetChild(i).gameObject;
                go.SetActive(false);
                DestroyNow(go);
            }
            logCount.text = $"savg{currentScriptId} · {logEntries.Count} 句";
            logEmpty.gameObject.SetActive(logEntries.Count == 0);

            float width = logViewport != null && logViewport.rect.width > 10 ? logViewport.rect.width : 1050f;
            float y = 0f;
            foreach (var e in logEntries)
            {
                bool hasName = !string.IsNullOrEmpty(e.speaker);
                bool hasVoice = !string.IsNullOrEmpty(e.voice);
                float nameH = hasName ? 64f : 0f;
                float bodyW = width - (hasVoice ? LogVoiceW : 0f) - 8f;
                var body = NewLogText("Talk", bodyW, TalkSize, BodyColor, TextAnchor.UpperLeft);
                body.text = e.text;
                float bodyH = Mathf.Max(TalkSize * 1.5f, body.preferredHeight);

                var row = NewUi("Entry", logContent);
                var rt = (RectTransform)row.transform;
                rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(1, 1);
                rt.pivot = new Vector2(0.5f, 1);
                float h = nameH + bodyH + LogEntryGap;
                rt.sizeDelta = new Vector2(0, h);
                rt.anchoredPosition = new Vector2(0, -y);

                if (hasName)
                {
                    var name = NewText("Name", rt, NameSize, NameColor, TextAnchor.UpperLeft,
                                       new Vector2(0, 0), new Vector2(bodyW, nameH), new Vector2(0, 1),
                                       new Vector2(0, 1));
                    name.text = e.speaker;
                    name.horizontalOverflow = HorizontalWrapMode.Overflow;
                    AddOutline(name.gameObject);
                }
                body.transform.SetParent(rt, false);
                var brt = (RectTransform)body.transform;
                brt.anchorMin = brt.anchorMax = new Vector2(0, 1);
                brt.pivot = new Vector2(0, 1);
                brt.sizeDelta = new Vector2(bodyW, bodyH);
                brt.anchoredPosition = new Vector2(0, -nameH);
                AddOutline(body.gameObject);

                if (hasVoice && spVoice != null)
                {
                    var vgo = NewUi("BtnVoice", rt);
                    var vrt = (RectTransform)vgo.transform;
                    vrt.anchorMin = vrt.anchorMax = new Vector2(1, 1);
                    vrt.pivot = new Vector2(1, 1);
                    vrt.sizeDelta = new Vector2(76, 62);
                    vrt.anchoredPosition = new Vector2(-8, -nameH);
                    var vimg = vgo.AddComponent<Image>();
                    vimg.color = Color.clear;
                    vimg.raycastTarget = true;
                    var ic = NewUi("Icon", vrt);
                    var irt = (RectTransform)ic.transform;
                    irt.anchorMin = irt.anchorMax = new Vector2(0.5f, 0.5f);
                    irt.pivot = new Vector2(0.5f, 0.5f);
                    irt.sizeDelta = new Vector2(IconW, IconH);
                    irt.localScale = new Vector3(IconScale, IconScale, 1f);
                    var iimg = ic.AddComponent<Image>();
                    iimg.sprite = spVoice;
                    iimg.raycastTarget = false;
                    var vb = vgo.AddComponent<Button>();
                    vb.targetGraphic = iimg;
                    string voice = e.voice;
                    vb.onClick.AddListener(() => { if (audioSys != null) audioSys.PlayVoice(voice); });
                }
                y += h;
            }
            logContent.sizeDelta = new Vector2(0, y);
        }

        string currentScriptId = "";
        public void SetScript(string sid)
        {
            currentScriptId = sid ?? "";
            if (logCount != null) logCount.text = $"savg{currentScriptId} · {logEntries.Count} 句";
        }

        Text NewLogText(string name, float width, float size, Color color, TextAnchor anchor)
        {
            var go = NewUi(name, logContent);
            var t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = Mathf.RoundToInt(size);
            t.color = color;
            t.alignment = anchor;
            t.raycastTarget = false;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.lineSpacing = 1.2f;
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.sizeDelta = new Vector2(width, 10f);
            return t;
        }

        // ================================================================ 显示/缩放

        public void Show()
        {
            if (Headless || dialogRoot == null) return;
            // 只管逻辑显隐。手势隐藏态是「对白框被移出屏幕」，由 talkClosed +
            // anchoredPosition.y 单独承载 —— 自动播放/快进每句台词都会调 Show()，
            // 但不会把框拉回来（真值 DoAvgEvt 不经过 NextStepClick）。
            dialogRoot.gameObject.SetActive(true);
        }

        public void Hide()
        {
            if (Headless) return;
            if (SkipConfirmVisible) HideSkipConfirm();
            CloseLog();
            if (dialogRoot != null) dialogRoot.gameObject.SetActive(false);
        }

        // ================================================================ 下拉隐藏对白框（UI_Avg 真值）

        /// <summary>一次新的拖拽起手：OnGestureDragStart @0x2172C78（mDragDelta=0、Draggable=true）。</summary>
        public void BeginGestureDrag()
        {
            if (Headless) return;
            dragDelta = 0f;
            dragEnabled = true;
        }

        /// <summary>逐帧 onDragging @0x2172C9C：累加屏幕像素 deltaY，越过 -200 触发关闭并关掉 Draggable。</summary>
        public bool GestureDrag(float deltaYScreenPixels)
        {
            if (Headless || !dragEnabled) return false;
            dragDelta += deltaYScreenPixels;
            if (dragDelta >= TalkCloseDragValue) return false;    // b.pl：未达阈值
            dragEnabled = false;
            TweenCloseTalk();
            return true;
        }

        /// <summary>NextStepClick @0x21714AC 的第一分支：隐藏态点击只补间展开，并且不推进剧情。</summary>
        public bool RestoreTalkByClick()
        {
            if (Headless || !talkClosed) return false;
            TweenOpenTalk();
            return true;
        }

        /// <summary>剧本开场 OnShow(true) @0x2174FD8 / 0x2175078：清隐藏态 + 对白框位置复原。</summary>
        public void ResetTalkHidden()
        {
            dragDelta = 0f;
            dragEnabled = true;
            talkClosed = false;
            talkTweening = false;
            talkTweenT = 0f;
            talkFromY = talkToY = talkOriY;
            SetButtonsActive(true);
            if (!Headless && dialogRoot != null) SetTalkY(talkOriY);
        }

        /* TweenCloseTalk 的门 @0x216DF90：mTalkObj.activeSelf && CanNextClick &&
         * !mIsTweening && !mIsTalkClosed。游戏的 CanNextClick = !mIsLock &&
         * mActorMover==null && !CameraEff.IsEffing（get_CanNextClick @0x21620EC）；
         * Unity 侧过场锁由 await 表达、没有单一状态字段，这里用「模态/日志/补间/已隐藏」
         * 近似（更宽松，只影响过场期间能否下拉，不影响推进与音画）。 */
        bool CanCloseTalk => dialogRoot != null && dialogRoot.gameObject.activeSelf
                             && !talkTweening && !talkClosed && !LogVisible;

        void TweenCloseTalk()
        {
            if (Headless || !CanCloseTalk) return;
            talkTweening = true;                 // @0x216DFE0 strb [0xcb]
            SetButtonsActive(false);             // @0x216DFD0 mBtnMenuObj.SetActive(false)
            // @0x216E018 / 0x216E028：targetY = 当前 y - sizeDelta.y - 100
            StartTalkTween(dialogRoot.anchoredPosition.y - dialogRoot.sizeDelta.y - TalkHideOffset, false);
        }

        void TweenOpenTalk()
        {
            if (Headless) return;
            // @0x216E0D8 strh 0x0100 一次写两枚 bool：mIsTalkClosed=false, mIsTweening=true
            talkClosed = false;
            talkTweening = true;
            StartTalkTween(talkOriY, true);
        }

        void StartTalkTween(float toY, bool opening)
        {
            talkFromY = dialogRoot != null ? dialogRoot.anchoredPosition.y : talkOriY;
            talkToY = toY;
            talkTweenT = 0f;
            talkTweenOpening = opening;
            if (Headless || dialogRoot == null) FinishTalkTween();   // 无头不做动画，直落终态
        }

        // Ease.Linear（UILocalMoveY 的 easeType 默认 1）+ 0.2s；用 scaled deltaTime，
        // 与原版 DOTween 默认受 Time.timeScale 影响一致（快进时动画同步加速）。
        void StepTalkTween(float dt)
        {
            if (!talkTweening || dialogRoot == null) return;
            talkTweenT = Mathf.Min(1f, talkTweenT + dt / TalkTweenSecs);
            SetTalkY(Mathf.Lerp(talkFromY, talkToY, talkTweenT));
            if (talkTweenT >= 1f - 1e-5f) FinishTalkTween();
        }

        void FinishTalkTween()
        {
            if (talkTweenOpening)
            {
                // TweenOpenTalkEnd @0x216E134：mIsTweening=false + 按钮组重新显示
                talkTweening = false;
                SetButtonsActive(true);
            }
            else
            {
                // TweenCloseTalkEnd @0x216E07C：strh 1 → mIsTalkClosed=true, mIsTweening=false
                talkClosed = true;
                talkTweening = false;
            }
        }

        void SetTalkY(float y)
        {
            if (dialogRoot == null) return;
            var p = dialogRoot.anchoredPosition;
            p.y = y;
            dialogRoot.anchoredPosition = p;
        }

        void SetButtonsActive(bool on)
        {
            foreach (var b in buttons)
                if (b.root != null && b.root.activeSelf != on) b.root.SetActive(on);
        }

        public void SetSpeaker(string s)
        {
            if (SpeakerText != null) SpeakerText.text = s ?? "";
        }

        public void SetBody(string s)
        {
            if (BodyText != null) BodyText.text = s ?? "";
        }

        public void ClearTalk()
        {
            SetSpeaker("");
            SetBody("");
        }

        void Update()
        {
            if (Headless) return;
            ApplyScale(false);
            StepTalkTween(Time.deltaTime);
            if (skipAnimPlaying) StepSkipAnim(Time.unscaledDeltaTime);
            if (LogVisible && Input.GetKeyDown(KeyCode.Escape)) CloseLog();
        }

        void ApplyScale(bool force)
        {
            if (canvasRect == null) return;
            float w = canvasRect.rect.width;
            if (w < 10f) w = stage != null ? stage.ViewW : 720f;   // 首帧/批处理兜底
            float s = w / DesignWidth;
            if (!force && Mathf.Abs(s - designScale) < 1e-4f) return;
            designScale = s;
            if (dialogRoot != null) dialogRoot.localScale = new Vector3(s, s, 1f);
            if (logDesignRoot != null)
            {
                float h = canvasRect.rect.height;
                if (h < 10f) h = stage != null ? stage.ViewH : 1600f;
                logDesignRoot.localScale = new Vector3(s, s, 1f);
                logDesignRoot.sizeDelta = new Vector2(DesignWidth, h / s);
            }
            if (skipDesignRoot != null)
            {
                float h = canvasRect.rect.height;
                if (h < 10f) h = stage != null ? stage.ViewH : 1600f;
                skipDesignRoot.localScale = new Vector3(s, s, 1f);
                skipDesignRoot.sizeDelta = new Vector2(DesignWidth, h / s);
            }
        }

        // ================================================================ 工具

        GameObject NewUi(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(parent, false);
            return go;
        }

        Text NewText(string name, Transform parent, float size, Color color, TextAnchor align,
                     Vector2 pos, Vector2 sizeDelta, Vector2 pivot, Vector2? anchorPoint = null)
        {
            var go = NewUi(name, parent);
            var rt = (RectTransform)go.transform;
            var a = anchorPoint ?? new Vector2(0.5f, 0.5f);
            rt.anchorMin = rt.anchorMax = a;
            rt.pivot = pivot;
            rt.sizeDelta = sizeDelta;
            rt.anchoredPosition = pos;
            var t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = Mathf.RoundToInt(size);
            t.color = color;
            t.alignment = align;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = false;
            return t;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            foreach (var s in sprites) if (s != null) DestroyNow(s);
            foreach (var t in textures) if (t != null) DestroyNow(t);
            sprites.Clear(); textures.Clear();
        }

        // ================================================================ 验收接口

        public RectTransform DialogRootRect => dialogRoot;
        public RectTransform LogRootRect => logDesignRoot;
        public RectTransform LogViewportRect => logViewport;
        public RectTransform LogContentRect => logContent;
        public Text LogTitleText => logTitle;
        public Text LogCountLabel => logCount;
        public IReadOnlyList<LogEntry> LogEntries => logEntries;
        public int LogRowCount => logContent != null ? logContent.childCount : 0;
        public int LogVoiceButtonCount => logContent != null ? logContent.GetComponentsInChildren<Button>(true).Length : 0;
        public float LogMaskAlpha
        {
            get
            {
                var img = logRoot != null ? logRoot.GetComponent<Image>() : null;
                return img != null ? img.color.a : -1f;
            }
        }
        public bool DialogVisible => dialogRoot != null && dialogRoot.gameObject.activeSelf;
        public bool TalkHiddenByGesture => talkClosed;
        public bool TalkTweening => talkTweening;
        public float DragDelta => dragDelta;
        public bool DragEnabled => dragEnabled;
        public float TalkOriY => talkOriY;
        public float TalkPanelY => dialogRoot != null ? dialogRoot.anchoredPosition.y : talkOriY;
        public bool ButtonsActive => buttons.Count > 0 && buttons.TrueForAll(b => b.root != null && b.root.activeSelf);
        public void StepTalkTweenForTest(float dt) => StepTalkTween(dt);
        public void RefreshLayoutForTest() => ApplyScale(true);
        // ---- CanvasSkipMsg（SKIP 弹窗）验收接口：入场动画真值断言用 ----
        public RectTransform SkipPanelRect => skipPanelRect;
        public Text SkipTitleText => skipTitle;
        public Text SkipBodyText => skipBody;
        public Sprite SkipCloseSprite => skipCloseImg != null ? skipCloseImg.sprite : null;
        public Sprite SkipOkSprite => skipOkImg != null ? skipOkImg.sprite : null;
        public float SkipMaskAlpha => skipMaskImg != null ? skipMaskImg.color.a : -1f;
        public bool SkipMaskBlocksRay => skipMaskImg != null && skipMaskImg.raycastTarget;
        public float SkipPanelScaleY => skipPanelRect != null ? skipPanelRect.localScale.y : -1f;
        public float SkipAnimTime => skipAnimT;
        public bool SkipAnimPlaying => skipAnimPlaying;
        public void StepSkipAnimForTest(float dt) => StepSkipAnim(dt);
        public void AutoClickForTest() { ToggleAuto(); }
        public void SkipClickForTest() { SkipScript(); }
        public void ConfirmSkipForTest() { if (OnSkipConfirmed != null) OnSkipConfirmed(); }
        public void CancelSkipConfirmForTest() { if (OnSkipCancelled != null) OnSkipCancelled(); }
        public void LogClickForTest() { OpenLog(); }
        public Rect CanvasScreenRect()
        {
            Canvas.ForceUpdateCanvases();
            var c = new Vector3[4];
            canvasRect.GetWorldCorners(c);
            return Rect.MinMaxRect(c[0].x, c[0].y, c[2].x, c[2].y);
        }
    }
}
