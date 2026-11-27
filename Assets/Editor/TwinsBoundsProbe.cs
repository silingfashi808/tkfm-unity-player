using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class TwinsBoundsProbe
{
    public static int Run()
    {
        var res = new Dictionary<string, object>();
        CgHeadlessSession session = null;
        GameObject bootGo = null;
        CgCharaViewerUi viewer = null;
        try
        {
            session = new CgHeadlessSession { ScriptId = "10091", Lang = "sc", PausedStart = true, Speed = 8f };
            try { session.Run(); } catch (Exception e) { Debug.LogException(e); }
            bootGo = new GameObject("probeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage, CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectTwins(12001);

            var root = viewer.SpineRoot;
            // 打印整棵树（名字 + active），标出 SkeletonAnimation 所在节点
            var sb = new StringBuilder();
            var anims = root.GetComponentsInChildren<Spine.Unity.SkeletonAnimation>(true);
            var animSet = new HashSet<Transform>(anims.Select(a => a.transform));
            void Walk(Transform t, int d)
            {
                sb.AppendLine(new string(' ', d * 2) + t.name + (t.gameObject.activeSelf ? "" : " [off]")
                              + (animSet.Contains(t) ? "  <SkeletonAnimation>" : ""));
                foreach (Transform c in t) Walk(c, d + 1);
            }
            Walk(root.transform, 0);
            res["tree"] = sb.ToString();
            res["animCount"] = anims.Length;
            res["animPaths"] = anims.Select(a => PathOf(a.transform, root.transform)).ToArray();
            Debug.Log("[probe] tree\n" + sb);
            Debug.Log("[probe] " + JsonConvert.SerializeObject(res["animPaths"], Formatting.Indented));
        }
        catch (Exception e) { Debug.LogException(e); res["exception"] = e.ToString(); }
        finally
        {
            if (viewer != null) UnityEngine.Object.DestroyImmediate(viewer.gameObject);
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }
        File.WriteAllText("D:/Unity/exp/out/twins_bounds_probe.json", JsonConvert.SerializeObject(res, Formatting.Indented));
        EditorApplication.Exit(0);
        return 0;
    }

    static string PathOf(Transform t, Transform root)
    {
        var parts = new List<string>();
        while (t != null && t != root) { parts.Add(t.name); t = t.parent; }
        parts.Reverse();
        return string.Join("/", parts);
    }
}
