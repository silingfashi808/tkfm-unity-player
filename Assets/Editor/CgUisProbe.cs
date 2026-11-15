// 一次性探针：uis bundle 的资产清单与 LoadAllAssets 行为。
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class CgUisProbe
{
    public static void Run()
    {
        string bd = @"D:/Unity/exp/out/device_pipeline_smoke/dataRoot/bundles";
        var f = Directory.GetFiles(bd, "uis*.bundle").First();
        byte[] bytes = TkfmPlayer.CgUpdateUnpacker.Stripped(File.ReadAllBytes(f));
        var ab = AssetBundle.LoadFromMemory(bytes);
        Debug.Log($"[uisprobe] {f} ab={(ab == null ? "NULL" : "ok")}");
        var names = ab.GetAllAssetNames().ToArray();
        Debug.Log($"[uisprobe] assetNames={names.Length}: {string.Join(" | ", names.Take(12))}");
        var all = ab.LoadAllAssets();
        Debug.Log($"[uisprobe] LoadAllAssets={all.Length}, types={string.Join(",", all.GroupBy(x => x.GetType().Name).Select(g => g.Key + ":" + g.Count()))}");
        var sprites = ab.LoadAllAssets<Sprite>();
        var textures = ab.LoadAllAssets<Texture2D>();
        Debug.Log($"[uisprobe] sprites={sprites.Length} textures={textures.Length}");
        // LoadAsset 按名能不能解析到非容器内嵌对象
        var byNameTex = ab.LoadAsset<Texture2D>("UI_Btn_O_rgb");
        var byNameTex2 = ab.LoadAsset<Texture2D>("UI_Bak_O_rgb");
        var byNameSprite = ab.LoadAsset<Sprite>("UIbtn_001");
        Debug.Log($"[uisprobe] loadByName tex UI_Btn_O_rgb={byNameTex != null} UI_Bak_O_rgb={byNameTex2 != null} sprite UIbtn_001={byNameSprite != null}");
        if (byNameSprite != null)
            Debug.Log($"[uisprobe] sprite rect={byNameSprite.rect} atlas={byNameSprite.texture.name} border={byNameSprite.border}");
        ab.Unload(true);
        EditorApplication.Exit(0);
    }
}
