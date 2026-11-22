// 角色鉴赏（CgCharaViewerUi）—— 首页「角色鉴赏」按钮的 demo（2026-11-14）。
//
// 定位：最小可用的角色 spine 待机鉴赏页。范围（用户指定）只有两个能力：
//   1) 右侧角色列表（gallery.json 的 chars，纯文字行）——「列表选角色」；
//   2) 选中后在画面左侧区域展示该角色的 cb spine 立绘、播放待机动画（AVG_Idle，loop）。
// 明确不做：缩放、移动、换装、服装暴露度切换、角色筛选、角色图鉴（正式版再议）。
// 视图内部的「适配到显示区」是装载逻辑而不是用户功能——否则 3202px 的原生立绘
//（cb10009 setup AABB 高 3202px）会直接溢出屏幕。
//
// 装载复用 CgActors（游戏 GSpineMgr.CreateSpineChar 的一比一等价物），原因：
//   bundle 加载（剥 1 字节前缀 + CgStage.SharedBundles 进程缓存）、prefab 缺失兜底
//   cb00000_0、CgPage.FixAllMaterialsInPlace（alpha_png 直通 PNG 材质修复，否则透明区
//   发黑/发白）、马赛克槽位移除（D24 二次修）、表情槽表 + HideNonDefaultEmo、
//   PlayAvgIdleAtLoad —— 待机动画必须是 AVG_Idle 而不是 prefab 自带的 "Idle"：
//   Idle 带 AttachmentTimeline，会把 Emo_01..N 槽的附件摘成 null（眼睛消失），
//   完整结论与真值出处见 CgActors.cs 的装载注释。
//   换角色 = 再次 actors.Load（内部先 ReleaseAll 销毁旧实例）；关闭页 = actors.ReleaseAll。
//   bundle 不 Unload：CgStage.SharedBundles 是进程级缓存，Unload 会毒化播放器侧
//   同键引用（LoadBundleShared 拿到的句柄内容已失效）；内存画像与播放器切剧本一致
//   （驻留增长），demo 接受；正式版应做 LRU（另开任务，不能只改本类）。
//
// 渲染层级（关键约束）：本页 UI 是 ScreenSpaceOverlay 画布（sortingOrder=1050，
// 图鉴 1000 < 本页 1050 < 首页 1100），而 overlay 永远盖在所有相机之上 —— spine 由
// CgStage 的 UiCamera（depth=-8，ScreenSpaceCamera 画布 UiCanvas）渲染在本页画布
// **之下**，所以：
//   - 本页画布不许放全屏不透明底图（会把 spine 盖死）；
//   - 背景色改走 CgStage.bgCamera.backgroundColor（SolidColor 清屏，Open 时记旧值
//     换成深色、Close 还原）；FitClearCamera 的黑边不受影响；
//   - 列表/顶栏只占各自矩形，spine 显示区不放任何 Graphic。
// spine 挂点 = CgStage.UiRoot（1 世界单位 = 1 逻辑像素，ViewW×ViewH=720×1600 口径，
// 见 CgStage.Build 的 D31 注释）；适配计算用 Renderer bounds（世界单位）反推
// transChar.localScale 与平移量。编辑态没有 PlayerLoop，装载后手动泵一帧
//（SAnim.Update + LateUpdate，与 CgHeadlessSession.Frame 同款手法）让 AVG_Idle
// 首帧 mesh 生成、bounds 可用；Play 模式下 SkeletonAnimation 自更新。
//
/* ================================================================================
 * 触摸交互（2026-11-22，仿原作首页看板娘系统；调研证据见
 * D:/手游文件夹/tkfm/work/tmp/agent_reports/task4_chara_touch.md）
 *
 * 原作口径（dump.cs / bundle 取证）：
 *   - 分区：cb prefab 每个骨架变体自带 Touch_00/01/02 三个 RectTransform +
 *     PolygonCollider2D 分区对象（UI_SpineChar.TOUCH_STR="Touch_"，点击对象名 → touchID；
 *     GetInteractData(charID, touchID) 按 分区×角色 查服务器 Interactive 表）。
 *     Touch_00 = 全身大区（兜底），Touch_01/02 = 叠在其上的小分区；本页命中测试按
 *     多边形面积升序尝试（小分区优先），直接用 prefab 真值多边形，没有才回退 bounds 三分带。
 *   - 反应：TInteractData{aniID,idleID,emoID,voiceID,actTime,...}（服务器表，静态无）。
 *     aniID>9 → GSpineCharObj.PlayAni 用 "Act_{aniID:D2}"（37 个 cb 真带 Act_11..16）；
 *     emoID → ChangeEmo；voiceID → se<voiceID>；播完回 idle（op18 同款 AddAnimation 排队）。
 *     表缺失 → 本页从该骨架**实际存在**的动画里选：分区优先 Act_1{zone+1}（推断），
 *     随机 Act_NN 次之，AVG_Hit（全部 cb 都有）兜底；语音号段 = se((charID-9001)*1000+n)
 *     （7 位角色语音池，与 cb 角色集完全对账），解析不到就静默跳过。
 *   - 手感：UI_Home.SPINE_CLICK_TIME=3 / SPINE_CLICK_COUNT=5 → 3 秒内连点 5 次触发
 *     特殊反应（真值常量；特殊动画取最高 Act_NN，无 Act 用 AVG_Hit）；反应期间再点击
 *     不重启（只累计连点计数）；闲置自动 PlayDefaultInteract 未做（正式版再议）。
 *   - 动画驱动：Play 模式 SkeletonAnimation 自更新（animDt 口径，不碰 timeScale）；
 *     edit-mode 冒烟用 PumpTouchFrame(dt) 手泵（同 PumpOneFrame 手法）。
 *
 * 输入接线：画布最底层放一块全透明 raycast Image（TouchArea）吃 spine 显示区的点击
 * （overlay 画布顶层组件先收 → 点顶栏/列表不触发触摸）；viewer 在前台时 Bootstrap
 * HandleForegroundInput 分支④整体吞输入，触摸点击不会透传成剧本推进。
 * ================================================================================ */
