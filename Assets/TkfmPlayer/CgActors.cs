// op17 / op63 / op66 的 AVG 角色层：UI_Avg.mActorCharAy + GSpineCharObj 的一比一等价物。
// 真值出处（docs §5.8，全部 [实测]）：
//   装载链  <PlayAvg>d__321.MoveNext —— GetBigSpineChar(charID, cloth)（IsAssetExists 不过
//           → cb00000_0 兜底）→ GSpineMgr.CreateSpineChar(parent=mActorParentTrans)
//   op17    DoCharPosScaleSet @0x216a77c：idx-10 边界检查（不过=静默）→ LocalMove_3 位移 +
//           LocalSize2D 缩放并行 → nextCmdTime>0 时 GoNextWait(t,false)，<=0 时补间完回调推进
//           （<DoCharPosScaleSet>b__205_0 = ++ + DoAvgEvt）
//   op63    DoSetActorColor @0x2166eac：SetColor(GetColorFromBGR(clr))
//   op66    DoSetActorLerpColor @0x2166fac：SetColor(enable ? GColor 静态色 : GetColorFromBGRA)
//   GSpineCharObj.SetColor @0x28602ec：**非说话者 ×0.5**（isNowTalker 0xE4），写骨架色不动 alpha
//   GSpineCharObj.Show/Hide = SetGobjActive(true/false)；SetPosScale = localPosition + localScale
//
// 坐标系：角色层在游戏 NGUI UI 像素空间（UI_HEIGHT=2688，op17 语料 posX=±2000、posY=±400）。
// 播放器 UI 空间是 720×1600（web 对齐），actorRoot 用 localScale=1600/2688 一档桥接——
// op17/63/66 内部全部保持剧本原值（真值数字），不做逐 op 换算。
// showPos/showScale 的 GData 静态初值与 mActorPosAy 预设 [未取到]（prefab 序列化数据），
// actor 显示大小以骨架 setup AABB 校准到约 2400 游戏像素高（立绘常规占比，记校准）。
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Spine.Unity;

namespace TkfmPlayer
{
    // = UI_Avg.mActorCharAy[i] 的 GSpineCharObj（字段/方法名按 dump.cs TypeDef 对应）
    public class CgActor
    {
        public int charID, cloth;              // avgdata actors[i]（GetBigSpineChar 的两参）
        public string assetName;               // cb10009_0（装载名）
        public GameObject Root;                // gObj（+0x20，Show/Hide 的 SetActive 对象）
        public Transform transChar;            // +0x60（op17 的 LocalMove_3/LocalSize2D 目标）
        public SkeletonAnimation SAnim;        // charSkeletonAni（+0x28）
        public bool visible;                   // SetGobjActive 的当前值
        public bool isNowTalker;               // +0xE4（SetColor 的 ×0.5 因子；op1 链路未接入前恒 false）
        public Color setColor = Color.white;   // SetColor 的缓存（+0x84..0x94）

        public CgTween mover, scaler;          // op17 的位移/缩放（游戏不 Kill 旧的，播放器按
                                               // "新补间覆盖"单槽处理——视觉等价，语料无叠发场景）
        public Vec moverTo, scalerTo;
        public CgTween fader;                  // op2 的 FadeAlpha（skeleton.A from→to）
        public float fadeFrom, fadeTo;
        public bool pendingHide;               // 淡出/滑出补间完成后 SetActive(false)
        public float CalibK = 1f;              // 立绘显示高度校准系数（[未取到] showScale 的替代）
    }

    public class CgActors
    {
        public readonly List<CgActor> list = new List<CgActor>();   // mActorCharAy
        public Action<string> LogFn = s => { };
        public bool ManualSim;                 // 无头：spine Update 手动泵（同粒子坑）

