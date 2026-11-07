// Play 模式抓帧取证（2026-11-07）：验证交互路径（CgPlayerBootstrap，Headless=false）
// 与无头 CLI 路径的立绘渲染是否一致 —— 排查「播放器角色小一号」在真机/无头一致但
// 用户 Play 模式偏小的报告。
// 用法：Unity.exe -projectPath D:/Unity/exp/p3895 -executeMethod CgPlayModeShot.Run -logFile ...
// （无 -batchmode：需要 GPU 与 Game 视图，ScreenCapture 才有输出）
using System.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class CgPlayModeShot
{
    const string OutPath = "D:/Unity/exp/out/playmode_10093.png";

    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/TkfmPlayer.unity");
        var boot = Object.FindObjectOfType<TkfmPlayer.CgPlayerBootstrap>(true);
        if (boot == null)
        {
            Debug.LogError("[shot] 场景里没有 CgPlayerBootstrap");
            EditorApplication.Exit(2);
            return;
        }
        // 反射置 ScriptId / 关图鉴（字段可能是 private serialized）
        var f = boot.GetType().GetField("ScriptId");
        if (f != null) f.SetValue(boot, "10093");
        var g = boot.GetType().GetField("OpenGalleryOnStart");
        if (g != null) g.SetValue(boot, false);
        Debug.Log("[shot] boot ScriptId=10093 gallery=off");

        EditorApplication.playModeStateChanged += st =>
        {
            if (st == PlayModeStateChange.EnteredPlayMode)
                new GameObject("ShotDriver").AddComponent<ShotDriver>();
        };
        EditorApplication.delayCall += () => EditorApplication.EnterPlaymode();
    }
}

public class ShotDriver : MonoBehaviour
{
    IEnumerator Start()
    {
        // 等 bootstrap 完成数据装载 + StartScript + op2 ShowActor + 第一句（非 auto，停在 pc1）
        yield return new WaitForSeconds(8f);
        ScreenCapture.CaptureScreenshot(CgPlayModeShotOut.Path);
        yield return new WaitForSeconds(2f);
        Debug.Log("[shot] captured");
        EditorApplication.Exit(0);
    }
}

public static class CgPlayModeShotOut
{
    public const string Path = "D:/Unity/exp/out/playmode_10093.png";
}
