// 角色鉴赏 · 触摸系统 + 语音系统（CgCharaViewerUi 的 partial，2026-11-30 正式实现）。
//
// 数据真值：work/player/public/touch.json（work/tools/build_touch.py）
//   源 = maindata/Interactive（22 B/行，265 角色 / 3671 行）
//      + stringdata/InteractiveStr_{jp,sc}（台词）
//      + stringdata/CommonStr_{jp,sc}（语音页 22 槽标签 10601..10622、羁绊提示 10410）
//   结构与语义见 work/out/触摸系统逆向_2026-11-29.md、
//   work/out/触摸与语音未融合核实_2026-11-30.md、work/out/语音标签与触摸文本核对_2026-11-30.md。
//
// 一、触摸（原作 UI_SpineChar 状态机的等价物）
//   · 命中：Touch_00/01/02 的 PolygonCollider2D 真值多边形（面积升序 = 叠在上面的小分区
//     优先），名字尾号就是 touchID（GetTouchID 用 Physics2D 射线 + Substring(5)）。
//   · 取池：GData.GetInteractData(charID, touchID) 按 touchID 过滤 group 后 Random 取一条；
//     group 内多行 = 同一段对白（双人轮流），NextInteract 逐句播。
//   · 每句：talkID → 台词气泡；emoID → ChangeEmo；aniID → PlayAni；idleID 排队回待机；
//     voiceID → se<id>_jp；actTime>0 时按毫秒停，否则单句停住等下一点（原作 99% 单句）。
//   · 破衣：isBreakCloth=1 的行才进 UI_Home.ClickMainPic 的连点逻辑 —— 3 秒窗口，
//     每次命中 +1，达到 5 的倍数时 SetSkin(clamp(基础暴露度 + count/5, 1, 3))。
//   · 待机：UI_ChaInfo.Update 的 mInteractCounter/mInteractWaitTime：计数器 <0 不计，
//     超时抽 touchID=100 并重置为 -4 秒（游戏 ctor 初值 -0x40800000 = -4.0）。
//   · 胜负台词（98/99）只在战斗结算播，本页作为"全触摸台词"调试入口保留数据，不参与点击。
//
// 二、语音页（UI_ChaInfo.OpenVoicePage / InitVoiceObjList / ClickedVoiceObj）
//   · 22 个槽 = n=1..22，标签全角色共用（CommonStr 10601+i）；
//   · 显隐：n=1..13 恒显；n=14..17 需 rare!=0；n=18..22 需 kizuna >= n-17（1..5）；
//   · 未解锁显示 10410「羁绊等级{0}时开放」；
//   · 点播只调 AudioSys.PlaySound，**没有台词文本**（原作就这么设计的，不要硬加）；
//   · 10176 的 mDiff==2 差分套（+51）本页用「差分」开关暴露，其余角色无此套。
//
// 三、与旧实现的关系
//   2026-11-22 那版（分区→Act_NN 推断 + (charID-9001)*1000 号段 + 随机表情）已被本文件
//   整体替换。旧版三处硬伤（语音号段错、池划分错、随机/连点混用）在
//   work/out/触摸系统逆向_2026-11-29.md §八 有逐条说明。
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Spine;
using UnityEngine;
using UnityEngine.UI;

namespace TkfmPlayer
{
    public partial class CgCharaViewerUi
    {
        // ---- 触摸手感常量（UI_Home 真值：dump.cs SPINE_CLICK_TIME/COUNT）
        const float TouchSpecialWindowSec = 3f;    // SPINE_CLICK_TIME
        const int TouchSpecialCount = 5;           // SPINE_CLICK_COUNT
        // UI_ChaInfo 待机默认台词：mInteractCounter 初值 -4（ctor @0x21EDF6C str #-0x40800000），
        // Update 只在 counter>=0 时累计；命中后重置回 -4 → 等效 4 秒冷却后开始计时。
        const float TouchIdleCooldownSec = 4f;
        // 待机超时阈值：mInteractWaitTime 静态不可得（序列化里没有），取 8 秒（观察口径，
        // 不是真值；比"永远不触发"更接近原作首页看板娘的体感）。冒烟可用 SetIdleEnabledForTest 关掉。
        const float TouchIdleWaitSec = 8f;
        // 破衣：UI_Home.ClickMainPic 真值 —— 3 秒窗口内每 5 次 +1 档，clamp 1..3。
        const int BreakClothPerLevel = 5;

        // ---- 触摸数据（touch.json）
        class TouchLine
        {
            public string text;          // 简中台词（缺则 null）
            public string textJp;
            public int voice;            // voiceID（0 = 无语音）
            public int ani, idle, emo, brk;
        }
        class TouchGroup
        {
            public int grp;
            public List<TouchLine> lines = new List<TouchLine>();
        }
        class TouchChar
        {
            public int twins;
            public Dictionary<int, List<TouchGroup>> pools = new Dictionary<int, List<TouchGroup>>();
            public List<int> voicePage = new List<int>();    // 22 个 voiceID（n=1..22）
            public List<bool> voicePageOk = new List<bool>();
            public List<int> voiceExtra = new List<int>();   // n>=23 且包内有资产
            public List<int> voiceExtraN = new List<int>();
        }
        JObject touchRoot;                                  // 原始 JSON（标签/提示）
        readonly Dictionary<int, TouchChar> touchChars = new Dictionary<int, TouchChar>();
        readonly Dictionary<int, string> voiceLabels = new Dictionary<int, string>();
        string voiceKizunaHint = "羁绊等级{0}时开放";

