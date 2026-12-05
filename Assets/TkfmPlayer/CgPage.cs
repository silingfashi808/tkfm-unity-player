// 单个 CG 页面：prefab 实例化、骨架初始化、op23/24/25/64/65 的落点。
// 全部语义与 web 播放器 main.js / docs/cg-playback-logic.md 一一对应。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Spine.Unity;

namespace TkfmPlayer
{
    public class CgPage
    {
        public PageMeta Meta;
        public CgStage Stage;
        public GameObject Root;                  // prefab 实例（挂在 Stage.worldRoot 下）
        public SkeletonAnimation SAnim;
        public Spine.Skeleton Skeleton => SAnim != null ? SAnim.skeleton : null;
        public Spine.AnimationState State => SAnim != null ? SAnim.state : null;

        // op25 的槽位编号表：slotIdxList[n-1] = Slot_nn 的 skeleton 下标（0 基）
        public readonly List<int> slotIdxList = new List<int>();
        // 被 op25 硬关（附件置空）的槽位，1 基 —— 对应真值 slotStateAy
        public readonly HashSet<int> hardHidden = new HashSet<int>();

        Spine.Skin customSkin;                   // op64 组合皮肤（op65 应用后 Clear）
        public Spine.TrackEntry tsEntry;         // op23 倍速补间的目标 entry
        public string CurrentActName;

        public Action<string> LogFn = s => { };
        // CG 骨架动画事件 → posID（= 事件名末段号 − 1）。真值等价物是 GSpineCGObj.onEventFunc
        // → UI_Avg.OnCgEvent(posID, posTrans)；播什么由 op29 的登记表决定，见 CgAudioSys.PlayCgEventSound。
        public Action<int, string> SpineCgEvent;   // (posID, 事件名)
        int soundPosCount;                       // prefab `soundpos` 下连续 SE_01..SE_0N 的个数（真值 soundPositionList.Count）
        public int SoundPosCount => soundPosCount;                 // 探针（R15：上限 10）
        public float LastActMixDuration { get; private set; } = -1f;  // 探针（R14）

        // ------------------------------------------------------------ 装载

        public static CgPage Create(CgStage stage, PageMeta meta)
        {
            var go = stage.InstantiatePagePrefab(meta);
            go.layer = CgStage.LayerCg;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = CgStage.LayerCg;
            go.transform.SetParent(stage.worldRoot, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;

            var page = new CgPage { Meta = meta, Root = go, Stage = stage, LogFn = stage.LogFn };
            page.DisableNonContentNodes();
            /* 背景节点的材质名必须在材质回退之前抓下来：FixAllMaterialsInPlace 会把共享材质
             * 就地换成 Spine/Skeleton，Unity 换 shader 时丢弃旧属性表，之后既读不到 mainTexture
             * 也看不出原材质叫什么（实测 shader=Hidden/InternalErrorShader + mainTexture=null，
             * 但材质名 cgbg10111 仍可读）。SetupPageBackgrounds 依赖这个名单。 */
            page.CaptureBackgroundTexNames();
            page.InitSkeleton();
            /* 非 censor 的 shader 回退仍走 FixAllMaterialsInPlace；censor/mosaic 的统一清理
             * 统一走 ReapplyCensorStrip（CustomSlotMaterials + Mosaic 附件 + 实际子 Renderer
             * / Separator 部件，且与 isSupported 解耦）。两条都就地改共享材质对象，顺序无关。 */
            page.FixAllMaterialsInPlace();
            page.ReapplyCensorStrip();
            page.SetupPageBackgrounds();
            page.DisableTexturelessRenderers();
            return page;
        }

        /* 背景节点 → (贴图名, _MainTex, _AlphaTex) 快照（见 Create 里的注释）。
         * 【关键】必须同时缓存 Texture 对象本身：cgbg 背景贴图在 bundle 里是 **hidden asset**
         * （不在 m_Container 里，GetAllAssetNames()/LoadAllAssets() 都拿不到），
         * 唯一可用的句柄就是 Background 材质的 PPtr —— 而材质回退会把它换掉。
         * 另外 mainTexture 属性对 Hidden/InternalErrorShader 材质返回 null，
         * 但 GetTexture("_MainTex") 走序列化的 m_TexEnvs，仍能读到（实测）。
         * 【2026-12-03】_AlphaTex 也要一起抓：cg10301 前景层 cgbg10301b 的 _MainTex 只有
         * RGB（alpha 恒 255），形状在 _AlphaTex；只抓 main 会把前景层画成不透明深色矩形
         * （「夏日 露露」h1/h3 半屏黑回归）。 */
        readonly Dictionary<Transform, (string name, Texture2D tex, Texture2D alpha)> bgTexNames
            = new Dictionary<Transform, (string, Texture2D, Texture2D)>();

        void CaptureBackgroundTexNames()
        {
            bgTexNames.Clear();
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || !IsBackgroundNode(t.gameObject.name)) continue;
                var r = t.GetComponent<Renderer>() ?? t.GetComponentInChildren<Renderer>(true);
                if (r == null || r.sharedMaterial == null) continue;
                var m = r.sharedMaterial;
                Texture2D got = null, alpha = null;
                try { got = m.GetTexture("_MainTex") as Texture2D; } catch { }
                if (got == null) { try { got = m.mainTexture as Texture2D; } catch { } }
                try { alpha = m.GetTexture("_AlphaTex") as Texture2D; } catch { }
                string n = got != null ? got.name : m.name;
                if (!string.IsNullOrEmpty(n)) bgTexNames[t] = (n, got, alpha);
            }
        }

        static bool IsBackgroundNode(string n) =>
            n == "Background"
            || (n.StartsWith("Background (", StringComparison.Ordinal) && n.EndsWith(")", StringComparison.Ordinal));

