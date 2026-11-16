// 可复用确认弹窗（CgConfirmPopup）—— 复用自 UI_Avg/CanvasSkipMsg，抽离自 CgDialogUi，
// 供「CG 播放 SKIP 确认」与「首页返回键 → 是否退出播放器」共用同一个类（任务3，2026-11-15）。
//
// 懒建坑（为什么必须抽成独立组件）：Runner.Dialog 由 EnsureDialog() 在首次对白使用时才创建，
// 首页阶段 Runner.Dialog == null，不可能「直接调 Runner.Dialog.ShowSkipConfirm()」；
// 所以把 CanvasSkipMsg 抽成可复用类，CgDialogUi 持有它（SKIP 语义），首页由
// CgPlayerBootstrap 独立建一个「是否退出播放器」实例 —— 两者共用本类 = 复用 skip 弹窗类。
//
// 原 dump 出处（与抽离前 CgDialogUi 文件头一字不差）：
//   work/tools/dump_ui_skipmsg.py → work/out/UI_SkipMsg_typetree.json
//   （uis.bundle / UI_Avg.prefab / CanvasSkipMsg 子树全量 typetree，节点树见
//    work/out/ui_avg_dump.txt 21~32 行）。调用链反汇编 work/out/disasm_talk_hide/：
//     SkipAvgClick @0x2171484：mIsLock(@0xC9)=true + SetGobjActive(mSkipMsgObj@0x148, true)
//       —— 只激活子画布，入场动画由其自带 PlayableDirector 播放；
//     DoSkipClick @0x217165C：SetGobjActive(mSkipMsgObj,false) → 尾调 FadeDoStop @0x216CE94；
//     CloseSkipMsgClick @0x2171638：只隐藏弹窗。关闭 = SetGobjActive(false) 瞬时，无出场动画。
//
// 节点名与 prefab 一致（CanvasSkipMsg/Mask/Background/TitleText/Text/BtnClose/BtnOk），
// 几何/颜色/文字/动画全部按 dump 真值（见下方常量与曲线注释），按 1242 设计宽随 designScale 缩放。
// Mask raycastTarget=true 常开：弹窗期间挡住透传点击（原版 Mask UISprite m_RaycastTarget=1）。
//
// 与 SKIP 路径的关系（不要动）：冻结/恢复是 CgRunner 的职责（BeginConfirmModal/EndConfirmModal）；
// 本类按钮点击只触发 onConfirm/onCancel，SKIP 的 OnSkipConfirmed/OnSkipCancelled 由 CgDialogUi 注入，
// 首页退出弹窗由 CgPlayerBootstrap 注入（确认 → QuitApp、取消 → Hide）。弹窗隐藏一律由回调链负责，
// 因此 Confirm()/Cancel() 绝不自行 Hide —— 否则 CgRunner.CancelSkipConfirm 的 SkipConfirmVisible 门
// 会被提前关掉、Frozen 解不开。BlurMaskMgr（模糊管理器）无数据可复刻，忽略。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgConfirmPopup : MonoBehaviour
    {
        // ---- 文案（SKIP 默认语义；首页退出弹窗传自己的 body）----
        public const string DefaultSkipBody = "要跳过本段剧情吗？";
        public const string DefaultSkipCancel = "取消";
        public const string DefaultSkipOk = "确定";
        public const string ExitBody = "是否退出播放器";
        public const int SkipSortingOrder = 20;   // 原版 CanvasSkipMsg 嵌套 Canvas m_SortingOrder（overrideSorting）
        public const float DesignWidth = 1242f;

        /* ---- CanvasSkipMsg 几何真值（设计单位，1242 基准宽）----
         * 出处：work/tools/dump_ui_skipmsg.py → work/out/UI_SkipMsg_typetree.json。*/
        const float SkipMaskW = 1844f, SkipMaskH = 2956f;   // Mask sizeDelta（中心锚点，全屏暗幕）
        const float SkipPanelH = 800f;                      // Background sizeDelta.y（横向拉伸到满宽）
        const float SkipTitleW = 600f, SkipTitleH = 110f, SkipTitleY = -86f, SkipTitleSize = 60f;
        const float SkipBodyW = 1242f, SkipBodyH = 200f, SkipBodyY = 30f, SkipBodySize = 48f;
        const float SkipBtnW = 416f, SkipBtnH = 108f, SkipBtnX = 275f, SkipBtnY = 126f;
        const float SkipBtnTextSize = 48f;
        const float SkipBtnTextDY = -14f, SkipBtnTextY = 7f; // 按钮文字 stretch：sizeDelta.y=-14、pos.y=7

        /* CanvasSkipMsg 的 UISprite/Text 序列化色（dump 原值，线性 0..1）：
         * Mask UISprite m_Color=(0,0,0,0.5019608)（UIbak_001 白图 × 黑，Sliced）；
         * TitleText #4D4785 / 正文 #4F4C72（与 skin.json colors.title/label 同源）；
         * 按钮文字 #303030（skin.json colors.btnText）。 */
        static readonly Color SkipMaskColor = new Color(0f, 0f, 0f, 0.5019608f);
        static readonly Color SkipTitleColor = new Color(0.3019608f, 0.2784314f, 0.5215687f, 1f);   // #4D4785
        static readonly Color SkipBodyColor = new Color(0.3098039f, 0.2980392f, 0.4470588f, 1f);    // #4F4C72
        static readonly Color SkipBtnTextColor = new Color(0.1882353f, 0.1882353f, 0.1882353f, 1f); // #303030
        // 标题：prefab '確認@11001@' 是开发期残留 + 表键，实际运行时不显示（编辑器实测照翻会多一行大字）
        // → 节点保留、文本恒空（抽离前 CgDialogUi 同款）。
        const string SkipTitleStr = "";

        /* ---- 入场动画（PlayableDirector UI_Avg/CanvasSkipMsg/Timeline/In → UI_AVG_In）----
         * 流式关键帧按 AssetStudio StreamedCurveKey 三次多项式口径重建（详见抽离前 CgDialogUi
         * 文件头 104-121 行注释；work/out/UI_Avg_transitions.json 那条是顶层 UI_Avg 开场，不是本弹窗）：
         *   Recorded (4)：Mask alpha 0 → 0.5019608（0.25s smoothstep 淡入，终值 = 序列化 m_Color.a）；
         *   Recorded (3)：Background scale.y 0 → 1.2(0.2s) → 1.0(0.4s)；scale.x/z 常值 1。
         * 用 unscaledDeltaTime —— Runner.Frozen 会把 timeScale 置 0，而原版 PlayableDirector 入场照播。 */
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
        const float SkipPanelPopSecs = 0.4f;   // Recorded (3) stop = 入场动画总时长
        static readonly AnimationCurve SkipMaskAlphaCurve = new AnimationCurve(SkipMaskAlphaKeys);
        static readonly AnimationCurve SkipPanelScaleCurve = new AnimationCurve(SkipPanelScaleKeys);

        // ---- 状态 ----
        public bool Visible { get; private set; }
        Action onConfirm, onCancel;
        Font font;
        RectTransform rootRect, designRoot, panelRect;
        Canvas canvas;
        Image maskImg, closeImg, okImg;
        Text titleText, bodyText;
        float designScale = 1f;
        float animT;            // 入场动画时钟（unscaled 秒，Show 时清零）
        bool animPlaying;
        // CreateFromUiRoot 自行加载的素材由本类持有并销毁；Create(...) 传入的 sprite 归调用方
        // （CgDialogUi）所有，本类绝不销毁，避免与其 OnDestroy 双重释放。
        readonly List<Texture2D> ownedTextures = new List<Texture2D>();
        readonly List<Sprite> ownedSprites = new List<Sprite>();

        // ================================================================ 创建
        /// <summary>
        /// 建一个 CanvasSkipMsg 弹窗并挂到 parent 下。parent 应处于某个 Canvas 之下：
        /// SKIP 传 CgDialogUi 的画布根、首页退出弹窗传 Bootstrap 自建的 Overlay 画布根。
        /// parent 有 Canvas 祖先 → 本弹窗是嵌套 Canvas（overrideSorting=sortingOrder）；
        /// 没有则本弹窗自成根 Overlay Canvas（sortingOrder 仍作绝对层级生效）。两条路径共用一套几何。
        /// </summary>
        public static CgConfirmPopup Create(Transform parent, Font font,
            Sprite spWhite, Sprite spPanel, Sprite spCancel, Sprite spApply,
            string body, string cancelText, string okText,
            Action onConfirm, Action onCancel, int sortingOrder = SkipSortingOrder)
        {
            var go = new GameObject("CanvasSkipMsg", typeof(RectTransform));
            go.layer = CgStage.LayerUi;
            go.transform.SetParent(parent, false);
            var p = go.AddComponent<CgConfirmPopup>();
            p.Build(font, spWhite, spPanel, spCancel, spApply, body, cancelText, okText,
                    onConfirm, onCancel, sortingOrder);
            return p;
        }

        /// <summary>
        /// 从 dataRoot/ui（或 webPublic/ui）按 CgDialogUi.LoadSpriteRaw 同款口径加载 4 张原版贴图后建弹窗。
        /// uiRoot 为空/不存在时精灵为 null（Image 用纯色兜底，edit-mode 冒烟不看图）—— 文案/几何/回调照常。
        /// 素材真值路径不变：ui_bak_white.png / ui_bak_panel.png / ui_btn_cancel.png / ui_btn_apply.png。
        /// </summary>
        public static CgConfirmPopup CreateFromUiRoot(Transform parent, Font font, string uiRoot,
            string body, string cancelText, string okText,
            Action onConfirm, Action onCancel, int sortingOrder = SkipSortingOrder)
        {
            var tex = new List<Texture2D>();
            var sp = new List<Sprite>();
            Sprite white = null, panel = null, cancel = null, apply = null;
            if (!string.IsNullOrEmpty(uiRoot) && Directory.Exists(uiRoot))
            {
                white = LoadSprite(uiRoot, "ui_bak_white.png", new Vector4(10, 10, 10, 10), tex, sp);
                panel = LoadSprite(uiRoot, "ui_bak_panel.png", new Vector4(123, 123, 123, 123), tex, sp);
                cancel = LoadSprite(uiRoot, "ui_btn_cancel.png", Vector4.zero, tex, sp);
                apply = LoadSprite(uiRoot, "ui_btn_apply.png", Vector4.zero, tex, sp);
            }
            var popup = Create(parent, font, white, panel, cancel, apply, body, cancelText, okText,
                               onConfirm, onCancel, sortingOrder);
            popup.ownedTextures.AddRange(tex);
            popup.ownedSprites.AddRange(sp);
            return popup;
        }

        // 与 CgDialogUi.LoadSpriteRaw 同款：PPU=100、sprite.name = 文件名（冒烟按名字断言）。
        static Sprite LoadSprite(string uiRoot, string file, Vector4 border,
                                 List<Texture2D> tex, List<Sprite> sp)
        {
            if (string.IsNullOrEmpty(uiRoot) || string.IsNullOrEmpty(file)) return null;
            var p = Path.Combine(uiRoot, file);
            if (!File.Exists(p)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!t.LoadImage(File.ReadAllBytes(p))) { DestroyNow(t); return null; }
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.name = file;
            if (tex != null) tex.Add(t);
            var s = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f),
                                  100f, 0, SpriteMeshType.FullRect, border);
            s.name = file;
            if (sp != null) sp.Add(s);
            return s;
        }

        void Build(Font font, Sprite spWhite, Sprite spPanel, Sprite spCancel, Sprite spApply,
                   string body, string cancelText, string okText,
                   Action onConfirm, Action onCancel, int sortingOrder)
        {
            this.font = font;
            this.onConfirm = onConfirm;
            this.onCancel = onCancel;

            rootRect = (RectTransform)transform;
            Stretch(rootRect);
            // 原版 CanvasSkipMsg 自带 Canvas（overrideSorting=true、m_SortingOrder=20）+ GraphicRaycaster ——
            // 嵌套画布保证盖在对白框/首页之上。根 Overlay 画布（无 Canvas 祖先）时 overrideSorting 被忽略、
            // sortingOrder 仍作绝对层级生效；统一设一遍，两条路径都成立。
            canvas = gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = sortingOrder;
            if (canvas.isRootCanvas) canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            gameObject.AddComponent<GraphicRaycaster>();

            designRoot = (RectTransform)NewUi("SkipDesign", rootRect).transform;
            designRoot.anchorMin = designRoot.anchorMax = new Vector2(0.5f, 0.5f);
            designRoot.pivot = new Vector2(0.5f, 0.5f);
            designRoot.sizeDelta = new Vector2(DesignWidth, 1600f);
            designRoot.anchoredPosition = Vector2.zero;

            // Mask：全屏暗幕（UIbak_001 白图 × 黑 0.5019608、Sliced、1844×2956 中心锚点）。
            // alpha 由入场动画 0 → 0.5019608 淡入（0.25s）并停在终值（= 序列化静息值）。
            var mask = NewUi("Mask", designRoot);
            var mrt = (RectTransform)mask.transform;
            mrt.anchorMin = mrt.anchorMax = new Vector2(0.5f, 0.5f);
            mrt.pivot = new Vector2(0.5f, 0.5f);
            mrt.sizeDelta = new Vector2(SkipMaskW, SkipMaskH);
            mrt.anchoredPosition = Vector2.zero;
            maskImg = mask.AddComponent<Image>();
            maskImg.sprite = spWhite;
            maskImg.type = Image.Type.Sliced;      // UISprite m_Type=1、m_FillCenter=1
            maskImg.color = SkipMaskColor;
            maskImg.raycastTarget = true;

            // Background：白/淡蓝面板（UIbak_045 = ui_bak_panel.png，与设置弹窗同素材），
            // 横向拉伸到满宽、竖向 800 居中；scale.y 由入场动画 0 → 1.2 → 1 弹性展开（0.4s）。
            var bg = NewUi("Background", designRoot);
            panelRect = (RectTransform)bg.transform;
            panelRect.anchorMin = new Vector2(0f, 0.5f);
            panelRect.anchorMax = new Vector2(1f, 0.5f);
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.sizeDelta = new Vector2(0f, SkipPanelH);
            panelRect.anchoredPosition = Vector2.zero;
            var bi = bg.AddComponent<Image>();
            bi.sprite = spPanel;
            bi.type = Image.Type.Sliced;           // UISprite m_Type=1
            bi.color = Color.white;                // UISprite m_Color (1,1,1,1)
            bi.raycastTarget = true;

            // TitleText：顶部中心锚点(0.5,1) 600×110 @(0,-86)，60 号 #4D4785，MiddleCenter（dump 原值）。
            // 文本恒空（开发期残留表键，实际游戏不显示）；锚点仍按 dump 对齐。
            titleText = NewText("TitleText", panelRect, SkipTitleSize, SkipTitleColor,
                                TextAnchor.MiddleCenter, new Vector2(0f, SkipTitleY),
                                new Vector2(SkipTitleW, SkipTitleH), new Vector2(0.5f, 1f),
                                new Vector2(0.5f, 1f));
            titleText.text = SkipTitleStr;
            // 正文 Text：中心 1242×200 @(0,30)，48 号 #4F4C72，m_LineSpacing=1.35。
            bodyText = NewText("Text", panelRect, SkipBodySize, SkipBodyColor,
                               TextAnchor.MiddleCenter, new Vector2(0f, SkipBodyY),
                               new Vector2(SkipBodyW, SkipBodyH), new Vector2(0.5f, 0.5f));
            bodyText.text = body;
            bodyText.lineSpacing = 1.35f;
            // 字体注：prefab 里 TitleText/按钮 Text 的 font 不在 uis.bundle，工程只带 Noto →
            // 四条文字统一用正文字体（与抽离前 CgDialogUi 一致）。

            MakeButton("BtnClose", spCancel, cancelText, new Vector2(-SkipBtnX, SkipBtnY), false);
            MakeButton("BtnOk", spApply ?? spCancel, okText, new Vector2(SkipBtnX, SkipBtnY), true);

            rootRect.gameObject.SetActive(false);
            Visible = false;
            ApplyScale(true);   // 先按当前画布尺寸定一次设计缩放（Play 模式由 Update 持续校准）
        }

        // 按钮：416×108 @底部中心锚点(0.5,0)；UIbtn_005/006（ui_btn_cancel/apply.png，与设置弹窗
        // 底键同素材）整图拉伸（UISprite m_Type=0 Simple）；Button transition=ColorTint（uGUI 默认值）；
        // 文字 stretch inset (0,-14) @(0,7)、48 号 #303030。confirm=false → 取消键（Cancel），true → 确定键。
        void MakeButton(string name, Sprite sprite, string label, Vector2 pos, bool confirm)
        {
            var go = NewUi(name, panelRect);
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
            btn.onClick.AddListener(() => { if (confirm) Confirm(); else Cancel(); });
            if (confirm) okImg = img; else closeImg = img;
            var t = NewText("Text", rt, SkipBtnTextSize, SkipBtnTextColor, TextAnchor.MiddleCenter,
                            new Vector2(0f, SkipBtnTextY), new Vector2(0f, SkipBtnTextDY),
                            new Vector2(0.5f, 0.5f));
            var trt = (RectTransform)t.transform;      // 拉伸铺满按钮（NewText 只支持点锚点）
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            t.text = label;
        }

        // ================================================================ 显隐 / 回调
        public void Show()
        {
            if (Visible || rootRect == null) return;    // 对齐 SkipAvgClick 的 mIsLock 门：重复调用不重置入场动画
            Visible = true;
            animT = 0f;
            animPlaying = true;
            ApplyAnim();                   // t=0 状态：暗幕 alpha=0、面板 scale.y=0（横带未展开）
            rootRect.gameObject.SetActive(true);
            Canvas.ForceUpdateCanvases();
        }

        public void Hide()
        {
            Visible = false;
            animPlaying = false;
            // 原版 DoSkipClick/CloseSkipMsgClick 都是 SetGobjActive(false)：瞬时隐藏，无出场动画。
            if (rootRect != null) rootRect.gameObject.SetActive(false);
        }

        /// <summary>确定按钮 / 外部确认：只触发回调。隐藏由回调链负责（见文件头），这里绝不自行 Hide。</summary>
        public void Confirm() { onConfirm?.Invoke(); }
        /// <summary>取消按钮 / Esc：只触发回调。隐藏由回调链负责（见文件头），这里绝不自行 Hide。</summary>
        public void Cancel() { onCancel?.Invoke(); }

        // ================================================================ 入场动画
        public void StepAnimForTest(float dt) => StepAnim(dt);

        void StepAnim(float dt)
        {
            if (!animPlaying) return;
            animT = Mathf.Min(animT + dt, SkipPanelPopSecs);
            ApplyAnim();
            if (animT >= SkipPanelPopSecs - 1e-4f) animPlaying = false;
        }

        void ApplyAnim()
        {
            if (maskImg != null)
            {
                var c = SkipMaskColor;
                c.a = SkipMaskAlphaCurve.Evaluate(animT);
                maskImg.color = c;
            }
            if (panelRect != null)
                panelRect.localScale = new Vector3(1f, SkipPanelScaleCurve.Evaluate(animT), 1f);
        }

        // ================================================================ 设计宽缩放（原 CgDialogUi.ApplyScale 的 skipDesignRoot 段）
        public void ApplyScale(bool force)
        {
            if (rootRect == null || designRoot == null) return;
            float w = rootRect.rect.width;
            if (w < 10f) w = DesignWidth;          // 首帧/批处理兜底
            float s = w / DesignWidth;
            if (!force && Mathf.Abs(s - designScale) < 1e-4f) return;
            designScale = s;
            float h = rootRect.rect.height;
            if (h < 10f) h = 1600f;
            designRoot.localScale = new Vector3(s, s, 1f);
            designRoot.sizeDelta = new Vector2(DesignWidth, h / s);
        }

        void Update()
        {
            ApplyScale(false);
            // SKIP 弹窗打开时 CgRunner.Frozen 置 timeScale=0，scaled 时间不走表；原版 PlayableDirector
            // 入场动画照播 —— 必须走 unscaled 时间（抽离前 CgDialogUi.Update 的 StepSkipAnim 同款）。
            if (animPlaying) StepAnim(Time.unscaledDeltaTime);
        }

        // ================================================================ 验收接口（CgDialogUi 的 SkipXxx 全部转发到这些）
        public RectTransform PanelRect => panelRect;
        public RectTransform RootRect => rootRect;
        public RectTransform DesignRoot => designRoot;
        public Text TitleLabel => titleText;
        public Text BodyLabel => bodyText;
        public string BodyString => bodyText != null ? bodyText.text : "";
        public Sprite CloseSprite => closeImg != null ? closeImg.sprite : null;
        public Sprite OkSprite => okImg != null ? okImg.sprite : null;
        public float MaskAlpha => maskImg != null ? maskImg.color.a : -1f;
        public bool MaskBlocksRay => maskImg != null && maskImg.raycastTarget;
        public float PanelScaleY => panelRect != null ? panelRect.localScale.y : -1f;
        public float AnimTime => animT;
        public bool AnimPlaying => animPlaying;
        public int SortingOrder => canvas != null ? canvas.sortingOrder : -1;

        // ================================================================ 工具（CgDialogUi 同款）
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
            // 只销毁 CreateFromUiRoot 自行加载的素材；传入的 sprite 归 CgDialogUi 所有（其 OnDestroy 会释放）。
            foreach (var s in ownedSprites) if (s != null) DestroyNow(s);
            foreach (var t in ownedTextures) if (t != null) DestroyNow(t);
            ownedSprites.Clear(); ownedTextures.Clear();
        }
    }
}
