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
// 【2026-11-15 任务3 抽离】几何/颜色/曲线/动画/按钮全部迁到独立可复用组件 CgConfirmPopup.cs，
// 本类只持有实例（skipPopup）+ 保留全部 SkipXxx 转发接口（57 项冒烟硬基线一字不差）。
// 真值/dump 出处随之迁到新类文件头（work/tools/dump_ui_skipmsg.py →
// work/out/UI_SkipMsg_typetree.json；反汇编 disasm_talk_hide/dis_UI_Avg__{SkipAvgClick,DoSkipClick}.asm）。
// 抽离动因：Runner.Dialog 懒建（首页阶段为 null），首页「是否退出播放器」弹窗必须复用同一类。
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
        /* 已播放剧本的行距真值：UI_Avg.CreateLogObj @0x2170D2C 把 InfiniteScrollCtrl.Init 的
         * 「项高」打成 0x1C2 = 450（LOG_OBJ_Y_SIZE），每个日志块 = 一页固定 450 高的槽位
         * （prefab TextObj 高 315，余量作块间距）。旧实现按 preferredHeight+64 紧贴堆叠 → 句距过窄。
         * 名字/正文的字号与颜色沿用对白框（TextName 54 / TextTalk 48）；正文槽位 1050×330。 */
        const float LogRowPitch = 450f, LogNameH = 60f, LogVoiceW = 96f;
        const float LogBodyW = 1050f, LogBodyH = 330f;

        /* ---- CanvasSkipMsg（SKIP 确认弹窗）几何/颜色/曲线/文案真值已全部迁到 CgConfirmPopup.cs
         * ---- （任务3 抽离，2026-11-15；dump 与反汇编出处见新类文件头）。本类不再持有这些常量，
         * BuildSkipConfirm 只负责把 LoadSkin 加载的原版素材 + Skip 文案传给 CgConfirmPopup.Create()。*/

        /* UI_Avg 常量与 rodata 真值（反汇编）：
         * AVG_TALK_CLOSE_VALUE  = -200  : OnGestureDragging @0x2172CA4 的 f32 -200，
         *   累加的是 EventListener.onDragging 的屏幕像素增量（EventListener.OnDrag @0x25B7338），
         *   低于 -200 才触发关闭；TALK_OBJ_HIDE_OFFSET = 100 是 @0x216E020 的 f32 -100。
         * 时长 0.2s：TweenClose/OpenTalk 都读 rodata 0xBE1A38；
         * DOTweentUtil.UILocalMoveY 的 easeType 默认 1 = Ease.Linear（methods.tsv 签名）。 */
        public const float TalkCloseDragValue = -200f;
        public const float TalkHideOffset = 100f;
        public const float TalkTweenSecs = 0.2f;

        public static readonly Color NameColor = new Color(0.8980392f, 0.6627451f, 0.8274510f, 1f); // #E5A9D3
        static readonly Color BodyColor = Color.white;
        /// <summary>正文默认色（mTalkTextOriColor 的播放器等价物）。</summary>
        public static Color DefaultBodyColor => BodyColor;
        static readonly Color OutlineColor = new Color(0f, 0f, 0f, 0.5f);

        /* 名字颜色真值 UI_Avg.GetNameColor(charID, setClr) @0x216CFB8（docs §9.1）。
         * 播放器旧实现所有名字统一用 prefab 的 #E5A9D3，但真值按角色号分档
         * （反汇编分支：cbz setClr → 自定义；cmp charID,#1 / #0x2733 / #0x2732 / 两段区间）：
         *   setClr != 0   → 剧本 actorNameClrAy[actor] 的 BGR 自定义色（先于角色号判断）
         *   charID == 1    → CLR_CAESAR_NAME  凯萨      (0.51, 0.81, 0.94)
         *   charID==10035  → CLR_TWINS_10035_NAME 双胞胎 (0.298,0.616,1.0)
         *   charID==10034  → CLR_TWINS_10034_NAME 双胞胎 (1.0, 0.353,0.678)
         *   50001..51000 / 10001..11000 → CLR_GIRLS_NAME = prefab 默认 #E5A9D3
         *   其余角色号        → 纯白 (1,1,1,1)（GetNameColor 末尾 fmov 1.0 分支）
         * BGR 解码 GetColorFromBGR @0x2792678：r=低字节、g=次、b=高、a=1（D18 字节序）。 */
        public static readonly Color NameColorCaesar = new Color(0.5100f, 0.8100f, 0.9400f, 1f);
        public static readonly Color NameColorTwin10035 = new Color(0.2980f, 0.6160f, 1.0000f, 1f);
        public static readonly Color NameColorTwin10034 = new Color(1.0000f, 0.3530f, 0.6780f, 1f);
        public static Color NameColorFor(int charID, int setClrBgr = 0)
        {
            if (setClrBgr != 0)
            {
                // GetColorFromBGR：r=低 8 位、g=次 8 位、b=再 8 位、a 固定 1（忽略第 4 字节）
                int v = setClrBgr;
                return new Color((v & 0xff) / 255f, ((v >> 8) & 0xff) / 255f, ((v >> 16) & 0xff) / 255f, 1f);
            }
            int cid = charID & 0xffff;
            if (cid == 1) return NameColorCaesar;                       // 凯萨
            if (cid == 0x2733) return NameColorTwin10035;               // 双胞胎 10035
            if (cid == 0x2732) return NameColorTwin10034;               // 双胞胎 10034
            if (((cid + 0x3caf) & 0xffff) <= 0x3e7) return NameColor;   // 50001..51000 女孩
            if (((cid - 0x2711) & 0xffff) <= 0x3e7) return NameColor;   // 10001..11000 女孩
            return Color.white;                                          // 其余（含 50000 段之外的 NPC）
        }
        /* 自动键的开关态 = 同一个三角图标的颜色，不是换图：
         * UI_Avg.AutoSwitchClick @0x2171378 —— 开→ (1,1,1,1)，关→ GColor.CLR_HALF_WHITE
         * （静态色表 0x220，rodata 0xBE3660 实测 = (1,1,1,0.5)）。
         * 半透明白落在黑色渐变底上就是"三角发灰"，与游戏目视一致。 */
        static readonly Color AutoOnColor = Color.white;
        public static readonly Color AutoOffColor = new Color(1f, 1f, 1f, 0.5f);

        /* SKIP 文案（prefab m_Text 原文 TitleText '確認@11001@' / 正文 '@30181@' /
         * BtnClose '取消@11311\r@' / BtnOk '確定@11310@'）：标题恒空（开发期残留表键，游戏不显示），
         * 其余 literal 按语义翻简中、正文表键不可得按语义补。四个常量已迁到 CgConfirmPopup
         * （DefaultSkipBody / DefaultSkipCancel / DefaultSkipOk / SkipTitleStr），BuildSkipConfirm 直接引用。*/

        public bool Headless { get; private set; }
        public bool LogVisible { get; private set; }
        // 转发到抽离后的弹窗：CgRunner 的去重门 / Hide() 联动 / 冒烟都读这一个值，
        // 必须与 skipPopup.Visible 恒等（ShowSkipConfirm/HideSkipConfirm 不再自己置标志）。
        public bool SkipConfirmVisible => skipPopup != null && skipPopup.Visible;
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
            public Color nameColor;   // 该句说话人名字色（GetNameColor 真值；无名字句忽略）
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
        RectTransform skipConfirmRoot;   // = skipPopup.RootRect；保留引用供 ShowSkipConfirm 的空值守卫
        Image dialogBack, autoIcon, skipIcon, logIcon;
        Text logTitle, logCount, logEmpty;
        ScrollRect logScroll;
        Scrollbar logBar;
        Sprite spBack, spAuto, spLog, spSkip, spVoice, spCancel, spWhite, spHandle, spApply, spPanel;
        Button closeButton;
        /* SKIP 确认弹窗已抽离成独立可复用组件 CgConfirmPopup（任务3，2026-11-15）：
         * 面板几何/动画/素材/文案/回调全部由它承载，CgDialogUi 只持有实例并保留全部 SkipXxx
         * 转发接口（57 项冒烟硬基线）。入场动画由弹窗自身 Update 用 unscaledDeltaTime 推进，
         * CgDialogUi.Update 不再自己 StepSkipAnim。spWhite/spPanel/spCancel/spApply 仍由
         * LoadSkin 按 LoadSpriteRaw 口径加载（素材真值路径不变），在 BuildSkipConfirm 传给弹窗。*/
        CgConfirmPopup skipPopup;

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
            /* 名字是富文本：CharacterStr 里有 22 条名带 <color=...> / jp 13008 带 <size=48>
             * （如 59346 "<color=#E1A8D5>娜娜貓</color>"）。真值 prefab UI_Avg/CanvasTextBack/TextName
             * 与 CanvasLog/.../TextName 的 m_FontData.m_RichText=1（uis.bundle typetree）；
             * 旧实现 NewText() 统一 supportRichText=false，把标签原样画成字。 */
            SpeakerText.supportRichText = true;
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
            // 名字走富文本（prefab TextName 的 m_RichText=1；NewText 默认关，这里单独放行）。
            SpeakerText.supportRichText = true;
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

        /* ---- SKIP 确认弹窗（2026-11-15 任务3 抽离）-------------------------------------
         * 节点名与几何/颜色/文案/动画真值全部由独立可复用组件 CgConfirmPopup 承载
         * （见 CgConfirmPopup.cs 文件头 dump 出处）。这里只按 SKIP 语义把 LoadSkin 加载的
         * 原版素材（spWhite/spPanel/spCancel/spApply）+ 文案 + 回调传进去：
         *   确认 → OnSkipConfirmed（CgRunner.ConfirmSkip → Bootstrap.SkipScript）
         *   取消 → OnSkipCancelled（CgRunner.CancelSkipConfirm，恢复现场）
         * 冻结/恢复仍由 CgRunner 负责（RequestSkipConfirm 去重 = 原版 SkipAvgClick 的 mIsLock 门）。
         * BlurMaskMgr（模糊管理器）无数据可复刻，忽略。
         * 保留 skipConfirmRoot 引用（= 弹窗根），供 Hide()/ShowSkipConfirm 的空值守卫与联动。*/
        void BuildSkipConfirm()
        {
            skipPopup = CgConfirmPopup.Create(canvasRect, font,
                spWhite, spPanel, spCancel, spApply,
                CgConfirmPopup.DefaultSkipBody, CgConfirmPopup.DefaultSkipCancel, CgConfirmPopup.DefaultSkipOk,
                () => OnSkipConfirmed?.Invoke(), () => OnSkipCancelled?.Invoke(),
                CgConfirmPopup.SkipSortingOrder);
            skipConfirmRoot = skipPopup.RootRect;
        }

        public void ShowSkipConfirm()
        {
            if (Headless || skipPopup == null || skipConfirmRoot == null) return;
            if (SkipConfirmVisible) return;    // 对齐 SkipAvgClick 的 mIsLock 门：重复调用不重置入场动画
            skipPopup.Show();                  // 内部置 Visible / 清零入场时钟 / 激活根（t=0 暗幕 alpha=0、面板 scale.y=0）
            SetButtonsActive(false);           // 确认期间不再响应对白框三键
            Debug.Log("[TKFM] [dialog] skip confirm open");
        }

        public void HideSkipConfirm()
        {
            if (skipPopup != null) skipPopup.Hide();   // 瞬时隐藏，无出场动画（原版 SetGobjActive(false)）
            // 没被手势隐藏时恢复三键（确认/取消都会回到原对白状态）
            if (!talkClosed) SetButtonsActive(true);
            Debug.Log("[TKFM] [dialog] skip confirm close");
        }

        public void AddLog(string speaker, string text, string voice)
        {
            AddLog(speaker, text, voice, NameColor);
        }

        /// <summary>带名字色的版本：说话人名按 GetNameColor 真值着色（凯萨/双胞胎/女孩/自定义），
        /// 真值 OnSetLogObj @0x2173010 同样逐条调 GetNameColor。</summary>
        public void AddLog(string speaker, string text, string voice, Color nameColor)
        {
            logEntries.Add(new LogEntry { speaker = speaker ?? "", text = text ?? "", voice = voice, nameColor = nameColor });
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
            float bodyW = Mathf.Min(LogBodyW, width - 12f);
            float y = 0f;
            foreach (var e in logEntries)
            {
                bool hasName = !string.IsNullOrEmpty(e.speaker);
                bool hasVoice = !string.IsNullOrEmpty(e.voice);

                // 每个日志块占一页固定 450 高的槽位（LOG_OBJ_Y_SIZE），块内自顶排列：
                //   名字（54 号，有名字时）在下，正文（48 号，1050×330 槽）紧随其后，语音键在名字行右侧。
                var row = NewUi("Entry", logContent);
                var rt = (RectTransform)row.transform;
                rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(1, 1);
                rt.pivot = new Vector2(0.5f, 1);
                rt.sizeDelta = new Vector2(0, LogRowPitch);
                rt.anchoredPosition = new Vector2(0, -y);

                if (hasName)
                {
                    var name = NewText("Name", rt, NameSize, e.nameColor, TextAnchor.UpperLeft,
                                       new Vector2(0, 0), new Vector2(bodyW, LogNameH), new Vector2(0, 1),
                                       new Vector2(0, 1));
                    name.text = e.speaker;
                    // 已播放剧本名字同源（prefab CanvasLog/Viewport/Content/TextObj/TextName m_RichText=1）
                    name.supportRichText = true;
                    name.horizontalOverflow = HorizontalWrapMode.Overflow;
                    AddOutline(name.gameObject);
                }

                var body = NewLogText("Talk", bodyW, TalkSize, BodyColor, TextAnchor.UpperLeft);
                body.transform.SetParent(rt, false);
                body.text = e.text;
                var brt = (RectTransform)body.transform;
                brt.anchorMin = brt.anchorMax = new Vector2(0, 1);
                brt.pivot = new Vector2(0, 1);
                brt.sizeDelta = new Vector2(bodyW, LogBodyH);
                brt.anchoredPosition = new Vector2(0, -(hasName ? LogNameH : 0f));
                AddOutline(body.gameObject);

                if (hasVoice && spVoice != null)
                {
                    var vgo = NewUi("BtnVoice", rt);
                    var vrt = (RectTransform)vgo.transform;
                    vrt.anchorMin = vrt.anchorMax = new Vector2(1, 1);
                    vrt.pivot = new Vector2(1, 1);
                    vrt.sizeDelta = new Vector2(76, 62);
                    vrt.anchoredPosition = new Vector2(-8, 0);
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
                y += LogRowPitch;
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

        /* ---- CG 模式隐藏对白 UI（真值 UI_Avg.HideTalk @0x216DEBC / ShowCGPic 尾 @0x216E834–0x216E83C）
         * op16 装载/显示 CG 后，ShowCGPic 在 mIsCgMode 门内先 HideAllActor() 再 HideTalk()：
         *   mBtnMenuObj.SetActive(false)（三键组）+ mTalkObj.SetActive(false)（正文+名字整块）
         *   + 名字 label Alpha=0。整条对白框因此消失，只留 CG 画面，直到下一句 op1 DoTalk_2
         *   无条件 mTalkObj.SetActive(true) 重新显示（名字颜色逐句重设）。旧实现从不藏框，
         *   于是 CG 过场时对白框一直挂在屏底，与游戏不一致。这里用 dialogRoot（=CanvasTextBack，
         *   三键 / 正文 / 名字的唯一父节点）整体 SetActive 等价复刻，并把说话人清空、颜色复位。*/
        public void HideTalk()
        {
            if (Headless || dialogRoot == null) return;
            ClearTalk();                                   // mTalkNameLabel Alpha=0（名字+正文清空）
            if (SkipConfirmVisible) HideSkipConfirm();
            dialogRoot.gameObject.SetActive(false);        // mBtnMenuObj + mTalkObj 同时隐藏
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

        /// <summary>名字颜色（GetNameColor 真值）：一句对白按角色号/自定义色设置，下一句会再覆盖。
        /// color == null 表示恢复 prefab 默认 #E5A9D3（ClearTalk / 无名字句）。</summary>
        public void SetSpeakerColor(Color? color)
        {
            if (SpeakerText != null) SpeakerText.color = color ?? NameColor;
        }

        public void SetBody(string s)
        {
            if (BodyText != null) BodyText.text = s ?? "";
        }

        /// <summary>正文颜色。op1 args[6] = GetColorFromBGR（DoAvgEvt 0x2162DA4-0x2162DD0 写
        /// UI_Avg.mTalkTextColor(0xB0)，UI_Avg.SetText @0x2164DC0 读它 → Com_TypeWriter.SetColor）。
        /// 无 args[6] 的句子回到 prefab 默认白（mTalkTextOriColor 拷贝路径 @0x2162D98）。</summary>
        public void SetBodyColor(Color c)
        {
            if (BodyText != null) BodyText.color = c;
        }

        /// <summary>op1 args[1] 的气泡态（UI_Avg.SetTalkBallon @0x216D128）：
        /// 仅 `args[1] ∈ {1,2}` 且 mLogDataList.Count > 1（0x216D198-0x216D1C0 的合并条件）时
        /// 创建 mBallonVibrateEff(0x408) 挂到对白根 mTalkObj(0x168) 播一次。
        /// 播放器不做 VibrateEff 视觉，只记录状态供探针/后续接特效。</summary>
        public bool BalloonActive { get; private set; }

        public void SetBalloonState(bool on) => BalloonActive = on;

        public void ClearTalk()
        {
            SetSpeaker("");
            SetBody("");
            SetSpeakerColor(null);   // 名字颜色复位默认 #E5A9D3（ClearTalk 清名字；下一句再按角色号覆盖）
        }

        void Update()
        {
            if (Headless) return;
            ApplyScale(false);
            StepTalkTween(Time.deltaTime);
            // SKIP 弹窗的入场动画由 CgConfirmPopup 自身 Update 用 unscaledDeltaTime 推进（Runner.Frozen
            // 置 timeScale=0 时 scaled 时间不走表），本类不再 StepSkipAnim。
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
            // 抽离后的弹窗自带 ApplyScale(bool)（SkippDesign 段），本类不再持有 skipDesignRoot。
            // force 时透传给弹窗，保证首帧/画布被钉尺寸（冒烟 RefreshLayoutForTest）时层级同步缩放。
            if (skipPopup != null) skipPopup.ApplyScale(force);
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
        // ---- CanvasSkipMsg（SKIP 弹窗）验收接口：57 项冒烟硬基线，抽离后全部一字不差转发到 skipPopup ----
        // 节点层级 CanvasSkipMsg/Mask/Background/TitleText/Text/BtnClose/BtnOk 由 CgConfirmPopup 原样
        // 复刻，SkipPanelRect.Find("BtnClose") 等冒烟路径仍然成立。
        public CgConfirmPopup SkipPopup => skipPopup;   // 抽离验收用：确认 CgDialogUi 持有可复用弹窗实例
        public RectTransform SkipPanelRect => skipPopup != null ? skipPopup.PanelRect : null;
        public Text SkipTitleText => skipPopup != null ? skipPopup.TitleLabel : null;
        public Text SkipBodyText => skipPopup != null ? skipPopup.BodyLabel : null;
        public Sprite SkipCloseSprite => skipPopup != null ? skipPopup.CloseSprite : null;
        public Sprite SkipOkSprite => skipPopup != null ? skipPopup.OkSprite : null;
        public float SkipMaskAlpha => skipPopup != null ? skipPopup.MaskAlpha : -1f;
        public bool SkipMaskBlocksRay => skipPopup != null && skipPopup.MaskBlocksRay;
        public float SkipPanelScaleY => skipPopup != null ? skipPopup.PanelScaleY : -1f;
        public float SkipAnimTime => skipPopup != null ? skipPopup.AnimTime : -1f;
        public bool SkipAnimPlaying => skipPopup != null && skipPopup.AnimPlaying;
        public void StepSkipAnimForTest(float dt) { if (skipPopup != null) skipPopup.StepAnimForTest(dt); }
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