        Transform actorParent;                 // mActorParentTrans（0x1C8）
        readonly List<AssetBundle> bundles = new List<AssetBundle>();
        // 角色 prefab 名 -> 资产路径 / 所在 bundle（小写；GetAllAssetNames 返回的就是小写路径）。
        // 2026-11-06：旧实现把 bundles/ 里**所有** cb* 都 LoadAllAssets<GameObject> 建索引，
        // 补齐抽检资源后 cb 从 27 个涨到 287 个，一次装出几千张 2048² 贴图 → D3D11 E_OUTOFMEMORY
        // 崩溃。改成只装载本剧本 actorAy 用到的 cb，并且只从 GetAllAssetNames 建名字索引、
        // LoadAsset 单取 prefab（不实例化整包资产，贴图按依赖惰性加载）。
        readonly Dictionary<string, string> assetPathByName = new Dictionary<string, string>();
        readonly Dictionary<string, AssetBundle> bundleOfAsset = new Dictionary<string, AssetBundle>();
        readonly HashSet<string> loadedCbFiles = new HashSet<string>();
        CgStage stage;

        // 游戏 UI 像素（UI_HEIGHT=2688）→ 播放器 UI 单位（1600）
        public const float UiK = 1600f / 2688f;
        // 立绘显示高度校准值（游戏像素）。真值 showScale 是 GData 静态 [未取到]，
        // 按骨架 setup AABB 高度折算，让立绘占屏 ~89%（与游戏 AVG 目测一致）。
        public const float ActorShowHeightGamePx = 2400f;

        public CgActors(CgStage stage, Transform uiRoot)
        {
            this.stage = stage;
            // mActorParentTrans：UI 空间、2688→1600 桥接缩放、压到对白之下
            var go = new GameObject("mActorParentTrans") { layer = CgStage.LayerUi };
            actorParent = go.transform;
            actorParent.SetParent(uiRoot, false);
            actorParent.localPosition = Vector3.zero;
            actorParent.localScale = new Vector3(UiK, UiK, 1f);
            actorParent.SetSiblingIndex(0);
        }

        // ---------------------------------------------------------------- 装载

        public void Load(int[][] actors)
        {
            ReleaseAll();
            list.Clear();
            if (actors == null) return;
            var cbs = new SortedSet<int>();
            foreach (var a in actors) cbs.Add(ResolveCb(a.Length > 0 ? a[0] : 0));
            cbs.Add(0);                        // cb00000_0 = 游戏自带的缺失角色兜底立绘
            EnsureBundles(cbs);
            foreach (var a in actors)
            {
                var actor = new CgActor { charID = a.Length > 0 ? a[0] : 0, cloth = a.Length > 1 ? a[1] : 0 };
                actor.assetName = ResolveAssetName(actor.charID, actor.cloth);
                list.Add(actor);               // 失败也占位（mActorCharAy 数组语义）
                var prefab = LoadPrefab(actor.assetName);
                if (prefab == null)
                {
                    LogFn($"[actor] 缺少 prefab {actor.assetName}（cb{ResolveCb(actor.charID):D5} 不在本地；真值此时走 RMS 装载失败）");
                    continue;
                }
                actor.Root = UnityEngine.Object.Instantiate(prefab);
                actor.Root.name = actor.assetName;
                SetLayer(actor.Root.transform, CgStage.LayerUi);
                actor.transChar = actor.Root.transform;
                actor.transChar.SetParent(actorParent, false);
                actor.transChar.localPosition = new Vector3(0, -ActorShowHeightGamePx / 2f, 0);
                actor.transChar.localScale = Vector3.one;
                actor.SAnim = actor.Root.GetComponentInChildren<SkeletonAnimation>(true);
                if (actor.SAnim != null)
                {
                    if (!actor.SAnim.valid) actor.SAnim.Initialize(true);
                    actor.SAnim.LateUpdate();
                    // 立绘校准：渲染器世界 AABB 高度 → ActorShowHeightGamePx×UiK（播放器单位）。
                    // SkeletonDataAsset 的 scale=1（spine px = 游戏像素），所以直接用渲染高度折算。
                    float h = RendererWorldHeight(actor.Root);
                    if (h > 1f)
                    {
                        float k = ActorShowHeightGamePx * UiK / h;
                        var s = actor.Root.transform.localScale;
                        actor.Root.transform.localScale = new Vector3(s.x * k, s.y * k, 1f);
                        actor.CalibK = k;
                    }
                }
                actor.Root.SetActive(false);   // CreateActor 只创建不 Show（显隐归 op2）
                actor.visible = false;
                LogFn($"[actor] 装载 {actor.assetName}（charID={actor.charID} cloth={actor.cloth}）sanim={actor.SAnim != null}");
            }
            CgPage.FixAllMaterialsInPlace(stage, LogFn);   // 全局就地修复（复用 CG 页管线）
            LogFn($"[actor] mActorCharAy={list.Count}");
        }

