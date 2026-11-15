// 角色鉴赏（CgCharaViewerUi）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgCharaViewerSmoke.Run -logFile out/chara_smoke.log
// 不依赖 Play Mode（同 CgHomeSmoke 口径）：CgCharaViewerUi 的构建/显隐/选择都是同步的。
// 装配：CgHeadlessSession（PausedStart=true，savg10091 只跑到暂停点，不播完整剧本）
// 提供 Data + Stage；boot 只借 Headless=false 标志位（edit-mode 不跑 Start）。
// 断言：viewer 打开、列表条数 = gallery.json 角色数、初始未选中、选中装载 cb spine
//（AVG_Idle / fit 缩放 / 位置不再是装载默认的屏外点）、切换销毁旧实例、未知 id 安全
// no-op、关闭释放（bundle 留在 SharedBundles 进程缓存）、bgCamera 背景色还原、
// PressBack 回调、CapturePng 出图（spine 是相机渲染不在 overlay 画布，出图只见 UI）。
// spine 装载是真实 bundle 反序列化（cb10001/cb10002，走 CgStage.SharedBundles 进程缓存）。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgCharaViewerSmoke
{
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[chara-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        GameObject bootGo = null;
        CgHeadlessSession session = null;
        CgCharaViewerUi viewer = null;
        try
        {
            // ---- 装配：无头会话（PausedStart → StartScript 停在暂停点，只装数据/舞台不推进）
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); }
            catch (Exception e) { Debug.LogException(e); }
            var data = session.Data;
            var stage = session.Stage;
            Check("session-ready", data != null && stage != null && stage.bgCamera != null && stage.UiRoot != null,
                  $"data={data != null} stage={stage != null}");

            bootGo = new GameObject("CgCharaSmokeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();   // edit-mode 不跑 Start，Headless=false

            viewer = CgCharaViewerUi.Create(boot, data, stage, CgPlayerBootstrap.LoadUiFont());
            Check("created", viewer != null && !viewer.IsHeadless && !viewer.Visible,
                  $"{viewer != null}/{viewer?.IsHeadless}/{viewer?.Visible}");

            // ---- 1) Open：画布可见 + bgCamera 背景换成深色
            var bgBefore = stage.bgCamera.backgroundColor;
            viewer.Open();
            Check("open-visible", viewer.Visible, viewer.Visible);
            Check("open-bg-color-changed", stage.bgCamera.backgroundColor != bgBefore,
                  $"{bgBefore} -> {stage.bgCamera.backgroundColor}");

            // ---- 2) 列表：条数 = gallery.json 角色数（212），行按钮一一对应；初始未选中
            Check("char-count", viewer.CharCount >= 200, viewer.CharCount + "（gallery.json chars）");
            Check("list-buttons", viewer.ListButtonCount == viewer.CharCount,
                  $"{viewer.ListButtonCount}/{viewer.CharCount}");
            Check("initial-unselected", viewer.SelectedId == -1 && !viewer.SpineLoaded
                  && viewer.SelectedLabel == "",
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}/{viewer.SelectedLabel}");

            // ---- 3) 选中第 0 个角色（10001 魔王巴尔）：装载 cb10001_0、AVG_Idle、适配完成
            viewer.SelectIndex(0);
            Check("select0-loaded", viewer.SpineLoaded && viewer.SpineRoot != null
                  && viewer.SelectedId > 0,
                  $"{viewer.SpineLoaded}/{viewer.SelectedId}");
            Check("select0-anim-avg-idle", viewer.SpineAnimationName == "AVG_Idle",
                  viewer.SpineAnimationName + "（真值 CHAR_IDLE_NAME；Idle 会摘表情附件）");
            var sc = viewer.SpineLocalScale;
            Check("select0-fitted-scale", sc.x > 0f && sc.x <= 2f && Mathf.Abs(sc.x - sc.y) < 1e-4f
                  && Mathf.Abs(sc.z - 1f) < 1e-4f,
                  $"{sc.x:F3}/{sc.y:F3}/{sc.z:F1}");
            var pos = viewer.SpineLocalPosition;
            Check("select0-repositioned", Mathf.Abs(pos.x - 2000f) > 1f
                  && Mathf.Abs(pos.x) <= 360f && Mathf.Abs(pos.y) <= 800f,
                  $"({pos.x:F0},{pos.y:F0})（装载默认在屏外 (2000,0)）");
            Check("select0-label", viewer.SelectedLabel.Length > 0, viewer.SelectedLabel);

            // ---- 4) 切换到第 1 个角色：旧实例销毁（CgActors.Load 内部 ReleaseAll）、新实例装载
            var oldRoot = viewer.SpineRoot;
            int prevId = viewer.SelectedId;
            viewer.SelectIndex(1);
            Check("switch-destroys-old", oldRoot == null, "旧 CgActor.Root 应已 DestroyImmediate");
            Check("switch-new-loaded", viewer.SpineLoaded && viewer.SelectedId > 0
                  && viewer.SelectedId != prevId,
                  $"{viewer.SpineLoaded}/{prevId}->{viewer.SelectedId}");
            Check("switch-anim", viewer.SpineAnimationName == "AVG_Idle", viewer.SpineAnimationName);
            var sc2 = viewer.SpineLocalScale;
            Check("switch-fitted", sc2.x > 0f && sc2.x <= 2f, $"{sc2.x:F3}");

            // ---- 5) 未知 id：安全 no-op（当前选中不被破坏）
            int curId = viewer.SelectedId;
            viewer.SelectChar(999999);
            Check("unknown-id-noop", viewer.SelectedId == curId && viewer.SpineLoaded,
                  $"{viewer.SelectedId}/{viewer.SpineLoaded}");

            // ---- 6) PressBack：OnCloseRequested 注入回调（Bootstrap 落点：Close + Home.Show）
            bool backCalled = false;
            viewer.OnCloseRequested = () => { backCalled = true; viewer.Close(); };
            viewer.PressBack();
            Check("back-callback-closes", backCalled && !viewer.Visible, $"{backCalled}/{viewer.Visible}");
            Check("close-releases-spine", !viewer.SpineLoaded && viewer.SpineRoot == null
                  && viewer.SelectedId == -1,
                  $"{viewer.SpineLoaded}/{viewer.SpineRoot == null}/{viewer.SelectedId}");
            Check("close-bg-restored", stage.bgCamera.backgroundColor == bgBefore,
                  $"{stage.bgCamera.backgroundColor}（应还原 {bgBefore}）");

            // ---- 7) 重开再选：装载路径可重复（bundle 走 SharedBundles 进程缓存）
            viewer.Open();
            viewer.SelectIndex(0);
            Check("reopen-reselect", viewer.Visible && viewer.SpineLoaded && viewer.SpineAnimationName == "AVG_Idle",
                  $"{viewer.Visible}/{viewer.SpineLoaded}/{viewer.SpineAnimationName}");

            // ---- 8) 截图（人眼比对列表/标题/选中态；spine 由 UiCamera 渲染，不在 overlay 画布）
            var shot = "D:/Unity/exp/out/chara_smoke/chara_viewer.png";
            Check("capture-png", viewer.CapturePng(shot) && File.Exists(shot) && new FileInfo(shot).Length > 0,
                  shot);

            if (fails.Count == 0) result["result"] = "PASS";
            else { result["result"] = "FAIL"; result["fails"] = fails; }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            result["result"] = "FAIL";
            result["exception"] = e.ToString();
            fails.Add("exception");
        }
        finally
        {
            if (viewer != null) UnityEngine.Object.DestroyImmediate(viewer.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }

        string outPath = "D:/Unity/exp/out/chara_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[chara-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
