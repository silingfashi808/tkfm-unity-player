// 设置弹窗（Unity 侧）edit-mode 冒烟：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgSettingsSmoke.Run -logFile out/settings_smoke.log
// 不依赖 Play Mode：CgSettingsUi 的构建/开关/音量同步都是同步的，
// 这里直接驱动 UI 并断言皮肤、布局、5 轨 Slider、静音、取消/确定；F2 后不再有「回到图鉴」。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgSettingsSmoke
{
    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[settings-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgSettingsUi ui = null;
        GameObject host = null;
        AudioSource fake = null;
        try
        {
            CgSettingsUi.ClearPrefs();
            var data = new CgData();
            data.LoadManifest();
            var audio = new CgAudioSys(data, null) { Enabled = false };

            host = new GameObject("CgSettingsSmoke");
            ui = host.AddComponent<CgSettingsUi>();
            ui.Initialize(null, data, audio, null, CgPlayerBootstrap.LoadUiFont());

            Check("skin-loaded", ui.SkinLoaded, ui.SkinLoaded);
            // 8 张原版皮肤里 7 张仍在用（白块已换成程序化圆角图做轨道/填充）
            Check("sprites-from-game", ui.SpriteCount >= 7, ui.SpriteCount);
            Check("menu-anchor-top-right",
                  Mathf.Approximately(ui.MenuAnchorMax.x, 1f) && Mathf.Approximately(ui.MenuAnchorMax.y, 1f),
                  ui.MenuAnchorMax.ToString());
            Check("panel-width-screen", Mathf.Abs(ui.PanelAnchorMin.x) < 1e-4f
                  && Mathf.Abs(ui.PanelAnchorMax.x - 1f) < 1e-4f,
                  ui.PanelAnchorMin.x + ".." + ui.PanelAnchorMax.x);
            Check("panel-height-80pct",
                  Mathf.Abs(ui.PanelAnchorMin.y - 0.1f) < 1e-4f
                  && Mathf.Abs(ui.PanelAnchorMax.y - 0.9f) < 1e-4f,
                  ui.PanelAnchorMin.y + ".." + ui.PanelAnchorMax.y);
            Check("hidden-by-default", !ui.Visible, ui.Visible);
            Check("five-sliders", ui.SliderCount == 5, ui.SliderCount);

            ui.Open();
            Check("open", ui.Visible, ui.Visible);
            var rects = ui.LayoutRects();
            foreach (var kv in rects)
                Debug.Log($"[settings-smoke] rect {kv.Key} {kv.Value.xMin:F0},{kv.Value.yMin:F0} {kv.Value.width:F0}x{kv.Value.height:F0}");
            foreach (var kv in ui.LocalRects())
                Debug.Log($"[settings-smoke] local {kv.Key} {kv.Value.x:F0}x{kv.Value.y:F0}");
            var pr = rects["panel"];
            Check("panel-rect-nonzero", pr.width > 100 && pr.height > 100, pr.ToString());
            if (Screen.height > 0)
                Check("panel-rect-80pct-screen", Mathf.Abs(pr.height - Screen.height * 0.8f) < 2f,
                      pr.height + " vs " + Screen.height * 0.8f);
            var mr = rects["menu"];
            Check("menu-rect-upper-right", mr.xMin > pr.width * 0.5f, mr.ToString());

            // ---- 皮肤切片：面板/开关按控件尺寸等比切 9-slice，按钮文字必须单行
            var mult = ui.SliceMultipliers();
            Check("panel-slice-scaled", mult.ContainsKey("panel") && mult["panel"] > 1f
                  && mult["panel"] < 400f, mult.ContainsKey("panel") ? mult["panel"] : -1f);
            var lines = ui.ButtonTextLines();
            bool allSingle = lines.Count >= 3;
            foreach (var kv in lines) if (kv.Value != 1) allSingle = false;
            Check("button-text-single-line", allSingle, string.Join(",", lines.Keys) + "=" +
                  string.Join(",", lines.Values));

            // 渲染一张 PNG，供人眼比对游戏内原版排版（数量级/裁切问题肉眼一看即知）
            var shot = "D:/Unity/exp/out/settings_unity.png";
            ui.CapturePng(shot);     // 第一次让画布在目标尺寸上重建一遍网格
            Check("capture-png", ui.CapturePng(shot) && File.Exists(shot), shot);

            // ---- 分轨音量：UI -> CgAudioSys -> 已登记的 AudioSource
            var newSource = typeof(CgAudioSys).GetMethod("NewSource",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Check("newsource-found", newSource != null, newSource != null);
            if (newSource != null)
            {
                fake = (AudioSource)newSource.Invoke(audio,
                    // F5b 起签名 6 参（is3D/parent/rollOff），反射不吃默认参数必须给全
                    new object[] { 0.8f, false, CgAudioSys.Track.Se, false, null, false });
                Check("live-source-initial", fake != null && Mathf.Abs(fake.volume - 0.8f) < 1e-4f,
                      fake != null ? fake.volume : -1f);
            }
            ui.SetVolume((int)CgAudioSys.Track.Bgm, 0.23f);
            Check("bgm-volume", Mathf.Abs(audio.VolumeOf(1) - 0.23f) < 1e-4f
                  && Mathf.Abs(ui.SliderValue(1) - 0.23f) < 1e-4f, audio.VolumeOf(1));
            Check("master-independent", Mathf.Abs(audio.VolumeOf(0) - 1f) < 1e-4f
                  && Mathf.Abs(audio.Gain(1) - 0.23f) < 1e-4f, audio.Gain(1));
            ui.SetVolume((int)CgAudioSys.Track.Se, 0.5f);
            if (fake != null)
                Check("live-source-follows-track", Mathf.Abs(fake.volume - 0.4f) < 1e-4f, fake.volume);

            ui.SetMuted(true);
            Check("mute-on", audio.IsMuted && ui.MuteLabel == "ON" && audio.Gain(0) == 0f,
                  ui.MuteLabel);
            if (fake != null) Check("mute-zeroes-live-source", fake.volume == 0f, fake.volume);
            ui.SetMuted(false);
            Check("mute-off", !audio.IsMuted && ui.MuteLabel == "OFF"
                  && Mathf.Abs(audio.Gain(1) - 0.23f) < 1e-4f, ui.MuteLabel);

            // ---- 取消回滚 / 确定持久化
            ui.Close(true);
            Check("cancel-restores-snapshot", !ui.Visible && Mathf.Abs(audio.VolumeOf(1) - 1f) < 1e-4f
                  && Mathf.Abs(audio.VolumeOf(2) - 1f) < 1e-4f, audio.VolumesCopy());
            ui.Open();
            ui.SetVolume((int)CgAudioSys.Track.Voice, 0.42f);
            ui.Close(false);
            Check("apply-persists", Mathf.Abs(audio.VolumeOf(3) - 0.42f) < 1e-4f
                  && PlayerPrefs.HasKey("tkfm.cg.settings.v1.muted"), audio.VolumeOf(3));
            // 新实例应读回持久化的值
            var ui2Go = new GameObject("CgSettingsSmoke2");
            var ui2 = ui2Go.AddComponent<CgSettingsUi>();
            ui2.Initialize(null, data, new CgAudioSys(data, null) { Enabled = false },
                           null, CgPlayerBootstrap.LoadUiFont());
            Check("prefs-restored", Mathf.Abs(ui2.SliderValue(3) - 0.42f) < 1e-4f, ui2.SliderValue(3));
            UnityEngine.Object.DestroyImmediate(ui2Go);

            // ---- F2：删除「回到图鉴」按钮与 API（保存的音量/静音语义保持不变）
            bool hasBackButton = false;
            foreach (var t in ui.GetComponentsInChildren<Transform>(true))
                if (t.name == "BtnBack") { hasBackButton = true; break; }
            Check("no-back-to-gallery-button", !hasBackButton, hasBackButton);
            Check("no-back-to-gallery-api",
                  typeof(CgSettingsUi).GetMethod("BackToGallery") == null,
                  typeof(CgSettingsUi).GetMethod("BackToGallery") != null);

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
            if (fake != null) UnityEngine.Object.DestroyImmediate(fake.gameObject);
            if (host != null) UnityEngine.Object.DestroyImmediate(host);
            CgSettingsUi.ClearPrefs();
        }

        string outPath = "D:/Unity/exp/out/settings_smoke.json";
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        File.WriteAllText(outPath, JsonConvert.SerializeObject(result, Formatting.Indented));
        Debug.Log($"[settings-smoke] {(fails.Count == 0 ? "ALL PASS" : "FAILED " + fails.Count)} -> {outPath}");
        EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
    }
}
