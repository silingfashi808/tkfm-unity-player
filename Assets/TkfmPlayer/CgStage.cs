// 舞台：三相机分层渲染 + 背景层/遮罩层 + 材质回退 + 帧抓取。
//
// 层级（对齐 web 播放器 [avgBgLayer, bgLayer, maskSprite, worldLayer] + 顶上的 FX/对白）：
//   BgCamera (ortho, depth -10, 清屏黑)  : Layer20 —— avgBg(op9) / op33 BgMask
//   CgCamera (persp, depth -9, 清深度)   : Layer21 —— CG 骨架 + 页面背景四边形（prefab
//       Background 节点，CgPage.SetupPageBackgrounds 启用；op22/28 roll、op20 pan、
//       op21 push、op27 fov 全部同时作用于 spine 与背景——游戏同构，背景随镜头转）
//   UiCanvas (ScreenSpaceCamera, depth -8): Layer22 —— fade/flash/百叶窗/弹幕/对白/HUD
// 逻辑分辨率 720×H：ortho 相机 orthographicSize=H/2 → 1 world unit = 1 逻辑像素。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgStage
    {
        public const int LayerBg = 20, LayerCg = 21, LayerUi = 22;

        public Camera bgCamera, cgCamera, uiCamera;
        public Transform worldRoot;          // CG prefab 的父节点（= GSpineCGObj.transCG）
        public CgCameraFx camFx;

        SpriteRenderer avgBgSprite, pageBgSprite, maskSprite;
        Sprite avgBgSpriteRef;               // avgBgSprite 当前持有的程序创建 Sprite（ClearPngCache 前销毁）
        Sprite whiteSprite;
        readonly Dictionary<string, Texture2D> pngCache = new Dictionary<string, Texture2D>();

        /* ---- 材质 ↔ Stage PNG 生命周期（F1，2026-11-12） --------------------------------
         * FixAllMaterialsInPlace 是"就地"改共享材质（图集页/blend 表/renderer 共享同一对象），
         * 因此共享材质会长期持有 Stage.LoadPng 创建的贴图。若图鉴清场只清 pngCache 字典，
         * 贴图仍被材质引用 → 永不释放；下次又新建一张 → 长会话单调增长；而且 shader 已回退的
         * 材质会被 FixAllMaterialsInPlace 的 isSupported 门槛跳过，永远用旧贴图。
         * 修法：登记每个被就地回退的材质（材质 → 运行时 PNG 路径 / 原贴图 / 所属 pageDir）。
         *   - 清场：把 mainTexture 还原成**原贴图**（bundle 资源，不销毁），标记 attached=false；
         *   - 再装载：当前 pageDir 的登记材质即使 shader 已 supported 也重走回退/重绑，
         *     由 LoadPng 重新解码并赋回；其它 pageDir 的登记材质不动（避免把历史页全量重载）。
         * 只销毁 Stage 自己 LoadPng 创建的贴图；bundle 原贴图与 CgParticles.BlobTex 不碰。 */
        sealed class PngBinding
        {
            public string path;
            public Texture bound;             // 当前绑定的 Stage PNG（清场后置 null）
            public bool attached;
        }
        /* 【跨页污染修复 2026-11-13】键必须是 (Material, pageDir)，不能只用 Material：
         * SharedBundles + AssetBundle.LoadAllAssets<GameObject>() 让同一 bundle 里**所有 prefab
         * 的材质**在装第一页时就全进对象池，并且同一 Material 会被多个 prefab 共用
         * （cg10031/cg10032 共用 CG10003_* 的图集材质，cg11961/62/63 共用 M_CG_Mosaic）。
         * 单键登记时 pageDir 只在首次写入、之后再不更新 → 先装的页把 pageDir 钉死，
         * 后装的页 NeedsPngRebind 恒 false、GetPngBindingPath 又返回旧页路径 → 永远拿不到
         * 自己的 straight-alpha PNG，主贴图停在无 alpha 的 ETC_RGB4，透明区露出图集中的
         * 黑/白/红/黄 → 用户报告的"透明层变黑/白、四色混乱"。 */
        readonly Dictionary<(Material mat, string pageDir), PngBinding> pngBindings
            = new Dictionary<(Material, string), PngBinding>();
        /* 每个材质**真正的 bundle 原贴图**单独记（第一次拿到非 Stage PNG 时写入）。
         * 不能存在 PngBinding 里：一页材质被多页共用时，后一页登记时 m.mainTexture 已经是
         * 前一页的 Stage PNG，逐条目记录会把已销毁的 PNG 当成还原目标。 */
        readonly Dictionary<Material, Texture> pngOriginals = new Dictionary<Material, Texture>();

        public int PngBindingCount { get { PrunePngBindings(); return pngBindings.Count; } }
        public int PngAttachedCount
        {
            get
            {
                int n = 0;
                foreach (var kv in pngBindings) if (kv.Value.attached && kv.Key.mat != null) n++;
                return n;
            }
        }

        bool IsStagePng(Texture t)
        {
            if (!(t is Texture2D t2)) return false;
            foreach (var kv in pngCache) if (ReferenceEquals(kv.Value, t2)) return true;
            return false;
        }

        void PrunePngBindings()
        {
            var dead = new List<(Material, string)>();
            foreach (var kv in pngBindings) if (kv.Key.mat == null) dead.Add(kv.Key);
            foreach (var k in dead) pngBindings.Remove(k);
            var deadMats = new List<Material>();
            foreach (var kv in pngOriginals) if (kv.Key == null) deadMats.Add(kv.Key);
            foreach (var m in deadMats) pngOriginals.Remove(m);
        }

        /// <summary>该材质在指定 pageDir 下的登记路径（跨页不串；未登记返回 null）。</summary>
        public string GetPngBindingPath(Material m, string pageDir)
        {
            if (m == null) return null;
            return pngBindings.TryGetValue((m, pageDir ?? ""), out var b) ? b.path : null;
        }

        /// <summary>任意 pageDir 下的登记路径（仅诊断用；判定重绑请用带 pageDir 的重载）。</summary>
        public string GetAnyPngBindingPath(Material m)
        {
            if (m == null) return null;
            foreach (var kv in pngBindings)
                if (kv.Key.mat == m) return kv.Value.path;
            return null;
        }

        /// <summary>该材质是否曾被本 Stage 回退/绑定过（任意页）。</summary>
        public bool HasAnyPngBinding(Material m)
        {
            if (m == null) return false;
            if (pngOriginals.ContainsKey(m)) return true;
            foreach (var kv in pngBindings) if (kv.Key.mat == m) return true;
            return false;
        }

        /* 该材质在指定 pageDir 下是否必须重走回退/绑定：
         *   - 本页有登记且已解绑 → 是（清场后重绑）；
         *   - 本页没有登记，但这个材质被我们改过 shader（任意页登记过）→ 是。
         *     共享 Material 的 shader 已经是 Spine/Skeleton（isSupported=true），
         *     若此时只因"本页没登记"就跳过，它就会一直停在无 alpha 的 ETC_RGB4 上
         *     —— 这正是跨页污染的第二种形态。 */
        public bool NeedsPngRebind(Material m, string pageDir)
        {
            if (m == null) return false;
            if (pngBindings.TryGetValue((m, pageDir ?? ""), out var b)) return !b.attached;
            return HasAnyPngBinding(m);
        }

        public bool IsPngAttached(Material m, string pageDir = null)
        {
            if (m == null) return false;
            if (pageDir != null) return pngBindings.TryGetValue((m, pageDir), out var b) && b.attached;
            foreach (var kv in pngBindings) if (kv.Key.mat == m && kv.Value.attached) return true;
            return false;
        }

        /// <summary>验收用：取一条登记材质（优先 attached 的），用于跨"装载-清场"周期检查重绑。</summary>
        public bool TryGetFirstPngBinding(out Material mat, out string path, out bool attached)
        {
            PrunePngBindings();
            foreach (var kv in pngBindings)
                if (kv.Key.mat != null && kv.Value.attached)
                {
                    mat = kv.Key.mat; path = kv.Value.path; attached = true;
                    return true;
                }
            foreach (var kv in pngBindings)
            {
                if (kv.Key.mat == null) continue;
                mat = kv.Key.mat; path = kv.Value.path; attached = kv.Value.attached;
                return true;
            }
            mat = null; path = null; attached = false;
            return false;
        }

        /* 登记 (材质, 页) 的绑定。original 只在"当前主贴图不是 Stage PNG"时记为该材质的
         * bundle 原贴图（同一材质只记第一次，多页共用时不会被后续页的 Stage PNG 覆盖）。 */
        public void BindMaterialPng(Material m, string path, Texture original, string pageDir, Texture2D tex)
        {
            if (m == null || tex == null) return;
            if (!pngOriginals.ContainsKey(m) && !IsStagePng(original)) pngOriginals[m] = original;
            var key = (m, pageDir ?? "");
            if (!pngBindings.TryGetValue(key, out var b)) pngBindings[key] = b = new PngBinding();
            b.path = path;
            b.bound = tex;
            b.attached = true;
            m.mainTexture = tex;
        }

        void UnbindAllMaterialPng()
        {
            PrunePngBindings();
            foreach (var kv in pngBindings)
            {
                var m = kv.Key.mat;
                var b = kv.Value;
                if (m == null) continue;
                // 还原 bundle 原贴图（不属于 Stage，绝不销毁）；没有原贴图则置 null。
                if (ReferenceEquals(m.mainTexture, b.bound) || b.bound == null)
                    m.mainTexture = pngOriginals.TryGetValue(m, out var orig) ? orig : null;
                b.bound = null;
                b.attached = false;
            }
        }

        public int ViewW = 720, ViewH = 1600;
        public string DefaultAspect = "20:9";
        public static readonly (string key, float ratio)[] Aspects =
        {
            ("21:9", 21f / 9f), ("20:9", 20f / 9f), ("18:9", 18f / 9f), ("17:9", 17f / 9f),
        };

        /* ---- 画面自适应（2026-11-09，web main.js layoutStage() 等价）----------------
         * 逻辑画幅固定 ViewW×ViewH（默认 720×1600 = 20:9）；真机屏幕可能是任意比例。
         * Unity 的 Camera.aspect 默认按「整屏」宽高比自动计算，即使相机 rect 不是全屏也一样
         * （docs.unity3d.com/ScriptReference/Camera-aspect.html）。旧代码只把 bg/ui 两台正交相机的
         * aspect 钉成 ViewW/ViewH、rect 却仍是全屏，于是 1080×1920(16:9) 上整张画面被横向拉
         * 0.5625/0.45=1.25 倍：对白框、角色层、fade/flash 全要素变形，CG 相机又按屏幕比例另算，
         * 三层取景互不一致。
         * 修法：三台相机的 rect 统一收进「画面区」（等比 contain、居中），aspect 显式钉成
         * ViewW/ViewH；画面区之外由一台 depth 最低的清屏相机涂黑。渲染/镜头/包围盒计算
         * 仍全部用逻辑尺寸，与 web 的「渲染器尺寸始终等于 VIEW」同义。
         * 无头批跑必须保持关闭：抓帧 RT 与像素断言都以 ViewW×ViewH 全幅为准。 */
        public bool ScreenFit;                       // 仅非无头（真机 / Play 模式）开启
        public Rect Viewport { get; private set; } = new Rect(0, 0, 1, 1);        // 归一化相机 rect
        public Rect ViewportPixels { get; private set; } = new Rect(0, 0, 1, 1);  // 屏幕像素（左下原点）
        Camera clearCamera;                          // 全屏黑底，只在有留边时启用
        int fitW = -1, fitH = -1;
        static readonly Rect FullRect = new Rect(0, 0, 1, 1);
        struct CamVp { public Camera cam; public Rect rect; public float aspect; }
        readonly List<CamVp> offscreenSaved = new List<CamVp>();
        bool offscreenClearWasOn;

        public CgPage Page;                  // 当前页（null = 无 CG）
        public bool worldVisible = true;     // op16 同 id 切换的显隐
        public Bounds? pageBounds;           // setup pose 世界 AABB（contain 取景 + 探针）

        public CgData Data => data;   // 供 CgPage 访问（只读）
        CgData data;
        readonly Dictionary<string, AssetBundle> bundles = new Dictionary<string, AssetBundle>();
        public readonly List<string> Log = new List<string>();
        public Action<string> LogFn = s => { };

        public CgStage(CgData data, CgCameraFx camFx)
        {
            this.data = data;
            this.camFx = camFx;
            Build();
        }

        // ------------------------------------------------------------ 场景搭建

        void Build()
        {
            // ---- 垫底清屏相机：三台相机只画居中画面区时，用纯黑铺满其余区域（letter/pillar box）
            clearCamera = NewCamera("FitClearCamera", -100, CameraClearFlags.SolidColor, Color.black, 0);
            clearCamera.orthographic = true;
            clearCamera.enabled = false;             // 无留边时不需要多一次清屏
            // ---- BG 相机
            bgCamera = NewCamera("BgCamera", -10, CameraClearFlags.SolidColor, new Color(0, 0, 0, 0), 1 << LayerBg);
            bgCamera.orthographic = true;
            // ---- CG 相机
            cgCamera = NewCamera("CgCamera", -9, CameraClearFlags.Depth, default, 1 << LayerCg);
            cgCamera.orthographic = false;
            cgCamera.allowMSAA = true;
            // ---- worldRoot（transCG）
            var wr = new GameObject("TransCG") { layer = LayerCg };
            worldRoot = wr.transform;
            worldRoot.SetParent(cgCamera.transform.parent == null ? null : null, false);
            worldRoot.SetParent(null, false);
            worldRoot.position = Vector3.zero;

            camFx.cam = cgCamera;
            camFx.worldRoot = worldRoot;

            // ---- 背景层精灵
            /* 【2026-12-03 实机反馈「角色鉴赏屏幕正中一个白点」】三张精灵建出来就带 4×4 白
             * 占位贴图，SpriteRenderer 默认 enabled=true → 未装载任何背景时，世界原点
             * (0,0)=画面正中会画出一个 4×4 白点（角色鉴赏页没有全屏底图，深色底上最明显）。
             * 占位贴图只服务于 Fit/尺寸口径；真正上屏必须由 SetAvgBg / AttachPage 打开。
             * mask 原本就关，这里把 avg/page 一并归位。 */
            whiteSprite = MakeSprite(MakeWhiteTex());
            avgBgSprite = NewSprite("AvgBg", z: 0, order: -10);
            pageBgSprite = NewSprite("PageBg", z: 1, order: 0);
            maskSprite = NewSprite("BgMask", z: 2, order: 10);
            avgBgSprite.enabled = false;
            pageBgSprite.enabled = false;
            maskSprite.color = new Color(0, 0, 0, 0);
            maskSprite.enabled = false;

            // ---- UI 相机 + 画布
            var uiGo = new GameObject("UiCamera") { layer = LayerUi };
            uiCamera = uiGo.AddComponent<Camera>();
            uiCamera.orthographic = true;
            uiCamera.orthographicSize = ViewH / 2f;
            uiCamera.clearFlags = CameraClearFlags.Depth;
            uiCamera.cullingMask = 1 << LayerUi;
            uiCamera.depth = -8;
            uiCamera.nearClipPlane = -100f;
            uiCamera.farClipPlane = 200f;
            uiCamera.transform.position = new Vector3(0, 0, -50);
            canvasUiCamera = uiCamera;
            var canvasGo = new GameObject("UiCanvas") { layer = LayerUi };
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = uiCamera;
            canvas.sortingOrder = 0;
            canvasGo.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            UiRoot = canvasGo.transform;

            /* 画布矩形钉在 ViewW×ViewH 逻辑单位（2026-11-07，D31 收尾）。
             * ScreenSpaceCamera 画布的 rect 默认跟随渲染目标的像素高：无头 RT(1600) → 正确；
             * 设备模拟器 / 真机全屏(≈2712) → rect 2712 → 挂在画布下的角色层按 1600/2712=59%
             * 缩水 = 目视「角色 spine 比游戏小一号」（对白按 1242 宽自适应、CG 相机不挂画布，
             * 所以只有角色错）。等价真值：游戏 NGUI UIRoot=2688 与设备像素无关。
             * 做法：去掉默认 CanvasScaler（ConstantPixelSize 的 rect=屏幕像素），改为每次画布
             * 渲染前把 canvas.scaleFactor 同步为 渲染目标像素高/ViewH —— RT 渲染时
             * pixelHeight=RT 高（headless 抓帧保持 720×1600 口径），屏幕渲染时=窗口高。 */
            var canvasRef = canvas;
            Camera camRef = uiCamera;
            CgStage stageRef = this;
            /* 【2026-11-26 性能】这个回调每帧都会进，而 canvas.scaleFactor 的 setter 会让
             * Canvas 变脏 → 整张画布重建（所有 UI 元素重新布局 + 重新合批）。分辨率没变的
             * 绝大多数帧里这个值根本不变，比一下就能整帧跳过。像素输出完全一致。 */
            float lastScaleFactor = -1f;
            Canvas.willRenderCanvases += () =>
            {
                if (canvasRef == null || camRef == null) return;
                float h = Mathf.Max(1f, camRef.pixelHeight);
                // 画面区纵向留边时 pixelHeight 未必等于画面区像素高，直接用 ViewportPixels
                // 保证画布 rect 始终回到 ViewW×ViewH 逻辑单位（对白按 720/1242 缩放）。
                // 无头 / RT 抓帧仍走原来的 pixelHeight 口径，像素断言不受影响。
                if (stageRef.ScreenFit && camRef.targetTexture == null)
                    h = Mathf.Max(1f, stageRef.ViewportPixels.height);
                float sf = h / (float)stageRef.ViewH;
                if (Mathf.Approximately(sf, lastScaleFactor)) return;
                lastScaleFactor = sf;
                canvasRef.scaleFactor = sf;
            };
            canvas.scaleFactor = Mathf.Max(1f, uiCamera.pixelHeight) / (float)ViewH;

            ApplyViewSize();

            // op12 17/18 的画面位移落点：UiCamera 平移（1 unit = 1 逻辑像素）
            camFx.screenShake = (dx, dy) =>
            {
                if (canvasUiCamera != null)
                    canvasUiCamera.transform.localPosition = new Vector3(dx, dy, -50f);
            };
        }

        UnityEngine.Camera canvasUiCamera;
        public Transform UiRoot { get; private set; }

        Camera NewCamera(string name, int depth, CameraClearFlags flags, Color bg, int mask)
        {
            var go = new GameObject(name);
            var c = go.AddComponent<Camera>();
            c.clearFlags = flags;
            c.backgroundColor = bg;
            c.cullingMask = mask;
            c.depth = depth;
            c.nearClipPlane = 0.01f;
            c.farClipPlane = 5000f;
            c.transform.position = new Vector3(0, 0, -100);
            return c;
        }

        SpriteRenderer NewSprite(string name, float z, int order)
        {
            var go = new GameObject(name) { layer = LayerBg };
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = whiteSprite;
            sr.sortingOrder = order;
            go.transform.position = new Vector3(0, 0, z);
            return sr;
        }

        static Texture2D MakeWhiteTex()
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
            var px = new Color32[16];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            t.SetPixels32(px);
            t.Apply(false, true);
            t.name = "white";
            return t;
        }

        Sprite MakeSprite(Texture2D tex)
        {
            return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
        }

        // ------------------------------------------------------------ 画幅

        public bool SetAspect(string key)
        {
            foreach (var (k, ratio) in Aspects)
            {
                if (k != key) continue;
                ViewH = Mathf.RoundToInt(ViewW * ratio);
                DefaultAspect = key;
                ApplyViewSize();
                FitBackground();
                FitAvgBg();
                FitMask();
                camFx.viewAspect = (float)ViewW / ViewH;
                pageBounds = null;                  // contain 依赖画幅，必须重算
                camFx.ApplyTransform();
                LogFn($"[view] {k} -> {ViewW}x{ViewH}");
                return true;
            }
            return false;
        }

        void ApplyViewSize()
        {
            float halfH = ViewH / 2f;
            foreach (var c in new[] { bgCamera, uiCamera })
            {
                if (c == null) continue;
                c.orthographicSize = halfH;
                c.aspect = (float)ViewW / ViewH;
            }
            camFx.viewAspect = (float)ViewW / ViewH;
            // 切画幅后画面区比例也变了，必须重算 rect（contain 取景依赖 camFx.viewAspect）。
            if (ScreenFit) ApplyScreenFit(fitW, fitH);
        }

        /// <summary>等比 contain：把 viewW×viewH 画幅居中放进 screenW×screenH，返回归一化相机 rect。</summary>
        public static Rect ComputeViewport(int viewW, int viewH, int screenW, int screenH)
        {
            if (viewW <= 0 || viewH <= 0 || screenW <= 0 || screenH <= 0) return FullRect;
            float v = (float)viewW / viewH;
            float s = (float)screenW / screenH;
            if (Mathf.Approximately(v, s)) return FullRect;
            return s > v
                ? new Rect((1f - v / s) * 0.5f, 0f, v / s, 1f)      // 屏更宽 → 左右补边
                : new Rect(0f, (1f - s / v) * 0.5f, 1f, s / v);       // 屏更高 → 上下补边
        }

        /// <summary>按当前屏幕尺寸重排三台相机的视口。返回 true = 有留边（黑底已启用）。</summary>
        public bool ApplyScreenFit(int screenW, int screenH)
        {
            fitW = screenW; fitH = screenH;
            if (!ScreenFit || screenW <= 0 || screenH <= 0)
            {
                Viewport = FullRect;
                ViewportPixels = new Rect(0, 0, Mathf.Max(1, screenW), Mathf.Max(1, screenH));
                foreach (var c in new[] { bgCamera, cgCamera, uiCamera }) if (c != null) c.rect = Viewport;
                if (clearCamera != null) clearCamera.enabled = false;
                return false;
            }
            var r = ComputeViewport(ViewW, ViewH, screenW, screenH);
            Viewport = r;
            /* 分屏极端窗口（如 300×1600 / 1600×300 甚至 1×1）下 r.width*r.screenW 仍是正的，
             * 但浮点取整后可能逼近 0；ViewportPixels 会被 willRenderCanvases 的
             * Mathf.Max(1f, ViewportPixels.height) 与 InsideView.Contains 使用，这里把宽高
             * 钳到 >=1px 与那条兜底同口径。注意：相机 rect 仍用纯归一化 r（contain 语义不变），
             * 钳制只作用于像素口径的 ViewportPixels，不改取景。 */
            float pw = Mathf.Max(1f, r.width * screenW);
            float ph = Mathf.Max(1f, r.height * screenH);
            ViewportPixels = new Rect(Mathf.Max(0f, r.x * screenW), Mathf.Max(0f, r.y * screenH), pw, ph);
            // ViewH 恒 >=1（默认 1600，SetAspect 取 720*ratio>=1360），仍用 Max 兜住任何
            // 外部把 ViewH 置 0 的病态情况，避免 aspect 除零得到 NaN/Infinity 污染相机。
            float viewAspect = (float)ViewW / Mathf.Max(1, ViewH);
            foreach (var c in new[] { bgCamera, cgCamera, uiCamera })
            {
                if (c == null) continue;
                c.rect = r;
                // 关键：aspect 默认值按整屏比例算（与 rect 无关），不显式钉住就会把画面区内容再拉一次。
                c.aspect = viewAspect;
            }
            bool bars = r.width < 0.999f || r.height < 0.999f;
            if (clearCamera != null) { clearCamera.rect = FullRect; clearCamera.enabled = bars; }
            return bars;
        }

        /// <summary>屏幕点（左下原点）是否落在画面区内；黑边上的点击不应推进剧本。</summary>
        public bool InsideView(Vector2 screenPoint) => !ScreenFit || ViewportPixels.Contains(screenPoint);

        // 抓帧走 RT：Camera.rect 同样作用于 RT，必须临时恢复满视口，抓完还原（含 aspect）。
        void BeginOffscreen()
        {
            offscreenSaved.Clear();
            foreach (var c in new[] { bgCamera, cgCamera, uiCamera })
            {
                if (c == null) continue;
                offscreenSaved.Add(new CamVp { cam = c, rect = c.rect, aspect = c.aspect });
                c.rect = FullRect;
            }
            offscreenClearWasOn = clearCamera != null && clearCamera.enabled;
            if (clearCamera != null) clearCamera.enabled = false;
        }

        void EndOffscreen()
        {
            foreach (var s in offscreenSaved) { s.cam.rect = s.rect; s.cam.aspect = s.aspect; }
            offscreenSaved.Clear();
            if (clearCamera != null) clearCamera.enabled = offscreenClearWasOn;
        }

        // ------------------------------------------------------------ 背景层

        void Fit(SpriteRenderer sr, int texW, int texH)
        {
            if (sr == null) return;
            float s = Mathf.Max((float)ViewW / texW, (float)ViewH / texH);   // cover
            sr.transform.localScale = new Vector3(s, s, 1);
            sr.transform.localPosition = new Vector3(0, 0, sr.transform.localPosition.z);
        }

        public void FitBackground()
        {
            if (pageBgSprite == null || !pageBgSprite.enabled) return;
            Fit(pageBgSprite, pageBgSprite.sprite.texture.width, pageBgSprite.sprite.texture.height);
        }

        public void FitAvgBg()
        {
            if (avgBgSprite == null || !avgBgSprite.enabled) return;
            Fit(avgBgSprite, avgBgSprite.sprite.texture.width, avgBgSprite.sprite.texture.height);
        }

        // op9 ChangeBgPic / 开场 initBg 共用的落点：SetBGPic(id) → bg{0:D4}。
        // id 找不到 = 空白（真值贴图 null）。AvgBgLoaded 供探针/剧本级断言读取（两侧同名标记 [bg] set）。
        public string AvgBgLoaded { get; private set; }   // 当前已装载的 bgNNNN；未装载/清空 = null

        public bool SetAvgBg(int id)
        {
            string name = $"bg{id:D4}";
            string p = data.AvgBgPath(name);
            var tex = LoadPng(p);
            if (tex == null)
            {
                if (avgBgSprite != null) avgBgSprite.enabled = false;
                AvgBgLoaded = null;
                LogFn($"[bg] 未导出 {name}（真值此时贴图为 null）");
                return false;
            }
            var sp = MakeSprite(tex);
            if (avgBgSpriteRef != null && avgBgSpriteRef != sp) DestroyNow(avgBgSpriteRef);
            avgBgSpriteRef = sp;
            avgBgSprite.sprite = sp;
            avgBgSprite.enabled = true;
            FitAvgBg();
            AvgBgLoaded = name;
            LogFn($"[bg] set {name}");
            return true;
        }

        public void ClearAvgBg()
        {
            if (avgBgSprite != null) avgBgSprite.enabled = false;
            AvgBgLoaded = null;
        }

        /* 【F1 图鉴加载批量清理】销毁 pngCache 里的直通贴图。
         * 调用顺序必须由上层保证：先销毁/隐藏当前页与隐藏页（CgRunner.ReleaseForGallery），
         * 再清 avg 背景 Sprite/材质，最后才到这里。
         * 清场前先把登记材质的 mainTexture 还原成 bundle 原贴图并标记 attached=false，
         * 这样 Stage PNG 没有任何材质引用，可以全部销毁；下一次装载同一 pageDir 时
         * FixAllMaterialsInPlace 会因 NeedsPngRebind 重新 LoadPng + 绑回。
         * 只销毁 Stage.LoadPng 创建的贴图；SharedBundles / bundle 原贴图 / BlobTex 不碰。 */
        public (int destroyed, int kept) ClearPngCache()
        {
            // 程序创建的背景 Sprite 先断开对贴图的引用（Sprite 不是 Material，不在登记表里）。
            if (avgBgSpriteRef != null) { DestroyNow(avgBgSpriteRef); avgBgSpriteRef = null; }
            if (avgBgSprite != null) avgBgSprite.sprite = null;

            UnbindAllMaterialPng();       // 材质改回原贴图，让下面可以真正释放 Stage PNG

            int destroyed = 0;
            foreach (var kv in pngCache)
            {
                var t = kv.Value;
                if (t == null) continue;
                DestroyNow(t);
                destroyed++;
            }
            pngCache.Clear();
            ClearComposedTextures();      // _AlphaTex 合成贴图同样由 Stage 持有
            /* 清场后 bound 已为 null 的条目不会再被重绑（同一页下次装载会重新登记并绑定），
             * 直接移除，避免长会话里字典按"见过的 (材质,页) 组合数"无界增长。
             * pngOriginals（bundle 原贴图，常驻 SharedBundles）保留，供下次 unbind 还原。 */
            var stale = new List<(Material, string)>();
            foreach (var kv in pngBindings) if (kv.Value.bound == null) stale.Add(kv.Key);
            foreach (var k in stale) pngBindings.Remove(k);
            LogFn($"[cache] pngCache 清理：销毁 {destroyed}，登记条目清空（下次按 pageDir 重绑）");
            return (destroyed, 0);
        }

        public int PngCacheCount => pngCache.Count;

        /// <summary>验收用：当前 Stage 持有的 PNG 贴图实例 ID（记录到 smoke JSON，证明每次清场归零）。</summary>
        public int[] PngCacheInstanceIds()
        {
            var list = new List<int>(pngCache.Count);
            foreach (var kv in pngCache) if (kv.Value != null) list.Add(kv.Value.GetInstanceID());
            return list.ToArray();
        }

        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
        }

        // 页背景：2026-11-08 起由 prefab 的 Background 节点直出（CgPage.SetupPageBackgrounds，
        // 世界空间四边形挂在 Page.Root 下，随 CG 相机 roll/pan/push/fov 一起动——游戏同构）。
        // 本方法只负责清掉旧的正交精灵路径（页背景不再走 bgCamera，避免与四边形叠画）。
        public void SetPageBackground(PageMeta page)
        {
            if (pageBgSprite != null)
            {
                pageBgSprite.enabled = false;
            }
        }

        public void ClearPageBackground()
        {
            if (pageBgSprite != null) pageBgSprite.enabled = false;
        }

        // 探针用：bg 相机层的三个精灵整体显隐（粒子渲染检查要把背景清干净）
        public (bool avg, bool page, bool mask) BgLayerState() =>
            (avgBgSprite != null && avgBgSprite.enabled,
             pageBgSprite != null && pageBgSprite.enabled,
             maskSprite != null && maskSprite.enabled);

        public void SetBgLayersVisible(bool v)
        {
            if (avgBgSprite != null) avgBgSprite.enabled = v && avgBgSprite.sprite != null;
            if (pageBgSprite != null) pageBgSprite.enabled = v && pageBgSprite.sprite != null;
            if (maskSprite != null && !v) maskSprite.enabled = false;
        }

        public void RestoreBgLayers(bool avg, bool page, bool mask)
        {
            if (avgBgSprite != null) avgBgSprite.enabled = avg && avgBgSprite.sprite != null;
            if (pageBgSprite != null) pageBgSprite.enabled = page && pageBgSprite.sprite != null;
            if (maskSprite != null) maskSprite.enabled = mask;
        }

        // op33 BgMask：整屏实色四边形（ImgBGMask 无贴图，只被 color 染色）
        public void ApplyBgMask(float r, float g, float b, float a)
        {
            if (a <= 0.001f) { maskSprite.enabled = false; return; }
            FitMask();
            maskSprite.enabled = true;
            maskSprite.color = new Color(r / 255f, g / 255f, b / 255f, a);
        }

        // 遮罩铺满画幅（白贴图 4px → 拉到 ViewW×ViewH；画幅切换后重算）
        public void FitMask()
        {
            if (maskSprite == null || whiteSprite == null) return;
            maskSprite.transform.localScale = new Vector3((float)ViewW / whiteSprite.texture.width, (float)ViewH / whiteSprite.texture.height, 1);
        }

        public Color BgMaskColor => maskSprite.enabled ? maskSprite.color : new Color(0, 0, 0, 0);

        // ------------------------------------------------------------ bundle / prefab

        // 进程级 AssetBundle 缓存（2026-11-04）：Unity 同一进程里同一内容的 bundle 只能
        // LoadFromMemory 一次，第二次直接返回 null —— 多剧本批跑（CgPlayerCli --scripts）从
        // 第 2 个会话起，cb/粒子库/上一会话已载过的 bundle 全部"加载失败"（单剧本模式永远
        // 只跑一个会话，所以之前从没暴露）。无头批跑复用 bundle 对象是安全的：prefab 都是
        // Instantiate 出来的实例，源资产只读；编辑器域重载会清掉静态表。
        public static readonly Dictionary<string, AssetBundle> SharedBundles = new Dictionary<string, AssetBundle>();

        public static AssetBundle LoadBundleShared(string path, byte[] stripped)
        {
            if (SharedBundles.TryGetValue(path, out var cached) && cached) return cached;
            var loaded = AssetBundle.LoadFromMemory(stripped);
            if (loaded != null) SharedBundles[path] = loaded;
            return loaded;
        }

        /* 【2026-12-01 导入/更新前置释放】上面那条「同一内容只能载一次，第二次返回 null」的引擎事实
         * 不只影响多剧本批跑 —— 它也是实机「更新后角色变少」的根因：角色鉴赏把看过的那批 cb bundle
         * 常驻在 SharedBundles（进程缓存，从不 Unload），更新管线再用 LoadFromFile/LoadFromMemory
         * 打开同一文件时 Unity 直接返回 null（22 个 cb 包 + 8 个语音包全部"打不开"），
         * ScanCbSpines 随后把它们从 gallery.json 的 spines[] 里丢掉 → 单人 214→207、双人 5→3。
         * 导入/更新前调用本方法把缓存整体释放（数据根马上要重写，缓存本来就该作废）。
         * Unload(false)：已实例化的对象（首页 UI/上一页的贴图）保留资产，只释放 bundle 句柄，
         * 句柄释放后 Unity 的「同内容已加载」登记才消失，管线才能重新打开这些文件。 */
        public static int ReleaseSharedBundlesForImport()
        {
            int n = 0;
            foreach (var kv in SharedBundles)
            {
                if (kv.Value == null) continue;
                try { kv.Value.Unload(false); n++; } catch { /* 已卸载的句柄：忽略 */ }
            }
            SharedBundles.Clear();
            return n;
        }

        public AssetBundle LoadBundle(string bundleFile)
        {
            if (bundles.TryGetValue(bundleFile, out var ab) && ab) return ab;
            string path = data.BundlePath(bundleFile);
            if (SharedBundles.TryGetValue(path, out var shared) && shared)
            {
                bundles[bundleFile] = shared;
                return shared;
            }
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length > 8 && bytes[1] == 'U' && System.Text.Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS")
            {
                var b = new byte[bytes.Length - 1];
                Buffer.BlockCopy(bytes, 1, b, 0, b.Length);
                bytes = b;                               // 资源解密：1 字节前缀
            }
            var loaded = LoadBundleShared(path, bytes);
            if (loaded == null) throw new InvalidOperationException("AssetBundle.LoadFromMemory 失败: " + bundleFile);
            bundles[bundleFile] = loaded;
            LogFn($"[bundle] {bundleFile} loaded ({bytes.Length} B)");
            return loaded;
        }

        /* 预载用（2026-11-09）：把「读盘 + AssetBundle.LoadFromMemory + prefab 反序列化」
         * 提前到单独一帧，CgPage.Create 那一帧只剩 Instantiate / 材质回退 / PNG 解码。
         * 加载窗口因此多出一帧，Z 轴转圈在长同步操作之间能真正刷出来。
         * AssetBundle 与已加载资产都走 Unity 内部缓存，InstantiatePagePrefab 里再取一次很快。 */
        public void WarmPageBundle(PageMeta page)
        {
            if (page == null || string.IsNullOrEmpty(page.bundleFile)) return;
            var ab = LoadBundle(page.bundleFile);
            if (ab != null) ab.LoadAllAssets<GameObject>();
        }

        /* 【2026-11-26 首帧预热 · 实测驱动】
         * 背景：CgPage 创建后立刻 SetActive(false)，PlayerLoop 一次都不画它 ——
         * 贴图上传、shader 变体编译、spine mesh 首次提交这三件事全部堆到 op16
         * 首次上屏那一帧。Redmi 24069RA21C 实测该帧：60Hz 下 634ms、
         * 120Hz 下 750~1565ms（单帧），是用户感知最强的一段卡顿。
         *
         * 做法：在同一帧内「激活 → 手动生成 mesh → 离屏相机渲一次 → 关回」。
         * 渲染发生在帧末，主相机拍到的已经是关掉之后的状态，屏幕上不会闪。
         * loading 的 Blocker 是 alpha=0（只吞点击，见 CgLoadingUi.BuildUi），
         * 靠遮罩挡不住，所以必须离屏渲。
         *
         * 观感零损失：像素输出与原来完全一致，只是把成本从"起播首帧"提前到"loading 内"。
         * 代价是这一帧本身变长（等于原本要付的成本），它落在 loading 里而不是播放中。 */
        /* rtSize：预热 RT 的边长。**【实测教训 2026-11-27】一开始用 64×64 + 固定正交 size 2400，
         * 结果预热只花 20ms —— 内容缩到 1 像素以下，片元被裁掉，贴图根本没上传，等于白做
         * （op16 首帧仍是 815ms）。现在按内容实际包围盒取景 + 1024² RT，保证每个 Renderer
         * 都真正走完顶点/片元/采样，贴图规模是 2048² × 5~13 张，这点 RT 开销是必要成本。 */
        public bool PrewarmPageRender(CgPage page, int rtSize = 1024)
        {
            if (page == null || page.Root == null) return false;
            bool prevActive = page.Root.activeSelf;
            /* 激活会触发 SkeletonAnimation.OnEnable → Initialize(false)。虽然它不推进动画时间，
             * 但为防任何路径把 Event 时间轴上的音效放出来（真值 OnEvent → PlayCgEventSound），
             * 预热期间把回调摘掉，结束原样挂回。 */
            var prevSpineEvent = page.SpineCgEvent;
            page.SpineCgEvent = null;
            GameObject camGo = null;
            RenderTexture rt = null;
            try
            {
                if (!prevActive) page.Root.SetActive(true);
                /* spine 的 mesh 在 LateUpdate 里生成，预热不等 PlayerLoop，手动推一次。
                 * SkeletonAnimation.LateUpdate 只重建 mesh，不推进动画时间，因此不会
                 * 触发 Event 时间轴上的音效（真值 OnEvent → PlayCgEventSound）。 */
                if (page.SAnim != null && page.SAnim.valid) page.SAnim.LateUpdate();

                // 取所有启用 Renderer 的并集包围盒：页背景的 scale 各页不同（可达 1050），
                // 固定取景必然有页面框不住。
                var renderers = page.Root.GetComponentsInChildren<Renderer>(true);
                var bounds = new Bounds();
                bool hasBounds = false;
                foreach (var r in renderers)
                {
                    if (r == null || !r.enabled) continue;
                    if (!hasBounds) { bounds = r.bounds; hasBounds = true; }
                    else bounds.Encapsulate(r.bounds);
                }
                if (!hasBounds) { LogFn($"[prewarm] {page.Meta?.key} 无启用 Renderer，跳过"); return false; }

                rt = RenderTexture.GetTemporary(rtSize, rtSize, 16);
                camGo = new GameObject("CgPrewarmCam");
                camGo.hideFlags = HideFlags.HideAndDontSave;
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;                        // 不进主相机的自动渲染序列
                cam.cullingMask = 1 << LayerCg;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0, 0, 0, 0);
                cam.orthographic = true;
                // 正方形取景：取宽高较大者，内容至少占 RT 的一半边长。
                float half = Mathf.Max(Mathf.Max(1f, bounds.extents.x), Mathf.Max(1f, bounds.extents.y));
                cam.orthographicSize = half * 1.05f;
                float zSpan = Mathf.Max(500f, bounds.size.z);
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = zSpan * 2f + 200f;
                cam.transform.position = new Vector3(bounds.center.x, bounds.center.y, -(zSpan + 100f));
                cam.targetTexture = rt;
                cam.Render();

                /* 【2026-11-27 反编译对照后的第二轮修正】cam.Render() 只覆盖"当前姿势可见附件"
                 * 用到的 submesh —— 而 op23 首个动作会换一整套附件，落在别的 submesh / 别的材质上。
                 * 实测：ShowPage 只花 23ms、整页只有 3 张 atlas 贴图，所以 op23 的 873ms
                 * 既不是贴图上传也不是顶点重建，最符合"移动端驱动首次管线编译（PSO）"的特征 ——
                 * 某个材质变体第一次真正被 draw 时才编译。
                 * 这里把本页**每个材质**都用它自己的 shader Blit 一次，强制所有变体编译 + 贴图上传。
                 * Blit 只走一次全屏 quad，成本远低于真实渲染，且不改任何画面。 */
                RenderTexture smallRt = null;
                var prevRt = RenderTexture.active;
                try
                {
                    smallRt = RenderTexture.GetTemporary(64, 64, 0);
                    foreach (var r in renderers)
                    {
                        if (r == null || !r.enabled) continue;
                        var ms = r.sharedMaterials;
                        for (int i = 0; i < ms.Length; i++)
                        {
                            var mat = ms[i];
                            if (mat == null || mat.shader == null) continue;
                            Graphics.Blit(Texture2D.whiteTexture, smallRt, mat);
                        }
                    }
                }
                finally
                {
                    RenderTexture.active = prevRt;
                    if (smallRt != null) RenderTexture.ReleaseTemporary(smallRt);
                }

                int vis = 0, total = 0;
                foreach (var r in renderers)
                {
                    if (r == null) continue;
                    total++;
                    if (r.isVisible) vis++;
                }
                LogFn($"[prewarm] {page.Meta?.key} 离屏渲 1 帧：可见 Renderer {vis}/{total} "
                    + $"bounds={bounds.size.x:F0}x{bounds.size.y:F0} camSize={cam.orthographicSize:F0}");
                return vis > 0;
            }
            catch (Exception e)
            {
                // 预热失败不影响功能：保持原样，成本退回 op16 首帧（原来的行为）。
                LogFn($"[prewarm] 失败（忽略，交给 op16 兜底）：{e.GetType().Name}: {e.Message}");
                return false;
            }
            finally
            {
                if (camGo != null) UnityEngine.Object.Destroy(camGo);
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (!prevActive && page.Root != null) page.Root.SetActive(false);
                page.SpineCgEvent = prevSpineEvent;
            }
        }

        public GameObject InstantiatePagePrefab(PageMeta page)
        {
            var ab = LoadBundle(page.bundleFile);
            var prefabs = ab.LoadAllAssets<GameObject>();
            string want = page.prefab;
            if (want.EndsWith(".prefab")) want = want.Substring(0, want.Length - ".prefab".Length);
            GameObject pick = null;
            foreach (var p in prefabs)
            {
                if (p.name == want) { pick = p; break; }
                if (pick == null && p.name.Contains(want)) pick = p;
            }
            if (pick == null && prefabs.Length > 0) pick = prefabs[0];
            if (pick == null) throw new InvalidOperationException($"bundle 内无 prefab {page.prefab}");
            var go = UnityEngine.Object.Instantiate(pick);
            go.name = page.key;
            LogFn($"[prefab] 选中 pick={pick.name} 全部=[{string.Join(",", System.Linq.Enumerable.Select(prefabs, p => p.name))}]");
            return go;
        }

        public Texture2D LoadPng(string path)
        {
            if (path == null || !File.Exists(path)) return null;
            if (pngCache.TryGetValue(path, out var t) && t != null) return t;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (!tex.LoadImage(File.ReadAllBytes(path))) { UnityEngine.Object.Destroy(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            pngCache[path] = tex;
            return tex;
        }

        // ------------------------------------------------------------ _AlphaTex 运行时合成
        /* 【Bug2 / Bug6 2026-11-19】游戏 CG 页与粒子材质都是**双贴图**：
         *   _MainTex  = RGB（含 alpha=1 或 ETC1 无 alpha）
         *   _AlphaTex = 灰度形状掩码（真正的 alpha）
         * 游戏的 shader 自己把两者乘起来；PC 导出端把这个乘积预合成到 alpha_png/*.png
         * （export_unity.py: Image.merge('RGBA', (rgb, alpha_L))）。
         * 设备端自解析管线**不产出 alpha_png**，而真机 GLES3 上游戏原 shader 被判
         * supported=True → 不走材质回退 → 直接用单张 _MainTex 渲染，_AlphaTex 从来没被
         * 绑定过（工程里没有任何 shader 实现 SPINE_ALPHA_TEXTURE 路径）。
         * 后果：alpha 全 1 → 整片不透明。cg11542 实测 96.6% 纯白（Bug2）、
         * 粒子则因 Legacy Additive × 不透明 ETC1 = 整矩形白块（Bug6）。
         *
         * 修法：运行时用 Tkfm/AlphaComposite 现场合成一张 RGBA32，与导出端逐像素同口径
         * （亮度系数 0.299/0.587/0.114 = Pillow 的 convert('L')）。
         * - 结果进 alphaComposed 缓存（按 mainTex 实例键），重复使用不重复合成；
         * - 合成贴图由 Stage 持有引用，ClearPngCache 时一并销毁；
         * - 自引用（M_CG_Mosaic：_MainTex == _AlphaTex）与缺 AlphaTex 的材质直接跳过。 */
        readonly Dictionary<Texture, Texture2D> alphaComposed = new Dictionary<Texture, Texture2D>();
        static Shader alphaCompositeShader;

        static Shader AlphaCompositeShader()
        {
            if (alphaCompositeShader != null && alphaCompositeShader.isSupported) return alphaCompositeShader;
            alphaCompositeShader = Shader.Find("Tkfm/AlphaComposite");
            if (alphaCompositeShader == null)
            {
                /* Shader.Find 在打包里只命中 Always Included 表；该 shader 放在 Resources/ 下，
                 * Resources.Load 一定能拿到（TkfmPlayerApkBuild.RuntimeShaders 也列了一份）。 */
                var sh = Resources.Load<Shader>("TkfmAlphaComposite");
                if (sh != null) alphaCompositeShader = sh;
            }
            return alphaCompositeShader != null && alphaCompositeShader.isSupported ? alphaCompositeShader : null;
        }

        /// <summary>贴图是否带可用 alpha（当前未参与判定；保留给探针/审计查"为什么这页不透明"）。</summary>
        static bool HasUsableAlpha(Texture2D t)
        {
            if (t == null) return false;
            switch (t.format)
            {
                case TextureFormat.RGBA32:
                case TextureFormat.ARGB32:
                case TextureFormat.BGRA32:
                case TextureFormat.RGBA4444:
                case TextureFormat.ETC2_RGBA8:
                case TextureFormat.ETC2_RGBA8Crunched:
                case TextureFormat.ASTC_4x4:
                case TextureFormat.ASTC_5x5:
                case TextureFormat.ASTC_6x6:
                case TextureFormat.ASTC_8x8:
                case TextureFormat.ASTC_10x10:
                case TextureFormat.ASTC_12x12:
                    return true;
                default:
                    return false;   // ETC_RGB4 / RGB24 / RGB565 等无 alpha 通道
            }
        }

        /// <summary>
        /// 把材质的 _MainTex × _AlphaTex 合成成一张 straight RGBA 贴图并绑定回 _MainTex。
        /// 返回合成后的贴图；不需要/做不到合成时返回 null（调用方沿用原贴图）。
        /// </summary>
        public Texture2D CompositeAlphaTex(Material m, string tag = null)
        {
            if (m == null) return null;
            /* 【只在"没有 alpha_png 合成图"时才动手】PC 导出端已经把 _MainTex × _AlphaTex
             * 预合成到 alpha_png/<tex>.png，那条路径是既有验收基线（探测器/对账都按它）。
             * 设备端自解析管线不产出 alpha_png —— 那才是本函数要救的场景。
             * 判据用 _MainTex 贴图名去查，与 ApplyFallbackInPlace 的取图顺序一致。 */
            Texture2D main0 = null;
            try { main0 = m.GetTexture("_MainTex") as Texture2D; } catch { }
            if (main0 != null && Data != null)
            {
                string texName = main0.name;
                if (texName.EndsWith("_rgba", StringComparison.OrdinalIgnoreCase))
                    return main0;                                    // 已合成过，直接复用
                if (File.Exists(Data.AlphaPngPathIn(tag, texName)) || File.Exists(Data.AlphaPngPath(texName)))
                    return null;                                     // 有导出端合成图 → 走既有路径
            }
            /* 注意：**不能**用 HasProperty 做门槛。游戏材质用的是 bundle 内 blob shader，
             * 编辑器里 isSupported=false 时 Unity 拿不到属性表 → HasProperty 恒 false，
             * 但 m_SavedProperties 里的贴图槽仍然是序列化的、GetTexture 照样能读到
             * （实测 main=CG10124_022 能读、hasProp=False）。所以无条件读两个槽。 */
            Texture2D main = null, alpha = null;
            try
            {
                main = m.GetTexture("_MainTex") as Texture2D;
                alpha = m.GetTexture("_AlphaTex") as Texture2D;
            }
            catch { return null; }
            if (alpha == null)
            {
                if (tag != null && main != null)
                    LogFn($"[composite] skip {tag}/{m.name}: 无 _AlphaTex 槽（main={main.name} shader={m.shader?.name}）");
                return null;
            }
            /* 诊断（Bug2/Bug6 取证）：为什么没合成。真机上这条会指出是
             * "材质没带 _AlphaTex 槽"（spine 运行时新建材质只拷 mainTexture）
             * 还是"槽在但贴图为空"。 */
            if (alpha == null)
            {
                /* 常见且预期的情形（无 alpha 掩码的材质：UI 字体、Mosaic 自引用之外的
                 * 普通单图材质、已回退的 Spine/Skeleton 材质）不刷屏，只在探针显式要
                 * 诊断时输出。tag 非空=调用方点名，才打一行。 */
                return null;
            }
            if (main == null) { LogFn($"[composite] skip {tag ?? m.name}: main=null alpha={alpha.name}"); return null; }
            if (ReferenceEquals(main, alpha)) return null;         // 自引用（Mosaic）：游戏也不乘

            var composed = CompositeAlpha(main, alpha, tag ?? m.name);
            if (composed == null) return null;
            m.SetTexture("_AlphaTex", null);
            m.SetTexture("_MainTex", composed);
            m.EnableKeyword("_STRAIGHT_ALPHA_INPUT");
            return composed;
        }

        /// <summary>
        /// 把任意两张贴图按 `_MainTex × _AlphaTex` 语义现场合成为 straight RGBA32
        /// （与导出端 alpha_png 逐像素同口径，亮度系数见 Tkfm/AlphaComposite）。
        /// 结果按 main 贴图实例缓存，spine 材质与页背景四边形共用同一张。
        ///
        /// 【2026-12-03 实机回归：夏日 露露 h1/h3 半屏黑】cg10301 的第二个 Background
        /// 四边形（前景遮挡层 cgbg10301b）材质是双贴图：`_MainTex` 只有 RGB（alpha 恒 255）、
        /// 真正形状在 `_AlphaTex`。旧 SetupPageBackgrounds 把抓到的 `_MainTex` 直接贴到
        /// Sprites/Default 上 → 一张不透明深色矩形盖住人物（h1/h3 共用 cg10301，h2 用
        /// cg10302 所以正常）。PC 端以前靠 alpha_png 预合成图没暴露；设备端自解析管线
        /// 不产出 alpha_png，必须在这里合成。
        /// </summary>
        public Texture2D CompositeAlpha(Texture2D main, Texture2D alpha, string tag = null)
        {
            if (main == null || alpha == null) return null;
            if (ReferenceEquals(main, alpha)) return null;         // 自引用（Mosaic）：游戏也不乘
            if (alphaComposed.TryGetValue(main, out var cached) && cached != null) return cached;

            var sh = AlphaCompositeShader();
            if (sh == null)
            {
                LogFn($"[composite] 缺 Tkfm/AlphaComposite shader，跳过 {tag ?? main.name}");
                return null;
            }

            int w = main.width, h = main.height;
            // alpha 掩码分辨率与主图不一致时直接按 UV 采样即可（shader 走 tex2D，自动拉伸）
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            Texture2D composed = null;
            var blitMat = new Material(sh);
            try
            {
                blitMat.SetTexture("_MainTex", main);
                blitMat.SetTexture("_AlphaTex", alpha);
                Graphics.Blit(main, rt, blitMat);
                RenderTexture.active = rt;
                composed = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                composed.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                composed.Apply(false, false);
                composed.wrapMode = main.wrapMode;
                composed.filterMode = main.filterMode;
                composed.name = main.name + "_rgba";
            }
            catch (Exception e)
            {
                LogFn($"[composite] {tag ?? main.name} 合成失败 {e.GetType().Name}: {e.Message}");
                if (composed != null) { DestroyNow(composed); composed = null; }
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                DestroyNow(blitMat);
            }
            if (composed == null) return null;

            alphaComposed[main] = composed;
            LogFn($"[composite] {tag ?? main.name}: {main.name} × {alpha.name} → {w}x{h} RGBA");
            return composed;
        }

        public int CompositeCount => alphaComposed.Count;

        public void ClearComposedTextures()
        {
            foreach (var kv in alphaComposed)
                if (kv.Value != null) DestroyNow(kv.Value);
            alphaComposed.Clear();
        }

        // ------------------------------------------------------------ 页面装载/卸载（渲染侧）

        public void AttachPage(CgPage page)
        {
            Page = page;
            pageBounds = page.ComputeWorldBounds();
            SetPageBackground(page.Meta);
            camFx.ApplyTransform();
        }

        /* destroy=false 用于「换到另一张已预载的 CG 页」：只把当前页藏起来、不销毁实例，
         * 实例留在 CgRunner 的页面缓存里，op16 回切时直接复用（真值 mCgDic 同款），
         * 避免播放中途重新 Instantiate/prefab 反序列化/贴图解码。
         * destroy=true 用于换剧本 / 跳过剧本，真正释放。 */
        public void DetachPage(bool destroy = true)
        {
            if (Page != null)
            {
                if (destroy) Page.Destroy();
                else if (Page.Root != null) Page.Root.SetActive(false);
                Page = null;
            }
            ClearPageBackground();
            pageBounds = null;
        }

        public void SetWorldVisible(bool v)
        {
            worldVisible = v;
            if (Page != null) Page.Root.SetActive(v);
        }

        // ------------------------------------------------------------ 抓帧与统计（验收用）

        public struct FrameStats
        {
            public int w, h, painted, magenta;
            public float paintedPct;
            public long rSum, gSum, bSum;
            public int[] bbox;      // painted 的 [minX,minY,maxX,maxY]（左上原点）
            public float[] centroid;
            public byte[] png;      // 可选
        }

        public bool DiagPerCamera;   // 探针诊断：每相机独立渲染统计
        public readonly List<string> LastDiag = new List<string>();

        int MagentaCount(Texture2D tex)
        {
            var px = tex.GetPixels32();
            int n = 0;
            foreach (var c in px) if (c.r > 200 && c.g < 60 && c.b > 200) n++;
            return n;
        }

        public FrameStats Capture(bool withPng = false, int w = 0, int h = 0)
        {
            w = w > 0 ? w : ViewW;
            h = h > 0 ? h : ViewH;
            BeginOffscreen();                     // RT 抓帧必须占满整张 RT，不能带 letterbox
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            if (DiagPerCamera)
            {
                foreach (var (nm, cam) in new[] { ("bg", bgCamera), ("cg", cgCamera), ("ui", uiCamera) })
                {
                    var drt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                    drt.Create();
                    var prevA = RenderTexture.active;
                    cam.targetTexture = drt;
                    cam.aspect = (float)w / h;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0, 0, 0, 0);
                    cam.Render();
                    RenderTexture.active = drt;
                    var dtex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    dtex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    dtex.Apply();
                    RenderTexture.active = prevA;
                    cam.targetTexture = null;
                    LogFn($"[diag] {nm} magenta={MagentaCount(dtex)}");
                    LastDiag.Add($"{nm} magenta={MagentaCount(dtex)}");
                    if (nm == "cg")
                    {
                        var rs = worldRoot.GetComponentsInChildren<Renderer>(false);
                        LogFn($"[diag] cg active renderers={rs.Length}");
                        LastDiag.Add($"cg active renderers={rs.Length}");
                        foreach (var r in rs)
                        {
                            if (r == null) continue;
                            var desc = string.Join(" | ", r.sharedMaterials.Select(m2 =>
                            {
                                if (m2 == null) return "null";
                                var mt = m2.HasProperty("_MainTex") ? m2.mainTexture as Texture2D : null;
                                return $"{m2.name} sh={m2.shader?.name} sup={m2.shader?.isSupported} tex={(mt == null ? "NULL" : mt.name + " " + mt.width + "x" + mt.height + " fmt=" + mt.format)}";
                            }));
                            LogFn($"[diag] R [{r.gameObject.name}] en={r.enabled} {desc}");
                            LastDiag.Add($"R [{r.gameObject.name}] en={r.enabled} {desc}");
                        }
                    }
                    UnityEngine.Object.Destroy(dtex);
                    UnityEngine.Object.Destroy(drt);
                }
                // 恢复正常 clear 配置
                bgCamera.clearFlags = CameraClearFlags.SolidColor;
                bgCamera.backgroundColor = new Color(0, 0, 0, 0);
                cgCamera.clearFlags = CameraClearFlags.Depth;
                uiCamera.clearFlags = CameraClearFlags.Depth;
            }
            var prevActive = RenderTexture.active;
            bgCamera.targetTexture = rt; bgCamera.aspect = (float)w / h; bgCamera.Render();
            cgCamera.targetTexture = rt; cgCamera.aspect = (float)w / h; cgCamera.Render();
            uiCamera.targetTexture = rt; uiCamera.aspect = (float)w / h; uiCamera.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prevActive;
            bgCamera.targetTexture = null; cgCamera.targetTexture = null; uiCamera.targetTexture = null;
            EndOffscreen();

            var px = tex.GetPixels32();
            var st = new FrameStats { w = w, h = h };
            int minX = w, minY = h, maxX = -1, maxY = -1;
            long sx = 0, sy = 0;
            var bgC = new Color32(0, 0, 0, 255);
            for (int row = 0; row < h; row++)
            {
                int yTop = h - 1 - row;   // GL 行序自下而上 → 屏幕自上而下
                for (int x = 0; x < w; x++)
                {
                    var c = px[row * w + x];
                    bool painted = Mathf.Abs(c.r - bgC.r) > 8 || Mathf.Abs(c.g - bgC.g) > 8 || Mathf.Abs(c.b - bgC.b) > 8;
                    if (painted)
                    {
                        st.painted++;
                        sx += x; sy += yTop;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (yTop < minY) minY = yTop;
                        if (yTop > maxY) maxY = yTop;
                    }
                    if (c.r > 200 && c.g < 60 && c.b > 200) st.magenta++;
                    st.rSum += c.r; st.gSum += c.g; st.bSum += c.b;
                }
            }
            int n = w * h;
            st.paintedPct = st.painted * 100f / n;
            st.bbox = new[] { minX, minY, maxX, maxY };
            st.centroid = st.painted > 0 ? new[] { (float)sx / st.painted, (float)sy / st.painted } : new[] { 0f, 0f };
            if (withPng) st.png = tex.EncodeToPNG();
            UnityEngine.Object.Destroy(tex);
            UnityEngine.Object.Destroy(rt);
            return st;
        }

        // 单像素采样（左上原点）：探针验证"某一层到底有没有画出来"
        public byte[] CapturePixel(int x, int y)
        {
            int w = ViewW, h = ViewH;
            BeginOffscreen();
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            bgCamera.targetTexture = rt; bgCamera.Render();
            cgCamera.targetTexture = rt; cgCamera.Render();
            uiCamera.targetTexture = rt; uiCamera.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            bgCamera.targetTexture = null; cgCamera.targetTexture = null; uiCamera.targetTexture = null;
            EndOffscreen();
            var c = tex.GetPixel(x, h - 1 - y);
            UnityEngine.Object.Destroy(tex);
            UnityEngine.Object.Destroy(rt);
            return new[] { (byte)Mathf.RoundToInt(c.r * 255), (byte)Mathf.RoundToInt(c.g * 255), (byte)Mathf.RoundToInt(c.b * 255), (byte)Mathf.RoundToInt(c.a * 255) };
        }

        public void ClearScreenCache() { }
    }
}
