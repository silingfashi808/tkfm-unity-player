// 交互验收入口：工程里原本没有承载 CgPlayerBootstrap 的场景（Assets/Scenes 只有 APK 探针用的
// Probe.unity），这里补一个可复用的播放场景 + 菜单，方便在电脑上直接看画面。
//
// 用法（Unity 2022.3.62f2 打开 D:/Unity/exp/p3895）：
//   TkfmPlayer/▶ 播放（Play 模式）      —— 打开/创建 Assets/Scenes/TkfmPlayer.unity 并进入 Play
//   TkfmPlayer/构建 Windows 播放器…     —— 出独立 exe（D:/Unity/exp/out/player/TkfmPlayer.exe）
//
// 键位（CgPlayerBootstrap.HandleInput）：
//   点击          推进一句 / 打字中先补全
//   长按 ≥1s      快进（松手退出）
//   R 重播 / A 自动 / N 下一个剧本 / L 切语言 / V 切画幅 / S 抓帧 / H 收起 HUD
//
// 批跑自检（不需要显示器；驱动在运行时组件 CgPlayDriver，不用 EditorApplication.update）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 -executeMethod CgPlayerPlayMenu.SmokePlay \
//     -logFile out/playtest.log -- --script 10091
using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using TkfmPlayer;

public static class CgPlayerPlayMenu
{
    public const string ScenePath = "Assets/Scenes/TkfmPlayer.unity";
    public static string BootScript = "10091";

    [MenuItem("TkfmPlayer/▶ 播放（Play 模式）", false, 1)]
    public static void Play()
    {
        EnsureScene();
        var scene = EditorSceneManager.OpenScene(ScenePath);
        var boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
        if (boot != null)
        {
            // 默认入口是 CG 图鉴：不启动剧本，先让用户选角色 / CG（G 可再开关，Esc 关闭）
            boot.ScriptId = "";
            boot.OpenGalleryOnStart = true;
        }
        Debug.Log($"[play] 场景 {ScenePath}（打开 CG 图鉴；G 开关图鉴，Esc 关闭）");
        EditorApplication.isPlaying = true;
    }

    [MenuItem("TkfmPlayer/▶ 播放指定剧本…", false, 2)]
    public static void PlayScriptDialog() => CgPlayScriptWindow.Open();

