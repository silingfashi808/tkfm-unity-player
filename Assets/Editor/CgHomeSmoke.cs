// 首页（CgHomeUi）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log
// 不依赖 Play Mode：CgHomeUi 的构建/显隐/设置子页都是同步的，直接驱动并断言
// 首页 3 按钮 + 标题、OpenGallery 回调、设置子页 4 轨（音量即时生效/确定持久化/取消回滚）、
// 播放小节（F3 帧率三段按钮 / F4 自动时点击推进 / F5 CG自动播放：回调、持久化、新实例回填、
// Runner 起播钩子）、角色鉴赏按钮触发 viewer 打开回调、Headless 不建画布。
// 【2026-11-15 新增】F3/F4/F5 的 UI_Option 花纹胶囊样式断言：胶囊 sprite/border/白字深字/
// 点击切换/等比宽高比/pixelsPerUnitMultiplier 换算 + CapturePng 出图
// out/home_smoke/pill_buttons.png（只做像素统计，不看图片内容）。
// 【2026-11-15 任务3】首页系统返回键 → 「是否退出播放器」确认弹窗（复用 CgConfirmPopup，与
// CG 播放 SKIP 确认同一个类）：纯首页 Esc 弹窗 / 取消不退出 / 确定触发编辑态退出标志 /
// 设置子页 Esc 仍走 CancelSettings 不弹 / Loading.Visible 为真时 Esc 仍能取消（优先级坑）/
// 弹窗打开输入不透传 / 无 Home 安全 no-op / CgHomeUi 注入点。edit-mode 不真退出编辑器
//（QuitApp 在 UNITY_EDITOR 下只置 QuitRequestedForTest），入场动画用 StepAnimForTest 显式推进。
// 真值出处：uis.bundle / UI_Option typetree → work/tmp/fps_toggle_probe/fps_toggle_probe.json。
// edit-mode 没有 PlayerLoop：布局断言靠 Canvas.ForceUpdateCanvases（CgHomeUi 内部已做），
// 销毁一律 DestroyImmediate（同 CgGallerySmoke）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            PlayerPrefs.DeleteKey(CgHomeUi.PrefNoAutoTextlessCg);
            PlayerPrefs.DeleteKey(CgHomeUi.PrefDebug);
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
            Check("home-buttons", home.HomeButtonCount == 4
                  && home.ButtonLabel(0) == "CG鉴赏"
                  && home.ButtonLabel(1) == "设置"
                  && home.ButtonLabel(2) == "角色鉴赏"
                  && home.ButtonLabel(3) == "回忆",
                  $"{home.HomeButtonCount}:{home.ButtonLabel(0)}/{home.ButtonLabel(1)}/{home.ButtonLabel(2)}/{home.ButtonLabel(3)}");
            Check("button-objects", GameObject.Find("BtnGallery") != null
                  && GameObject.Find("BtnSettings") != null && GameObject.Find("BtnChara") != null
                  && GameObject.Find("BtnMemories") != null,
                  $"{GameObject.Find("BtnGallery") != null}/{GameObject.Find("BtnSettings") != null}/{GameObject.Find("BtnChara") != null}/{GameObject.Find("BtnMemories") != null}");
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

            // ================================================================ 无文本 CG 展示门不自动播放（2026-12-19）
            // ---- N1) 默认 ON（键已在开头清掉 → DefaultNoAutoTextlessCg=1；Runner 字段默认也 true）
            Check("noauto-default-on", home.NoAutoTextlessCgUi && home.NoAutoTextlessCgToggleText == "ON",
                  $"{home.NoAutoTextlessCgUi}/{home.NoAutoTextlessCgToggleText}");
            Check("noauto-runner-default-on", session.Runner.NoAutoInTextlessCg,
                  session.Runner.NoAutoInTextlessCg);
            // ---- N2) toggle 回调：翻到 OFF / ON 各断言一次
            bool noAutoGot = true;
            home.OnNoAutoTextlessCgChanged = v => noAutoGot = v;
            home.PressNoAutoTextlessCgToggle();
            Check("noauto-off-callback", noAutoGot == false && !home.NoAutoTextlessCgUi
                  && home.NoAutoTextlessCgToggleText == "OFF",
                  $"{noAutoGot}/{home.NoAutoTextlessCgUi}/{home.NoAutoTextlessCgToggleText}");
            home.PressNoAutoTextlessCgToggle();
            Check("noauto-back-on", noAutoGot && home.NoAutoTextlessCgUi
                  && home.NoAutoTextlessCgToggleText == "ON",
                  $"{noAutoGot}/{home.NoAutoTextlessCgUi}/{home.NoAutoTextlessCgToggleText}");
            // ---- N3) 持久化（真实落点 = Bootstrap.SetNoAutoInTextlessCg）+ 新实例重开回填
            boot.SetNoAutoInTextlessCg(false);
            Check("noauto-pref-persisted", PlayerPrefs.HasKey(CgHomeUi.PrefNoAutoTextlessCg)
                  && PlayerPrefs.GetInt(CgHomeUi.PrefNoAutoTextlessCg, -1) == 0,
                  PlayerPrefs.GetInt(CgHomeUi.PrefNoAutoTextlessCg, -1));
            home.CloseSettingsPage();
            home3.CloseSettingsPage();
            home3.OpenSettingsPage();          // SyncPlaybackPrefs 回填 OFF
            Check("noauto-refill-new-instance-off", !home3.NoAutoTextlessCgUi
                  && home3.NoAutoTextlessCgToggleText == "OFF",
                  $"{home3.NoAutoTextlessCgUi}/{home3.NoAutoTextlessCgToggleText}");
            boot.SetNoAutoInTextlessCg(true);  // 还原默认 ON（后续胶囊样式用例基线）
            Check("noauto-pref-restore-on", PlayerPrefs.GetInt(CgHomeUi.PrefNoAutoTextlessCg, -1) == 1,
                  PlayerPrefs.GetInt(CgHomeUi.PrefNoAutoTextlessCg, -1));
            home3.CloseSettingsPage();
            home3.OpenSettingsPage();
            Check("noauto-refill-new-instance-on", home3.NoAutoTextlessCgUi
                  && home3.NoAutoTextlessCgToggleText == "ON",
                  $"{home3.NoAutoTextlessCgUi}/{home3.NoAutoTextlessCgToggleText}");
            home3.CloseSettingsPage();
            // ---- N4) 第 5 行加入后设置子页纵向版式仍在面板内（不溢出、不压底部按钮）
            home.OpenSettingsPage();
            bool layoutFit = home.SettingsLayoutFits(out string layoutDetail);
            Check("noauto-settings-layout-fits", layoutFit, layoutDetail);
            home.CloseSettingsPage();

            // ================================================================ F6 调试模式（2026-11-29）
            // ---- F6-1) 默认 OFF（PrefDebug 开头已清 → CgHomeUi.DefaultDebug=0）；home3 是干净新实例
            Check("debug-default-off", !home3.DebugUi && home3.DebugToggleText == "OFF",
                  $"{home3.DebugUi}/{home3.DebugToggleText}");

            // ---- F6-2) toggle 回调：翻到 ON / OFF 各断言一次 + 胶囊随态换 sprite
            bool dbgGot = false;
            home3.OnDebugChanged = v => dbgGot = v;
            home3.PressDebugToggle();
            var dbgOnPill = home3.DebugPill();
            Check("debug-on-callback", dbgGot && home3.DebugUi && home3.DebugToggleText == "ON"
                  && dbgOnPill != null && dbgOnPill.SpriteName == "pillOn",
                  $"{dbgGot}/{home3.DebugUi}/{home3.DebugToggleText}/{dbgOnPill?.SpriteName}");
            home3.PressDebugToggle();
            var dbgOffPill = home3.DebugPill();
            Check("debug-back-off", !dbgGot && !home3.DebugUi && home3.DebugToggleText == "OFF"
                  && dbgOffPill != null && dbgOffPill.SpriteName == "pillOff",
                  $"{dbgGot}/{home3.DebugUi}/{home3.DebugToggleText}/{dbgOffPill?.SpriteName}");

            // ---- F6-3) 调试模式胶囊等比 276:108（与 F3/F4/F5 同款版式）
            bool dbgRatioOk = dbgOnPill != null && dbgOnPill.Height > 1f
                && Mathf.Abs(dbgOnPill.Width / dbgOnPill.Height - 276f / 108f) < 0.02f;
            Check("debug-pill-aspect-276-108", dbgRatioOk,
                  $"{dbgOnPill?.Width:F1}x{dbgOnPill?.Height:F1} target={276f/108f:F4}");

            // ---- F6-4) 持久化（真实落点 = Bootstrap.SetDebugMode；编辑态无驱动则仅写数据态+键）
            //      + 新实例重开子页回填。默认态下 CgDebugTweaks 基线全关（无 debug.cfg）。
            boot.SetDebugMode(true);
            Check("debug-pref-persisted", PlayerPrefs.HasKey(CgHomeUi.PrefDebug)
                  && PlayerPrefs.GetInt(CgHomeUi.PrefDebug, -1) == 1
                  && CgDebugTweaks.DebugMode,
                  $"{PlayerPrefs.GetInt(CgHomeUi.PrefDebug, -1)}/mode={CgDebugTweaks.DebugMode}");
            home3.CloseSettingsPage();
            home3.OpenSettingsPage();          // SyncPlaybackPrefs 回填 = ON
            Check("debug-refill-new-instance", home3.DebugUi && home3.DebugToggleText == "ON",
                  $"{home3.DebugUi}/{home3.DebugToggleText}");
            // 关闭调试 → 键回 0、全局模式回 false；清理现场给后续胶囊样式测试一个干净基线
            boot.SetDebugMode(false);
            Check("debug-off-persisted-clears", PlayerPrefs.GetInt(CgHomeUi.PrefDebug, -1) == 0
                  && !CgDebugTweaks.DebugMode,
                  $"{PlayerPrefs.GetInt(CgHomeUi.PrefDebug, -1)}/mode={CgDebugTweaks.DebugMode}");
            home3.CloseSettingsPage();

            // ================================================================ F3/F4/F5 花纹胶囊样式（2026-11-15）
            // 真值：uis.bundle / UI_Option（work/tmp/fps_toggle_probe/fps_toggle_probe.json）：
            //   UIbtn_089(蓝/ON) 与 UIbtn_089a(白/OFF) 均 276×108、m_Border=(136,0,136,0)、
            //   四角 alpha=0；选中/ON = 蓝胶囊+白字，未选/OFF = 白胶囊+#4F4C72 深字。
            // 全部用数值断言；末尾 CapturePng 出一张图供人眼比对，并对该 PNG 做像素统计
            //（禁看图片内容 —— 只按按钮中心区取 RGB 均值）。
            home.CloseSettingsPage();
            home.OpenSettingsPage();          // 重新打开 = SyncPlaybackPrefs 回填（fps 已被写成 120）
            const float DESIGN_W = 276f, DESIGN_H = 108f, DESIGN_BORDER = 136f;
            Color deep = CgHomeUi.PillDeepColor;
            bool ColorNear(Color a, Color b) =>
                Mathf.Abs(a.r - b.r) < 0.02f && Mathf.Abs(a.g - b.g) < 0.02f && Mathf.Abs(a.b - b.b) < 0.02f;
            bool BorderOk(Vector4 b) =>
                Mathf.Abs(b.x - DESIGN_BORDER) < 0.01f && Mathf.Abs(b.y) < 0.01f
                && Mathf.Abs(b.z - DESIGN_BORDER) < 0.01f && Mathf.Abs(b.w) < 0.01f;

            // ---- P1) 胶囊 sprite 本体：pillOn/pillOff 底图、border、白 tint、Sliced
            var sel = home.FpsPill(home.FpsSelectedIndex);      // 当前选中段（默认回填 120 → idx2）
            var off = home.FpsPill(0);                          // 未选中段
            Check("pill-sprite-on-pillOn", sel != null && sel.SpriteName == "pillOn",
                  sel != null ? sel.SpriteName : "null");
            Check("pill-sprite-off-pillOff", off != null && off.SpriteName == "pillOff",
                  off != null ? off.SpriteName : "null");
            Check("pill-border-136-0-136-0", sel != null && off != null
                  && BorderOk(sel.Border) && BorderOk(off.Border),
                  $"on={sel?.Border} off={off?.Border}");
            Check("pill-white-tint-sliced", sel != null && off != null
                  && sel.IsWhiteTint && off.IsWhiteTint
                  && sel.ImgType == Image.Type.Sliced && off.ImgType == Image.Type.Sliced,
                  $"on={sel?.IsWhiteTint}/{sel?.ImgType} off={off?.IsWhiteTint}/{off?.ImgType}");

            // ---- P2) F3 选中/未选中文字色：选 = 白，未选 = #4F4C72 深字
            Check("fps-selected-white-unselected-deep", sel != null && off != null
                  && ColorNear(sel.TextColor, Color.white) && ColorNear(off.TextColor, deep),
                  $"sel={sel?.TextColor} off={off?.TextColor} deep={deep}");

            // ---- P3) 点击切换：点 30 段 → 它变 pillOn+白字，原选中段（120）变 pillOff+深字
            int prevSelIdx = home.FpsSelectedIndex;
            home.PressFpsButton(0);
            var p0 = home.FpsPill(0);
            var pPrev = home.FpsPill(prevSelIdx);
            Check("fps-click-switches-pill", p0.SpriteName == "pillOn" && ColorNear(p0.TextColor, Color.white)
                  && pPrev.SpriteName == "pillOff" && ColorNear(pPrev.TextColor, deep),
                  $"idx0={p0.SpriteName}/{p0.TextColor} prev{prevSelIdx}={pPrev.SpriteName}/{pPrev.TextColor}");

            // ---- P4) F4/F5 ON = pillOn+白字、OFF = pillOff+深字；点击翻转
            //      SyncPlaybackPrefs 后（pref clickAdv=0 / autoPlay=1）：F4=OFF(白) / F5=ON(蓝)。
            var ca0 = home.ClickAdvPill();
            var ap0 = home.AutoPlayPill();
            Check("f4-off-pilloff-deep", ca0.SpriteName == "pillOff" && ColorNear(ca0.TextColor, deep)
                  && ca0.Text == "OFF", $"{ca0.SpriteName}/{ca0.TextColor}/{ca0.Text}");
            Check("f5-on-pillon-white", ap0.SpriteName == "pillOn" && ColorNear(ap0.TextColor, Color.white)
                  && ap0.Text == "ON", $"{ap0.SpriteName}/{ap0.TextColor}/{ap0.Text}");
            home.PressClickAdvToggle();      // F4 OFF -> ON
            home.PressAutoPlayToggle();      // F5 ON -> OFF
            var ca = home.ClickAdvPill();
            var ap = home.AutoPlayPill();
            Check("f4f5-click-flips-pill", ca.SpriteName == "pillOn" && ColorNear(ca.TextColor, Color.white)
                  && ap.SpriteName == "pillOff" && ColorNear(ap.TextColor, deep),
                  $"f4={ca.SpriteName}/{ca.TextColor} f5={ap.SpriteName}/{ap.TextColor}");

            // ---- P4b) 2026-12-19 新增「CG展示不自动播放」胶囊：默认 ON = pillOn+白字；点击翻转
            var na0 = home.NoAutoTextlessCgPill();
            Check("p4b-noauto-default-on-pillon", na0 != null && na0.SpriteName == "pillOn"
                  && ColorNear(na0.TextColor, Color.white) && na0.Text == "ON",
                  $"{na0?.SpriteName}/{na0?.TextColor}/{na0?.Text}");
            home.PressNoAutoTextlessCgToggle();   // ON -> OFF
            var na1 = home.NoAutoTextlessCgPill();
            Check("p4b-noauto-off-pilloff-deep", na1 != null && na1.SpriteName == "pillOff"
                  && ColorNear(na1.TextColor, deep) && na1.Text == "OFF",
                  $"{na1?.SpriteName}/{na1?.TextColor}/{na1?.Text}");
            home.PressNoAutoTextlessCgToggle();   // 还原 ON
            var na2 = home.NoAutoTextlessCgPill();
            Check("p4b-noauto-back-on-pillon", na2 != null && na2.SpriteName == "pillOn"
                  && ColorNear(na2.TextColor, Color.white) && na2.Text == "ON",
                  $"{na2?.SpriteName}/{na2?.TextColor}/{na2?.Text}");

            // ---- P5) 宽高比 ≈ 276:108（F3 三段 + F4/F5/新开关，全部等比）
            bool RatioOk(CgHomeUi.PillProbe p) => p != null && p.Height > 1f
                && Mathf.Abs(p.Width / p.Height - DESIGN_W / DESIGN_H) < 0.02f;
            bool allRatio = Enumerable.Range(0, home.FpsButtonCount).All(i => RatioOk(home.FpsPill(i)))
                            && RatioOk(ca) && RatioOk(ap) && RatioOk(na2);
            Check("pill-aspect-276-108", allRatio,
                  $"fps={home.FpsPill(0)?.Width:F1}x{home.FpsPill(0)?.Height:F1} " +
                  $"f4={ca.Width:F1}x{ca.Height:F1} f5={ap.Width:F1}x{ap.Height:F1} " +
                  $"new={na2.Width:F1}x{na2.Height:F1} target={DESIGN_W/DESIGN_H:F4}");

            // ---- P6) pixelsPerUnitMultiplier 换算：= 108/显示高，且换算后左右 border 合计 ≤ 按钮宽
            //      （左右 136 固定饰件区不能溢出按钮；136/mult = 136*showH/108）
            bool MultOk(CgHomeUi.PillProbe p) => p != null && p.Height > 1f
                && Mathf.Abs(p.Multiplier - DESIGN_H / p.Height) < 0.05f
                && p.BorderUiPx <= p.Width + 0.5f;
            bool allMult = Enumerable.Range(0, home.FpsButtonCount).All(i => MultOk(home.FpsPill(i)))
                           && MultOk(ca) && MultOk(ap) && MultOk(na2);
            var f4p = ca;
            Check("pill-multiplier-scales-border", allMult,
                  $"f4 mult={f4p.Multiplier:F4} borderUI={f4p.BorderUiPx:F1} w={f4p.Width:F1} " +
                  $"new mult={na2.Multiplier:F4} (108/{f4p.Height:F1}={DESIGN_H/f4p.Height:F4})");

            // ---- P7) Text 版式：108 基准下 80 高 / y +5，换算到实际显示高
            bool TextLayoutOk(CgHomeUi.PillProbe p) => p != null && p.Height > 1f
                && Mathf.Abs(p.TextH - 80f / DESIGN_H * p.Height) < 0.6f
                && Mathf.Abs(p.TextY - 5f / DESIGN_H * p.Height) < 0.6f;
            bool allText = Enumerable.Range(0, home.FpsButtonCount).All(i => TextLayoutOk(home.FpsPill(i)))
                           && TextLayoutOk(ca) && TextLayoutOk(ap) && TextLayoutOk(na2);
            Check("pill-text-80h-y5-scaled", allText,
                  $"f4 TextH={ca.TextH:F2} TextY={ca.TextY:F2} h={ca.Height:F1} " +
                  $"new TextH={na2.TextH:F2} TextY={na2.TextY:F2} " +
                  $"exp={80f/DESIGN_H*ca.Height:F2}/{5f/DESIGN_H*ca.Height:F2}");

            // ---- P8) CapturePng 出图 + 像素统计（禁看图片内容，只按中心区取 RGB 均值）
            //      把画布钉成 720×1600 的 WorldSpace 渲染，量到的 5 枚按钮矩形也在这一刻取回。
            string shot = "D:/Unity/exp/out/home_smoke/pill_buttons.png";
            Color32[] px; Dictionary<string, Rect> rects;
            bool shotOk = home.CapturePng(shot, 720, 1600, out px, out rects)
                          && File.Exists(shot) && px != null && px.Length == 720 * 1600;
            Check("pill-capture-png", shotOk, shot);

            // 把「画布左上角原点、y 向下」的 Rect 换成 GetPixels32 行序（y=0 是屏幕底行），
            // 取按钮中心区 x∈[0.30,0.70]、y∈[0.30,0.70]（避开左右菱形饰件与文字）算 RGB 均值。
            Func<Rect, Color> CenterColor = (r) =>
            {
                int w = 720, h = 1600;
                int x0 = (int)(r.xMin + r.width * 0.30f), x1 = (int)(r.xMin + r.width * 0.70f);
                int yTop = (int)(r.yMin + r.height * 0.30f), yBot = (int)(r.yMin + r.height * 0.70f);
                double sr = 0, sg = 0, sb = 0; int n = 0;
                for (int py = yTop; py < yBot; py++)
                    for (int pxx = x0; pxx < x1; pxx++)
                    {
                        int row = h - 1 - py;          // 翻到 GetPixels32 的底行起序
                        if (row < 0 || row >= h || pxx < 0 || pxx >= w) continue;
                        var c = px[row * w + pxx];
                        sr += c.r; sg += c.g; sb += c.b; n++;
                    }
                return n > 0 ? new Color((float)(sr / n / 255.0), (float)(sg / n / 255.0),
                                         (float)(sb / n / 255.0)) : Color.clear;
            };
            // P3 把选中段切到了 fps0（30），所以这里按当前 FpsSelectedIndex 动态取「选中/未选中」
            // 两枚按钮的矩形，不能写死 fps2=蓝 / fps0=白。
            int selIdx = home.FpsSelectedIndex;
            int offIdx = selIdx == 0 ? 2 : 0;
            Color cOn = rects.ContainsKey("fps" + selIdx) ? CenterColor(rects["fps" + selIdx]) : Color.clear;
            Color cOff = rects.ContainsKey("fps" + offIdx) ? CenterColor(rects["fps" + offIdx]) : Color.clear;
            Check("pill-png-selected-blue", cOn.b > cOn.r + 0.20f && cOn.b > 0.65f && cOn.g > 0.45f,
                  $"选中心(fps{selIdx}) RGB=({cOn.r:F3},{cOn.g:F3},{cOn.b:F3}) 期望蓝≈(0.22,0.71,0.96)");
            Check("pill-png-unselected-near-white", cOff.r > 0.78f && cOff.g > 0.78f && cOff.b > 0.78f,
                  $"未选中心(fps{offIdx}) RGB=({cOff.r:F3},{cOff.g:F3},{cOff.b:F3}) 期望白≈(0.94,0.96,0.99)");
            home.CloseSettingsPage();        // 还原纯首页，后续 9-slice/角色鉴赏断言与改动前一致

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

            // ================================================================ 任务3：首页返回键 → 退出确认弹窗
            // 复用 CgConfirmPopup（与 SKIP 确认同一个类）。edit-mode 无 PlayerLoop：
            //   StepForegroundForTest 驱动与真机完全同一段 HandleForegroundInput（分支顺序不漂移），
            //   显式给 escDown / loadingVisible；入场动画用 StepAnimForTest 显式推进，不靠帧循环。
            //   退出动作 QuitApp 在 UNITY_EDITOR 下只置 QuitRequestedForTest，绝不真退出编辑器。
            // 用独立的 boot3/home4 装配，与上面的 home/home2/home3 状态解耦；每个用例前重置静态标志。
            GameObject boot3Go = null;
            CgHomeUi home4 = null;
            try
            {
                boot3Go = new GameObject("CgHomeSmokeBootExit");
                var boot3 = boot3Go.AddComponent<CgPlayerBootstrap>();
                home4 = CgHomeUi.Create(boot3, data, audio, CgPlayerBootstrap.LoadUiFont());
                home4.Show();
                home4.OnQuitRequested = () => { };   // 本冒烟不经首页按钮触发退出，仅留注入点
                boot3.SetupExitConfirmForTest(home4, CgPlayerBootstrap.LoadUiFont());
                var popup = boot3.ExitConfirmForTest;
                Check("exit-popup-class", popup != null
                      && popup.GetType().Name == "CgConfirmPopup"
                      && !boot3.ExitConfirmVisible,
                      popup != null ? popup.GetType().Name : "null");
                Check("exit-popup-text", popup != null && popup.BodyString == CgConfirmPopup.ExitBody
                      && popup.BodyString == "是否退出播放器",
                      popup != null ? popup.BodyString : "null");
                Check("exit-popup-order", popup != null
                      && popup.SortingOrder == CgPlayerBootstrap.ExitConfirmSortingOrder
                      && popup.SortingOrder > home4.CanvasOrder,
                      popup != null ? $"{popup.SortingOrder} > home {home4.CanvasOrder}" : "null");

                // ① 纯首页按 Esc → 弹窗显示，分支 = home-exit-confirm-open；输入被整体吞掉
                CgPlayerBootstrap.QuitRequestedForTest = false;
                string br1 = boot3.StepForegroundForTest(true, false);
                Check("exit-esc-opens-popup", br1 == "home-exit-confirm-open"
                      && boot3.ExitConfirmVisible && boot3.LastInputSwallowedForTest,
                      $"branch={br1} visible={boot3.ExitConfirmVisible} swallowed={boot3.LastInputSwallowedForTest}");
                // 入场动画（0.4s 收尾）用显式步进，不靠 PlayerLoop
                popup.StepAnimForTest(0.4f);
                Check("exit-popup-anim-settled", !popup.AnimPlaying
                      && Mathf.Abs(popup.PanelScaleY - 1f) < 0.01f
                      && Mathf.Abs(popup.MaskAlpha - 0.5019608f) < 0.003f
                      && popup.MaskBlocksRay,
                      $"sy={popup.PanelScaleY:F3} a={popup.MaskAlpha:F4} ray={popup.MaskBlocksRay}");

                // ② 弹窗打开期间再按 Esc → 取消（关闭弹窗、不退出）；分支 = exit-confirm
                string br2 = boot3.StepForegroundForTest(true, false);
                Check("exit-esc-cancels", br2 == "exit-confirm" && !boot3.ExitConfirmVisible
                      && !CgPlayerBootstrap.QuitRequestedForTest && boot3.LastInputSwallowedForTest,
                      $"branch={br2} visible={boot3.ExitConfirmVisible} quit={CgPlayerBootstrap.QuitRequestedForTest}");

                // ③ 确定按钮 → QuitRequestedForTest=true（编辑态不真退出），注入回调也触发一次；
                //    退出弹窗自身的 onConfirm 同时 Hide（首页无 CgRunner 回调链，隐藏由 Bootstrap 负责）
                boot3.StepForegroundForTest(true, false);   // 重新打开弹窗
                int quitCb = 0;
                boot3.OnQuitRequested = () => quitCb++;
                CgPlayerBootstrap.QuitRequestedForTest = false;
                popup.Confirm();
                Check("exit-confirm-quits", CgPlayerBootstrap.QuitRequestedForTest && quitCb == 1,
                      $"flag={CgPlayerBootstrap.QuitRequestedForTest} cb={quitCb}");
                Check("exit-popup-hidden-after-confirm", !boot3.ExitConfirmVisible, boot3.ExitConfirmVisible);

                // ④ 【优先级坑】弹窗打开时 Loading.Visible=true：Esc 仍走 exit-confirm 取消，不被 loading 吞掉
                boot3.StepForegroundForTest(true, false);   // 打开弹窗
                string br4 = boot3.StepForegroundForTest(true, true);
                Check("exit-esc-beats-loading", br4 == "exit-confirm" && !boot3.ExitConfirmVisible,
                      $"branch={br4} visible={boot3.ExitConfirmVisible}（loadingVisible=true 仍应能取消）");

                // ⑤ 设置子页打开时 Esc → CancelSettings，绝不弹退出确认
                home4.OpenSettingsPage();
                string br5 = boot3.StepForegroundForTest(true, false);
                Check("exit-settings-esc-no-popup", br5 == "home-settings"
                      && !boot3.ExitConfirmVisible && !home4.SettingsVisible,
                      $"branch={br5} popup={boot3.ExitConfirmVisible} settings={home4.SettingsVisible}");

                // ⑥ 弹窗打开时输入整体不透传（点击/其它键都不吃到推进分支）
                home4.CloseSettingsPage();
                boot3.StepForegroundForTest(true, false);   // 打开弹窗
                string br6 = boot3.StepForegroundForTest(false, false, mDown: true, gDown: true);
                Check("exit-popup-swallows-input", br6 == "exit-confirm"
                      && boot3.ExitConfirmVisible && boot3.LastInputSwallowedForTest,
                      $"branch={br6} swallowed={boot3.LastInputSwallowedForTest}");
                boot3.StepForegroundForTest(true, false);   // 关掉弹窗，保持纯首页

                // ⑦ Headless / 无 Home 时安全 no-op：新建无 Home 的 boot，建弹窗后按 Esc 不抛异常
                CgPlayerBootstrap.QuitRequestedForTest = false;   // 用例前重置（③ 刚置过 true）
                var boot4Go = new GameObject("CgHomeSmokeBootNoHome");
                try
                {
                    var boot4 = boot4Go.AddComponent<CgPlayerBootstrap>();
                    boot4.SetupExitConfirmForTest(null, CgPlayerBootstrap.LoadUiFont());
                    string br7 = boot4.StepForegroundForTest(true, false);
                    Check("exit-no-home-noop", boot4.ExitConfirmForTest != null
                          && !boot4.ExitConfirmVisible && !CgPlayerBootstrap.QuitRequestedForTest,
                          $"branch={br7} visible={boot4.ExitConfirmVisible}");
                }
                finally { UnityEngine.Object.DestroyImmediate(boot4Go); }

                // ⑧ CgHomeUi 注入点存在（RequestQuit 未来按钮共用；本任务退出动作在 Bootstrap 侧）
                int homeQuitCb = 0;
                home4.OnQuitRequested = () => homeQuitCb++;
                home4.RequestQuit();
                Check("exit-home-injection-point", homeQuitCb == 1, homeQuitCb);
            }
            finally
            {
                if (home4 != null) UnityEngine.Object.DestroyImmediate(home4.gameObject);
                if (boot3Go != null) UnityEngine.Object.DestroyImmediate(boot3Go);
                CgPlayerBootstrap.QuitRequestedForTest = false;   // 每个用例后复位静态标志
            }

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
            PlayerPrefs.DeleteKey(CgHomeUi.PrefNoAutoTextlessCg);
            PlayerPrefs.DeleteKey(CgHomeUi.PrefDebug);
            CgDebugTweaks.Reset();
        }

        string outPath = "D:/Unity/exp/out/home_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[home-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
