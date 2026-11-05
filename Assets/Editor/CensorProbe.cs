// 只加载 CG prefab（不加载角色/粒子），验证 D24：censor/mosaic 槽位材质已回落到图集默认材质。
// Unity.exe -batchmode -projectPath ... -executeMethod CensorProbe.Run -logFile ...
using System.Linq;
using UnityEditor;
using UnityEngine;
using TkfmPlayer;

public static class CensorProbe
{
    public static void Run()
    {
        var data = new CgData();
        data.LoadManifest();
        var cam = new CgCameraFx();
        var stage = new CgStage(data, cam) { LogFn = s => Debug.Log("[CENSOR] " + s) };
        foreach (var key in new[] { "cg10062", "cg10061", "cg10192" })
        {
            var meta = data.GetPage(key);
            if (meta == null) { Debug.Log($"[CENSOR] {key} no meta"); continue; }
            CgPage page = null;
            try { page = CgPage.Create(stage, meta); }
            catch (System.Exception e) { Debug.Log($"[CENSOR] {key} create FAIL {e.GetType().Name}: {e.Message}"); continue; }
            var sr = page.SAnim;
            var mr = sr.GetComponent<MeshRenderer>() ?? sr.GetComponentInChildren<MeshRenderer>();
            var mats = mr != null ? mr.sharedMaterials.Select(m => m ? m.name : "NULL").ToArray() : new string[0];
            var mosaic = mr != null
                ? mr.sharedMaterials.Where(m => m && m.mainTexture && m.mainTexture.name == "Mosaic").Select(m => m.name).ToArray()
                : new string[0];
            Debug.Log($"[CENSOR] {key} customSlot={sr.CustomSlotMaterials.Count} atlasOverride={sr.CustomMaterialOverride.Count}");
            Debug.Log($"[CENSOR] {key} mats=[{string.Join(",", mats)}]");
            Debug.Log($"[CENSOR] {key} mosaicMats=[{string.Join(",", mosaic)}]");
            page.Destroy();
        }
        EditorApplication.Exit(0);
    }
}
