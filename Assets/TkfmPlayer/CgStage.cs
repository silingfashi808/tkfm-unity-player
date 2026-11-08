// 舞台：三相机分层渲染 + 背景层/遮罩层 + 材质回退 + 帧抓取。
//
// 层级（对齐 web 播放器 [avgBgLayer, bgLayer, maskSprite, worldLayer] + 顶上的 FX/对白）：
//   BgCamera (ortho, depth -10, 清屏黑)  : Layer20 —— avgBg(op9) / 页面背景(cgbg) / op33 BgMask
//   CgCamera (persp, depth -9, 清深度)   : Layer21 —— CG 骨架（真相机，op20/21/22/26/27 驱动）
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
        Sprite whiteSprite;
        readonly Dictionary<string, Texture2D> pngCache = new Dictionary<string, Texture2D>();

        public int ViewW = 720, ViewH = 1600;
        public string DefaultAspect = "20:9";
        public static readonly (string key, float ratio)[] Aspects =
        {
            ("21:9", 21f / 9f), ("20:9", 20f / 9f), ("18:9", 18f / 9f), ("17:9", 17f / 9f),
        };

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
            whiteSprite = MakeSprite(MakeWhiteTex());
            avgBgSprite = NewSprite("AvgBg", z: 0, order: -10);
            pageBgSprite = NewSprite("PageBg", z: 1, order: 0);
            maskSprite = NewSprite("BgMask", z: 2, order: 10);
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
            Canvas.willRenderCanvases += () =>
            {
                if (canvasRef == null || camRef == null) return;
                float h = Mathf.Max(1f, camRef.pixelHeight);
                canvasRef.scaleFactor = h / (float)stageRef.ViewH;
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
            avgBgSprite.sprite = MakeSprite(tex);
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

        // 页面背景：cgbg<pageid>（manifest.background，已导出 straight PNG）
        public void SetPageBackground(PageMeta page)
        {
            if (pageBgSprite != null)
            {
                pageBgSprite.enabled = false;
            }
            if (string.IsNullOrEmpty(page.background)) return;
            var tex = LoadPng(data.AlphaPngPath(Path.GetFileNameWithoutExtension(page.background)));
            if (tex == null) { LogFn($"[bg] 缺失 {page.background}"); return; }
            pageBgSprite.sprite = MakeSprite(tex);
            pageBgSprite.enabled = true;
            FitBackground();
            LogFn($"[bg] page {page.background} tex={tex.name} {tex.width}x{tex.height}");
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

        // ------------------------------------------------------------ 页面装载/卸载（渲染侧）

        public void AttachPage(CgPage page)
        {
            Page = page;
            pageBounds = page.ComputeWorldBounds();
            SetPageBackground(page.Meta);
            camFx.ApplyTransform();
        }

        public void DetachPage()
        {
            if (Page != null) { Page.Destroy(); Page = null; }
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
            var c = tex.GetPixel(x, h - 1 - y);
            UnityEngine.Object.Destroy(tex);
            UnityEngine.Object.Destroy(rt);
            return new[] { (byte)Mathf.RoundToInt(c.r * 255), (byte)Mathf.RoundToInt(c.g * 255), (byte)Mathf.RoundToInt(c.b * 255), (byte)Mathf.RoundToInt(c.a * 255) };
        }

        public void ClearScreenCache() { }
    }
}
