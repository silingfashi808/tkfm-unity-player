// F3 帧率档位实测驱动（2026-11-15）：与 CgPlayDriver 同一原则 —— 驱动必须在**运行时程序集**
//（Assets/TkfmPlayer）。第一版放在 Assets/Editor 内嵌类：编辑器程序集（Assembly-CSharp-Editor）
// 的 MonoBehaviour 经场景落盘/backup restore 后脚本引用失效（"referenced script missing"），
// Play 会话里整个沉默。Editor 侧入口在 Assets/Editor/CgFpsProbe.cs。
using System;
using System.Collections;
using UnityEngine;

namespace TkfmPlayer
{
    public class CgFpsDriver : MonoBehaviour
    {
        // 判定常量放运行时侧：驱动（Assembly-CSharp）不能反向引用 Assets/Editor 的 CgFpsProbe。
        public const float WarmupSec = 1.5f;   // 档位切换后 pacing 稳定窗口（丢弃）
        public const float WindowSec = 3.0f;   // 实测窗口
        public const float ToleranceLow = 0.85f;   // 实测下限 = 档位 × 0.85
        public const float ToleranceHigh = 1.20f;  // 实测上限 = 档位 × 1.20

        public string mode = "tiers";   // tiers = 三档实测 | startup = 启动读键应用实测
        int failures;

        void Awake() { Debug.Log($"[fpsprobe] CgFpsDriver.Awake mode={mode}"); }

        IEnumerator Start()
        {
            Debug.Log($"[fpsprobe] CgFpsDriver.Start mode={mode}");

            // 等 Bootstrap 装配完成（Home 建好 = Start 协程的 SetTargetFps 读键应用已跑过）
            float t0 = Time.realtimeSinceStartup;
            float nextBeat = 0f;
            while (CgPlayerBootstrap.Instance == null || CgPlayerBootstrap.Instance.Home == null)
            {
                if (Time.realtimeSinceStartup - t0 > 90f)
                {
                    Debug.LogError("[fpsprobe] bootstrap 装配超时（数据根缺失？）");
                    Quit(2);
                    yield break;
                }
                if (Time.realtimeSinceStartup >= nextBeat)
                {
                    Debug.Log($"[fpsprobe] 等待装配：Instance={CgPlayerBootstrap.Instance != null} " +
                              $"Home={CgPlayerBootstrap.Instance?.Home != null} t={Time.realtimeSinceStartup - t0:F0}s");
                    nextBeat = Time.realtimeSinceStartup + 2f;
                }
                yield return null;
            }
            var boot = CgPlayerBootstrap.Instance;
            var rr = Screen.currentResolution.refreshRateRatio;
            Debug.Log($"[fpsprobe] 就绪 screen={Screen.width}x{Screen.height} refresh={(rr.numerator / (double)rr.denominator):F1}Hz " +
                      $"captureFramerate={Time.captureFramerate}（必须 0）");

            if (mode == "tiers")
            {
                Debug.Log("[fpsprobe] ==== 三档实测（生产链路 Home.PressFpsButton → OnFpsChanged → SetTargetFps）====");
                var measured = new float[CgHomeUi.FpsChoices.Length];
                for (int i = 0; i < CgHomeUi.FpsChoices.Length; i++)
                {
                    int target = CgHomeUi.FpsChoices[i];
                    boot.Home.PressFpsButton(i);   // 与用户点帧率按钮完全同链路
                    int tfr = Application.targetFrameRate;
                    int vsync = QualitySettings.vSyncCount;
                    int pref = PlayerPrefs.GetInt(CgHomeUi.PrefFps, -1);

                    float m = -1f;
                    yield return Measure(v => m = v);
                    measured[i] = m;
                    bool ok = tfr == target && vsync == 0 && pref == target
                           && m >= target * ToleranceLow && m <= target * ToleranceHigh;
                    if (!ok) failures++;
                    Debug.Log($"[fpsprobe] tier target={target} readback: targetFrameRate={tfr} vSyncCount={vsync} pref={pref} | " +
                              $"measured={m:F1} fps | {(ok ? "PASS" : "FAIL")}");
                }
                // 三档互相分离：最高档实测要明显压过最低档（同窗口同条件）
                bool separated = measured[CgHomeUi.FpsChoices.Length - 1] > measured[0] + 15f;
                if (!separated) failures++;
                Debug.Log($"[fpsprobe] separation: 30档实测={measured[0]:F1} vs 120档实测={measured[CgHomeUi.FpsChoices.Length - 1]:F1} " +
                          $"(需 >+15) | {(separated ? "PASS" : "FAIL")}");
                boot.SetTargetFps(CgHomeUi.DefaultFps);   // 清理：恢复默认 60（顺带持久化）
            }
            else if (mode == "startup")
            {
                Debug.Log("[fpsprobe] ==== 启动读键应用实测（Play 内不调用任何 SetTargetFps）====");
                int tfr = Application.targetFrameRate;
                int vsync = QualitySettings.vSyncCount;
                int sel = boot.Home.FpsSelectedValue;   // UI 回填应显示 30（SmokeReadback 同口径）
                bool readbackOk = tfr == 30 && vsync == 0 && sel == 30;
                if (!readbackOk) failures++;
                Debug.Log($"[fpsprobe] startup readback: targetFrameRate={tfr} vSyncCount={vsync} Home.FpsSelectedValue={sel} | " +
                          $"{(readbackOk ? "PASS" : "FAIL")}");

                float m = -1f;
                yield return Measure(v => m = v);
                bool ok = m >= 30f * ToleranceLow && m <= 30f * ToleranceHigh;
                if (!ok) failures++;
                Debug.Log($"[fpsprobe] startup measured={m:F1} fps（期望 ≈30）| {(ok ? "PASS" : "FAIL")}");
                boot.SetTargetFps(CgHomeUi.DefaultFps);   // 清理：恢复默认 60
            }

            Debug.Log($"[fpsprobe] RESULT {(failures == 0 ? "PASS" : $"FAIL（{failures} 项）")}");
            yield return new WaitForSeconds(0.5f);   // 给日志落盘留一帧
            Quit(failures == 0 ? 0 : 1);
        }

        // 计帧：协程每帧恢复一次（yield null = 1 帧），窗口按 wall-clock，先丢 WarmupSec 再测 WindowSec。
        IEnumerator Measure(Action<float> done)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < WarmupSec) yield return null;
            int frames = 0;
            t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < WindowSec) { frames++; yield return null; }
            float elapsed = Time.realtimeSinceStartup - t0;
            done(frames / Mathf.Max(0.001f, elapsed));
        }

        void Quit(int code)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
            UnityEditor.EditorApplication.Exit(code);
#else
            Application.Quit(code);
#endif
        }
    }
}
