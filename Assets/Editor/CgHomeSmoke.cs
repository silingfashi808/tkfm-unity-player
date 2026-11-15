// 首页（CgHomeUi）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log
// 不依赖 Play Mode：CgHomeUi 的构建/显隐/设置子页都是同步的，直接驱动并断言
// 首页 3 按钮 + 标题、OpenGallery 回调、设置子页 4 轨（音量即时生效/确定持久化/取消回滚）、
// 播放小节（F3 帧率三段按钮 / F4 自动时点击推进 / F5 CG自动播放：回调、持久化、新实例回填、
// Runner 起播钩子）、角色鉴赏按钮触发 viewer 打开回调、Headless 不建画布。
// edit-mode 没有 PlayerLoop：布局断言靠 Canvas.ForceUpdateCanvases（CgHomeUi 内部已做），
// 销毁一律 DestroyImmediate（同 CgGallerySmoke）。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class CgHomeSmoke
{
    public static int Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[home-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        GameObject bootGo = null, boot2Go = null;
        CgHeadlessSession session = null;
        CgGallery gallery = null;
        CgHomeUi home = null, home2 = null, home3 = null, homeHeadless = null;
        try
        {
            CgSettingsUi.ClearPrefs();   // 键集合与 CgHomeUi 写入的完全一致（tkfm.cg.settings.v1.*）
            // F3/F4/F5 的键不在 ClearPrefs 里，单独清（上次冒烟可能留下 120/OFF/ON）：
            PlayerPrefs.DeleteKey(CgHomeUi.PrefFps);
            PlayerPrefs.DeleteKey(CgHomeUi.PrefClickAdv);
            PlayerPrefs.DeleteKey(CgHomeUi.PrefAutoPlay);
            var data = new CgData();
            data.LoadManifest();
            var audio = new CgAudioSys(data, null) { Enabled = false };

            // 图鉴：与 CgGallerySmoke 同款装配，供「OpenGallery 回调 → Gallery.Visible」断言用
            session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); }
            catch (Exception e) { Debug.LogException(e); }
            var galleryGo = new GameObject("CgHomeSmokeGallery");
            gallery = galleryGo.AddComponent<CgGallery>();
            gallery.Initialize(null, session.Data, session.Runner, CgPlayerBootstrap.LoadUiFont());

            // 非无头 boot（edit-mode 不跑 Start，只借 Headless 标志位）
            bootGo = new GameObject("CgHomeSmokeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();

            home = CgHomeUi.Create(boot, data, audio, CgPlayerBootstrap.LoadUiFont());
            // 与 CgPlayerBootstrap 注入的回调同款（去掉菜单键联动，本冒烟没有 Settings 弹窗）
            home.OnOpenGallery = () => { home.Hide(); gallery.Open(); };
            home.Show();

            // ---- 1) 首页 3 个按钮 + 标题存在；画布与层级
            Check("canvas-created", home.CanvasCreated && !home.IsHeadless, home.CanvasCreated);
            Check("sorting-order-range", home.CanvasOrder > 1000 && home.CanvasOrder < 1200,
                  home.CanvasOrder + "（图鉴 1000 / 设置弹窗 1200）");
            Check("title", home.TitleLabel == "天下布魔 CG 播放器", home.TitleLabel);
            Check("home-buttons", home.HomeButtonCount == 3
                  && home.ButtonLabel(0) == "CG鉴赏"
                  && home.ButtonLabel(1) == "设置"
                  && home.ButtonLabel(2) == "角色鉴赏",
                  $"{home.HomeButtonCount}:{home.ButtonLabel(0)}/{home.ButtonLabel(1)}/{home.ButtonLabel(2)}");
            Check("button-objects", GameObject.Find("BtnGallery") != null
                  && GameObject.Find("BtnSettings") != null && GameObject.Find("BtnChara") != null,
                  $"{GameObject.Find("BtnGallery") != null}/{GameObject.Find("BtnSettings") != null}/{GameObject.Find("BtnChara") != null}");
            Check("visible-after-show", home.Visible && !home.SettingsVisible, $"{home.Visible}/{home.SettingsVisible}");

            // ---- 2) OpenGallery 回调 → Gallery.Visible 且 Home 隐藏
            home.OpenGallery();
            Check("open-gallery-callback", gallery.Visible && !home.Visible,
                  $"gallery={gallery.Visible} home={home.Visible}");
            gallery.Close();
            home.Show();
            Check("back-to-home", home.Visible && !gallery.Visible, $"{home.Visible}/{gallery.Visible}");

            // ---- 3) 设置子页：4 条音轨 + 标签正确（主音量/BGM/音效/角色声，无环绕音效）
            home.OpenSettingsPage();
            Check("settings-open", home.SettingsVisible, home.SettingsVisible);
            Check("four-sliders", home.SliderCount == 4, home.SliderCount);
            Check("slider-labels", home.SliderLabel(0) == "主音量" && home.SliderLabel(1) == "BGM"
                  && home.SliderLabel(2) == "音效" && home.SliderLabel(3) == "角色声",
                  $"{home.SliderLabel(0)}/{home.SliderLabel(1)}/{home.SliderLabel(2)}/{home.SliderLabel(3)}");

            // ---- 4) 改 slider → CgAudioSys 即时生效
            home.SliderAt(0).value = 0.75f;
            home.SliderAt(1).value = 0.23f;
            home.SliderAt(2).value = 0.5f;
            Check("slider-to-audio", Mathf.Abs(audio.VolumeOf(0) - 0.75f) < 1e-4f
                  && Mathf.Abs(audio.VolumeOf(1) - 0.23f) < 1e-4f
                  && Mathf.Abs(audio.VolumeOf(2) - 0.5f) < 1e-4f,
                  $"{audio.VolumeOf(0)}/{audio.VolumeOf(1)}/{audio.VolumeOf(2)}");
            Check("slider-value-readback", Mathf.Abs(home.SliderValue(1) - 0.23f) < 1e-4f, home.SliderValue(1));

            // ---- 5) 确定持久化（键名与 CgSettingsUi 成套一致）+ 新实例读取一致 + 取消回滚
            home.ApplySettings();
            bool keysOk = true;
            for (int i = 0; i < 4; i++)
                keysOk &= PlayerPrefs.HasKey("tkfm.cg.settings.v1.vol." + CgAudioSys.TrackKeys[i]);
            keysOk &= PlayerPrefs.HasKey("tkfm.cg.settings.v1.muted");
            Check("apply-persists-keys", keysOk,
                  $"master={PlayerPrefs.HasKey("tkfm.cg.settings.v1.vol.master")} muted={PlayerPrefs.HasKey("tkfm.cg.settings.v1.muted")}");
            Check("apply-persists-values", Mathf.Approximately(PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.master", -1f), 0.75f)
                  && Mathf.Approximately(PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.bgm", -1f), 0.23f)
                  && Mathf.Approximately(PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.se", -1f), 0.5f),
                  $"{PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.master", -1f)}/{PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.bgm", -1f)}/{PlayerPrefs.GetFloat("tkfm.cg.settings.v1.vol.se", -1f)}");
            Check("settings-closed-after-apply", !home.SettingsVisible, home.SettingsVisible);

            // 新实例 + 新音频实例：Initialize 内 LoadPrefs 应读回持久化音量
            home2 = CgHomeUi.Create(boot, data, new CgAudioSys(data, null) { Enabled = false },
                                    CgPlayerBootstrap.LoadUiFont());
            Check("prefs-restored", Mathf.Abs(home2.SliderValue(0) - 0.75f) < 1e-4f
                  && Mathf.Abs(home2.SliderValue(1) - 0.23f) < 1e-4f
                  && Mathf.Abs(home2.SliderValue(2) - 0.5f) < 1e-4f
                  && Mathf.Abs(home2.SliderValue(3) - 1f) < 1e-4f,
                  $"{home2.SliderValue(0)}/{home2.SliderValue(1)}/{home2.SliderValue(2)}/{home2.SliderValue(3)}");

            // 取消回滚：snapshot = 打开时的音量（0.75/0.23/0.5），改 0.9 后取消应回到 0.23
            home.OpenSettingsPage();
            home.SliderAt(1).value = 0.9f;
            Check("slider-live-before-cancel", Mathf.Abs(audio.VolumeOf(1) - 0.9f) < 1e-4f, audio.VolumeOf(1));
            home.CancelSettings();
            Check("cancel-rollback", !home.SettingsVisible
                  && Mathf.Abs(audio.VolumeOf(1) - 0.23f) < 1e-4f
                  && Mathf.Abs(audio.VolumeOf(0) - 0.75f) < 1e-4f,
                  $"vol={audio.VolumeOf(1)} visible={home.SettingsVisible}");
            Check("cancel-slider-resync", Mathf.Abs(home.SliderValue(1) - 0.23f) < 1e-4f, home.SliderValue(1));

            // CloseSettingsPage = 取消语义的通用关闭入口（Esc 落点同 CancelSettings）
            home.OpenSettingsPage();
            home.CloseSettingsPage();
            Check("close-settings-page", !home.SettingsVisible && Mathf.Abs(audio.VolumeOf(1) - 0.23f) < 1e-4f,
                  home.SettingsVisible);

            // ================================================================ F3/F4 播放小节
            // ---- F3-1) 帧率三段按钮存在（30/60/120）且默认选中 60（键已清，走默认值）
            home.OpenSettingsPage();
            Check("fps-buttons-exist", home.FpsButtonCount == 3
                  && home.FpsButtonLabel(0) == "30" && home.FpsButtonLabel(1) == "60"
                  && home.FpsButtonLabel(2) == "120",
                  $"{home.FpsButtonCount}:{home.FpsButtonLabel(0)}/{home.FpsButtonLabel(1)}/{home.FpsButtonLabel(2)}");
            Check("fps-default-60", home.FpsSelectedValue == 60, home.FpsSelectedValue);

            // ---- F3-2) 点 120 → OnFpsChanged 回调收到 120（回调注入捕获；
            //      不真断言 Application.targetFrameRate —— edit-mode 改全局状态会污染别的冒烟）
            int fpsGot = -1;
            home.OnFpsChanged = v => fpsGot = v;
            home.PressFpsButton(2);
            Check("fps-click-120-callback", fpsGot == 120, fpsGot);
            Check("fps-selected-after-click", home.FpsSelectedValue == 120, home.FpsSelectedValue);

            // ---- F3-3) 帧率持久化：走 Bootstrap 的真实回调实现（SetTargetFps）。
            //      它会真改 QualitySettings.vSyncCount / Application.targetFrameRate，
            //      先记录、断言后还原，避免污染其它冒烟。
            int oldVsync = QualitySettings.vSyncCount, oldTfr = Application.targetFrameRate;
            boot.SetTargetFps(120);
            Check("fps-pref-persisted", PlayerPrefs.HasKey(CgHomeUi.PrefFps)
                  && PlayerPrefs.GetInt(CgHomeUi.PrefFps, -1) == 120, PlayerPrefs.GetInt(CgHomeUi.PrefFps, -1));

            // ---- F4-1) 点击推进开关默认 ON（toggle 文字 ON，与 Bootstrap 未注入时的初始态一致）
            Check("clickadv-default-on", home.ClickAdvancesUi && home.ClickAdvToggleText == "ON",
                  $"{home.ClickAdvancesUi}/{home.ClickAdvToggleText}");

            // ---- F4-2) 切 OFF → OnClickAdvanceChanged 回调收到 false + UI 变 OFF；再切回 ON 还原
            bool advGot = true;
            home.OnClickAdvanceChanged = v => advGot = v;
            home.PressClickAdvToggle();
            Check("clickadv-off-callback", advGot == false && !home.ClickAdvancesUi
                  && home.ClickAdvToggleText == "OFF",
                  $"{advGot}/{home.ClickAdvancesUi}/{home.ClickAdvToggleText}");
            home.PressClickAdvToggle();
            Check("clickadv-back-on", advGot && home.ClickAdvancesUi, $"{advGot}/{home.ClickAdvancesUi}");

            // ---- F4-3) 持久化（真实落点 = Bootstrap.SetClickAdvancesInAuto；此处 boot.Runner
            //      为 null —— edit-mode 不跑 Start，方法须允许只持久化不写 Runner）
            boot.SetClickAdvancesInAuto(false);
            Check("clickadv-pref-persisted", PlayerPrefs.HasKey(CgHomeUi.PrefClickAdv)
                  && PlayerPrefs.GetInt(CgHomeUi.PrefClickAdv, -1) == 0,
                  PlayerPrefs.GetInt(CgHomeUi.PrefClickAdv, -1));
            QualitySettings.vSyncCount = oldVsync;   // 还原 edit-mode 全局帧率状态（防污染其它冒烟）
            Application.targetFrameRate = oldTfr;

            // ---- F4-4) 新实例读取回填：键里已有 fps=120 / clickAdv=0，重建 Home 应原样回填
            home3 = CgHomeUi.Create(boot, data, audio, CgPlayerBootstrap.LoadUiFont());
            home3.Show();
            home3.OpenSettingsPage();
            Check("fps-refill-new-instance", home3.FpsSelectedValue == 120, home3.FpsSelectedValue);
            Check("clickadv-refill-new-instance", !home3.ClickAdvancesUi && home3.ClickAdvToggleText == "OFF",
                  $"{home3.ClickAdvancesUi}/{home3.ClickAdvToggleText}");

            // ---- F4-5) Runner 推进门：autoMode + ClickAdvancesInAuto=false 时点击 Advance
            //      不推进（awaitingAdvance 保持）；=true 时推进；且 Tick 的自动定时器路径
            //      不受开关影响（否则 ClickAdvancesInAuto=false 时 auto 会卡死在推进门上）。
            //      用无头会话的 Runner（装配齐全），只手工摆/还原推进门状态，不跑剧本。
            var rr = session.Runner;
            bool svAuto = rr.autoMode, svClick = rr.ClickAdvancesInAuto,
                 svHeadless = rr.Headless, svAwait = rr.awaitingAdvance;
            rr.Headless = false;               // Advance 本身不看 Headless，仅防其它路径误入无头分支
            rr.autoMode = true;
            rr.ClickAdvancesInAuto = false;
            rr.awaitingAdvance = true;         // 手工摆到推进门上（edit-mode 无剧本协程在跑）
            rr.Advance();
            Check("runner-gate-blocks-click", rr.awaitingAdvance,
                  "autoMode=true + ClickAdvancesInAuto=false 时 Advance 不应推进");
            rr.ClickAdvancesInAuto = true;
            rr.Advance();
            Check("runner-gate-passes-click", !rr.awaitingAdvance, "ClickAdvancesInAuto=true 时 Advance 应推进");
            rr.ClickAdvancesInAuto = false;
            rr.autoMode = false;
            rr.awaitingAdvance = true;
            rr.ToggleAuto();                   // false→true：SetAutoMode 会武装 autoTimerAt = ClockMs+1500
            rr.Tick(CgCameraFx.ClockMs + 2000.0);
            Check("runner-auto-timer-bypasses-gate", !rr.awaitingAdvance,
                  "自动定时器推进不应受 ClickAdvancesInAuto 影响");
            rr.autoMode = svAuto; rr.ClickAdvancesInAuto = svClick;
            rr.Headless = svHeadless; rr.awaitingAdvance = svAwait;
            home.CloseSettingsPage();   // 回到纯首页，后续 9-slice/横幅断言与改动前状态一致

            // ================================================================ F5 CG自动播放
            // ---- F5-1) 默认 OFF（PrefAutoPlay 已在开头清掉 → CgHomeUi.DefaultAutoPlay=0）
            Check("autoplay-default-off", !home.AutoPlayUi && home.AutoPlayToggleText == "OFF",
                  $"{home.AutoPlayUi}/{home.AutoPlayToggleText}");

            // ---- F5-2) toggle 回调：翻到 ON / OFF 各断言一次（回调注入捕获）
            bool autoGot = false;
            home.OnAutoPlayChanged = v => autoGot = v;
            home.PressAutoPlayToggle();
            Check("autoplay-on-callback", autoGot && home.AutoPlayUi && home.AutoPlayToggleText == "ON",
                  $"{autoGot}/{home.AutoPlayUi}/{home.AutoPlayToggleText}");
            home.PressAutoPlayToggle();
            Check("autoplay-back-off", !autoGot && !home.AutoPlayUi && home.AutoPlayToggleText == "OFF",
                  $"{autoGot}/{home.AutoPlayUi}/{home.AutoPlayToggleText}");

            // ---- F5-3) 持久化（真实落点 = Bootstrap.SetAutoPlayOnStart）+ 新实例回填。
            //      home3 是 F4-4 建的新实例，建时该键缺省 = OFF；重开设置子页
            //      （OpenSettingsPage → SyncPlaybackPrefs）后应回填到持久化值 ON。
            boot.SetAutoPlayOnStart(true);
            Check("autoplay-pref-persisted", PlayerPrefs.HasKey(CgHomeUi.PrefAutoPlay)
                  && PlayerPrefs.GetInt(CgHomeUi.PrefAutoPlay, -1) == 1,
                  PlayerPrefs.GetInt(CgHomeUi.PrefAutoPlay, -1));
            Check("autoplay-ui-refill-before-open", !home3.AutoPlayUi && home3.AutoPlayToggleText == "OFF",
                  $"{home3.AutoPlayUi}/{home3.AutoPlayToggleText}");
            // F4-4 建完后 home3 的设置子页一直开着（OpenSettingsPage 有 SettingsVisible 早退），
            // 先关再开才是真实的「打开子页 → SyncPlaybackPrefs 回填」路径。
            home3.CloseSettingsPage();
            home3.OpenSettingsPage();
            Check("autoplay-refill-new-instance", home3.AutoPlayUi && home3.AutoPlayToggleText == "ON",
                  $"{home3.AutoPlayUi}/{home3.AutoPlayToggleText}");
            home3.CloseSettingsPage();

            // ---- F5-4) Runner 起播钩子：PendingAutoStart 由 StartScript 消费一次后
            //      自动进入 auto；没有 pending 时不强开 auto（不能把用户手动关掉的 auto 打开）。
            //      用 F4-5 同款手工摆状态手法（session.Runner 装配齐全，PausedStart=true
            //      所以 Execute 停在 WaitUnpause，StartScript 的同步段在首个 await 前完成；
            //      savg10091 的页面/bundle 已被 session.Run 装过，走进程级缓存很便宜）。
            var rr2 = session.Runner;
            bool svAuto2 = rr2.autoMode, svHeadless2 = rr2.Headless;
            rr2.Headless = false;
            rr2.autoMode = false;
            rr2.PendingAutoStart = true;
            rr2.StartScript("10091", true);
            Check("runner-pending-autostart", rr2.autoMode && !rr2.PendingAutoStart,
                  $"auto={rr2.autoMode} pending={rr2.PendingAutoStart}");
            rr2.autoMode = false;
            rr2.PendingAutoStart = false;
            rr2.StartScript("10091", true);
            Check("runner-no-pending-stays-manual", !rr2.autoMode && !rr2.PendingAutoStart,
                  $"auto={rr2.autoMode} pending={rr2.PendingAutoStart}");
            rr2.autoMode = svAuto2; rr2.Headless = svHeadless2; rr2.PendingAutoStart = false;

            // ---- 9-slice：首页面板乘数应按 1142×2060 设计尺寸等比换算（CgSettingsUi.SliceTo 口径）
            var mult = home.SliceMultipliers();
            Check("panel-slice-scaled", mult.ContainsKey("homePanel") && mult["homePanel"] > 1f
                  && mult["homePanel"] < 400f, mult.ContainsKey("homePanel") ? mult["homePanel"] : -1f);

            // ---- 6) 角色鉴赏点击 → OnOpenCharaViewer 回调（CgCharaViewerUi demo，2026-11-14；
            //     「功能暂时未实现」Toast/横幅已随 demo 下线，home 上不再有 Toast 成员）
            bool charaOpened = false;
            home.OnOpenCharaViewer = () => { charaOpened = true; home.Hide(); };
            home.PressHomeButton(2);
            Check("chara-opens-viewer", charaOpened && !home.Visible,
                  $"{charaOpened}/{home.Visible}");
            home.Show();   // 还原首页可见态，后续 Headless 断言不受影响

            // ---- 7) Headless=true 时 Create 不建画布（不参入批跑）
            boot2Go = new GameObject("CgHomeSmokeBootHeadless");
            var boot2 = boot2Go.AddComponent<CgPlayerBootstrap>();
            boot2.Headless = true;
            homeHeadless = CgHomeUi.Create(boot2, data, audio, CgPlayerBootstrap.LoadUiFont());
            Check("headless-no-canvas", homeHeadless.IsHeadless && !homeHeadless.CanvasCreated
                  && homeHeadless.SliderCount == 0,
                  $"{homeHeadless.IsHeadless}/{homeHeadless.CanvasCreated}/{homeHeadless.SliderCount}");
            homeHeadless.Show();
            homeHeadless.OpenSettingsPage();
            Check("headless-show-noop", !homeHeadless.Visible && !homeHeadless.SettingsVisible,
                  $"{homeHeadless.Visible}/{homeHeadless.SettingsVisible}");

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
            if (home != null) UnityEngine.Object.DestroyImmediate(home.gameObject);
            if (home2 != null) UnityEngine.Object.DestroyImmediate(home2.gameObject);
            if (home3 != null) UnityEngine.Object.DestroyImmediate(home3.gameObject);
            if (homeHeadless != null) UnityEngine.Object.DestroyImmediate(homeHeadless.gameObject);
            if (gallery != null) UnityEngine.Object.DestroyImmediate(gallery.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
            if (boot2Go != null) UnityEngine.Object.DestroyImmediate(boot2Go);
            CgSettingsUi.ClearPrefs();
            PlayerPrefs.DeleteKey(CgHomeUi.PrefFps);        // F3/F4/F5 键不归 ClearPrefs 管，单独清
            PlayerPrefs.DeleteKey(CgHomeUi.PrefClickAdv);
            PlayerPrefs.DeleteKey(CgHomeUi.PrefAutoPlay);
        }

        string outPath = "D:/Unity/exp/out/home_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[home-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
