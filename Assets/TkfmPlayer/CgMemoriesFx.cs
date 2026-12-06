// 回忆页背景 Effect 三组 uGUI 粒子（2026-12-06 任务 B2）。
//
// 真值 = uis.bundle UI_Memories/Background/ImgBG/Effect 下三个 ParticleSystem
// （dump: work/out/memories_bg/fx/particles.json + materials.json）：
//   Glass      大光片（Mesh Quad + Ef_gradient2 加色 + 5×1 序列帧 + 椭圆环出生 + 闪一下）
//   Sparkle(1) Dust_001 小碎片（2×2 序列帧、Box 散布、向上速度、按速度旋转）
//   Sparkle     Ball_Blur_02 柔光球（Box 散布、向上速度、起始 burst 30、max 25）
// 本工程不引 ParticleSystem/相机，全部用 uGUI RawImage 池复刻，挂在 ImgBG 下
//（会被后建的 50% 黑幕压暗，层级与游戏一致：Effect 在 Shadow 之下）。
//
// FxUnit = 100 画布 px / 粒子单位（**推断值**）：粒子模块里的 size/shape 都是「本地单位」，
// 预制体祖先 localScale=1、Canvas 缩放运行期才有，静态推不出精确系数。取 100 的依据：
//   · Dust/Ball 的 Box 5.5×8 → 550×800 px，碎片落在屏幕中下部，与游戏截图
//     work/out/memories_bg/left_2x.png 的散布范围一致；
//   · Glass Quad 3–5 → 300–500 px，与截图里的大光片尺度一致；
//   · Dust 0.01–0.1 → 1–10 px（×1.5 峰值 15），与截图里 5–10px 的小亮点一致。
// 需要目视微调时改 FxUnit（同 CgMemoriesUi.FxUnit 暴露给测试），几何全部按比例走。
//
// 可见窗口：Glass ColorOverLifetime alpha = 0@0 → 0.829@14.3% → 0@28.6%（之后恒 0），
// 即「一闪而过」；Dust/Ball 的 HDR 自定义颜色同样在 28.6% 归零（这里用 alpha 近似）。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    /// <summary>回忆页背景三组粒子（池化 RawImage；固定随机种子 + prewarm）。</summary>
    sealed class CgMemoriesFx
    {
        /// <summary>粒子单位 → 画布 px（推断值，依据见文件头）。</summary>
        public const float FxUnit = 100f;

        // ---- 三组真值（particles.json）
        // Glass：startSize 3–5、lifetime 1–3、rate 0.5–1.5、Circle r1.2 thickness0.21 scale(2.5,5,1)
        const float GlassSizeMin = 3f, GlassSizeMax = 5f;
        const float GlassLifeMin = 1f, GlassLifeMax = 3f;
        const float GlassRateMin = 0.5f, GlassRateMax = 1.5f;
        const float GlassRadius = 1.2f, GlassThickness = 0.21f;
        const float GlassShapeX = 2.5f, GlassShapeY = 5f;
        // Dust：0.01–0.1、2–5s、1/s、Box(5.5,8,1)、vel y 0.5–1.5、2×2 帧、按速度旋转
        const float DustSizeMin = 0.01f, DustSizeMax = 0.1f;
        const float DustLifeMin = 2f, DustLifeMax = 5f;
        const float DustRate = 1f;
        const float DustBoxX = 5.5f, DustBoxY = 8f;
        const float DustVelMin = 0.5f, DustVelMax = 1.5f;
        const float RotBySpeedK = 12.566f, RotBySpeedEnd = -0.283f;
        // Ball：0.01–0.1、2–7s、4/s + burst 30、max 25、vel y 0.1–0.5
        const float BallSizeMin = 0.01f, BallSizeMax = 0.1f;
        const float BallLifeMin = 2f, BallLifeMax = 7f;
        const float BallRate = 4f, BallBurst = 30f;
        const int BallMax = 25;
        const float BallVelMin = 0.1f, BallVelMax = 0.5f;
        // 共用 SizeOverLifetime：1.5 × curve(0 → 1@45.55% → 0@100%)
        const float SizeMul = 1.5f, SizePeakT = 0.45550483f;
        // Sparkle 位置：(0, −260) 设计 px
        const float SparkleOffsetY = -260f;

        const int PoolGlass = 8, PoolDust = 10, PoolBall = BallMax;
        const float Step = 1f / 60f;
        const float PrewarmSeconds = 7f;      // = Ball 最大寿命，三个发射器都到稳态

        sealed class P
        {
            public bool alive;
            public float born, life, size, x, y, rot, rotRate, speed, hdr;
            public float tiltY = 1f;          // Glass rotation3D X 造成的 y 压缩
            public int frame;
            public Color tint;
            public RawImage img;
        }

        readonly List<P> glass = new List<P>();
        readonly List<P> dust = new List<P>();
        readonly List<P> ball = new List<P>();
        readonly Transform parent;
        readonly System.Random rnd = new System.Random(20261206);
        readonly Material glassMat;
        readonly Texture2D glassTex;
        float clock;
        float glassAcc, dustAcc, ballAcc;
        bool burstDone;

        /// <summary>加色材质是否生效（Glass 真值 shader 的 UI 等价物）。</summary>
        public bool GlassAdditive => glassMat != null && glassMat.shader != null
                                     && glassMat.shader.name.IndexOf("Additive", StringComparison.OrdinalIgnoreCase) >= 0;

        public CgMemoriesFx(Transform parent, Sprite glassAlpha, Sprite dustAlpha, Sprite ballSprite)
        {
            this.parent = parent;
            if (parent == null) return;

            if (glassAlpha != null && glassAlpha.texture != null)
            {
                glassTex = WhiteAlpha(glassAlpha.texture);
                var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                if (sh != null) glassMat = new Material(sh) { name = "MemoriesGlassAdditive" };
                BuildPool(glass, PoolGlass, "FxGlass", glassTex, glassMat);
            }
            if (dustAlpha != null && dustAlpha.texture != null)
                BuildPool(dust, PoolDust, "FxDust", dustAlpha.texture, null);
            if (ballSprite != null && ballSprite.texture != null)
                BuildPool(ball, PoolBall, "FxBall", ballSprite.texture, null);

            // prewarm=true：首帧就按稳态铺满（固定步长，可复现）
            Advance(PrewarmSeconds);
        }

        void BuildPool(List<P> list, int count, string name, Texture2D tex, Material mat)
        {
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject(name + i, typeof(RectTransform), typeof(RawImage));
                go.transform.SetParent(parent, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                var img = go.GetComponent<RawImage>();
                img.texture = tex;
                img.raycastTarget = false;     // 粒子全部不挡输入
                if (mat != null) img.material = mat;
                go.SetActive(false);
                list.Add(new P { img = img });
            }
        }

        // ================================================================ 推进
        public void Advance(float seconds)
        {
            if (seconds <= 0f || parent == null) return;
            while (seconds > 0f)
            {
                float dt = Mathf.Min(Step, seconds);
                StepOnce(dt);
                seconds -= dt;
            }
        }

        void StepOnce(float dt)
        {
            clock += dt;
            if (glass.Count > 0)
            {
                glassAcc += Rand(GlassRateMin, GlassRateMax) * dt;
                while (glassAcc >= 1f) { glassAcc -= 1f; SpawnGlass(); }
            }
            if (dust.Count > 0)
            {
                dustAcc += DustRate * dt;
                while (dustAcc >= 1f) { dustAcc -= 1f; SpawnDust(); }
            }
            if (ball.Count > 0)
            {
                if (!burstDone)
                {
                    burstDone = true;
                    int n = Mathf.Min((int)BallBurst, BallMax);
                    for (int i = 0; i < n; i++) SpawnBall();
                }
                ballAcc += BallRate * dt;
                while (ballAcc >= 1f) { ballAcc -= 1f; SpawnBall(); }
            }
            UpdateGlass(dt);
            UpdateDust(dt);
            UpdateBall(dt);
        }

        // ================================================================ 生成
        void SpawnGlass()
        {
            var p = Take(glass);
            if (p == null) return;
            float ang = Rand(0f, Mathf.PI * 2f);
            float r = GlassRadius * (1f - GlassThickness) + Rand(0f, GlassRadius * GlassThickness);
            p.alive = true;
            p.born = clock;
            p.life = Rand(GlassLifeMin, GlassLifeMax);
            p.size = Rand(GlassSizeMin, GlassSizeMax) * FxUnit;
            p.x = Mathf.Cos(ang) * r * GlassShapeX * FxUnit;
            p.y = Mathf.Sin(ang) * r * GlassShapeY * FxUnit;
            p.rot = Rand(0f, 360f);
            // rotation3D X 150°–200°：y 方向压缩 |cos|（0.87–1.0）
            float tilt = Rand(150f, 200f) * Mathf.Deg2Rad;
            p.tiltY = Mathf.Abs(Mathf.Cos(tilt));
            p.frame = rnd.Next(0, 5);          // UV 5×1：每粒子整寿命固定一帧
            p.tint = RandColor(new Color(0.3538f, 0.5393f, 1f, 0.4745f),
                               new Color(1f, 0.5991f, 0.8290f, 0.4275f));
            p.img.uvRect = new Rect(p.frame / 5f, 0f, 1f / 5f, 1f);
            p.img.gameObject.SetActive(true);
        }

        void SpawnDust()
        {
            var p = Take(dust);
            if (p == null) return;
            p.alive = true;
            p.born = clock;
            p.life = Rand(DustLifeMin, DustLifeMax);
            p.size = Rand(DustSizeMin, DustSizeMax) * FxUnit;
            p.x = Rand(-DustBoxX * 0.5f, DustBoxX * 0.5f) * FxUnit;
            p.y = SparkleOffsetY + Rand(-DustBoxY * 0.5f, DustBoxY * 0.5f) * FxUnit;
            p.speed = Rand(DustVelMin, DustVelMax);
            p.rot = Rand(0f, 360f);
            p.rotRate = RotBySpeedK * Mathf.Lerp(1f, RotBySpeedEnd, Mathf.Clamp01(p.speed));  // rad/s
            p.frame = rnd.Next(0, 4);          // UV 2×2
            p.tint = RandColor(new Color(0.4858f, 0.5036f, 1f, 1f),
                               new Color(1f, 0.4670f, 0.7709f, 1f));
            p.img.uvRect = Frame2x2(p.frame);
            p.img.gameObject.SetActive(true);
        }

        void SpawnBall()
        {
            var p = Take(ball);
            if (p == null) return;
            p.alive = true;
            p.born = clock;
            p.life = Rand(BallLifeMin, BallLifeMax);
            p.size = Rand(BallSizeMin, BallSizeMax) * FxUnit;
            p.x = Rand(-DustBoxX * 0.5f, DustBoxX * 0.5f) * FxUnit;
            p.y = SparkleOffsetY + Rand(-DustBoxY * 0.5f, DustBoxY * 0.5f) * FxUnit;
            p.speed = Rand(BallVelMin, BallVelMax);
            p.rot = Rand(0f, 360f);
            p.rotRate = 0f;
            p.frame = 0;
            p.tint = RandColor(new Color(0.7594f, 0.7668f, 1f, 1f),
                               new Color(1f, 0.7972f, 0.9125f, 1f));
            p.img.uvRect = new Rect(0, 0, 1, 1);
            p.img.gameObject.SetActive(true);
        }

        P Take(List<P> pool)
        {
            for (int i = 0; i < pool.Count; i++)
                if (!pool[i].alive) return pool[i];
            return null;   // 池大小按 maxParticles/期望并发留足，不抢占（避免同帧闪烁）
        }

        // ================================================================ 更新
        void UpdateGlass(float dt)
        {
            for (int i = 0; i < glass.Count; i++)
            {
                var p = glass[i];
                if (!p.alive) continue;
                float age = clock - p.born;
                if (age >= p.life) { Kill(p); continue; }
                float t = age / p.life;
                float a = GlassAlpha(t);
                var rt = p.img.rectTransform;
                rt.sizeDelta = new Vector2(p.size, p.size * p.tiltY);
                rt.anchoredPosition = new Vector2(p.x, p.y);
                rt.localRotation = Quaternion.Euler(0f, 0f, p.rot);
                p.img.color = new Color(p.tint.r, p.tint.g, p.tint.b, p.tint.a * a);
                if (a <= 0f) p.img.enabled = false; else p.img.enabled = true;
            }
        }

        void UpdateDust(float dt)
        {
            for (int i = 0; i < dust.Count; i++)
            {
                var p = dust[i];
                if (!p.alive) continue;
                float age = clock - p.born;
                if (age >= p.life) { Kill(p); continue; }
                float t = age / p.life;
                float hdr = SparkleHdr(t);
                float size = p.size * SizeMul * SizeCurve(t);
                p.rot += p.rotRate * Mathf.Rad2Deg * dt;
                var rt = p.img.rectTransform;
                rt.sizeDelta = new Vector2(size, size);
                rt.anchoredPosition = new Vector2(p.x, p.y + p.speed * FxUnit * age);
                rt.localRotation = Quaternion.Euler(0f, 0f, p.rot);
                p.img.color = SparkleTint(p.tint, hdr);
                p.img.enabled = hdr > 0f;
            }
        }

        void UpdateBall(float dt)
        {
            for (int i = 0; i < ball.Count; i++)
            {
                var p = ball[i];
                if (!p.alive) continue;
                float age = clock - p.born;
                if (age >= p.life) { Kill(p); continue; }
                float t = age / p.life;
                float hdr = SparkleHdr(t);
                float size = p.size * SizeMul * SizeCurve(t);
                var rt = p.img.rectTransform;
                rt.sizeDelta = new Vector2(size, size);
                rt.anchoredPosition = new Vector2(p.x, p.y + p.speed * FxUnit * age);
                p.img.color = SparkleTint(p.tint, hdr);
                p.img.enabled = hdr > 0f;
            }
        }

        static void Kill(P p)
        {
            p.alive = false;
            if (p.img != null) p.img.gameObject.SetActive(false);
        }

        // ================================================================ 曲线（真值）
        /// <summary>Glass 可见窗口：0@0 → 0.829@14.3% → 0@28.6%，之后恒 0（一闪而过）。</summary>
        public static float GlassAlpha(float t)
        {
            if (t <= 0f || t >= 0.286f) return 0f;
            if (t < 0.143f) return Mathf.Lerp(0f, 0.829f, t / 0.143f);
            return Mathf.Lerp(0.829f, 0f, (t - 0.143f) / (0.143f));
        }

        /// <summary>Dust/Ball HDR 亮度：0 最亮 → 14.3% 变暗（0.18）→ 28.6% 归零。</summary>
        public static float SparkleHdr(float t)
        {
            if (t <= 0f) return 1f;
            if (t >= 0.286f) return 0f;
            if (t < 0.143f) return Mathf.Lerp(1f, 0.18f, t / 0.143f);
            return Mathf.Lerp(0.18f, 0f, (t - 0.143f) / 0.143f);
        }

        /// <summary>SizeOverLifetime 曲线：0 → 1@45.55% → 0（模块 scalar 1.5 在调用处乘）。</summary>
        public static float SizeCurve(float t)
        {
            if (t <= 0f || t >= 1f) return 0f;
            if (t < SizePeakT) return t / SizePeakT;
            return 1f - (t - SizePeakT) / (1f - SizePeakT);
        }

        static Color SparkleTint(Color tint, float hdr)
        {
            // uGUI 不具备 HDR 顶点色；用「提亮 + alpha」近似 15/8/24 这类超白亮度
            var c = Color.Lerp(tint, Color.white, 0.35f * (1f - hdr));
            c.a = hdr;
            return c;
        }

        static Rect Frame2x2(int frame)
        {
            int col = frame & 1, row = (frame >> 1) & 1;
            return new Rect(col * 0.5f, row * 0.5f, 0.5f, 0.5f);
        }

        // ================================================================ 纹理/工具
        static Texture2D WhiteAlpha(Texture2D src)
        {
            int w = src.width, h = src.height;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var px = src.GetPixels32();
            var outPx = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++) outPx[i] = new Color32(255, 255, 255, px[i].a);
            tex.SetPixels32(outPx);
            tex.Apply(false, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = "FxGlassWhiteAlpha";
            return tex;
        }

        float Rand(float a, float b) => a + (float)rnd.NextDouble() * (b - a);

        Color RandColor(Color a, Color b)
        {
            float k = (float)rnd.NextDouble();
            return Color.Lerp(a, b, k);
        }

        // ================================================================ 测试钩子
        public int ActiveCount(int group)
        {
            var list = ListOf(group);
            if (list == null) return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++) if (list[i].alive) n++;
            return n;
        }

        /// <summary>当前真的看得见的粒子数（Glass/Dust 的「前 28.6% 可见」之外为 0）。</summary>
        public int VisibleCount(int group)
        {
            var list = ListOf(group);
            if (list == null) return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].alive && list[i].img != null && list[i].img.enabled) n++;
            return n;
        }

        public int FrameOf(int group, int index)
        {
            var p = At(group, index);
            return p != null ? p.frame : -1;
        }

        public float RotRateOf(int group, int index)
        {
            var p = At(group, index);
            return p != null ? p.rotRate : 0f;
        }

        public List<int> Frames(int group)
        {
            var outList = new List<int>();
            var list = ListOf(group);
            if (list == null) return outList;
            for (int i = 0; i < list.Count; i++) if (list[i].alive) outList.Add(list[i].frame);
            return outList;
        }

        public List<float> RotRates(int group)
        {
            var outList = new List<float>();
            var list = ListOf(group);
            if (list == null) return outList;
            for (int i = 0; i < list.Count; i++) if (list[i].alive) outList.Add(list[i].rotRate);
            return outList;
        }

        public Vector2 SizeRange(int group)
        {
            var list = ListOf(group);
            if (list == null) return Vector2.zero;
            float min = float.MaxValue, max = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].alive) continue;
                float s = list[i].img.rectTransform.sizeDelta.x;
                if (s < min) min = s;
                if (s > max) max = s;
            }
            return max <= 0f ? Vector2.zero : new Vector2(min, max);
        }

        List<P> ListOf(int group) => group == 0 ? glass : group == 1 ? dust : group == 2 ? ball : null;
        P At(int group, int index)
        {
            var list = ListOf(group);
            if (list == null || index < 0 || index >= list.Count || !list[index].alive) return null;
            return list[index];
        }

        static void KillObj(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        public void Dispose()
        {
            if (glassMat != null) KillObj(glassMat);
            if (glassTex != null) KillObj(glassTex);
        }
    }
}
