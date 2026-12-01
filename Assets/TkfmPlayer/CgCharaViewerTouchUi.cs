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
//   · **【2026-12-01 用户要求】取消全部显隐门槛**：游戏原本 n=14..17 需 rare!=0、
//     n=18..22 需 kizuna >= n-17（未解锁灰显 alpha=0.392 + 10410 文案）；播放器没有羁绊
//     存档 → 18..22 恒锁死，实机反馈"看不到也点不到"。现在 22 槽恒显、恒可点，
//     本地缺音频的槽点下去只记日志（播放图标压暗作提示）。
//   · 点播只调 AudioSys.PlaySound，**没有台词文本**（原作就这么设计的，不要硬加）；
//   · 10176 的 mDiff==2 差分套（+51）本页用「差分」开关暴露，其余角色无此套。
//
// 三、与旧实现的关系
//   2026-11-22 那版（分区→Act_NN 推断 + (charID-9001)*1000 号段 + 随机表情）已被本文件
//   整体替换。旧版三处硬伤（语音号段错、池划分错、随机/连点混用）在
//   work/out/触摸系统逆向_2026-11-29.md §八 有逐条说明。
using System;
using System.Collections;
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
        JObject touchRoot;                                  // 原始 JSON（标签）
        readonly Dictionary<int, TouchChar> touchChars = new Dictionary<int, TouchChar>();
        readonly Dictionary<int, string> voiceLabels = new Dictionary<int, string>();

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
        // 动画过渡观测（2026-11-30「强行回正」修复的回归钩子）：act 入场混合时长、
        // 排队 idle 的混合时长、本次是否真的排了 idle（ani 解析不到就不排）。
        float lastAnimMix = -1f;
        float lastIdleMix = -1f;
        bool lastIdleQueued;
        // 台词气泡显示开关（= 游戏 BtnTalk / UpdateTalkIcon @0x21E3A6C 的 GConfig.e52）
        bool talkVisible = true;
        Image talkToggleIcon;
        readonly Dictionary<string, Sprite> uiSpriteBorderCache = new Dictionary<string, Sprite>();

        // ---- 语音页
        GameObject voicePanel;                 // 弹窗根（voice 页）
        RectTransform voiceListRoot;
        ScrollRect voiceScroll;
        readonly List<Button> voiceSlotButtons = new List<Button>();
        readonly List<Text> voiceSlotTexts = new List<Text>();
        Button voiceDiffBtn;                   // 10176 差分套开关（其余角色隐藏）
        bool voiceDiffMode;                    // mDiff==2 等价（10176 的 +51 套）
        int voicePlayingIdx = -1;
        // 语音包预载（消除首次点击的整包解码卡顿）
        readonly Queue<string> voicePreloadQ = new Queue<string>();      // bundle 包名
        readonly Queue<string> voiceWarmQ = new Queue<string>();         // 散文件语音名（se<id>）
        readonly HashSet<string> voicePreloadSeen = new HashSet<string>();
        Coroutine voicePreloadPump;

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
                // kizunaHint（CommonStr 10410「羁绊等级{0}时开放」）自 2026-12-01 起不再使用：
                // 语音页取消羁绊锁，22 槽恒显恒可点（见 RebuildVoiceSlots 注释）。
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
        // ---- 2026-11-30 UI 真素材 / 过渡手感 的回归钩子（冒烟断言用）
        /// <summary>台词气泡是否显示（BtnTalk 开关 + 有台词）。</summary>
        public bool TalkBubbleVisible => touchBubble != null && touchBubble.activeSelf && talkVisible;
        /// <summary>台词气泡用的素材 key（"talk_bubble" = 游戏 UIBak_048；空 = 素材缺失）。</summary>
        public string TalkBubbleSpriteKey { get; private set; } = "";
        /// <summary>BtnTalk 开关当前状态（true = 显示台词）。</summary>
        public bool TalkToggleOn => talkVisible;
        /// <summary>语音入口钮用的素材 key（"btn_voice" = 游戏 UIbtn_032）。</summary>
        public string VoiceButtonSpriteKey { get; private set; } = "";
        /// <summary>语音页卡片素材 key（"dlg_panel" = UIBak_045）。</summary>
        public string VoicePanelSpriteKey { get; private set; } = "";
        /// <summary>台词气泡画布矩形（锚点顶中、y 向上；冒烟对游戏真值 463.8×h @ y=-202.4）。</summary>
        public Rect TalkBubbleRect => touchBubble != null ? ((RectTransform)touchBubble.transform).rect : default;
        public Vector2 TalkBubbleAnchoredPos => touchBubble != null
            ? ((RectTransform)touchBubble.transform).anchoredPosition : Vector2.zero;
        /// <summary>本句 act 入场的混合时长（Spine TrackEntry.MixDuration；<0 = 未播动作）。</summary>
        public float LastAnimMix => lastAnimMix;
        /// <summary>排队待机动画的混合时长（0 就是"硬切回正"；真值是骨架 defaultMix）。</summary>
        public float LastIdleMix => lastIdleMix;
        public bool LastIdleQueued => lastIdleQueued;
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

        // ================================================================ 语音包预载（首点不卡）
        /* 实机「单角色首次点击卡一下」的根因：设备端音频走 bundle 名表条目
         *   rel = "soundXXXXXX_jp_assets_all_<hash>.bundle/se<voiceID>_jp"
         * CgAudioSys.LoadClipFromBundle 在**调用当帧**同步做 File.ReadAllBytes(≈4.4MB)
         * + AssetBundle.LoadFromMemory + LoadAllAssets<AudioClip>()（整包约 46 条解码，
         * 实测 183~914ms）→ 点下去先冻一帧才出声。
         * 这里在角色装载完成时把本角色触摸/语音页会用到的包异步预载进 bundleClipCache，
         * 首次点击退化成纯字典命中（零 IO、零解码）。
         * 同一角色 22 条语音恒在同一个 sound 包（work/out/touch/voice_index.json 全量统计：
         * 200/200 图鉴角色 = 1 包），所以通常只排 1 个包。 */
        void PrefetchTouchVoice()
        {
            if (IsHeadless || boot?.Audio == null || data == null) return;
            var tc = TouchCharOf(SelectedId);
            if (tc == null) return;
            var names = new List<string>();
            // 只预热「点击会播的那几条」= 触摸池（0/1/2/100）。语音页 22 条不预热：
            // 那一页要玩家自己点开、点播也不是瞬发场景，32 条 clip 全驻留不值当。
            foreach (var kv in tc.pools)
                foreach (var g in kv.Value)
                    foreach (var l in g.lines)
                        if (l.voice > 0) names.Add("se" + l.voice);

            var bundles = new List<string>();
            foreach (var nm in names)
            {
                string rel = data.ResolveVoice(nm);
                int bi = rel != null ? rel.IndexOf(".bundle/", StringComparison.Ordinal) : -1;
                if (bi >= 0) AddBundleOf(rel, bundles);                 // 设备整包
                else if (!string.IsNullOrEmpty(rel) && !voicePreloadSeen.Contains("clip:" + nm))
                {
                    voicePreloadSeen.Add("clip:" + nm);                 // 散文件（PC / APK 载荷）
                    voiceWarmQ.Enqueue(nm);
                }
            }
            foreach (var b in bundles) if (voicePreloadSeen.Add(b)) voicePreloadQ.Enqueue(b);
            if (voicePreloadPump == null && (voicePreloadQ.Count > 0 || voiceWarmQ.Count > 0))
                voicePreloadPump = StartCoroutine(PumpVoicePreload());
        }

        static void AddBundleOf(string rel, List<string> into)
        {
            if (string.IsNullOrEmpty(rel)) return;
            int i = rel.IndexOf(".bundle/", StringComparison.Ordinal);
            if (i < 0) return;                       // PC 散文件：单条 mp3 装载本来就快，不预载
            string b = rel.Substring(0, i + 7);      // 含 ".bundle"
            if (!into.Contains(b)) into.Add(b);
        }

        IEnumerator PumpVoicePreload()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 散文件优先、一帧一条：UnityWebRequest + mp3 解码的主线程成本分摊到多帧，
            // 且这是玩家刚进页、还没点的时候（比点下去再冻一帧好）。
            int warmed = 0;
            while (voiceWarmQ.Count > 0)
            {
                if (boot == null || boot.Audio == null) break;
                boot.Audio.WarmVoice(voiceWarmQ.Dequeue());
                warmed++;
                yield return null;
            }
            int packs = 0;
            while (voicePreloadQ.Count > 0)
            {
                string b = voicePreloadQ.Dequeue();
                if (boot == null || boot.Audio == null) break;
                if (boot.Audio.IsBundleLoaded(b)) continue;
                yield return boot.Audio.PreloadBundleAsync(b);
                packs++;
            }
            if (warmed > 0 || packs > 0)
                Debug.Log($"[TKFM] [touch] 语音预热 散文件 {warmed} 条 / 整包 {packs} 个，{sw.ElapsedMilliseconds}ms");
            voicePreloadPump = null;
        }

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
                    lastAnimMix = e != null ? e.MixDuration : -1f;
                }
                /* 【2026-11-30 修「触摸后强行回正、看起来卡」】
                 * 旧实现给排队 idle 写死 MixDuration = 0 → AVG_Hit 播完的下一帧直接把骨架
                 * 硬切到 AVG_Idle 第 0 帧（一次跳变，观感是"被强行摆正"）。真值 NextInteract
                 * @0x244AD10 只调 PlayIdle(idleID, add:true) → PlayIdle @0x2861154 是
                 * Spine.AnimationState.AddAnimation(0, name, loop:true, delay:0)，**不写 MixDuration**
                 * → 走 AnimationStateData.GetMix（= 骨架资产 defaultMix，实测 0.2s 的交叉淡入）。
                 * 所以这里同样不碰 MixDuration，让 spine 用默认混合；另外真值的 idle 只在
                 * aniID != "None" 的分支里跟着 PlayAni 一起排队（NextInteract 的 if 块），
                 * ani 解析不到时**不能**单独排队 idle —— 那会变成每次点击都把待机动画重头播。 */
                if (idleName != null && aniName != null)
                {
                    var ie = actor.SAnim.state.AddAnimation(0, idleName, true, 0);
                    if (ie != null) lastIdleMix = ie.MixDuration;
                    lastIdleQueued = true;
                }
                else lastIdleQueued = false;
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
            // 台词气泡保留（游戏 GrpTalk 只在 InteractEnd/ResetInteract 里 SetActive(false)，
            // 单句池的 mCounter 保持 -4 → 永不走 InteractEnd，气泡停在最后一句）。
            /* 【2026-11-30】不再在这里 ChangeEmo(10, 0)：真值 UI_SpineChar.InteractEnd
             * @0x244A134 只做「mSpineObjDic 里取对象 → 虚调用 → 隐两个 talkGrp →
             * mInteractCounter=-4 / mIsInteracting=0 / mCounter=0」，**没有任何表情复位**；
             * 表情只在 NextInteract 的 ChangeEmo(line.emoID) 里变。旧实现在段结束时把表情
             * 打回 0 → 脸也"啪"地弹回默认，是"强行回正"的另一半原因。 */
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

        /* ================================================================ 台词气泡
         * 真值（uis.bundle / UI_ChaInfo，work/tmp/probe_chara_ui3.py 取证）：
         *   GrpTalk/Talk：UIBak_048 九宫格（436×200，m_Border=218/128/215/71），
         *     anchor 顶中、pivot(0.5,1)、y=-340、sizeDelta=(800,0)、Vertical/HorizontalLayout
         *     padding=(L58,R30,T40,B90) + ContentSizeFitter(vertical=PreferredSize)；
         *   Talk/Text：字号 36、左上对齐、颜色 (0.31,0.29,0.44)、行距 1、宽 712（撑满内边距）。
         * 设计稿 1242×2688 → 本页 720×1600：x×0.5797 / y×0.5952（两轴不同，见主文件头注释）。
         * 2026-11-30 之前这里是自绘的深色圆角块 + 居中白字，观感与游戏完全不同（用户实机反馈）。 */
        GameObject touchBubble;
        Text touchBubbleText;
        CanvasGroup touchBubbleGroup;

        // 设计稿换算 + 气泡版式常量（全部由上面真值直接乘出来，改版式只改这里）
        const float UiSX = 720f / 1242f;                       // 0.5797
        const float UiSY = 1600f / 2688f;                      // 0.5952
        const float TalkWidth = 800f * UiSX;                   // 463.8
        const float TalkTopY = -340f * UiSY;                   // -202.4（顶边距画布中心）
        const int TalkPadL = 34, TalkPadR = 17, TalkPadT = 24, TalkPadB = 54;  // 58/30/40/90 × 换算
        const int TalkFontSize = 21;                           // 36 × UiSY
        const float TalkMinH = 200f * UiSY;                    // 119：素材设计高（九宫格上下饰件之和）
        static readonly Color TalkTextColor = new Color(0.310f, 0.294f, 0.443f, 1f);  // 真值 #4F4B71
        // 九宫格边距按设计稿缩到本页：sprite PPU=100、像素=画布单位，multiplier=1/0.5797 即
        // 上屏边距 = 设计边距 × 0.5797（218→126、215→125、71→41、128→74）。
        const float UiSliceMul = 1242f / 720f;                 // 1.725

        void EnsureTouchBubble()
        {
            if (touchBubble != null || viewerRootGo == null) return;
            touchBubble = new GameObject("Talk", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            touchBubble.transform.SetParent(viewerRootGo.transform, false);
            var rt = (RectTransform)touchBubble.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(TalkWidth, TalkMinH);
            rt.anchoredPosition = new Vector2(0f, TalkTopY);

            var img = touchBubble.GetComponent<Image>();
            var sp = LoadedSprite("talk_bubble");
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = UiSliceMul;
            }
            TalkBubbleSpriteKey = sp != null ? "talk_bubble" : "";
            img.color = Color.white;
            img.raycastTarget = false;

            // 文本按游戏内边距四边拉伸（不用 LayoutGroup：CSF 算出的高度会小于九宫格上下
            // 边距之和 —— 单行 21px 时只有 ~103px，而上下边距 41+74=115，气泡尾巴会被压扁）。
            touchBubbleText = NewText("Text", touchBubble.transform, font, TalkFontSize,
                                      TalkTextColor, TextAnchor.UpperLeft);
            touchBubbleText.lineSpacing = 1f;
            var trt = (RectTransform)touchBubbleText.transform;
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(TalkPadL, TalkPadB);
            trt.offsetMax = new Vector2(-TalkPadR, -TalkPadT);

            touchBubbleGroup = touchBubble.GetComponent<CanvasGroup>();
            touchBubbleGroup.blocksRaycasts = false;
            touchBubble.SetActive(false);
        }

        void ShowTouchBubble(string text)
        {
            EnsureTouchBubble();
            if (touchBubble == null) return;
            if (!talkVisible) return;          // BtnTalk 关掉气泡 → 只播动作/语音
            touchBubbleText.text = text;
            var rt = (RectTransform)touchBubble.transform;
            // 高度 = 文本首选高 + 内外边距，下限取素材设计高（200×0.595=119，保证九宫格
            // 上下饰件不被压扁；游戏里单行气泡的实拍高度就是 199 设计px）
            float h = Mathf.Max(TalkMinH, touchBubbleText.preferredHeight + TalkPadT + TalkPadB);
            rt.sizeDelta = new Vector2(TalkWidth, h);
            touchBubble.SetActive(true);
            touchBubbleGroup.alpha = 1f;
            LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        void HideTouchBubble()
        {
            if (touchBubble != null) touchBubble.SetActive(false);
        }

        // BtnTalk 等价（UI_ChaInfo.ClickedTalk @0x21E91E4 → UpdateTalkIcon @0x21E3A6C）：
        // 翻转「台词显示」开关 → Talk 图标换 UIicon_120/121 + 气泡父节点 SetActive。
        public void ToggleTalk()
        {
            talkVisible = !talkVisible;
            if (talkToggleIcon != null)
            {
                var sp = LoadedSprite(talkVisible ? "btn_talk" : "btn_talk_off");
                if (sp != null) { talkToggleIcon.sprite = sp; talkToggleIcon.preserveAspect = true; }
            }
            if (touchBubble != null) touchBubble.SetActive(talkVisible && !string.IsNullOrEmpty(lastText));
            Debug.Log($"[TKFM] [touch] 台词气泡 {(talkVisible ? "开" : "关")}");
        }

        // ================================================================ 语音页 / 右缘钮
        /* 右缘两个钮的真值（UI_ChaInfo 序列化）：
         *   GrpUI/TopRight/Voice：UISprite=UIbtn_032(112×74)，anchor 右中、pos(-131,794)
         *     → 本页 65×44 @ (-76, 473)。旧版是自绘深色块 + "语音"两个字（用户实机反馈要求换真素材）。
         *   GrpView/BtnTalk：底板 UIbtn_007（恒透明热区）+ Icon=UIicon_120(138×102) @ (10,6)，
         *     168×168 @ (-131,-280) → 97×100 @ (-76,-167)，图标 80×61 @ (6,4)。
         *     点击 = 台词气泡显示开关（见 ToggleTalk）。 */
        void BuildVoiceUi()
        {
            // 语音页入口（游戏右上 Voice 钮的图标）
            var go = SlicedButton("BtnVoice", viewerRootGo.transform, new Vector2(VoiceBtnW, VoiceBtnH));
            Anchor((RectTransform)go.transform,
                   new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(VoiceBtnW, VoiceBtnH), new Vector2(-SideCenterX, VoiceBtnY));
            var btn = go.GetComponent<Button>();
            btn.onClick.AddListener(OpenVoicePage);
            var icon = UiIcon("Icon", go.transform, "gallery/ui/btn_voice.png", new Vector2(VoiceBtnW, VoiceBtnH));
            Stretch((RectTransform)icon.transform);
            icon.preserveAspect = true;
            VoiceButtonSpriteKey = icon.sprite != null ? "btn_voice" : "";

            // 台词气泡开关（BtnTalk）
            var tg = SlicedButton("BtnTalk", viewerRootGo.transform, new Vector2(TalkBtnW, TalkBtnH));
            Anchor((RectTransform)tg.transform,
                   new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(TalkBtnW, TalkBtnH), new Vector2(-SideCenterX, TalkBtnY));
            var tbtn = tg.GetComponent<Button>();
            tbtn.onClick.AddListener(ToggleTalk);
            talkToggleIcon = UiIcon("Icon", tg.transform, "gallery/ui/btn_talk.png",
                                    new Vector2(TalkIconW, TalkIconH));
            var trt = (RectTransform)talkToggleIcon.transform;
            trt.anchoredPosition = new Vector2(10f * UiSX, 6f * UiSY);
            talkToggleIcon.preserveAspect = true;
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

        /* 语音页版式（UI_ChaInfo/Voice 序列化真值；设计稿 1242×2688 → 本页 720×1600）：
         *   Mask       全屏 UIBak_001 × 黑 a=0.502（点击 = 关闭）
         *   Background UIBak_045（250²，m_Border=123）→ 宽撑满、高 1300×0.595=774 的圆角卡片
         *   TitleText  CommonStr 10408「声音鉴赏」，重字 72×0.595≈43，色 (0.30,0.28,0.52)
         *   Scroll View UIBak_039（软面板）+ 单列 BtnPlay（UIBak_039 底 + UIicon_031 播放图标
         *              + 标签 48×0.595≈29）；宽 1170×0.58=678、高 904×0.595=538、y=+40×0.595
         *   BtnOk      UIbtn_006（418×108 → 241×64），文案 CommonStr 11003「关闭」
         * 【2026-12-01】显隐不再按真值过滤：22 槽恒显、恒可点（游戏那套
         * n=14..17 需 rare!=0 / n=18..22 需羁绊 的规则已按用户要求取消，见 RebuildVoiceSlots）。 */
        void EnsureVoicePanel()
        {
            if (voicePanel != null || viewerRootGo == null) return;
            voicePanel = new GameObject("VoicePage", typeof(RectTransform));
            voicePanel.transform.SetParent(viewerRootGo.transform, false);
            Stretch((RectTransform)voicePanel.transform);

            // 全屏暗底 = 游戏 Mask（点击关闭；uGUI 射线只看 Graphic 是否 raycastTarget）
            var mask = Panel("Mask", voicePanel.transform, new Color(0f, 0f, 0f, 0.502f));
            Stretch((RectTransform)mask.transform);
            var maskBtn = mask.AddComponent<Button>();
            maskBtn.targetGraphic = mask.GetComponent<Image>();
            maskBtn.transition = Selectable.Transition.None;
            maskBtn.onClick.AddListener(CloseVoicePage);

            // 圆角卡片（UIBak_045 九宫格；真值边距 123 按 0.5797 缩到 71）
            var card = new GameObject("Background", typeof(RectTransform), typeof(Image));
            card.transform.SetParent(voicePanel.transform, false);
            var crt = (RectTransform)card.transform;
            crt.anchorMin = crt.anchorMax = new Vector2(0.5f, 0.5f);
            crt.pivot = new Vector2(0.5f, 0.5f);
            crt.sizeDelta = new Vector2(ViewW, VoiceCardH);
            crt.anchoredPosition = Vector2.zero;
            var cimg = card.GetComponent<Image>();
            cimg.sprite = SlicedSprite("dlg_panel", new Vector4(123, 123, 123, 123));
            cimg.type = Image.Type.Sliced;
            cimg.pixelsPerUnitMultiplier = UiSliceMul;
            cimg.color = Color.white;
            // 卡片必须吃射线：否则点卡片空白处会穿透到全屏 Mask（= 关页），而游戏里点卡片
            // 是无效区（真值 Background 的 UISprite.m_RaycastTarget = 1）。
            cimg.raycastTarget = true;
            VoicePanelSpriteKey = cimg.sprite != null ? "dlg_panel" : "";

            var title = NewText("TitleText", card.transform, LoadHeavyFont(), 43,
                                new Color(0.30f, 0.28f, 0.52f, 1f), TextAnchor.MiddleCenter);
            title.text = "声音鉴赏";        // CommonStr 10408（sc）
            Anchor((RectTransform)title.transform,
                   new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f),
                   new Vector2(360f, 65f), new Vector2(0f, -51f));

            // 10176 专用「差分」开关（其余角色隐藏；mDiff==2 → 语音页整页 +51）
            var diffGo = SlicedButton("BtnVoiceDiff", card.transform, new Vector2(120f, 60f));
            Anchor((RectTransform)diffGo.transform,
                   new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
                   new Vector2(120f, 60f), new Vector2(-16f, -18f));
            voiceDiffBtn = diffGo.GetComponent<Button>();
            voiceDiffBtn.onClick.AddListener(ToggleVoiceDiff);
            var dl = NewText("Text", diffGo.transform, font, 26, TextColor, TextAnchor.MiddleCenter);
            dl.text = "差分";
            Stretch((RectTransform)dl.transform);
            diffGo.SetActive(false);

            // 列表（游戏 Scroll View：软面板底 + 单列按钮）
            var viewGo = new GameObject("Scroll View", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            viewGo.transform.SetParent(card.transform, false);
            var vrt = (RectTransform)viewGo.transform;
            vrt.anchorMin = vrt.anchorMax = new Vector2(0.5f, 0.5f);
            vrt.pivot = new Vector2(0.5f, 0.5f);
            vrt.sizeDelta = new Vector2(678f, 538f);
            vrt.anchoredPosition = new Vector2(0f, 24f);
            var vimg = viewGo.GetComponent<Image>();
            vimg.sprite = LoadedSprite("dlg_soft");
            if (vimg.sprite != null) { vimg.type = Image.Type.Sliced; vimg.pixelsPerUnitMultiplier = UiSliceMul; }
            voiceScroll = viewGo.GetComponent<ScrollRect>();
            voiceScroll.horizontal = false;
            voiceScroll.vertical = true;
            voiceScroll.movementType = ScrollRect.MovementType.Clamped;
            voiceScroll.scrollSensitivity = 30f;

            // Viewport 铺满 + 透明 raycast Image（滑动命中面，见 CgCharaGridUi 同款踩坑）
            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            viewport.transform.SetParent(viewGo.transform, false);
            Stretch((RectTransform)viewport.transform);
            var vpImg = viewport.GetComponent<Image>();
            vpImg.color = new Color(1f, 1f, 1f, 0.002f);
            viewport.GetComponent<Mask>().showMaskGraphic = false;
            voiceScroll.viewport = (RectTransform)viewport.transform;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            content.transform.SetParent(viewport.transform, false);
            voiceListRoot = (RectTransform)content.transform;
            voiceListRoot.anchorMin = new Vector2(0f, 1f);
            voiceListRoot.anchorMax = new Vector2(1f, 1f);
            voiceListRoot.pivot = new Vector2(0.5f, 1f);
            voiceListRoot.anchoredPosition = Vector2.zero;
            voiceListRoot.sizeDelta = new Vector2(0f, 0f);
            var vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 6f;
            vlg.padding = new RectOffset(VoiceRowPadX, VoiceRowPadX, 8, 8);
            vlg.childControlHeight = false;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            var vfit = content.GetComponent<ContentSizeFitter>();
            vfit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            voiceScroll.content = voiceListRoot;

            // 关闭（游戏 BtnOk：UIbtn_006 + CommonStr 11003）
            var ok = new GameObject("BtnOk", typeof(RectTransform), typeof(Image), typeof(Button));
            ok.transform.SetParent(card.transform, false);
            var ort = (RectTransform)ok.transform;
            ort.anchorMin = ort.anchorMax = new Vector2(0.5f, 0f);
            ort.pivot = new Vector2(0.5f, 0.5f);
            ort.sizeDelta = new Vector2(241f, 64f);
            ort.anchoredPosition = new Vector2(0f, 82f);
            var oimg = ok.GetComponent<Image>();
            oimg.sprite = LoadedSprite("dlg_btn_ok");
            if (oimg.sprite != null) oimg.type = Image.Type.Sliced;
            var obtn = ok.GetComponent<Button>();
            obtn.targetGraphic = oimg;
            obtn.onClick.AddListener(CloseVoicePage);
            var otext = NewText("Text", ok.transform, LoadHeavyFont(), 29,
                                new Color(0.19f, 0.19f, 0.19f, 1f), TextAnchor.MiddleCenter);
            otext.text = "关闭";            // CommonStr 11003（sc）
            Stretch((RectTransform)otext.transform);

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
            voiceSlotButtons.Clear(); voiceSlotTexts.Clear();
            voicePlayingIdx = -1;
            if (voiceDiffBtn != null) voiceDiffBtn.gameObject.SetActive(SelectedId == 10176);
            voiceDiffMode = voiceDiffMode && SelectedId == 10176;

            /* 【2026-12-01 用户要求：去掉羁绊锁，22 槽默认全部显示、全部可点】
             * 旧实现照抄游戏的三条显隐规则（14..17 需 rare!=0；18..22 需 kizuna >= n-17，
             * 不足则灰显 alpha=0.392 + CommonStr 10410 文案）。播放器没有存档，kizuna 恒 0 →
             * 18..22 永远锁死，玩家看不到也点不到（实机反馈）。
             * 现在：22 槽无条件生成、满不透明、Button 恒 interactable —— 本地缺音频的那几条
             * 点下去只记日志（PlayVoiceSlot 的 rel==null 分支），不再是不可点。
             * 数据真值不变（voicePage 仍是 22 个 voiceID），只是不再按稀有度/羁绊过滤。 */
            int unlocked = 0;
            for (int i = 0; i < 22; i++)
            {
                int n = i + 1;
                int idx = i;
                int vid = i < tc.voicePage.Count ? tc.voicePage[i] : 0;
                if (voiceDiffMode && SelectedId == 10176) vid += 51;   // mDiff==2 差分套（+0x33）
                bool hasAudio = vid > 0 && data.ResolveVoice("se" + vid) != null;
                unlocked++;

                var rowGo = new GameObject("VoiceSlot" + n, typeof(RectTransform), typeof(Image), typeof(Button));
                rowGo.transform.SetParent(voiceListRoot, false);
                ((RectTransform)rowGo.transform).sizeDelta = new Vector2(0f, VoiceRowH);
                var rowImg = rowGo.GetComponent<Image>();
                var rowSp = GradientSprite("dlg_soft", VoiceRowGradLeft, VoiceRowGradRight,
                                           new Vector4(23, 23, 23, 23));
                if (rowSp != null) { rowImg.sprite = rowSp; rowImg.type = Image.Type.Sliced; rowImg.pixelsPerUnitMultiplier = UiSliceMul; }
                rowImg.color = Color.white;                     // 无锁：不再有 0.392 未解锁态
                var rowBtn = rowGo.GetComponent<Button>();
                rowBtn.targetGraphic = rowImg;
                rowBtn.transition = Selectable.Transition.None;
                rowBtn.interactable = true;                     // 全部可点（缺音频 = 点了静默）
                rowBtn.onClick.AddListener(() => PlayVoiceSlot(idx));

                var pi = UiIcon("Icon", rowGo.transform, "gallery/ui/voice_play.png", new Vector2(40f, 40f));
                Anchor((RectTransform)pi.transform,
                       new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                       new Vector2(40f, 40f), new Vector2(16f, 0f));
                pi.preserveAspect = true;
                // 缺音频的槽：播放图标压暗（只作提示，不影响点击）
                if (!hasAudio) pi.color = new Color(1f, 1f, 1f, 0.45f);

                var label = NewText("Text", rowGo.transform, font, 29, Color.white, TextAnchor.MiddleLeft);
                label.text = voiceLabels.TryGetValue(10601 + i, out var lb) ? lb : ("语音 " + n);
                Anchor((RectTransform)label.transform,
                       new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0f, 0.5f),
                       new Vector2(-96f, 48f), new Vector2(66f, 0f));
                label.alignment = TextAnchor.MiddleLeft;

                voiceSlotButtons.Add(rowBtn);
                voiceSlotTexts.Add(label);
            }
            VoiceUnlockedCount = unlocked;
        }

        /// <summary>冒烟驱动：设置羁绊值并刷新语音页（0..5）。
        /// 【2026-12-01】羁绊锁已取消 —— 这里保留入口只为回归断言「改羁绊值不影响任何槽的
        /// 显隐/可点」，不再是解锁手段。</summary>
        public void SetKizunaForTest(int kizuna)
        {
            kizunaForTest = Mathf.Clamp(kizuna, 0, 5);
            if (VoicePageVisible) RebuildVoiceSlots();
        }
        int kizunaForTest;
        /// <summary>当前羁绊档（0..5）。2026-12-01 起只作观测值，不影响语音页显隐（无锁）。</summary>
        public int KizunaForTest => kizunaForTest;

        /// <summary>第 idx 槽是否可点（冒烟断言：22 槽恒 true）。</summary>
        public bool VoiceSlotInteractable(int idx)
            => idx >= 0 && idx < voiceSlotButtons.Count && voiceSlotButtons[idx].interactable;

        public void PlayVoiceSlot(int idx)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || idx < 0 || idx >= tc.voicePage.Count) return;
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

        // ================================================================ 几何常量（游戏真值 × 换算）
        // 右缘钮：语言页入口 = UI_ChaInfo/TopRight/Voice（112×74 @ -131,794）
        const float VoiceBtnW = 65f, VoiceBtnH = 44f;      // 112×0.5797 / 74×0.5952
        const float VoiceBtnY = 473f;                      // 794×0.5952（衣架组之上）
        // 台词气泡开关 = GrpView/BtnTalk（168×168 @ -131,-280；Icon 138×102 @ 10,6）
        const float TalkBtnW = 97f, TalkBtnH = 100f;
        const float TalkBtnY = -167f;                      // -280×0.5952
        const float TalkIconW = 80f, TalkIconH = 61f;      // 138×0.5797 / 102×0.5952
        // 语音页卡片 = Voice/Background（宽撑满 × 高 1300）、行高 120→71、左右内边距 31
        const float VoiceCardH = 774f;                     // 1300×0.5952
        const float VoiceRowH = 71f;                       // BtnPlay 120×0.5952
        const int VoiceRowPadX = 31;                       // (1170-1060)/2×0.5797
        // VOICE_UNUSED_ALPHA=0.392（未解锁行的灰显）随羁绊锁一起删除（2026-12-01）。
        // 语音行渐变（BtnPlay 的 UIEffect.GradientColor 真值：左深紫 → 右亮紫，横向）
        static readonly Color VoiceRowGradLeft = new Color(0.173f, 0.102f, 0.263f, 1f);
        static readonly Color VoiceRowGradRight = new Color(0.376f, 0.318f, 0.678f, 1f);

        /// <summary>同一张已导出 PNG 按指定九宫格边距再切一个 Sprite（游戏真值边距 ≠ ui.json
        /// 里给对话框调过的边距时用；按 key+边距缓存，避免重复建纹理）。</summary>
        Sprite SlicedSprite(string key, Vector4 border)
        {
            string ck = key + "@" + border;
            if (uiSpriteBorderCache.TryGetValue(ck, out var cached) && cached != null) return cached;
            var tex = LoadTex("gallery/ui/" + key + ".png");
            if (tex == null) return null;
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height),
                                   new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            uiSpriteBorderCache[ck] = sp;
            return sp;
        }

        /* 语音页行底 = UIBak_039 + UIEffect.GradientColor（真值：ColorLeft 深紫
         * (0.173,0.102,0.263) → ColorRight (0.376,0.318,0.678) 横向渐变）。
         * uGUI 的 Image 没有渐变能力，这里把渐变**烘进贴图**（保留原图 alpha 形状与九宫格
         * 边距）：白色素材 × 渐变 = 游戏里那道深紫到亮紫的横条，白字才看得见。
         * 只烘一次并按 key+双色缓存（每行共用同一张 Sprite）。 */
        Sprite GradientSprite(string key, Color left, Color right, Vector4 border)
        {
            string ck = "grad:" + key + ":" + ColorUtility.ToHtmlStringRGBA(left)
                        + ColorUtility.ToHtmlStringRGBA(right) + "@" + border;
            if (uiSpriteBorderCache.TryGetValue(ck, out var cached) && cached != null) return cached;
            var src = LoadTex("gallery/ui/" + key + ".png");
            if (src == null) return null;
            int w = src.width, h = src.height;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var px = src.GetPixels();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = Color.Lerp(left, right, (x + 0.5f) / w);
                    c.a = px[y * w + x].a;          // 形状完全沿用原图 alpha
                    px[y * w + x] = c;
                }
            tex.SetPixels(px);
            tex.Apply(false, false);
            var sp = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f, 0,
                                   SpriteMeshType.FullRect, border);
            uiSpriteBorderCache[ck] = sp;
            return sp;
        }
    }
}