        // Censors（马赛克遮罩）：贴图由游戏运行时按 CgMosaicFlag 指派、包内没有，
        // 游戏默认关马赛克 → 与游戏语义一致地禁用（开着会渲染成品红块）。
        // Background 节点【不再在此禁用】：2026-11-07 第一次修把节点禁掉、Stage 用正交
        // 精灵 cover 铺满——黑块没了，但 op22/28 相机 roll 时背景不再跟着转（游戏里
        // 一个相机渲染 spine+背景四边形，一起转；小萤 h3 savg10413 实测）。现在由
        // SetupPageBackgrounds() 把节点接回 CG 相机世界（见该处注释）。
        // 【2026-11-07】prefab 里的同名背景节点会被 Unity 重命名成 "Background (1)" 等
        // （cg10301/cg10312 有第二个 cgbg 四边形，贴 cgbg10301b_rgb，不在 manifest.background 里）。
        // 名字匹配保持"精确 Background + Background (N)"，不误伤 BackgroundEffect 之类。
        void DisableNonContentNodes()
        {
            // Censors：马赛克贴图由游戏运行时指派、包内没有，游戏默认关马赛克。
            // censor 渲染器可能挂在子节点上，所以按名字模式扫整个层级。
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null) continue;
                var n = t.gameObject.name;
                bool isCensor = n.ToLowerInvariant().Contains("censor") || n.ToLowerInvariant().Contains("mosaic");
                if (isCensor)
                {
                    t.gameObject.SetActive(false);
                    LogFn($"[prefab] 禁用节点 {n}");
                }
            }
        }

        // 页背景四边形（SetupPageBackgrounds 启用的），供显隐切换/探针统计
        public readonly List<Renderer> PageBgRenderers = new List<Renderer>();
        // 页背景四边形用的程序创建材质（TkfmPageBg_<tex>）。Destroy 时必须销毁：
        // 它引用 pngCache 里的直通贴图，回图鉴清 pngCache 前要先断开这条引用。
        public readonly List<Material> PageBgMaterials = new List<Material>();

        /* 页背景真值（2026-11-08 第二次修）：prefab 自带的 Background 节点回到 CG 相机世界。
         * 游戏结构 = 一个透视相机渲染 spine + 背景四边形（prefab 子节点，几何各页不同：
         * cg10412 z=15/scale600、cg10301 主背景 z=200/scale1050、cg10301 Background (1)
         * z=-20/scale320×700 是前景遮挡层），op22/28 roll、op20 pan、op21 push（写
         * transCG 即 worldRoot，四边形随动）、op27 fov 全部同时作用于两者——这就是
         * "人物转背景也转"的机制（UI_Avg.DoCgSetRotate 机器码 6 处全部写 mCgCameraTrans）。
         *
         * 材质：节点原材质是包内游戏 cgbg shader（FixAllMaterialsInPlace 已回退，但那是
         * PMA 语义）+ ETC1 无 alpha 贴图。这里换成 Sprites/Default（straight alpha、Unlit）
         * + alpha_png 直通 PNG；贴图名取自节点原材质 _MainTex（含 Background (1) 的
         * cgbg10301b_rgb 这类 manifest 外的层）。PNG 缺失 → 节点保持禁用（沿用缺失口径）。
         *
         * 队列：z>0 的四边形 renderQueue=2000——先于 spine（queue 3000）画。原因：contain
         * 取景（首个 op26 前的整页适配）把相机拉得很远，透视距离排序会把远景四边形排到
         * spine 之后盖住人物；队列顺序不依赖距离，contain/rig 两种取景都稳。z<=0 的
         * 前景层（Background (1) z=-20）保留默认队列按距离排序，正确地盖在人物前面。 */
        void SetupPageBackgrounds()
        {
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null) continue;
                var n = t.gameObject.name;
                if (!IsBackgroundNode(n)) continue;
                if (!t.gameObject.activeSelf)
                {
                    LogFn($"[bg] 节点 {n} prefab 原始即禁用（游戏侧不渲染），保持不动");
                    continue;
                }
                var r = t.GetComponent<Renderer>() ?? t.GetComponentInChildren<Renderer>(true);
                /* 贴图来源（顺序重要）：
                 * ① 建页时抓下的 _MainTex/_AlphaTex 快照（CaptureBackgroundTexNames，材质回退**之前**）。
                 *    这是设备端唯一可靠的路径：cgbg 贴图在 bundle 里是 hidden asset，
                 *    LoadAllAssets / GetAllAssetNames 都拿不到，只有材质 PPtr 能引用到它。
                 * ② 材质对象现成的 mainTexture（材质未被回退时）。 */
                string texName = null;
                Texture2D texCaptured = null, texAlphaCaptured = null;
                if (bgTexNames.TryGetValue(t, out var captured))
                {
                    texName = captured.name;
                    texCaptured = captured.tex;
                    texAlphaCaptured = captured.alpha;
                }
                if (string.IsNullOrEmpty(texName) && r != null && r.sharedMaterial != null)
                {
                    if (r.sharedMaterial.mainTexture != null) texName = r.sharedMaterial.mainTexture.name;
                    else if (!string.IsNullOrEmpty(r.sharedMaterial.name)) texName = r.sharedMaterial.name;
                }
                /* 【2026-12-03 半屏黑回归修复】背景贴图取用优先级：
                 * ① 建页时抓到的 _MainTex × _AlphaTex **现场合成**（straight alpha）——
                 *    cg10301 前景层 cgbg10301b 的 _MainTex 是不带 alpha 的 RGB（alpha 恒 255），
                 *    形状在 _AlphaTex；直接贴 _MainTex 会得到一块不透明深色矩形（h1/h3 半屏黑）。
                 *    与 alpha_png 的导出算法同口径，设备端没有 alpha_png 时这是唯一正确路径。
                 * ② alpha_png/<tex>.png（PC 导出端预合成图，既有验收基线）。
                 * ③ 抓到的 _MainTex 原样（确实没有 _AlphaTex 的普通背景）。
                 * ④ 页 bundle 内按名找（只对 container 里公开的贴图有效）。
                 * 都没有 → 保持禁用（沿用"不渲染"口径）。 */
                Texture2D tex = null;
                if (texCaptured != null && texAlphaCaptured != null)
                    tex = Stage.CompositeAlpha(texCaptured, texAlphaCaptured, "bg:" + n);
                if (tex == null && texName != null) tex = Stage.LoadPng(Stage.Data.AlphaPngPath(texName));
                /* 有 _AlphaTex 但合成失败（shader 缺失等）且没有 alpha_png 时，不能再退回
                 * 无 alpha 的 _MainTex —— 那正是黑块本身。宁可不出这一层也不画错。 */
                if (tex == null && texAlphaCaptured == null) tex = texCaptured;
                if (tex == null && texName != null && !string.IsNullOrEmpty(Meta.bundleFile))
                {
                    try
                    {
                        var ab = Stage.LoadBundle(Meta.bundleFile);
                        if (ab != null)
                        {
                            string want = NormTexName(texName);
                            foreach (var an in ab.GetAllAssetNames())
                            {
                                if (NormTexName(Path.GetFileNameWithoutExtension(an)) == want)
                                { tex = ab.LoadAsset<Texture2D>(an); break; }
                            }
                        }
                        if (tex != null)
                            LogFn($"[bg] 节点 {n} 贴图取自 bundle：{texName} <- {tex.name}");
                    }
                    catch (Exception e)
                    {
                        LogFn($"[bg] 节点 {n} bundle 贴图回退失败 {texName}: {e.Message}");
                    }
                }
                if (tex == texCaptured && tex != null && texName != null)
                    LogFn($"[bg] 节点 {n} 贴图取自 prefab 材质（hidden asset）：{texName}");
                if (r == null || tex == null)
                {
                    t.gameObject.SetActive(false);      // 无材质/无直通 PNG/bundle 也没有：沿用"不渲染"口径
                    LogFn($"[bg] 节点 {n} 无贴图可用（{(texName ?? "无材质")}），保持禁用");
                    continue;
                }
                r.gameObject.SetActive(true);
                var mat = new Material(Shader.Find("Sprites/Default"))
                {
                    mainTexture = tex,
                    name = "TkfmPageBg_" + texName,
                };
                if (t.localPosition.z > 0f) mat.renderQueue = 2000;
                r.sharedMaterial = mat;
                PageBgRenderers.Add(r);
                PageBgMaterials.Add(mat);
                LogFn($"[bg] quad {n} tex={texName} {tex.width}x{tex.height} z={t.localPosition.z:F0} queue={mat.renderQueue}");
            }
        }

        public void SetPageBackgroundsVisible(bool v)
        {
            foreach (var r in PageBgRenderers) if (r != null) r.enabled = v;
        }

        /// <summary>贴图名归一化：去 _rgb/_RGB 后缀、小写。用于背景贴图的"相等"匹配
        /// （manifest/材质里的名字带 _rgb，bundle 内 Texture2D 名可能不带，反之亦然）。</summary>
        static string NormTexName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "";
            if (n.EndsWith("_rgb", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.ToLowerInvariant();
        }

        /* 【Bug1 2026-11-19】页面复用时刷新背景。
         * SetupPageBackgrounds 只在 Create 跑一次，PageBgRenderers 里的 Renderer 挂在
         * 本页 Root 下，Root 显隐时跟着开关——贴图永远是本页的，不会串页。
         * 真正会"留在屏幕上"的是 op9 的 avgBg（BgCamera 正交精灵，CgStage.SetAvgBg 管），
         * 它跟页无关。这里做成幂等入口，供 ShowPage 在页面重新激活后调用，
         * 保证"prefab 里原本禁用 / 贴图后来才可用"的节点状态与当前环境一致。 */
        public void RefreshPageBackgrounds()
        {
            if (Root == null) return;
            // 已启用的四边形保持不动（贴图与材质都是本页创建、本页持有）。
            // 只补一遍"当时因缺贴图被禁用"的节点：设备端导入完成前 alpha_png 可能还没落盘。
            if (PageBgRenderers.Exists(r => r != null && r.enabled)) return;
            SetupPageBackgrounds();
        }

        /* 【D24】prefab 的 SkeletonRendererCustomMaterials 会把 censor/mosaic 材质
         * 覆盖到 Slot_06/07/15 等槽位（cg10062: Slot_15 Body→M_CG_Mosaic，Mosaic 是纯黑
         * 128×128；Slot_06/07→*_Censor）。游戏默认 mosaic off，离线播放器必须回落到
         * 图集默认材质，否则黑 Body 会盖住 VirginaOpen。
         * 只移除 renderer 的 CustomSlotMaterials 里 censor/mosaic 条目：
         * - 保留 CustomMaterialOverride（dmm 页面替换，如 02→02_dmm）不动；
         * - 不禁用组件/不清 atlas 覆盖，避免误伤 dmm 变体；
         * - LateUpdate 重建 mesh，submesh 重新取默认页材质。
         * 【2026-11-08 二次修】摘除只做一次不够：op16 复用页面重新显示时 GameObject
         * 重新激活 → SkeletonRendererCustomMaterials.OnEnable 会把 M_CG_Mosaic 重新灌回
         * CustomSlotMaterials（此时 FixAllMaterialsInPlace 早已跑完，马赛克材质保持
         * 回退 shader + 不透明纯黑 Mosaic 贴图 → 阴部/阴茎位置渲染成黑色实心块，
         * savg11853 实锤）。所以每次页面重新显示/角色显示后都要重跑本方法；
         * 方法本身幂等（只删匹配条目），静态化供 CgActors 复用。 */
        /* 逐条材质诊断日志（[mat-diag]）开关，默认关。
         * 排查打码 / shader 回退问题时把 PlayerPrefs 的 tkfm.cg.player.v1.diagMat 设 1 即可
         * 恢复全量输出（与之前的排查口径完全一致）。
         * 默认关的原因：Android 上 Debug.Log 是同步写 logcat，实测全局材质扫描 25 条 +
         * 每次 ShowPage 的 censor 清理 11 条，占掉对应耗时（33ms / 22ms）的大半。
         * 汇总行（scanned=… 实际替换=…）与异常行始终输出，排查结论不受影响。 */
        static bool? diagMatLog;
        public static bool DiagLog
        {
            get
            {
                if (diagMatLog == null)
                    diagMatLog = PlayerPrefs.GetInt("tkfm.cg.player.v1.diagMat", 0) == 1;
                return diagMatLog.Value;
            }
            set { diagMatLog = value; }
        }

        /// <summary>censor/mosaic 材质判定：材质名、贴图名、shader 名三条口径。</summary>
        public static bool IsCensorMaterial(Material m)
        {
            if (m == null) return false;
            if (m.name.IndexOf("censor", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (m.name.IndexOf("mosaic", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (m.mainTexture != null)
            {
                var tn = m.mainTexture.name;
                if (tn == "Mosaic") return true;
                if (tn.IndexOf("CensorMask", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            if (m.shader != null && m.shader.name.IndexOf("Pixelation", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static void RemoveCensorSlotMaterials(SkeletonAnimation sa, Action<string> log)
        {
            if (sa == null) return;
            if (DiagLog) log($"[mat-diag] CustomSlotMaterials 清理前 {sa.CustomSlotMaterials.Count} 条");
            var remove = new List<Spine.Slot>();
            foreach (var kv in sa.CustomSlotMaterials)
            {
                var m = kv.Value;
                if (m == null) continue;
                if (DiagLog) log($"[mat-diag]   slot={kv.Key.Data.Name} mat={m.name} shader={(m.shader != null ? m.shader.name : "null")} "
                    + $"supported={(m.shader != null && m.shader.isSupported)} tex={(m.mainTexture != null ? m.mainTexture.name : "null")}");
                if (IsCensorMaterial(m)) remove.Add(kv.Key);
            }
            foreach (var slot in remove)
            {
                sa.CustomSlotMaterials.Remove(slot);
                log($"[mat] 移除 censor/mosaic 槽位材质 {slot.Data.Name}");
            }
            if (remove.Count > 0) sa.LateUpdate();

            try
            {
                var r = sa.GetComponent<Renderer>();
                if (r != null)
                {
                    var ms = r.sharedMaterials;
                    for (int i = 0; i < ms.Length; i++)
                    {
                        var m = ms[i];
                        if (m == null) continue;
                        if (DiagLog) log($"[mat-diag] renderer.submesh[{i}] mat={m.name} shader={(m.shader != null ? m.shader.name : "null")} "
                            + $"supported={(m.shader != null && m.shader.isSupported)} tex={(m.mainTexture != null ? m.mainTexture.name : "null")} "
                            + $"censor={IsCensorMaterial(m)}");
                    }
                }
                if (sa.Skeleton != null)
                {
                    foreach (var s in sa.Skeleton.Slots)
                    {
                        var n = s.Data.Name;
                        if (n.IndexOf("mosaic", StringComparison.OrdinalIgnoreCase) < 0
                            && n.IndexOf("censor", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (DiagLog) log($"[mat-diag] skeleton slot={n} attachment={(s.Attachment != null ? s.Attachment.Name : "null")}");
                    }
                }
            }
            catch (Exception e) { log($"[mat-diag] 诊断扫描异常 {e.Message}"); }

            log($"[mat] censor/mosaic 槽位材质已移除（slot={sa.CustomSlotMaterials.Count}, "
                + $"atlas={sa.CustomMaterialOverride.Count}）");
        }

        public void DisableCensorSlotMaterials()
        {
            if (SAnim == null) return;
            RemoveCensorSlotMaterials(SAnim, LogFn);
        }

        // 【关键】mesh 重建（SkeletonRenderer.LateUpdate）会把材质从"源头"重新赋回 renderer：
        //   图集页（AtlasPage.rendererObject）、SkeletonDataAsset 的 blendModeMaterials（
        //   Spine/Blend Modes/Skeleton PMA Multiply 等变体）都持有 bundle 内的原始材质对象。
        // 所以不能用"克隆材质赋回 renderer"（会被下一帧覆盖），必须**就地**改原始对象：
        //   shader 不支持 → 换 Spine/Skeleton + straight RGBA（与桌面 ab3/post_alpha 同管线）。
        // 同一对象被图集页/blend 表/renderer 共享，就地改一次全部生效。
        // 真机 GLES3 上游戏 shader supported → 原样保留（与 APK 探针同分支）。
        // 【静态版】全局扫描（Resources.FindObjectsOfTypeAll）——CgActor 装载后复用同一修复。
        // 混合模式变体材质的 shader 分派表：bundle 内 SkeletonDataAsset 挂 BlendModeMaterials
        // （dump.cs BlendModeMaterialsAsset，模板名 SkeletonPMAScreen/Multiply/Additive），
        // 运行时克隆命名 "<页材质> <模板名>"——按子串匹配同时覆盖模板与克隆。
        // 【2026-11-08 修复】此前一律回退 Spine/Skeleton（One/OneMinusSrcAlpha）丢失混合语义：
        // Screen 槽（如 cg10145_02 的 Light 层）贴图 55% 是不透明黑——游戏里黑=中性（Screen
        // 混合下不加不减）只显示光斑，回退后黑区直接把背景擦成大黑块（撒旦 h2 胸口黑环）。
        static readonly (string marker, string shaderName)[] BlendVariantShaders =
        {
            ("SkeletonPMAScreen",   "Spine/Blend Modes/Skeleton PMA Screen"),
            ("SkeletonPMAMultiply", "Spine/Blend Modes/Skeleton PMA Multiply"),
            ("SkeletonPMAAdditive", "Spine/Blend Modes/Skeleton PMA Additive"),
        };

        public static int FixAllMaterialsInPlace(CgStage stage, Action<string> log, string pageDir = null)
        {
            var fallback = Shader.Find("Spine/Skeleton");
            if (fallback == null) { log("[mat] 无 Spine/Skeleton 可用，跳过材质替换"); return 0; }
            int fixedCount = 0;
            int blendCount = 0;
            // 只替换"shader 不支持"的材质 —— bundle 里 Android blob 的游戏 shader / blend 变体；
            // 工程与编辑器自带的材质都是 supported，不会被动到。
            int scanned = 0, skippedSupported = 0, censorSeen = 0;
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            {
                scanned++;
                if (m == null || m.shader == null) continue;
                bool censor = IsCensorMaterial(m);
                if (censor) censorSeen++;
                if (DiagLog) log($"[mat-diag] global mat={m.name} shader={m.shader.name} supported={m.shader.isSupported} "
                    + $"tex={(m.mainTexture != null ? m.mainTexture.name : "null")} censor={censor}");
                // 【马赛克修复 2026-11-11】真机 GLES3 上游戏 shader blob 是 supported，
                // censor / Pixelation 材质被下面原门槛跳过 → 像素化效果原样上屏（所有 CG 都有马赛克）。
                // 编辑器 / MuMu 上该 shader 不 supported 才被换掉，马赛克是「顺带」消失的。
                // 这里给 censor 材质开例外，强制走与编辑器相同的回退路径，不再受 isSupported 影响。
                // 【F1 重绑】已登记且属于当前 pageDir 的材质即使 shader 已回退（isSupported）
                // 也要重新走一次：清场把 Stage PNG 销毁并还原了原贴图，这里负责 LoadPng 重绑。
                bool needsRebind = stage != null && stage.NeedsPngRebind(m, pageDir);
                /* 【Bug2 2026-11-19】设备端自解析管线不产出 alpha_png，而真机 GLES3 上游戏原
                 * shader（Spine/RGBA/Skeleton RGBA）被判 supported=True → 下面那条门槛会直接
                 * 跳过回退，材质原样上屏。但游戏的 alpha 在 _AlphaTex 双贴图里，spine 运行时
                 * 不读它 → alpha 全 1 → 整片不透明（cg11542 96.6% 纯白）。
                 * 所以**在门槛之前**先就地合成 _MainTex × _AlphaTex：
                 *   - 真机：合成后游戏 shader 自己 rgb*=a，语义与游戏完全一致；
                 *   - 编辑器：合成后仍走回退，ApplyFallbackInPlace 会识别 straight alpha。
                 * 合成是幂等的（_AlphaTex 置空后不会再进），自引用 Mosaic 跳过。 */
                /* 【2026-11-20 收窄】路线 A（spine shader 加 _AlphaTex + BlendMode 克隆补拷）生效后，
                 * 真机 supported 材质走 shader 原生双贴图路径，不再需要合成
                 * （合成每页多付一张 2048² RGBA ≈16MB + ReadPixels 停顿）。
                 * 仅 isSupported=false（编辑器 DX11 / 缺 blob）时合成兜底——此时 clone/原材质
                 * 的 _AlphaTex 槽仍可经 GetTexture 读到（不走 HasProperty 门槛，见 CgStage）。 */
                if (!censor && !CgParticles.IsOriginalParticleMaterial(m) && !m.shader.isSupported)
                    stage?.CompositeAlphaTex(m, pageDir);
                if (m.shader.isSupported && !censor && !needsRebind) { skippedSupported++; continue; }
                if (censor) log($"[mat] 强制回退 censor 材质 {m.name} shader={m.shader.name}");
                // 【缓存污染防护 2026-11-07】粒子 bundle 走进程级缓存，其原始材质归
                // CgParticles 专属回退管线管 —— 全局扫描若把它们就地换掉，下一趟
                // CgParticles.FixUnsupportedShaders 会因 isSupported=true 跳过，
                // 同会话第二次加载粒子时就会 ETC1 RGB 不透明渲染（黑区/白块）。
                if (CgParticles.IsOriginalParticleMaterial(m)) continue;

                if (ApplyFallbackInPlace(stage, log, pageDir, m, fallback, ref blendCount)) fixedCount++;
            }
            log($"[mat-diag] 汇总 scanned={scanned} supported跳过={skippedSupported} censor命中={censorSeen} "
                + $"实际替换={fixedCount}（混合变体 x{blendCount}）");
            log($"[mat] 就地替换不支持 shader 的材质 x{fixedCount}（其中混合变体 x{blendCount}；图集页/blend 变体/renderer 共享同对象）");
            return fixedCount;
        }

        public int FixAllMaterialsInPlace() => FixAllMaterialsInPlace(Stage, LogFn, Meta?.prefab);

        /* 【跨页污染修复 2026-11-13】按 Renderer 子树就地回退（角色层专用）。
         * 旧实现让 CgActors.Load 用 actor.assetName（如 cb10005_0）当 pageDir 去扫
         * Resources.FindObjectsOfTypeAll<Material>()：预载的 CG 页材质早已在池里，
         * 会被这个 cb 的 pageDir 抢先登记（放大跨页污染），而且每次都扫全进程。
         * 角色 prefab 的材质都在自己的 renderer 上，只扫自己的子树即可。 */
        public static int FixAllMaterialsInPlace(CgStage stage, Renderer[] renderers,
                                                 Action<string> log, string pageDir = null)
        {
            var fallback = Shader.Find("Spine/Skeleton");
            if (fallback == null) { log("[mat] 无 Spine/Skeleton 可用，跳过材质替换"); return 0; }
            int fixedCount = 0, blendCount = 0, seen = 0;
            var done = new HashSet<Material>();
            foreach (var r in renderers)
            {
                if (r == null) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null || !done.Add(m)) continue;
                    seen++;
                    bool censor = IsCensorMaterial(m);
                    bool needsRebind = stage != null && stage.NeedsPngRebind(m, pageDir);
                    /* 【Bug2 同款】角色 cb 骨架同样是 _MainTex × _AlphaTex 双贴图。
                     * 【2026-11-20 收窄】同上：仅 isSupported=false 时合成兜底，
                     * 真机走 shader 原生双贴图路径（路线 A）。 */
                    if (!censor && !CgParticles.IsOriginalParticleMaterial(m) && !m.shader.isSupported)
                        stage?.CompositeAlphaTex(m, pageDir);
                    if (m.shader.isSupported && !censor && !needsRebind) continue;
                    if (CgParticles.IsOriginalParticleMaterial(m)) continue;
                    if (ApplyFallbackInPlace(stage, log, pageDir, m, fallback, ref blendCount)) fixedCount++;
                }
            }
            log($"[mat] 角色材质回退 renderer 子树：材质 {seen}，实际替换 {fixedCount}"
                + $"（混合变体 x{blendCount}）pageDir={pageDir ?? "-"}");
            return fixedCount;
        }

        /* 单个材质的回退落点（FixAllMaterialsInPlace / StripCensorMaterialsInPlace 共用）：
         * 就地改共享材质对象（图集页/blend 表/renderer 共享同一对象），并换上 alpha_png 直通贴图。
         * 返回值 = 是否真的改了 shader 或贴图（幂等：已回退且已绑直通 PNG 时返回 false，
         * 避免每轮 reapply 重复打印/重复 LoadPng）。 */
        static bool ApplyFallbackInPlace(CgStage stage, Action<string> log, string pageDir,
                                         Material m, Shader fallback, ref int blendCount)
        {
            // 混合模式变体 → 对应 PMA 混合 shader（保住 Screen/Multiply/Additive 语义）；
            // 合成 PNG 是 straight RGBA，需开 _STRAIGHT_ALPHA_INPUT 让 frag 先 rgb*=a。
            Shader target = fallback;
            bool isBlend = false;
            foreach (var (marker, shaderName) in BlendVariantShaders)
            {
                if (m.name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var s = Shader.Find(shaderName);
                /* 混合变体 shader 必须在 Always Included Shaders 里（TkfmPlayerApkBuild.RuntimeShaders）。
                 * 缺了会静默退化成普通 PMA 正常混合：Screen 槽的"黑=中性"失效 → 胸口黑环/擦黑背景。 */
                if (s == null)
                    log($"[mat][WARN] 混合 shader 缺失 {shaderName}（材质 {m.name} 退化为普通混合；"
                        + "检查 TkfmPlayerApkBuild.RuntimeShaders / Always Included Shaders）");
                else if (s.isSupported) { target = s; isBlend = true; }
                break;
            }

            Texture2D mt = null;
            try { mt = m.mainTexture as Texture2D; } catch { mt = null; }
            /* 路径来源：本页已登记过 → 用**本页**的登记路径（清场后 mainTexture 已还原成
             * bundle 原贴图，名字可能仍可用，但登记路径包含本页分页目录信息，优先使用）。
             * 【跨页污染修复】必须按 pageDir 查：同一 Material 可能被多个页共用，
             * 别的页的登记路径（如 alpha_png/cg11961/…）绝不能喂给本页（cg11963）。 */
            string pngPath = stage != null ? stage.GetPngBindingPath(m, pageDir) : null;
            if (pngPath == null && stage != null && mt != null)
            {
                var p1 = stage.Data.AlphaPngPathIn(pageDir, mt.name);
                pngPath = System.IO.File.Exists(p1) ? p1 : stage.Data.AlphaPngPath(mt.name);
                if (!System.IO.File.Exists(pngPath)) pngPath = null;
            }
            Texture2D bind = stage != null && pngPath != null ? stage.LoadPng(pngPath) : null;

            bool shaderChanged = m.shader != target;
            bool texChanged = bind != null && !ReferenceEquals(m.mainTexture, bind);
            if (!shaderChanged && !texChanged) return false;

            m.shader = target;
            /* 绑的是 straight RGBA 数据时**必须**开 _STRAIGHT_ALPHA_INPUT：
             * Spine/Skeleton 的片元是 PMA 语义（rgb *= a），straight 图不预乘会出现白边/整体偏亮。
             * 判据两种来源：① 绑了 alpha_png 直通 PNG（bind != null）；
             * ② 主贴图是运行时合成的 _rgba 贴图（CompositeAlphaTex，主贴图名带 _rgba 后缀，
             *    此时 bind 恒 null——合成贴图本身已是 straight RGBA，不能再按"PMA 原图"处理）。 */
            bool straightData = bind != null
                || (mt != null && mt.name.EndsWith("_rgba", StringComparison.Ordinal));
            if (straightData) m.EnableKeyword("_STRAIGHT_ALPHA_INPUT");
            else m.DisableKeyword("_STRAIGHT_ALPHA_INPUT");
            if (isBlend) blendCount++;
            if (bind != null)
            {
                bind.name = mt != null ? mt.name : System.IO.Path.GetFileNameWithoutExtension(pngPath);
                // 首次登记记住 bundle 原贴图；清场时还原它、重绑时再赋回 Stage PNG。
                stage.BindMaterialPng(m, pngPath, mt, pageDir, bind);
            }
            else if (mt != null && (mt.format == TextureFormat.ETC_RGB4 || mt.format == TextureFormat.ETC2_RGBA8))
                log($"[mat] {m.name} 无 straight PNG {mt.name}（保留 {mt.format}）");
            if (m.IsKeywordEnabled("SPINE_ALPHA_TEXTURE")) m.DisableKeyword("SPINE_ALPHA_TEXTURE");
            if (m.IsKeywordEnabled("_ALPHATEXTURE_ON")) m.DisableKeyword("_ALPHATEXTURE_ON");
            if (isBlend)
                log($"[mat] 混合变体 {m.name} -> {target.name}（_STRAIGHT_ALPHA_INPUT）");
            return true;
        }

        /* 【B2 防复发统一入口，2026-11-12】
         * censor/mosaic 材质判定之外的**实际残留**口径：看 shader 是否仍是 Pixelation/Censor。
         * 材质名/贴图名可能因为回退后仍保留 "Censor"/"Mosaic" 字样（贴图对象换成了同名直通 PNG），
         * 那种情况不能算实际残留。 */
        public static bool HasCensorShader(Material m)
        {
            if (m == null || m.shader == null) return false;
            var sn = m.shader.name;
            return sn.IndexOf("Pixelation", StringComparison.OrdinalIgnoreCase) >= 0
                || sn.IndexOf("Censor", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /* 全局扫描所有已加载 Material，与 isSupported 解耦地强制回退 censor/mosaic 材质。
         * 覆盖 atlas 默认页材质 / SkeletonDataAsset 材质表 / blendModeMaterials / renderer
         * 直挂 submesh（真机 cg10011 的元凶）。保留 dmm 覆盖与非 censor 材质的既有逻辑，
         * 不清 CustomMaterialOverride、不销毁骨架槽位。
         * 幂等：已回退且已绑直通 PNG 的材质不会被重复替换/计数。
         * 返回实际替换的材质数；-1 = 环境无 Spine/Skeleton（无法回退）。 */
        public static int StripCensorMaterialsInPlace(CgStage stage, Action<string> log, string pageDir = null)
        {
            var fallback = Shader.Find("Spine/Skeleton");
            if (fallback == null) { log("[mat] 无 Spine/Skeleton 可用，censor 清理跳过"); return -1; }
            int seen = 0, replaced = 0, already = 0, blendCount = 0;
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (m == null || m.shader == null) continue;
                if (!IsCensorMaterial(m)) continue;
                if (CgParticles.IsOriginalParticleMaterial(m)) continue;
                seen++;
                if (!HasCensorShader(m)) { already++; continue; }
                if (ApplyFallbackInPlace(stage, log, pageDir, m, fallback, ref blendCount))
                {
                    replaced++;
                    log($"[mat] censor 统一清理 {m.name} shader -> {m.shader.name}");
                }
            }
            log($"[mat] censor 全局清理：命中 {seen}，实际替换 {replaced}，已回退(名字保留) {already}"
                + $"{(blendCount > 0 ? $"（混合变体 x{blendCount}）" : "")} pageDir={pageDir ?? "-"}");
            return replaced;
        }

        // 页面/角色实际参与渲染的 Renderer：主 SkeletonAnimation renderer + 所有子 Renderer
        // （含 SkeletonRenderSeparator 动态创建的 SkeletonPartsRenderer；它们是 skeleton 的子节点，
        // 但也按 partsRenderers 显式补一遍，防止层级挂载变化时漏掉）。
        static List<Renderer> CollectPageRenderers(SkeletonAnimation sa)
        {
            var list = new List<Renderer>();
            if (sa == null) return list;
            var seen = new HashSet<int>();
            void Add(Renderer r)
            {
                if (r == null) return;
                if (seen.Add(r.GetInstanceID())) list.Add(r);
            }
            foreach (var r in sa.GetComponentsInChildren<Renderer>(true)) Add(r);
            foreach (var sep in sa.GetComponentsInChildren<SkeletonRenderSeparator>(true))
                foreach (var pr in sep.partsRenderers)
                    if (pr != null) Add(pr.MeshRenderer);
            return list;
        }

        static int StripCensorRenderersInPlace(SkeletonAnimation sa, CgStage stage, Action<string> log,
                                              string pageDir, ref int blendCount)
        {
            int replaced = 0;
            var fallback = Shader.Find("Spine/Skeleton");
            if (fallback == null) return 0;
            foreach (var r in CollectPageRenderers(sa))
            {
                var ms = r.sharedMaterials;
                if (ms == null) continue;
                foreach (var m in ms)
                {
                    if (m == null || !IsCensorMaterial(m)) continue;
                    if (CgParticles.IsOriginalParticleMaterial(m)) continue;
                    // shader 已回退的命名 censor 材质不是实际残留，跳过（幂等）。
                    if (!HasCensorShader(m)) continue;
                    if (ApplyFallbackInPlace(stage, log, pageDir, m, fallback, ref blendCount))
                    {
                        replaced++;
                        log($"[mat] censor 统一清理 renderer[{r.gameObject.name}] {m.name} shader -> {m.shader.name}");
                    }
                }
            }
            return replaced;
        }

        /* 【B2 防复发统一入口】页面/角色重新激活、SetSkin/CombineSkin、部件重建后统一重跑：
         *   1) CustomSlotMaterials 摘除（OnEnable 会反复灌回）；
         *   2) 明确 Mosaic/Censor 附件摘除（游戏默认关马赛克；只动 Attachment，不销毁槽位）；
         *   3) 实际子 Renderer / Separator 部件上的 censor 材质就地回退；
         *   4) 输出剩余**实际** Pixelation shader / Mosaic 覆盖统计并告警。
         * 幂等；保留 dmm 的 CustomMaterialOverride、混合模式与 hardHidden。 */
        public static int ReapplyCensorStrip(SkeletonAnimation sa, CgStage stage, Action<string> log,
                                             string pageDir = null)
        {
            if (sa == null) return 0;
            RemoveCensorSlotMaterials(sa, log);

            int clearedAttachments = 0;
            var sk = sa.Skeleton;
            if (sk != null)
            {
                foreach (var s in sk.Slots)
                {
                    var att = s.Attachment;
                    if (att == null) continue;
                    var an = att.Name ?? "";
                    bool censorAtt = an.IndexOf("mosaic", StringComparison.OrdinalIgnoreCase) >= 0
                                  || an.IndexOf("censor", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!censorAtt) continue;
                    // 只摘附件（可见性），保留槽位/其 Data 与编号表 —— 后续 op25 仍能正常操作。
                    s.Attachment = null;
                    clearedAttachments++;
                }
            }

            int blendCount = 0;
            int replaced = StripCensorRenderersInPlace(sa, stage, log, pageDir, ref blendCount);

            int remainPixelation = 0, remainMosaic = 0, namedButFallback = 0, slots = 0;
            foreach (var r in CollectPageRenderers(sa))
            {
                var ms = r.sharedMaterials;
                if (ms == null) continue;
                foreach (var m in ms)
                {
                    if (m == null || !IsCensorMaterial(m)) continue;
                    slots++;
                    if (HasCensorShader(m))
                    {
                        if (m.shader.name.IndexOf("Pixelation", StringComparison.OrdinalIgnoreCase) >= 0) remainPixelation++;
                        if (m.mainTexture != null && m.mainTexture.name.IndexOf("Mosaic", StringComparison.OrdinalIgnoreCase) >= 0) remainMosaic++;
                    }
                    else namedButFallback++;
                }
            }

            if (remainPixelation > 0 || remainMosaic > 0)
                log($"[mat][WARN] censor 实际残留：Pixelation={remainPixelation} Mosaic={remainMosaic}"
                    + $"（渲染槽 {slots}；页面 {pageDir ?? "-"}）");
            else
                log($"[mat] censor 统一清理完成：无实际残留（命名保留但 shader 已回退 {namedButFallback}"
                    + $"，摘 Mosaic/Censor 附件 {clearedAttachments}，替换 {replaced}）");
            return replaced;
        }

        public int ReapplyCensorStrip() => ReapplyCensorStrip(SAnim, Stage, LogFn, Meta?.prefab);

        // 兜底：材质回退后仍然没有任何贴图的 renderer（马赛克占位四边形等）一律关掉 ——
        // 正常 spine mesh / 背景四边形都有贴图；无贴图的就是"运行时才指派贴图"的节点。
        void DisableTexturelessRenderers()
        {
            foreach (var r in Root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                var ms = r.sharedMaterials;
                bool allTexless = ms != null && ms.Length > 0;
                foreach (var m in ms)
                {
                    if (m == null) continue;
                    if (m.HasProperty("_MainTex") && m.mainTexture != null) { allTexless = false; break; }
                }
                if (allTexless)
                {
                    r.enabled = false;
                    LogFn($"[prefab] 禁用无贴图 renderer [{r.gameObject.name}]（运行时贴图节点，如马赛克遮罩）");
                }
            }
        }

        void InitSkeleton()
        {
            foreach (var c in Root.GetComponentsInChildren<Component>(true))
            {
                if (c is SkeletonAnimation sa)
                {
                    SAnim = sa;
                    break;
                }
            }
            if (SAnim == null) throw new InvalidOperationException($"prefab {Meta.key} 里没有 SkeletonAnimation");
            if (!SAnim.valid) SAnim.Initialize(true);
            SAnim.LateUpdate();

            if (State != null)
            {
                State.Event += OnSpineEvent;
                State.Start += OnSpineStateEvent;
                State.End += OnSpineStateEvent;
            }

            // 初始皮肤 → setup pose → 初始动画
            var skin = Meta.initialSkin;
            if (!string.IsNullOrEmpty(skin) && Skeleton.Data.FindSkin(skin) != null)
                Skeleton.SetSkin(skin);
            Skeleton.SetSlotsToSetupPose();
            Skeleton.UpdateWorldTransform();

            /* 【游戏真值 2026-11-20，Bug4 修复】初始动画恒为 Act_01：
             * CreateSpineCG.asm 0x02866680-0x02866690 结尾无条件 bl GSpineCGObj__PlayIdle(1)，
             * PlayIdle.asm 0x02864350 → Format("Act_{0:D2}",1) → SetAnimation(0,"Act_01",true)。
             * prefab 的 _animationName（160 页为 ""）与 manifest 的 initial_animation 都不参与
             * —— 旧实现取 initial_animation/animations[0] 是错的：
             *   cg11291 的 animations[0]=A_01 是纯飘雪特效动画（34 条时间轴全是 Snow、Flake、Drop 系骨骼，
             *   身体骨骼/附件零条），游戏永不播它 → 主体停在 setup pose 目视"首个动作静止"；
             *   30 页的 animations[0] 是 =TEST/Work/52625 等美术残留名。
             * FindAnimation 未命中时不打动画（真值 spine SetAnimation 对缺失名会抛异常；
             * 播放器降级为静置 setup pose，不让整条剧本中断）。 */
            const string InitAnim = "Act_01";
            if (Skeleton.Data.FindAnimation(InitAnim) != null)
                State.SetAnimation(0, InitAnim, true);
            else
                LogFn($"[anim] 本页无 {InitAnim}（真值 PlayIdle(1) 找不到动画），骨架停在 setup pose");
            LogFn($"[anim] init={InitAnim}（真值 PlayIdle(1)；prefab initialAnimation=\"{Meta.initialAnimation}\" 不参与）"
                + $" track0={(State.GetCurrent(0) != null ? State.GetCurrent(0).Animation.Name : "-")}");

            BuildSlotIdxList();
            CountSoundPositions();
        }

        void OnSpineEvent(Spine.TrackEntry entry, Spine.Event e)
        {
            /* 真值 GSpineCGObj.OnEvent @0x2865150：
             *   posID = StringUtil.GetIdFromName(e.Data.name, 1) − 1     // "…/SE_02" → 1
             *   posID 越界（>= soundPositionList.Count）直接丢；然后 onEventFunc(posID, 槽位 Transform)。
             * 事件自带的 audioPath **真值不读**（GSpineCGObj.OnEvent 里没有任何 AudioPath 访问），
             * 播什么完全由 op29 登记的 [idS,idE] 决定 —— 这里也不再按路径兜底播一次
             * （旧实现会让"剧本没登记"的页面也凭空响，且取到的还是同名台词文件）。 */
            if (SpineCgEvent == null) return;
            string name = e.Data?.Name;
            if (string.IsNullOrEmpty(name)) return;
            int id = IdFromEventName(name);
            if (id < 1) return;
            int posID = id - 1;
            if (soundPosCount > 0 && posID >= soundPosCount) return;   // 真值的 soundPositionList 越界检查
            SpineCgEvent(posID, name);
        }

        /// <summary>StringUtil.GetIdFromName(name, 1) @0x259671c：按 '_' 切分取**最后一段**做 Int32.TryParse，失败 −1。</summary>
        static int IdFromEventName(string name)
        {
            int i = name.LastIndexOf('_');
            if (i < 0 || i + 1 >= name.Length) return -1;
            return int.TryParse(name.Substring(i + 1), System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
        }

        /* 真值 soundPositionList 由 GSpineMgr.CreateSpineCG @0x28662c8 在 `soundpos` 节点下
         * 逐个 FindChildGameObjectByName("SE_01"/"SE_02"…) 填充（查到第一个缺号就停）。
         * 播放器不用这些 Transform（没有音频 rig，按 2D 播），只借它的**个数**做事件号越界检查。 */
        void CountSoundPositions()
        {
            soundPosCount = 0;
            Transform group = null;
            foreach (var t in Root.GetComponentsInChildren<Transform>(true))
                if (string.Equals(t.name, "soundpos", StringComparison.OrdinalIgnoreCase)) { group = t; break; }
            if (group == null) return;
            /* R15（2026-12-05）：GConst.CG_SOUND_POS_NAME = "SE_{0:D2}"，CreateSpineCG 只建
             * SE_01..SE_10（声音点上限 10）。旧实现查到 32，页面恰好有 SE_11+ 时会多收。 */
            for (int i = 1; i <= 10; i++)
            {
                if (group.Find($"SE_{i:D2}") == null) break;
                soundPosCount++;
            }
        }

        void OnSpineStateEvent(Spine.TrackEntry entry) { /* 预留（探针） */ }

        // CreateSpineCG（0x028668a8）：Slot_01..M 建编号表，随后 SetSlot(n,false,true) 逐个硬关
        public void BuildSlotIdxList()
        {
            slotIdxList.Clear();
            var names = new List<string>();
            for (int i = 0; i < Skeleton.Slots.Count; i++)
            {
                var n = Skeleton.Slots.Items[i].Data.Name;
                if (n.StartsWith("Slot_")) names.Add(n);
            }
            LogFn($"[slots] sda={(SAnim.skeletonDataAsset ? SAnim.skeletonDataAsset.name : "NULL")} "
                + $"totalSlots={Skeleton.Slots.Count} Slot_*=[{string.Join(",", names)}]");
            for (int n = 1; n <= 999; n++)
            {
                string name = $"Slot_{n:D2}";
                int idx = Skeleton.FindSlotIndex(name);
                if (idx < 0) { LogFn($"[slots] {name} 不存在，编号表到此为止（共 {slotIdxList.Count} 项）"); break; }
                slotIdxList.Add(idx);
            }
            for (int n = 1; n <= slotIdxList.Count; n++)
                SetSlotVisible(n, false, true, quiet: true);
            LogFn($"[slots] 装载期已按 dump 硬关 {slotIdxList.Count} 个 Slot_nn");
        }

        public void Destroy()
        {
            if (State != null) { State.Event -= OnSpineEvent; }
            // 页背景材质是运行时 new 出来的，挂在 Root 的 renderer 上引用 pngCache 贴图；
            // 回图鉴批量清缓存前必须先把这条引用断开并销毁材质。
            foreach (var m in PageBgMaterials)
                if (m != null) UnityEngine.Object.DestroyImmediate(m);
            PageBgMaterials.Clear();
            PageBgRenderers.Clear();
            // 【DestroyImmediate】无头泵帧不走 PlayerLoop，Destroy 永不落盘 → 换页后旧页面继续渲染
            if (Root != null) UnityEngine.Object.DestroyImmediate(Root);
            Root = null; SAnim = null; customSkin = null;
            slotAlphaTweens.Clear();   // 补间持有的 Slot 引用随骨架销毁，一并清掉防悬挂
        }

        // ------------------------------------------------------------ 取景辅助

        // 页面 setup pose 的世界 AABB（contain 取景用；等价 web 的 skeletonPixiBounds）
        public Bounds? ComputeWorldBounds()
        {
            if (SAnim == null) return null;
            var rs = Root.GetComponentsInChildren<Renderer>(false);
            Bounds b = default;
            bool has = false;
            foreach (var r in rs)
            {
                if (r == null) continue;
                if (!has) { b = r.bounds; has = true; }
                else b.Encapsulate(r.bounds);
            }
            if (!has)
            {
                // 兜底：manifest 里的 spine 像素 bounds × 页面单位（0.01 × nodeScale）
                if (Meta.bounds != null)
                {
                    float u = 0.01f * Meta.nodeScale;
                    float cx = (Meta.bounds[0] + Meta.bounds[2]) / 2f * u;
                    float cy = (Meta.bounds[1] + Meta.bounds[3]) / 2f * u;
                    float w = (Meta.bounds[2] - Meta.bounds[0]) * u, h = (Meta.bounds[3] - Meta.bounds[1]) * u;
                    return new Bounds(new Vector3(cx, cy, 0), new Vector3(w, h, 1));
                }
                return null;
            }
            return b;
        }

        // ------------------------------------------------------------ op23 Act

        string ActName(int n)
        {
            foreach (var x in new[] { $"Act_{n:D2}", $"Act_{n}", $"Act_0{n}" })
                if (Skeleton.Data.FindAnimation(x) != null) return x;
            return null;
        }

        // op23 = CgAni：[ani, timeScale%, isLoop, idleID, spendMs, ease, mixDuration, idleMix]
        // argc <= 3 时游戏整个 op 不执行（DoCgSetAni @0x216b768 的 cmp #2; b.ls）。
        public void PlayAct(int[] a)
        {
            if (a.Length <= 3) { LogFn("[act] op23 argc<=3，游戏里不执行"); return; }
            int ani = a[0];
            float ts = a[1] * 0.01f;                     // 真值无 <=0 兜底：0 时动画静止
            bool loop = a.Length > 2 ? a[2] == 1 : true;
            int idle = a.Length > 3 ? a[3] : 0;
            int spendMs = a.Length > 4 ? a[4] : 0;
            int ease = a.Length > 5 ? a[5] : 1;
            float mixDurRaw = a.Length > 6 ? a[6] : -1;
            float idleMixRaw = a.Length > 7 ? a[7] : -1;
            /* 真值（PlayAni @0x2863ed0 / PlayIdle @0x286424c）：raw >= 0 时
             * entry.mixDuration = Math.Round(raw * GConst.DIV_100, 2)（DIV_100=0.01）。
             * 先判负再乘，-1/-10 仍表示"用默认/跳过"；0 仍是瞬时切。
             * R14（2026-12-05）：补上 Math.Round(..., 2) —— 真值是 double 的 Round 到 2 位，
             * 旧实现直接截 float（差 ≤0.005s，属于精度差）。 */
            float mixDur = mixDurRaw >= 0 ? (float)Math.Round(mixDurRaw * 0.01f, 2) : mixDurRaw;
            float idleMix = idleMixRaw >= 0 ? (float)Math.Round(idleMixRaw * 0.01f, 2) : idleMixRaw;
            LastActMixDuration = mixDur;      // 探针（R14）

            if (ani == 0)
            {
                if (idle != 0) PlayIdleNow(idle, idleMix);
                else LogFn("[act] op23 ani=0 且无 idle，忽略");
                return;
            }
            string name = ActName(ani);
            if (name == null) { LogFn($"[act] missing Act_{ani}"); return; }

            // 【D12，docs §10.1/§6】PlayAni @0x2863ed0：先读上一条轨道（nowAniTrack）——
            //   同名且该轨道是循环（TrackEntry[0x64]=_loop，ldrb 读取）→ cbnz 0x2864030
            //   **整段跳过 SetAnimation**：不重启动画，只对旧 entry 调速度；
            //   否则 → SetAnimation 新 entry，且 entry.timeScale = 上一条轨道的 timeScale
            //   （0x286402c；无上一条/无动画时起点 1.0），再补间到目标。
            //   旧实现每次从新 entry 的 1.0 起补间、且同名重发会重启动画。
            var prev = State.GetCurrent(0);
            bool speedOnly = prev != null && prev.Animation != null
                             && prev.Animation.Name == name && prev.Loop;
            if (speedOnly)
            {
                if (mixDur >= 0) prev.MixDuration = mixDur;   // 尾部 mixDuration 仍作用于现 entry
                if (spendMs > 0)
                {
                    tsEntry = prev;
                    TsTweenFrom = prev.TimeScale; TsTweenTo = ts;
                    TsTweenT0 = CgCameraFx.ClockMs; TsTweenDur = spendMs; TsTweenEase = ease;
                    LogFn($"[act] {name} 同名循环 → 不重启，ts {TsTweenFrom:F2}→{ts} / {spendMs}ms ease={ease}");
                }
                else
                {
                    prev.TimeScale = ts;
                    tsEntry = null;
                    LogFn($"[act] {name} 同名循环 → 不重启，ts={ts}");
                }
                return;
            }
            float fromTs = prev != null && prev.Animation != null ? prev.TimeScale : 1f;
            var entry = State.SetAnimation(0, name, loop);
            if (entry != null)
            {
                entry.TimeScale = fromTs;                     // entry.timeScale = nowAniTimescale
                if (mixDur >= 0) entry.MixDuration = mixDur;
                if (spendMs > 0)
                {
                    tsEntry = entry;                 // 倍速补间由 Runner.updateTsTween 每帧推进
                    TsTweenFrom = fromTs;
                    TsTweenTo = ts;
                    TsTweenT0 = CgCameraFx.ClockMs;
                    TsTweenDur = spendMs;
                    TsTweenEase = ease;
                    LogFn($"[act] {name} ts {TsTweenFrom:F2}→{ts} / {spendMs}ms ease={ease}");
                }
                else
                {
                    entry.TimeScale = ts;
                    tsEntry = null;
                    LogFn($"[act] {name} ts={ts} loop={loop}");
                }
            }
            if (!loop && idle != 0)
            {
                string iname = ActName(idle);
                if (iname != null)
                {
                    var ie = State.AddAnimation(0, iname, true, 0);
                    if (ie != null && idleMix >= 0) ie.MixDuration = idleMix;
                    LogFn($"[act] 排队待机 {iname} mix={idleMix}");
                }
                else LogFn($"[act] missing idle Act_{idle}");
            }
        }

        // op23 的 timeScale 补间状态（GSpineCGObj.PlayAni 里是 DOTweentUtil.TweenTimeScale）
        public float TsTweenFrom, TsTweenTo; public double TsTweenT0, TsTweenDur; public int TsTweenEase;

        public void PlayIdleNow(int idle, float idleMix)
        {
            string name = ActName(idle);
            if (name == null) { LogFn($"[act] missing idle Act_{idle}"); return; }
            var e = State.SetAnimation(0, name, true);
            if (e != null && idleMix >= 0) e.MixDuration = idleMix;
            tsEntry = null;
            LogFn($"[act] idle {name}");
        }

        public void UpdateTsTween(double now)
        {
            if (tsEntry == null) return;
            float t = Mathf.Min(1f, (float)((now - TsTweenT0) / Math.Max(1, TsTweenDur)));
            float e = CgEase.At(TsTweenEase, t);
            tsEntry.TimeScale = TsTweenFrom + (TsTweenTo - TsTweenFrom) * e;
            if (t >= 1) tsEntry = null;
        }

        // ------------------------------------------------------------ op24 换肤

        // GSpineCGObj.SetSkin（0x028648d4）：SetSkin + SetSlotAttachmentsToSetupPose + AnimationState.Apply
        // + **slotStateAy 补刀循环**（0x028648f8-0x02864990：位=1 的槽位把 Attachment 重新置 null）。
        // 【D17，docs §10.1】少了补刀这一步，SetSlotAttachmentsToSetupPose 会把硬关时摘掉的
        // setup 附件装回去 —— Slot_01/Slot_11 的 'Air'（呼气热气）就是这样被换表情"复活"的：
        // 两副 CG10011 骨架的 Air 都是 Slot_nn 的 setup 附件、动画只带 alpha 呼吸时间轴
        // （skel 解析见 work/player/tools/skel_inspect.py），没有任何动画时间轴挂/摘它。
        // 【D13，docs §10.1】op24 只按位表**消费**（补刀），不写位表 —— 不清位、不置位，
        // 否则后续 op65 的"复位硬关"会少算（旧实现在这里 hardHidden.Clear()）。
        public void SetSkin(int face)
        {
            string name = face > 0 ? $"Face_{face:D2}" : "default";
            if (Skeleton.Data.FindSkin(name) == null) { LogFn($"[skin] missing {name}"); return; }
            Skeleton.SetSkin(name);
            for (int i = 0; i < Skeleton.Slots.Count; i++) SetSetupAttachment(i);
            State.Apply(Skeleton);
            int reNulled = 0;
            foreach (var slotNo in hardHidden)
            {
                int k = slotNo - 1;
                if (k < 0 || k >= slotIdxList.Count) continue;
                var s = Skeleton.Slots.Items[slotIdxList[k]];
                if (s != null) { s.Attachment = null; reNulled++; }
            }
            LogFn($"[skin] {name}（只装附件，alpha 保持不变；硬关复位附件 {reNulled} 个）");
            // 换肤会把 Mosaic_* 网格/材质重新挂上（皮肤 Lv3 路径同款），统一兜一遍
            ReapplyCensorStrip();
        }

        // 等价 spine-unity 的 Slot.SetToSetupAttachment()：只动 attachment 不动 color/alpha
        public void SetSetupAttachment(int slotIndex)
        {
            var slot = Skeleton.Slots.Items[slotIndex];
            var attName = slot.Data.AttachmentName;
            slot.Attachment = string.IsNullOrEmpty(attName) ? null : Skeleton.GetAttachment(slotIndex, attName);
        }

        // ------------------------------------------------------------ op25 显隐

        // GSpineCGObj.SetSlot（0x2864c70）：arg0 是 Slot_nn 编号而非槽位下标
        public void SetSlotVisible(int slotArg, bool visible, bool close, bool quiet = false)
        {
            if (slotArg <= 0) return;
            int k = slotArg - 1;
            if (k < 0 || k >= slotIdxList.Count)
            {
                if (!quiet) LogFn($"[op25] Slot_{slotArg:D2} 不在本页编号表（共 {slotIdxList.Count} 项），忽略");
                return;
            }
            int idx = slotIdxList[k];
            var s = Skeleton.Slots.Items[idx];
            if (s == null) return;
            /* 【游戏真值 2026-11-20，Bug5 修复】GSpineCGObj.SetSlot @0x2864c70 四分支：
             *   show,close=1 → 附件 null 才 SetToSetupAttachment；slot.a=1 硬切（0x2864e18）
             *   show,close=0 → 同上装附件；FadeAlpha(a→1.0, 0.3s)（0x2864fec-0x2865018）
             *   hide,close=1 → slot.a=0 + Attachment=null + slotStateAy 置 1（0x2864fd4-0x2864fe8）
             *   hide,close=0 → 只 FadeAlpha(a→0.0, 0.3s)，不动附件；slotStateAy 清 0（0x2864ffc）
             * closeAttachment 语义 = "要不要摘附件"，不是时间；第三参严格 ==1 归一
             * （0x02164770 cmp w9,#1 / cset eq，savg11683 的 44700 → false）。
             * 0.3f 常量在 0xbe1aec。软切是 0.3s 交叉淡化——旧实现瞬切，op25 组团换装
             * （savg11683 pc100-108 胸衣 L2/R2/Cloth2 淡出 + R1/Nipple 淡入）在播放器里
             * 变成"半个胸突然消失、下一帧突然恢复"。 */
            if (visible)
            {
                // 真值：if (slot.Attachment == null) slot.SetToSetupAttachment(); —— 与 close 无关
                if (s.Attachment == null) SetSetupAttachment(idx);
                if (close) { s.A = 1; KillSlotAlpha(s); }   // 硬切（0x2864e14 str 1.0f）+ 掐同槽旧补间
                else StartSlotAlpha(s, 1f);                 // FadeAlpha(→1, 0.3s)
                hardHidden.Remove(slotArg);                 // 显示/软隐藏都清位（0x286501c）
            }
            else
            {
                if (close)
                {
                    s.A = 0;
                    s.Attachment = null;                    // 0x2864fd8 set_Attachment(null)
                    KillSlotAlpha(s);                       // 掐同槽旧补间（否则下帧把 a 拉回去）
                    hardHidden.Add(slotArg);                // 0x2864fe4 SetBit0_n(...,1)
                }
                else
                {
                    StartSlotAlpha(s, 0f);                  // FadeAlpha(→0, 0.3s)，不动附件
                    hardHidden.Remove(slotArg);             // 软隐藏同样清位
                }
            }
            if (!quiet)
                LogFn($"[op25] Slot_{slotArg:D2} -> #{idx + 1} {s.Data.Name} {(visible ? "show" : "hide")}"
                    + $"{(close ? "（硬切）" : "（软切 0.3s 淡化）")}");
        }

        /* op25 软切（close=false）的 0.3s alpha 补间（真值 DOTweentUtil.FadeAlpha(Slot,...,0.3f,...)，
         * setter 只写 Slot.a @0x025909ac str s0,[x8,#0x2c]。由 Runner 的帧循环驱动
         * UpdateSlotAlphas（Play 模式 CgPlayerBootstrap.Update / 无头 CgHeadlessSession.Frame）。 */
        sealed class SlotAlphaTween { public Spine.Slot slot; public float from, to; public double t0; }
        const double SlotFadeMs = 300;                            // 0xbe1aec = 0.3f
        readonly List<SlotAlphaTween> slotAlphaTweens = new List<SlotAlphaTween>();

        void StartSlotAlpha(Spine.Slot s, float to)
        {
            // 同槽旧补间直接覆盖（真值 DOTween 同目标会新建 tween；显示语义取最新指令）
            KillSlotAlpha(s);
            if (Math.Abs(s.A - to) < 0.001f) { s.A = to; return; }
            slotAlphaTweens.Add(new SlotAlphaTween { slot = s, from = s.A, to = to, t0 = CgCameraFx.ClockMs });
        }

        void KillSlotAlpha(Spine.Slot s) => slotAlphaTweens.RemoveAll(t => ReferenceEquals(t.slot, s));

        public void UpdateSlotAlphas(double now)
        {
            for (int i = slotAlphaTweens.Count - 1; i >= 0; i--)
            {
                var t = slotAlphaTweens[i];
                float k = Mathf.Clamp01((float)((now - t.t0) / SlotFadeMs));
                t.slot.A = t.from + (t.to - t.from) * k;
                if (k >= 1f) slotAlphaTweens.RemoveAt(i);
            }
        }

        public int SlotAlphaTweenCount => slotAlphaTweens.Count;

        public List<(int idx, string name, float a, string att)> VisibleInfo()
        {
            var list = new List<(int, string, float, string)>();
            for (int i = 0; i < Skeleton.Slots.Count; i++)
            {
                var s = Skeleton.Slots.Items[i];
                if (s.A < 1 || s.Attachment == null)
                    list.Add((i + 1, s.Data.Name, s.A, s.Attachment?.Name));
            }
            return list;
        }

        // ------------------------------------------------------------ op64/65 组合皮肤

        // op64：CombineSkin(obj, args0) → customSkin.AddSkin(Face_nn)，只叠加不生效
        public void CombineSkin(int skinId)
        {
            string name = $"Face_{skinId:D2}";
            var skin = Skeleton.Data.FindSkin(name);
            if (skin == null) { LogFn($"[combine] missing {name}（游戏里同样什么都不做）"); return; }
            if (customSkin == null) customSkin = new Spine.Skin("custom");
            customSkin.AddSkin(skin);
            LogFn($"[combine] + {name}");
        }

        // op65：ApplyCombinedSkin —— SetSkin(customSkin) + 装 setup 附件 + Apply + 复位硬关 + Clear
        public void ApplyCombinedSkin()
        {
            bool has = customSkin != null && customSkin.Attachments != null && customSkin.Attachments.Count > 0;
            Skeleton.SetSkin(has ? customSkin : null);       // null → 回落 defaultSkin
            for (int i = 0; i < Skeleton.Slots.Count; i++) SetSetupAttachment(i);
            State.Apply(Skeleton);
            int restored = 0;
            foreach (var slotNo in hardHidden)
            {
                int k = slotNo - 1;
                if (k < 0 || k >= slotIdxList.Count) continue;
                var s = Skeleton.Slots.Items[slotIdxList[k]];
                if (s != null) { s.Attachment = null; restored++; }
            }
            if (customSkin != null) customSkin.Clear();
            LogFn($"[combine] apply {(has ? "（用组合皮肤）" : "（回落 default）")}，硬关复位 {restored} 个");
            // op64/65 组合皮肤同样会重挂附件/材质，统一兜一遍
            ReapplyCensorStrip();
        }

        // ------------------------------------------------------------ 探针

        public string CurrentAnimation()
        {
            var e = State?.GetCurrent(0);
            return e?.Animation?.Name;
        }
    }
}
