// 设备端音频包「前缀偏移 + GetAllAssetNames + LoadAsset」静态验证（2026-12-03，#2）。
// 用真实 sound1 bundle（1 字节前缀）验证 CgAudioSys 新路径的前提：
//   · AssetBundle.LoadFromFile(path, crc=0, offset=1) 能挂载；
//   · GetAllAssetNames 返回的路径能直接给 LoadAsset<AudioClip> 命中（大小写/容器名）。
// 不进入 Play Mode，不依赖音频设备。
using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class VoiceBundleLoadProbe
{
    const string BUNDLE = @"D:/手游文件夹/tkfm/work/tmp/audio_probe_root/bundles/sound1_assets_all_33a81daf1e4843325e4f3a9404ab1753.bundle";

    public static void Run()
    {
        bool ok = false;
        try
        {
            byte[] head = new byte[64];
            using (var fs = File.OpenRead(BUNDLE)) fs.Read(head, 0, head.Length);
            int offset = -1;
            for (int i = 0; i + 7 <= head.Length; i++)
                if (Encoding.ASCII.GetString(head, i, 7) == "UnityFS") { offset = i; break; }
            Debug.Log($"[voice-bundle-probe] offset={offset} head={BitConverter.ToString(head, 0, 12)}");

            var ab = offset >= 0
                ? AssetBundle.LoadFromFile(BUNDLE, 0u, (ulong)offset)
                : AssetBundle.LoadFromFile(BUNDLE);
            Debug.Log($"[voice-bundle-probe] LoadFromFile ab={(ab != null)}");
            if (ab == null) { EditorApplication.Exit(2); return; }

            var names = ab.GetAllAssetNames();
            Debug.Log($"[voice-bundle-probe] assets={names.Length} sample={string.Join(" | ", names.Take(3))}");
            string se133 = names.FirstOrDefault(n => n.EndsWith("/se133", StringComparison.OrdinalIgnoreCase)
                                                      || n.EndsWith("se133", StringComparison.OrdinalIgnoreCase)
                                                      || n.EndsWith("/se133.mp3", StringComparison.OrdinalIgnoreCase));
            Debug.Log($"[voice-bundle-probe] se133 path={se133 ?? "(null)"}");
            if (se133 != null)
            {
                var clip = ab.LoadAsset<AudioClip>(se133);
                Debug.Log($"[voice-bundle-probe] LoadAsset exact={(clip != null)} name={(clip != null ? clip.name : "")} len={(clip != null ? clip.length : 0)}");
                ok = clip != null;
            }
            ab.Unload(false);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
        Debug.Log($"[voice-bundle-probe] {(ok ? "PASS" : "FAIL")}");
        EditorApplication.Exit(ok ? 0 : 1);
    }
}
