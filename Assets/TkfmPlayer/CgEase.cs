// DOTween Ease 枚举（0..31）与补间推进核心 —— 数值与 web 播放器 main.js 一一对应。
using System;
using System.Collections.Generic;

namespace TkfmPlayer
{
    public static class CgEase
    {
        // DOTween 的 Ease 枚举顺序（0 Unset .. 31 InOutBounce），函数体按官方实现
        public static readonly Func<float, float>[] Table = Build();

        static Func<float, float>[] Build()
        {
            return new Func<float, float>[]
            {
                t => t,                                                                // 0 Unset -> Linear
                t => t,                                                                // 1 Linear
                t => 1 - MathF.Cos(t * MathF.PI / 2),                                  // 2 InSine
                t => MathF.Sin(t * MathF.PI / 2),                                      // 3 OutSine
                t => -(MathF.Cos(MathF.PI * t) - 1) / 2,                               // 4 InOutSine
                t => t * t,                                                            // 5 InQuad
                t => 1 - (1 - t) * (1 - t),                                            // 6 OutQuad
                t => t < 0.5f ? 2 * t * t : 1 - MathF.Pow(-2 * t + 2, 2) / 2,          // 7 InOutQuad
                t => t * t * t,                                                        // 8 InCubic
                t => 1 - MathF.Pow(1 - t, 3),                                          // 9 OutCubic
                t => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2,      // 10 InOutCubic
                t => t * t * t * t,                                                    // 11 InQuart
                t => 1 - MathF.Pow(1 - t, 4),                                          // 12 OutQuart
                t => t < 0.5f ? 8 * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 4) / 2,  // 13 InOutQuart
                t => t * t * t * t * t,                                                // 14 InQuint
                t => 1 - MathF.Pow(1 - t, 5),                                          // 15 OutQuint
                t => t < 0.5f ? 16 * MathF.Pow(t, 5) : 1 - MathF.Pow(-2 * t + 2, 5) / 2, // 16 InOutQuint
                t => t == 0 ? 0 : MathF.Pow(2, 10 * t - 10),                           // 17 InExpo
                t => t == 1 ? 1 : 1 - MathF.Pow(2, -10 * t),                           // 18 OutExpo
                InOutExpo,                                                             // 19
                t => 1 - MathF.Sqrt(1 - t * t),                                        // 20 InCirc
                t => MathF.Sqrt(1 - MathF.Pow(t - 1, 2)),                              // 21 OutCirc
                InOutCirc,                                                             // 22
                InElastic,                                                             // 23
                OutElastic,                                                            // 24
                InOutElastic,                                                          // 25
                t => { const float c = 1.70158f; const float c3 = c + 1; return c3 * t * t * t - c * t * t; }, // 26 InBack
                t => { const float c = 1.70158f; const float c3 = c + 1; return 1 + c3 * MathF.Pow(t - 1, 3) + c * MathF.Pow(t - 1, 2); }, // 27 OutBack
                InOutBack,                                                             // 28
                t => 1 - BounceOut(1 - t),                                             // 29 InBounce
                BounceOut,                                                             // 30 OutBounce
                t => t < 0.5f ? (1 - BounceOut(1 - 2 * t)) / 2 : (1 + BounceOut(2 * t - 1)) / 2, // 31 InOutBounce
            };
        }

        static float InOutExpo(float t)
        {
            if (t == 0) return 0;
            if (t == 1) return 1;
            return t < 0.5f ? MathF.Pow(2, 20 * t - 10) / 2 : (2 - MathF.Pow(2, -20 * t + 10)) / 2;
        }

        static float InOutCirc(float t)
        {
            return t < 0.5f ? (1 - MathF.Sqrt(1 - MathF.Pow(2 * t, 2))) / 2
                 : (MathF.Sqrt(1 - MathF.Pow(-2 * t + 2, 2)) + 1) / 2;
        }

        static float InElastic(float t)
        {
            if (t == 0) return 0;
            if (t == 1) return 1;
            return -MathF.Pow(2, 10 * t - 10) * MathF.Sin((t * 10 - 10.75f) * (2 * MathF.PI / 3));
        }

        static float OutElastic(float t)
        {
            if (t == 0) return 0;
            if (t == 1) return 1;
            return MathF.Pow(2, -10 * t) * MathF.Sin((t * 10 - 0.75f) * (2 * MathF.PI / 3)) + 1;
        }

        static float InOutElastic(float t)
        {
            if (t == 0) return 0;
            if (t == 1) return 1;
            return t < 0.5f ? -(MathF.Pow(2, 20 * t - 10) * MathF.Sin((20 * t - 11.125f) * (2 * MathF.PI / 4.5f))) / 2
                 : (MathF.Pow(2, -20 * t + 10) * MathF.Sin((20 * t - 11.125f) * (2 * MathF.PI / 4.5f))) / 2 + 1;
        }

        static float InOutBack(float t)
        {
            const float c = 1.70158f; const float c2 = c * 1.525f;
            return t < 0.5f ? (MathF.Pow(2 * t, 2) * ((c2 + 1) * 2 * t - c2)) / 2
                 : (MathF.Pow(2 * t - 2, 2) * ((c2 + 1) * (t * 2 - 2) + c2) + 2) / 2;
        }

        static float BounceOut(float t)
        {
            const float n = 7.5625f; const float d = 2.75f;
            if (t < 1 / d) return n * t * t;
            if (t < 2 / d) { t -= 1.5f / d; return n * t * t + 0.75f; }
            if (t < 2.5f / d) { t -= 2.25f / d; return n * t * t + 0.9375f; }
            t -= 2.625f / d;
            return n * t * t + 0.984375f;
        }

        public static float At(int id, float t)
        {
            var f = Table[Math.Max(0, Math.Min(Table.Length - 1, id))];
            return f(t);
        }
    }

    // DOTween SetLoops 循环类型：0 单次、1 Restart、2 Yoyo、3 Incremental（-1 无限）
    public static class CgLoop
    {
        public const int None = 0, Restart = 1, Yoyo = 2, Incr = 3;
        public static int OfMode(int mode) => mode >= 2 && mode <= 4 ? mode - 1 : None;
    }

    // 一条补间的取值（web tweenAt 同款）：返回 (k 进度系数, done 是否单次结束)
    public struct TweenSample { public float k; public bool done; }

    [Serializable]
    public class CgTween
    {
        public double t0;          // 毫秒
        public double dur;         // 毫秒
        public int ease;
        public int loop;
        public Vec from, to;

        public TweenSample At(double now)
        {
            double el = Math.Max(0, now - t0);
            if (dur <= 0) return new TweenSample { k = 1, done = true };
            double cycles = el / dur;
            double t; double baseK = 0;
            if (loop == CgLoop.Yoyo)
            {
                double p = cycles % 2;
                t = p <= 1 ? p : 2 - p;
            }
            else if (loop == CgLoop.Restart)
            {
                t = cycles % 1;
            }
            else if (loop == CgLoop.Incr)
            {
                baseK = Math.Floor(cycles);
                t = cycles - baseK;
            }
            else
            {
                t = Math.Min(1, cycles);
            }
            float e = CgEase.At(ease, (float)t);
            return new TweenSample { k = (float)baseK + e, done = loop == CgLoop.None && el >= dur };
        }
    }

    [Serializable]
    public struct Vec
    {
        public float x, y, z, rot, fov;
        public static Vec Of(float x = 0, float y = 0, float z = 0, float rot = 0, float fov = 0)
            => new Vec { x = x, y = y, z = z, rot = rot, fov = fov };
    }
}
