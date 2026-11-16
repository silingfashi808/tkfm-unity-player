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
        CgLoadingUi injectedLoading = null;   // 【2026-11-15】scope 注入实例（见 §9 断言）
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

            /* 【2026-11-15 通用加载 scope】edit-mode 无 PlayerLoop 时 scope 必须全程 no-op：
             * boot.Loading 恒为 null（Start 不跑），viewer.Loading 走 boot.Loading 回退，
             * Open/ShowChar 的 ScopeLoading() 返回 null → Begin/End 都不登记、不抛异常，
             * 下面 22 项既有选中装载断言的行为一字不变。 */
            Check("scope-editmode-not-playing", !Application.isPlaying, Application.isPlaying);
            Check("scope-noop-loading-null", viewer.Loading == null, viewer.Loading);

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

            /* ---- 9) 通用加载 scope 接线（2026-11-15）：注入一个真实 CgLoadingUi 实例，
             * 断言 Open / 换角色路径的 BeginScope/EndScope 成对、引用计数归零，且 edit-mode
             * 下（无 PlayerLoop、不显式 Tick）计时跨不过 0.3s → 不 Show/Hide、不改装载行为。
             * 不引入需要 PlayerLoop 的协程（同 CgLoadingSmoke 的显式 Tick 口径）。 */
            injectedLoading = CgLoadingUi.Create(data, CgPlayerBootstrap.LoadUiFont());
            viewer.Loading = injectedLoading;
            Check("scope-injected-loading-bound", viewer.Loading == injectedLoading, viewer.Loading != null);
            Check("scope-injected-hidden-on-create", !injectedLoading.Visible && injectedLoading.ScopeDepth == 0,
                  $"{injectedLoading.Visible}/{injectedLoading.ScopeDepth}");

            int sBegin0 = injectedLoading.ScopeBeginCount, sEnd0 = injectedLoading.ScopeEndCount;
            viewer.Close();                  // 先关，保证下面 Open 不是 no-op
            viewer.Open();                   // Open 主体被 scope 包住 → +1 Begin / +1 End
            Check("scope-open-paired",
                  injectedLoading.ScopeBeginCount == sBegin0 + 1 && injectedLoading.ScopeEndCount == sEnd0 + 1
                  && injectedLoading.ScopeDepth == 0,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin0} end+={injectedLoading.ScopeEndCount - sEnd0} depth={injectedLoading.ScopeDepth}");
            Check("scope-open-still-hidden", !injectedLoading.Visible && !injectedLoading.ScopeVisible,
                  "edit-mode 无 PlayerLoop，计时不推进 → 不闪 loading");

            int sBegin1 = injectedLoading.ScopeBeginCount, sEnd1 = injectedLoading.ScopeEndCount;
            viewer.SelectChar(999999);       // 未知 id：SelectChar 提前返回，不进 ShowChar → 不登记
            Check("scope-unknown-id-no-begin",
                  injectedLoading.ScopeBeginCount == sBegin1 && injectedLoading.ScopeEndCount == sEnd1,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin1} end+={injectedLoading.ScopeEndCount - sEnd1}");

            viewer.SelectIndex(0);           // 真实 actors.Load → ShowChar 的 scope → +1/+1
            Check("scope-selectindex-paired",
                  injectedLoading.ScopeBeginCount == sBegin1 + 1 && injectedLoading.ScopeEndCount == sEnd1 + 1
                  && injectedLoading.ScopeDepth == 0,
                  $"begin+={injectedLoading.ScopeBeginCount - sBegin1} end+={injectedLoading.ScopeEndCount - sEnd1} depth={injectedLoading.ScopeDepth}");
            Check("scope-select-behavior-unchanged",
                  viewer.SpineLoaded && viewer.SpineAnimationName == "AVG_Idle",
                  $"{viewer.SpineLoaded}/{viewer.SpineAnimationName}");
            /* 【2026-11-15 二修】分帧回归：edit-mode 仍同步泵（不起 PlayerLoop 协程），
             * 但 ShowChar 的迭代器确实带 ≥1 个分帧点 —— 运行时靠它让 Update 推进 TickScope。 */
            Check("scope-load-editmode-sync-path",
                  viewer.LastLoadDone && !viewer.LastLoadUsedCoroutine,
                  $"done={viewer.LastLoadDone} coroutine={viewer.LastLoadUsedCoroutine}");
            Check("scope-load-has-frame-yields", viewer.LastLoadFrameYields >= 2,
                  viewer.LastLoadFrameYields + "（SettleFrames）");

            viewer.SelectIndex(1);           // 换角色（最典型的 0.5~2s 装载）→ 再 +1/+1
            Check("scope-switch-paired",
                  injectedLoading.ScopeBeginCount == sBegin1 + 2 && injectedLoading.ScopeEndCount == sEnd1 + 2
                  && injectedLoading.ScopeDepth == 0,
                  $"begin={injectedLoading.ScopeBeginCount} end={injectedLoading.ScopeEndCount} depth={injectedLoading.ScopeDepth}");
            // 累计 = Open(+1) + SelectIndex(0)(+1) + SelectIndex(1)(+1) = +3；
            // Close 不套 scope、SelectChar(999999) 提前返回不登记（见各断言）
            Check("scope-all-paired",
                  injectedLoading.ScopeBeginCount == injectedLoading.ScopeEndCount
                  && injectedLoading.ScopeBeginCount == sBegin0 + 3,
                  $"begin={injectedLoading.ScopeBeginCount} end={injectedLoading.ScopeEndCount}");
            Check("scope-no-visible-leak", !injectedLoading.Visible && !injectedLoading.ScopeVisible);

            viewer.Loading = null;           // 解绑注入引用（finally 仍显式销毁注入实例的 GameObject）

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
            // 注入的 loading 是独立 GameObject，viewer 的 OnDestroy 不会连带销毁 → 显式清
            if (injectedLoading != null) UnityEngine.Object.DestroyImmediate(injectedLoading.gameObject);
        }

        string outPath = "D:/Unity/exp/out/chara_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[chara-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
