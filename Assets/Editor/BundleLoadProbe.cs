// 临时探针：用与打包一致的 Unity 2022.3.62f2 直接 AssetBundle.LoadFromFile
// 验证「设备端 22 个 cb 包 LoadFromFile/LoadFromMemory 双失败」是文件问题还是设备运行时问题。
// 用法：Unity.exe -batchmode -projectPath <p> -executeMethod BundleLoadProbe.Run -logFile out/bundle_probe.log -quit
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class BundleLoadProbe
{
    const string Dir = "D:/Unity/exp/tmp_bundletest";

    public static void Run()
    {
        var files = Directory.GetFiles(Dir, "*.bundle");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        int okF = 0, okM = 0, bad = 0;
        foreach (var f in files)
        {
            string name = Path.GetFileName(f);
            AssetBundle ab = null;
            string err1 = null;
            try { ab = AssetBundle.LoadFromFile(f, 0, 1); }
            catch (Exception e) { err1 = e.GetType().Name + ": " + e.Message; }
            bool fOk = ab != null;
            if (ab != null) okF++;
            else
            {
                // 回退：整文件读入 + 剥 1 字节
                try
                {
                    byte[] raw = File.ReadAllBytes(f);
                    byte[] body = (raw.Length > 8 && raw[1] == 'U') ? Slice(raw) : raw;
                    ab = AssetBundle.LoadFromMemory(body);
                }
                catch (Exception e2) { err1 = (err1 ?? "") + " | mem " + e2.GetType().Name + ": " + e2.Message; }
            }
            bool mOk = ab != null;
            if (ab != null)
            {
                okM++;
                int n = 0;
                try { n = ab.GetAllAssetNames().Length; } catch (Exception e3) { err1 = (err1 ?? "") + " | names " + e3.Message; }
                Debug.Log(string.Format("[probe] OK  {0} file={1} assets={2} path={3}", name, fOk, n, err1 ?? ""));
                ab.Unload(true);
            }
            else
            {
                bad++;
                Debug.LogError(string.Format("[probe] FAIL {0} {1}", name, err1 ?? "(null, no exception)"));
            }
        }
        Debug.Log(string.Format("[probe] 汇总: 共 {0} · 成功 {1} · 失败 {2}", files.Length, okM, bad));
        EditorApplication.Exit(bad > 0 ? 1 : 0);
    }

    static byte[] Slice(byte[] b)
    {
        var o = new byte[b.Length - 1];
        Buffer.BlockCopy(b, 1, o, 0, o.Length);
        return o;
    }
}