        public void ReleaseAll()
        {
            foreach (var a in list)
                if (a.Root != null) UnityEngine.Object.DestroyImmediate(a.Root);
            list.Clear();
        }

        // GetBigSpineChar 的名字解析：charID→cb 编号（角色表 [未取到] 的两层近似）+ 存在性回退
        static int ResolveCb(int charId) => charId >= 50000 ? charId - 40000 : charId;

        string ResolveAssetName(int charId, int cloth)
        {
            var n = TryResolve(ResolveCb(charId), cloth);
            if (n != null) return n;
            // 真值回退：Format(BIG_SPINE_CHAR_NAME, 0, 0) = cb00000_0（游戏自带的"缺失角色"
            // 占位立绘：黑恶魔 + 脸上 Lost Image 卡）。数据缺 cb 时不是渲染 bug，是没导出 ——
            // 明确提示补哪个（2026-11-04：用户把这张占位图当成"spine 图层缺失"来报）。
            LogFn($"[actor] cb{ResolveCb(charId):D5} 不在本地 → cb00000_0 兜底立绘"
                + $"（charID={charId} cloth={cloth}；补导：python work/tools/export_unity.py --cgs cg<该剧本的页面>）");
            return $"cb{0:D5}_{0}";
        }

        string TryResolve(int cbNum, int cloth)
        {
            // 本地 bundle 里有这个 cb 编号才用（IsAssetExists 的等价判断）
            if (!BundleHasPrefab($"cb{cbNum:D5}_{cloth}")) return null;
            return $"cb{cbNum:D5}_{cloth}";
        }

        bool BundleHasPrefab(string name)
        {
            return assetPathByName.ContainsKey(name.ToLowerInvariant());
        }

        public static int FindCbNumber(int charId) => ResolveCb(charId);

        // 只装载 cbNums 里列出的 cb bundle（本剧本 actorAy + 兜底 cb00000）
        void EnsureBundles(IEnumerable<int> cbNums)
        {
            foreach (var cb in cbNums)
            {
                var f = stage.Data.ActorBundleFileFor(cb);
                if (f == null)
                {
                    LogFn($"[actor] cb{cb:D5} 不在本地数据（回退 cb00000_0 兜底立绘）");
                    continue;
                }
                if (!loadedCbFiles.Add(f)) continue;
                try
                {
                    var path = stage.Data.BundlePath(f);
                    // 进程级缓存（CgStage.SharedBundles）：Unity 同进程内同一内容的 bundle
                    // 只能 LoadFromMemory 一次，多剧本批跑会话 2+ 不复用就全挂（2026-11-04）。
                    if (!CgStage.SharedBundles.TryGetValue(path, out var ab) || !ab)
                    {
                        var bytes = File.ReadAllBytes(path);
                        if (bytes.Length > 8 && bytes[1] == 'U' && System.Text.Encoding.ASCII.GetString(bytes, 1, 7) == "UnityFS")
                        {
                            var b2 = new byte[bytes.Length - 1];
                            Buffer.BlockCopy(bytes, 1, b2, 0, b2.Length);
                            bytes = b2;            // 资源解密：1 字节前缀
                        }
                        ab = CgStage.LoadBundleShared(path, bytes);
                        if (ab == null) { LogFn($"[actor] bundle 加载失败 {f}"); continue; }
                    }
                    bundles.Add(ab);
                    foreach (var an in ab.GetAllAssetNames())
                    {
                        var nm = Path.GetFileNameWithoutExtension(an).ToLowerInvariant();
                        if (!assetPathByName.ContainsKey(nm))
                        {
                            assetPathByName[nm] = an;
                            bundleOfAsset[nm] = ab;
                        }
                    }
                }
                catch (Exception ex) { LogFn($"[actor] bundle 异常 {f}: {ex.Message}"); }
            }
            LogFn($"[actor] 角色 bundle {bundles.Count} 个，prefab 名: {string.Join(",", SortedPrefabNames())}");
        }

