// 一次性探针：模拟 StageAvgdata 的收集→解析→写盘，数一数各环节条数。
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

public static class CgSavgProbe
{
    public static void Run()
    {
        string path = @"D:/Unity/exp/out/device_pipeline_smoke/dataRoot/bundles/avgdata_assets_all_dd5997f36abaec9846521c8dc064081c.bundle";
        var collected = new Dictionary<int, byte[]>();
        byte[] raw = File.ReadAllBytes(path);
        byte[] bytes = TkfmPlayer.CgUpdateUnpacker.Stripped(raw);
        var ab = AssetBundle.LoadFromMemory(bytes);
        Debug.Log($"[probe] ab={(ab == null ? "NULL" : "ok")}");
        int assets = 0;
        foreach (var name in ab.GetAllAssetNames())
        {
            var a = ab.LoadAsset<TextAsset>(name);
            if (a == null) { Debug.Log("[probe] load null: " + name); continue; }
            var m = Regex.Match(name, @"savg(\d+)");
            if (!m.Success) { Debug.Log("[probe] nomatch: " + name); continue; }
            collected[int.Parse(m.Groups[1].Value)] = a.bytes;
            assets++;
        }
        ab.Unload(true);
        Debug.Log($"[probe] assets={assets} collected={collected.Count}");

        var dir = @"D:/Unity/exp/out/device_pipeline_smoke/dataRoot/scripts_probe";
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        int written = 0;
        var parseFail = new List<string>();
        var seenNames = new Dictionary<string, string>();
        foreach (var kv in collected)
        {
            var s = TkfmPlayer.CgSavgParser.Parse(kv.Value, kv.Key, m => { });
            if (s == null) { parseFail.Add(kv.Key.ToString()); continue; }
            string fname = TkfmPlayer.SavgScript.FileNameOf(s.Sid);
            if (seenNames.TryGetValue(fname, out var prevSid))
                Debug.Log($"[probe] COLLISION {fname}: {prevSid} vs {kv.Key}");
            else seenNames[fname] = kv.Key.ToString();
            TkfmPlayer.CgSavgParser.WriteScriptJson(dir, s);
            written++;
        }
        var files = Directory.GetFiles(dir, "savg*.json");
        Debug.Log($"[probe] parsed={collected.Count - parseFail.Count} written={written} filesOnDisk={files.Length} parseFail=[{string.Join(",", parseFail)}]");
        EditorApplication.Exit(0);
    }
}