        // ---- 触摸运行时状态（UI_SpineChar）
        class TouchZoneInfo
        {
            public int id;
            public PolygonCollider2D col;
            public float area;
        }
        readonly List<TouchZoneInfo> touchZones = new List<TouchZoneInfo>();
        bool touchZonesFromPrefab;
        Image touchAreaImg;
        // 当前段（group）：逐句播放
        List<TouchLine> nowLines;              // 当前 group 的句子
        int nowLineIdx;                        // 下一句
        bool interactActive;                   // 一段正在播（单句也保持 = 停在末句）
        float lineTimer = -1f;                 // <0 = 不自动推进（单句/等语音完）
        bool lineWaitingVoice;
        int nowTouchID = -1;
        // 连点（破衣）
        int breakClickCount;
        float breakWindowStart;
        int breakBaseDiff;                     // 本轮破衣起点（装载时当前暴露度）
        // 待机
        float idleCounter = -TouchIdleCooldownSec;
        bool idleEnabled = true;
        // 观测钩子
        string lastReactAnimation = "";
        int lastReactZone = -1;
        string lastVoiceRel = "";
        string lastText = "";
        int touchHitCount;                     // 最近一段窗口内的命中计数（诊断）
        double touchClock;

        // ---- 语音页
        GameObject voicePanel;                 // 弹窗根（voice 页）
        RectTransform voiceListRoot;
        ScrollRect voiceScroll;
        Text voiceTitleText;
        readonly List<Button> voiceSlotButtons = new List<Button>();
        readonly List<Text> voiceSlotTexts = new List<Text>();
        readonly List<Image> voiceSlotLocks = new List<Image>();
        Text voiceHintText;
        Button voiceDiffBtn;                   // 10176 差分套开关（其余角色隐藏）
        bool voiceDiffMode;                    // mDiff==2 等价（10176 的 +51 套）
        int voicePlayingIdx = -1;

        // ================================================================ 数据加载
        void LoadTouchData(string rootDir)
        {
            touchChars.Clear();
            voiceLabels.Clear();
            var p = Path.Combine(rootDir, "touch.json");
            if (!File.Exists(p))
            {
                Debug.LogWarning("[TKFM] [chara] 找不到 touch.json（先跑 work/tools/build_touch.py）→ 触摸/语音页关闭");
                return;
            }
            try
            {
                touchRoot = JObject.Parse(File.ReadAllText(p));
                if (touchRoot["labels"] is JObject lb)
                    foreach (var kv in lb) if (int.TryParse(kv.Key, out int id)) voiceLabels[id] = (string)kv.Value ?? "";
                voiceKizunaHint = (string)touchRoot["kizunaHint"] ?? voiceKizunaHint;
                var charsJo = touchRoot["chars"] as JObject;
                if (charsJo != null)
                {
                    foreach (var kv in charsJo)
                    {
                        if (!int.TryParse(kv.Key, out int cid)) continue;
                        var o = (JObject)kv.Value;
                        var tc = new TouchChar { twins = (int?)o["twins"] ?? 0 };
                        if (o["pools"] is JObject pools)
                        {
                            foreach (var pv in pools)
                            {
                                if (!int.TryParse(pv.Key, out int tid)) continue;
                                var list = new List<TouchGroup>();
                                foreach (var gjo in (JArray)pv.Value)
                                {
                                    var g = new TouchGroup { grp = (int?)gjo["grp"] ?? 0 };
                                    foreach (var ljo in (JArray)gjo["lines"])
                                    {
                                        g.lines.Add(new TouchLine
                                        {
                                            text = (string)ljo["text"],
                                            textJp = (string)ljo["textJp"],
                                            voice = (int?)ljo["voice"] ?? 0,
                                            ani = (int?)ljo["ani"] ?? 0,
                                            idle = (int?)ljo["idle"] ?? 0,
                                            emo = (int?)ljo["emo"] ?? 0,
                                            brk = (int?)ljo["brk"] ?? 0,
                                        });
                                    }
                                    list.Add(g);
                                }
                                tc.pools[tid] = list;
                            }
                        }
                        if (o["voicePage"] is JArray vp)
                            foreach (var sjo in vp)
                            {
                                tc.voicePage.Add((int?)sjo["id"] ?? 0);
                                tc.voicePageOk.Add((bool?)sjo["ok"] ?? false);
                            }
                        if (o["voiceExtra"] is JArray ve)
                            foreach (var sjo in ve)
                            {
                                tc.voiceExtraN.Add((int?)sjo["n"] ?? 0);
                                tc.voiceExtra.Add((int?)sjo["id"] ?? 0);
                            }
                        touchChars[cid] = tc;
                    }
                }
                Debug.Log($"[TKFM] [chara] touch.json：{touchChars.Count} 角色 / 标签 {voiceLabels.Count} 个");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TKFM] [chara] touch.json 解析失败，触摸/语音页关闭: " + e.Message);
                touchChars.Clear();
            }
        }

