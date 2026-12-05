// op17 / op63 / op66 的 AVG 角色层：UI_Avg.mActorCharAy + GSpineCharObj 的一比一等价物。
// 真值出处（docs §5.8，全部 [实测]）：
//   装载链  <PlayAvg>d__321.MoveNext —— GetBigSpineChar(charID, cloth)（IsAssetExists 不过
//           → cb00000_0 兜底）→ GSpineMgr.CreateSpineChar(parent=mActorParentTrans)
//   op17    DoCharPosScaleSet @0x216a77c：idx-10 边界检查（不过=静默）→ LocalMove_3 位移 +
//           LocalSize2D 缩放并行 → nextCmdTime>0 时 GoNextWait(t,false)，<=0 时补间完回调推进
//           （<DoCharPosScaleSet>b__205_0 = ++ + DoAvgEvt）
//   op63    DoSetActorColor @0x2166eac：SetColor(GetColorFromBGR(clr))
//   op66    DoSetActorLerpColor @0x2166fac：SetColor(enable ? GColor 静态色 : GetColorFromBGRA)
//   GSpineCharObj.SetColor @0x28602ec：**非说话者 ×0.5**（isNowTalker 0xE4），写骨架色不动 alpha
//   GSpineCharObj.Show/Hide = SetGobjActive(true/false)；SetPosScale = localPosition + localScale
//
// 坐标系：角色层在游戏 UI 像素空间（GConst.UI_HEIGHT=2688、GrpCharacter=1242×2688，
// op17 语料 posX=±2000、posY=±400）。播放器 UI 空间是 720×1600（web 对齐），actorRoot 用
// localScale=1600/2688 一档桥接——op17/63/66 内部全部保持剧本原值（真值数字），不做逐 op 换算。
// 2026-11-07 尺寸取证（旧版"2400px 校准"作废，那会让 op17/op2 的缩放补间从 0.75 起步，
// 表现为"角色比游戏小一号"）：
//   创建  CreateSpineChar 收到的 showPos=UI_Avg.POS_ACTOR_HIDER=(2000,0,0)（rodata 0xbe2188）、
//         showScale=Vector3.one（CreateActor @0x21703a8 读 UnityEngine.Vector3.oneVector，
//         cctor @0x21759cc 转写）→ transChar.localScale=(1,1,1)，无任何按高度归一化；
//   预设  mActorPosAy = GrpCharacter 下 PosLeft/PosMiddle/PosRight 节点的 anchoredPosition
//         (-400,0)/(0,0)/(400,0)（uis bundle 序列化真值；语料 op17 终点 (6,0)≈PosMiddle 佐证）；
//   立绘  cb 骨架 SkeletonDataAsset scale=1、prefab 全链 scale=1，cb10009 setup AABB 高 3202px
//         （≈119% 屏高，底部截断是游戏本相），显示尺寸=骨架原生 × 剧本 args 缩放。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Spine;
using Spine.Unity;

namespace TkfmPlayer
{
    // = UI_Avg.mActorCharAy[i] 的 GSpineCharObj（字段/方法名按 dump.cs TypeDef 对应）
    public class CgActor
    {
        public int charID, cloth;              // avgdata actors[i]（GetBigSpineChar 的两参）
        public string assetName;               // cb10009_0（装载名）
        public GameObject Root;                // gObj（+0x20，Show/Hide 的 SetActive 对象）
        public Transform transChar;            // +0x60（op17 的 LocalMove_3/LocalSize2D 目标）
        public Transform transModel;           // +0x68（op32 翻转的 set_localEulerAngles 目标）
        public SkeletonAnimation SAnim;        // charSkeletonAni（+0x28）
        public bool visible;                   // SetGobjActive 的当前值
        public bool isNowTalker;               // +0xE4（SetColor 的 ×0.5 因子；op1 DoTalk 的
                                               // SetTalkState 循环驱动，2026-11-07 接线：
                                               // 说话者原色、其余 ×0.5，ctor 初始 false=暗态）
        public Color setColor = Color.white;   // SetColor 的缓存（+0x84..0x94）
        public int nowEmoID;                   // +0xD8（ChangeEmo 的旧表情 id）
        /* 真值 GSpineCharObj 的三张表情槽索引表（+0xA0/+0xA8/+0xB0），由
         * GSpineMgr.CreateSpineChar @0x286578C 按格式串建表：
         *   Emo_{i:D2} → emoSlotIdxDic（1 个 base 槽）
         *   Blush_{i:D2} → blushSlotIdxDic
         *   Emo_{i:D2}_{j:D2} → emoExtraSlotIdxDic（同一表情的 N 个 extra 子槽，List<int>）
         * 关键：一个 emoID 是「1 base + N extra」整组，切表情时一起点亮；extra 的名字末段是
         * 子槽号（00/01/02），不是另一个 emoID —— 旧实现按末尾数字匹配，切 emo=5 时把
         * Emo_05_00（眼白+瞳孔层）当成"别的表情"清零，这就是眼睛消失的根因。 */
        public readonly Dictionary<int, int> emoSlot = new Dictionary<int, int>();
        public readonly Dictionary<int, int> blushSlot = new Dictionary<int, int>();
        public readonly Dictionary<int, List<int>> emoExtra = new Dictionary<int, List<int>>();

        public CgTween mover, scaler;          // op17 的位移/缩放（游戏不 Kill 旧的，播放器按
                                               // "新补间覆盖"单槽处理——视觉等价，语料无叠发场景）
        public Vec moverTo, scalerTo;
        public CgTween fader;                  // op2 的 FadeAlpha（skeleton.A from→to）
        public float fadeFrom, fadeTo;
        public CgTween rotater;                // op56 的 DoCharRotate 补间
        public Vec rotaterTo;
        public Vec oriPos;                     // +0x78（DoShowActor 写入的基准位置）

        // ---- 双人合并 spine（2026-11-26 分类页「双人模式」条目）
        // 真值：GTwinsSpineCharObj（dump.cs TypeDefIndex 281）带 charSkeletonAni_L 与
        // 主/副两套 Slot/Emo/Mosaic 字段，即一个 prefab 里 **2 个 SkeletonAnimation**。
        // 实测 cb12001/12017/12020/12014/13001 每个换装变体都是 6 个 SkeletonAnimation
        //（3 变体 × 2 骨），普通角色是 3 个（3 变体 × 1 骨）。
        // 播放器只把第 1 个（primary）挂到 SAnim 上走既有全部逻辑；副骨 SAnimAlt 仅
        // 同步播放同一动画，保证合并立绘两边都在动（不参与触摸/表情/换装分区）。
        public SkeletonAnimation SAnimAlt;
        public bool IsTwins => SAnimAlt != null;
        /* 副骨的表情槽表（2026-11-28）：结构与主骨三表完全一致，由装载期的
         * BuildEmoMapsInto/HideNonDefaultEmoInto(副骨) 填写——此前副骨只被 Initialize +
         * 起播 AVG_Idle，表情槽里的所有眉毛/表情附件按 setup 默认可见性同时出现
         * （cb12001 蓝色妹妹 model_10035 眉毛多套可见 = 真机 bug 1 的根因）。
         * 只服务于装载期隐藏与冒烟只读探针（AltEmoHiddenStats）；op3 ChangeEmo 等运行期
         * 表情 op 仍只走主骨三表（副骨只待机，真值 GTwinsSpineCharObj 的表情 op 也只
         * 驱动主骨），因此不设 altNowEmoID 记账。 */
        public readonly Dictionary<int, int> altEmoSlot = new Dictionary<int, int>();
        public readonly Dictionary<int, int> altBlushSlot = new Dictionary<int, int>();
        public readonly Dictionary<int, List<int>> altEmoExtra = new Dictionary<int, List<int>>();
        /* 【2026-12-01 双人触摸路由】npcID → 骨架。
         * 真值 GTwinsSpineCharObj.PlayAni/ChangeEmo @0x2862C64 / @0x286228C 的第一个参数就是
         * npcID，实现里 `charidLeft == npcID ? charAnimation_L : charAnimation`（csel eq，
         * 0xF0 vs 0x30）——即**哪一句谁说的、动作/表情就落到谁那副骨上**。
         * 玩家的触摸表 TInteractData 每行都带 actorID（双人段左右轮流），旧实现一律打到主骨，
         * 所以双人模式只有一个人会动/变表情。这里按 prefab 的 `model_<成员ID>` 节点名建表
         *（5 个双人 prefab 实测都是 model_10034/model_10035 这种命名，见 gallery.json
         * spines[].models），装载期一次建好，运行期零查找成本。 */
        public readonly Dictionary<int, SkeletonAnimation> twinSkel = new Dictionary<int, SkeletonAnimation>();
        /// <summary>副骨当前表情 id（按 npcID 记账；主骨仍用 nowEmoID）。</summary>
        public readonly Dictionary<int, int> twinNowEmo = new Dictionary<int, int>();
        // op13 kind1/2 的位移基准 + kind3/4 的 actor 震动（VibrateEff 等价）
        public bool shaking;
        public double shakeT0, shakeDur, shakeNextJitter;
        public float shakeRange;
        public Vec shakeBase;
        public bool pendingHide;               // 淡出/滑出补间完成后 SetActive(false)
    }

    public class CgActors
    {
        public readonly List<CgActor> list = new List<CgActor>();   // mActorCharAy
        public Action<string> LogFn = s => { };
        public bool ManualSim;                 // 无头：spine Update 手动泵（同粒子坑）

        Transform actorParent;                 // mActorParentTrans（0x1C8）
        public Transform ActorParentTransform => actorParent;   // 探针/单测读取 op12 mode20 落点
        /// <summary>mActorMover(0x1F8) 在飞（op12 mode20 的父节点补间）。get_CanNextClick
        /// @0x21620EC 要求它 == null 才允许点击推进（A8）。</summary>
        public bool ActorMoverBusy => parentMover != null || parentScaler != null;
        /* 【CG 模式门】OpenCGMode(bool isCgMode) @0x216E898（2026-12-05 逐指令核对）：
         *   strb w20,[x19,#0xf4]（mIsCgMode）→ SetGobjActive(mActorObj(0x1C0), !isCgMode)
         *   → SetGobjActive(mCgObj(0x260), isCgMode) → ProcCgSafeMode()
         * CG 模式把**整块角色根对象**关掉。所以 CG 可见期间的 op2 即使把某个角色的 gObj 置活
         * 也画不出来；退出 CG 模式（op16 id=0 / 同 id 隐藏）时根对象重新激活，此前被 op2
         * 点亮的角色随之出现（真值如此，不做额外清理）。
         * 播放器等价物 = mActorParentTrans：所有 transChar 都挂在它下面，关父节点即整块关闭。
         * 由 CgRunner.cgModeOpen 的 setter 驱动（HandleCg / ClearCg 里每一处 mIsCgMode 写入）。 */
        bool cgMode;
        public bool CgMode => cgMode;
        public void SetCgMode(bool on)
        {
            if (cgMode == on) return;
            cgMode = on;
            if (actorParent != null) actorParent.gameObject.SetActive(!on);
        }
        // op12 mode20（MoveAndScale）的 mActorParentTrans 补间槽。游戏给父节点写
        // localPosition/localScale，播放器的父节点带 1600/2688 桥接缩放，所以存进来的
        // 数值在写入前统一乘 UiK（见 MoveAndScale）。
        CgTween parentMover, parentScaler;
        Vec parentMoverTo, parentScalerTo;
        readonly List<AssetBundle> bundles = new List<AssetBundle>();
        // 角色 prefab 名 -> 资产路径 / 所在 bundle（小写；GetAllAssetNames 返回的就是小写路径）。
        // 2026-11-06：旧实现把 bundles/ 里**所有** cb* 都 LoadAllAssets<GameObject> 建索引，
        // 补齐抽检资源后 cb 从 27 个涨到 287 个，一次装出几千张 2048² 贴图 → D3D11 E_OUTOFMEMORY
        // 崩溃。改成只装载本剧本 actorAy 用到的 cb，并且只从 GetAllAssetNames 建名字索引、
        // LoadAsset 单取 prefab（不实例化整包资产，贴图按依赖惰性加载）。
        readonly Dictionary<string, string> assetPathByName = new Dictionary<string, string>();
        readonly Dictionary<string, AssetBundle> bundleOfAsset = new Dictionary<string, AssetBundle>();
        // cb 号 → 该包里实际存在的 cb<号>_<变体> prefab 名（小写）。用于"bundle 号 ≠ prefab 号"
        // 的容器包（cb21771 → 包内只有 cb21711_0，2026-11-29 修"丽日倩影 伊布利斯 spine 缺失"）。
        readonly Dictionary<int, List<string>> prefabsByCb = new Dictionary<int, List<string>>();
        readonly HashSet<string> loadedCbFiles = new HashSet<string>();
        CgStage stage;

        /* 【2026-12-01 实机反馈 #2】表情 × 动作互斥的保护表。
         * 事故链（TouchEmoProbe 逐帧实证，work/out 同名文档）：
         *   · cb 骨架的 `Hit`（以及部分 Act_NN）自带 AttachmentTimeline，关键帧把
         *     `Emo_01..N` 的附件在 t=0 置 null，0.07s 才只把**某一条**（10001 = Emo_07）装回；
         *   · 真值 ChangeEmo 只写槽 alpha（A=1），从不 SetAttachment；
         *   · ⇒ 同一次触摸里「变表情 + 播动作」时，A=1 但 Attachment=null → 表情空 3 帧
         *     （10001 Hit 实测 f0..f2），换成别条表情则整段 Hit 都回不来（概率/角色差异来源）。
         * 修法：每次 ApplyEmoGroup 之后把「本组当前可见槽」记下来，在 SkeletonAnimation.
         * UpdateComplete（state.Apply 之后、SkeletonRenderer.LateUpdate 渲染之前）把这些槽的
         * setup 附件装回。附件按**当前皮肤**每次重解（换装 Lv1..Lv3 后不会装回旧皮肤）。
         * 只装附件、不钉 alpha：AnimationState.Apply 的 setup-pose 回填（AnimationState.cs
         * 260-271）只重置 attachment，alpha 由 ChangeEmo 写一次后本就稳定；而个别彩蛋动作
         * 真有表情槽 ColorTimeline（10198 Act_11 → Emo_09_X，抽样 8 角色唯一一处），
         * 钉 alpha 会压掉动画自己的淡变。只保护当前表情组、不碰 A=0 的其它槽，
         * 避免影响皮肤/差分/马赛克的正常显隐。 */
        readonly Dictionary<SkeletonAnimation, Dictionary<int, string>> emoGuard =
            new Dictionary<SkeletonAnimation, Dictionary<int, string>>();
        readonly HashSet<SkeletonAnimation> emoGuardHooked = new HashSet<SkeletonAnimation>();

