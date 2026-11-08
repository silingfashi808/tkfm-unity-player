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
// 坐标系：角色层在游戏 UI 像素空间（GConst.UI_HEIGHT=2688、GrpCharacter=1242×2688，
// op17 语料 posX=±2000、posY=±400）。播放器 UI 空间是 720×1600（web 对齐），actorRoot 用
// localScale=1600/2688 一档桥接——op17/63/66 内部全部保持剧本原值（真值数字），不做逐 op 换算。
// 2026-11-07 尺寸取证（旧版"2400px 校准"作废，那会让 op17/op2 的缩放补间从 0.75 起步，
// 表现为"角色比游戏小一号"）：
//   创建  CreateSpineChar 收到的 showPos=UI_Avg.POS_ACTOR_HIDER=(2000,0,0)（rodata 0xbe2188）、
//         showScale=Vector3.one（CreateActor @0x21703a8 读 UnityEngine.Vector3.oneVector，
//         cctor @0x21759cc 转写）→ transChar.localScale=(1,1,1)，无任何按高度归一化；
//   预设  mActorPosAy = GrpCharacter 下 PosLeft/PosMiddle/PosRight 节点的 anchoredPosition
//         (-400,0)/(0,0)/(400,0)（uis bundle 序列化真值；语料 op17 终点 (6,0)≈PosMiddle 佐证）；
//   立绘  cb 骨架 SkeletonDataAsset scale=1、prefab 全链 scale=1，cb10009 setup AABB 高 3202px
//         （≈119% 屏高，底部截断是游戏本相），显示尺寸=骨架原生 × 剧本 args 缩放。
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
        public bool isNowTalker;               // +0xE4（SetColor 的 ×0.5 因子；op1 DoTalk 的
                                               // SetTalkState 循环驱动，2026-11-07 接线：
                                               // 说话者原色、其余 ×0.5，ctor 初始 false=暗态）
        public Color setColor = Color.white;   // SetColor 的缓存（+0x84..0x94）

        public CgTween mover, scaler;          // op17 的位移/缩放（游戏不 Kill 旧的，播放器按
                                               // "新补间覆盖"单槽处理——视觉等价，语料无叠发场景）
        public Vec moverTo, scalerTo;
        public CgTween fader;                  // op2 的 FadeAlpha（skeleton.A from→to）
        public float fadeFrom, fadeTo;
        public bool pendingHide;               // 淡出/滑出补间完成后 SetActive(false)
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

        // 游戏 UI 像素（GConst.UI_HEIGHT=2688，dump.cs 实测常量）→ 播放器 UI 单位（1600）
        public const float UiK = 1600f / 2688f;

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
                // CreateSpineChar 装载真值（2026-11-07 取证，docs §5.9）：
                //   showPos = UI_Avg.POS_ACTOR_HIDER = (2000,0,0)（rodata 0xbe2188，屏右外，
                //   直到 op2 才进场）；showScale = Vector3.one（CreateActor @0x21703a8 读
                //   Vector3.oneVector）。没有按高度归一化这回事——立绘以骨架原生尺寸参与，
                //   旧版在这里做 2400px AABB 校准，系数会留在 transChar 上成为 op17/op2
                //   缩放补间的起点（0.75→args 的可见放大），表现为"角色比游戏小一号"。
                actor.transChar.localPosition = new Vector3(2000f, 0f, 0f);
                actor.transChar.localScale = Vector3.one;
                actor.SAnim = actor.Root.GetComponentInChildren<SkeletonAnimation>(true);
                if (actor.SAnim != null && !actor.SAnim.valid) actor.SAnim.Initialize(true);
                actor.Root.SetActive(false);   // CreateActor 只创建不 Show（显隐归 op2）
                actor.visible = false;
                LogFn($"[actor] 装载 {actor.assetName}（charID={actor.charID} cloth={actor.cloth}）sanim={actor.SAnim != null}");
                // cb 也可能同名多版（各 cloth/平台变体独立打包）——分页目录按装载名
                // （cb10095_0）优先查 alpha_png/<装载名>/<tex>.png，再回退平铺。
                // 每立绘各跑一次：分页目录不同；登记集/跳过条件保证重复调用幂等。
                CgPage.FixAllMaterialsInPlace(stage, LogFn, actor.assetName);   // 全局就地修复（复用 CG 页管线）
                /* 【D24 二次修】cb prefab 一样预配置了 Mosaic 槽位材质覆盖
                 * （SkeletonRendererCustomMaterials: Mosaic_Vagina→M_SpineChar_Mosaic，纯黑
                 * 128×128；皮肤 Lv3 会装上马赛克网格）。游戏里这套由 CgMosaicFlag 控制
                 * （默认关），播放器与 CG 页同款语义：移除槽位覆盖，回落图集默认材质。
                 * 初始化时（Initialize(true)）OnEnable 已跑过一次，此处兜住装载期；显示期
                 * 的重新灌回在 Show()/op2 里再兜。 */
                if (actor.SAnim != null) CgPage.RemoveCensorSlotMaterials(actor.SAnim, LogFn);
            }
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

        // ---------------------------------------------------------------- 说话者变暗（2026-11-07 补）

        // UI_Avg.DoTalk 的 SetTalkState 双循环（真值，docs §9.1 的名字解析之后同步执行）：
        //   actor 说话（actorIdx>9）→ LOOP2 @0x21653b0：for i: SetTalkState(actor[i], i == actorIdx-10)
        //     —— 说话者保持原色，其余 ×0.5；
        //   非 actor 说话（actorIdx≤9，纯旁白/具名旁白）→ LOOP1 @0x2165040：
        //     SetTalkState(actor[i], actorIdx == 4) —— actorIdx==4 是「全员恢复原色」哨兵
        //     （跳转表 0xc1c0e6：0/4 走无名标签块），其余旁白全员 ×0.5；
        //   两条循环都有 mIsCgMode 门（0x2165038 / 0x2165194）：CG 模式整段跳过，状态保持。
        // GSpineCharObj.SetTalkState @0x2860200 = isNowTalker 置位 + SetColor_2（用 oriColor
        // 重应用；ctor @0x285fd28 把 oriColor 初始化为白色 → 新装载的立绘默认 ×0.5 暗态，
        // 直到它自己成为说话者）。
        public void SetTalkState(int speakerActorIdx, bool cgMode)
        {
            if (cgMode) return;                           // mIsCgMode 门：CG 模式不动状态
            for (int i = 0; i < list.Count; i++)
            {
                var a = list[i];
                if (a?.SAnim?.skeleton == null) continue; // SetColor_2 对 null charSkeleton 直接 return
                bool talker = speakerActorIdx > 9 ? (i == speakerActorIdx - 10) : (speakerActorIdx == 4);
                bool changed = a.isNowTalker != talker;
                a.isNowTalker = talker;
                ApplyColor(a, a.setColor);                // SetColor_2 **无条件重应用**（基色 × (talker?1:0.5)，
                                                          // alpha 不动）——首句 DoTalk 由此把全员压暗
                if (changed) LogFn($"[talk] {a.assetName} isNowTalker={talker}（speaker=actorIdx {speakerActorIdx}）");
            }
        }

        // ---------------------------------------------------------------- 显隐 / 每帧

        // ---------------------------------------------------------------- op2 DoShowActor

        // 位置预设（mActorPosAy [实测 2026-11-07]）：UI_Avg prefab 的 GrpCharacter 下
        // PosLeft/PosMiddle/PosRight 节点 anchoredPosition = (-400,0)/(0,0)/(400,0)
        // （uis bundle 序列化真值；语料 op17 终点 (6,0)≈PosMiddle 佐证）。
        // 滑入/滑出锚（UI_Avg.POS_ACTOR_HIDER/HIDEL [实测]）：(±2000, 0, 0)（cctor rodata
        // 0xbe2188 / 0xbe2708）；kind3/4 的滑入起点经 SetPosScale(POS_ACTOR_HIDER) 把 y 一并
        // 复位为 0。kind9 的屏下落点 [未取到]，仍按 -2000 校准。
        public static readonly (float x, float y)[] PosPresets = { (-400f, 0f), (0f, 0f), (400f, 0f) };
        public const float OffscreenX = 2000f, OffscreenY = -2000f;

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
                case 3: // RtoLShow：SetPosScale(POS_ACTOR_HIDER=(2000,0)) → y 复位 0，从屏右滑入
                    PlaceAndShow(a, OffscreenX, 0f, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    slideFrom = Vec.Of(OffscreenX, 0f, 0);
                    break;
                case 4: // LtoRShow：同上，起点 = POS_ACTOR_HIDEL=(-2000,0)
                    PlaceAndShow(a, -OffscreenX, 0f, scaleX);
                    StartFade(a, 0f, 1f, dur);
                    slideFrom = Vec.Of(-OffscreenX, 0f, 0);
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
            bool wasActive = a.Root.activeSelf;
            a.Root.SetActive(true);
            /* 【D24 二次修】重新激活会触发 SkeletonRendererCustomMaterials.OnEnable 把
             * M_SpineChar_Mosaic 灌回 CustomSlotMaterials——每次显示后兜一遍（幂等）。 */
            if (!wasActive && a.SAnim != null) CgPage.RemoveCensorSlotMaterials(a.SAnim, LogFn);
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
            bool wasActive = a.Root.activeSelf;
            a.Root.SetActive(v);
            if (v && !wasActive && a.SAnim != null) CgPage.RemoveCensorSlotMaterials(a.SAnim, LogFn);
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
                bool wasActive = list[k].Root.activeSelf;
                list[k].Root.SetActive(true);
                if (!wasActive && list[k].SAnim != null) CgPage.RemoveCensorSlotMaterials(list[k].SAnim, LogFn);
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
