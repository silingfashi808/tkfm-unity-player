// 复现图鉴“选中任意角色后角色条跳到最右”：反射 dump strip ScrollRect 状态。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class GalleryScrollProbe
{
    public static void Run()
    {
        CgHeadlessSession session = null;
        CgGallery gallery = null;
        try
        {
            session = new CgHeadlessSession { ScriptId = "10091", Lang = "sc", PausedStart = true, Speed = 8f };
            try { session.Run(); } catch (Exception e) { Debug.LogException(e); }
            var go = new GameObject("GalleryScrollProbe");
            gallery = go.AddComponent<CgGallery>();
            gallery.Initialize(null, session.Data, session.Runner, CgPlayerBootstrap.LoadUiFont());
            gallery.Open();
            Canvas.ForceUpdateCanvases();

            var t = typeof(CgGallery);
            var fScroll = t.GetField("stripScroll", BindingFlags.NonPublic | BindingFlags.Instance);
            var fContent = t.GetField("stripContent", BindingFlags.NonPublic | BindingFlags.Instance);
            var fSel = t.GetField("selectedId", BindingFlags.NonPublic | BindingFlags.Instance);
            var fChars = t.GetField("chars", BindingFlags.NonPublic | BindingFlags.Instance);
            var scroll = (ScrollRect)fScroll.GetValue(gallery);
            var content = (RectTransform)fContent.GetValue(gallery);
            var ids = new List<int>();
            foreach (var c in (IEnumerable)fChars.GetValue(gallery))
            {
                var idf = c.GetType().GetField("id", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                ids.Add((int)idf.GetValue(c));
            }
            Debug.Log($"[GSP] chars={ids.Count} first={ids[0]} last={ids[ids.Count - 1]} " +
                $"vp={scroll.viewport.rect.width:F1} content={content.rect.width:F1} " +
                $"nvp={scroll.horizontalNormalizedPosition:F4} anchoredX={content.anchoredPosition.x:F1}");

            foreach (var id in new[] { ids[0], ids[ids.Count / 2], ids[ids.Count - 1] })
            {
                gallery.SelectCharacter(id);
                Canvas.ForceUpdateCanvases();
                LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                int sel = (int)fSel.GetValue(gallery);
                int idx = ids.IndexOf(sel);
                var card = content.Find("C_" + sel) as RectTransform;
                Debug.Log($"[GSP] after id={id} sel={sel} idx={idx}/{ids.Count - 1} " +
                    $"nvp={scroll.horizontalNormalizedPosition:F4} contentW={content.rect.width:F1} " +
                    $"vpW={scroll.viewport.rect.width:F1} anchoredX={content.anchoredPosition.x:F1} " +
                    $"cardX={(card ? card.anchoredPosition.x : -999):F1} cardW={(card ? card.rect.width : 0):F1}");
            }
        }
        catch (Exception e) { Debug.LogException(e); }
        EditorApplication.Exit(0);
    }
}