        TouchChar TouchCharOf(int cid) => cid > 0 && touchChars.TryGetValue(cid, out var c) ? c : null;

        // ================================================================ 分区
        // 收集 prefab 真值 Touch_00/01/02（Partial：双人合并 prefab 的 Touch 节点覆盖整体）。
        void RebuildTouchZones()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            if (actor?.Root == null) return;
            foreach (var col in actor.Root.GetComponentsInChildren<PolygonCollider2D>(true))
            {
                if (col == null) continue;
                string n = col.gameObject.name;
                if (n == null || !n.StartsWith("Touch_", StringComparison.Ordinal)) continue;
                int zone = TrailingInt(n);
                if (zone < 0 || zone > 2) continue;
                var pts = col.points;
                float a2 = 0f;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                    a2 += (pts[j].x + pts[i].x) * (pts[j].y - pts[i].y);
                touchZones.Add(new TouchZoneInfo { id = zone, col = col, area = Mathf.Abs(a2) * 0.5f });
            }
            touchZones.Sort((x, y) => x.area.CompareTo(y.area));   // 小分区优先
            touchZonesFromPrefab = touchZones.Count > 0;
        }

        static int TrailingInt(string name)
        {
            int i = name.Length;
            while (i > 0 && (name[i - 1] < '0' || name[i - 1] > '9')) i--;
            int j = i;
            while (j > 0 && name[j - 1] >= '0' && name[j - 1] <= '9') j--;
            return int.TryParse(name.Substring(j, i - j), out int v) ? v : -1;
        }

        static bool PointInPoly(PolygonCollider2D col, Vector3 world)
        {
            var p = col.transform.InverseTransformPoint(world);
            var pts = col.points;
            bool inside = false;
            for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
            {
                var a = pts[i]; var b = pts[j];
                if ((a.y > p.y) != (b.y > p.y)
                    && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>画布坐标（720×1600，y 向上）→ touchID。返回 -1 = 未命中角色。</summary>
        public int TouchZoneAt(float uiX, float uiY)
        {
            if (IsHeadless || !SpineLoaded || actor?.Root == null) return -1;
            var wp = new Vector3(uiX, uiY, actor.Root.transform.position.z);
            if (touchZones.Count > 0)
            {
                foreach (var z in touchZones)
                    if (z.col != null && z.col.enabled && PointInPoly(z.col, wp)) return z.id;
                return -1;
            }
            var b = UnionBounds(actor.Root);
            if (!b.HasValue) return -1;
            var bb = b.Value;
            if (wp.x < bb.min.x || wp.x > bb.max.x || wp.y < bb.min.y || wp.y > bb.max.y) return -1;
            float v = (wp.y - bb.min.y) / Mathf.Max(1e-3f, bb.size.y);
            return v >= 2f / 3f ? 0 : v >= 1f / 3f ? 1 : 2;
        }

        // ================================================================ 对外状态（冒烟/诊断）
        public bool HasTouchData => touchChars.Count > 0;
        /// <summary>TouchArea 是否在场且位于 ViewerRoot 最底层（UI 点击优先于触摸区）。</summary>
        public bool TouchAreaBottom => touchAreaImg != null && touchAreaImg.transform.GetSiblingIndex() == 0;
        public int TouchZoneCount => touchZones.Count;
        public bool TouchZonesFromPrefab => touchZonesFromPrefab;
        /// <summary>一段触摸对白在播（含单句停住）。</summary>
        public bool InteractActive => interactActive;
        public int InteractLineIndex => nowLineIdx;
        public int InteractLineCount => nowLines != null ? nowLines.Count : 0;
        public string LastReactAnimation => lastReactAnimation;
        public int LastReactZone => lastReactZone;
        public string LastVoiceName => lastVoiceRel;
        public string LastTouchText => lastText;
        public int BreakClickCount => breakClickCount;
        public int CurrentDiffForTest => currentDiff;
        public bool VoicePageAvailable => touchChars.Count > 0;
        public bool VoicePageVisible => voicePanel != null && voicePanel.activeSelf;
        public int VoiceSlotCount => voiceSlotButtons.Count;
        public int VoiceUnlockedCount { get; private set; }
        public int VoiceLastPlayedIndex => voicePlayingIdx;
        public bool VoiceDiffVisible => voiceDiffBtn != null && voiceDiffBtn.gameObject.activeSelf;
        /// <summary>当前角色在 touch.json 里的池大小（诊断）。</summary>
        public int TouchPoolCount(int touchID)
        {
            var tc = TouchCharOf(SelectedId);
            return tc != null && tc.pools.TryGetValue(touchID, out var l) ? l.Count : 0;
        }
        /// <summary>当前角色 22 槽里可播（本地有音频）的条数。</summary>
        public int VoicePagePlayableCount
        {
            get
            {
                var tc = TouchCharOf(SelectedId);
                if (tc == null) return 0;
                int n = 0;
                for (int i = 0; i < tc.voicePageOk.Count; i++) if (tc.voicePageOk[i]) n++;
                return n;
            }
        }

        /// <summary>冒烟驱动：TouchArea 点击（与 OnPointerClick 同一条路径，含拖动抑制）。</summary>
        public void TouchAreaClickForTest(float uiX, float uiY) => HandleTouchAreaClick(uiX, uiY);

        /// <summary>冒烟驱动：按分区直接触发（不做命中测试与连点计数）。</summary>
        public void TouchReactZone(int zone)
        {
            if (IsHeadless || !SpineLoaded) return;
            PlayInteract(zone);
        }

        /// <summary>冒烟驱动：某分区多边形内部的任意世界点（画布坐标；null = 无该分区）。
        /// 用于"必须走真实命中"的断言（破衣计数）——直接取 bounds 中心对凹多边形不可靠，
        /// 这里在 bounds 内按网格采样并用 PointInPoly 校验（Touch_NN 是手绘凹多边形）。</summary>
        public Vector2? TouchZoneCenterForTest(int zone)
        {
            foreach (var z in touchZones)
            {
                if (z.id != zone || z.col == null) continue;
                var bb = z.col.bounds;
                var c = bb.center;
                if (PointInPoly(z.col, new Vector3(c.x, c.y, actor.Root.transform.position.z)))
                    return new Vector2(c.x, c.y);
                const int N = 16;
                for (int iy = 1; iy < N; iy++)
                    for (int ix = 1; ix < N; ix++)
                    {
                        float x = Mathf.Lerp(bb.min.x, bb.max.x, ix / (float)N);
                        float y = Mathf.Lerp(bb.min.y, bb.max.y, iy / (float)N);
                        if (PointInPoly(z.col, new Vector3(x, y, actor.Root.transform.position.z)))
                            return new Vector2(x, y);
                    }
                return new Vector2(c.x, c.y);
            }
            return null;
        }

        /// <summary>冒烟驱动：重置待机计时/开关（诊断用）。</summary>
        public void SetIdleEnabledForTest(bool on) => idleEnabled = on;

        /// <summary>冒烟驱动：推进触摸时钟 + 手泵 spine 一帧 + 推进逐句/待机状态机。</summary>
        public void PumpTouchFrame(float dt)
        {
            if (dt > 0f) touchClock += dt;
            var a = actor;
            if (a?.SAnim != null)
            {
                if (!a.SAnim.valid) a.SAnim.Initialize(true);
                a.SAnim.Update(dt);
                a.SAnim.LateUpdate();
            }
            PumpAlt(a, dt);
            TickInteract(dt);
            TickIdle(dt);
            TickVoicePlayback();
        }

        // ================================================================ 状态机
        void TickTouch(float dt)
        {
            touchClock += dt;
            TickInteract(dt);
            TickIdle(dt);
            TickVoicePlayback();
        }

        /// <summary>换角色 / 关页：清触摸与语音状态。</summary>
        void ResetTouchState()
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            nowLines = null;
            nowLineIdx = 0;
            interactActive = false;
            lineTimer = -1f;
            lineWaitingVoice = false;
            nowTouchID = -1;
            breakClickCount = 0;
            breakWindowStart = 0;
            breakBaseDiff = currentDiff;   // 注意：本函数在装载后的 currentDiff 定稿之后才跑
            idleCounter = -TouchIdleCooldownSec;
            lastReactAnimation = "";
            lastReactZone = -1;
            lastVoiceRel = "";
            lastText = "";
            touchHitCount = 0;
            CloseVoicePage();
            HideTouchBubble();
        }

        // TouchArea 点击落点（OnPointerClick / 冒烟共用）
        void HandleTouchAreaClick(float uiX, float uiY)
        {
            if (dragSuppressClick) { dragSuppressClick = false; return; }
            TouchAt(uiX, uiY);
        }

        /// <summary>命中并触发一次触摸（原作 UI_Home.ClickMainPic 等价入口）。</summary>
        public bool TouchAt(float uiX, float uiY)
        {
            if (!SpineLoaded) return false;
            int zone = TouchZoneAt(uiX, uiY);
            if (zone < 0) return false;
            // 原作 PlayInteract：多句段正在播时不打断
            if (interactActive && nowLines != null && nowLines.Count > 1) return false;
            // 连点（破衣）只在命中 brk=1 时计数 —— 原作按"命中行"判断，这里按分区预判：
            // touchID=1 的池全是 brk=1（494/494），其余池 brk=0，等价。
            if (zone == 1 && currentDiff > 0)
            {
                // 窗口起点初始化：touchClock 可能已很大（edit-mode 冒烟泵过上千帧），
                // 不能拿 0 当起点，否则每次点击都判超时把计数清零。
                if (breakClickCount == 0) breakWindowStart = (float)touchClock;
                else if (touchClock - breakWindowStart > TouchSpecialWindowSec)
                {
                    breakClickCount = 0;
                    breakWindowStart = (float)touchClock;
                }
                breakClickCount++;
                touchHitCount = breakClickCount;
            }
            PlayInteract(zone);
            ApplyBreakClothIfDue();
            return true;
        }

        /// <summary>按分区抽一条 group 起播（GData.GetInteractData + NextInteract）。</summary>
        void PlayInteract(int touchID)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || !tc.pools.TryGetValue(touchID, out var pool) || pool.Count == 0)
            {
                Debug.Log($"[TKFM] [touch] {SelectedId} 无 touchID={touchID} 数据（静默）");
                return;
            }
            var g = pool[UnityEngine.Random.Range(0, pool.Count)];
            StartGroup(g, touchID);
        }

        void StartGroup(TouchGroup g, int touchID)
        {
            nowLines = g.lines;
            nowLineIdx = 0;
            nowTouchID = touchID;
            interactActive = true;
            PlayNextLine();
        }

        // NextInteract 等价：逐句播。单句且无语音 → 停住等下一次点击（原作 mCounter 保持 -4）。
        void PlayNextLine()
        {
            if (nowLines == null || nowLineIdx >= nowLines.Count) { EndInteract(); return; }
            var line = nowLines[nowLineIdx];
            nowLineIdx++;

            if (!string.IsNullOrEmpty(line.text)) { ShowTouchBubble(line.text); lastText = line.text; }
            if (line.emo > 0) actors.ChangeEmo(10, line.emo, false);
            if ((line.ani > 0 || line.idle > 0) && actor?.SAnim?.state != null)
            {
                // PlayAni 真值：aniID>9 → Act_NN；≤9 → 基础受击（AVG_Hit）。idleID → AVG_Idle。
                string aniName = AniNameOf(line.ani, false);
                string idleName = AniNameOf(line.idle, true);
                if (aniName != null)
                {
                    var e = actor.SAnim.state.SetAnimation(0, aniName, false);
                    if (e != null) e.TimeScale = 1f;
                    lastReactAnimation = aniName;
                }
                if (idleName != null)
                {
                    var ie = actor.SAnim.state.AddAnimation(0, idleName, true, 0);
                    if (ie != null) ie.MixDuration = 0f;
                }
            }
            lastReactZone = nowTouchID;
            lineWaitingVoice = false;
            lineTimer = -1f;
            if (line.voice > 0)
            {
                var sys = boot != null ? boot.Audio : null;
                string name = "se" + line.voice;
                string rel = data.ResolveVoice(name);
                if (rel != null && sys != null)
                {
                    sys.PlayVoice(name);
                    lastVoiceRel = rel;
                    lineWaitingVoice = true;
                    lineTimer = AudioDurationOf(rel);
                }
            }
            // 计时：单句 = 语音时长（无语音给 3 s，对齐 UpdateInteract 的 32.0f/3.0f 分支里
            // "无动作无语音 → 3 s"），到点 EndInteract（台词气泡保留到下一次触摸/待机替换）；
            // 多句组 = 语音时长推进，无语音给 1.2 s 显示窗（双人连续对白，不能卡死）。
            // actTime 本版本 3671 行全 0，不参与。
            if (nowLines.Count < 2) { if (!lineWaitingVoice) lineTimer = 3f; }
            else if (!lineWaitingVoice) lineTimer = 1.2f;
        }

        // aniID → 动画名（真值 GSpineCharObj.PlayAni @0x2861350 / PlayIdle @0x28610A8）：
        //   >9 → "Act_{0:D2}"（两处同）；≤9 → PlayAni 走 CHAR_HIT_NAME="AVG_Hit"、
        //   PlayIdle 走 CHAR_IDLE_NAME="AVG_Idle"。数据里 ani 只有 3/4 与 11..20，
        //   idle 只有 4 与 11..20 —— 3/4 都落基础受击、4 落 AVG_Idle，与真值一致。
        string AniNameOf(int id, bool idleBranch)
        {
            if (id <= 0) return null;
            var data = actor?.SAnim?.skeleton?.Data;
            if (data == null) return null;
            string want = id > 9 ? string.Format("Act_{0:D2}", id) : (idleBranch ? "AVG_Idle" : "AVG_Hit");
            return data.FindAnimation(want) != null ? want : null;
        }

        float AudioDurationOf(string rel)
        {
            float d = data.DurationOf(rel);
            return d > 0f ? d : 1.5f;          // 兜底（时长未知时给个短窗）
        }

        // 逐句推进（UpdateInteract 等价）：语音在播就等；播完再按计时推进
        void TickInteract(float dt)
        {
            if (!interactActive || nowLines == null) return;
            if (lineTimer < 0f) return;          // 无计时（防御）
            if (lineWaitingVoice)
            {
                // 语音时长到了 = 认为播完（AudioSys 本身不回报）。
                lineTimer -= dt;
                if (lineTimer > 0f) return;
                lineWaitingVoice = false;
            }
            if (nowLines.Count > 1) PlayNextLine();
            else EndInteract();
        }

        void EndInteract()
        {
            interactActive = false;
            nowLines = null;
            nowLineIdx = 0;
            lineTimer = -1f;
            lineWaitingVoice = false;
            // 台词气泡保留（游戏 talk 窗口不会因段结束而消失，下一次触摸/待机才替换）
            // 反应结束把临时表情收回默认（ChangeEmo(0) 幂等）
            if (actor != null && actor.nowEmoID > 0) actors.ChangeEmo(10, 0, false);
        }

        /// <summary>破衣计数起点同步：当前位置变化的每一处（装载首档 / 换装回放 / 束身衣手动切换）
        /// 都要把 breakBaseDiff 钉到当前档，否则连点从 0 起算会算错档。由主文件在设置 currentDiff
        /// 之后调用（partial 内无法拦截字段写入）。</summary>
        void SyncBreakBase() => breakBaseDiff = currentDiff;

        // 破衣（UI_Home.ClickMainPic @0x2324F34）：3 秒窗口内每 5 次 +1 档，clamp 1..3
        void ApplyBreakClothIfDue()
        {
            if (breakClickCount <= 0) return;
            int add = breakClickCount / BreakClothPerLevel;
            if (add <= 0) return;
            int target = Mathf.Clamp(breakBaseDiff + add, 1, 3);
            if (target != currentDiff)
            {
                SetDiff(target);
                breakBaseDiff = target;
                var sys = boot != null ? boot.Audio : null;
                // 游戏 SE 0x85（点开衣装的音效）——本地没导出 se133 时静默（ResolveSfx 落空会刷日志）
                if (sys != null && data.ResolveSfx("se133") != null) sys.PlaySfx("se133");
            }
            breakClickCount -= add * BreakClothPerLevel;
        }

        // 待机（UI_ChaInfo.Update / PlayDefaultInteract）：counter<0 不计，超时抽 touchID=100
        void TickIdle(float dt)
        {
            if (!idleEnabled || !SpineLoaded || interactActive) { idleCounter = -TouchIdleCooldownSec; return; }
            idleCounter += dt;
            if (idleCounter < TouchIdleWaitSec) return;
            idleCounter = -TouchIdleCooldownSec;
            var tc = TouchCharOf(SelectedId);
            if (tc == null || !tc.pools.ContainsKey(100)) return;
            PlayInteract(100);
        }

        // ================================================================ 台词气泡
        GameObject touchBubble;
        Text touchBubbleText;
        CanvasGroup touchBubbleGroup;

        void EnsureTouchBubble()
        {
            if (touchBubble != null || viewerRootGo == null) return;
            touchBubble = Panel("TouchBubble", viewerRootGo.transform, new Color(0.06f, 0.05f, 0.09f, 0.90f));
            var rt = (RectTransform)touchBubble.transform;
            Anchor(rt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                   new Vector2(560f, 0f), new Vector2(0f, 176f));
            var fitter = touchBubble.AddComponent<VerticalLayoutGroup>();
            fitter.padding = new RectOffset(18, 18, 14, 14);
            fitter.childControlHeight = true;
            fitter.childControlWidth = true;
            fitter.childForceExpandHeight = false;
            fitter.childForceExpandWidth = true;
            var size = touchBubble.AddComponent<ContentSizeFitter>();
            size.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            touchBubbleText = NewText("Text", touchBubble.transform, font, 28, TextColor, TextAnchor.MiddleCenter);
            touchBubbleGroup = touchBubble.AddComponent<CanvasGroup>();
            touchBubbleGroup.blocksRaycasts = false;
            touchBubble.SetActive(false);
        }

        void ShowTouchBubble(string text)
        {
            EnsureTouchBubble();
            if (touchBubble == null) return;
            touchBubbleText.text = text;
            touchBubble.SetActive(true);
            touchBubbleGroup.alpha = 1f;
        }

        void HideTouchBubble()
        {
            if (touchBubble != null) touchBubble.SetActive(false);
        }

        // ================================================================ 语音页
        void BuildVoiceUi()
        {
            // 右缘「语音」入口钮（衣架组下方、束身衣之上；与右缘钮同一几何口径）
            var go = SlicedButton("BtnVoice", viewerRootGo.transform, new Vector2(VoiceBtnW, VoiceBtnH));
            Anchor((RectTransform)go.transform,
                   new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(VoiceBtnW, VoiceBtnH), new Vector2(-SideCenterX, VoiceBtnY));
            var btn = go.GetComponent<Button>();
            btn.onClick.AddListener(OpenVoicePage);
            var label = NewText("Label", go.transform, font, 26, TextColor, TextAnchor.MiddleCenter);
            label.text = "语音";
            Stretch((RectTransform)label.transform);
        }

        /// <summary>打开语音页（UI_ChaInfo.OpenVoicePage）：按当前角色生成 22 槽。</summary>
        public void OpenVoicePage()
        {
            if (IsHeadless || !SpineLoaded) return;
            var tc = TouchCharOf(SelectedId);
            if (tc == null || tc.voicePage.Count == 0) { Debug.Log($"[TKFM] [voice] {SelectedId} 无语音页数据"); return; }
            EnsureVoicePanel();
            if (voicePanel == null) return;
            voicePanel.SetActive(true);
            RebuildVoiceSlots();
        }

        public void CloseVoicePage()
        {
            if (voicePanel != null) voicePanel.SetActive(false);
            voicePlayingIdx = -1;
            if (boot?.Audio != null) boot.Audio.StopVoiceBox();
        }

        void EnsureVoicePanel()
        {
            if (voicePanel != null || viewerRootGo == null) return;
            voicePanel = Panel("VoicePanel", viewerRootGo.transform, new Color(0.05f, 0.045f, 0.08f, 0.985f));
            Stretch((RectTransform)voicePanel.transform);

            var title = NewText("Title", voicePanel.transform, font, 40, TextColor, TextAnchor.MiddleCenter);
            title.text = "语音鉴赏";
            title.fontStyle = FontStyle.Bold;
            Anchor((RectTransform)title.transform,
                   new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                   new Vector2(360f, 60f), new Vector2(0f, -16f));

            var close = Panel("BtnVoiceClose", voicePanel.transform, RowColor);
            var crt = (RectTransform)close.transform;
            crt.anchorMin = new Vector2(0, 1); crt.anchorMax = new Vector2(0, 1);
            crt.pivot = new Vector2(0, 1f);
            crt.sizeDelta = new Vector2(140, 68);
            crt.anchoredPosition = new Vector2(16, -18);
            var cb = close.AddComponent<Button>();
            cb.targetGraphic = close.GetComponent<Image>();
            cb.onClick.AddListener(CloseVoicePage);
            var ct = NewText("Text", close.transform, font, 30, TextColor, TextAnchor.MiddleCenter);
            ct.text = "返回";
            Stretch((RectTransform)ct.transform);

            // 10176 专用「差分」开关（其余角色隐藏；mDiff==2 → 语音页整页 +51）
            var diffGo = SlicedButton("BtnVoiceDiff", voicePanel.transform, new Vector2(120f, 60f));
            Anchor((RectTransform)diffGo.transform,
                   new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
                   new Vector2(120f, 60f), new Vector2(-16f, -22f));
            voiceDiffBtn = diffGo.GetComponent<Button>();
            voiceDiffBtn.onClick.AddListener(ToggleVoiceDiff);
            var dl = NewText("Text", diffGo.transform, font, 26, TextColor, TextAnchor.MiddleCenter);
            dl.text = "差分";
            Stretch((RectTransform)dl.transform);
            diffGo.SetActive(false);

            // 列表：ScrollRect + 单列 22 槽（每槽 = 标签 + 播放状态）
            var viewGo = new GameObject("VoiceScroll", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            viewGo.transform.SetParent(voicePanel.transform, false);
            var vrt = (RectTransform)viewGo.transform;
            vrt.anchorMin = new Vector2(0f, 0f); vrt.anchorMax = new Vector2(1f, 1f);
            vrt.offsetMin = new Vector2(24f, 96f); vrt.offsetMax = new Vector2(-24f, -96f);
            var vimg = viewGo.GetComponent<Image>();
            vimg.color = new Color(0, 0, 0, 0f);
            voiceScroll = viewGo.GetComponent<ScrollRect>();
            voiceScroll.horizontal = false;
            voiceScroll.vertical = true;
            voiceScroll.movementType = ScrollRect.MovementType.Clamped;
            voiceScroll.scrollSensitivity = 30f;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            content.transform.SetParent(viewGo.transform, false);
            voiceListRoot = (RectTransform)content.transform;
            voiceListRoot.anchorMin = new Vector2(0f, 1f);
            voiceListRoot.anchorMax = new Vector2(1f, 1f);
            voiceListRoot.pivot = new Vector2(0.5f, 1f);
            voiceListRoot.anchoredPosition = Vector2.zero;
            voiceListRoot.sizeDelta = new Vector2(0f, 0f);
            var vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 6f;
            vlg.padding = new RectOffset(0, 0, 6, 6);
            vlg.childControlHeight = false;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            var vfit = content.GetComponent<ContentSizeFitter>();
            vfit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            voiceScroll.content = voiceListRoot;

            voiceHintText = NewText("Hint", voicePanel.transform, font, 26, HintColor, TextAnchor.MiddleCenter);
            Anchor((RectTransform)voiceHintText.transform,
                   new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                   new Vector2(600f, 50f), new Vector2(0f, 22f));

            voicePanel.SetActive(false);
        }

        void ToggleVoiceDiff()
        {
            voiceDiffMode = !voiceDiffMode;
            RebuildVoiceSlots();
        }

        void RebuildVoiceSlots()
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null) return;
            for (int i = voiceListRoot.childCount - 1; i >= 0; i--)
            {
                var old = voiceListRoot.GetChild(i).gameObject;
                old.SetActive(false);          // Play 模式 Destroy 延迟到帧尾，先隐藏防同帧叠层
                DestroyNow(old);
            }
            voiceSlotButtons.Clear(); voiceSlotTexts.Clear(); voiceSlotLocks.Clear();
            voicePlayingIdx = -1;
            if (voiceDiffBtn != null) voiceDiffBtn.gameObject.SetActive(SelectedId == 10176);
            voiceDiffMode = voiceDiffMode && SelectedId == 10176;

            // 稀有度（Character_C）：14..17 槽需 rare!=0 —— gallery.json 的 rarity 同源。
            int rare = 0;
            try { rare = GalleryRarityOf(SelectedId); } catch { }
            int kizuna = kizunaForTest;   // 播放器无存档：默认 0 → 18..22 全锁（冒烟用 SetKizunaForTest 覆盖）

            int unlocked = 0;
            for (int i = 0; i < 22; i++)
            {
                int n = i + 1;
                int idx = i;
                bool visible = n <= 13 || (n <= 17 ? rare != 0 : kizuna >= n - 17);
                bool locked = n >= 18 && kizuna < n - 17;
                if (!visible) locked = true;   // 14..17 N 卡不显示（原作灰显 + ???）
                if (!locked) unlocked++;
                int vid = i < tc.voicePage.Count ? tc.voicePage[i] : 0;
                if (voiceDiffMode && SelectedId == 10176) vid += 51;   // mDiff==2 差分套（+0x33）
                bool hasAudio = vid > 0 && data.ResolveVoice("se" + vid) != null;

                var rowGo = new GameObject("VoiceSlot" + n, typeof(RectTransform), typeof(Image), typeof(Button));
                rowGo.transform.SetParent(voiceListRoot, false);
                ((RectTransform)rowGo.transform).sizeDelta = new Vector2(0f, 78f);
                var rowImg = rowGo.GetComponent<Image>();
                rowImg.color = locked ? new Color(1f, 1f, 1f, 0.05f) : new Color(1f, 1f, 1f, 0.10f);
                var rowBtn = rowGo.GetComponent<Button>();
                rowBtn.targetGraphic = rowImg;
                rowBtn.interactable = !locked && hasAudio;
                rowBtn.onClick.AddListener(() => PlayVoiceSlot(idx));

                var num = NewText("Num", rowGo.transform, font, 26, locked ? HintColor : TextColor, TextAnchor.MiddleLeft);
                num.text = n.ToString("D2");
                Anchor((RectTransform)num.transform,
                       new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                       new Vector2(60f, 50f), new Vector2(18f, 0f));

                var label = NewText("Label", rowGo.transform, font, 30, locked ? HintColor : TextColor, TextAnchor.MiddleLeft);
                label.text = voiceLabels.TryGetValue(10601 + i, out var lb) ? lb : ("语音 " + n);
                Anchor((RectTransform)label.transform,
                       new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0f, 0.5f),
                       new Vector2(-340f, 50f), new Vector2(84f, 0f));
                label.alignment = TextAnchor.MiddleLeft;

                var state = NewText("State", rowGo.transform, font, 24,
                                    locked ? HintColor : (hasAudio ? TextColor : HintColor), TextAnchor.MiddleRight);
                state.text = locked
                    ? (n >= 18 ? string.Format(voiceKizunaHint, n - 17) : "未解锁")
                    : (hasAudio ? "▶" : "缺音频");
                Anchor((RectTransform)state.transform,
                       new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                       new Vector2(320f, 50f), new Vector2(-20f, 0f));

                if (locked)
                {
                    var lk = UiIcon("Lock", rowGo.transform, "gallery/ui/lock_icon.png", new Vector2(28f, 33f));
                    Anchor((RectTransform)lk.transform,
                           new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                           new Vector2(28f, 33f), new Vector2(-150f, 0f));
                    voiceSlotLocks.Add(lk);
                }
                voiceSlotButtons.Add(rowBtn);
                voiceSlotTexts.Add(state);
            }
            VoiceUnlockedCount = unlocked;
            if (voiceHintText != null)
                voiceHintText.text = $"共 22 条 · 已解锁 {unlocked} · 羁绊 {kizuna}/5（{voiceKizunaHint.Replace("{0}", "N")}）";
        }

        int GalleryRarityOf(int cid)
        {
            var g = grid;
            return g != null ? g.RarityOf(cid) : 0;
        }

        /// <summary>冒烟驱动：设置羁绊值并刷新语音页（0..5）。</summary>
        public void SetKizunaForTest(int kizuna)
        {
            kizunaForTest = Mathf.Clamp(kizuna, 0, 5);
            if (VoicePageVisible) RebuildVoiceSlots();
        }
        int kizunaForTest;

        public void PlayVoiceSlot(int idx)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || idx < 0 || idx >= tc.voicePage.Count) return;
            int n = idx + 1;
            int kizuna = kizunaForTest;
            if (n >= 18 && kizuna < n - 17) return;
            int vid = tc.voicePage[idx];
            if (voiceDiffMode && SelectedId == 10176) vid += 51;
            var sys = boot != null ? boot.Audio : null;
            string name = "se" + vid;
            string rel = data.ResolveVoice(name);
            voicePlayingIdx = idx;          // 先记播放槽（edit-mode 无 Audio 也保留观测值）
            lastVoiceRel = rel ?? "";
            if (rel == null || sys == null) { Debug.Log($"[TKFM] [voice] {name} 无音频"); return; }
            sys.StopVoiceBox();
            sys.PlayVoice(name);
        }

        // 语音播放态刷新（只做 UI 高亮；真实播放由 AudioSys 异步装载）
        void TickVoicePlayback()
        {
            if (!VoicePageVisible || voicePlayingIdx < 0) return;
            // AudioSys 无 IsVoicePlaying 公开接口；以固定 0.5s 后清高亮避免残留
            // （原作 VoiceObj 只有按下态，没有"正在播"常亮；这里保持简单）
        }

        // ================================================================ 几何常量（语音入口钮）
        const float VoiceBtnW = 116f, VoiceBtnH = 70f;
        const float VoiceBtnY = -140f;         // 束身衣 y=-54 之下
    }
}