        // 游戏 UI 像素（GConst.UI_HEIGHT=2688，dump.cs 实测常量）→ 播放器 UI 单位（1600）
        public const float UiK = 1600f / 2688f;

        public CgActors(CgStage stage, Transform uiRoot)
        {
            this.stage = stage;
            // mActorParentTrans：UI 空间、2688→1600 桥接缩放、压到对白之下
            var go = new GameObject("mActorParentTrans") { layer = CgStage.LayerUi };
            actorParent = go.transform;
            actorParent.SetParent(uiRoot, false);
            actorParent.localPosition = Vector3.zero;
            actorParent.localScale = new Vector3(UiK, UiK, 1f);
            actorParent.SetSiblingIndex(0);
        }

        // ---------------------------------------------------------------- 装载

        public void Load(int[][] actors)
        {
            ReleaseAll();
            list.Clear();
            if (actors == null) return;
            var cbs = new SortedSet<int>();
            foreach (var a in actors) cbs.Add(ResolveCb(a.Length > 0 ? a[0] : 0));
            cbs.Add(0);                        // cb00000_0 = 游戏自带的缺失角色兜底立绘
            EnsureBundles(cbs);
            foreach (var a in actors)
            {
                var actor = new CgActor { charID = a.Length > 0 ? a[0] : 0, cloth = a.Length > 1 ? a[1] : 0 };
                actor.assetName = ResolveAssetName(actor.charID, actor.cloth);
                list.Add(actor);               // 失败也占位（mActorCharAy 数组语义）
                var prefab = LoadPrefab(actor.assetName);
                if (prefab == null)
                {
                    LogFn($"[actor] 缺少 prefab {actor.assetName}（cb{ResolveCb(actor.charID):D5} 不在本地；真值此时走 RMS 装载失败）");
                    continue;
                }
                actor.Root = UnityEngine.Object.Instantiate(prefab);
                actor.Root.name = actor.assetName;
                SetLayer(actor.Root.transform, CgStage.LayerUi);
                actor.transChar = actor.Root.transform;
                actor.transChar.SetParent(actorParent, false);
                // CreateSpineChar 装载真值（2026-11-07 取证，docs §5.9）：
                //   showPos = UI_Avg.POS_ACTOR_HIDER = (2000,0,0)（rodata 0xbe2188，屏右外，
                //   直到 op2 才进场）；showScale = Vector3.one（CreateActor @0x21703a8 读
                //   Vector3.oneVector）。没有按高度归一化这回事——立绘以骨架原生尺寸参与，
                //   旧版在这里做 2400px AABB 校准，系数会留在 transChar 上成为 op17/op2
                //   缩放补间的起点（0.75→args 的可见放大），表现为"角色比游戏小一号"。
                actor.transChar.localPosition = new Vector3(2000f, 0f, 0f);
                actor.transChar.localScale = Vector3.one;
                actor.SAnim = actor.Root.GetComponentInChildren<SkeletonAnimation>(true);
                if (actor.SAnim != null && !actor.SAnim.valid) actor.SAnim.Initialize(true);
                // 双人合并 spine：副骨 = GTwinsSpineCharObj 的 charSkeletonAni_L。
                // 运行时层级（2026-11-28 TwinsBoundsProbe 实测，与静态 dump 一致）：
                //   actor.Root（cb12001_0，名字 = 装载名）
                //     ├ model_10034  <SkeletonAnimation>   ← 主骨（GetComponentInChildren 命中）
                //     ├ model_10035  <SkeletonAnimation>   ← 副骨
                //     ├ Pose / Touch
                // 即 SkeletonAnimation **直接挂在 model_<成员> 上**，其 transform.parent
                // 就是变体根（cb<号>_<cloth>）。⇒ 选取规则 = 与主骨**同一个变体根**下的
                // 另一个 SkeletonAnimation（比 transform.parent，不是 parent.parent ——
                // 2026-11-26 那版比错一层导致永远选不到，日志"双人副骨 = 未找到"）。
                // 同 prefab 的另两个换装变体（_1/_2）不实例化，GetComponentsInChildren
                // 只会看到当前变体的 2 个。
                var allAnims = actor.Root.GetComponentsInChildren<SkeletonAnimation>(true);
                if (allAnims != null && allAnims.Length >= 2 && actor.SAnim != null)
                {
                    var variantRoot = actor.SAnim.transform.parent;   // cb<号>_<cloth>
                    foreach (var sa in allAnims)
                    {
                        if (sa == null || sa == actor.SAnim) continue;
                        if (sa.transform.parent == variantRoot)
                        {
                            actor.SAnimAlt = sa;
                            break;
                        }
                    }
                    if (actor.SAnimAlt != null && !actor.SAnimAlt.valid) actor.SAnimAlt.Initialize(true);
                    LogFn($"[actor] {actor.assetName} 双人副骨 = {actor.SAnimAlt?.transform.parent?.name ?? "未找到"}"
                        + $"（主骨 {actor.SAnim.transform.parent?.name}；allAnims={allAnims.Length}）");
                }
                /* 【2026-12-01】npcID → 骨架表（双人触摸路由的真值入口）。
                 * 命名真值：每个 SkeletonAnimation 直接挂在 `model_<成员ID>` 节点下
                 *（cb12001 实测 model_10034 / model_10035，与 gallery.json spines[].models 同源）。
                 * 主骨也登记进去（它同样叫 model_<charID>，普通角色就是 model_10001 这一层），
                 * 这样调用方拿 actorID 查表命中率 100%；查不到再回退 SAnim。 */
                actor.twinSkel.Clear();
                actor.twinNowEmo.Clear();
                foreach (var sa in allAnims)
                {
                    if (sa == null) continue;
                    // 命名真值实测：SkeletonAnimation 组件就挂在 `model_<成员ID>` 这个 GameObject 上
                    //（其 transform.parent 是变体根 cb12001_0，所以必须读自己的名字，不能读 parent）
                    string gn = sa.gameObject.name;
                    if (!gn.StartsWith("model_", StringComparison.Ordinal)) continue;
                    if (int.TryParse(gn.Substring(6), out int modelId) && modelId > 0)
                        actor.twinSkel[modelId] = sa;
                }
                /* 【眼睛消失的真根因 2026-11-13】cb prefab 的 SkeletonAnimation._animationName 是
                 * "Idle"，Initialize(true) 会立刻起播它。而 cb 的 Idle 带 AttachmentTimeline，
                 * 关键帧对 Emo_01..N 全是 null → 每帧 state.Apply 把表情槽的附件摘成 null。
                 * op3 ChangeEmo 只写 Slot.A（真值 @0x2860868 也从不 SetAttachment），
                 * 于是我们刚装的附件活不过一帧：A=1 但 Attachment=null → 整张脸空白（眼睛消失）。
                 * 真值 GSpineMgr.CreateSpineChar @0x2865D34 在建表情字典**之前**就
                 * GSpineCharObj.PlayIdle(0,false) → SetAnimation(0, "AVG_Idle", loop:true)；
                 * AVG_Idle 没有那条 AttachmentTimeline（281 个 cb 里只有 9 个碰 Emo 槽，
                 * 且 3 个也是全 null，属数据本身），所以表情槽的附件能稳定保留。 */
                PlayAvgIdleAtLoad(actor);
                // GSpineCharObj.transModel（+0x68）：op32 Turn 的 set_localEulerAngles 落点。
                // cb prefab 里是 SkeletonAnimation 所在的子节点；找不到就回退骨架节点本身。
                actor.transModel = FindDeep(actor.Root.transform, "transModel")
                                   ?? (actor.SAnim != null ? actor.SAnim.transform : actor.transChar);
                // 真值装载期建表情槽表 + 隐藏非默认表情（见 BuildEmoMaps/HideNonDefaultEmo）
                BuildEmoMaps(actor);
                HideNonDefaultEmo(actor);
                actor.Root.SetActive(false);   // CreateActor 只创建不 Show（显隐归 op2）
                actor.visible = false;
                LogFn($"[actor] 装载 {actor.assetName}（charID={actor.charID} cloth={actor.cloth}）sanim={actor.SAnim != null}");
                // cb 也可能同名多版（各 cloth/平台变体独立打包）——分页目录按装载名
                // （cb10095_0）优先查 alpha_png/<装载名>/<tex>.png，再回退平铺。
                // 每立绘各跑一次：分页目录不同；登记集/跳过条件保证重复调用幂等。
                // 只扫本角色 prefab 的 renderer 子树（旧实现用 actor.assetName 当 pageDir
                // 做全局 FindObjectsOfTypeAll 扫描，会让预载的 CG 页材质被 cb 名抢先登记，
                // 是跨页贴图污染的放大因素；见 CgPage.FixAllMaterialsInPlace(Renderer[])）。
                CgPage.FixAllMaterialsInPlace(stage, actor.Root.GetComponentsInChildren<Renderer>(true),
                    LogFn, actor.assetName);
                /* 【D24 二次修】cb prefab 一样预配置了 Mosaic 槽位材质覆盖
                 * （SkeletonRendererCustomMaterials: Mosaic_Vagina→M_SpineChar_Mosaic，纯黑
                 * 128×128；皮肤 Lv3 会装上马赛克网格）。游戏里这套由 CgMosaicFlag 控制
                 * （默认关），播放器与 CG 页同款语义：移除槽位覆盖，回落图集默认材质。
                 * 初始化时（Initialize(true)）OnEnable 已跑过一次，此处兜住装载期；显示期
                 * 的重新灌回在 Show()/op2 里再兜。 */
                if (actor.SAnim != null) CgPage.ReapplyCensorStrip(actor.SAnim, stage, LogFn, actor.assetName);
                /* 【2026-11-28 副骨补齐】双人条目的副骨此前只被 Initialize + 起播 AVG_Idle，
                 * 装载期三件套只跑了主骨 → 真机 bug：
                 *   bug 1  cb12001 蓝色妹妹（副骨 model_10035）眉毛多套同时可见 —— 表情槽里
                 *          所有附件按 setup 默认可见性出现，HideNonDefaultEmo 没跑；
                 *   bug 2  cb12014 左侧兔姬（副骨 model_10122）阴部显示马赛克 —— cb prefab 的
                 *          SkeletonRendererCustomMaterials（Mosaic_Vagina→M_SpineChar_Mosaic）
                 *          只对主骨清过，副骨骨架的覆盖原样生效。
                 * 顺序与主骨一致：BuildEmoMaps → HideNonDefaultEmo → ReapplyCensorStrip，全部
                 * 幂等、只写 A / 摘覆盖，不动附件名与槽位表。槽位表落副骨专用字段
                 *（altEmoSlot/altBlushSlot/altEmoExtra，见 CgActor 注释）。运行期 op3/op4 只
                 * 作用于主骨；**op19 的 SetCharSkin 两副骨都写**（GTwinsSpineCharObj.SetSkin
                 * @0x28631F4 是主/副骨各一遍，鉴赏页衣架/暴露度同此路径）。
                 * 换装/换角色的重建走 CgCharaViewerUi.ShowCharWork/ChangeClothWork 的
                 * actors.Load 全量重装（内部 ReleaseAll 销毁旧实例），本段随之原样重跑，副骨
                 * 无需独立重建路径；显示期的 OnEnable 重新灌回由 PlaceAndShow/SetVisible/
                 * ProbeShow 的 ReapplyCensorStripAll 同步兜住（同 D24 二次修的幂等口径）。 */
                if (actor.SAnimAlt != null)
                {
                    BuildEmoMapsInto(actor.SAnimAlt, actor.altEmoSlot, actor.altBlushSlot, actor.altEmoExtra,
                                     actor.assetName, "副骨");
                    HideNonDefaultEmoInto(actor.SAnimAlt, actor.altEmoSlot, actor.altBlushSlot, actor.altEmoExtra);
                    CgPage.ReapplyCensorStrip(actor.SAnimAlt, stage, LogFn, actor.assetName);
                }
            }
            LogFn($"[actor] mActorCharAy={list.Count}");
        }

        public void ReleaseAll()
        {
            ClearEmoGuards();                 // 先退订 UpdateComplete（对象销毁后事件不可用）
            foreach (var a in list)
                if (a.Root != null) UnityEngine.Object.DestroyImmediate(a.Root);
            list.Clear();
            parentMover = null; parentScaler = null;
            if (actorParent != null)
            {
                actorParent.localPosition = Vector3.zero;
                actorParent.localScale = new Vector3(UiK, UiK, 1f);
            }
        }

        // GetBigSpineChar 的名字解析：charID→cb 编号 + 存在性回退。
        //
        // 【2026-11-29 修】旧实现 `charId >= 50000 ? charId - 40000 : charId` 是"NPC 号 →
        // 角色号"的单向映射（CG 剧本里 50002/50003 这类演出用的 NPC 号要落到 cb10002/
        // cb10003）。但 5xxxx 号段**也有自己的 cb 包**——角色鉴赏分类页的 4 个敌人/装置
        // （cb59128 千鹤 / cb59148 小巴 / cb59192 沃沃 / cb59286 魔导装置核心）bundle 名
        // 就是 cb5xxxx，被减成 19xxx 后必然找不到 → 一律回退 cb00000_0 占位立绘
        // （黑恶魔 + Lost Image 卡，1 槽 73 顶点）。这就是用户报的"魔导装置核心等 4 个
        // 占位的 spine 资源缺失"：资源在包里，是被解析规则算错了号。
        // 现在按"精确包优先、-40000 兜底"两层判定，存在性用 bundle 索引静态查
        //（ActorBundleFileFor 只查表不加载，零 IO 代价）。
        int ResolveCb(int charId)
        {
            if (charId <= 0) return 0;
            var d = stage != null ? stage.Data : null;
            if (d != null && d.ActorBundleFileFor(charId) != null) return charId;
            if (charId >= 50000 && d != null && d.ActorBundleFileFor(charId - 40000) != null)
                return charId - 40000;
            return charId >= 50000 ? charId - 40000 : charId;   // 数据缺包时保持旧口径（日志照旧报缺）
        }

