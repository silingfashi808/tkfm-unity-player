// 首页（CgHomeUi）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log
// 不依赖 Play Mode：CgHomeUi 的构建/显隐/设置子页都是同步的，直接驱动并断言
// 首页 3 按钮 + 标题、OpenGallery 回调、设置子页 4 轨（音量即时生效/确定持久化/取消回滚）、
// 角色鉴赏的「未实现」横幅、Headless 不建画布。
// edit-mode 没有 PlayerLoop：布局断言靠 Canvas.ForceUpdateCanvases（CgHomeUi 内部已做），
// 横幅相位用 TickToastForTest 显式推进，销毁一律 DestroyImmediate（同 CgGallerySmoke）。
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
        CgHomeUi home = null, home2 = null, homeHeadless = null;
        try
        {
            CgSettingsUi.ClearPrefs();   // 键集合与 CgHomeUi 写入的完全一致（tkfm.cg.settings.v1.*）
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

            // ---- 9-slice：首页面板乘数应按 1142×2060 设计尺寸等比换算（CgSettingsUi.SliceTo 口径）
            var mult = home.SliceMultipliers();
            Check("panel-slice-scaled", mult.ContainsKey("homePanel") && mult["homePanel"] > 1f
                  && mult["homePanel"] < 400f, mult.ContainsKey("homePanel") ? mult["homePanel"] : -1f);

            // ---- 6) 角色鉴赏点击 → PC 横幅显示且文案「功能暂时未实现」
            //     （编辑器平台 = RuntimePlatform.WindowsEditor，走画布横幅而非 Android Toast）
            home.PressHomeButton(2);
            Check("chara-toast-text", home.ToastShownText == "功能暂时未实现", home.ToastShownText);
            Check("chara-banner-visible", home.ToastActive
                  && Mathf.Abs(home.ToastAlpha - 1f) < 0.01f, home.ToastAlpha);

            // ---- 横幅淡出：1.6s 全亮 → 0.4s 线性淡出（CgHomeUi.BannerHoldSeconds/BannerFadeSeconds）
            //      两句之间允许编辑器真实时钟有少量抖动，透明度只断言"正在淡出"的区间
            home.TickToastForTest(Time.unscaledTime + 1.8f);   // 1.8s ∈ (1.6, 2.0) → 透明度应已低于 1
            Check("banner-fading", home.ToastActive && home.ToastAlpha > 0.05f && home.ToastAlpha < 0.95f,
                  home.ToastAlpha);
            home.TickToastForTest(Time.unscaledTime + 2.5f);   // ≥2.0s → 关闭
            Check("banner-fades-out", !home.ToastActive, home.ToastActive);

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
            if (homeHeadless != null) UnityEngine.Object.DestroyImmediate(homeHeadless.gameObject);
            if (gallery != null) UnityEngine.Object.DestroyImmediate(gallery.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
            if (boot2Go != null) UnityEngine.Object.DestroyImmediate(boot2Go);
            CgSettingsUi.ClearPrefs();
        }

        string outPath = "D:/Unity/exp/out/home_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[home-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        return fails.Count;
    }
}
