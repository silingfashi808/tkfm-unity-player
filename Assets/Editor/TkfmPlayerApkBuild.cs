// CG 播放器 APK 构建入口（仅编辑器）。
//
// 与 TkfmApkBuild（真机渲染探针，已结案）的分工：探针把 cg10009.bundle + alpha_tex 塞进
// StreamingAssets 验证设备渲染；播放器**不依赖 StreamingAssets** —— Android 上
// Application.streamingAssetsPath 是 "…/base.apk!/assets" 伪路径，播放器的 File IO
// （CgData/CgStage/CgParticles 全走 File.*）读不了。设备数据由
// work/tools/pack_apk_payload.py 打成自包含 playerdata，再 adb push 到
//   /storage/emulated/0/Android/data/com.tkfm.cgplayer/files/playerdata
// （= Application.persistentDataPath/playerdata，CgData.ResolveDataRoot 的第三个候选）。
//
// 用法：
//   "D:/Unity/2022.3.62f2/Editor/Unity.exe" -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod TkfmPlayerApkBuild.Build -logFile D:/Unity/exp/out/apk/player_build.log -quit
//   追加 `-- --rel` 出 release 包；追加 `-- --alt` 把产物写到 TkfmPlayer.dev_nodebug.apk
//   （构建选项对照用，不覆盖主产物）。
//   【2026-12-01】默认从 Development | AllowDebugging 改为**只留 Development**：
//   AllowDebugging = Script Debugging（远程断点 / DEBUG 符号 / IL2CPP --enable-debugger），
//   对播放器无用却让 IL2CPP 多生成 54 个 _Debugger.c + 799MB dbg.so；Development 本身
//   仍写 android:debuggable=true（run-as 可用）、带 Profiler 与 DEVELOPMENT_BUILD 探针。
//   载荷已改为 APK 侧自行导入/更新，不再依赖 PC 侧 run-as 推送数据。
//
// 后端/图形设置照抄 TkfmApkBuild 的结案结论：IL2CPP + 仅 ARM64（Mono 无 ARM64、目标机无 ARMv7）、
// GLES3 优先（Vulkan 下游戏 shader blob 全灭）。
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using TkfmPlayer;

public static class TkfmPlayerApkBuild
{
    const string OutApk = @"D:\Unity\exp\out\apk\TkfmPlayer.apk";
    const string OutApkAlt = @"D:\Unity\exp\out\apk\TkfmPlayer.dev_nodebug.apk";
    const string PackageId = "com.tkfm.cgplayer";

    // 运行时 Shader.Find 名单：构建里 Shader.Find 只能命中 Always Included Shaders 表。
    //   Spine/Skeleton      —— CgPage.FixAllMaterialsInPlace / spine AtlasUtilities 的材质回退
    //   Spine/Blend Modes/* —— CgPage.BlendVariantShaders：材质名带 SkeletonPMAScreen/Multiply/
    //                          Additive 的混合槽必须换成对应 PMA 变体，否则 Screen（黑=中性）
    //                          退化成 Normal，撒旦 h2 胸口黑环 / Light 层擦黑背景会复发。
    //                          这三个 shader 只被 BlendModeMaterials 的 .mat 引用，那些 .mat 不进包，
    //                          所以必须显式 AlwaysInclude —— 旧清单漏了它们，真机上 Shader.Find
    //                          恒返回 null（产物级核实：APK 的任何 Data 资产都不含 "Skeleton PMA"）。
    //   Legacy Particles/*  —— CgParticles.FallbackShader（粒子 shader 不支持时的加色兜底）
    //   UI/Default          —— uGUI Text/Image（图鉴、设置弹窗、HUD、对白）
    static readonly string[] RuntimeShaders =
    {
        "Spine/Skeleton",
        "Spine/Blend Modes/Skeleton PMA Screen",
        "Spine/Blend Modes/Skeleton PMA Multiply",
        "Spine/Blend Modes/Skeleton PMA Additive",
        "Legacy Shaders/Particles/Additive",
        "Particles/Standard Unlit",
        "UI/Default",
        /* 运行时 _MainTex × _AlphaTex 合成（CgStage.CompositeAlphaTex）。
         * 设备端自解析管线不产出 alpha_png，真机 GLES3 又保留游戏原 shader
         * （Spine/RGBA/Skeleton RGBA supported=True），双贴图的 alpha 掩码永远不生效
         * → 整片不透明（Bug2 全白 / Bug6 粒子白方块）。靠这条在运行时现合成，零导入成本。
         * 该 shader 在 Resources/ 下用 Resources.Load 取，本清单只做打包期显式检查。 */
        "Tkfm/AlphaComposite",
    };

    // sdkmanager.bat 的 java 行展开 %SDKMANAGER_OPTS%，子进程继承本进程环境变量。
    // Unity 的 CheckAndroidSDK 无条件跑 `sdkmanager --list`（远端清单），AndroidSdkRoot 写全也跳不过；
    // dl.google.com 不可达时它走的是慢超时（实测 Detecting Android SDK = 645s，占全程 71%）。
    // 把 JVM 指向一个必然立即 ECONNREFUSED 的本机代理端口，让拉取秒失败，其余逻辑不变。
    const string SdkManagerOfflineOpts =
        "-Dhttp.proxyHost=127.0.0.1 -Dhttp.proxyPort=1 "
        + "-Dhttps.proxyHost=127.0.0.1 -Dhttps.proxyPort=1";