        string ResolveAssetName(int charId, int cloth)
        {
            int cb = ResolveCb(charId);
            var n = TryResolve(cb, cloth);
            if (n != null) return n;
            // 容器包：bundle 号与 prefab 号不同（gallery.spines[].innerCb）。真值例：cb21771
            // 包里只有 cb21711_0（丽日倩影　伊布利斯，简易换装容器）。旧实现直接落 cb00000
            // 占位立绘 → 用户报"未归类里丽日倩影缺 spine"。这里按"包内 +_<cloth> 的唯一一个"
            // 兜底；多于一个候选仍判不可判定（不猜）。
            n = TryResolveInner(cb, cloth);
            if (n != null)
            {
                LogFn($"[actor] cb{cb:D5} 无本号 prefab → 用包内唯一变体 {n}（bundle 号≠prefab 号）");
                return n;
            }
            // 真值回退：Format(BIG_SPINE_CHAR_NAME, 0, 0) = cb00000_0（游戏自带的"缺失角色"
            // 占位立绘：黑恶魔 + 脸上 Lost Image 卡）。数据缺 cb 时不是渲染 bug，是没导出 ——
            // 明确提示补哪个（2026-11-04：用户把这张占位图当成"spine 图层缺失"来报）。
            LogFn($"[actor] cb{ResolveCb(charId):D5} 不在本地 → cb00000_0 兜底立绘"
                + $"（charID={charId} cloth={cloth}；补导：python work/tools/export_unity.py --cgs cg<该剧本的页面>）");
            return $"cb{0:D5}_{0}";
        }

        string TryResolve(int cbNum, int cloth)
        {
            // 本地 bundle 里有这个 cb 编号才用（IsAssetExists 的等价判断）
            if (!BundleHasPrefab($"cb{cbNum:D5}_{cloth}")) return null;
            return $"cb{cbNum:D5}_{cloth}";
        }

        /// <summary>包内唯一变体：cb<cbNum> 这个 bundle 里，以 _<cloth> 结尾的 cb*_* prefab 恰好一个时返回它。</summary>
        string TryResolveInner(int cbNum, int cloth)
        {
            if (!prefabsByCb.TryGetValue(cbNum, out var names)) return null;
            string suffix = "_" + cloth;
            string hit = null;
            foreach (var nm in names)
            {
                if (!nm.EndsWith(suffix, StringComparison.Ordinal)) continue;
                if (hit != null) return null;      // 多候选 = 不可判定
                hit = nm;
            }
            return hit;
        }

        bool BundleHasPrefab(string name)
        {
            return assetPathByName.ContainsKey(name.ToLowerInvariant());
        }

        /// <summary>charID → 实际使用的 cb 编号（2026-11-29 起为"精确包优先 + -40000 兜底"，
        /// 需要 bundle 索引才能判定 → 由 static 改为实例方法；仓库内无其他调用方）。</summary>
        public int FindCbNumber(int charId) => ResolveCb(charId);

        /* ================================================================
         * 2026-11-22 单角色鉴赏页（CgCharaViewerUi）的两个最小公开只读接口 —— 只探测、
         * 不改任何既有 private 装载逻辑。出处：
         *   换装衣架 = UI_ChaInfo/GrpView 的 BtnR1/R2/R3（dump.cs TypeDefIndex 805，
         *     MAX_CLOTH=3），点击切 cb 预制体变体 cb{cb:D5}_{cloth}（cloth=0/1/2）；
         *     同一角色的 3 个变体在同一个 cb bundle（playerdata/bundle_index.json 对账：
         *     253/287 多变体，cb10001 有完整 _0/_1/_2；34 个单变体 cb 全部不在
         *     gallery.json 212 人名单内）。可用性真值 = 该 prefab 名是否可解析
         *     （TryResolve 同款 IsAssetExists 语义）。
         *   暴露度档位 = GSpineCharObj.SetSkin（op19，格式串 "Lv{0}"）；皮肤表对 4 个 cb
         *     （cb10011/10196/10130/10202，TmpSkinProbe）取证为固定 default/Lv1/Lv2/Lv3
         *     → 档位 0..3。AvailableSkins 从当前骨架 SkeletonData.Skins 收集实际存在的
         *     档位（个别变体骨架可能缺档，回放时据此回 0）。
         * ================================================================ */

        /// <summary>该角色是否存在 cloth 变体 prefab（cb{cb:D5}_{cloth}；换装衣架可用性真值）。
        /// 幂等：先 EnsureBundles（已装载直接命中 loadedCbFiles，零额外 IO），再查名字索引。</summary>
        public bool HasClothPrefab(int charId, int cloth)
        {
            int cb = ResolveCb(charId);
            EnsureBundles(new[] { cb });
            return BundleHasPrefab($"cb{cb:D5}_{cloth}");
        }

        /// <summary>该骨架实际存在的暴露度档位（0=default、1..3=Lv1..Lv3，升序）。
        /// actorIdx 越界 / 骨架不可用 = 空表。ExposedList 不实现 IList → 走 Count/Items。</summary>
        public List<int> AvailableSkins(int actorIdx)
        {
            var res = new List<int>();
            var skins = InRange(actorIdx)?.SAnim?.skeleton?.Data?.Skins;
            if (skins == null) return res;
            for (int i = 0; i < skins.Count; i++)
            {
                switch (skins.Items[i]?.Name)
                {
                    case "default": res.Add(0); break;
                    case "Lv1": res.Add(1); break;
                    case "Lv2": res.Add(2); break;
                    case "Lv3": res.Add(3); break;
                }
            }
            res.Sort();
            return res;
        }

        /* ---- 2026-11-28 双人副骨修复的两个只读回归探针（同上：只读不改任何状态）----
         * 消费方 = CgCharaViewerUi 的冒烟只读钩子（SpineAltEmoHiddenCount 等）→
         * CgCharaViewerSmoke §21e 的 cat-twins-alt-emo-hidden / cat-twins-alt-no-mosaic。 */

        /// <summary>副骨非默认表情/腮红槽统计 (hidden, total)：altEmoSlot/altBlushSlot/altEmoExtra
        /// 里键≠0 的槽中 Slot.A==0 的个数与总数。2026-11-28 副骨 HideNonDefaultEmoInto 的回归探针
        /// ——修复前 hidden&lt;total（cb12001 副骨眉毛多套同时可见），修复后 hidden==total；
        /// 非双人 / 副骨未装载 = (0,0)。actorIdx 走 op 同款 -10 归一（鉴赏页传 10）。</summary>
        public (int hidden, int total) AltEmoHiddenStats(int actorIdx)
        {
            var a = InRange(actorIdx);
            var sa = a?.SAnimAlt;
            if (sa?.skeleton == null) return (0, 0);
            var slots = sa.skeleton.Slots;
            int hidden = 0, total = 0;
            void Tally(System.Collections.Generic.KeyValuePair<int, int> kv)
            {
                if (kv.Key == 0) return;               // 表情 0 = 默认可见组，不计入
                total++;
                if (slots.Items[kv.Value].A <= 0f) hidden++;
            }
            foreach (var kv in a.altEmoSlot) Tally(kv);
            foreach (var kv in a.altBlushSlot) Tally(kv);
            foreach (var kv in a.altEmoExtra)
            {
                if (kv.Key == 0) continue;
                foreach (var k in kv.Value)
                {
                    total++;
                    if (slots.Items[k].A <= 0f) hidden++;
                }
            }
            return (hidden, total);
        }

        /// <summary>副骨残留的 **渲染有效** censor/mosaic 覆盖计数（2026-11-28 副骨
        /// ReapplyCensorStrip 的回归探针，cb12014 副骨阴部马赛克）：CustomMaterialOverride 里的
        /// censor 材质 + CustomSlotMaterials 里**槽上有在位附件**的 censor 材质 + 名字含
        /// mosaic/censor 的仍在位附件。修复后应为 0；非双人 / 副骨未装载 = 0。
        /// 注意"槽上有在位附件"限定：装载期清附件后，actor.Root 重新激活时 OnEnable 会把
        /// M_SpineChar_Mosaic 灌回空槽（D24 已知机制，同主骨）——空槽无像素、不可见，不计入，
        /// 否则鉴赏页 SetActive(true) 之后的断言永远误报。</summary>
        public int AltCensorResidueCount(int actorIdx)
        {
            var sa = InRange(actorIdx)?.SAnimAlt;
            if (sa?.skeleton == null) return 0;
            int n = 0;
            foreach (var kv in sa.CustomSlotMaterials)
                if (kv.Value != null && CgPage.IsCensorMaterial(kv.Value)
                    && kv.Key != null && kv.Key.Attachment != null) n++;
            foreach (var kv in sa.CustomMaterialOverride)
                if (kv.Value != null && CgPage.IsCensorMaterial(kv.Value)) n++;
            foreach (var s in sa.skeleton.Slots)
            {
                var an = s.Attachment?.Name;
                if (an == null) continue;
                if (an.IndexOf("mosaic", StringComparison.OrdinalIgnoreCase) >= 0
                    || an.IndexOf("censor", StringComparison.OrdinalIgnoreCase) >= 0) n++;
            }
            return n;
        }