    // 指定剧本播放：写进场景里 CgPlayerBootstrap.ScriptId 并保存，然后进 Play。
    public static void PlayScript(string scriptId)
    {
        EnsureScene();
        var scene = EditorSceneManager.OpenScene(ScenePath);
        var boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
        if (boot == null) boot = new GameObject("TkfmPlayer").AddComponent<CgPlayerBootstrap>();
        boot.ScriptId = scriptId;
        boot.OpenGalleryOnStart = false;   // 指定剧本 = 直接看片，不被图鉴遮住
        BootScript = scriptId;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);   // 持久化，下次直接 Play 也是这个剧本
        Debug.Log($"[play] 剧本 savg{scriptId}（已写入 {ScenePath}）");
        EditorApplication.isPlaying = true;
    }

    [MenuItem("TkfmPlayer/构建 Windows 播放器…", false, 20)]
    public static void BuildWindows()
    {
        EnsureScene();
        if (!EditorSceneManager.GetActiveScene().isLoaded || EditorSceneManager.GetActiveScene().path != ScenePath)
            EditorSceneManager.OpenScene(ScenePath);
        string outDir = @"D:/Unity/exp/out/player";
        Directory.CreateDirectory(outDir);
        string exe = Path.Combine(outDir, "TkfmPlayer.exe");
        var report = BuildPipeline.BuildPlayer(new[] { ScenePath }, exe,
            BuildTarget.StandaloneWindows64, BuildOptions.None);
        var s = report.summary;
        Debug.Log($"[build] {exe} result={s.result} size={s.totalSize} errors={s.totalErrors} warnings={s.totalWarnings}");
        if (s.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }

    [MenuItem("TkfmPlayer/重新生成播放场景", false, 40)]
    public static void RebuildScene()
    {
        if (File.Exists(ScenePath)) AssetDatabase.DeleteAsset(ScenePath);
        EnsureScene();
        Debug.Log($"[play] 已重建 {ScenePath}");
    }

    // 幂等：不存在就创建一个空场景 + TkfmPlayer GameObject（CgStage 自建三相机/Canvas/HUD，
    // 空场景即可）+ AudioListener（否则播放语音时每帧一条 "no audio listeners"）。开场剧本写进
    // CgPlayerBootstrap.ScriptId。
    // public：TkfmPlayerApkBuild 出 APK 前也要走同一套场景装配，不复制实现。
    public static void EnsureScene()
    {
        if (File.Exists(ScenePath))
        {
            EditorSceneManager.OpenScene(ScenePath);
            return;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var go = new GameObject("TkfmPlayer");
        var boot = go.AddComponent<CgPlayerBootstrap>();
        boot.ScriptId = "";
        boot.OpenGalleryOnStart = true;
        new GameObject("AudioListener").AddComponent<AudioListener>();
        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.Refresh();
        Debug.Log($"[play] 创建播放场景 {ScenePath}（savg{BootScript}）");
    }

    // ================================================================ 批跑自检（无显示器）

    public static void SmokePlay()
    {
        BootScript = Arg("--script") ?? BootScript;
        if (File.Exists(ScenePath))
        {
            // 场景可能是旧版（无 AudioListener）——重建一次，保证结构最新
            AssetDatabase.DeleteAsset(ScenePath);
        }
        EnsureScene();
        EditorSceneManager.OpenScene(ScenePath);
        var boot = UnityEngine.Object.FindObjectOfType<CgPlayerBootstrap>();
        if (boot != null)
        {
            boot.ScriptId = BootScript;
            boot.OpenGalleryOnStart = false;   // 批跑直接看片
        }

        // 批跑驱动：玩家循环里推进/抓帧/退出（batchmode 下 EditorApplication.update 不可靠）
        var drv = new GameObject("SmokeDriver").AddComponent<CgPlayDriver>();
        drv.smokeMode = true;
        drv.advanceToPc = 8;
        drv.outDir = Arg("--shots") ?? Path.GetTempPath();

        Debug.Log($"[playtest] 进入 Play，脚本 savg{BootScript}，抓帧目录 {drv.outDir}");
        EditorApplication.isPlaying = true;
    }

    static string Arg(string name)
    {
        var all = Environment.GetCommandLineArgs();
        int idx = Array.IndexOf(all, "--");
        if (idx < 0) return null;
        for (int i = idx + 1; i < all.Length - 1; i++)
            if (all[i] == name) return all[i + 1];
        return null;
    }
}

// 输入剧本号的小窗口：savgNNNNN 的 NNNNN（如 10091 / 10282 / 11302）。
public class CgPlayScriptWindow : EditorWindow
{
    string sid = "10091";

    public static void Open()
    {
        var w = GetWindow<CgPlayScriptWindow>(true, "播放指定剧本");
        w.minSize = new Vector2(320, 100);
    }

    void OnEnable() => sid = CgPlayerPlayMenu.BootScript;

    void OnGUI()
    {
        EditorGUILayout.LabelField("剧本号 = scripts/savgNNNNN.json 的 NNNNN", EditorStyles.miniLabel);
        sid = EditorGUILayout.TextField("savg", sid);
        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("▶ 播放"))
            {
                var t = (sid ?? "").Trim();
                if (!int.TryParse(t, out _))
                {
                    EditorUtility.DisplayDialog("剧本号无效", "请输入纯数字，例如 10091", "好");
                    return;
                }
                Close();
                CgPlayerPlayMenu.PlayScript(t);
            }
            if (GUILayout.Button("取消")) Close();
        }
    }
}
