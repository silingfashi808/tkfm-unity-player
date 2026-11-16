// 加载中提示（Unity 侧）—— 复刻游戏原版 UI_Loading 的「底部旋转图标 + LOADING 字样」。
//
// 真值来源（全部查档，非猜测）：work/bundles/uis.bundle.fixed 的 UI_Loading 预制体
// 序列化引用（探针 work/tmp/ui_loading_probe.py 全量 dump，产物 work/tmp/ui_loading_dump.json），
// 以及 dump.cs 的 UI_Loading.OpenLoadingTween(string loadStr = "LOADING", ...)、
// UITweener.Style { Once=0, Loop=1, PingPong=2 } / UITweener.Method { Linear=0, ... }。
//
//   UI_Loading/Bottom             高 210，anchor (0,0)-(1,0)；UISprite UIbak_001
//                                 白 alpha 128/255=0.502，m_Type=1(sliced)
//                                 + UIEffect.GradientColor：Direction=2(Both)，
//                                   ColorTop=(0.15094)^3、ColorBottom=0、左右都白。
//                                 上游 UIEffect 源码合成式：
//                                   color = colorOrg * Lerp(ColorBottom,ColorTop,v)
//                                                    * Lerp(ColorLeft,ColorRight,u);
//                                   color.a = orgAlpha（保留 128/255）
//                                 ⇒ 半透明的「深灰#272727 → 黑#000」垂直渐变，
//                                   用来压暗背景衬托白色图标/文字，不是均匀白条。
//     /Text                       340x60 @(0,118) anchor(0.5,0)，fontSize 36，
//                                 TextSpacing 120，GradientOutline 2（运行时填文案）
//     /Icon                       128x122 @(0,200) anchor(0.5,0)，UISprite UIicon_023
//                                 TweenRotation from(0,0,0) → to(0,180,0)，
//                                 method=0(Linear) style=2(PingPong) duration=0.8
//                                 ignoreTimeScale=1 —— 游戏里是绕 Y 轴 0↔180° 翻牌。
//
// 【2026-11-09 三修：按实拍撤销 Z 轴改法】用户录屏 3.00~3.75s（0.05s 抽帧，
// work/tmp/loading_frames/grid_icon.png）证明游戏就是绕 Y 轴的 3D 翻转：
//   3.05s 图标被压成一条竖细线（θ≈90°）→ 3.30s 展开成完整菱形花纹（θ≈0/180°），
//   全程没有平面内角度偏转，只有水平宽度按 |cos θ| 被压缩/展开。
// 一度误判成「正交画布看不到旋转」而改成 Z 轴 360° 转圈，偏离游戏，已撤销。
// 真正让动画看不见的是：预载每帧同步阻塞 0.5~2s → unscaledTime 整段跳过，
// PingPong 只在 0/90/180 之间跳几下。修法 = 按帧钳制 dt 上限（默认 0.05s）
// + 预载每个装载步骤前后插入纯动画帧，让 Y 轴翻转连续可见。
//
// 素材由 work/tools/export_ui_loading.py 从 uis.bundle 精确导出（ETC1 RGB + _alpha 合成、
// 按 Sprite.textureRect 裁剪），落在 webPublic/ui 或 dataRoot/ui（与 skin.json 同一套
// 查找与同步口径：work/tools/export_unity.py 的 ui 目录整目录拷贝）：
//   ui_loading_icon.png    UIicon_023（129x122 白色图形、透明底）
//   ui_loading_bottom.png  UIbak_001 × GradientColor 真值合成的 4x64 渐变（α=128）
//   loading.json           版式/配色/渐变/旋转参数（真值 + Unity 采用值分开记）
//
// 尺寸一律按游戏设计宽 1242 换算 scale = 画布宽/1242（同 CgDialogUi），不写死像素。
// 旋转用 Time.unscaledTime：游戏 ignoreTimeScale=1，且加载期间可能还在快进的 timeScale=10 里。
//
// 生命周期由 CgGallery 的「点击预览图 → 预载 → 起播」协程驱动：Show() 与 Hide() 之间
// 是分帧预载，Update() 每帧能跑，图标才转得起来；播放开始后必须隐藏。
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public class CgLoadingUi : MonoBehaviour
    {
        // 原版真值（loading.json 缺失时的兜底，数值与导出脚本保持一致）
        const float DesignWidth = 1242f;
        const float BottomHeight = 210f;
        // NGUI TweenRotation：绕 Y 轴 0→180° PingPong，单程 0.8s（全周期 1.6s）
        const float DefaultSpinDuration = 0.8f;
        const float SpinToAngle = 180f;
        // 预载的同步装载会让单帧 unscaledDeltaTime 冲到 0.5~2s；不钳制的话角度整段跳过。
        const float DefaultClampMaxDelta = 0.05f;
        static readonly Color TextColor = Color.white;
        static readonly Color OutlineColor = new Color(0f, 0f, 0f, 0.85f);

        GameObject canvasGo, root;
        RectTransform canvasRt, bottomRt, textRt, iconRt;
        Text label;
        RawImage bottomBar, icon;
        Texture2D iconTex, bottomTex;
        Font font;
        float shownAt;
        float appliedWidth = -1f;
        float spinDuration = DefaultSpinDuration;
        float clampMaxDelta = DefaultClampMaxDelta;
        float spinPhase;                 // PingPong 输入，+1 = 走完 0→180° 单程
        float spinAngle;                 // 0..180° 的 Y 轴角
        string uiRoot;

        // ---- 通用「加载窗口」scope（2026-11-15）：≥0.3s 的长加载才显示 loading ----
        // 需求口径：任何需要 0.3s 以上的加载都该有提示，但短加载不许闪一下。
        // 机制 = 引用计数的延迟阈值：BeginScope 不立即 Show，先计时；到 0.3s 还没
        // EndScope（说明加载慢）才 Show；EndScope 在最外层收尾时 Hide。
        // 与 PlayRoutine 的「点击预览图 → 立即 Show → 0.55s 最短显示」两条并存：
        //   - 旧起播路径：进 CG 之前的预载窗口本来就是长加载、且分帧动画帧依赖立即 Show，
        //     保持原样（见 CgGallery.PlayRoutine），本机制不去抢它的 Show/Hide；
        //   - 新 scope 路径：延迟阈值，短加载全程不显示，覆盖图鉴 Open / 角色鉴赏装载等。
        // 计时用 unscaled（与 ShownFor 同一时间基准，快进 timeScale=10 / 暂停都不误判）：
        //   运行时由 Update() 每帧喂 Time.unscaledDeltaTime；edit-mode 无 PlayerLoop，
        //   冒烟用 TickScopeForTest(dt) 显式推进（绝不依赖 StartCoroutine 在编辑态推进）。
        public const float DefaultDelaySeconds = 0.3f;   // 阈值来自用户需求「0.3s 以上才显示」

        int scopeDepth;              // 嵌套/重叠 scope 的引用计数（只有最外层结束才 Hide）
        float scopeDelay;            // 当前外层 scope 的阈值（嵌套 Begin 不重置）
        float scopeElapsed;          // 自外层 Begin 起累计的 unscaled 秒数
        bool scopeTimerFired;        // 本轮是否已跨过阈值并 Show 过（防重复）
        bool scopeOwnsVisible;       // 本轮 loading 是否由 scope 显示（决定 EndScope 是否 Hide；不抢 PlayRoutine 的 Show）
        int scopeBeginCount, scopeEndCount;   // 诊断计数：只增不减，供冒烟断言 Begin/End 成对

        // 供冒烟/诊断读
        public bool Visible => root != null && root.activeSelf;
        public string IconFileUsed { get; private set; }
        public string BottomFileUsed { get; private set; }
        public float CurrentSpinAngle => spinAngle;                 // Y 轴 0..180°
        public float ShownFor => Time.unscaledTime - shownAt;      // 已显示秒数（最短显示时长用）

        // scope 状态（只读，供冒烟断言）：嵌套深度 / 累计秒数 / 是否正由 scope 显示
        public int ScopeDepth => scopeDepth;
        public float ScopeElapsed => scopeElapsed;
        public bool ScopeVisible => scopeDepth > 0 && scopeOwnsVisible && Visible;
        // 诊断计数：冒烟断言「Open/换角色路径调用了 BeginScope 且成对 End」用
        public int ScopeBeginCount => scopeBeginCount;
        public int ScopeEndCount => scopeEndCount;

        // 冒烟/诊断显式推进（不钳制 dt，便于精确断言 PingPong 相位）
        public void TickForTest(float dt) => AdvanceSpin(dt, clamp: false);
        // 冒烟/诊断显式推进 scope 计时（edit-mode 无 PlayerLoop，见 Update 注释）
        public void TickScopeForTest(float dt) => TickScope(dt);
        public Rect BottomRect => bottomRt != null ? bottomRt.rect : default;

        public static CgLoadingUi Create(CgData data, Font font)
        {
            var go = new GameObject("CgLoadingUi");
            var ui = go.AddComponent<CgLoadingUi>();
            ui.Initialize(data, font);
            return ui;
        }

        public void Initialize(CgData data, Font uiFont)
        {
            font = uiFont != null ? uiFont : CgPlayerBootstrap.LoadUiFont();
            uiRoot = FindUiRoot(data);
            BuildUi();
            if (root != null) root.SetActive(false);
        }

        // 与 CgSettingsUi.FindUiRoot / CgGallery.LoadData 同一口径：PC 优先 webPublic，APK 用 dataRoot
        static string FindUiRoot(CgData data)
        {
            if (data == null) return null;
            foreach (var r in new[] { data.webPublic, data.dataRoot })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var p = Path.Combine(r, "ui");
                if (Directory.Exists(p)) return p;
            }
            return null;
        }

        Texture2D LoadTex(string file)
        {
            if (string.IsNullOrEmpty(uiRoot) || string.IsNullOrEmpty(file)) return null;
            var p = Path.Combine(uiRoot, file);
            if (!File.Exists(p)) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(p))) { DestroyNow(tex); return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = file;
            return tex;
        }

        // 导出脚本没跑 / 素材缺失时的兜底：按 GradientColor 真值现场生成同一条渐变，
        // 绝不退化成不透明白块。Texture2D 的 y=0 是纹理底边 → 黑；y=h-1 是顶边 → 灰。
        static Texture2D MakeGradientFallback()
        {
            const int h = 64;
            var t = new Texture2D(1, h, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;                 // 0=底(黑) → 1=顶(灰)
                float c = 0.1509434f * v;
                t.SetPixel(0, y, new Color(c, c, c, 0.5019608f));
            }
            t.Apply();
            t.name = "ui_loading_bottom(fallback)";
            return t;
        }

        void BuildUi()
        {
            canvasGo = new GameObject("CgLoadingCanvas", typeof(Canvas), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // 图鉴是 1000，加载提示必须盖住它；致命错误面板 9999 仍在其上
            canvas.sortingOrder = 2000;
            canvasRt = (RectTransform)canvasGo.transform;

            root = new GameObject("Root", typeof(RectTransform));
            root.transform.SetParent(canvasGo.transform, false);
            var rrt = (RectTransform)root.transform;
            rrt.anchorMin = Vector2.zero; rrt.anchorMax = Vector2.one;
            rrt.offsetMin = Vector2.zero; rrt.offsetMax = Vector2.zero;

            // 游戏的 UI_Loading/Mask 挂 Touchable：加载中吞掉所有点击，不穿透到剧本推进
            var blocker = new GameObject("Blocker", typeof(RectTransform), typeof(Image));
            blocker.transform.SetParent(rrt, false);
            var brt = (RectTransform)blocker.transform;
            brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one;
            brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;
            var bimg = blocker.GetComponent<Image>();
            bimg.color = new Color(0, 0, 0, 0);
            bimg.raycastTarget = true;

            // ---- Bottom：半透明的「深灰 → 黑」垂直渐变（UIbak_001 × GradientColor 真值）
            // 用 RawImage 直接贴导出的渐变纹理，不靠 Image.color 猜合成结果；
            // 纹理自带 alpha=128/255，所以 color 保持白、不再叠一层透明度。
            var bottom = new GameObject("Bottom", typeof(RectTransform), typeof(RawImage));
            bottom.transform.SetParent(rrt, false);
            bottomRt = (RectTransform)bottom.transform;
            bottomRt.anchorMin = Vector2.zero; bottomRt.anchorMax = new Vector2(1, 0);
            bottomRt.pivot = new Vector2(0.5f, 0);
            bottomBar = bottom.GetComponent<RawImage>();
            bottomBar.color = Color.white;
            bottomBar.raycastTarget = false;
            bottomTex = LoadTex("ui_loading_bottom.png");
            BottomFileUsed = bottomTex != null ? "ui_loading_bottom.png" : null;
            if (bottomTex == null)
            {
                bottomTex = MakeGradientFallback();
                BottomFileUsed = "fallback";
            }
            bottomBar.texture = bottomTex;

            // ---- Text：LOADING（原版 340x60 @(0,118)，字号 36）
            var tgo = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(Outline));
            tgo.transform.SetParent(bottomRt, false);
            textRt = (RectTransform)tgo.transform;
            textRt.anchorMin = new Vector2(0.5f, 0); textRt.anchorMax = new Vector2(0.5f, 0);
            textRt.pivot = new Vector2(0.5f, 0.5f);
            label = tgo.GetComponent<Text>();
            label.font = font;
            label.text = "LOADING";
            label.color = TextColor;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            var outline = tgo.GetComponent<Outline>();
            outline.effectColor = OutlineColor;   // 原版 GradientOutline a=0.098 太淡，播放器用可读的黑描边
            outline.effectDistance = new Vector2(1f, -1f);

            // ---- Icon：UIicon_023，绕竖直 Y 轴 0↔180° PingPong（实拍确认的 3D 翻转）
            var igo = new GameObject("Icon", typeof(RectTransform), typeof(RawImage));
            igo.transform.SetParent(bottomRt, false);
            iconRt = (RectTransform)igo.transform;
            iconRt.anchorMin = new Vector2(0.5f, 0); iconRt.anchorMax = new Vector2(0.5f, 0);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            icon = igo.GetComponent<RawImage>();
            icon.raycastTarget = false;
            iconTex = LoadTex("ui_loading_icon.png");
            if (iconTex != null) { icon.texture = iconTex; icon.color = Color.white; }
            else icon.color = new Color(1, 1, 1, 0);    // 素材缺失时只剩文字与底条，不画方块
            IconFileUsed = iconTex != null ? "ui_loading_icon.png" : null;

            // 允许 loading.json 覆盖版式真值（导出脚本升级时不必改 C#）
            ApplyTruth();
            ApplyLayout(true);
        }

        void ApplyTruth()
        {
            if (string.IsNullOrEmpty(uiRoot)) return;
            var p = Path.Combine(uiRoot, "loading.json");
            if (!File.Exists(p)) return;
            try
            {
                var j = JObject.Parse(File.ReadAllText(p));
                float dur = (float?)j["icon"]?["rotation"]?["duration"] ?? DefaultSpinDuration;
                if (dur > 0.05f) spinDuration = dur;
                float clamp = (float?)j["icon"]?["runtime"]?["clampMaxDelta"] ?? DefaultClampMaxDelta;
                if (clamp > 0.001f) clampMaxDelta = clamp;
                var tv = (string)j["text"]?["value"];
                if (!string.IsNullOrEmpty(tv) && label != null) label.text = tv;
            }
            catch (Exception e) { Debug.LogWarning("[TKFM] [loading] loading.json 解析失败: " + e.Message); }
        }

        // 设计宽 1242 → 当前画布宽；ConstantPixelSize 下画布宽 = 屏幕像素宽
        void ApplyLayout(bool force)
        {
            if (canvasRt == null) return;
            float w = canvasRt.rect.width;
            if (w <= 1f) return;
            if (!force && Mathf.Abs(w - appliedWidth) < 2f) return;
            appliedWidth = w;
            float s = w / DesignWidth;

            bottomRt.sizeDelta = new Vector2(0, BottomHeight * s);
            bottomRt.anchoredPosition = Vector2.zero;

            textRt.sizeDelta = new Vector2(340f * s, 60f * s);
            textRt.anchoredPosition = new Vector2(0, 118f * s);
            label.fontSize = Mathf.Max(8, Mathf.RoundToInt(36f * s));
            var outline = label.GetComponent<Outline>();
            if (outline != null) outline.effectDistance = new Vector2(1f * s, -1f * s);

            iconRt.sizeDelta = new Vector2(128f * s, 122f * s);
            iconRt.anchoredPosition = new Vector2(0, 200f * s);
        }

        public void Show()
        {
            if (root == null) return;
            ApplyLayout(true);
            spinPhase = 0f;
            spinAngle = 0f;
            iconRt.localRotation = Quaternion.identity;
            shownAt = Time.unscaledTime;
            root.SetActive(true);
            Debug.Log("[TKFM] [loading] show");
        }

        public void Hide()
        {
            if (root == null || !root.activeSelf) return;
            root.SetActive(false);
            Debug.Log("[TKFM] [loading] hide");
        }

        // ================================================================ 通用加载窗口 scope
        // 需求：「扩展到任何需要 0.3s 以上加载时间的加载」——短加载完全不闪，长到 0.3s
        // 还没完才显示。机制 = 引用计数的延迟阈值（见文件头字段注释），与 PlayRoutine 的
        // 「立即 Show + 0.55s 最短显示」两条并存、互不覆盖。

        // 轻量 token：BeginScope 返回句柄，调用方 finally 里 scope.End() 收尾（内部即 EndScope()）。
        // 不用 Coroutine：edit-mode 没有 PlayerLoop，协程不会推进；计时统一由 Update()(Play)
        // / TickScopeForTest()(冒烟) 喂 dt（见 TickScope / Update 注释）。
        public readonly struct Scope
        {
            readonly CgLoadingUi ui;
            internal Scope(CgLoadingUi owner) { ui = owner; }
            public bool IsValid => ui != null;
            /// <summary>等价于 CgLoadingUi.EndScope()；无效 token = no-op（异常收尾/未开启都安全）。</summary>
            public void End() { if (ui != null) ui.EndScope(); }
        }

        /// <summary>
        /// 开始一个「加载窗口」。不立即 Show，而是累计 unscaled 时间：到 delay 秒仍未 EndScope
        /// 才 Show（说明加载慢）；delay 内结束则全程不显示（短加载不闪）。
        /// 嵌套/重叠用引用计数：只有最外层 Begin 记阈值/归零相位，只有最外层 End 才 Hide，
        /// 内层提前 End 不会把外层 loading 关掉；delay 只对外层生效。
        /// 与旧起播路径并存：若计时到点时 loading 已被 PlayRoutine 的 Show() 显示，本轮不抢
        /// 它的 Show、也不负责它的 Hide（scopeOwnsVisible 保持 false）。
        /// 0.3s 阈值来自用户需求；计时用 unscaled（与 ShownFor 同基准，快进 timeScale=10 /
        /// 暂停都不误判）。edit-mode 调用同样安全：只登记状态、不启协程、不 Show（无显式
        /// Tick 时计时不走，全程可视 no-op）。
        /// </summary>
        public Scope BeginScope(float delay = DefaultDelaySeconds)
        {
            if (scopeDepth == 0)
            {
                scopeDelay = Mathf.Max(0f, delay);
                scopeElapsed = 0f;
                scopeTimerFired = false;
                scopeOwnsVisible = false;
                // 新窗口起手把翻转相位归零：显示时从 0° 开始，不接上一轮残相位
                // （Show() 内也会归零；提前归零让 BeginScope 之后即可断言 CurrentSpinAngle==0）。
                // 但若旧起播路径（PlayRoutine）已经 Show，则不重置它的相位 —— 两条并存互不覆盖，
                // 本轮 scope 也不接管它的 Hide（见 TickScope 里 Visible 早退 + scopeOwnsVisible）。
                if (!Visible)
                {
                    spinPhase = 0f;
                    spinAngle = 0f;
                    if (iconRt != null) iconRt.localRotation = Quaternion.identity;
                }
            }
            scopeDepth++;
            scopeBeginCount++;
            return new Scope(this);
        }

        /// <summary>结束一个加载窗口。depth 归零时：若本轮 loading 由 scope 显示则 Hide，
        /// 并停掉在途计时（清 elapsed/fired）；未显示过的短加载直接静默收尾。</summary>
        public void EndScope()
        {
            if (scopeDepth <= 0) return;            // 多余 EndScope（异常路径重复收尾）= no-op
            scopeEndCount++;
            scopeDepth--;
            if (scopeDepth > 0) return;             // 内层结束：外层还在，不 Hide（引用计数）
            if (scopeOwnsVisible) Hide();           // 只 Hide 本轮自己 Show 的，不碰旧起播路径
            scopeOwnsVisible = false;
            scopeTimerFired = false;                // 停掉在途计时
            scopeElapsed = 0f;
            scopeDelay = DefaultDelaySeconds;
        }

        // 计时推进（唯一入口）：Update() 每帧喂 Time.unscaledDeltaTime（Play），
        // 冒烟用 TickScopeForTest(dt) 显式喂（edit-mode 无 PlayerLoop）。
        // 不钳制 dt —— 与 AdvanceSpin 正好相反：长同步帧造成的大 delta 本来就该算进「已耗时」，
        // 只有累计跨过阈值才显示，正是需求要的语义。
        void TickScope(float dt)
        {
            if (scopeDepth <= 0 || scopeTimerFired) return;
            scopeElapsed += Mathf.Max(0f, dt);
            if (scopeElapsed < scopeDelay) return;
            scopeTimerFired = true;
            if (Visible) return;                    // 旧起播路径已 Show：不抢、不接管 Hide
            Show();
            scopeOwnsVisible = true;
        }

        void Update()
        {
            // 通用 scope 计时必须在 !Visible 早退之前驱动：等待阈值那段 loading 还没显示，
            // 但计时要靠每帧 unscaledDeltaTime 推进，否则永远跨不过 0.3s。
            TickScope(Time.unscaledDeltaTime);
            if (!Visible) return;
            ApplyLayout(false);
            // 真值 ignoreTimeScale=1 → 用 unscaledDeltaTime，快进 timeScale=10 / 暂停都不影响。
            // 但预载的同步装载会把单帧间隔撑到 0.5~2s，直接积分会让角度整段跳过
            // （看起来「不转」的真正原因），所以按帧钳制到 clampMaxDelta。
            AdvanceSpin(Time.unscaledDeltaTime, clamp: true);
        }

        void AdvanceSpin(float dt, bool clamp)
        {
            float step = Mathf.Max(0f, dt);
            if (clamp) step = Mathf.Min(step, clampMaxDelta);
            spinPhase += step / spinDuration;
            spinAngle = SpinToAngle * Mathf.PingPong(spinPhase, 1f);
            iconRt.localRotation = Quaternion.Euler(0f, spinAngle, 0f);
        }

        // edit-mode 冒烟用 DestroyImmediate 销毁组件，OnDestroy 里不能用 Destroy
        // （同 CgGallery.DestroyNow 的项目口径）。
        static void DestroyNow(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void OnDestroy()
        {
            DestroyNow(iconTex);
            DestroyNow(bottomTex);
            DestroyNow(canvasGo);
        }
    }
}