        // 只装载 cbNums 里列出的 cb bundle（本剧本 actorAy + 兜底 cb00000）
        void EnsureBundles(IEnumerable<int> cbNums)
        {
            foreach (var cb in cbNums)
            {
                var f = stage.Data.ActorBundleFileFor(cb);
                if (f == null)
                {
                    LogFn($"[actor] cb{cb:D5} 不在本地数据（回退 cb00000_0 兜底立绘）");
                    continue;
                }
                if (!loadedCbFiles.Add(f)) continue;
                try
                {
                    var path = stage.Data.BundlePath(f);
                    // 进程级缓存（CgStage.SharedBundles）：Unity 同进程内同一内容的 bundle
                    // 只能 LoadFromMemory 一次，多剧本批跑会话 2+ 不复用就全挂（2026-11-04）。
                    if (!CgStage.SharedBundles.TryGetValue(path, out var ab) || !ab)
                    {
                        var bytes = File.ReadAllBytes(path);
                        if (bytes.Length > 8 && bytes[1] == 'U' && System.Text.Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS")
                        {
                            var b2 = new byte[bytes.Length - 1];
                            Buffer.BlockCopy(bytes, 1, b2, 0, b2.Length);
                            bytes = b2;            // 资源解密：1 字节前缀
                        }
                        ab = CgStage.LoadBundleShared(path, bytes);
                        if (ab == null) { LogFn($"[actor] bundle 加载失败 {f}"); continue; }
                    }
                    bundles.Add(ab);
                    var ownNames = new List<string>();
                    foreach (var an in ab.GetAllAssetNames())
                    {
                        var nm = Path.GetFileNameWithoutExtension(an).ToLowerInvariant();
                        if (!assetPathByName.ContainsKey(nm))
                        {
                            assetPathByName[nm] = an;
                            bundleOfAsset[nm] = ab;
                        }
                        if (nm.Length > 2 && nm[0] == 'c' && nm[1] == 'b' && nm.IndexOf('_') > 0)
                            ownNames.Add(nm);
                    }
                    if (ownNames.Count > 0) prefabsByCb[cb] = ownNames;
                }
                catch (Exception ex) { LogFn($"[actor] bundle 异常 {f}: {ex.Message}"); }
            }
            LogFn($"[actor] 角色 bundle {bundles.Count} 个，prefab 名: {string.Join(",", SortedPrefabNames())}");
        }

        List<string> SortedPrefabNames()
        {
            var names = new List<string>(assetPathByName.Keys);
            names.Sort();
            return names;
        }

        GameObject LoadPrefab(string name)
        {
            var key = name.ToLowerInvariant();
            if (!assetPathByName.TryGetValue(key, out var path)) return null;
            return bundleOfAsset[key].LoadAsset<GameObject>(path);
        }

        static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        static Transform FindDeep(Transform t, string name)
        {
            if (t == null) return null;
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var r = FindDeep(t.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }

        // "Emo_003" / "Blush_02" / "Slot_07" 的数字后缀（前缀由调用方匹配）
        static int TrailingInt(string name)
        {
            int i = name.Length;
            while (i > 0 && (name[i - 1] < '0' || name[i - 1] > '9')) i--;
            int j = i;
            while (j > 0 && name[j - 1] >= '0' && name[j - 1] <= '9') j--;
            return int.TryParse(name.Substring(j, i - j), out int v) ? v : -1;
        }

        /* ================================================================
         * F5b（2026-11-14）3D 空间化音频：当前 CG 页的语音/音效挂点查询。
         *
         * 真值（disasm_spatial/）：
         *   GSpineCGObj.transVoiceAy(0x70) = TCG3DVoice[]{ voiceObj(0x0), voiceTrans(0x8) }，
         *     长度 = max(actorNum,1)，actorNum = mAvgData.actorAy.Length（CreateCgItem @0x21705f8
         *     读 [mAvgData.field_0x20+0x18] 的数组长度传给 CreateSpineCG）。
         *     GSpineMgr.CreateSpineCG @0x2866b30 起：i=1..len 找 soundpos/Voice_{i:D2} 子节点；
         *     找到 → {voiceObj=节点GO, voiceTrans=节点transform}；找不到 → 回退
         *     {voiceObj=cgObj.gObj, voiceTrans=cgObj.transCG}（CG 根，@0x286664b4/0x286664e4
         *     的字段地址存 sp+0x10/sp+8，缺失时 0x2866c00/0x2866c34 解引用取出）。
         *   GSpineCGObj.soundPositionList(0x78) = List<Transform>：CreateSpineCG @0x2866a04 起
         *     i=1..10 找 soundpos/SE_{i:D2}，**只收找到的**（cg00011 实测有 SE_01/SE_02）。
         *   消费端：
         *     Play3DVoice @0x216d3a0 / PlayLoopVoice @0x216bf14 → transVoiceAy[present].voiceTrans
         *       （present = 归一 idx，越界回退 0，见各调用点注释）
         *     GSpineCGObj.OnEvent @0x2865150：posID = GetIdFromName("SE_0N")-1，
         *       CheckIdxInAyRange(soundPositionList,posID) 越界 → 直接 return（不发声）；
         *       命中 → onEventFunc(posID, soundPositionList[posID]) → UI_Avg.OnCgEvent
         *       @0x2170674 → AudioSys.PlaySound_2(id, is3D=1, parent=该 Transform)。
         *
         * 播放器对应物：CG prefab 由 CgPage 实例化（Root GameObject），本类不持有 CG 页，
         * 按名字在当前页 Root 下找 soundpos → Voice_XX/SE_XX（FindDeep 与游戏的
         * FindChildGameObjectByName 同为"按名找后代"）。Probe 可用 NowCgRoot 覆盖页根。 */
        sealed class CgVoiceRig
        {
            public Transform[] voiceAy;          // transVoiceAy 等价（含 transCG 回退，长度>=1）
            public List<Transform> seAy = new List<Transform>();   // soundPositionList 等价
        }

        Transform nowCgRootForProbe;             // 探针覆盖值
        bool nowCgRootOverridden;                // 探针置过 true 后连 null 都尊重（强制"无 CG 页"）
        readonly Dictionary<Transform, CgVoiceRig> voiceRigCache = new Dictionary<Transform, CgVoiceRig>();

        /// <summary>当前 CG 页根（transCG 等价）。生产 = stage.Page.Root；探针可覆盖
        /// （置 null = 强制按"无 CG 页"处理，供退回 2D 的断言用）。</summary>
        public Transform NowCgRoot
        {
            get => nowCgRootOverridden ? nowCgRootForProbe : stage?.Page?.Root?.transform;
            set { nowCgRootForProbe = value; nowCgRootOverridden = true; }
        }

        /// <summary>
        /// 真值 actorNum = 当前剧本 avgdata actors 数（CgRunner ctor 接线：GetScriptExtra(scriptId)）。
        /// transVoiceAy 长度 = max(actorNum, 1)（CreateSpineCG @0x2866aec csinc）。
        /// </summary>
        public Func<int> NowCgActorCountProvider;
        public int NowCgActorCountFallback = 1;

        CgVoiceRig VoiceRig()
        {
            var root = NowCgRoot;
            if (root == null) return null;
            if (voiceRigCache.TryGetValue(root, out var rig) && rig != null)
            {
                // 页根还活着就复用；销毁后（Unity 假 null）按 key 重建
                if (rig.voiceAy != null && rig.voiceAy.Length > 0 && rig.voiceAy[0] != null) return rig;
                voiceRigCache.Remove(root);
            }
            int n = NowCgActorCountProvider != null ? NowCgActorCountProvider() : NowCgActorCountFallback;
            if (n < 1) n = 1;
            rig = new CgVoiceRig { voiceAy = new Transform[n] };
            var soundpos = FindDeep(root, "soundpos");
            for (int i = 1; i <= n; i++)
            {
                // 真值：缺 Voice_XX 节点 → voiceTrans 回退 CG 根（transCG），永不空
                var node = soundpos != null ? FindDeep(soundpos, $"Voice_{i:00}") : null;
                rig.voiceAy[i - 1] = node != null ? node : root;
            }
            for (int i = 1; i <= 10; i++)          // 真值 0x2866ad8 cmp w20,#0xb：i=1..10
            {
                var node = soundpos != null ? FindDeep(soundpos, $"SE_{i:00}") : null;
                if (node != null) rig.seAy.Add(node);
            }
            voiceRigCache[root] = rig;
            return rig;
        }

        /// <summary>
        /// Play3DVoice @0x216d44c 的归一：actorIdx&gt;=10 → -10，&lt;10 保持；
        /// 随后 @0x216d4a0 CheckIdxInAyRange(transVoiceAy, idx)：越界 → actorPresent=0（回退 0 号）。
        /// 真值 len==0 时会走到 0x1fc67c8 抛异常崩游戏——我们 rig 恒有 ≥1 项（transCG 回退），
        /// 与"游戏内 CG 已创建则永不崩"的行为一致。
        /// </summary>
        public int ResolveCgVoicePresent(int actorIdx)
        {
            int idx = actorIdx >= 10 ? actorIdx - 10 : actorIdx;
            var rig = VoiceRig();
            if (rig == null || rig.voiceAy == null || rig.voiceAy.Length == 0) return 0;
            if (idx < 0 || idx >= rig.voiceAy.Length) idx = 0;
            return idx;
        }

        /// <summary>
        /// 归一后的 presentIdx（或 PlayLoopVoice 的槽号）→ 语音挂点 Transform。
        /// 找不到（无 CG 页 / rig 空）→ null，调用方退回 2D。
        /// </summary>
        public Transform ResolveCgVoiceTransform(int presentIdx)
        {
            var rig = VoiceRig();
            if (rig == null || rig.voiceAy == null || rig.voiceAy.Length == 0) return null;
            if (presentIdx < 0 || presentIdx >= rig.voiceAy.Length) presentIdx = 0;
            return rig.voiceAy[presentIdx];
        }

        /// <summary>
        /// CG 事件音效挂点（soundPositionList[posID]）。越界（含无 CG 页 / 没有任何 SE 节点）→ null，
        /// 调用方按真值静默（GSpineCGObj.OnEvent @0x28651f8 越界直接 return）。
        /// </summary>
        public Transform ResolveCgSeTransform(int posID)
        {
            var rig = VoiceRig();
            if (rig == null || posID < 0 || posID >= rig.seAy.Count) return null;
            return rig.seAy[posID];
        }

        // CheckIdxInAyRange 等价：op 的 actorIdx 都要 -10（docs §5.8）
        CgActor InRange(int actorIdx)
        {
            int k = actorIdx - 10;
            if (k < 0 || k >= list.Count) return null;
            return list[k];
        }

        // ---------------------------------------------------------------- op17 / op63 / op66

        // DoCharPosScaleSet @0x216a77c。posX/posY 是游戏 UI 像素原值（不换算）。
        // 返回阻塞毫秒：nextSec>0 → max(nextSec,0.2)s；<=0 → 位移补间时长（补间完推进）。
        public double CharPosScale(int actorIdx, float posX, float posY, float charScale, float moveSec, int ease, float nextSec)
        {
            var a = InRange(actorIdx);
            if (a == null) return -1;                     // CheckIdxInAyRange 不过 = 静默 return
            if (a.transChar == null) { LogFn($"[op17] {a.assetName} 未装载，跳过"); return -1; }
            a.mover = null; a.scaler = null;              // 新补间覆盖（游戏不 Kill，见类注释）
            var from = a.transChar.localPosition;
            var toPos = Vec.Of(posX, posY, 0);
            if (moveSec > 0)
            {
                a.mover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = moveSec * 1000.0,
                    ease = ease, loop = CgLoop.None,
                    from = Vec.Of(from.x, from.y, from.z), to = toPos,
                };
                a.moverTo = toPos;
            }
            else
            {
                a.transChar.localPosition = new Vector3(posX, posY, 0);
            }
            var s0 = a.transChar.localScale;
            var toScale = Vec.Of(charScale, charScale, 1);           // LocalSize2D：等比、z=1
            if (moveSec > 0)
            {
                a.scaler = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = moveSec * 1000.0,
                    ease = ease, loop = CgLoop.None,
                    from = Vec.Of(s0.x, s0.y, s0.z), to = toScale,
                };
                a.scalerTo = toScale;
            }
            else
            {
                a.transChar.localScale = new Vector3(charScale, charScale, 1f);
            }
            LogFn($"[op17] {a.assetName} pos ({from.x:F0},{from.y:F0})->({posX:F0},{posY:F0}) scale→{charScale:F2} "
                  + $"ease={ease} move={moveSec:F3}s next={nextSec:F3}s");
            // GoNextWait(nextCmdTime, immediate:false)：t>0 → max(t,0.2)s；
            // t<=0 → 位移补间完回调推进（b__205_0）。缩放并行、不参与计时。
            return nextSec > 0 ? Math.Max(nextSec, 0.2f) * 1000.0 : Math.Max(0, moveSec) * 1000.0;
        }

        // GSpineCharObj.SetColor @0x28602ec：非说话者 ×0.5、只动 RGB 不动 alpha、写缓存
        void ApplyColor(CgActor a, Color c)
        {
            a.setColor = c;
            if (a.SAnim == null || a.SAnim.skeleton == null) return;
            float dim = a.isNowTalker ? 1f : 0.5f;
            var sk = a.SAnim.skeleton;
            sk.R = c.r * dim;
            sk.G = c.g * dim;
            sk.B = c.b * dim;
            // alpha 不动（FadeAlpha 的职责）
        }

        // GColor.GetColorFromBGR @0x2792678（真值）：r=v&0xff、g=(v>>8)&0xff、b=(v>>16)&0xff、a=1
        // —— 函数名叫 BGR，实际 **R 在低字节**（int = R | G<<8 | B<<16）。web 播放器旧实现
        //    按 r=高字节解析，灰色值碰巧无差、57/1882 个非回文颜色会 R/B 互换（docs D18）。
        public static Color ColorFromBGR(int v)
        {
            uint u = (uint)v & 0xffffff;
            return new Color((u & 0xff) / 255f, ((u >> 8) & 0xff) / 255f, ((u >> 16) & 0xff) / 255f, 1f);
        }

        // GColor.GetColorFromBGRA @0x2792768：同上 + a=(v>>24)&0xff
        public static Color ColorFromBGRA(int v)
        {
            uint u = (uint)v;
            return new Color((u & 0xff) / 255f, ((u >> 8) & 0xff) / 255f, ((u >> 16) & 0xff) / 255f, ((u >> 24) & 0xff) / 255f);
        }

        // DoSetActorColor @0x2166eac：GetColorFromBGR(args[1])
        public void SetColor(int actorIdx, int bgr)
        {
            var a = InRange(actorIdx);
            if (a == null) return;                        // 静默（真值 return，不推进）
            var c = ColorFromBGR(bgr);
            ApplyColor(a, c);
            LogFn($"[op63] {a.assetName} color #{(uint)bgr & 0xffffff:x6}（非说话者 ×0.5）");
        }

        // DoSetActorLerpColor @0x2166fac：BGRA 32bit；enable 走 GColor 静态色
        public void SetLerpColor(int actorIdx, int bgra, bool enable)
        {
            var a = InRange(actorIdx);
            if (a == null) return;
            Color c;
            if (enable)
            {
                // GColor 静态 lerp 色 [未取到]（statics+0x280..0x28c）；语料 op66 全量 0 条，
                // 占位中性灰并记日志，等有真值样本再校准。
                c = new Color(0.5f, 0.5f, 0.5f, 1f);
                LogFn($"[op66] {a.assetName} lerp 色 enable=true（GColor 静态值未取到，占位灰）");
            }
            else
            {
                c = ColorFromBGRA(bgra);
                LogFn($"[op66] {a.assetName} color BGRA #{(uint)bgra:x8}");
            }
            ApplyColor(a, c);
        }

        // ---------------------------------------------------------------- op3 / op4 / op18 / op19 / op32 / op56

        /* op3 DoActorEmotion @0x2167134：CheckIdxInAyRange(actorIdx-10) → GSpineCharObj.ChangeEmo(emoID, closeBlush)。
         * ChangeEmo @0x2860868 的精确语义（逐指令核对）：
         *   1) emoSlotIdxDic 不含 emoID → 直接 return，**不改任何槽**（0x2860908-0x2860924）；
         *   2) nowEmoID == emoID → no-op（0x2860944-0x2860968）；
         *   3) 旧组 base/blush/extra 全 A=0（0x2860a08/0x2860ac4/0x2860bc0）；
         *   4) 新组 base A=1（0x2860a34）、blush A = closeBlush?0:1（0x2860b50）、
         *      extra 全部 A=1（0x2860ca8）；
         *   5) nowEmoID = emoID（0x2860d38）。
         * 槽表格式串：Emo_{0:D2} / Blush_{0:D2} / Emo_{i:D2}_{j:D2}（GSpineMgr.CreateSpineChar
         * @0x286578C，dump.cs 11207-11209）；NUMBEROF_EMO = 50。 */
        const int MaxEmoID = 50;