    static void SilenceSdkManagerNetwork()
    {
        var cur = Environment.GetEnvironmentVariable("SDKMANAGER_OPTS") ?? "";
        if (cur.Contains("proxyHost")) return;
        Environment.SetEnvironmentVariable("SDKMANAGER_OPTS", cur + " " + SdkManagerOfflineOpts);
        Debug.Log("[TkfmPlayerApkBuild] SDKMANAGER_OPTS 已置为离线快失败（远端清单拉取不再等超时）");
    }

    public static void Build()
    {
        try
        {
            SilenceSdkManagerNetwork();
            PrepareScene();
            ConfigurePlayer();
            IncludeRuntimeShaders();

            var scenes = new[] { CgPlayerPlayMenu.ScenePath };
            EditorBuildSettings.scenes = scenes.Select(s => new EditorBuildSettingsScene(s, true)).ToArray();

            var args = Environment.GetCommandLineArgs();
            string outApk = args.Contains("--alt") ? OutApkAlt : OutApk;
            Directory.CreateDirectory(Path.GetDirectoryName(outApk));
            // 默认 Development（debuggable，保留 Profiler / run-as / DEVELOPMENT_BUILD 探针），
            // 但不开 AllowDebugging（脚本断点调试，对播放器无用且拖慢 IL2CPP，见文件头注释）。
            // release 包既不可调试也不能 run-as，要干净正式包就加 `-- --rel`。
            bool rel = args.Contains("--rel");
            var opts = rel ? BuildOptions.None : BuildOptions.Development;

            var report = BuildPipeline.BuildPlayer(scenes, outApk, BuildTarget.Android, opts);
            var sum = report.summary;
            Debug.Log($"[TkfmPlayerApkBuild] result={sum.result} size={sum.totalSize / 1048576}MB "
                + $"errors={sum.totalErrors} warnings={sum.totalWarnings} release={rel} pkg={PackageId}");
            foreach (var s in report.steps.Where(s => s.duration.TotalSeconds > 1))
                Debug.Log($"[TkfmPlayerApkBuild] step {s.name} duration={s.duration.TotalSeconds:F1}s");
            if (File.Exists(outApk))
                Debug.Log($"[TkfmPlayerApkBuild] APK {outApk} = {new FileInfo(outApk).Length / 1048576}MB");

            EditorApplication.Exit(sum.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
        }
        catch (Exception e)
        {
            Debug.Log("[TkfmPlayerApkBuild] EXCEPTION " + e);
            EditorApplication.Exit(2);
        }
    }

    // 播放场景：开场 = CG 图鉴（ScriptId 留空），保证装完机没有数据也能先看到界面与错误提示。
    static void PrepareScene()
    {
        CgPlayerPlayMenu.EnsureScene();
        var scene = EditorSceneManager.OpenScene(CgPlayerPlayMenu.ScenePath);
        var boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
        if (boot == null)
            boot = new GameObject("TkfmPlayer").AddComponent<CgPlayerBootstrap>();
        if (UnityEngine.Object.FindObjectOfType<AudioListener>() == null)
            new GameObject("AudioListener").AddComponent<AudioListener>();

        boot.ScriptId = "";
        boot.OpenGalleryOnStart = true;
        boot.Headless = false;
        boot.NoAudio = false;
        boot.Speed = 1f;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, CgPlayerPlayMenu.ScenePath);
        Debug.Log($"[TkfmPlayerApkBuild] 场景 {CgPlayerPlayMenu.ScenePath}（开场图鉴 / AudioListener ok）");
    }

    static void ConfigurePlayer()
    {
        PlayerSettings.companyName = "pinkcore-research";
        // 应用显示名（Android launcher 标签 = strings.xml app_name，来自 productName）。
        // 2026-12-19 用户指定：APK 名字改为「天下布魔资源播放器」（旧值 TkfmPlayer）。
        // 2026-12-20 用户指定：缩短为「tkfm资源播放器」（减少桌面图标下字符截断）；版本号 1.0.1 / versionCode 2。
        PlayerSettings.productName = "tkfm资源播放器";
        PlayerSettings.bundleVersion = "1.0.1";
        PlayerSettings.Android.bundleVersionCode = 2;
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, PackageId);
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Android, ApiCompatibilityLevel.NET_4_6);
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,
            new[] { GraphicsDeviceType.OpenGLES3, GraphicsDeviceType.Vulkan });
        // 语音/BGM 走 AudioSource，息屏后没必要继续；图鉴与剧本都按实时时钟推进。
        PlayerSettings.runInBackground = false;
        Debug.Log("[TkfmPlayerApkBuild] player configured (IL2CPP, ARM64, min24/target34, portrait, GLES3-first)");
    }

    static void IncludeRuntimeShaders()
    {
        foreach (var name in RuntimeShaders)
        {
            var sh = Shader.Find(name);
            if (sh == null) { Debug.Log($"[TkfmPlayerApkBuild] {name} 找不到，跳过 AlwaysIncluded"); continue; }
            TkfmApkBuild.IncludeAlwaysShader(sh);
        }
    }
}
