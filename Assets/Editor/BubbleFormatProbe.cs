// 气泡版式取证探针（2026-12-04）
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod BubbleFormatProbe.Run -logFile out/bubble_probe3.log -quit
//
// 目的：用截图里那句 4 行台词，量出**当前代码**真实产出的气泡几何，
// 与游戏截图（气泡 768×313 屏幕px、满宽带 186px）逐项对账。
// 不改生产代码：全部走反射读私有字段 / 调私有方法。
using System;
using System.Reflection;
using TkfmPlayer;
using UnityEngine;
using UnityEngine.UI;

public static class BubbleFormatProbe
{
    const string TAG = "[bubble-probe]";
    // 用户截图里那句（touch.json 命中，4 行）
    const string TEXT = "有嘴巴能吃东西好开心啊！怪不得主人每天都会吃那么多餐～不过，她是怎么把足足有四个我大小的食物塞进肚子里的？";

    static object F(object o, string name)
    {
        var t = o.GetType();
        while (t != null)
        {
            var f = t.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (f != null) return f.GetValue(o);
            t = t.BaseType;
        }
        return null;
    }

    static object Call(object o, string name, params object[] args)
    {
        var t = o.GetType();
        while (t != null)
        {
            var m = t.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (m != null) return m.Invoke(o, args);
            t = t.BaseType;
        }
        return null;
    }

    public static int Run()
    {
        GameObject bootGo = null;
        try
        {
            var session = new CgHeadlessSession
            {
                ScriptId = "10091",
                Lang = "sc",
                PausedStart = true,
                Speed = 8f,
            };
            try { session.Run(); } catch (Exception e) { Debug.LogException(e); }

            bootGo = new GameObject("BubbleProbeBoot");
            var boot = bootGo.AddComponent<CgPlayerBootstrap>();
            var viewer = CgCharaViewerUi.Create(boot, session.Data, session.Stage,
                                                CgPlayerBootstrap.LoadUiFont());
            viewer.Open();
            viewer.SelectChar(10001);
            viewer.SetIdleEnabledForTest(false);

            // 用截图那句台词直接起气泡（走生产路径 ShowTouchBubble）
            Call(viewer, "ShowTouchBubble", TEXT, 0);

            var bubble = F(viewer, "touchBubble") as GameObject;
            var img = F(viewer, "touchBubbleImage") as Image;
            var txt = F(viewer, "touchBubbleText") as Text;
            if (bubble == null || img == null || txt == null)
            {
                Debug.LogError(TAG + " 气泡未构建");
                return 1;
            }

            var brt = (RectTransform)bubble.transform;
            var trt = (RectTransform)txt.transform;

            Debug.Log($"{TAG} ---- 当前代码实测 ----");
            Debug.Log($"{TAG} text len={TEXT.Length} font='{txt.font?.name}' size={txt.fontSize} " +
                      $"lineSpacing={txt.lineSpacing} align={txt.alignment} " +
                      $"hOverflow={txt.horizontalOverflow} vOverflow={txt.verticalOverflow}");
            Debug.Log($"{TAG} bubble rect={brt.rect.width:F1}x{brt.rect.height:F1} " +
                      $"anchoredPos={brt.anchoredPosition} sizeDelta={brt.sizeDelta}");
            Debug.Log($"{TAG} text rect={trt.rect.width:F1}x{trt.rect.height:F1} " +
                      $"offsetMin={trt.offsetMin} offsetMax={trt.offsetMax}");
            Debug.Log($"{TAG} sprite='{img.sprite?.name}' border={img.sprite?.border} " +
                      $"type={img.type} ppuMul={img.pixelsPerUnitMultiplier:F4} " +
                      $"spritePPU={img.sprite?.pixelsPerUnit} texSize={img.sprite?.texture?.width}x{img.sprite?.texture?.height}");
            Debug.Log($"{TAG} text.preferredHeight={txt.preferredHeight:F1} " +
                      $"preferredWidth={txt.preferredWidth:F1} " +
                      $"cachedLineCount={txt.cachedTextGenerator.lineCount} " +
                      $"layoutLineCount={txt.cachedTextGeneratorForLayout.lineCount}");

            // 复算 PreferredTextHeight（生产用的口径），看它给多少
            var pth = viewer.GetType().GetMethod("PreferredTextHeight",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            float innerW = brt.rect.width - trt.offsetMin.x + trt.offsetMax.x;
            if (pth != null)
            {
                float prefH = (float)pth.Invoke(null, new object[] { txt, TEXT, innerW });
                Debug.Log($"{TAG} PreferredTextHeight(innerW={innerW:F1}) = {prefH:F1}");
            }
            else Debug.Log($"{TAG} PreferredTextHeight 未找到（可能在基类）");

            // 九宫格实际上屏边框 = sprite.border / ppuMul
            var b = img.sprite.border;
            float mul = img.pixelsPerUnitMultiplier;
            Debug.Log($"{TAG} 上屏边框 L={b.x / mul:F1} B={b.y / mul:F1} R={b.z / mul:F1} T={b.w / mul:F1} " +
                      $"→ 中段可拉伸 w={brt.rect.width - (b.x + b.z) / mul:F1} " +
                      $"h={brt.rect.height - (b.y + b.w) / mul:F1}");

            // 画布信息
            var canvas = bubble.GetComponentInParent<Canvas>();
            var scaler = canvas != null ? canvas.GetComponent<CanvasScaler>() : null;
            Debug.Log($"{TAG} canvas scaleFactor={canvas?.scaleFactor:F4} " +
                      $"refPPU={canvas?.referencePixelsPerUnit} " +
                      $"scaler ref={scaler?.referenceResolution} match={scaler?.matchWidthOrHeight} " +
                      $"mode={scaler?.uiScaleMode}");

            var png = "D:/Unity/exp/out/chara_smoke/bubble_format_now.png";
            // 隐藏 spine 立绘，只留 UI —— 否则白色立绘会污染气泡轮廓的像素测量
            // SpineRoot 是属性（public GameObject SpineRoot => actor.Root），直接用
            var spineRoot = viewer.SpineRoot;
            bool prevSpine = spineRoot != null && spineRoot.activeSelf;
            if (spineRoot != null) spineRoot.SetActive(false);
            bool ok = viewer.CapturePng(png);
            if (spineRoot != null) spineRoot.SetActive(prevSpine);
            Debug.Log($"{TAG} png {png} ok={ok} spineHidden={spineRoot != null}");
            return 0;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return 2;
        }
        finally
        {
            if (bootGo != null) UnityEngine.Object.DestroyImmediate(bootGo);
        }
    }
}
