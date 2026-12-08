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
// FxUnit = 200 画布 px / 粒子单位（**推断值**）：粒子模块里的 size/shape 都是「本地单位」，
// 预制体祖先 localScale 未序列化、Canvas 缩放运行期才有，静态推不出精确系数。取 200 的依据：
//   · 游戏截图里的大光片约 600–1000 设计 px（3–5 单位），小亮点 3–30 px；
//   · Dust/Ball 的 Box 5.5×8 → 1100×1600 设计 px，能覆盖左右边距（100 只有中央 550×800，
//     与截图里右侧边距仍有亮点不符）。
// 需要目视微调时改 FxUnit（同 CgMemoriesUi.FxUnit 暴露给测试），几何全部按比例走。
//
// 可见窗口（2026-12-07 按 ColorModule 真值修正）：Glass ColorModule 的 alpha 梯度
//   key0 0@0、key1 0.829@6554/65535(=10%)、key2 0@65535(=100%) —— 不是"一闪而过"，
//   而是 10% 处最亮、之后在剩余 90% 寿命里缓慢淡出。Dust/Ball 的 ColorModule 关闭，
//   靠 SizeOverLifetime 的 1.5×(0→1@45.6%→0) 缩放消失，同样全寿命可见。
// 之前把 Sparkle 的可见窗口截到 28.6%，导致屏幕上几乎看不到粒子；本轮恢复全寿命。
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
        public const float FxUnit = 200f;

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
        readonly Texture2D glassTex, dustTex, ballTex;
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
                glassTex = WhiteFromGray(glassAlpha.texture);
                var sh = Shader.Find("Legacy Shaders/Particles/Additive");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                if (sh != null) glassMat = new Material(sh) { name = "MemoriesGlassAdditive" };
                BuildPool(glass, PoolGlass, "FxGlass", glassTex, glassMat);
            }
            if (dustAlpha != null && dustAlpha.texture != null)
            {
                dustTex = WhiteFromGray(dustAlpha.texture, 1f);
                BuildPool(dust, PoolDust, "FxDust", dustTex, null);
            }
            if (ballSprite != null && ballSprite.texture != null)
            {
                // Ball_Blur_02 的灰度峰值只有 92/255；真值材质是 HDR 色（15/8/24）叠 AlphaSeperate，
                // LDR 下按 3× 增益提亮核心，近似 HDR bloom。
                ballTex = WhiteFromGray(ballSprite.texture, 3f);
                BuildPool(ball, PoolBall, "FxBall", ballTex, null);
            }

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
            // 真值没有 rotation3D；粒子是正向 billboard。早先的 tiltY 压缩是推断，去掉。
            p.tiltY = 1f;
            p.frame = 0;
            p.tint = RandColor(new Color(0.3538f, 0.5393f, 1f, 0.4745f),
                               new Color(1f, 0.5991f, 0.8290f, 0.4275f));
            p.img.uvRect = GlassFrame(0f);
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
            p.frame = 0;
            p.tint = RandColor(new Color(0.4858f, 0.5036f, 1f, 1f),
                               new Color(1f, 0.4670f, 0.7709f, 1f));
            p.img.uvRect = DustFrame(0f);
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
                p.frame = Mathf.Min(4, (int)(age * 30f));
                p.img.uvRect = GlassFrame(age);
                var rt = p.img.rectTransform;
                rt.sizeDelta = new Vector2(p.size, p.size * p.tiltY);
                rt.anchoredPosition = new Vector2(p.x, p.y);
                rt.localRotation = Quaternion.Euler(0f, 0f, p.rot);
                p.img.color = new Color(p.tint.r, p.tint.g, p.tint.b, p.tint.a * a);
                p.img.enabled = a > 0f;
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
                p.frame = Mathf.Min(3, (int)(age * 30f));
                p.img.uvRect = DustFrame(age);
                var rt = p.img.rectTransform;
                rt.sizeDelta = new Vector2(size, size);
                rt.anchoredPosition = new Vector2(p.x, p.y + p.speed * FxUnit * age);
                rt.localRotation = Quaternion.Euler(0f, 0f, p.rot);
                p.img.color = SparkleTint(p.tint, hdr);
                p.img.enabled = true;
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
                p.img.enabled = true;
            }
        }

        static void Kill(P p)
        {
            p.alive = false;
            if (p.img != null) p.img.gameObject.SetActive(false);
        }

        // ================================================================ 曲线（真值）
        /// <summary>Glass ColorModule alpha：0@0 → 0.829@10% → 0@100%（全寿命缓慢淡出）。</summary>
        public static float GlassAlpha(float t)
        {
            if (t <= 0f || t >= 1f) return 0f;
            if (t < 0.10f) return Mathf.Lerp(0f, 0.829f, t / 0.10f);
            return Mathf.Lerp(0.829f, 0f, (t - 0.10f) / 0.90f);
        }

        /// <summary>Dust/Ball 的 ColorModule 关闭；可见性完全由 SizeOverLifetime 控制。</summary>
        public static float SparkleHdr(float t) => 1f;

        /// <summary>SizeOverLifetime 曲线：0 → 1@45.55% → 0（模块 scalar 1.5 在调用处乘）。</summary>
        public static float SizeCurve(float t)
        {
            if (t <= 0f || t >= 1f) return 0f;
            if (t < SizePeakT) return t / SizePeakT;
            return 1f - (t - SizePeakT) / (1f - SizePeakT);
        }

        static Color SparkleTint(Color tint, float hdr)
        {
            // uGUI 不具备 HDR 顶点色；真值 startColor 偏蓝/粉、材质是 HDR 白核心，
            // 这里提亮 50% 近似 15/8/24 的超白观感。
            var c = Color.Lerp(tint, Color.white, 0.5f);
            c.a = hdr;
            return c;
        }

        /// <summary>Glass UVModule：5×1 序列帧、30fps、cycleCount=1（播完停在最后一帧）。</summary>
        static Rect GlassFrame(float age)
        {
            int f = Mathf.Min(4, Mathf.Max(0, (int)(age * 30f)));
            return new Rect(f / 5f, 0f, 1f / 5f, 1f);
        }

        /// <summary>Dust UVModule：2×2 序列帧、30fps、cycleCount=1。</summary>
        static Rect DustFrame(float age)
        {
            int f = Mathf.Min(3, Mathf.Max(0, (int)(age * 30f)));
            int col = f & 1, row = (f >> 1) & 1;
            return new Rect(col * 0.5f, row * 0.5f, 0.5f, 0.5f);
        }

        // ================================================================ 纹理/工具
        /// <summary>
        /// 粒子图集在 uis 里是「灰度 alpha 图」（RGBA 的 alpha 恒 255，形状/渐变全在 RGB），
        /// 不能直接用 `px.a`。转成白色 RGB + 灰度作 alpha 的贴图：
        ///   · Glass__Ef_gradient2_alpha 是竖向渐变条；
        ///   · Sparkle1__Dust_001_alpha 是 2×2 碎片序列帧；
        ///   · Sparkle__Ball_Blur_02 是柔光球。
        /// 之前误用 alpha 通道 → 三组粒子都成了黑色/白色实心方块。
        /// </summary>
        static Texture2D WhiteFromGray(Texture2D src, float gain = 1f)
        {
            var tex = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
            var px = src.GetPixels32();
            var outPx = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                int a = Mathf.Clamp(Mathf.RoundToInt(px[i].r * gain), 0, 255);
                outPx[i] = new Color32(255, 255, 255, (byte)a);
            }
            tex.SetPixels32(outPx);
            tex.Apply(false, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.name = src.name + "_white";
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
            if (dustTex != null) KillObj(dustTex);
            if (ballTex != null) KillObj(ballTex);
        }
    }
}
