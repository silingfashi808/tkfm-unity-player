// Play 模式诊断（2026-11-07）：把交互路径的 canvas/camera/actor 实际数值打出来，
// 定位「无头 CLI 与游戏一致、Play 模式角色小一号」的分叉点。
// 用法：Unity.exe -projectPath D:/Unity/exp/p3895 -executeMethod CgPlayModeDiag.Run -logFile out/diag.log
// （无 -batchmode：需要 Game 视图与 GPU，ScreenCapture 才有输出）
using System.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class CgPlayModeDiag
{
    public static void Run()
    {
        EditorSceneManager.OpenScene(CgPlayerPlayMenu.ScenePath);
        var boot = Object.FindObjectOfType<TkfmPlayer.CgPlayerBootstrap>(true);
        if (boot == null) { Debug.LogError("[diag] no bootstrap"); EditorApplication.Exit(2); return; }
        var f = boot.GetType().GetField("ScriptId"); if (f != null) f.SetValue(boot, "10093");
        var g = boot.GetType().GetField("OpenGalleryOnStart"); if (g != null) g.SetValue(boot, false);
        // 驱动直接放进场景：进 Play 的域重载会清掉静态回调订阅，场景对象能活下来
        new GameObject("DiagDriver").AddComponent<DiagDriver>();
        EditorApplication.isPlaying = true;
    }
}

public class DiagDriver : MonoBehaviour
{
    IEnumerator Start()
    {
        yield return new WaitForSeconds(8f);   // 装载 + op2 + 第一句（非 auto，停在 pc1）

        var boot = TkfmPlayer.CgPlayerBootstrap.Instance;
        var runner = boot != null ? boot.Runner : null;
        if (runner == null) { Debug.LogError("[diag] runner null"); EditorApplication.Exit(2); yield break; }
        var stage = boot.Stage;

        // 反射取私有成员：uiCamera / actors
        var camF = stage.GetType().GetField("uiCamera", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var cam = camF != null ? camF.GetValue(stage) as Camera : null;
        var actorsF = runner.GetType().GetField("actors", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                   ?? runner.GetType().GetField("actors", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var actors = actorsF != null ? actorsF.GetValue(runner) as TkfmPlayer.CgActors : null;

        Debug.Log("[diag] ==== 画布/相机/actor 实测 ====");
        Debug.Log($"[diag] Stage.ViewW/H = {stage.ViewW}/{stage.ViewH}  DefaultAspect={stage.DefaultAspect}");
        // 2026-11-09 画幅自适应：验证三相机 viewport 与画布是否跟随（决定字幕是否还在画面区内）
        Debug.Log($"[diag] Screen={Screen.width}x{Screen.height} ScreenFit={stage.ScreenFit} " +
                  $"Viewport={stage.Viewport} ViewportPixels={stage.ViewportPixels}");
        foreach (var c in new[] { stage.bgCamera, stage.cgCamera, stage.uiCamera })
            if (c != null) Debug.Log($"[diag] {c.name} rect={c.rect} pixelRect={c.pixelRect} aspect={c.aspect:F4}");
        if (cam != null)
            Debug.Log($"[diag] uiCamera orthoSize={cam.orthographicSize:F2} aspect={cam.aspect:F4} pos={cam.transform.position}");
        var uiRoot = stage.UiRoot;
        var rt = uiRoot as RectTransform;
        if (rt != null)
            Debug.Log($"[diag] Canvas rect size={rt.rect.width:F1}x{rt.rect.height:F1} localScale={rt.localScale} lossyScale={rt.lossyScale} pos={rt.position} worldH={100 * rt.lossyScale.y:F1}");
        var scaler = uiRoot != null ? uiRoot.GetComponent<UnityEngine.UI.CanvasScaler>() : null;
        if (scaler != null)
            Debug.Log($"[diag] CanvasScaler mode={scaler.uiScaleMode} refRes={scaler.referenceResolution} scaleFactor={scaler.scaleFactor:F4} match={scaler.matchWidthOrHeight:F2}");
        var cnv = uiRoot != null ? uiRoot.GetComponent<Canvas>() : null;
        if (cnv != null)
            Debug.Log($"[diag] Canvas renderMode={cnv.renderMode} worldCamera={(cnv.worldCamera ? cnv.worldCamera.name : "null")} " +
                      $"scaleFactor={cnv.scaleFactor:F4} pixelRect={cnv.pixelRect}");
        if (actors != null && actors.list.Count > 0)
        {
            var a = actors.list[0];
            if (a.Root != null)
            {
                Debug.Log($"[diag] actor {a.assetName} visible={a.visible} active={a.Root.activeSelf}");
                Debug.Log($"[diag] actor transChar localPos={a.transChar.localPosition} localScale={a.transChar.localScale} lossyScale={a.transChar.lossyScale}");
                Debug.Log($"[diag] actor worldPos={a.transChar.position}");
                if (a.SAnim != null && a.SAnim.skeleton != null)
                    Debug.Log($"[diag] skeleton w={a.SAnim.skeleton.Data.Width:F1} h={a.SAnim.skeleton.Data.Height:F1} rootBoneScaleX={a.SAnim.skeleton.RootBone?.ScaleX ?? -1}");
            }
        }
        // 渲染统计：actor 的 MeshRenderer bounds（世界）
        if (actors != null && actors.list.Count > 0 && actors.list[0].Root != null)
        {
            var b = new Bounds(actors.list[0].transChar.position, Vector3.zero);
            bool has = false;
            foreach (var r in actors.list[0].Root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds);
            }
            if (has) Debug.Log($"[diag] actor renderer worldBounds center={b.center} size={b.size}");
        }

        yield return new WaitForSeconds(1f);
        ScreenCapture.CaptureScreenshot("D:/Unity/exp/out/playmode_10093_diag.png");
        yield return new WaitForSeconds(2f);
        Debug.Log("[diag] captured, exit");
        EditorApplication.Exit(0);
    }
}