        List<string> SortedPrefabNames()
        {
            var names = new List<string>(assetPathByName.Keys);
            names.Sort();
            return names;
        }

        GameObject LoadPrefab(string name)
        {
            var key = name.ToLowerInvariant();
            if (!assetPathByName.TryGetValue(key, out var path)) return null;
            return bundleOfAsset[key].LoadAsset<GameObject>(path);
        }

        static float RendererWorldHeight(GameObject root)
        {
            Bounds b = default;
            bool has = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                if (!has) { b = r.bounds; has = true; }
                else b.Encapsulate(r.bounds);
            }
            return has ? b.size.y : 0f;
        }

        static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        // CheckIdxInAyRange 等价：op 的 actorIdx 都要 -10（docs §5.8）
        CgActor InRange(int actorIdx)
        {
            int k = actorIdx - 10;
            if (k < 0 || k >= list.Count) return null;
            return list[k];
        }

        // ---------------------------------------------------------------- op17 / op63 / op66

        // DoCharPosScaleSet @0x216a77c。posX/posY 是游戏 UI 像素原值（不换算）。
        // 返回阻塞毫秒：nextSec>0 → max(nextSec,0.2)s；<=0 → 位移补间时长（补间完推进）。
        public double CharPosScale(int actorIdx, float posX, float posY, float charScale, float moveSec, int ease, float nextSec)
        {
            var a = InRange(actorIdx);
            if (a == null) return -1;                     // CheckIdxInAyRange 不过 = 静默 return
            if (a.transChar == null) { LogFn($"[op17] {a.assetName} 未装载，跳过"); return -1; }
            a.mover = null; a.scaler = null;              // 新补间覆盖（游戏不 Kill，见类注释）
            var from = a.transChar.localPosition;
            var toPos = Vec.Of(posX, posY, 0);
            if (moveSec > 0)
            {
                a.mover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = moveSec * 1000.0,
                    ease = ease, loop = CgLoop.None,
                    from = Vec.Of(from.x, from.y, from.z), to = toPos,
                };
                a.moverTo = toPos;
            }
            else
            {
                a.transChar.localPosition = new Vector3(posX, posY, 0);
            }
            var s0 = a.transChar.localScale;
            var toScale = Vec.Of(charScale, charScale, 1);           // LocalSize2D：等比、z=1
            if (moveSec > 0)
            {
                a.scaler = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = moveSec * 1000.0,
                    ease = ease, loop = CgLoop.None,
                    from = Vec.Of(s0.x, s0.y, s0.z), to = toScale,
                };
                a.scalerTo = toScale;
            }
            else
            {
                a.transChar.localScale = new Vector3(charScale, charScale, 1f);
            }
            LogFn($"[op17] {a.assetName} pos ({from.x:F0},{from.y:F0})->({posX:F0},{posY:F0}) scale→{charScale:F2} "
                  + $"ease={ease} move={moveSec:F3}s next={nextSec:F3}s");
            // GoNextWait(nextCmdTime, immediate:false)：t>0 → max(t,0.2)s；
            // t<=0 → 位移补间完回调推进（b__205_0）。缩放并行、不参与计时。
            return nextSec > 0 ? Math.Max(nextSec, 0.2f) * 1000.0 : Math.Max(0, moveSec) * 1000.0;
        }

        // GSpineCharObj.SetColor @0x28602ec：非说话者 ×0.5、只动 RGB 不动 alpha、写缓存
        void ApplyColor(CgActor a, Color c)
        {
            a.setColor = c;
            if (a.SAnim == null || a.SAnim.skeleton == null) return;
            float dim = a.isNowTalker ? 1f : 0.5f;
            var sk = a.SAnim.skeleton;
            sk.R = c.r * dim;
            sk.G = c.g * dim;
            sk.B = c.b * dim;
            // alpha 不动（FadeAlpha 的职责）
        }

        // GColor.GetColorFromBGR @0x2792678（真值）：r=v&0xff、g=(v>>8)&0xff、b=(v>>16)&0xff、a=1
        // —— 函数名叫 BGR，实际 **R 在低字节**（int = R | G<<8 | B<<16）。web 播放器旧实现
        //    按 r=高字节解析，灰色值碰巧无差、57/1882 个非回文颜色会 R/B 互换（docs D18）。
        public static Color ColorFromBGR(int v)
        {
            uint u = (uint)v & 0xffffff;
            return new Color((u & 0xff) / 255f, ((u >> 8) & 0xff) / 255f, ((u >> 16) & 0xff) / 255f, 1f);
        }

        // GColor.GetColorFromBGRA @0x2792768：同上 + a=(v>>24)&0xff
        public static Color ColorFromBGRA(int v)
        {
            uint u = (uint)v;
            return new Color((u & 0xff) / 255f, ((u >> 8) & 0xff) / 255f, ((u >> 16) & 0xff) / 255f, ((u >> 24) & 0xff) / 255f);
        }

        // DoSetActorColor @0x2166eac：GetColorFromBGR(args[1])
        public void SetColor(int actorIdx, int bgr)
        {
            var a = InRange(actorIdx);
            if (a == null) return;                        // 静默（真值 return，不推进）
            var c = ColorFromBGR(bgr);
            ApplyColor(a, c);
            LogFn($"[op63] {a.assetName} color #{(uint)bgr & 0xffffff:x6}（非说话者 ×0.5）");
        }

        // DoSetActorLerpColor @0x2166fac：BGRA 32bit；enable 走 GColor 静态色
        public void SetLerpColor(int actorIdx, int bgra, bool enable)
        {
            var a = InRange(actorIdx);
            if (a == null) return;
            Color c;
            if (enable)
            {
                // GColor 静态 lerp 色 [未取到]（statics+0x280..0x28c）；语料 op66 全量 0 条，
                // 占位中性灰并记日志，等有真值样本再校准。
                c = new Color(0.5f, 0.5f, 0.5f, 1f);
                LogFn($"[op66] {a.assetName} lerp 色 enable=true（GColor 静态值未取到，占位灰）");
            }
            else
            {
                c = ColorFromBGRA(bgra);
                LogFn($"[op66] {a.assetName} color BGRA #{(uint)bgra:x8}");
            }
            ApplyColor(a, c);
        }

        // ---------------------------------------------------------------- 显隐 / 每帧

        // ---------------------------------------------------------------- op2 DoShowActor

        // 位置预设（mActorPosAy [未取到] 的校准表）：语料 posIdx 只有 0/1/2。
        // 游戏 UI 像素系（2688 高），三机位 x=-400/0/+400、y=-500（立绘中腰偏下）。
        // 滑入/滑出的屏外起点也是 GData 静态 [未取到]，按屏外 ±1400 校准（半宽 605 的 2.3 倍）。
        public static readonly (float x, float y)[] PosPresets = { (-400f, -500f), (0f, -500f), (400f, -500f) };
        public const float OffscreenX = 1400f, OffscreenY = -2000f;

        // DoShowActor @0x2166214（docs §5.9）。actionSec/nextSec 单位秒（op 块已 /1000）。
        // 返回阻塞 ms：nextSec>0 且 !isGoNext → nextSec*1000（DelayedCall 推进）；否则 0（立即）。
        public double ShowActor(int actorIdx, int kind, int posIdx, float scaleX, float actionSec, float nextSec, bool isGoNext)
        {
            var a = InRange(actorIdx);
            if (a == null || a.transChar == null) return -1;   // CheckIdxInAyRange 静默
            if (posIdx < 0 || posIdx >= PosPresets.Length)
            {
                LogFn($"[op2] posIdx={posIdx} 超出预设表（语料只用 0..2），按 0 处理");
                posIdx = 0;
            }
            var (px, py) = PosPresets[posIdx];
            // actionSecond：kind1 强制 0.2（0x21663a4 块的 fcsel s8, 0.2, arg，常量 0xbe1a38）；
            // 其余 >0 取 arg，<=0 缺省：kind9 的合并点常量 [未取到] 按 0.3、其它 1.0（0x21649c4）
            float dur = kind == 1 ? 0.2f
                      : actionSec > 0 ? actionSec
                      : kind == 9 ? 0.3f : 1.0f;
            a.mover = null; a.scaler = null; a.fader = null; a.pendingHide = false;
            var cur = a.transChar.localPosition;
            Vec slideFrom = Vec.Of(cur.x, cur.y, 0), slideTo = Vec.Of(px, py, 0);

            switch (kind)
            {
                case 1: // Show：SetPosScale + Show + FadeAlpha(0→1, 0.2s 固定)
                case 7: // FadeIn：同块；fade 时长取 actionSec（缺省 1.0）
                    PlaceAndShow(a, px, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    break;
                case 2: // Hide：SetGobjActive(false)，无补间（0x21664f0 块）
                    a.Root.SetActive(false);
                    a.visible = false;
                    break;
                case 3: // RtoLShow：从屏右滑入（起点=GData 静态 Vector3 [未取到]→校准屏外）
                    PlaceAndShow(a, OffscreenX, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    slideFrom = Vec.Of(OffscreenX, py, 0);
                    break;
                case 4: // LtoRShow：从屏左滑入
                    PlaceAndShow(a, -OffscreenX, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    slideFrom = Vec.Of(-OffscreenX, py, 0);
                    break;
                case 5: // HideToR：滑向屏右 + 淡出 + 落幕 Hide
                case 6: // HideToL：滑向屏左
                {
                    float sx = kind == 5 ? OffscreenX : -OffscreenX;
                    slideFrom = Vec.Of(cur.x, cur.y, 0);
                    slideTo = Vec.Of(sx, cur.y, 0);
                    StartFade(a, 1f, 0f, dur);
                    a.pendingHide = true;
                    break;
                }
                case 8: // FadeOut：原地淡出 + 落幕 Hide
                    StartFade(a, 1f, 0f, dur);
                    a.pendingHide = true;
                    break;
                case 9: // HideToD：滑向屏下 + 淡出 + 落幕 Hide
                    slideFrom = Vec.Of(cur.x, cur.y, 0);
                    slideTo = Vec.Of(cur.x, OffscreenY, 0);
                    StartFade(a, 1f, 0f, dur);
                    a.pendingHide = true;
                    break;
                default:
                    LogFn($"[op2] kind={kind} 未定义，按 Show 处理");
                    PlaceAndShow(a, px, py, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    break;
            }
            if (kind is 3 or 4 or 5 or 6 or 9)
            {
                a.mover = new CgTween
                {
                    t0 = CgCameraFx.ClockMs, dur = Math.Max(1, dur * 1000.0),
                    ease = 1, loop = CgLoop.None, from = slideFrom, to = slideTo,
                };
                a.moverTo = slideTo;
            }
            LogFn($"[op2] {a.assetName} kind={kind} pos={posIdx}({px:F0},{py:F0}) scale={scaleX:F2} dur={dur:F2}s "
                  + $"next={nextSec:F3}s isGoNext={isGoNext}");
            return nextSec > 0 && !isGoNext ? nextSec * 1000.0 : 0;
        }

        void PlaceAndShow(CgActor a, float px, float py, float scaleX)
        {
            a.transChar.localPosition = new Vector3(px, py, 0);
            a.transChar.localScale = new Vector3(scaleX, scaleX, 1f);   // SetPosScale：localPosition+localScale
            a.Root.SetActive(true);
            a.visible = true;
        }

        // GSpineCharObj.FadeAlpha(from, to, spendSecs, cb)：skeleton.A 补间
        void StartFade(CgActor a, float from, float to, float dur)
        {
            if (a.SAnim != null && a.SAnim.skeleton != null) a.SAnim.skeleton.A = from;
            a.fader = new CgTween
            {
                t0 = CgCameraFx.ClockMs, dur = Math.Max(1, dur * 1000.0),
                ease = 1, loop = CgLoop.None, from = Vec.Of(from), to = Vec.Of(to),
            };
            a.fadeFrom = from; a.fadeTo = to;
        }

        // GSpineCharObj.Show/Hide = SetGobjActive（探针/内部原语）
        public void SetVisible(int actorIdx, bool v)
        {
            var a = InRange(actorIdx);
            if (a == null || a.Root == null) return;
            a.Root.SetActive(v);
            a.visible = v;
        }

        public void HideAll()
        {
            int n = 0;
            foreach (var a in list)
            {
                if (a.Root != null && a.visible) { a.Root.SetActive(false); n++; }
                a.visible = false;
            }
            if (n > 0) LogFn($"[actor] HideAllActor x{n}（ShowCGPic 固定动作）");
        }

        // 探针钩子：绕过 op2 直接点亮某个 actor（等价 Show()），只用于单 op 验证
        public void ProbeShow(int k)
        {
            if (k >= 0 && k < list.Count && list[k].Root != null)
            {
                list[k].Root.SetActive(true);
                list[k].visible = true;
            }
        }

        // 每帧：op17 补间 + spine 动画推进（ManualSim）。返回是否需要渲染。
        public bool Update(double now, float animDt)
        {
            bool dirty = false;
            foreach (var a in list)
            {
                if (a.Root == null) continue;
                bool touched = false;
                if (a.mover != null && a.transChar != null)
                {
                    var s = a.mover.At(now);
                    var f = a.mover.from;
                    a.transChar.localPosition = new Vector3(
                        f.x + (a.moverTo.x - f.x) * s.k,
                        f.y + (a.moverTo.y - f.y) * s.k,
                        f.z + (a.moverTo.z - f.z) * s.k);
                    if (s.done) a.mover = null;
                    touched = true;
                }
                if (a.scaler != null && a.transChar != null)
                {
                    var s = a.scaler.At(now);
                    var f = a.scaler.from;
                    a.transChar.localScale = new Vector3(
                        f.x + (a.scalerTo.x - f.x) * s.k,
                        f.y + (a.scalerTo.y - f.y) * s.k,
                        f.z + (a.scalerTo.z - f.z) * s.k);
                    if (s.done) a.scaler = null;
                    touched = true;
                }
                if (a.fader != null && a.SAnim != null && a.SAnim.skeleton != null)
                {
                    var fs = a.fader.At(now);
                    a.SAnim.skeleton.A = a.fadeFrom + (a.fadeTo - a.fadeFrom) * fs.k;
                    if (fs.done)
                    {
                        a.fader = null;
                        if (a.pendingHide) { a.Root.SetActive(false); a.visible = false; a.pendingHide = false; }
                    }
                    touched = true;
                }
                if (a.SAnim != null && a.visible)
                {
                    if (ManualSim)
                    {
                        a.SAnim.Update(animDt);
                        a.SAnim.LateUpdate();
                    }
                    touched |= a.mover != null || a.scaler != null || a.fader != null;
                }
                dirty |= touched;
            }
            return dirty;
        }
    }
}