        static bool AllDigits(string s, int start, int len)
        {
            for (int i = start; i < start + len; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        static int Parse2(string s, int start) => (s[start] - '0') * 10 + (s[start + 1] - '0');

        // "Emo_05"（len 6）
        static bool TryParseEmoBase(string n, out int id)
        {
            id = -1;
            if (n == null || n.Length != 6 || !n.StartsWith("Emo_", StringComparison.Ordinal)) return false;
            if (!AllDigits(n, 4, 2)) return false;
            id = Parse2(n, 4);
            return id < MaxEmoID;
        }

        // "Emo_05_02"（len 9）→ 表情 5 的子槽 2
        static bool TryParseEmoExtra(string n, out int id, out int sub)
        {
            id = sub = -1;
            if (n == null || n.Length != 9 || !n.StartsWith("Emo_", StringComparison.Ordinal)
                || n[6] != '_') return false;
            if (!AllDigits(n, 4, 2) || !AllDigits(n, 7, 2)) return false;
            id = Parse2(n, 4); sub = Parse2(n, 7);
            return id < MaxEmoID && sub < MaxEmoID;
        }

        // "Blush_02"（len 8）
        static bool TryParseBlush(string n, out int id)
        {
            id = -1;
            if (n == null || n.Length != 8 || !n.StartsWith("Blush_", StringComparison.Ordinal)) return false;
            if (!AllDigits(n, 6, 2)) return false;
            id = Parse2(n, 6);
            return id < MaxEmoID;
        }

        /* 主骨入口（2026-11-28 重构为薄包装）：调用点（Load 装载期 / ChangeEmo 惰性重建）
         * 行为与旧实现逐字节一致——字典先清后查、日志原文不变、nowEmoID 归零时机不变。 */
        void BuildEmoMaps(CgActor a)
        {
            BuildEmoMapsInto(a?.SAnim, a?.emoSlot, a?.blushSlot, a?.emoExtra, a?.assetName ?? "", "");
        }

        void HideNonDefaultEmo(CgActor a)
        {
            if (a?.SAnim?.skeleton == null) return;    // 与旧实现同一短路（nowEmoID 不动）
            HideNonDefaultEmoInto(a.SAnim, a.emoSlot, a.blushSlot, a.emoExtra);
            a.nowEmoID = 0;
            /* 【2026-12-02 实机反馈 #2 续】装载期就把「默认表情组（emo 0）」挂上守卫：
             * 部分骨架（10057 煌星 妲丝艾菲娜）的 AVG_Idle 带 Emo_ 槽的 AttachmentTimeline，
             * 关键帧前半段是 null → 进页面后到动画后段之前，脸上根本没有表情。
             * 真值 GSpineMgr.CreateSpineChar 在 PlayIdle 之后才建表情字典、随后每帧按字典
             * 装附件，所以那一帧之前的空白在游戏里不存在。这里等价：先记下可见槽 → 每帧装回。 */
            RebuildEmoGuard(a.SAnim);
        }

        /* 2026-11-28 参数化核心：目标骨架 + 目标槽位表（主骨 emoSlot/blushSlot/emoExtra，
         * 副骨 altEmoSlot/altBlushSlot/altEmoExtra）。建表/解析逻辑与旧 BuildEmoMaps 一字不变。
         * tag 仅用于日志区分（主骨传 "" → 日志原文与旧版逐字节一致；副骨传 "副骨"）。 */
        void BuildEmoMapsInto(SkeletonAnimation sa, Dictionary<int, int> emoSlot,
                              Dictionary<int, int> blushSlot, Dictionary<int, List<int>> emoExtra,
                              string logName, string tag)
        {
            emoSlot.Clear(); blushSlot.Clear(); emoExtra.Clear();
            if (sa?.skeleton == null) return;
            var slots = sa.skeleton.Slots;
            for (int i = 0; i < slots.Count; i++)
            {
                var nm = slots.Items[i].Data.Name ?? "";
                if (TryParseEmoExtra(nm, out int ei, out int _))
                {
                    if (!emoExtra.TryGetValue(ei, out var ex)) emoExtra[ei] = ex = new List<int>();
                    ex.Add(i);                       // 槽下标升序 = 真值 List<int> 的遍历序
                }
                else if (TryParseEmoBase(nm, out int eb))
                {
                    if (!emoSlot.ContainsKey(eb)) emoSlot[eb] = i;
                }
                else if (TryParseBlush(nm, out int bb))
                {
                    if (!blushSlot.ContainsKey(bb)) blushSlot[bb] = i;
                }
            }
            int extraCount = 0;
            foreach (var kv in emoExtra) extraCount += kv.Value.Count;
            LogFn($"[actor] {logName} {tag}表情槽表 emo={emoSlot.Count} blush={blushSlot.Count}"
                + $" extra组={emoExtra.Count}（子槽 {extraCount}）");
        }

        /* 装载期等价 GSpineMgr.CreateSpineChar @0x2865f90 的 `if (i != 0) ShowEmo(i,false)`：
         * emoID 1..49 的 base/blush/extra 全部 A=0（只写 A、不摘附件），表情 0 保持默认可见。
         * 2026-11-28 参数化：主/副骨共用（副骨 cb12001 多眉毛 = 漏了这一步）。 */
        void HideNonDefaultEmoInto(SkeletonAnimation sa, Dictionary<int, int> emoSlot,
                                   Dictionary<int, int> blushSlot, Dictionary<int, List<int>> emoExtra)
        {
            if (sa?.skeleton == null) return;
            var slots = sa.skeleton.Slots;
            foreach (var kv in emoSlot) if (kv.Key != 0) slots.Items[kv.Value].A = 0f;
            foreach (var kv in blushSlot) if (kv.Key != 0) slots.Items[kv.Value].A = 0f;
            foreach (var kv in emoExtra)
                if (kv.Key != 0) foreach (var k in kv.Value) slots.Items[k].A = 0f;
        }

        public double ChangeEmo(int actorIdx, int emoID, bool closeBlush)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.skeleton == null) return -1;
            if (a.emoSlot.Count == 0 && a.emoExtra.Count == 0 && a.blushSlot.Count == 0) BuildEmoMaps(a);
            // 1) 字典无此 emoID → 静默 return（旧实现会把所有表情清零）
            if (!a.emoSlot.ContainsKey(emoID))
            {
                LogFn($"[op3] {a.assetName} emo={emoID} 不在 emoSlotIdxDic（真值静默忽略）");
                return 0;
            }
            // 2) 已是当前表情 → no-op
            if (a.nowEmoID == emoID)
            {
                LogFn($"[op3] {a.assetName} emo={emoID} 已是当前表情（no-op）");
                return 0;
            }
            int off = 0, on = 0;
            ApplyEmoGroup(a.SAnim, a.emoSlot, a.blushSlot, a.emoExtra, a.nowEmoID, emoID, closeBlush, ref off, ref on);
            // 5) 记账
            a.nowEmoID = emoID;
            LogFn($"[op3] {a.assetName} emo={emoID} closeBlush={closeBlush} 旧组灭 {off} 新组亮 {on}"
                + (a.emoExtra.TryGetValue(emoID, out var x) ? $"（base 1 + extra {x.Count}）" : "（仅 base）"));
            return 0;   // 真值块尾 b 0x2164844 = ++ 后 return，不阻塞
        }

        /* 槽位算法本体（ChangeEmo 与鉴赏页 EmoteOn 共用，2026-12-01 抽出）：
         * 3) 旧组（base/blush/extra）全 A=0 → 4) 新组 base A=1、blush=closeBlush?0:1、extra 全 1。
         * 目标骨架由调用方给（主骨 / 双人副骨），槽表也随骨给 —— 副骨三表是 altEmoSlot 等。 */
        void ApplyEmoGroup(SkeletonAnimation sa, Dictionary<int, int> emoSlot,
                           Dictionary<int, int> blushSlot, Dictionary<int, List<int>> emoExtra,
                           int oldEmo, int emoID, bool closeBlush, ref int off, ref int on,
                           bool forceReattachBase = false)
        {
            if (sa?.skeleton == null) return;
            var slots = sa.skeleton.Slots;
            // 3) 旧组清零
            if (emoSlot.TryGetValue(oldEmo, out int ob)) { slots.Items[ob].A = 0f; off++; }
            if (blushSlot.TryGetValue(oldEmo, out int obl)) { slots.Items[obl].A = 0f; off++; }
            if (emoExtra.TryGetValue(oldEmo, out var oex))
                foreach (var k in oex) { slots.Items[k].A = 0f; off++; }
            // 4) 新组点亮：base=1、blush=closeBlush?0:1、extra 全 1
            int nb = emoSlot[emoID];
            if (forceReattachBase || slots.Items[nb].Attachment == null) SetupAttachmentOn(sa, nb);
            slots.Items[nb].A = 1f; on++;
            if (blushSlot.TryGetValue(emoID, out int nbl))
            {
                if (slots.Items[nbl].Attachment == null) SetupAttachmentOn(sa, nbl);
                slots.Items[nbl].A = closeBlush ? 0f : 1f; on++;
            }
            if (emoExtra.TryGetValue(emoID, out var nex))
                foreach (var k in nex)
                {
                    if (slots.Items[k].Attachment == null) SetupAttachmentOn(sa, k);
                    slots.Items[k].A = 1f; on++;
                }
            /* 【2026-12-01 实机反馈 #2】记下本组「可见槽」→ 交给 UpdateComplete 守卫。
             * 动作动画的 AttachmentTimeline 会在 Apply 时把附件摘成 null（见字段注释），
             * 守卫在每次 Apply 之后立刻装回，渲染前不存在空白帧。
             * 【2026-12-02 实机反馈 #2 续】守卫内容改成「按 A>0 现扫」+ 名字三选一解析
             * （setup 名 → 槽名 → 当前附件名，且必须能在当前皮肤/默认皮肤里查到）：
             * 10057 的 Emo_02..08 在 skeleton 里 SlotData.AttachmentName 全是 null（附件只在
             * skin 里、名字与槽名一致），旧守卫用 slot.Data.AttachmentName 反查 → null →
             * 每帧把附件又写回 null，表现为"一摸表情就没了"。见 ResolveEmoAttachmentName。 */
            RebuildEmoGuard(sa);
        }

