// 一次性探针：avgbg/charpics bundle 的 Texture2D 资产路径与加载方式。
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class CgTexProbe
{
    public static void Run()
    {
        string bd = @"D:/Unity/exp/out/device_pipeline_smoke/dataRoot/bundles";
        foreach (var f in new[] { "avgbg1_assets_all_a6bf9247a087fddb1282988f2740da08.bundle",
                                  "charpics1_assets_all_ba8848c06845a52317fe5ca06ad7e1f1.bundle" })
        {
            byte[] bytes = TkfmPlayer.CgUpdateUnpacker.Stripped(File.ReadAllBytes(Path.Combine(bd, f)));
            var ab = AssetBundle.LoadFromMemory(bytes);
            Debug.Log($"[texprobe] {f} ab={(ab == null ? "NULL" : "ok")}");
            if (ab == null) continue;
            var names = ab.GetAllAssetNames().Take(6).ToArray();
            foreach (var n in names) Debug.Log("[texprobe]   asset: " + n);
            // 全路径 / 裸名 / 带扩展名各试一次
            string first = names.FirstOrDefault(x => x.EndsWith(".png") || x.EndsWith(".tga") || x.EndsWith(".psd"));
            if (first != null)
            {
                var t1 = ab.LoadAsset<Texture2D>(first);
                var t2 = ab.LoadAsset<Texture2D>(Path.GetFileNameWithoutExtension(first));
                var t3 = ab.LoadAllAssets<Texture2D>();
                Debug.Log($"[texprobe] fullpath={t1 != null} shortname={t2 != null} loadall={t3.Length}");
            }
            ab.Unload(true);
        }
        EditorApplication.Exit(0);
    }
}