// UI 不依赖 skin.json（demo 从简：纯色面板 + 文字按钮；正式版接 CgHomeUi 同款皮肤管线）。
// 版式：锚点比例定位；唯一一处 LayoutGroup 是列表 content 的单层 VerticalLayoutGroup
//（工程禁的是嵌套 LayoutGroup —— 首帧只算外层的坑，见 CgHomeUi 头注释）。
// Headless（boot.Headless）不建画布、全部 no-op（不参入批跑）。
// edit-mode 冒烟：CgCharaViewerSmoke（列表条数 / 选中装载 / AVG_Idle / 切换销毁 /
// 未知 id 安全 no-op / 关闭释放 / CapturePng 出图）。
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
    // IPointerClickHandler：只有 TouchArea（画布最底层全透明 Image）的点击会沿父链
    // 冒泡到这里（列表行/返回按钮自带 Button 先接管）；见 BuildTouchArea 注释。
    public class CgCharaViewerUi : MonoBehaviour, IPointerClickHandler
    {
        // ---- 常量（画布 720×1600 参考系，锚点比例定位；与 CgStage.ViewW/ViewH 口径一致）
        const float ViewW = 720f, ViewH = 1600f;
        const float TopBarH = 104f;                  // 顶栏高（标题 + 返回）
        const float ListW = 236f;                    // 右侧列表面板宽
        const float RowH = 64f, RowGap = 6f;         // 列表行尺寸
        const float FitMargin = 0.9f;                // 适配后再留 10% 边距
        // 分帧加载窗口在重活之后的沉降帧数：保证 Show 之后 ≥2 次帧尾渲染才轮到 Hide
        // （引擎事实见 BeginLoad 字段注释；与 CgGallery.OpenSettleFrames 同口径）
        const int SettleFrames = 3;
        // spine 显示区（逻辑单位，UiRoot 画布中心为原点：x∈[-360,360] y∈[-800,800]）
        //   列表占右侧 236 → 空区 x ∈ [-360, 124]，中心 -118；
        //   顶栏占顶部 104 → 空区 y ∈ [-800, 696]，中心 -52。
        static readonly Vector3 SpineCenter = new Vector3(-118f, -52f, 0f);
        const float SpineAreaW = 460f, SpineAreaH = 1080f;
        // 配色（近黑紫底 + 淡蓝点缀，与首页背景色系一致）
        static readonly Color BarColor = new Color(0.10f, 0.08f, 0.13f, 0.92f);
        static readonly Color ListBgColor = new Color(0.10f, 0.08f, 0.13f, 0.92f);
        static readonly Color RowColor = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color RowSelColor = new Color(0.180f, 0.729f, 0.973f, 0.42f);
        static readonly Color TextColor = new Color(0.92f, 0.92f, 0.95f, 1f);
        static readonly Color HintColor = new Color(0.62f, 0.62f, 0.70f, 1f);
        const string BgCameraBackColor = "#1A1521";   // Open 时 bgCamera 的背景（近黑紫，与首页同系）
        // ---- 触摸手感常量（UI_Home 真值：dump.cs TypeDefIndex 1172）
        const float TouchSpecialWindowSec = 3f;       // SPINE_CLICK_TIME：连点窗口
        const int TouchSpecialCount = 5;              // SPINE_CLICK_COUNT：触发特殊反应的连点数
        // 7 位角色语音号段：se((charID-9001)*1000 + n)。与 287 个 cb 对账全对上
        //（10001..10022 → 1000..1021、10081/10082 → 1080/1081、10091..10095 → 1090..1094、
        // 10201 → 1200），号段内容 = 该角色的语音池（推断：原作 TInteractData.voiceID 取自这里）
        const int VoiceSegCharOffset = 9001;

        public class CharItem
        {
            public int id;
            public string name;
        }

        // ================================================================ 对外状态
        public bool Visible => canvasGo != null && canvasGo.activeSelf;
        public bool IsHeadless { get; private set; }
        public int CharCount => chars.Count;
        public int ListButtonCount => rowImages.Count;
        public int SelectedId { get; private set; } = -1;
        public int SelectedIndex { get; private set; } = -1;
        public string SelectedLabel => nameLabel != null ? nameLabel.text : "";
        public bool SpineLoaded { get; private set; }
        public string SpineAnimationName { get; private set; } = "";
        public GameObject SpineRoot => actor != null ? actor.Root : null;
        public Spine.Unity.SkeletonAnimation SpineSAnim => actor != null ? actor.SAnim : null;
        public Vector3 SpineLocalScale => spineTrans != null ? spineTrans.localScale : Vector3.zero;
        public Vector3 SpineLocalPosition => spineTrans != null ? spineTrans.localPosition : Vector3.zero;

        // ---- 触摸交互（冒烟/诊断只读钩子 + 测试驱动入口，见文件头触摸注释）
        /// <summary>当前角色的触摸分区数（prefab 真值 Touch_NN 多边形；未装载 = 0）。</summary>
        public int TouchZoneCount => touchZones.Count;
        /// <summary>分区是否来自 prefab 真值多边形（false = bounds 三分带回退）。</summary>
        public bool TouchZonesFromPrefab => touchZonesFromPrefab;
        /// <summary>反应动画在播（播完回 AVG_Idle 之前）——期间再点击不重启。</summary>
        public bool ReactBusy => reactActive && reactEntry != null
                                 && actor?.SAnim?.state != null
                                 && ReferenceEquals(actor.SAnim.state.GetCurrent(0), reactEntry)
                                 && !reactEntry.IsComplete;
        /// <summary>上一次触发的反应动画名（"" = 该骨架没有可用反应动画）。</summary>
        public string LastReactAnimation => lastReactAnimation;
        /// <summary>上一次反应的分区（TouchReactZone 直调时 = 传入值）。</summary>
        public int LastReactZone => lastReactZone;
        /// <summary>上一次实际起播的语音 rel（"" = 静默跳过：无语音池 / 无音频系统 / 解析失败）。</summary>
        public string LastVoiceName => lastVoiceRel;
        /// <summary>当前角色的语音池条数（(charID-9001)*1000 号段；edit-mode 也可断言）。</summary>
        public int VoicePoolCount => SelectedId > 0 && voicePoolCache.TryGetValue(SelectedId, out var p) ? p.Count : 0;
        /// <summary>连点计数（3 秒窗口，达到 5 触发特殊反应后清零）。</summary>
        public int TouchHitCount => touchHitCount;
        /// <summary>TouchArea 是否在场且位于画布最底层（UI 点击优先于触摸区的口径）。</summary>
        public bool TouchAreaBottom => touchAreaImg != null && touchAreaImg.transform.GetSiblingIndex() == 0;

        /// <summary>Bootstrap 注入的「关闭并回首页」回调（viewer.Close + Home.Show）。
        /// null 时 PressBack 只 Close。</summary>
        public Action OnCloseRequested;

        /// <summary>加载窗口用的 CgLoadingUi 引用。默认读 Bootstrap 的公有 Loading 属性
        /// （Start 里于本类之前已 Create，零 Bootstrap 改动）；setter 供 edit-mode 冒烟
        /// 显式注入一个真实实例做 Begin/End 配对断言（见 ScopeLoading 注释）。</summary>
        CgLoadingUi loadingOverride;
        public CgLoadingUi Loading
        {
            get => loadingOverride != null ? loadingOverride : (boot != null ? boot.Loading : null);
            set => loadingOverride = value;
        }

        // 加载窗口是否启用（2026-11-15，同 CgGallery.Open 的 scope 口径）：
        //   Play 模式：boot.Loading 非空（Bootstrap.Start 先建 Loading 再建本类）→ 启用；
        //   edit-mode 冒烟：boot.Loading 恒为 null（Start 不跑）→ 完全 no-op，22 项断言行为不变；
        //   冒烟显式注入 Loading 时：即使 edit-mode 也只登记 Begin/End 引用计数供配对断言，
        //   编辑态没有 PlayerLoop、CgLoadingUi.Update 不推进 TickScope → 计时跨不过 0.3s
        //   → 绝不 Show/Hide，选中装载仍是同步直通路（与 !Application.isPlaying 门等价的安全）。
        CgLoadingUi ScopeLoading()
        {
            if (IsHeadless) return null;
            var l = Loading;
            if (l == null) return null;
            if (!Application.isPlaying && loadingOverride == null) return null;
            return l;
        }

        /* 【2026-11-15 二修：把长加载真正分帧，否则 loading 根本不会显示】
         * 引擎事实（验收审查指出的功能缺陷，同 CgGallery.Open 二修）：
         *   ① CgLoadingUi 的 scope 计时靠 Update() 每帧喂 Time.unscaledDeltaTime —— 单个同步
         *      阻塞帧里没有第二次 Update()，TickScope 推不动；
         *   ② SetActive(true) 要等帧尾渲染才上屏，Show+Hide 挤在一帧 = 永远看不见；
         *   ③ 阻塞帧的「下一帧」Update 会拿到这段墙钟大 delta（0.5~2s，正是 AdvanceSpin
         *      要钳 0.05 的那个 dt）→ 那才是 TickScope 跨过 0.3s、Show 的时机。
         * 旧实现把 actors.Load + FitSpine 压在一帧、BeginScope/EndScope 同帧收尾 → 长加载期间
         * loading 一律不显示。修法 = 起协程把重活拆到多个帧（照 PlayRoutine 先例）：
         *   BeginScope → [帧①：actors.Load 同步阻塞] → yield（把阻塞帧的墙钟 delta 交给下一帧
         *   Update 的 TickScope 一次跨 0.3s → Show → 帧尾上屏）→ [帧②：FitSpine + 状态一次置好]
         *   → yield×N 沉降帧 → EndScope。后续轻活因此跑在「loading 已可见」的帧里，而不是同帧
         *   Show+Hide；沉降帧保证 Show 之后 ≥2 次帧尾渲染才轮到 Hide。短加载（总耗时 <0.3s）
         *   累计不到阈值 → 全程不闪。
         * 状态在首段同步置好（StartCoroutine 调用帧就执行到第一个 yield），Close() 中途收尾
         * 也不会出现「已关但状态说已装载」的半初始化。
         * edit-mode（!Application.isPlaying / 无 Loading）：手动泵同一个迭代器到结束（yield null
         * 被忽略）→ 全同步，22 项既有冒烟 + §9 注入断言行为一字不变，绝不 StartCoroutine
         *（编辑态没有 PlayerLoop，起了也不会推进）。 */
        Coroutine loadRoutine;
        CgLoadingUi.Scope loadScope;
        bool loadScopeActive;

        // 冒烟/诊断只读钩子（不依赖 PlayerLoop；ForceAsyncLoad 是 edit-mode 注入开关）
        public bool ForceAsyncLoad;
        public bool LastLoadWasAsync { get; private set; }        // 上次加载是否「判定」该分帧
        public bool LastLoadUsedCoroutine { get; private set; }   // 上次加载是否真的 StartCoroutine（仅 Play）
        public bool LastLoadDone { get; private set; }            // 上次加载迭代器是否跑完
        public int LastLoadFrameYields { get; private set; }      // 上次加载迭代器的 yield return null 个数

        // 运行时 + 确有 Loading → 分帧协程；ForceAsyncLoad 仅让 edit-mode 冒烟模拟该「判定」。
        // 注意：是否真的走协程还要看 Application.isPlaying（edit-mode 永远同步泵），否则
        // 注入了 Loading 的 §9 冒烟会把迭代器悬挂在 PlayerLoop 里、Begin/End 失配。
        bool WantAsyncLoad() => (Application.isPlaying && ScopeLoading() != null) || ForceAsyncLoad;

        // 唯一入口：work 是纯加载步骤迭代器；ScopedSteps 在其外面包 scope Begin/End + done 标志。
        void BeginLoad(CgLoadingUi l, IEnumerator work)
        {
            bool async = WantAsyncLoad();
            LastLoadWasAsync = async;
            LastLoadUsedCoroutine = false;
            LastLoadDone = false;
            LastLoadFrameYields = 0;

            // 连点/换角色：停掉上一条在途协程（StopCoroutine 不跑迭代器 finally，故下面显式
            // EndLoadScope 兜底，防悬挂 scope 让引用计数归不了零）
            if (loadRoutine != null) { StopCoroutine(loadRoutine); loadRoutine = null; }
            EndLoadScope();

            var scoped = ScopedSteps(l, work);
            if (!Application.isPlaying || !async)
            {
                // edit-mode / 运行时无 Loading：同步泵（yield null 被忽略，Begin/End/finally 全跑到）
                while (scoped.MoveNext()) { }
                return;
            }
            // 真机 / Play：由 PlayerLoop 分帧驱动（不改 Bootstrap，直接读 boot.Loading 公有属性）
            LastLoadUsedCoroutine = true;
            loadRoutine = StartCoroutine(scoped);
        }

        IEnumerator ScopedSteps(CgLoadingUi l, IEnumerator work)
        {
            if (l != null && !loadScopeActive)
            {
                loadScope = l.BeginScope();
                loadScopeActive = true;
            }
            try
            {
                while (work.MoveNext()) yield return work.Current;   // 把 work 的分帧点透传出去
            }
            finally
            {
                // 沉降帧都在 work 体内、finally 里不含 yield（C# 迭代器约束）；这里只收尾。
                LastLoadDone = true;
                EndLoadScope();      // 最外层 EndScope 才 Hide（scopeOwnsVisible 语义）；绝不碰 PlayRoutine 的 Show
            }
        }

        // 幂等收尾：StopCoroutine / Close 都显式调用，防 Begin/End 失配
        void EndLoadScope()
        {
            if (loadScopeActive)
            {
                loadScopeActive = false;
                loadScope.End();     // → CgLoadingUi.EndScope：引用计数归零才 Hide
                loadScope = default(CgLoadingUi.Scope);
            }
        }

        // ================================================================ 初始化
        CgPlayerBootstrap boot;
        CgData data;
        CgStage stage;
        Font font;
        CgActors actors;                    // 惰性建：首次选中角色时才需要
        CgActor actor;                      // 当前展示的立绘（CgActors.list[0]）
        Transform spineTrans;
        readonly List<CharItem> chars = new List<CharItem>();
        readonly List<Image> rowImages = new List<Image>();
        readonly List<Text> rowTexts = new List<Text>();
        readonly List<Texture2D> texCache = new List<Texture2D>();
        GameObject canvasGo, listContentGo;
        Text nameLabel, hintLabel;
        Color prevBgColor;
        bool bgSaved;

        // ---- 触摸交互内部状态（文件头「触摸交互」注释）
        class TouchZoneInfo
        {
            public int id;                      // Touch_NN 的 N
            public PolygonCollider2D col;
            public float area;                  // 多边形面积（升序尝试 = 覆盖在上的小分区优先）
        }
        readonly List<TouchZoneInfo> touchZones = new List<TouchZoneInfo>();
        bool touchZonesFromPrefab;
        Image touchAreaImg;                     // 画布最底层的全透明 raycast Image
        bool reactActive;                       // 反应动画在播（ReactBusy 的闸门）
        Spine.TrackEntry reactEntry;            // 反应动画的 track0 entry（播完/被顶掉 = 结束）
        int reactEmo;                           // 反应期临时表情（>0 时结束回 0）
        string lastReactAnimation = "";
        int lastReactZone = -1;
        string lastVoiceRel = "";
        int touchHitCount;                      // 连点计数（TouchSpecialWindowSec 窗口）
        double touchHitWindowStart;
        double touchClock;                      // 触摸时钟：Play 由 Update 喂、edit-mode 由 PumpTouchFrame 喂
        readonly Dictionary<int, List<int>> voicePoolCache = new Dictionary<int, List<int>>();

        public static CgCharaViewerUi Create(CgPlayerBootstrap boot, CgData d, CgStage st, Font f)
        {
            var go = new GameObject("CgCharaViewerUi");
            var ui = go.AddComponent<CgCharaViewerUi>();
            ui.Initialize(boot, d, st, f);
            return ui;
        }

        public void Initialize(CgPlayerBootstrap boot, CgData d, CgStage st, Font f)
        {
            this.boot = boot;
            data = d;
            stage = st;
            font = f != null ? f : CgPlayerBootstrap.LoadUiFont();
            IsHeadless = boot != null && boot.Headless;
            if (IsHeadless) return;      // 无头批跑不建画布，显隐/选择接口全部 no-op
            LoadChars();
            BuildUi();
            canvasGo.SetActive(false);   // 默认隐藏，由 Bootstrap 的 OnOpenCharaViewer 打开
        }

        // 数据源与 CgGallery.LoadData 同口径：webPublic 优先、dataRoot 兜底找 gallery.json。
        // demo 只取 id/name 两个字段（头像 212 张 256×512 一次加载 ~110MB，不做）。
        void LoadChars()
        {
            string rootDir = null;
            foreach (var r in new[] { data != null ? data.webPublic : null, data != null ? data.dataRoot : null })
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (File.Exists(Path.Combine(r, "gallery.json"))) { rootDir = r; break; }
            }
            if (rootDir == null)
            {
                Debug.LogWarning("[TKFM] [chara] 找不到 gallery.json（先跑 work/tools/build_gallery.py），列表为空");
                return;
            }
            var jo = JObject.Parse(File.ReadAllText(Path.Combine(rootDir, "gallery.json")));
            foreach (var c in jo["chars"] as JArray ?? new JArray())
            {
                var it = new CharItem
                {
                    id = (int?)c["id"] ?? 0,
                    name = (string)c["name"] ?? "",
                };
                if (it.id > 0) chars.Add(it);
            }
            Debug.Log($"[TKFM] [chara] 角色列表 {chars.Count} 人 · root={rootDir}");
        }

        // ================================================================ 构建
        void BuildUi()
        {
            canvasGo = new GameObject("CgCharaCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1050;   // 图鉴 1000 < 本页 1050 < 首页 1100（加载 2000 / 致命错误 9999 在上）
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ViewW, ViewH);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;      // 与 CgGallery/CgHomeUi 一致：以高度为基准
            if (FindObjectOfType<EventSystem>() == null)
                new GameObject("CgCharaEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));

            // 注意：不放全屏底图 —— overlay 会盖住 UiCamera 渲染的 spine（见文件头注释），
            // 背景色由 Open() 写进 CgStage.bgCamera.backgroundColor。
            BuildTouchArea();
            BuildTopBar();
            BuildList();
            BuildSpineArea();
        }

        // 触摸区：画布最底层的全透明 Image（先建 = sibling 0，顶栏/列表后建压在上面，
        // uGUI 射线取最上层 → 点 UI 不触发触摸分区）。它吃掉 spine 显示区的点击，
        // 而 viewer 前台时 Bootstrap 分支④整体吞输入 → 触摸点击不会透传成剧本推进。
        // 点击处理不走独立转发组件（嵌套 MonoBehaviour 文件名不匹配，编辑器 AddComponent
        // 有坑）：IPointerClickHandler 由本类自己实现，ExecuteEvents 沿父链找到
        // TouchArea→canvas→本组件，列表行/返回按钮自带的 Button 在更近的层级先接管。
        void BuildTouchArea()
        {
            var go = new GameObject("TouchArea", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)go.transform);
            touchAreaImg = go.GetComponent<Image>();
            touchAreaImg.color = new Color(0f, 0f, 0f, 0f);   // 全透明但 raycastTarget=true
            touchAreaImg.raycastTarget = true;
        }

        // TouchArea 的点击转 TouchReactAt（overlay 画布无 worldCamera → pressEventCamera=null，
        // localPoint 就是参考系 720×1600 的画布坐标，y 向上、原点居中）。严格只认射线命中
        // TouchArea 本体的点击：TopBar 等无 Button 的 UI 不冒泡成角色触摸（"点 UI 不穿透"）。
        void IPointerClickHandler.OnPointerClick(PointerEventData e)
        {
            if (canvasGo == null || touchAreaImg == null) return;
            var hit = e.pointerCurrentRaycast.gameObject;
            if (hit == null || hit.transform != touchAreaImg.transform) return;
            var rt = canvasGo.transform as RectTransform;
            if (rt == null) return;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, e.position, e.pressEventCamera, out var lp))
                TouchReactAt(lp.x, lp.y);
        }

        void BuildTopBar()
        {
            var bar = Panel("TopBar", canvasGo.transform, BarColor);
            var brt = (RectTransform)bar.transform;
            brt.anchorMin = new Vector2(0, 1); brt.anchorMax = new Vector2(1, 1);
            brt.pivot = new Vector2(0.5f, 1f);
            brt.sizeDelta = new Vector2(0, TopBarH);
            brt.anchoredPosition = Vector2.zero;

            var title = NewText("Title", bar.transform, font, 40, TextColor, TextAnchor.MiddleCenter);
            title.text = "角色鉴赏";
            title.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)title.transform,
                   new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                   new Vector2(300, 56), new Vector2(0, -14));

            var back = Panel("BtnBack", bar.transform, RowColor);
            var brt2 = (RectTransform)back.transform;
            brt2.anchorMin = new Vector2(0, 1); brt2.anchorMax = new Vector2(0, 1);
            brt2.pivot = new Vector2(0, 1f);
            brt2.sizeDelta = new Vector2(140, 68);
            brt2.anchoredPosition = new Vector2(16, -18);
            var bb = back.AddComponent<Button>();
            bb.targetGraphic = back.GetComponent<Image>();
            bb.onClick.AddListener(PressBack);
            var bt = NewText("Text", back.transform, font, 30, TextColor, TextAnchor.MiddleCenter);
            bt.text = "返回";
            Stretch((RectTransform)bt.transform);

            // 当前选中角色名：顶栏下方左侧（spine 区上方），未选中时空
            nameLabel = NewText("Name", canvasGo.transform, font, 34, TextColor, TextAnchor.MiddleLeft);
            Anchor((RectTransform)nameLabel.transform,
                   new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                   new Vector2(ViewW - ListW - 32, 52), new Vector2(16, -(TopBarH + 10)));
        }

        void BuildList()
        {
            // 右侧列表面板：上让出顶栏、下贴底
            var panel = Panel("ListPanel", canvasGo.transform, ListBgColor);
            var prt = (RectTransform)panel.transform;
            prt.anchorMin = new Vector2(1, 0); prt.anchorMax = new Vector2(1, 1);
            prt.pivot = new Vector2(1, 0.5f);
            prt.sizeDelta = new Vector2(ListW, -TopBarH);
            prt.anchoredPosition = new Vector2(0, -TopBarH / 2f);

            var sv = panel.AddComponent<ScrollRect>();
            sv.horizontal = false; sv.vertical = true;
            sv.movementType = ScrollRect.MovementType.Clamped;
            sv.scrollSensitivity = 24;

            var vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            vp.transform.SetParent(panel.transform, false);
            var vrt = (RectTransform)vp.transform;
            Stretch(vrt);
            vp.AddComponent<CanvasRenderer>();

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(vp.transform, false);
            var crt = (RectTransform)content.transform;
            crt.anchorMin = new Vector2(0, 1); crt.anchorMax = new Vector2(1, 1);
            crt.pivot = new Vector2(0.5f, 1f);
            crt.anchoredPosition = Vector2.zero;
            var fitter = content.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(8, 8, 10, 10);
            vlg.spacing = RowGap;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            vlg.childControlHeight = true; vlg.childForceExpandHeight = false;
            listContentGo = content;

            for (int i = 0; i < chars.Count; i++)
            {
                var row = Panel("Row_" + chars[i].id, content.transform, RowColor);
                var le = row.AddComponent<LayoutElement>();
                le.preferredHeight = RowH; le.minHeight = RowH;
                var btn = row.AddComponent<Button>();
                btn.targetGraphic = row.GetComponent<Image>();
                int idx = i;
                btn.onClick.AddListener(() => SelectIndex(idx));
                var t = NewText("Text", row.transform, font, 24, TextColor, TextAnchor.MiddleLeft);
                t.text = chars[i].name;
                var trt = (RectTransform)t.transform;
                trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
                trt.offsetMin = new Vector2(14, 0); trt.offsetMax = new Vector2(-10, 0);
                rowImages.Add(row.GetComponent<Image>());
                rowTexts.Add(t);
            }
            sv.viewport = vrt;
            sv.content = crt;
        }

        void BuildSpineArea()
        {
            // 未选中提示（spine 区中心）：选中后隐藏；本区不放任何挡 spine 的 Graphic
            hintLabel = NewText("Hint", canvasGo.transform, font, 30, HintColor, TextAnchor.MiddleCenter);
            hintLabel.text = "← 从列表选择角色";
            Anchor((RectTransform)hintLabel.transform,
                   new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(ViewW - ListW, 80), SpineCenter);
        }

        // ================================================================ 显隐
        public void Open()
        {
            if (IsHeadless || canvasGo == null || Visible) return;   // 已打开 = no-op（背景色别二次覆盖）
            /* 【2026-11-15】Open 主体（SaveBg/SetActive/布局重建）本身轻，但与 ShowChar 的
             * actors.Load 同属「任何 0.3s 以上加载」口径，一并纳入通用 scope 覆盖层。
             * 二修：运行时的分帧交给 BeginLoad（见字段注释）；edit-mode/无 Loading 同步直通。 */
            BeginLoad(ScopeLoading(), OpenWork());
        }

        // Open 的步骤迭代器：首段同步置好状态，沉降帧让 Update 推进 TickScope / 让 Show 上屏。
        IEnumerator OpenWork()
        {
            SaveBg();
            canvasGo.SetActive(true);
            SyncSelectionUi();
            if (listContentGo != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)listContentGo.transform);
            for (int i = 0; i < SettleFrames; i++)
            {
                LastLoadFrameYields++;
                yield return null;
            }
            Debug.Log("[TKFM] [chara] open");
        }

        public void Close()
        {
            if (IsHeadless || canvasGo == null || !Visible) return;   // 已关闭 = no-op（背景色别重复还原）
            // 分帧加载协程未跑完就被返回键关闭：Stop 掉并收掉悬挂 scope
            //（StopCoroutine 不跑迭代器 finally，必须显式 EndLoadScope 兜底）
            if (loadRoutine != null) { StopCoroutine(loadRoutine); loadRoutine = null; }
            EndLoadScope();
            canvasGo.SetActive(false);
            ReleaseSpine();
            RestoreBg();
            Debug.Log("[TKFM] [chara] close");
        }

        // 返回按钮的统一落点（Button.onClick / Bootstrap Esc / 冒烟共用）：
        // 注入 OnCloseRequested 就交给外部（Bootstrap：Close + Home.Show），否则只 Close。
        public void PressBack()
        {
            Debug.Log("[TKFM] [chara] back");
            if (OnCloseRequested != null) OnCloseRequested();
            else Close();
        }

        // 背景色：Open 记旧值换深色、Close 还原（bgCamera 本来就是 SolidColor 清屏，
        // 空场时清的是透明色 → 编辑器/真机上露窗口灰底，viewer 打开期间压成深色）。
        void SaveBg()
        {
            bgSaved = false;
            var cam = stage != null ? stage.bgCamera : null;
            if (cam == null) return;
            if (!ColorUtility.TryParseHtmlString(BgCameraBackColor, out var c)) return;
            prevBgColor = cam.backgroundColor;
            cam.backgroundColor = c;
            bgSaved = true;
        }

        void RestoreBg()
        {
            if (!bgSaved) return;
            var cam = stage != null ? stage.bgCamera : null;
            if (cam != null) cam.backgroundColor = prevBgColor;
            bgSaved = false;
        }

        // ================================================================ 选择与装载
        public void SelectIndex(int i)
        {
            if (IsHeadless || i < 0 || i >= chars.Count) return;
            if (SelectedIndex == i && SpineLoaded) return;   // 重复点击同一行 = no-op
            ShowChar(chars[i].id, i);
        }

        public void SelectChar(int id)
        {
            int i = chars.FindIndex(c => c.id == id);
            if (i < 0) { Debug.Log($"[TKFM] [chara] 列表没有 id={id}，忽略"); return; }
            SelectIndex(i);
        }

        void ShowChar(int id, int index)
        {
            /* 【2026-11-15】长加载窗口（最典型的「0.3s 以上加载」）：actors.Load 会同步反序列化
             * cb prefab / 2048² 贴图，换角色 = ReleaseAll + 再 Load，单次可达 0.5~2s。
             * 二修：运行时由 BeginLoad 起分帧协程，把「重活段」与「沉降帧」分开，让
             * CgLoadingUi.Update() 有机会推进 TickScope 跨 0.3s → Show → 帧尾上屏（见字段注释）。
             * edit-mode 冒烟（CgCharaViewerSmoke 直接调用 SelectIndex/ShowChar）：同步泵，
             * 全部装配与选中装载行为一字不变，Begin/End 仍成对登记。 */
            BeginLoad(ScopeLoading(), ShowCharWork(id, index));
        }

        // 装载步骤迭代器：首段是同步阻塞的重活（Load + FitSpine + 状态一次置好），
        // 之后的沉降帧 yield return null = 运行时分帧点 / 同步直通时被忽略。
        IEnumerator ShowCharWork(int id, int index)
        {
            if (actors == null)
            {
                if (stage == null || stage.UiRoot == null)
                {
                    Debug.LogWarning("[TKFM] [chara] stage/UiRoot 不可用，无法装载 spine");
                    yield break;                    // 早退：ScopedSteps 的 finally 仍会 EndScope
                }
                actors = new CgActors(stage, stage.UiRoot) { LogFn = s => Debug.Log("[TKFM] [chara] " + s) };
            }
            actors.Load(new[] { new[] { id, 0 } });   // 重活 ①：内部先 ReleaseAll，再反序列化 cb prefab / 2048² 贴图（同步阻塞帧）
            actor = actors.list.Count > 0 ? actors.list[0] : null;
            if (actor == null || actor.Root == null)
            {
                Debug.LogWarning($"[TKFM] [chara] 角色 {id} 装载失败");
                SpineLoaded = false;
                SpineAnimationName = "";
                spineTrans = null;
                SyncSelectionUi();
                yield break;                        // 早退：同上，finally 收尾
            }

            // 重活 ① 之后立刻插帧边界：这个阻塞帧的墙钟耗时体现在「下一帧」的
            // unscaledDeltaTime 上 → 那一帧 CgLoadingUi.Update() 的 TickScope 一次跨过 0.3s
            // → Show() → 帧尾上屏。后续 FitSpine/沉降帧于是跑在「loading 已可见」的帧里，
            // 而不是同帧 Show+Hide（这才是旧单帧块 loading 根本不显示的根因）。
            LastLoadFrameYields++;
            yield return null;

            actor.Root.SetActive(true);   // 重活 ②（较轻）：适配 / mesh 生成
            spineTrans = actor.transChar;
            PumpOneFrame(actor);          // 编辑态没有 PlayerLoop：手动泵一帧生成 mesh（见头注释）
            FitSpine(actor);
            SelectedId = id;
            SelectedIndex = index;
            SpineLoaded = true;
            SpineAnimationName = actor.SAnim != null && actor.SAnim.state != null
                ? (actor.SAnim.state.GetCurrent(0)?.Animation?.Name ?? "") : "";
            ResetTouchState();            // 换角色：连点窗口/反应状态/分区全部重来
            RebuildTouchZones();          // 收集 prefab 真值 Touch_NN 多边形（fit 后坐标随 transChar）
            SyncSelectionUi();

            // 沉降帧：保证 Show 之后 ≥2 次帧尾渲染才轮到 finally 的 EndScope→Hide。
            for (int i = 0; i < SettleFrames; i++)
            {
                LastLoadFrameYields++;
                yield return null;
            }
        }

        // 与 CgHeadlessSession.Frame 的 page.SAnim 泵法同款：Update 推进状态、LateUpdate 生成
        // mesh。编辑态必须手动泵；Play 模式下 SkeletonAnimation 自更新，这里再泵一次
        // 只是让首帧 mesh 立即可用（bounds 计算），无副作用。
        static void PumpOneFrame(CgActor a)
        {
            if (a?.SAnim == null) return;
            if (!a.SAnim.valid) a.SAnim.Initialize(true);
            a.SAnim.Update(1f / 60f);
            a.SAnim.LateUpdate();
        }

        // 适配：目标区 SpineAreaW×SpineAreaH（世界单位=逻辑像素），按 Renderer bounds 反推
        // localScale 并把 bounds 中心平移到 SpineCenter。bounds 拿不到（异常/空 mesh）时
        // 保持装载原样并告警，不抛——demo 宁可显示原始尺寸也不崩。
        void FitSpine(CgActor a)
        {
            if (a?.transChar == null) return;
            var b = UnionBounds(a.Root);
            if (!b.HasValue)
            {
                Debug.LogWarning($"[TKFM] [chara] {a.assetName} bounds 不可用，跳过适配（原始 setup 尺寸）");
                return;
            }
            var bb = b.Value;
            float s = Mathf.Min(SpineAreaW / Mathf.Max(1f, bb.size.x),
                                SpineAreaH / Mathf.Max(1f, bb.size.y)) * FitMargin;
            a.transChar.localScale = new Vector3(s, s, 1f);
            // 缩放绕 transChar 原点进行，bounds 中心随之移动 —— 缩放后重取一次再平移。
            // 世界空间直加 delta（父链 UiRoot→mActorParentTrans 无旋转，见 CgActors ctor）。
            var b2 = UnionBounds(a.Root) ?? bb;
            var delta = new Vector3(SpineCenter.x - b2.center.x, SpineCenter.y - b2.center.y, 0f);
            a.transChar.position += delta;
            Debug.Log($"[TKFM] [chara] fit {a.assetName} bounds={bb.size.x:F0}×{bb.size.y:F0} scale={s:F3} center=({b2.center.x:F0},{b2.center.y:F0})->({SpineCenter.x:F0},{SpineCenter.y:F0})");
        }

        static Bounds? UnionBounds(GameObject root)
        {
            if (root == null) return null;
            Bounds acc = default;
            bool has = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                var b = r.bounds;
                if (b.size.x <= 0f && b.size.y <= 0f) continue;   // 空 mesh（未生成）跳过
                if (!has) { acc = b; has = true; }
                else acc.Encapsulate(b);
            }
            return has ? acc : (Bounds?)null;
        }

        void ReleaseSpine()
        {
            actors?.ReleaseAll();      // 销毁实例（bundle 留在 SharedBundles，见头注释）
            actor = null;
            spineTrans = null;
            SpineLoaded = false;
            SpineAnimationName = "";
            SelectedId = -1;
            SelectedIndex = -1;
            ResetTouchState();
            SyncSelectionUi();
        }

        // 换角色 / 关页时的触摸状态复位（连点窗口、在播反应、临时表情、分区缓存）
        void ResetTouchState()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            reactActive = false;
            reactEntry = null;
            reactEmo = 0;
            lastReactAnimation = "";
            lastReactZone = -1;
            lastVoiceRel = "";
            touchHitCount = 0;
            touchHitWindowStart = 0;
        }

        void SyncSelectionUi()
        {
            for (int i = 0; i < rowImages.Count; i++)
            {
                if (rowImages[i] != null) rowImages[i].color = i == SelectedIndex ? RowSelColor : RowColor;
                if (i < rowTexts.Count && rowTexts[i] != null) rowTexts[i].color = TextColor;
            }
            if (nameLabel != null)
                nameLabel.text = SelectedIndex >= 0 && SelectedIndex < chars.Count ? chars[SelectedIndex].name : "";
            if (hintLabel != null) hintLabel.gameObject.SetActive(SelectedIndex < 0);
        }

        // ================================================================ 触摸交互
        // 分区收集：prefab 里 Touch_00/01/02（RectTransform + PolygonCollider2D）真值多边形。
        // 每个骨架变体一组，实例化后只有当前 cloth 变体在场。缺失（如 cb00000 兜底立绘）
        // → TouchZonesFromPrefab=false，命中测试回退 bounds 三分带。
        void RebuildTouchZones()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            if (actor?.Root == null) return;
            foreach (var col in actor.Root.GetComponentsInChildren<PolygonCollider2D>(true))
            {
                if (col == null) continue;
                string n = col.gameObject.name;
                if (n == null || !n.StartsWith("Touch_", StringComparison.Ordinal)) continue;
                int zone = TrailingInt(n);
                if (zone < 0 || zone > 2) continue;
                var pts = col.points;
                float a2 = 0f;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                    a2 += (pts[j].x + pts[i].x) * (pts[j].y - pts[i].y);   // 鞋带公式（2A 有符号）
                touchZones.Add(new TouchZoneInfo { id = zone, col = col, area = Mathf.Abs(a2) * 0.5f });
            }
            touchZones.Sort((x, y) => x.area.CompareTo(y.area));   // 小分区优先（Touch_00 全身大区垫底）
            touchZonesFromPrefab = touchZones.Count > 0;
        }

        // "Touch_00" 的数字后缀（CgActors.TrailingInt 的局部等价物）
        static int TrailingInt(string name)
        {
            int i = name.Length;
            while (i > 0 && (name[i - 1] < '0' || name[i - 1] > '9')) i--;
            int j = i;
            while (j > 0 && name[j - 1] >= '0' && name[j - 1] <= '9') j--;
            return int.TryParse(name.Substring(j, i - j), out int v) ? v : -1;
        }

        // 点在多边形内（PNPOLY）：查询点经 collider 自身 transform 逆变换到局部空间再判。
        // 不走 Physics2D（edit-mode 无物理步进也成立）；Touch 链（Root→Touch→Touch_NN）
        // 无旋转、xy 等比缩放，查询点的 z 不影响局部 x/y。
        static bool PointInPoly(PolygonCollider2D col, Vector3 world)
        {
            var p = col.transform.InverseTransformPoint(world);
            var pts = col.points;
            bool inside = false;
            for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
            {
                var a = pts[i]; var b = pts[j];
                if ((a.y > p.y) != (b.y > p.y)
                    && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// 屏幕坐标 → 分区。入参 = viewer 画布坐标（720×1600 参考系，y 向上原点居中）；
        /// 该坐标系与 CgStage.UiRoot 的世界 xy 一致（两边都把 1600 逻辑单位铺满屏高），
        /// 直接当世界点投给 Touch_NN 多边形 / bounds。返回 -1 = 未命中角色。
        /// </summary>
        public int TouchZoneAt(float uiX, float uiY)
        {
            if (IsHeadless || !SpineLoaded || actor?.Root == null) return -1;
            var wp = new Vector3(uiX, uiY, actor.Root.transform.position.z);
            if (touchZones.Count > 0)
            {
                // prefab 真值分区在场：以多边形为准（面积升序 = 叠加小分区优先于全身区）
                foreach (var z in touchZones)
                    if (z.col != null && z.col.enabled && PointInPoly(z.col, wp)) return z.id;
                return -1;
            }
            // 回退：bounds 三分带（上 1/3 = 头/上身 0、中 1/3 = 上身 1、下 1/3 = 下身 2）
            var b = UnionBounds(actor.Root);
            if (!b.HasValue) return -1;
            var bb = b.Value;
            if (wp.x < bb.min.x || wp.x > bb.max.x || wp.y < bb.min.y || wp.y > bb.max.y) return -1;
            float v = (wp.y - bb.min.y) / Mathf.Max(1e-3f, bb.size.y);
            return v >= 2f / 3f ? 0 : v >= 1f / 3f ? 1 : 2;
        }

        /// <summary>
        /// 触摸主入口（TouchArea 点击 / 冒烟共用）：命中分区 → 连点计数 → 反应。
        /// 反应动画在播（ReactBusy）时再点击只累计连点计数、不重启（播完才接下一次）；
        /// 3 秒窗口内连点满 5 次 → 特殊反应（UI_Home.SPINE_CLICK_TIME/COUNT 真值）。
        /// 返回是否触发了反应（未命中角色 / 反应在播 = false）。
        /// </summary>
        public bool TouchReactAt(float uiX, float uiY)
        {
            PollReactEnd();                       // 先收口上一次（edit-mode 没有 Update 喂轮询）
            int zone = TouchZoneAt(uiX, uiY);
            if (zone < 0) return false;
            // 连点窗口（UI_Home mClickedTime/mClickedCount）：3 秒内累计。窗口刷新时机
            // 不可考（反汇编没读），取"每次命中滚动刷新"——连点间隔都 <3s 就持续累计，
            // 反应动画时长不影响计数（反应期间点击也计入，与"连点 5 次触发"的体感一致）。
            if (touchClock - touchHitWindowStart > TouchSpecialWindowSec)
                touchHitCount = 0;
            touchHitWindowStart = touchClock;
            touchHitCount++;
            if (ReactBusy) return false;          // 反应期间再点击不重启（计数已累计）
            bool special = touchHitCount >= TouchSpecialCount;
            if (special) touchHitCount = 0;
            PlayReact(zone, special);
            return true;
        }

        /// <summary>绕过命中测试直接按分区触发反应（冒烟/外部直调；不做连点计数）。</summary>
        public void TouchReactZone(int zone, bool special = false)
        {
            if (IsHeadless || !SpineLoaded) return;
            PlayReact(zone, special);
        }

        // 反应播放（TInteractData{aniID,emoID,voiceID} 的等价物，逐项见文件头触摸注释）：
        //   动画：从该骨架实际存在的动画表里选 → 播前过滤，绝不播不存在的动画；
        //         起播即排队 AVG_Idle（op18 真值口径 AddAnimation），播完自动回待机。
        //   表情：TInteractData.emoID 的近似——从该骨架真实存在的非 0 表情随机，结束回 0。
        //   语音：(charID-9001)*1000 号段随机一条，解析不到就静默跳过（不报错不刷日志）。
        void PlayReact(int zone, bool special)
        {
            lastReactZone = zone;
            lastReactAnimation = "";
            lastVoiceRel = "";
            var a = actor;
            if (a?.SAnim?.state == null || a.SAnim.skeleton?.Data == null) return;
            var data = a.SAnim.skeleton.Data;

            var acts = ActIDsOf(a);               // 该骨架实际存在的 Act_NN（升序）
            int aniID = 0;
            if (special && acts.Count > 0)
                aniID = acts[acts.Count - 1];     // 特殊反应 = 最高编号 Act_NN（推断）
            else if (!special)
            {
                int prefer = 11 + zone;           // 分区→Act_11/12/13（推断；表缺失无真值）
                if (acts.Contains(prefer)) aniID = prefer;
                else if (acts.Count > 0) aniID = acts[UnityEngine.Random.Range(0, acts.Count)];
            }

            if (aniID > 0)
            {
                actors.PlayAni(10, aniID, 0);     // actorIdx=10 = 单立绘（op 系 10 基约定）；
                reactEntry = a.SAnim.state.GetCurrent(0);   // op18 真值：SetAnimation(main,false)+排队 idle
                reactActive = reactEntry != null;
                lastReactAnimation = $"Act_{aniID:D2}";
            }
            else
            {
                var anim = data.FindAnimation("AVG_Hit");   // 全部 cb 都有的反应兜底
                if (anim != null)
                {
                    var e = a.SAnim.state.SetAnimation(0, anim, false);
                    var idle = data.FindAnimation("AVG_Idle");
                    if (idle != null) a.SAnim.state.AddAnimation(0, idle, true, 0);   // 播完回待机
                    if (e != null) e.TimeScale = 1f;
                    reactEntry = e;
                    reactActive = e != null;
                    lastReactAnimation = anim.Name;
                }
                // 连 AVG_Hit 都没有（6 个特殊 cb）：只走语音/表情，不硬凑动画
            }

            if (reactActive)
            {
                int emo = PickReactEmo(a);
                if (emo > 0)
                {
                    actors.ChangeEmo(10, emo, false);
                    reactEmo = emo;
                }
            }
            PlayReactVoice(a);
        }

        // 该骨架实际存在的 Act_NN 动画编号（升序）；每次现场扫（Animations 数量小）
        static List<int> ActIDsOf(CgActor a)
        {
            var ids = new List<int>();
            var anims = a?.SAnim?.skeleton?.Data?.Animations;
            if (anims == null) return ids;
            for (int i = 0; i < anims.Count; i++)
            {
                var n = anims.Items[i]?.Name;
                if (n != null && n.Length > 4 && n.StartsWith("Act_", StringComparison.Ordinal)
                    && int.TryParse(n.Substring(4), out int v) && v > 0)
                    ids.Add(v);
            }
            ids.Sort();
            return ids;
        }

        // 该骨架真实存在的非 0 表情（emoSlot 只含 base 组齐备的 id，ChangeEmo 不会空转）
        static int PickReactEmo(CgActor a)
        {
            if (a.emoSlot.Count == 0) return 0;
            var ids = new List<int>();
            foreach (var kv in a.emoSlot)
                if (kv.Key != 0) ids.Add(kv.Key);
            return ids.Count == 0 ? 0 : ids[UnityEngine.Random.Range(0, ids.Count)];
        }

        // 触摸语音：(charID-9001)*1000 + n 号段随机一条。三种静默跳过：无语音池 /
        // 无音频系统（edit-mode、无头）/ ResolveVoice 落空——都不报错不刷缺资源日志。
        void PlayReactVoice(CgActor a)
        {
            var pool = VoicePool(SelectedId);
            if (pool.Count == 0) return;
            var sys = boot != null ? boot.Audio : null;
            if (sys == null) return;
            int id = pool[UnityEngine.Random.Range(0, pool.Count)];
            string name = $"se{id}";
            string rel = data.ResolveVoice(name);   // 先解析，落空就不进 PlayVoice（免"缺少"日志）
            if (rel == null) return;
            sys.PlayVoice(name);
            lastVoiceRel = rel;
        }

        // 语音池收集：audioIndex 键（se<id>[_jp|_zh]）里落在该角色号段的全部 id（升序去重）。
        // 与 287 个 cb 全量对账过（见文件头注释），号段没文件的角色自然得空池。
        List<int> VoicePool(int charID)
        {
            var empty = new List<int>();
            if (charID <= 0 || data?.audioIndex == null) return empty;
            if (voicePoolCache.TryGetValue(charID, out var cached)) return cached;
            int seg = charID - VoiceSegCharOffset;
            var p = new List<int>();
            if (seg > 0)
            {
                int lo = seg * 1000 + 1, hi = seg * 1000 + 999;
                foreach (var key in data.audioIndex.Keys)
                {
                    int id = SeIdOf(key);
                    if (id >= lo && id <= hi) p.Add(id);
                }
                p.Sort();
            }
            voicePoolCache[charID] = p;
            return p;
        }

        // "se1000101_jp" → 1000101；非纯数字 se 键（音效/台词之外的形态）返回 0
        static int SeIdOf(string key)
        {
            if (key == null || key.Length < 3 || !key.StartsWith("se", StringComparison.Ordinal)) return 0;
            long v = 0;
            int i = 2;
            for (; i < key.Length && key[i] >= '0' && key[i] <= '9'; i++)
            {
                v = v * 10 + (key[i] - '0');
                if (v > int.MaxValue) return 0;
            }
            if (i == 2) return 0;
            if (i < key.Length && key[i] != '_') return 0;
            return (int)v;
        }

        // 反应结束轮询：entry 被排队的 AVG_Idle 顶掉（cur != reactEntry）或已播完
        //（IsComplete）→ 反应收口：临时表情回默认（ChangeEmo(0) 幂等）。
        void PollReactEnd()
        {
            if (!reactActive) return;
            var cur = actor?.SAnim?.state?.GetCurrent(0);
            if (reactEntry == null || cur == null || !ReferenceEquals(cur, reactEntry) || reactEntry.IsComplete)
            {
                reactActive = false;
                reactEntry = null;
                if (reactEmo > 0 && actor != null)
                {
                    actors.ChangeEmo(10, 0, false);
                    reactEmo = 0;
                }
            }
        }

        /// <summary>编辑态冒烟驱动：推进触摸时钟 + 手泵 spine 一帧（PumpOneFrame 同手法）+
        /// 反应结束轮询。Play 模式由 Update 自走（SkeletonAnimation 自更新，animDt 口径），
        /// 不要在 Play 下调用（会双倍步进动画时间）。</summary>
        public void PumpTouchFrame(float dt)
        {
            if (dt > 0f) touchClock += dt;
            var a = actor;
            if (a?.SAnim != null)
            {
                if (!a.SAnim.valid) a.SAnim.Initialize(true);
                a.SAnim.Update(dt);
                a.SAnim.LateUpdate();
            }
            PollReactEnd();
        }

        void Update()
        {
            if (IsHeadless || canvasGo == null || !Visible) return;
            touchClock += Time.unscaledDeltaTime;
            PollReactEnd();
        }

        // ================================================================ 截图（冒烟/人眼比对）
        // 与 CgSettingsUi.CapturePng 同手法：把画布临时钉成 w×h 的 WorldSpace，
        // 用独立正交相机渲一帧再还原。spine 是相机渲染不在本画布，出图只见 UI。
        public bool CapturePng(string path, int w = 720, int h = 1600)
        {
            if (canvasGo == null || !Visible) return false;
            var canvas = canvasGo.GetComponent<Canvas>();
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            var crt = (RectTransform)canvasGo.transform;

            var camGo = new GameObject("CgCharaCaptureCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.10f, 0.08f, 0.13f, 1f);
            cam.orthographic = true;
            cam.orthographicSize = h / 2f;          // 1 canvas unit = 1 px
            cam.transform.position = new Vector3(0, 0, -100f);
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 1000f;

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
            if (listContentGo != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)listContentGo.transform);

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
            catch (Exception e) { Debug.LogWarning("[TKFM] [chara] 截图失败: " + e.Message); ok = false; }

            cam.targetTexture = null;
            DestroyNow(tex); DestroyNow(rt); DestroyNow(camGo);
            crt.SetParent(transform, false);
            crt.sizeDelta = prevSize;
            crt.localPosition = prevPos;
            canvas.renderMode = prevMode;
            canvas.worldCamera = prevCam;
            if (scaler != null) scaler.enabled = prevScaler;
            Canvas.ForceUpdateCanvases();
            return ok;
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

        // edit-mode 冒烟用 DestroyImmediate 销毁组件，OnDestroy 里不能用 Destroy
        //（CgGallery/CgHomeUi 的项目口径）。
        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            ReleaseSpine();
            foreach (var t in texCache) if (t != null) DestroyNow(t);
            texCache.Clear();
            if (canvasGo != null) DestroyNow(canvasGo);
        }
    }
}
