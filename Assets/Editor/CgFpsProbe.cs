// F3 帧率档位运行时实测（2026-11-15）：CgHomeSmoke 只能在 edit-mode 验证回调/持久化
//（注释明确"edit-mode 改全局状态会污染别的冒烟"），帧率是否**真正起效**必须进 Play 模式
// 测实际帧率。入口本文件；驱动在 Assets/TkfmPlayer/CgFpsDriver.cs（运行时程序集 ——
// 编辑器程序集的 MonoBehaviour 落盘/backup restore 后会变 missing script，第一版踩坑）。
//
// 用法（仿 CgPlayModeDiag：无 -batchmode，需要 Game 视图）：
//   Unity.exe -projectPath D:/Unity/exp/p3895 -executeMethod CgFpsProbe.RunTiers -logFile out/fps_tiers.log
//     —— 走生产链路：Home.PressFpsButton → OnFpsChanged → SetTargetFps，三档各测一轮，
//        断言 readback（targetFrameRate/vSyncCount/持久化键）+ 实测帧率落在档位 ±容差内，且三档互相分离。
//   Unity.exe -projectPath D:/Unity/exp/p3895 -executeMethod CgFpsProbe.RunStartup -logFile out/fps_startup.log
//     —— edit-mode 预写 pref=30，进 Play 后**不调用任何设置**，断言 Bootstrap.Start 读键应用
//        （CgPlayerBootstrap.cs:143）：targetFrameRate=30、首页 UI 回填 30、实测 ≈30。测完恢复默认 60。
//
// 判定：窗口 3s 按 wall-clock 计帧。PASS → 退出码 0；FAIL → 1；装配超时 → 2。
// 已知边界：编辑器 Interaction Mode / 显示器刷新率可能影响上限（代码注释口径：60Hz 屏
// vsync 真关了 120 档仍可超 60）；若 120 档被编辑器节流，日志里 readback 与实测的差值可区分。
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using TkfmPlayer;

public static class CgFpsProbe
{
    public const float WarmupSec = 1.5f;   // 档位切换后 pacing 稳定窗口（丢弃）
    public const float WindowSec = 3.0f;   // 实测窗口
    public const float ToleranceLow = 0.85f;   // 实测下限 = 档位 × 0.85
    public const float ToleranceHigh = 1.20f;  // 实测上限 = 档位 × 1.20

    public static void RunTiers()
    {
        Prepare("tiers");
    }

    public static void RunStartup()
    {
        PlayerPrefs.SetInt(CgHomeUi.PrefFps, 30);   // 预写持久化键：Play 后只允许 Start() 读键应用
        PlayerPrefs.Save();
        Debug.Log("[fpsprobe] edit-mode 预写 PrefFps=30");
        Prepare("startup");
    }

    static void Prepare(string mode)
    {
        CgPlayerPlayMenu.EnsureScene();
        EditorSceneManager.OpenScene(CgPlayerPlayMenu.ScenePath);
        var boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>(true);
        if (boot == null) { Debug.LogError("[fpsprobe] 场景里没有 CgPlayerBootstrap"); EditorApplication.Exit(2); return; }
        boot.ScriptId = "";
        boot.OpenGalleryOnStart = true;   // 走完整首页链路（PressFpsButton 需要 Home 非空）

        // 驱动必须在运行时程序集（CgFpsDriver，见该文件头）；先清掉上一轮可能残留的同名对象
        //（含第一版编辑器程序集驱动的 missing-script 遗骸——按名字找，按类型找不到）。
        // **不落盘**（同 SmokePlay）：运行时程序集的驱动在内存里就能活过 play-enter；
        // SaveScene 会把驱动持久化进场景，交互式 Play 会被它接管测量并自动退出。
        var stale = GameObject.Find("FpsDriver");
        if (stale != null) UnityEngine.Object.DestroyImmediate(stale);
        new GameObject("FpsDriver").AddComponent<CgFpsDriver>().mode = mode;

        EditorApplication.isPlaying = true;
    }

    // 一次性清理：把曾 SaveScene 进场景文件的 FpsDriver 对象剥掉（batchmode 跑一次即可）。
    public static void Cleanup()
    {
        var scene = EditorSceneManager.OpenScene(CgPlayerPlayMenu.ScenePath);
        var stale = GameObject.Find("FpsDriver");
        if (stale != null)
        {
            UnityEngine.Object.DestroyImmediate(stale);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[fpsprobe] 场景已清理：FpsDriver 已移除");
        }
        else Debug.Log("[fpsprobe] 场景本就干净（无 FpsDriver）");
        EditorApplication.Exit(0);
    }
}
