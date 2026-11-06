// 简易 APK 构建脚本（仅编辑器）：
//   StreamingAssets 就位（raw bundle + 预合成 alpha 页）→ 生成探针场景 → 配 PlayerSettings → 出 APK。
// 用法：Unity.exe -batchmode -projectPath <p3895> -executeMethod TkfmApkBuild.Build -logFile <log> -quit
// 后端：Mono（本次 smoke 测试不用 NDK；spine 补丁是纯 C#，Mono/IL2CPP 无差异）。

using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class TkfmApkBuild
{
    const string SrcBundle = @"D:\Unity\exp\bundles\cg10009_assets_all_6ccd.bundle.raw";
    const string SrcAlphaDir = @"D:\Unity\exp\out\alpha_tex";
    const string OutApk = @"D:\Unity\exp\out\apk\TkfmCgProbe.apk";

    public static void Build()
    {
        try
        {
            PrepareStreamingAssets();
            PrepareScene();
            ConfigurePlayer();
            IncludeAlwaysShader(Shader.Find("Spine/Skeleton"));

            var scenes = new[] { "Assets/Scenes/Probe.unity" };
            EditorBuildSettings.scenes = scenes.Select(s => new EditorBuildSettingsScene(s, true)).ToArray();

            Directory.CreateDirectory(Path.GetDirectoryName(OutApk));
            // Development+AllowDebugging：让设备端可用 run-as 拉取 persistentDataPath 下的
            // probe_report.txt / probe_shot_*.png（Android 13+ 连 adb pull /sdcard/Android/data 都受限）。
            var report = BuildPipeline.BuildPlayer(
                scenes, OutApk, BuildTarget.Android,
                BuildOptions.Development | BuildOptions.AllowDebugging);

            var sum = report.summary;
            Debug.Log($"[TkfmApkBuild] result={sum.result} size={sum.totalSize / 1048576}MB errors={sum.totalErrors} warnings={sum.totalWarnings}");
            foreach (var s in report.steps)
                Debug.Log($"[TkfmApkBuild] step {s.name} duration={s.duration.TotalSeconds:F1}s");

            EditorApplication.Exit(sum.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
        }
        catch (Exception e)
        {
            Debug.Log("[TkfmApkBuild] EXCEPTION " + e);
            EditorApplication.Exit(2);
        }
    }

    static void PrepareStreamingAssets()
    {
        var sa = "Assets/StreamingAssets";
        Directory.CreateDirectory(Path.Combine(sa, "alpha_tex"));
        File.Copy(SrcBundle, Path.Combine(sa, "cg10009.bundle"), true);
        Debug.Log($"[TkfmApkBuild] bundle -> {new FileInfo(Path.Combine(sa, "cg10009.bundle")).Length / 1048576}MB");
        foreach (var png in Directory.GetFiles(SrcAlphaDir, "*.png"))
            File.Copy(png, Path.Combine(sa, "alpha_tex", Path.GetFileName(png)), true);
        Debug.Log($"[TkfmApkBuild] alpha_pngs={Directory.GetFiles(Path.Combine(sa, "alpha_tex")).Length}");
    }

    static void PrepareScene()
    {
        Directory.CreateDirectory("Assets/Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Probe", typeof(ProbeRuntime));
        EditorSceneManager.SaveScene(scene, "Assets/Scenes/Probe.unity");
        Debug.Log("[TkfmApkBuild] scene saved");
    }

    static void ConfigurePlayer()
    {
        PlayerSettings.companyName = "pinkcore-research";
        PlayerSettings.productName = "TkfmCgProbe";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.tkfm.cgprobe");
        // IL2CPP：Mono 后端不支持 Android ARM64（只有 ARMv7），目标机是纯 arm64 设备；
        // NDK r23b 已装好。spine 补丁是纯 C#，后端无差异。
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Android, ApiCompatibilityLevel.NET_4_6);
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
        // 只出 ARM64：目标机（Redmi 24069RA21C，Android 16）ABI 列表仅 arm64-v8a，
        // MuMu 也带 arm64 翻译；ARMv7 让 native 编译量翻倍，纯浪费。
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
        // 强制 GLES3 优先：游戏 bundle 的 shader blob 只有 GLES3 变体（真机报
        // "Desired shader compiler platform 18 is not available in shader blob"，
        // Vulkan 下 26 个游戏 shader 全灭、Censor 遮罩渲染成品红块）。MuMu 走 GLES3 所以没事。
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,
            new[] { GraphicsDeviceType.OpenGLES3, GraphicsDeviceType.Vulkan });
        Debug.Log("[TkfmApkBuild] player configured (IL2CPP, ARM64, min24/target34, portrait, GLES3-first)");
    }

    // public：TkfmPlayerApkBuild 也要把运行时 Shader.Find 的内置/Spine shader 加进 Always Included
    // （构建里 Shader.Find 只认这张表，否则粒子/材质回退拿到 null）。
    public static void IncludeAlwaysShader(Shader sh)
    {
        if (sh == null) { Debug.Log("[TkfmApkBuild] Spine/Skeleton not found for AlwaysIncluded"); return; }
        var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
        if (assets == null || assets.Length == 0) return;
        var so = new SerializedObject(assets[0]);
        var arr = so.FindProperty("m_AlwaysIncludedShaders");
        if (arr == null) return;
        for (int i = 0; i < arr.arraySize; i++)
            if (arr.GetArrayElementAtIndex(i).objectReferenceValue == sh)
            {
                Debug.Log("[TkfmApkBuild] Spine/Skeleton already included");
                return;
            }
        arr.InsertArrayElementAtIndex(arr.arraySize);
        arr.GetArrayElementAtIndex(arr.arraySize - 1).objectReferenceValue = sh;
        so.ApplyModifiedProperties();
        Debug.Log("[TkfmApkBuild] Spine/Skeleton added to AlwaysIncludedShaders");
    }
}