        /// <summary>按「当前可见（A>0）的 Emo_/Blush_ 槽」重建守卫表。装载 / 换肤 / 换表情后都要重跑。</summary>
        public void RefreshEmoGuard(int actorIdx)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim != null) RebuildEmoGuard(a.SAnim);
        }

        void RebuildEmoGuard(SkeletonAnimation sa)
        {
            if (sa?.skeleton == null) return;
            var sk = sa.skeleton;
            var slots = sk.Slots;
            var guard = new Dictionary<int, string>();
            for (int i = 0; i < slots.Count; i++)
            {
                var s = slots.Items[i];
                if (s.A <= 0.01f) continue;                    // 只守可见槽
                string n = s.Data.Name ?? "";
                if (!n.StartsWith("Emo_", StringComparison.Ordinal)
                    && !n.StartsWith("Blush_", StringComparison.Ordinal)) continue;
                string name = ResolveEmoAttachmentName(sk, i);
                if (!string.IsNullOrEmpty(name)) guard[i] = name;
            }
            emoGuard[sa] = guard;
            EnsureEmoGuardHook(sa);
        }

        /* 表情槽的「可解析附件名」：setup 名 → 槽名 → 当前附件名，且必须真能查到附件。
         * 三选一都查不到就返回 null（调用方据此跳过，绝不写 null —— 写 null 正是
         * 10057 表情消失、以及换肤时成片部件消失的元凶）。 */
        string ResolveEmoAttachmentName(Skeleton sk, int slotIndex)
        {
            if (sk?.Slots == null || slotIndex < 0 || slotIndex >= sk.Slots.Count) return null;
            var slot = sk.Slots.Items[slotIndex];
            string setup = slot.Data?.AttachmentName;
            if (!string.IsNullOrEmpty(setup) && sk.GetAttachment(slotIndex, setup) != null) return setup;
            string slotName = slot.Data?.Name;
            if (!string.IsNullOrEmpty(slotName) && sk.GetAttachment(slotIndex, slotName) != null) return slotName;
            var cur = slot.Attachment;
            if (cur != null && !string.IsNullOrEmpty(cur.Name) && sk.GetAttachment(slotIndex, cur.Name) != null)
                return cur.Name;
            return null;
        }

        void EnsureEmoGuardHook(SkeletonAnimation sa)
        {
            if (sa == null || emoGuardHooked.Contains(sa)) return;
            emoGuardHooked.Add(sa);
            sa.UpdateComplete += OnEmoGuardUpdate;
        }

        void OnEmoGuardUpdate(ISkeletonAnimation animated)
        {
            var sa = animated as SkeletonAnimation;
            if (sa != null) RestoreEmoGuard(sa);
        }

        /// <summary>把当前表情组可见槽的附件装回（动作动画 Apply 之后调用）。
        /// 名字解析不到 / 换肤后新皮肤里没有这个名字 → **跳过，不写 null**。</summary>
        void RestoreEmoGuard(SkeletonAnimation sa)
        {
            if (!emoGuard.TryGetValue(sa, out var guard) || guard == null) return;
            var sk = sa.skeleton;
            if (sk == null) return;
            var slots = sk.Slots;
            foreach (var kv in guard)
            {
                int idx = kv.Key;
                if (idx < 0 || idx >= slots.Count) continue;
                string attName = kv.Value;
                if (string.IsNullOrEmpty(attName)) continue;
                /* 只在动画把附件摘成 null 时补回去（不要抢动画自己的选择）：
                 * 有的骨架（10057）AVG_Idle 会把 Emo_00 槽换成别的附件，
                 * 强行写回固定名字反而会盖掉动画表情。 */
                var slot = slots.Items[idx];
                if (slot.Attachment != null) continue;
                var want = sk.GetAttachment(idx, attName);
                if (want == null) continue;           // 换肤后该名字不在了：留给 RebuildEmoGuard 重算
                slot.Attachment = want;
            }
        }

        /// <summary>当前表情组被守卫的槽数（0 = 没装守卫，冒烟用它排除「空转通过」）。</summary>
        public int EmoGuardSlotCount(int actorIdx, int npcID)
        {
            var sa = SkelForActor(actorIdx, npcID);
            if (sa == null) return -1;
            return emoGuard.TryGetValue(sa, out var guard) && guard != null ? guard.Count : 0;
        }

        /// <summary>当前表情组里「可见但附件为空」的槽数（冒烟断言；0 = 表情完好）。</summary>
        public int EmoGuardMissingCount(int actorIdx, int npcID)
        {
            var sa = SkelForActor(actorIdx, npcID);
            if (sa?.skeleton == null) return -1;
            if (!emoGuard.TryGetValue(sa, out var guard) || guard == null) return 0;
            int miss = 0;
            var slots = sa.skeleton.Slots;
            foreach (var kv in guard)
            {
                int idx = kv.Key;
                if (idx < 0 || idx >= slots.Count) continue;
                var slot = slots.Items[idx];
                if (slot.A > 0.5f && slot.Attachment == null) miss++;
            }
            return miss;
        }

        public void ClearEmoGuards()
        {
            foreach (var sa in emoGuardHooked)
                if (sa != null) sa.UpdateComplete -= OnEmoGuardUpdate;
            emoGuardHooked.Clear();
            emoGuard.Clear();
        }

        /* 鉴赏页触摸的表情入口（真值 GTwinsSpineCharObj.ChangeEmo(npcID, emoID) 的路由）：
         * npcID 命中双人副骨 → 用副骨骨与副骨三表；否则走主骨（= 普通角色唯一路径）。
         * 返回 false = 该骨架没有这个 emoID（真值同样静默忽略，只表情不变）。 */
        public bool EmoteOn(int actorIdx, int npcID, int emoID)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.skeleton == null || emoID <= 0) return false;
            var sa = a.SAnim;
            var emo = a.emoSlot;
            var blush = a.blushSlot;
            var extra = a.emoExtra;
            int oldEmo = a.nowEmoID;
            bool alt = npcID > 0 && a.twinSkel.TryGetValue(npcID, out var altSa)
                       && altSa != null && altSa != a.SAnim;
            if (alt)
            {
                sa = a.twinSkel[npcID];
                emo = a.altEmoSlot; blush = a.altBlushSlot; extra = a.altEmoExtra;
                a.twinNowEmo.TryGetValue(npcID, out oldEmo);
            }
            if (emo == null || !emo.ContainsKey(emoID)) return false;
            int off = 0, on = 0;
            ApplyEmoGroup(sa, emo, blush, extra, oldEmo, emoID, false, ref off, ref on);
            if (alt) a.twinNowEmo[npcID] = emoID; else a.nowEmoID = emoID;
            return true;
        }

        /* 【2026-12-02 实机反馈 #2b】触摸结束后回「待机默认表情」。
         * 真值 UI_SpineChar.InteractEnd @0x244a1ac 里有一条容易漏掉的调用：对
         * mSpineObjDic[mInteractingID] 做无参虚调用（`ldr x9,[x8,#0x188]; blr x9`）——
         * 那就是让角色回默认表情；旧实现只把后面两条 talkGrp.SetActive(false) 抄了，
         * 于是触摸后表情一直停在最后一句的 emo 上，回不到待机脸。
         * 默认表情 = emo 0：GSpineCharObj 的 emo 槽附件按「皮肤键 Emo_00」取，
         * 各破衣档位（Lv1/Lv2/Lv3）皮肤里这个键对应的附件对象是不同的脸
         * （10057 实测：Lv1→Emo_01、Lv2→Emo_05、Lv3→Emo_06），所以"不同破衣状态
         * 对应不同待机表情"是皮肤自带的结果，不需要另做映射表。
         * forceReattachBase：换肤后槽里的附件对象还是旧档位的，必须按当前皮肤重取一次。 */
        public void ResetEmoToIdle(int actorIdx, int npcID)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.skeleton == null) return;
            var sa = a.SAnim;
            var emo = a.emoSlot;
            var blush = a.blushSlot;
            var extra = a.emoExtra;
            int oldEmo = a.nowEmoID;
            bool alt = npcID > 0 && a.twinSkel.TryGetValue(npcID, out var altSa)
                       && altSa != null && altSa != a.SAnim;
            if (alt)
            {
                sa = a.twinSkel[npcID];
                emo = a.altEmoSlot; blush = a.altBlushSlot; extra = a.altEmoExtra;
                a.twinNowEmo.TryGetValue(npcID, out oldEmo);
            }
            // 真值 ResetEmo @0x2861088：nowEmoID == 0 → 直接 return
            if (oldEmo == 0) return;
            if (emo == null || !emo.ContainsKey(0)) return;    // 该骨架没有 emo 0（防御）
            int off = 0, on = 0;
            ApplyEmoGroup(sa, emo, blush, extra, oldEmo, 0, false, ref off, ref on, true);
            if (alt) a.twinNowEmo[npcID] = 0; else a.nowEmoID = 0;
            LogFn($"[op3] {(alt ? "副骨" : a.assetName)} 回待机表情 emo=0（旧组灭 {off} 新组亮 {on}）");
        }

        /// <summary>触摸段结束回待机表情（真值 UI_SpineChar.InteractEnd 里对 spine 对象的
        /// 无参虚调用 → GSpineCharObj/GTwinsSpineCharObj.ResetEmo）。双人两副骨各自判断
        /// nowEmoID/nowEmoID_L 是否非 0，分别 ChangeEmo(0)。</summary>
        public void ResetEmoToIdleAll(int actorIdx)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.skeleton == null) return;
            ResetEmoToIdle(actorIdx, 0);                    // 主骨（charidRight）
            if (a.twinSkel.Count == 0) return;
            var npcs = new List<int>(a.twinSkel.Keys);
            foreach (int npc in npcs) ResetEmoToIdle(actorIdx, npc);
        }

        /// <summary>鉴赏页触摸的动作入口：按 npcID 选骨（双人副骨 / 主骨）。
        /// 真值 GTwinsSpineCharObj.PlayAni 的 csel 路由；非双人时恒主骨。</summary>
        public SkeletonAnimation SkelForActor(int actorIdx, int npcID)
        {
            var a = InRange(actorIdx);
            if (a == null) return null;
            if (npcID > 0 && a.twinSkel.TryGetValue(npcID, out var sa) && sa != null) return sa;
            return a.SAnim;
        }

        /* op4 DoActorSpItem @0x2167290 → GSpineCharObj.SetSlot(slotID, isShow, mosaic:false)
         * SetSlot @0x28615cc 先查 otherSlotIdxDic（键为 slotID），再按 show 置 Slot.A / 装 setup 附件。
         * cb 骨架的普通部件槽命名不在已恢复的格式串里，按 Slot_/Item_/Sp_/Other_ 四种前缀匹配。 */
        public double SetSpItem(int actorIdx, int slotID, bool show)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.skeleton == null) return -1;
            var slots = a.SAnim.skeleton.Slots;
            string[] prefixes = { "Slot_", "Item_", "Sp_", "Other_" };
            for (int i = 0; i < slots.Count; i++)
            {
                var s = slots.Items[i];
                var name = s.Data.Name;
                bool match = false;
                foreach (var p in prefixes)
                    if (name.StartsWith(p) && TrailingInt(name) == slotID) { match = true; break; }
                if (!match) continue;
                if (show)
                {
                    // SetSlot @0x28616E8：A=1；Attachment 为空才 SetToSetupAttachment
                    if (s.Attachment == null) SetupAttachment(a, i);
                    s.A = 1f;
                }
                else
                {
                    /* SetSlot hide @0x286170C：A=0 **且 Attachment=null**（尾调 set_Attachment(null)）。
                     * 旧实现只置 A=0：动作动画的 AttachmentTimeline 会把附件重新装回来。
                     * 目标槽都是 Slot_/Item_/Sp_/Other_ 部件（不进表情守卫表），不会被守卫装回。 */
                    s.A = 0f;
                    s.Attachment = null;
                }
                LogFn($"[op4] {a.assetName} slot={slotID}({name}) {(show ? "show" : "hide")}");
                return 0;   // ++ 后 return
            }
            LogFn($"[op4] {a.assetName} 找不到 slotID={slotID} 的部件槽，忽略");
            return 0;
        }

        /* 装载期等价 GSpineMgr.CreateSpineChar @0x2865D34 的 GSpineCharObj.PlayIdle(0,false)。
         * 必须在 Initialize(true)（会起播 prefab 的 "Idle"）之后调用，用 SetAnimation 覆盖 track0。
         * 只选 AVG_Idle：真值 CHAR_IDLE_NAME 就是它；回退 "Idle" 会重新引入
         * AttachmentTimeline 摘表情附件的问题，所以找不到就保持现状并告警。 */
        void PlayAvgIdleAtLoad(CgActor a)
        {
            PlayIdleOn(a, a?.SAnim, "primary");
            if (a?.SAnimAlt != null) PlayIdleOn(a, a.SAnimAlt, "alt(双人副骨)");
        }

        // 双人副骨与主骨同一口径起播 AVG_Idle（否则副骨会停在 prefab 的 Idle —— 那条
        // 带 AttachmentTimeline，会把副骨的表情槽附件摘空；结论同主骨 §2026-11-13）。
        void PlayIdleOn(CgActor a, SkeletonAnimation sa, string tag)
        {
            if (sa?.skeleton?.Data == null) return;
            var data = sa.skeleton.Data;
            var anim = data.FindAnimation("AVG_Idle");
            if (anim == null)
            {
                LogFn($"[actor] {a.assetName} {tag} 无 AVG_Idle（真值 CHAR_IDLE_NAME）；"
                    + "保留 prefab 初始动画，表情附件可能被 Idle 的 AttachmentTimeline 清空");
                return;
            }
            var e = sa.state.SetAnimation(0, anim.Name, true);
            if (e != null) e.MixDuration = 0f;      // 装载期直接落到目标姿势，不要混合过渡
            LogFn($"[actor] {a.assetName} {tag} 装载期起播 {anim.Name}（真值 PlayIdle(0)）");
        }

        /* GSpineCharObj.PlayAni @0x2861350（2026-12-05 逐指令核对）：
         *   ldr x20,[x20,#0x30](charAnimation) → cmp w21,#9 → b.le 0x28613fc
         *   >9  → String.Format("Act_{0:D2}", aniID)
         *   <=9 → CHAR_HIT_NAME = "AVG_Hit"（槽 0x4F4FEE0；含 0 与负值）
         *   → SetAnimation(0, name, loop = isLoop&1, delay 0)。
         * 旧实现 <=9 回退 AVG_Idle/Idle/Idle_02 —— 真值是受击动作 AVG_Hit（语料 op18 aniID<=9
         * 共 788 行：ani=1 占 505、ani=0 占 145），全部被播成了待机。 */
        static string MainAniName(int aniID) => aniID > 9 ? $"Act_{aniID:D2}" : "AVG_Hit";
        /* GSpineCharObj.PlayIdle @0x28610A8：idleID>9 → Act_{0:D2}；<=9 → CHAR_IDLE_NAME = "AVG_Idle"
         * （槽 0x4F32A58）。isAdd → AddAnimation(0, name, loop:true, delay 0)；否则 SetAnimation 直切。 */
        static string IdleAniName(int idleID) => idleID > 9 ? $"Act_{idleID:D2}" : "AVG_Idle";

        /* op18 DoActorPlayAni @0x2167424 → DoActorPlayAni(actorIdx, aniID, idleID)：
         * 【2026-11-20 idleID=0 修复】反汇编 0x21674b0-b4/e0-e4 真值：
         *   bool playMain = (aniID > 0) || (idleID < 1);
         *   playMain → PlayAni(aniID, loop=false) **再无条件** PlayIdle(idleID, isAdd=true)；
         *   否则     → 跳过 PlayAni，只 PlayIdle(idleID, isAdd=false)。
         * 两条路径**都会补循环 idle**（旧实现用 `idleID > 0 ? ... : null` 把 idleID=0 判成"不补"
         * → 主动画播完停末帧，全量 474 条 idleID=0 受影响）。
         * 骨架里没有对应动画名时：真值 SetAnimation 会抛异常，播放器按宽容口径记日志跳过。 */
        public double PlayAni(int actorIdx, int aniID, int idleID)
        {
            var a = InRange(actorIdx);
            if (a?.SAnim?.state == null) return -1;
            bool playMain = aniID > 0 || idleID < 1;
            string mainName = null;
            if (playMain)
            {
                mainName = MainAniName(aniID);
                if (a.SAnim.skeleton.Data.FindAnimation(mainName) == null)
                {
                    LogFn($"[op18] {a.assetName} 缺动画 {mainName}（aniID={aniID}），忽略主动画");
                    mainName = null;
                }
                else
                {
                    var e = a.SAnim.state.SetAnimation(0, mainName, false);
                    if (e != null) e.TimeScale = 1f;
                }
            }
            // 无条件补 idle：idleID=0 → AVG_Idle；playMain 排队、否则直切（loop 恒 true）。
            string iname = IdleAniName(idleID);
            if (a.SAnim.skeleton.Data.FindAnimation(iname) == null) iname = null;
            if (iname != null)
            {
                if (playMain)
                {
                    var ie = a.SAnim.state.AddAnimation(0, iname, true, 0);
                    if (ie != null) ie.MixDuration = 0f;
                }
                else
                {
                    var ie = a.SAnim.state.SetAnimation(0, iname, true);
                    if (ie != null) ie.MixDuration = 0f;
                }
            }
            LogFn($"[op18] {a.assetName} main={(playMain ? mainName ?? "缺" : "-")} idle={(iname ?? "缺")} queue={playMain}");
            return 0;   // ++ 后 return
        }

        /* op19 DoActorSetCharSkin @0x2167560 → GSpineCharObj.SetSkin @0x28614a8：
         * skinID.ToString() → String.Format(格式串, str) → Skeleton.SetSkin(name)。
         * 元数据里角色皮肤格式串是 "Lv{0}"（不是 CG 页的 Face_{0:D2}）；实测 cb 骨架
         * 皮肤表固定为 default/Lv1/Lv2/Lv3（TmpSkinProbe 对 cb10011/10196/10130/10202 取证）。
         * 0 → default；1..3 → Lv1..Lv3。 */
        public double SetCharSkin(int actorIdx, int skinID)
        {
            var a = InRange(actorIdx);
            var sk = a?.SAnim?.skeleton;
            if (sk == null) return -1;
            string[] names = skinID > 0
                ? new[] { $"Lv{skinID}", $"Lv{skinID:D2}", "default" }
                : new[] { "default" };
            foreach (var n in names)
            {
                var skin = sk.Data.FindSkin(n);
                if (skin == null) continue;
                sk.SetSkin(skin);
                for (int i = 0; i < sk.Slots.Count; i++) SetupAttachment(a, i);
                a.SAnim.state.Apply(sk);
                /* 换肤后表情槽的附件名可能变了（如 10057 的 Emo_00 只在 Lv1..3 里）——
                 * 重算守卫，保证当前表情在新皮肤下依然每帧装得回来。 */
                RebuildEmoGuard(a.SAnim);
                // 【B2】换肤（Lv3 会装 Mosaic 网格）生效后统一重跑 censor 清理。
                CgPage.ReapplyCensorStrip(a.SAnim, stage, LogFn, a.assetName);
                /* 【2026-12-04 双人副骨】真值 GTwinsSpineCharObj.SetSkin @0x28631F4 对
                 * charSkeleton_L(+0xF8)/charAnimation_L(+0xF0) 和主骨 (+0x38/+0x30) **各做一遍**
                 * SetSkin + SetSlotAttachmentsToSetupPose + AnimationState.Apply。
                 * 旧实现只打主骨，且注释误以为"op19 不换副骨皮肤"——那条只适用于单角色
                 * GSpineCharObj；双人对象走的是 GTwins 覆写，必须两副骨同 skin。
                 * 装配件/表情守卫/censor 与主骨同一套（换装后副骨 Lv3 也会装马赛克）。 */
                if (a.SAnimAlt != null && a.SAnimAlt != a.SAnim)
                {
                    var alt = a.SAnimAlt;
                    var ask = alt.skeleton;
                    if (ask != null)
                    {
                        var asSkin = ask.Data.FindSkin(n);   // 缺该档 → null = default（同 SetSkin 语义）
                        ask.SetSkin(asSkin);
                        for (int i = 0; i < ask.Slots.Count; i++) SetupAttachmentOn(alt, i);
                        if (alt.state != null) alt.state.Apply(ask);
                        RebuildEmoGuard(alt);
                        CgPage.ReapplyCensorStrip(alt, stage, LogFn, a.assetName + "·副骨");
                        LogFn($"[op19] {a.assetName} alt skin={n}");
                    }
                }
                LogFn($"[op19] {a.assetName} skin={n}");
                return 0;
            }
            LogFn($"[op19] {a.assetName} 缺皮肤 Lv{skinID}，忽略");
            return 0;
        }

        void SetupAttachment(CgActor a, int slotIndex) => SetupAttachmentOn(a.SAnim, slotIndex);

        /// <summary>按目标骨架装回 setup 附件（ChangeEmo / EmoteOn 共用；副骨也能装）。
        /// 【2026-12-02 回退】附件名必须用 **setup 名**（与皮肤无关）：
        /// 上一版优先取「槽当前附件名」，SetCharSkin 换肤后那个名字还是旧皮肤的（如
        /// BodyU_Lv1_1），在新皮肤里查不到 → 写成 null → 破衣/换装时成片部件消失；
        /// 再触发一次时槽已是 null，回落到 setup 名才正常 —— 就是那个"复合 bug"。
        /// 10057 那种 setup 名为 null 的表情槽单独兜底：按槽名去皮肤里找（Emo_05 等）。</summary>
        void SetupAttachmentOn(SkeletonAnimation sa, int slotIndex)
        {
            var sk = sa.skeleton;
            var slot = sk.Slots.Items[slotIndex];
            var att = slot.Data.AttachmentName;
            if (string.IsNullOrEmpty(att))
            {
                string n = slot.Data.Name ?? "";
                if ((n.StartsWith("Emo_", StringComparison.Ordinal)
                     || n.StartsWith("Blush_", StringComparison.Ordinal))
                    && sk.GetAttachment(slotIndex, n) != null)
                    att = n;
            }
            slot.Attachment = string.IsNullOrEmpty(att) ? null : sk.GetAttachment(slotIndex, att);
        }

        /* op32 DoCharScaleSet @0x216acb4（方法名是 ScaleSet，实际落点是
         * Transform.set_localEulerAngles @0x4A59D10）：arg>0 → 180°、否则 0°，
         * 写到 transModel（GSpineCharObj+0x68）的 X/Y 欧拉角，即左右/上下翻转。
         * 块尾 ++ 后递归 DoAvgEvt（立即推进，不阻塞）。 */
        public double Flip(int actorIdx, int flipX, int flipY)
        {
            var a = InRange(actorIdx);
            if (a?.transModel == null) return -1;
            float x = flipY > 0 ? 180f : 0f;   // 寄存器顺序：s0 来自 arg1、s1 来自 arg0
            float y = flipX > 0 ? 180f : 0f;
            a.transModel.localEulerAngles = new Vector3(x, y, 0f);
            LogFn($"[op32] {a.assetName} flip=({flipX},{flipY}) → euler({x:F0},{y:F0},0)");
            return 0;
        }

        /* op56 DoCharRotate @0x216a984：KillRotateTween → mTempV3=(0,0,angle) →
         * 按 setMode 0..4 直接写或补间 transChar.localEulerAngles；尾 GoNextWait(nextCmdTime,true)：
         * next<=0 立即推进，next>0 等 max(next,0.2)s。 */
        public double Rotate(int actorIdx, float angle, int setMode, int ease, float moveSec, float nextSec)
        {
            var a = InRange(actorIdx);
            if (a?.transChar == null) return -1;
            a.rotater = null;
            var to = Vec.Of(0f, 0f, angle);
            if (setMode == 0 || moveSec <= 0)
            {
                a.transChar.localEulerAngles = new Vector3(0f, 0f, angle);
            }
            else
            {
                var from = a.transChar.localEulerAngles;
                /* DoCharRotate 0xc1c146 跳表：mode1 单次；mode2 SetLoops(-1, Restart)；
                 * mode3 SetLoops(-1, Yoyo)；mode4 SetLoops(-1, Incremental)。
                 * 越界 mode 在方法入口 cmp #4; b.hi 直接跳到 GoNextWait，不建补间。 */
                int loop = setMode == 2 ? CgLoop.Restart
                         : setMode == 3 ? CgLoop.Yoyo
                         : setMode == 4 ? CgLoop.Incr
                         : CgLoop.None;
                if (setMode > 4)
                {
                    LogFn($"[op56] mode={setMode} 越界（真值不建补间），保持当前角度");
                    return nextSec > 0 ? Math.Max(nextSec, 0.2f) * 1000.0 : 0;
                }
                a.rotater = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = Math.Max(1, moveSec * 1000.0),
                    ease = ease, loop = loop,
                    from = Vec.Of(from.x, from.y, from.z), to = to,
                };
                a.rotaterTo = to;
            }
            LogFn($"[op56] {a.assetName} rotZ={angle:F1}° mode={setMode} ease={ease} "
                  + $"move={moveSec:F3}s next={nextSec:F3}s");
            return nextSec > 0 ? Math.Max(nextSec, 0.2f) * 1000.0 : 0;
        }

        /* op13 DoActorMovement(int[] praAy) @0x2169fd0：参数槽 = [actorIdx, actKind, praVal, moveTime(ms), nextCmdTime(ms)]。
         * actKind 由 0xc1c142 四路跳表分发（已逐分支反汇编）：
         *  1 → KillActorMover → transChar.localPosition = oriPos → LocalMove_5(oriPos + (0,-0.045,0),
         *      moveTime, mTweenEaseCurveAy[praVal]) → GoNextWait(next, false)
         *  2 → 同上，但目标 = oriPos + (100,0,0)
         *  3 → VibrateEff.SetShakeDuration(moveTime, praVal*GConst.DIV_100(0.01), cb)（一次性震动，回调推进）
         *  4 → VibrateEff.SetVibrateSwitch(praVal*0.01, 0.2, 5) → 立即 ++ 递归，不等待
         * 缺省：moveTime<=0 → 1.0s；next<=0 → 0.2s（0xbe1aac / 0xbe1a38 常量）。
         * mTweenEaseCurveAy 是 UI_Avg prefab 上的 AnimationCurve 数组，运行数据未随 playerdata 导出；
         * 这里用线性 ease 代替（只影响插值节奏，不影响终点与推进时刻）。 */
        public double MoveActor(int actorIdx, int actKind, int praVal, float moveSec, float nextSec)
        {
            var a = InRange(actorIdx);
            if (a == null || a.transChar == null) return -1;
            if (moveSec <= 0) moveSec = 1f;
            if (nextSec <= 0) nextSec = 0.2f;
            float range = praVal * 0.01f;              // GConst.DIV_100
            switch (actKind)
            {
                case 1:
                case 2:
                {
                    a.mover = null;
                    a.shaking = false;
                    var from = Vec.Of(a.oriPos.x, a.oriPos.y, a.oriPos.z);
                    /* DoActorMovement @0x2169FD0（2026-12-05 逐指令核对，表 0xC1C142 基 0x216A1BC）：
                     *   kind1 → 先 SetToOri 回 oriPos，再 LocalMove 到 (ori.x, ori.y - 100.0, ori.z)
                     *           （常量 0xC2C80000 = -100.0f，**不是** -0.045）；
                     *   kind2 → (ori.x + 100.0 [0x42C80000], ori.y, ori.z)。
                     * moveTime<=0 → 1.0s、next<=0 → 0.2s。旧值 -0.045 是按"呼吸"猜的，导致
                     * kind1（语料 4244 行）几乎是原地不动。 */
                    var to = actKind == 1
                        ? Vec.Of(a.oriPos.x, a.oriPos.y - 100f, a.oriPos.z)
                        : Vec.Of(a.oriPos.x + 100f, a.oriPos.y, a.oriPos.z);
                    a.transChar.localPosition = new Vector3(from.x, from.y, from.z);   // 先归位
                    a.mover = new CgTween
                    {
                        t0 = CgCameraFx.ClockMs, dur = Math.Max(1, moveSec * 1000.0),
                        ease = 1, loop = CgLoop.None, from = from, to = to,
                    };
                    a.moverTo = to;
                    LogFn($"[op13] {a.assetName} kind={actKind} oriPos=({from.x:F2},{from.y:F2}) "
                          + $"→({to.x:F2},{to.y:F2}) {moveSec:F3}s");
                    return Math.Max(nextSec, 0.2f) * 1000.0;   // GoNextWait(next,false) 恒 Invoke(max(next,0.2))
                }
                case 3:
                    StartActorShake(a, range, moveSec);       // SetShakeDuration：一次性，回调推进
                    LogFn($"[op13] {a.assetName} kind=3 shake range={range:F2} {moveSec:F3}s");
                    return moveSec * 1000.0;
                case 4:
                    /* SetVibrateSwitch(range, vibTime=0.2, speed=5)：一次性 0.2s 震动，
                     * 结束由 VibrateEff.mTimeDuration 到期停止；外层立即 ++ 递归，不等震动。 */
                    StartActorShake(a, range, 0.2f);
                    LogFn($"[op13] {a.assetName} kind=4 vibrate range={range:F2} 0.2s（立即推进）");
                    return 0;
                default:
                    LogFn($"[op13] {a.assetName} kind={actKind} 不在 1..4，忽略");
                    return 0;
            }
        }

        void StartActorShake(CgActor a, float range, float durSec)
        {
            a.shakeBase = Vec.Of(a.transChar.localPosition.x, a.transChar.localPosition.y, a.transChar.localPosition.z);
            a.shakeRange = Math.Max(0f, range);
            a.shakeT0 = CgCameraFx.ClockMs;
            a.shakeDur = Math.Max(1, durSec * 1000.0);
            a.shakeNextJitter = a.shakeT0;
            a.shaking = true;
        }

        /* op12 mode20 MoveAndScale（docs §5.3）：args[1..4] 是 pos1/pos2（游戏 UI 像素，
         * 不 /100），args[5]/args[6] 是 scale1/scale2（/100），先写 pos1/scale1，
         * 再按 args[7](ease) / args[8](ms) 补间到 pos2/scale2；args[9] 只作推进延迟。
         * 播放器的 mActorParentTrans 带 UiK 桥接，所以位置/缩放都乘 UiK 后写入。 */
        public void MoveAndScale(float x1, float y1, float x2, float y2, float s1, float s2, int ease, float ms)
        {
            if (actorParent == null) return;
            parentMover = null; parentScaler = null;
            actorParent.localPosition = new Vector3(x1 * UiK, y1 * UiK, 0f);
            actorParent.localScale = new Vector3(s1 * UiK, s1 * UiK, 1f);
            var toPos = Vec.Of(x2 * UiK, y2 * UiK, 0f);
            var toScale = Vec.Of(s2 * UiK, s2 * UiK, 1f);
            if (ms > 0)
            {
                parentMover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = ms, ease = ease, loop = CgLoop.None,
                    from = Vec.Of(x1 * UiK, y1 * UiK, 0f), to = toPos,
                };
                parentMoverTo = toPos;
                parentScaler = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = ms, ease = ease, loop = CgLoop.None,
                    from = Vec.Of(s1 * UiK, s1 * UiK, 1f), to = toScale,
                };
                parentScalerTo = toScale;
            }
            else
            {
                actorParent.localPosition = new Vector3(toPos.x, toPos.y, toPos.z);
                actorParent.localScale = new Vector3(toScale.x, toScale.y, toScale.z);
            }
            LogFn($"[op12:20] mActorParentTrans ({x1:F0},{y1:F0})→({x2:F0},{y2:F0}) "
                  + $"scale {s1:F2}→{s2:F2} / {ms:F0}ms ease={ease}");
        }

        // ---------------------------------------------------------------- 说话者变暗（2026-11-07 补）

        // UI_Avg.DoTalk 的 SetTalkState 双循环（真值，docs §9.1 的名字解析之后同步执行）：
        //   actor 说话（actorIdx>9）→ LOOP2 @0x21653b0：for i: SetTalkState(actor[i], i == actorIdx-10)
        //     —— 说话者保持原色，其余 ×0.5；
        //   非 actor 说话（actorIdx≤9，纯旁白/具名旁白）→ LOOP1 @0x2165040：
        //     SetTalkState(actor[i], actorIdx == 4) —— actorIdx==4 是「全员恢复原色」哨兵
        //     （跳转表 0xc1c0e6：0/4 走无名标签块），其余旁白全员 ×0.5；
        //   两条循环都有 mIsCgMode 门（0x2165038 / 0x2165194）：CG 模式整段跳过，状态保持。
        // GSpineCharObj.SetTalkState @0x2860200 = isNowTalker 置位 + SetColor_2（用 oriColor
        // 重应用；ctor @0x285fd28 把 oriColor 初始化为白色 → 新装载的立绘默认 ×0.5 暗态，
        // 直到它自己成为说话者）。
        public void SetTalkState(int speakerActorIdx, bool cgMode)
        {
            if (cgMode) return;                           // mIsCgMode 门：CG 模式不动状态
            for (int i = 0; i < list.Count; i++)
            {
                var a = list[i];
                if (a?.SAnim?.skeleton == null) continue; // SetColor_2 对 null charSkeleton 直接 return
                bool talker = speakerActorIdx > 9 ? (i == speakerActorIdx - 10) : (speakerActorIdx == 4);
                bool changed = a.isNowTalker != talker;
                a.isNowTalker = talker;
                ApplyColor(a, a.setColor);                // SetColor_2 **无条件重应用**（基色 × (talker?1:0.5)，
                                                          // alpha 不动）——首句 DoTalk 由此把全员压暗
                if (changed) LogFn($"[talk] {a.assetName} isNowTalker={talker}（speaker=actorIdx {speakerActorIdx}）");
            }
        }

        // ---------------------------------------------------------------- 显隐 / 每帧

        // ---------------------------------------------------------------- op2 DoShowActor

        // 位置预设（mActorPosAy [实测 2026-11-07]）：UI_Avg prefab 的 GrpCharacter 下
        // PosLeft/PosMiddle/PosRight 节点 anchoredPosition = (-400,0)/(0,0)/(400,0)
        // （uis bundle 序列化真值；语料 op17 终点 (6,0)≈PosMiddle 佐证）。
        // 滑入/滑出锚（UI_Avg.POS_ACTOR_HIDER/HIDEL [实测]）：(±2000, 0, 0)（cctor rodata
        // 0xbe2188 / 0xbe2708）；kind3/4 的滑入起点经 SetPosScale(POS_ACTOR_HIDER) 把 y 一并
        // 复位为 0。kind9 HideToD 的落点 = 当前位置 y 减 UI_HEIGHT = 2688（DoShowActor
        // @0x2166214 块内常量 0xC2580000，2026-12-05 核对），缺省时长 0.4s（0xBE19E4）。
        public static readonly (float x, float y)[] PosPresets = { (-400f, 0f), (0f, 0f), (400f, 0f) };
        public const float OffscreenX = 2000f, DropHeight = 2688f;

        // DoShowActor @0x2166214（docs §5.9；2026-12-05 按半字跳表 0xC1C0F0 逐块重核）。
        // ECharShowKind：None0 Show1 Hide2 RtoLShow3 LtoRShow4 HideToR5 HideToL6 FadeIn7 FadeOut8 HideToD9。
        // actionSec/nextSec 单位秒（op 块已 /1000）。
        // 返回阻塞 ms：nextSec>0 且 !isGoNext → nextSec*1000（DelayedCall 推进）；否则 0（立即）。
        public double ShowActor(int actorIdx, int kind, int posIdx, float scaleX, float actionSec, float nextSec, bool isGoNext)
        {
            var a = InRange(actorIdx);
            if (a == null || a.transChar == null) return -1;   // CheckIdxInAyRange 静默
            if (posIdx < 0 || posIdx >= PosPresets.Length)
            {
                LogFn($"[op2] posIdx={posIdx} 超出预设表（语料只用 0..2），按 0 处理");
                posIdx = 0;
            }
            var (px, py) = PosPresets[posIdx];
            // actionSecond：kind1 强制 0.2（0x21663a4 块的 fcsel s8, 0.2, arg，常量 0xbe1a38）；
            // 其余 >0 取 arg，<=0 缺省：kind9 0.4（0xBE19E4）、其它 1.0（0x21649c4）
            float dur = kind == 1 ? 0.2f
                      : actionSec > 0 ? actionSec
                      : kind == 9 ? 0.4f : 1.0f;
            a.mover = null; a.scaler = null; a.fader = null; a.pendingHide = false;
            var cur = a.transChar.localPosition;
            Vec slideFrom = Vec.Of(cur.x, cur.y, 0), slideTo = Vec.Of(px, py, 0);

            switch (kind)
            {
                case 1: // Show：SetPosScale + Show + FadeAlpha(0→1, 0.2s 固定)
                case 7: // FadeIn：同块；fade 时长取 actionSec（缺省 1.0）
                    PlaceAndShow(a, px, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    break;
                case 2: // Hide：SetGobjActive(false)，无补间（0x21664f0 块）
                    a.Root.SetActive(false);
                    a.visible = false;
                    break;
                /* kind3/4（0x21666xx）：SetPosScale(POS_ACTOR_HIDER/HIDEL) → 记 oriPos=入参位置
                 * → Show() → **set_Alpha(1.0) 直设（没有 FadeAlpha 补间）** → LocalMove 到入参位置。
                 * 旧实现叠了 0→1 淡入：角色从半透明滑入，与游戏"整幅实体滑入"不符。 */
                case 3: // RtoLShow：SetPosScale(POS_ACTOR_HIDER=(2000,0)) → y 复位 0，从屏右滑入
                    PlaceAndShow(a, OffscreenX, 0f, scaleX, Vec.Of(px, py, 0));
                    if (a.SAnim != null && a.SAnim.skeleton != null) a.SAnim.skeleton.A = 1f;
                    slideFrom = Vec.Of(OffscreenX, 0f, 0);
                    break;
                case 4: // LtoRShow：同上，起点 = POS_ACTOR_HIDEL=(-2000,0)
                    PlaceAndShow(a, -OffscreenX, 0f, scaleX, Vec.Of(px, py, 0));
                    if (a.SAnim != null && a.SAnim.skeleton != null) a.SAnim.skeleton.A = 1f;
                    slideFrom = Vec.Of(-OffscreenX, 0f, 0);
                    break;
                /* kind5/6：LocalMove(当前位置 → POS_ACTOR_HIDER/HIDEL=(±2000,0,0))，回调 Hide；
                 **不改 alpha**（旧实现叠了淡出）。落点 y=0 不是当前 y。 */
                case 5: // HideToR：滑向屏右锚点，到位后 Hide（无淡出）
                case 6: // HideToL：滑向屏左锚点
                {
                    float sx = kind == 5 ? OffscreenX : -OffscreenX;
                    slideFrom = Vec.Of(cur.x, cur.y, 0);
                    slideTo = Vec.Of(sx, 0f, 0);
                    a.pendingHide = true;
                    break;
                }
                case 8: // FadeOut：原地淡出 + 落幕 Hide
                    StartFade(a, 1f, 0f, dur);
                    a.pendingHide = true;
                    break;
                /* kind9 HideToD：LocalMove(当前位置 → (cur.x, cur.y - UI_HEIGHT(2688), cur.z))，
                 * 回调 Hide；**不改 alpha**。缺省时长 0.4s。 */
                case 9:
                    slideFrom = Vec.Of(cur.x, cur.y, 0);
                    slideTo = Vec.Of(cur.x, cur.y - DropHeight, 0);
                    a.pendingHide = true;
                    break;
                default:
                    LogFn($"[op2] kind={kind} 未定义，按 Show 处理");
                    PlaceAndShow(a, px, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    break;
            }
            if (kind is 3 or 4 or 5 or 6 or 9)
            {
                a.mover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = Math.Max(1, dur * 1000.0),
                    ease = 1, loop = CgLoop.None, from = slideFrom, to = slideTo,
                };
                a.moverTo = slideTo;
            }
            LogFn($"[op2] {a.assetName} kind={kind} pos={posIdx}({px:F0},{py:F0}) scale={scaleX:F2} dur={dur:F2}s "
                  + $"next={nextSec:F3}s isGoNext={isGoNext}");
            return nextSec > 0 && !isGoNext ? nextSec * 1000.0 : 0;
        }

        /* oriPosOverride：真值 DoShowActor 的 kind1/3/4/7 都把**入参 position**（预设点）
         * 写进 GSpineCharObj+0x78，即使 kind3/4 的显示起点是 POS_ACTOR_HIDER（屏外）。
         * 旧实现在 kind3/4 里顺带把 oriPos 写成了屏外点，导致后续 op13 kind1/2 的
         * "先回 oriPos 再补间"把角色瞬移出屏（全量语料 235 条 op13 紧跟 op2 kind3/4）。 */
        // D24 二次修的副骨补齐（2026-11-28）：actor.Root 每次重新激活，主/副两根骨架各自的
        // SkeletonRendererCustomMaterials.OnEnable 都会把 M_SpineChar_Mosaic 灌回各自的
        // CustomSlotMaterials（cb12014 副骨 model_10122 阴部马赛克 = 装载期清完、显示期
        // 只兜主骨漏的）——显示期入口主/副一起清（ReapplyCensorStrip 幂等；主骨调用的
        // 时序与参数不变，仅追加副骨一次）。
        /// <summary>主/副骨一起重跑 censor 清理（鉴赏页 SetActive(true) 后 OnEnable 会把
        /// SkeletonRendererCustomMaterials 序列化覆盖灌回，装载期清理不管渲染器级覆盖
        /// —— 与 CG 页 Show()/op2 的 D24 兜底同口径，2026-11-28）。</summary>
        public void ReapplyCensorStripAll(CgActor a)
        {
            if (a?.SAnim != null) CgPage.ReapplyCensorStrip(a.SAnim, stage, LogFn, a.assetName);
            if (a?.SAnimAlt != null) CgPage.ReapplyCensorStrip(a.SAnimAlt, stage, LogFn, a.assetName);
        }

        void PlaceAndShow(CgActor a, float px, float py, float scaleX, Vec? oriPosOverride = null)
        {
            a.transChar.localPosition = new Vector3(px, py, 0);
            // GSpineCharObj+0x78：DoShowActor 写入入参 position（不是屏外起点）
            a.oriPos = oriPosOverride ?? Vec.Of(px, py, 0);
            a.transChar.localScale = new Vector3(scaleX, scaleX, 1f);   // SetPosScale：localPosition+localScale
            bool wasActive = a.Root.activeSelf;
            a.Root.SetActive(true);
            /* 【D24 二次修】重新激活会触发 SkeletonRendererCustomMaterials.OnEnable 把
             * M_SpineChar_Mosaic 灌回 CustomSlotMaterials——每次显示后兜一遍（幂等）。
             * 【2026-11-28】副骨同样会被灌回（cb12014 bug 2），主/副一起清。 */
            if (!wasActive) ReapplyCensorStripAll(a);
            a.visible = true;
        }

        // GSpineCharObj.FadeAlpha(from, to, spendSecs, cb)：skeleton.A 补间
        void StartFade(CgActor a, float from, float to, float dur)
        {
            if (a.SAnim != null && a.SAnim.skeleton != null) a.SAnim.skeleton.A = from;
            a.fader = new CgTween
            {
                t0 = CgCameraFx.ClockMs, dur = Math.Max(1, dur * 1000.0),
                ease = 1, loop = CgLoop.None, from = Vec.Of(from), to = Vec.Of(to),
            };
            a.fadeFrom = from; a.fadeTo = to;
        }

        // GSpineCharObj.Show/Hide = SetGobjActive（探针/内部原语）
        public void SetVisible(int actorIdx, bool v)
        {
            var a = InRange(actorIdx);
            if (a == null || a.Root == null) return;
            bool wasActive = a.Root.activeSelf;
            a.Root.SetActive(v);
            if (v && !wasActive) ReapplyCensorStripAll(a);   // 2026-11-28：主/副骨一起（OnEnable 灌回）
            a.visible = v;
        }

        public void HideAll()
        {
            int n = 0;
            foreach (var a in list)
            {
                if (a.Root != null && a.visible) { a.Root.SetActive(false); n++; }
                a.visible = false;
            }
            if (n > 0) LogFn($"[actor] HideAllActor x{n}（ShowCGPic 固定动作）");
        }

        // 探针钩子：绕过 op2 直接点亮某个 actor（等价 Show()），只用于单 op 验证
        public void ProbeShow(int k)
        {
            if (k >= 0 && k < list.Count && list[k].Root != null)
            {
                bool wasActive = list[k].Root.activeSelf;
                list[k].Root.SetActive(true);
                if (!wasActive) ReapplyCensorStripAll(list[k]);   // 2026-11-28：主/副骨一起
                list[k].visible = true;
            }
        }

        // 每帧：op17/op56 补间 + spine 动画推进（ManualSim）。返回是否需要渲染。
        public bool Update(double now, float animDt)
        {
            bool dirty = false;
            if (actorParent != null)
            {
                if (parentMover != null)
                {
                    var s = parentMover.At(now);
                    var f = parentMover.from;
                    actorParent.localPosition = new Vector3(
                        f.x + (parentMoverTo.x - f.x) * s.k,
                        f.y + (parentMoverTo.y - f.y) * s.k,
                        f.z + (parentMoverTo.z - f.z) * s.k);
                    if (s.done) parentMover = null;
                    dirty = true;
                }
                if (parentScaler != null)
                {
                    var s = parentScaler.At(now);
                    var f = parentScaler.from;
                    actorParent.localScale = new Vector3(
                        f.x + (parentScalerTo.x - f.x) * s.k,
                        f.y + (parentScalerTo.y - f.y) * s.k,
                        f.z + (parentScalerTo.z - f.z) * s.k);
                    if (s.done) parentScaler = null;
                    dirty = true;
                }
            }
            foreach (var a in list)
            {
                if (a.Root == null) continue;
                bool touched = false;
                if (a.mover != null && a.transChar != null)
                {
                    var s = a.mover.At(now);
                    var f = a.mover.from;
                    a.transChar.localPosition = new Vector3(
                        f.x + (a.moverTo.x - f.x) * s.k,
                        f.y + (a.moverTo.y - f.y) * s.k,
                        f.z + (a.moverTo.z - f.z) * s.k);
                    if (s.done)
                    {
                        a.mover = null;
                        // op2 kind5/6/9：LocalMove 到位 → 回调 Hide（没有淡出，不走 fader 分支的落幕）
                        if (a.pendingHide && a.fader == null)
                        {
                            a.Root.SetActive(false);
                            a.visible = false;
                            a.pendingHide = false;
                        }
                    }
                    touched = true;
                }
                if (a.scaler != null && a.transChar != null)
                {
                    var s = a.scaler.At(now);
                    var f = a.scaler.from;
                    a.transChar.localScale = new Vector3(
                        f.x + (a.scalerTo.x - f.x) * s.k,
                        f.y + (a.scalerTo.y - f.y) * s.k,
                        f.z + (a.scalerTo.z - f.z) * s.k);
                    if (s.done) a.scaler = null;
                    touched = true;
                }
                if (a.rotater != null && a.transChar != null)
                {
                    var s = a.rotater.At(now);
                    var f = a.rotater.from;
                    a.transChar.localEulerAngles = new Vector3(
                        f.x + (a.rotaterTo.x - f.x) * s.k,
                        f.y + (a.rotaterTo.y - f.y) * s.k,
                        f.z + (a.rotaterTo.z - f.z) * s.k);
                    if (s.done) a.rotater = null;
                    touched = true;
                }
                if (a.shaking && a.transChar != null)
                {
                    /* op13 kind3/4 的 VibrateEff：每帧以 8 方向随机偏移写 localPosition，
                     * 结束后 SetToOri 直接回原位。播放器用确定性双正弦代替 Random，
                     * 频率≈11Hz，幅度 = praVal*0.01。 */
                    if (now >= a.shakeT0 + a.shakeDur)
                    {
                        a.transChar.localPosition = new Vector3(a.shakeBase.x, a.shakeBase.y, a.shakeBase.z);
                        a.shaking = false;
                    }
                    else
                    {
                        int k = list.IndexOf(a);
                        float ox = Mathf.Sin((float)(now * 0.07) + k * 1.7f) * a.shakeRange;
                        float oy = Mathf.Cos((float)(now * 0.09) + k * 2.3f) * a.shakeRange;
                        a.transChar.localPosition = new Vector3(a.shakeBase.x + ox, a.shakeBase.y + oy, a.shakeBase.z);
                    }
                    touched = true;
                }
                if (a.fader != null && a.SAnim != null && a.SAnim.skeleton != null)
                {
                    var fs = a.fader.At(now);
                    a.SAnim.skeleton.A = a.fadeFrom + (a.fadeTo - a.fadeFrom) * fs.k;
                    if (fs.done)
                    {
                        a.fader = null;
                        if (a.pendingHide) { a.Root.SetActive(false); a.visible = false; a.pendingHide = false; }
                    }
                    touched = true;
                }
                if (a.SAnim != null && a.visible)
                {
                    if (ManualSim)
                    {
                        a.SAnim.Update(animDt);
                        a.SAnim.LateUpdate();
                    }
                    touched |= a.mover != null || a.scaler != null || a.fader != null;
                }
                dirty |= touched;
            }
            return dirty;
        }
    }
}
