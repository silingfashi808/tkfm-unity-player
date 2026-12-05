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
//   · 破衣：命中组的**首行** isBreakCloth=1 才进 UI_Home.ClickMainPic 的连点逻辑 —— 3 秒窗口，
//     每次命中 +1，达到 5 的倍数时 SetSkin(clamp(基础暴露度 + count/5, 1, 3))。
//     双人块全部行 brk=0（2026-12-03 全量核对）⇒ 双人模式没有破衣。
//   · 待机：UI_Home/UI_ChaInfo.OnInteractEnd 真值 = (0, 180) → 闲置 **180 s** 播 touchID=100；
//     交互命中后 counter=-4 冷却。12020/10176 没有 100 组，永远不播待机。
//   · 胜负台词（98/99）只在战斗结算播，本页作为"全触摸台词"调试入口保留数据，不参与点击。
//
// 二、语音页（UI_ChaInfo.OpenVoicePage / InitVoiceObjList / ClickedVoiceObj）
//   · 单人：22 个槽 = n=1..22，标签全角色共用（CommonStr 10601+i）；
//   · **【2026-12-01 用户要求】取消全部显隐门槛**：游戏原本 n=14..17 需 rare!=0、
//     n=18..22 需 kizuna >= n-17（未解锁灰显 alpha=0.392 + 10410 文案）；播放器没有羁绊
//     存档 → 18..22 恒锁死，实机反馈"看不到也点不到"。现在 22 槽恒显、恒可点，
//     本地缺音频的槽点下去只记日志（播放图标压暗作提示）。
//   · 点播只调 AudioSys.PlaySound，**没有台词文本**（原作就这么设计的，不要硬加）；
//   · 10176 的 mDiff==2 差分套（+51）本页用「差分」开关暴露，其余角色无此套。
//   · **双人 / 合并怪（touch.json twins==1）没有 22 槽页**（2026-12-03 逆向：UI_ChaInfo 只吃
//     TPlayerChar，组合 id 不是玩家角色、游戏里根本没有双人语音页）。双人页改成「触摸组」：
//     分区 → 组（=一次点击，GetInteractData 随机单位）→ 句（talker 名字 + 台词 + 该句 se）；
//     组头行可整组顺序播（音长 + 0.5 s，与 NextInteract 的单句口径一致）。
//
// 三、与旧实现的关系
//   2026-11-22 那版（分区→Act_NN 推断 + (charID-9001)*1000 号段 + 随机表情）已被本文件
//   整体替换。旧版三处硬伤（语音号段错、池划分错、随机/连点混用）在
//   work/out/触摸系统逆向_2026-11-29.md §八 有逐条说明。
//   2026-12-03 双人逆向（work/out/双人模式全量逆向_2026-12-03.md）后：pools 已按 prefab
//   真实分区保留 3..97（12020 24 池 / 12017 0..7 / 12014 0..6 / 10133 等 6~9 区角色），
//   zone>=3 回退 pool 0 只作为"prefab 有分区但表里没行"的兜底。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Spine;
using Spine.Unity;
using UnityEngine;
using UnityEngine.UI;
// 文件里同时 using System，Random 会二义（CS0104）；破衣演出用 UnityEngine.Random（确定性无关，仅随机抽参）。
using Random = UnityEngine.Random;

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
        /* 待机超时阈值：**两档，不是一个 180**（2026-12-04 逐指令复核，纠正 12-03 的口径）。
         * ① 页面刚显示：UI_ChaInfo.OnShow @0x21ED61C → SetGobjActive(true,false)
         *    @0x21E8AD4-ADC 读 **0xBE2068**（double 对 = (0.0, **5.0**)）→ mInteractCounter=0 /
         *    mInteractWaitTime=5 → **5 秒**后 PlayDefaultInteract。
         *    （UI_Home 没有这个 5 s；它的 mInteractCounter/mInteractWaitTime 是托管字段零初值，
         *      进主页首帧就会命中 CheckTimeOut(0) 立即播一次。）
         * ② 一次交互结束：UI_Home.OnInteractEnd @0x232577C（unconditional）/
         *    UI_ChaInfo.OnInteractEnd @0x21E9D3C（仅当角色 GameObject 已隐藏）读 **0xBE2060**
         *    （= (0.0, 180.0)）→ **180 秒**后才下一次待机；期间点一下又会被调用方置 -4。
         * 旧实现只抄了 180，于是进页面第一次待机要等 184 s（4 s 冷却 + 180），实机观感"永远不出"。
         * 冒烟可用 SetIdleEnabledForTest 关掉。 */
        const float TouchIdleShowWaitSec = 5f;      // UI_ChaInfo.SetGobjActive true（0xBE2068）
        const float TouchIdleEndWaitSec = 180f;     // OnInteractEnd（0xBE2060）
        // 破衣：UI_Home.ClickMainPic 真值 —— 3 秒窗口内每 5 次 +1 档，clamp 1..3。
        const int BreakClothPerLevel = 5;
        /* 台词气泡收尾计时（UI_SpineChar.NextInteract @0x244af00 的真值常量）：
         *   · 本句有语音/有动作 → mCountEnd = 0.5 s（0x3f000000），等最后一条播完再计时；
         *   · 两者都没有       → mCounter = 0 / mCountEnd = 3.0（常量池 0xbe1b30 的 double 对）；
         * 到点走 NextInteract，末句进 InteractEnd → 那里把 mSingleTalkGrp/mMultiTalkGrp
         * SetActive(false)，气泡就自动收掉了（0x244a1b8-0x244a1d4）。 */
        const float TouchLineTailSec = 0.5f;
        const float TouchLineNoMediaSec = 3f;

        // ---- 触摸数据（touch.json）
        class TouchLine
        {
            public string text;          // 简中台词（缺则 null）
            public string textJp;
            public int voice;            // voiceID（0 = 无语音）
            public int ani, idle, emo, brk;
            public int actor, talker;    // 双人路由真值（单人时 == 角色 id）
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
        float lineTimer = -1f;                 // 媒体估计剩余（<0 = 不自动推进）
        bool lineWaitingVoice;                 // 本句语音还没播完（完播检测）
        bool lineTailStarted;                  // 已进入 0.5 s 收尾（避免重复加尾）
        int nowTouchID = -1;
        // 连点（破衣）
        int breakClickCount;
        float breakWindowStart;
        int breakBaseDiff;                     // 本轮破衣起点（装载时当前暴露度）
        // 待机
        float idleCounter = -TouchIdleCooldownSec;
        float idleWait = TouchIdleShowWaitSec;   // 当前档位：显示=5 s / 交互结束=180 s
        bool idleEnabled = true;
        // 观测钩子
        string lastReactAnimation = "";
        int lastReactZone = -1;
        int lastEmoApplied = -1;               // 最近一次表情落到的 npcID（双人路由断言）
        string lastVoiceRel = "";
        string lastText = "";
        int touchHitCount;                     // 最近一段窗口内的命中计数（诊断）
        double touchClock;
        // 动画过渡观测（2026-11-30「强行回正」修复的回归钩子）：act 入场混合时长、
        // 排队 idle 的混合时长、本次是否真的排了 idle（ani 解析不到就不排）。
        float lastAnimMix = -1f;
        float lastIdleMix = -1f;
        bool lastIdleQueued;
        float lastIdleDelay;                   // 双人：回待机相对动作结束的延后（秒，0 = 立即）
        string lastHitSfx = "";                // 兜底受击音效（PlayBaseHit 播的 SFX 名；"" = 没播/缺音频）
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
        // 选中态视觉（2026-12-01 用户反馈 #3「强化选中单个语音的视觉显示效果」）：
        // 逐槽记 底图/播放图标/左侧强调条/是否有音频，高亮时统一切换（见 ApplyVoiceSlotHighlight）。
        readonly List<Image> voiceSlotBgs = new List<Image>();
        readonly List<Image> voiceSlotIcons = new List<Image>();
        readonly List<GameObject> voiceSlotAccents = new List<GameObject>();
        readonly List<bool> voiceSlotHasAudio = new List<bool>();
        /* 【2026-12-02 实机反馈 #6】点语音 → 在这条下面展开台词。
         * 数据来源：touch.json 的 pools[].lines[] 里同 voiceID 那行的 sc 台词（InteractiveStr）。
         * 语音页 22 槽按 cid*100+n 编号，只有一部分槽与触摸台词共用同一个 voiceID（全量
         * 5830 槽里 1596 槽命中，27.4%）—— 命不中就是真·无文本，显示「（无文本）」。 */
        readonly List<Text> voiceSlotDetails = new List<Text>();
        readonly List<int> voiceSlotIds = new List<int>();
        /* 【2026-12-03 #7】22 槽之后的「其他音频」行（n>=23：胜负/剧情/差分）。
         * 不放进 voiceSlot* 列表，避免改变 VoiceSlotCount/22 槽冒烟口径。 */
        class VoiceExtraRow
        {
            public Button btn;
            public Image bg, icon;
            public Text label, detail;
            public GameObject accent;
            public int n, id;
            public string category;
        }
        readonly List<VoiceExtraRow> voiceExtraRows = new List<VoiceExtraRow>();
        int voiceExtraPlaying = -1;
        int voicePagePlayableTotal;
        readonly Dictionary<int, string> voiceTextMap = new Dictionary<int, string>();
        Sprite voiceRowSpriteNormal, voiceRowSpriteActive;
        float voicePlayLeft;                   // 当前语音剩余时长（秒）；<=0 清高亮
        Button voiceDiffBtn;                   // 10176 差分套开关（其余角色隐藏）
        bool voiceDiffMode;                    // mDiff==2 等价（10176 的 +51 套）
        int voicePlayingIdx = -1;
        /* ---------------------------------------------------------------- 双人「触摸组」浏览器
         * 【2026-12-03 双人逆向】touch.json 里 twins==1 的是**组合块**（12001/12014/12017/12020/
         * 13001）：游戏里没有双人语音页（UI_ChaInfo 只吃 TPlayerChar），双人的语音/文本唯一入口
         * 就是触摸系统 —— 每次点击按 touchID 取池后**随机一组**、组内逐句（每句 talker+text+se）。
         * 所以这里的语音页按真值改成分区 → 组 → 句三层：
         *   · 组行 = 一次点击的单位（点击 = 整组顺序播，音长 + 0.5 s，与 NextInteract 同口径）；
         *   · 句行 = 该句的 se<voiceID>（点击 = 单句播 + 展开全文）；
         *   · 说话人 = GetCharName(talkerID)（SpeakerNameOf，双人一定是成员本名）。
         * 22 槽页只留给单人/可拥有角色（tc.twins==0）。 */
        class VoiceTouchGroupRow
        {
            public Button btn;
            public Image bg, icon;
            public Text label;
            public GameObject accent;
            public int touchID, gi;
            public TouchGroup group;
        }
        class VoiceTouchLineRow
        {
            public Button btn;
            public Image bg, icon;
            public Text label, detail;
            public GameObject accent;
            public TouchLine line;
            public int groupRow;
            public bool hasAudio;
        }
        readonly List<VoiceTouchGroupRow> voiceTouchGroups = new List<VoiceTouchGroupRow>();
        readonly List<VoiceTouchLineRow> voiceTouchLines = new List<VoiceTouchLineRow>();
        bool voiceIsTouchBrowser;              // 当前页 = 双人触摸组模式（冒烟/诊断）
        int voiceTouchGroupPlaying = -1;       // 当前整组播的组行
        int voiceTouchLinePlaying = -1;        // 当前单句播的句行
        List<TouchLine> voiceGroupQueue;       // 整组播放队列（只收 voice>0 的句）
        int voiceGroupQueueIdx;
        int voiceGroupQueueRow = -1;
        int voiceGroupQueueLineRow = -1;
        bool voiceGroupVoicePending;           // 当前句的语音还没播完（完播检测，同触摸 TickInteract）
        bool voiceGroupTailStarted;            // 已进入整组单句的 0.5 s 收尾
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
                                            actor = (int?)ljo["actor"] ?? 0,
                                            talker = (int?)ljo["talker"] ?? 0,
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

        /* 语音页专用：touch.json 没有的条目（非单人/敌人/未归类）也允许打开 22 槽页；
         * 不能改 TouchCharOf —— 触摸 PlayInteract 用 null 判定「该角色无触摸数据 → 受击兜底」。
         * 合成条目只有 voicePage（n=1..22），pools 为空；实际可播由 ResolveVoice 裁决。 */
        TouchChar VoiceCharOf(int cid)
        {
            var tc = TouchCharOf(cid);
            if (tc != null) return tc;
            if (cid <= 0) return null;
            var synth = new TouchChar();
            for (int n = 1; n <= 22; n++)
            {
                synth.voicePage.Add(cid * 100 + n);
                synth.voicePageOk.Add(false);
            }
            return synth;
        }

        // ================================================================ 分区
        /* 收集 prefab 真值全部 Touch_NN（Partial：双人合并 prefab 的 Touch 节点覆盖整体）。
         * 【2026-12-03 实机反馈 #4b】旧实现只收 0..2（Touch_00/01/02）；cb12020（白衣天使 露露 &
         * 护士 优璃）每个换装变体有 **8** 个 PolygonCollider2D（_0 = Touch_00..07 / _1 = 08..15 /
         * _2 = 16..23，形状相同：上/下头、屏幕、胸、罐、手套、私处、腿），全 active/enabled/
         * 非 trigger。真值 GetTouchID @0x244DF5C 把碰撞体名尾号原样返回，游戏对 3..7 没有池 →
         * PlayInteract 返回 false；用户要求"所有 spine 纹理层都是热区"，播放器做得比游戏可用：
         * 这里全收，没池的细分热区在 PlayInteract 回退 pool 0。 */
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
                if (zone < 0) continue;
                var pts = col.points;
                float a2 = 0f;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                    a2 += (pts[j].x + pts[i].x) * (pts[j].y - pts[i].y);
                touchZones.Add(new TouchZoneInfo { id = zone, col = col, area = Mathf.Abs(a2) * 0.5f });
            }
            touchZones.Sort((x, y) => x.area.CompareTo(y.area));   // 小分区优先
            touchZonesFromPrefab = touchZones.Count > 0;
        }

        /// <summary>身体细分热区（Touch_03..）：Interactive 表没有对应池时回退普通池（touchID=0）。
        /// 98/99/100 是胜利/败北/待机语义（不是 prefab 分区），不参与回退。</summary>
        static bool IsSubBodyZone(int touchID) => touchID >= 3 && touchID < 98;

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
        /// <summary>【2026-12-03 #4b】全部分区 id（升序去重）：cb12020 装载 _0 变体 = 0..7
        ///（含 Touch_03 起的身体细分热区），普通角色 = 0/1/2。</summary>
        public int[] TouchZoneIds
        {
            get
            {
                var ids = new List<int>();
                foreach (var z in touchZones) if (!ids.Contains(z.id)) ids.Add(z.id);
                ids.Sort();
                return ids.ToArray();
            }
        }

        /// <summary>【2026-12-03 #4b】某个分区实际会走哪个池：有本分区池 = zone；
        /// 细分热区（>=3）没池 = 回退 0；都没有（或整条 touch.json 无该角色）= -1（不反应 /
        /// 走 PlayBaseHit 兜底受击）。</summary>
        public int TouchZoneRoutingOf(int zone)
        {
            if (zone < 0) return -1;
            var tc = TouchCharOf(SelectedId);
            if (tc == null) return -1;
            if (tc.pools.TryGetValue(zone, out var pool) && pool.Count > 0) return zone;
            if (IsSubBodyZone(zone) && tc.pools.TryGetValue(0, out var fb) && fb.Count > 0) return 0;
            return -1;
        }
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
        /// <summary>第 idx 槽是否处于「选中高亮」（底图换亮档 + 左侧强调条；冒烟断言）。</summary>
        public bool VoiceSlotHighlighted(int idx)
        {
            if (idx < 0 || idx >= voiceSlotBgs.Count) return false;
            return idx == voicePlayingIdx
                   && voiceSlotBgs[idx].sprite == voiceRowSpriteActive
                   && idx < voiceSlotAccents.Count && voiceSlotAccents[idx].activeSelf;
        }

        /// <summary>诊断：某槽底图的九宫格实况（type / sprite.border / multiplier / rect）。</summary>
        public string VoiceSlotBgInfo(int idx)
        {
            if (idx < 0 || idx >= voiceSlotBgs.Count || voiceSlotBgs[idx] == null) return "null";
            var im = voiceSlotBgs[idx];
            var sp = im.sprite;
            string px = "?";
            if (sp != null && sp.texture != null)
            {
                try
                {
                    var t0 = sp.texture.GetPixel(0, 0);
                    var tc = sp.texture.GetPixel(sp.texture.width / 2, sp.texture.height / 2);
                    px = $"a00={t0.a:F2} ac={tc.a:F2} rgb_c={tc.r:F2}/{tc.g:F2}/{tc.b:F2}";
                }
                catch (Exception e) { px = e.GetType().Name; }
            }
            return $"type={im.type} mult={im.pixelsPerUnitMultiplier:F2} "
                   + $"border={(sp != null ? sp.border.ToString() : "null")} "
                   + $"rect={(sp != null ? sp.rect.size.ToString() : "null")} {px}";
        }
        /// <summary>最近一次表情落到的 npcID（双人路由断言：应等于该行的 actorID）。</summary>
        public int LastEmoNpc => lastEmoApplied;
        public bool VoiceDiffVisible => voiceDiffBtn != null && voiceDiffBtn.gameObject.activeSelf;
        // ---- 2026-11-30 UI 真素材 / 过渡手感 的回归钩子（冒烟断言用）
        /// <summary>台词气泡是否显示（BtnTalk 开关 + 有台词）。</summary>
        public bool TalkBubbleVisible => touchBubble != null && touchBubble.activeSelf && talkVisible;
        /// <summary>台词气泡素材 key：单人 "talk_bubble"（UIBak_048）/ 双人 "talk_bubble_name"（UIBak_048a）；
        /// 空 = 素材缺失。</summary>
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
        /// <summary>双人：动作结束后回待机的延后秒数（0 = 立即；>0 = 等另一副骨的 idle 绕回同相）。</summary>
        public float LastIdleDelay => lastIdleDelay;
        /// <summary>【2026-12-03 实机反馈 #4a】兜底受击（无 touch.json 角色点击）最近一次播的
        /// 音效名（"se133"）；"" = 没播（缺音频 / 无 Audio 系统 / edit-mode 无头）。</summary>
        public string LastHitSfx => lastHitSfx;
        /// <summary>当前角色在 touch.json 里的池大小（诊断）。</summary>
        public int TouchPoolCount(int touchID)
        {
            var tc = TouchCharOf(SelectedId);
            return tc != null && tc.pools.TryGetValue(touchID, out var l) ? l.Count : 0;
        }
        /// <summary>当前角色可播（本地有音频）的条数：单人 = 22 槽；双人 = 触摸组里的有声句。</summary>
        public int VoicePagePlayableCount
        {
            get
            {
                var tc = TouchCharOf(SelectedId);
                if (tc == null) return 0;
                if (tc.twins == 1)
                {
                    int nv = 0;
                    foreach (var pool in tc.pools.Values)
                        foreach (var g in pool)
                            foreach (var l in g.lines)
                                if (l.voice > 0 && data.ResolveVoice("se" + l.voice) != null) nv++;
                    return nv;
                }
                int n = 0;
                for (int i = 0; i < tc.voicePageOk.Count; i++) if (tc.voicePageOk[i]) n++;
                return n;
            }
        }

        // ---- 2026-12-03 #7「其他音频」只读钩子 ----
        public int VoiceExtraSlotCount => voiceExtraRows.Count;
        public int VoiceExtraPlayableCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < voiceExtraRows.Count; i++)
                    if (voiceExtraRows[i].id > 0 && data.ResolveVoice("se" + voiceExtraRows[i].id) != null) n++;
                return n;
            }
        }
        public string[] VoiceExtraCategories
        {
            get
            {
                var list = new List<string>();
                foreach (var r in voiceExtraRows)
                    if (!list.Contains(r.category)) list.Add(r.category);
                return list.ToArray();
            }
        }
        public int VoiceExtraLastPlayed => voiceExtraPlaying;
        public string VoiceExtraDetailText(int idx)
            => idx >= 0 && idx < voiceExtraRows.Count && voiceExtraRows[idx].detail != null
               && voiceExtraRows[idx].detail.gameObject.activeSelf
               ? voiceExtraRows[idx].detail.text : "";
        public float VoiceExtraHeight(int idx)
            => idx >= 0 && idx < voiceExtraRows.Count && voiceExtraRows[idx].bg != null
               ? ((RectTransform)voiceExtraRows[idx].bg.transform).sizeDelta.y : 0f;
        public int VoicePagePlayableTotal => voicePagePlayableTotal;
        public bool VoiceSlotExtraHighlighted(int idx)
            => idx >= 0 && idx < voiceExtraRows.Count && idx == voiceExtraPlaying
               && voiceExtraRows[idx].accent != null && voiceExtraRows[idx].accent.activeSelf;

        /// <summary>冒烟驱动：TouchArea 点击（与 OnPointerClick 同一条路径，含拖动抑制）。</summary>
        public void TouchAreaClickForTest(float uiX, float uiY) => HandleTouchAreaClick(uiX, uiY);

        /// <summary>冒烟驱动：按分区直接触发（不做命中测试与连点计数）。</summary>
        public void TouchReactZone(int zone)
        {
            if (IsHeadless || !SpineLoaded) return;
            PlayInteract(zone);
        }

        /// <summary>冒烟驱动：指定池里的第 gi 段（确定性复现某一行，避免随机池抖动）。
        /// 返回 false = 越界/无数据。</summary>
        public bool TouchGroupForTest(int touchID, int gi)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || !tc.pools.TryGetValue(touchID, out var pool)) return false;
            if (gi < 0 || gi >= pool.Count) return false;
            StartGroup(pool[gi], touchID);
            return true;
        }

        /// <summary>按 grp 号找该池里的组索引（冒烟定位特定台词组，避免下标硬编码）。</summary>
        public int TouchGroupIndexForTest(int touchID, int grp)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || !tc.pools.TryGetValue(touchID, out var pool)) return -1;
            for (int i = 0; i < pool.Count; i++)
                if (pool[i].grp == grp) return i;
            return -1;
        }

        /// <summary>语音页第 ordinal 个「句行」的左侧强调条宽度（应恒 5px；
        /// 锚点写错时会变成父宽+5 → 整行黄色高亮）。</summary>
        public float VoiceLineAccentWidthForTest(int ordinal)
        {
            if (voiceListRoot == null) return -1f;
            int n = 0;
            for (int i = 0; i < voiceListRoot.childCount; i++)
            {
                var c = voiceListRoot.GetChild(i);
                if (!c.name.StartsWith("VoiceTouchLine", StringComparison.Ordinal)) continue;
                if (n++ != ordinal) continue;
                var acc = c.Find("Accent");
                return acc != null ? ((RectTransform)acc).rect.width : -1f;
            }
            return -1f;
        }

        /// <summary>语音页「句行」总数（强调条宽度断言遍历用）。</summary>
        public int VoiceLineRowCountForTest()
        {
            if (voiceListRoot == null) return 0;
            int n = 0;
            for (int i = 0; i < voiceListRoot.childCount; i++)
                if (voiceListRoot.GetChild(i).name.StartsWith("VoiceTouchLine", StringComparison.Ordinal)) n++;
            return n;
        }

        /// <summary>池里第 gi 段首行的 aniID（冒烟找"彩蛋动作段"用）。</summary>
        public int TouchGroupAni(int touchID, int gi)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || !tc.pools.TryGetValue(touchID, out var pool)) return -1;
            if (gi < 0 || gi >= pool.Count || pool[gi].lines.Count == 0) return -1;
            return pool[gi].lines[0].ani;
        }

        /// <summary>某 npcID 对应的骨架（双人走副骨表，其余走主骨；冒烟与触摸共用）。</summary>
        public SkeletonAnimation SkelOfNpc(int npcID) => actors != null ? actors.SkelForActor(10, npcID) : null;

        /// <summary>指定骨架是否有该动画（彩蛋动作可用性；冒烟断言 Act_NN 只存在于部分换装）。</summary>
        public bool SpineHasAnimationOf(int npcID, string name)
            => SkelOfNpc(npcID)?.skeleton?.Data?.FindAnimation(name) != null;

        /// <summary>当前（主）骨架是否有该动画。</summary>
        public bool SpineHasAnimation(string name)
            => actor?.SAnim?.skeleton?.Data?.FindAnimation(name) != null;

        /// <summary>双人路由表里的骨架数（cb12001 应为 2：model_10034 + model_10035）。</summary>
        public int TwinsSkeletonCount => actor != null ? actor.twinSkel.Count : 0;

        /// <summary>双人某成员当前表情 id（0 = 没切过；副骨路由断言用）。</summary>
        public int TwinEmoOf(int npcID)
            => actor != null && actor.twinNowEmo.TryGetValue(npcID, out var v) ? v : 0;

        /// <summary>某副骨 track0 当前动画名（"" = 无；#6 相位对齐断言用）。</summary>
        public string TwinAnimationOf(int npcID)
            => SkelOfNpc(npcID)?.state?.GetCurrent(0)?.Animation?.Name ?? "";

        /// <summary>某副骨 track0 的播放时刻（秒；#6 相位对齐断言用）。</summary>
        public float TwinTrackTimeOf(int npcID)
        {
            var e = SkelOfNpc(npcID)?.state?.GetCurrent(0);
            return e != null ? e.TrackTime : -1f;
        }

        /// <summary>某副骨 track0 当前 entry 是否 loop（真值 idleID 原值排队时 loop=true）。</summary>
        public bool TwinLoopOf(int npcID)
            => SkelOfNpc(npcID)?.state?.GetCurrent(0)?.Loop ?? false;

        /// <summary>某副骨当前皮肤名（双人换装/暴露度必须与主骨同 skin：GTwins.SetSkin）。</summary>
        public string TwinSkinOf(int npcID)
            => SkelOfNpc(npcID)?.skeleton?.Skin?.Name ?? "";

        /// <summary>某 npcID 的当前表情（主骨读 nowEmoID、副骨读 twinNowEmo；冒烟路由断言）。</summary>
        public int EmoOf(int npcID)
        {
            if (actor == null) return 0;
            bool isAlt = npcID > 0 && actor.twinSkel.TryGetValue(npcID, out var sa)
                         && sa != null && sa != actor.SAnim;
            return isAlt ? TwinEmoOf(npcID) : actor.nowEmoID;
        }

        /// <summary>【2026-12-01 实机反馈 #2】表情守卫生效判定：当前表情组里
        /// 「A=1 但附件为空」的槽数（0 = 表情完整；>0 = 又被动作动画摘了）。</summary>
        public int EmoGuardMissingOf(int npcID) => actors != null ? actors.EmoGuardMissingCount(10, npcID) : -1;

        /// <summary>被守卫的表情槽数（>0 = 守卫真的装上了，冒烟排除空转）。</summary>
        public int EmoGuardSlotsOf(int npcID) => actors != null ? actors.EmoGuardSlotCount(10, npcID) : -1;

        /// <summary>冒烟注入：直接给某 npcID 换表情（不经过触摸池），用于跨表情回归。</summary>
        public bool EmoteForTest(int npcID, int emoID) => actors != null && actors.EmoteOn(10, npcID, emoID);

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
        /// <summary>当前待机档位（5 = 页面刚显示；180 = 一次交互结束；冒烟断言用）。</summary>
        public float IdleWaitForTest => idleWait;
        /// <summary>当前待机计时（秒；<0 = 冷却/冻结中）。</summary>
        public float IdleCounterForTest => idleCounter;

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
            TickBreakFlash(dt);
        }

        // ================================================================ 状态机
        void TickTouch(float dt)
        {
            touchClock += dt;
            TickInteract(dt);
            TickIdle(dt);
            TickVoicePlayback();
            TickBreakFlash(dt);
        }

        /// <summary>换角色 / 关页 / 换装：清触摸与语音状态。
        /// resetIdle=false（换装重载同一角色）保留待机计时——游戏里换装走 ShowSpineAsync，
        /// 不会重新 SetGobjActive，不该把 180 s 的计时重新钉回 5 s。</summary>
        void ResetTouchState(bool resetIdle = true)
        {
            touchZones.Clear();
            touchZonesFromPrefab = false;
            nowLines = null;
            nowLineIdx = 0;
            interactActive = false;
            lineTimer = -1f;
            lineWaitingVoice = false;
            lineTailStarted = false;
            nowTouchID = -1;
            breakClickCount = 0;
            breakWindowStart = 0;
            breakBaseDiff = currentDiff;   // 注意：本函数在装载后的 currentDiff 定稿之后才跑
            /* UI_ChaInfo.SetGobjActive(true) 写的是 (mInteractCounter=0, mInteractWaitTime=5)：
             * 页面刚显示就是干净的 0/5，不是"4 s 冷却 + 5 s"。-4 只属于 PlayInteract 成功
             * （调用方置冷却）和交互中的 TickIdle 冻结。换装重载同一角色时 resetIdle=false，
             * 保留原计时（游戏 ChangeCloth/ChangeDiff 不重新 SetGobjActive）。
             * 注意本函数末尾的 CloseVoicePage() 也会把 counter 置 -4（关语音页的冻结口径），
             * 所以真正的 0/5 赋值放在 CloseVoicePage 之后，否则会被它覆盖成 -4 + 5 s。 */
            lastReactAnimation = "";
            lastReactZone = -1;
            lastIdleDelay = 0f;
            lastVoiceRel = "";
            lastText = "";
            touchHitCount = 0;
            /* 破衣演出：换角色/关页必须立刻收掉（否则旧角色的白屏会跟着到下一页；
             * 冒烟 PumpTouchFrame 会把 t 推进到结束，但真实运行时切页要立即清）。*/
            StopBreakFlash();
            CloseVoicePage();
            if (resetIdle)
            {
                idleCounter = 0f;
                idleWait = TouchIdleShowWaitSec;
            }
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
            if (VoicePageVisible) return false;      // 语音页盖住时不摸（全屏 Mask 已挡射线，这里再守一层）
            int zone = TouchZoneAt(uiX, uiY);
            if (zone < 0) return false;
            // 原作 PlayInteract：多句段正在播时不打断
            if (interactActive && nowLines != null && nowLines.Count > 1) return false;
            var grp = PlayInteract(zone);
            /* 连点（破衣）真值 = UI_Home.ClickMainPic @0x2324F34：
             *   `GetInteractData(nowCharID, touchID)` 后取 **interactList[0].isBreakCloth** 判定，
             *   不是按分区号猜（旧实现写死 zone==1；双人块 zone1 的池 brk=0 会被误计数）。
             *   命中组首行 brk!=0 才进 3 秒窗口/5 次升档；没有组/没有 brk 行 → 不计数。 */
            if (grp != null && grp.lines.Count > 0 && grp.lines[0].brk != 0 && currentDiff > 0)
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
                ApplyBreakClothIfDue();
            }
            return true;
        }

        /// <summary>按分区抽一条 group 起播（GData.GetInteractData + NextInteract）。
        /// 返回实际起播的组（破衣判定要用首行 brk；无触摸数据/无池/静默返回 null）。</summary>
        TouchGroup PlayInteract(int touchID)
        {
            var tc = TouchCharOf(SelectedId);
            if (tc == null || tc.pools.Count == 0)
            {
                /* 【2026-12-02 用户实机反馈 #5】整条 touch.json 里没有这个角色（= 「敌人/换装」
                 * 分类 52/63 条、 「未归类」3/3 条：Interactive 表里没有它们的行）。
                 * 数据驱动版在这里直接 return → 点击完全静默；而 11-22 那版对所有角色兜底播
                 * AVG_Hit，所以这批角色"点一下有受击"。这里把受击入口恢复回来。 */
                PlayBaseHit();
                return null;
            }
            if (!tc.pools.TryGetValue(touchID, out var pool) || pool.Count == 0)
            {
                /* 有触摸数据、但这个分区没池：原作 PlayInteract 返回 false（不做任何事）。
                 * 【2026-12-03 双人逆向后】pools 已按 prefab 真实分区保留（12020 0..23、
                 * 12017 0..7、12014 0..6、10133/10203 等 6~9 区角色），这条回退只剩
                 * 「prefab 有 Touch_NN 但表里没有对应行」的兜底（用户要求所有纹理层可点）。 */
                if (IsSubBodyZone(touchID) && tc.pools.TryGetValue(0, out var fallback) && fallback.Count > 0)
                {
                    Debug.Log($"[TKFM] [touch] {SelectedId} 无 touchID={touchID} 池 → 回退普通池 0");
                    var fg = fallback[UnityEngine.Random.Range(0, fallback.Count)];
                    StartGroup(fg, 0);
                    return fg;
                }
                // 有触摸数据、但这个分区没池：原作 PlayInteract 返回 false（不做任何事），照抄。
                Debug.Log($"[TKFM] [touch] {SelectedId} 无 touchID={touchID} 数据（静默）");
                return null;
            }
            var g = pool[UnityEngine.Random.Range(0, pool.Count)];
            StartGroup(g, touchID);
            return g;
        }

        /* 【2026-12-02 #5】无触摸数据角色的「点击 → 受击」。
         * 真值组合 = UI_Femdom.PlaySpineHit @0x22CF69C（游戏里唯一一处把"受击反应"串起来的实现）：
         *   ① UI_SpineChar.PlayHit(false) → GSpineCharObj.PlayHit @0x286127C：
         *        SetAnimation(0, 0x4f4f000#0xee0 = CHAR_HIT_NAME = "AVG_Hit", loop:false)
         *        —— 与 PlayAni 的 ≤9 分支读的是**同一个字面量槽**，故 ani≤9 的触摸动作也是它；
         *   ② SetTimeScale(half ? 0.5 : 1.0) —— 鉴赏页恒 1.0；
         *   ③ ChangeEmo(7) —— 受击脸；
         *   ④ PlayIdle(isAdd:true) —— 播完排队回 AVG_Idle。
         * 骨架缺 AVG_Hit 时退回 "Hit"（UI_SpineChar.SPINE_HIT 常量）；两个都没有就只换受击脸、
         * 不动骨架 —— 那类骨架本来就没有受击动作（纯道具立绘/个别换装变体），不是漏实现。 */
        void PlayBaseHit()
        {
            interactActive = false;
            nowLines = null;
            nowLineIdx = 0;
            nowTouchID = -1;
            lineTimer = -1f;
            lineWaitingVoice = false;
            lineTailStarted = false;
            lastHitSfx = "";

            /* 【2026-12-03 实机反馈 #4a】受击音效（真值 se133）。
             * UI_Home.ClickMainPic @0x232528C 在角色点击/破衣链路里调 AudioSys.PlaySound(0x85)；
             * GFunction.GetSoundFileName（work/out/disasm_touch/GetSoundFileName.asm）对
             * <100000 的音效 id 返回 "se{id}" → 0x85 = 133 → "se133"。原始 sound1 bundle 实测
             * 含 se133 AudioClip（PC 导出见 work/player/public/audio/voice/se133.mp3）。
             * 这条路只在「整条 touch.json 里没有该角色」时走到（PlayInteract 的 tc==null 分支），
             * 有触摸池的角色走各自的 voice 行，不会叠加。缺音频 / 无 Audio 系统（edit-mode
             * 无头会话 boot.Audio==null）→ 静默，只记 lastHitSfx 状态。 */
            if (boot != null && boot.Audio != null && boot.Audio.Enabled
                && data != null && data.ResolveSfx("se133") != null)
            {
                try
                {
                    boot.Audio.PlaySfx("se133");
                    lastHitSfx = "se133";
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[TKFM] [touch] se133 播放失败（忽略）: " + ex.Message);
                }
            }

            var skel = actors != null ? actors.SkelForActor(10, SelectedId) : null;
            var skelData = skel?.skeleton?.Data;      // 注意：局部不能叫 data（字段 data = CgData，上面要用）
            string name = HitNameOf(skelData);
            if (skel?.state == null || name == null)
            {
                lastReactAnimation = "";
                lastAnimMix = -1f;
                lastIdleQueued = false;
                lastIdleDelay = 0f;
                lastReactZone = -1;
                if (actors != null) actors.EmoteOn(10, SelectedId, 7);   // 没有动作也换受击脸
                return;
            }
            var e = skel.state.SetAnimation(0, name, false);
            if (e != null) e.TimeScale = 1f;
            lastReactAnimation = name;
            lastAnimMix = e != null ? e.MixDuration : -1f;
            string idle = IdleNameOf(0, skel);      // 真值 PlayIdle(0) → AVG_Idle
            lastIdleQueued = false;
            if (idle != null)
            {
                var ie = skel.state.AddAnimation(0, idle, true, 0);
                if (ie != null) lastIdleMix = ie.MixDuration;
                lastIdleQueued = true;
            }
            if (actors != null) actors.EmoteOn(10, SelectedId, 7);
            lastReactZone = -1;
        }

        /// <summary>受击动画名：CHAR_HIT_NAME（"AVG_Hit"）优先，旧名 "Hit" 兜底。</summary>
        static string HitNameOf(SkeletonData data)
        {
            if (data == null) return null;
            if (data.FindAnimation("AVG_Hit") != null) return "AVG_Hit";
            if (data.FindAnimation("Hit") != null) return "Hit";
            return null;
        }

        /* 【2026-12-03 实机反馈 #3】双人「相位等待」开关 —— **临时禁用**，默认 false。
         * 真值 GTwinsSpineCharObj.PlayAni @0x2862C64（work/out/disasm_touch/
         * GTwinsSpineCharObj__PlayAni.asm）：按 npcID 选主/副骨 charAnimation(_L) 播一次性动作后，
         * 只对**触发的那副骨**调
         *   AnimationState.AddAnimation(0, EAvgAniKind.AVG_Idle.ToString(), loop:1, delay:0.0f)
         * （0x02862f6c `fmov s0, wzr` + `mov w3, #1` + `mov x2, x21` + `bl AddAnimation`），
         * 「另一副骨继续跑自己的 idle」——游戏里**没有**任何"等另一副骨一拍 / 校相位"的逻辑。
         * 2026-12-02 那版实现（TwinIdleSyncDelay）是实验性补丁，实机反馈"相位等待有问题"，
         * 这里保留代码但默认不调用；以后要恢复实验行为把本开关打开即可。 */
        public bool TwinPhaseWaitEnabled { get; set; } = false;

        /* 【2026-12-02 实机反馈 #6 / 2026-12-03 默认关闭】双人回待机的相位对齐（"等一拍再一起动"）。
         * 问题：Action 只打在触发那副骨上（真值 GTwinsSpineCharObj.PlayAni @0x2862C64 的路由，
         * npcID == charidLeft ? charAnimation_L : charAnimation），另一副骨继续循环 AVG_Idle。
         * 动作结束回待机时，触发方从相位 0 重新开始，另一方已经跑到 (actDur mod D) 处 ——
         * 两副骨的待机错拍。修法（实验）：把回待机的起播**推到另一副骨 idle 相位刚绕回 0 的
         * 那个时刻 T**，等待期间骨架停在动作末帧，之后两姐妹从同一相位一起动。
         *   · 对方已在循环待机 → 下一次相位归零点 t0 = D - (TrackTime mod D)；
         *   · 对方还有一次性动作在播（刚被打过 Hit / 自己也做了动作）→ idle 起播点
         *     t0 = 剩余时长 + 队列里的 delay（TrackEntry.Next）；
         *   · T = t0 + k·D，取最小的 T ≥ actDur；delay = T - actDur。
         * 对方既不在循环待机、也没排队待机（被换掉了 / 空骨）→ 不延迟。
         * 调用点受 TwinPhaseWaitEnabled 控制（默认走游戏真值：delay 恒 0）。 */
        float TwinIdleSyncDelay(SkeletonAnimation acting, float actDur)
        {
            if (actor == null || actor.twinSkel.Count == 0) return 0f;
            SkeletonAnimation other = null;
            foreach (var kv in actor.twinSkel)
            {
                if (kv.Value != null && kv.Value != acting) { other = kv.Value; break; }
            }
            // acting 是主骨（不在 twinSkel 里）时任一成员即"另一副骨"
            if (other == null)
                foreach (var kv in actor.twinSkel)
                    if (kv.Value != null) { other = kv.Value; break; }
            if (other == null || other.state == null || other == acting) return 0f;
            var e = other.state.GetCurrent(0);
            var anim = e?.Animation;
            if (anim == null) return 0f;
            float D, t0;
            if (e.Loop && anim.Duration > 0.01f)
            {
                D = anim.Duration;                     // 已在循环待机
                t0 = D - Mathf.Repeat(e.TrackTime, D); // 下一次相位归零
            }
            else
            {
                var next = e.Next;                     // 她的一次性动作接下来排的待机
                if (next?.Animation == null || next.Animation.Duration <= 0.01f) return 0f;
                D = next.Animation.Duration;
                /* next.Delay 是「距上一条动画**开始**」的绝对时刻（AnimationState.AddAnimation
                 * 把 <=0 的入参归一化成 max(duration,trackTime)-mix），所以剩余等待 =
                 * Delay - TrackTime，不能再加上「动作剩余时长」（旧实现会多算一倍，
                 * 相位反而对不上）。 */
                t0 = Mathf.Max(0f, next.Delay - e.TrackTime);
            }
            if (D <= 0.01f) return 0f;
            // 取最小的 T = t0 + k·D ≥ actDur
            float T = t0;
            if (T < actDur) T += Mathf.Ceil((actDur - T) / D) * D;
            float delay = T - actDur;
            return delay < 0.02f ? 0f : delay;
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

            if (!string.IsNullOrEmpty(line.text)) { ShowTouchBubble(line.text, line.talker); lastText = line.text; }
            /* 【表情：按 actorID 选骨】真值 GTwinsSpineCharObj.ChangeEmo(npcID, emoID)
             *（@0x286228C）实现里 `charidLeft == npcID ? 副骨 : 主骨`。双人段每行都带
             * actorID（左右轮流），旧实现一律打主骨 → 只有一个人会变表情。 */
            int actorNpc = line.actor > 0 ? line.actor : SelectedId;
            lastEmoApplied = actorNpc;                 // 双人路由的观测值（冒烟断言用）
            if (line.emo > 0) actors.EmoteOn(10, actorNpc, line.emo);
            /* 【动作口径（2026-12-04 逐指令复盘，覆盖 12-01~12-03 的口径偏差）】
             * 真值 UI_SpineChar.NextInteract @0x244AC38-AC74：先把 aniID 按枚举 ToString()
             * 与常量 0x4f32000#0xa58（AVG_Idle）判等，**相等就跳到语音块**，整段动作/待机
             * （PlayAni + PlayIdle）都不执行。⇒ aniID==4 不是"回待机"，而是"骨架保持原样"。
             * 之后的动作分两条完全不同的实现：
             *   单人 GSpineCharObj.PlayAni @0x2861350：aniID<=9 → 固定 CHAR_HIT_NAME
             *     （"AVG_Hit"）；aniID>9 → Act_{0:D2}。然后 PlayIdle @0x28610A8：
             *     idleID<=9 → AVG_Idle；>9 → Act_{0:D2}（loop=true）。
             *   双人 GTwinsSpineCharObj.PlayAni @0x2862C64：aniID 1..4 → 枚举名
             *     （Hit/Idle/AVG_Hit/AVG_Idle），>4 → Act_{0:D2}；idleID 也是同一套枚举名/
             *     Act_NN，且 AddAnimation(..., loop:true, delay:0) **按原值排队**。
             *     ⇒ 双人的 idleID 不是"回待机"的同义词：idle=ani（12014/12017/12020 全等）
             *       表示**让这段动作循环**；idle=ani+1（12001/13001）表示接下一段动作
             *       （例如 Act_13→Act_14、Act_11→Act_12）。强制改成 AVG_Idle 会把
             *       编舞的后半段/循环裁掉——实机观感就是"动作播一半停了"。
             * 另：同一条动作已经在 current 上时，游戏**不会重新 SetAnimation**（0x2862F40
             * 先比 GetCurrent(0).Animation.Name），只把 idle 换上；玩家连点/多句同动作时
             * 不能每句从 0 重启。
             * 本节按骨类型完全照抄：twins = GTwins.PlayAni 三分支，solo = PlayAni+PlayIdle。 */
            var skel = actors.SkelForActor(10, actorNpc);
            float animDur = 0f;
            Spine.TrackEntry actEntry = null;
            lastAnimMix = -1f;
            lastIdleMix = -1f;
            lastIdleDelay = 0f;
            lastIdleQueued = false;

            if (IsTwinsMode)
            {
                /* UI_SpineChar.NextInteract：ani==4 整块跳过（不碰骨架）。
                 * 常见组末尾的 (4,4) 行就是让上一句排的 Act_NN 循环继续，不能在这里切待机。 */
                if (line.ani == 4)
                {
                    lastReactAnimation = "";
                }
                else
                {
                    string actName = TwinAniNameOf(line.ani, skel);
                    string idleName = TwinIdleNameOf(line.idle, skel);
                    var cur = skel?.state != null ? skel.state.GetCurrent(0) : null;
                    string curName = cur?.Animation?.Name;
                    if (actName != null && skel?.state != null)
                    {
                        if (curName != actName)
                        {
                            actEntry = skel.state.SetAnimation(0, actName, false);
                            if (actEntry != null) actEntry.TimeScale = 1f;
                            if (actEntry?.Animation != null) animDur = actEntry.Animation.Duration;
                            lastAnimMix = actEntry != null ? actEntry.MixDuration : -1f;
                            if (idleName != null)
                            {
                                // 真值 0x2862F80：AddAnimation(0, idleID名, loop:1, delay:0.0f)
                                var ie = skel.state.AddAnimation(0, idleName, true, 0f);
                                if (ie != null) lastIdleMix = ie.MixDuration;
                                lastIdleQueued = true;
                            }
                        }
                        else
                        {
                            // 真值 0x2862F8C：current==act 时不再 SetAnimation；current!=idle 才换 idle。
                            if (idleName != null && curName != idleName)
                            {
                                var ie = skel.state.SetAnimation(0, idleName, true);
                                if (ie != null) lastIdleMix = ie.MixDuration;
                                lastIdleQueued = true;
                            }
                        }
                        lastReactAnimation = actName;
                    }
                    else
                    {
                        // ani 名解析不到（aniID<1 / 骨架缺 Act_NN）：真值走"ani 空、idle 非空"分支
                        // → current != idle 时 SetAnimation(idle, loop:true)。
                        lastReactAnimation = "";
                        if (idleName != null && skel?.state != null && curName != idleName)
                        {
                            var ie = skel.state.SetAnimation(0, idleName, true);
                            if (ie != null) lastIdleMix = ie.MixDuration;
                            lastIdleQueued = true;
                        }
                    }
                    /* mIsPlaying 在 PlayAni 之后恒置 1（NextInteract @0x244ade0），PlayAniEnd 在
                     * 该 track 的**下一次 Complete** 触发。current 可能是刚 SetAnimation 的动作
                     * （TrackTime=0 → 整段），也可能是上一句留下、正在循环的 idle/Act（→ 下一圈
                     * 边界）。按后者算等待才和 mIsPlaying 的清零点一致。 */
                    var e = skel?.state != null ? skel.state.GetCurrent(0) : null;
                    if (e?.Animation != null)
                    {
                        float d = e.Animation.Duration;
                        if (d > 0f)
                            animDur = e.Loop ? d - Mathf.Repeat(e.TrackTime, d)
                                             : Mathf.Max(0f, d - e.TrackTime);
                    }
                }
            }
            else
            {
                /* 单人：ani==4 同样整块跳过（NextInteract 的判等分支在单人/双人之前）。 */
                if (line.ani == 4)
                {
                    lastReactAnimation = "";
                }
                else
                {
                    string actName = AniNameOf(line.ani, skel);
                    string idleName = skel?.state != null ? IdleNameOf(line.idle, skel) : null;
                    if (actName != null && skel?.state != null)
                    {
                        actEntry = skel.state.SetAnimation(0, actName, false);
                        if (actEntry != null) actEntry.TimeScale = 1f;
                        if (actEntry?.Animation != null) animDur = actEntry.Animation.Duration;
                        lastReactAnimation = actName;
                        lastAnimMix = actEntry != null ? actEntry.MixDuration : -1f;
                        if (idleName != null)
                        {
                            // PlayAni 后紧跟 PlayIdle(idleID, add:true)：AddAnimation(...,loop:1,0)
                            var ie = skel.state.AddAnimation(0, idleName, true, 0f);
                            if (ie != null) lastIdleMix = ie.MixDuration;
                            lastIdleQueued = true;
                        }
                    }
                    else
                    {
                        lastReactAnimation = "";
                        if (idleName != null && skel?.state != null)
                        {
                            var cur = skel.state.GetCurrent(0);
                            bool alreadyIdle = cur?.Animation != null && cur.Animation.Name == idleName && cur.Loop;
                            if (!alreadyIdle)
                            {
                                var ie = skel.state.SetAnimation(0, idleName, true);
                                if (ie != null) lastIdleMix = ie.MixDuration;
                            }
                            lastIdleQueued = true;
                        }
                    }
                }
            }
            lastReactZone = nowTouchID;
            lineWaitingVoice = false;
            lineTailStarted = false;
            lineTimer = -1f;
            float voiceDur = 0f;
            bool voiceStarted = false;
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
                    voiceStarted = true;
                    voiceDur = AudioDurationOf(rel);   // 0 = 名表还没时长，靠 VoicePlayingNow 等
                }
            }
            /* 【2026-12-02 实机反馈 #5】气泡自动消失的计时（逐指令对齐 NextInteract）：
             *   · 本句有语音/动作：等「最后播完的那条」（音长 / 动作时长取大）+ 0.5 s 收尾；
             *     真值 mCounter 在 PlaySoundEnd / PlayAniEnd 回调里被置 0，随后 0.5 s 到点；
             *   · 两者都没有：mCounter=0 / mCountEnd=3.0 → 3 s；
             * 到点后单句走 InteractEnd（那里 SetActive(false) 收气泡），多句走 NextInteract。
             * 旧实现只在语音在播时递减计时（lineWaitingVoice=false 时直接跳过递减），
             * 且单句无语音给 3 s 但第一帧就 EndInteract —— 计时形同虚设；EndInteract 又
             * 不收气泡，于是"气泡永远不消失"。
             * 【2026-12-03】判定从 `hold > 0` 改成 `hasMedia`：语音起播但时长未知（bundle 名表
             * 装载前 = 0）也是媒体句，不能落到 3 s 无媒体分支；真正的完播由 TickInteract 轮询。 */
            bool hasMedia = voiceStarted || animDur > 0.01f;
            // ① 媒体估计（max(音长, 动作时长)）；0.5 s 收尾由 TickInteract 的 lineTailStarted 只加一次
            lineTimer = hasMedia ? Mathf.Max(voiceDur, animDur) : TouchLineNoMediaSec;
            lineTailStarted = !hasMedia;     // 无媒体句：3.0 s 直接推进，不再加尾巴
        }

        /* aniID → 动画名（**单人** GSpineCharObj.PlayAni @0x2861350）：
         *   · aniID == 4（EAvgAniKind.AVG_Idle）→ null：NextInteract 的判等分支直接跳过整块，
         *     既不播动作也不排 idle（数据里 2956/3671 行都是 4，这是"大部分触摸只有表情"的根因）。
         *   · aniID ∈ 1..3（Hit / Idle / AVG_Hit）→ **CHAR_HIT_NAME = "AVG_Hit"**。
         *     PlayAni 的 ≤9 分支 `ldr x8,[0x4f4f000+0xee0]` 与 GSpineCharObj.PlayHit @0x286127C
         *     读的是**同一个字面量槽**，而该槽就是 dump.cs 的 CHAR_HIT_NAME（"AVG_Hit"，不是 "Hit"）
         *     ⇒ 1/2/3 全落这一支，所以"有动作的那些，动作永远是同一个"。
         *   · aniID > 9 → `Act_{0:D2}`，只在该骨真有这条动画时才播（部分换装的彩蛋动作）。
         * 骨架没有对应动画名 → null（不硬播不存在的动画）。*/
        string AniNameOf(int id, SkeletonAnimation skel)
        {
            if (id <= 0 || id == 4) return null;
            var data = skel?.skeleton?.Data;
            if (data == null) return null;
            if (id > 9)
            {
                string act = string.Format("Act_{0:D2}", id);
                return data.FindAnimation(act) != null ? act : null;
            }
            return HitNameOf(data);
        }

        /* idleID → 待机动画名（**单人** GSpineCharObj.PlayIdle @0x28610A8）：
         * >9 → Act_NN；≤9（含 0）→ AVG_Idle。PlayIdle 的 ≤9 分支读固定常量
         * 0x4f32000#0xa58（AVG_Idle），不是按枚举名——别和双人 GTwins.PlayAni 混了。 */
        string IdleNameOf(int id, SkeletonAnimation skel)
        {
            var data = skel?.skeleton?.Data;
            if (data == null) return null;
            if (id > 9)
            {
                string act = string.Format("Act_{0:D2}", id);
                if (data.FindAnimation(act) != null) return act;
            }
            return data.FindAnimation("AVG_Idle") != null ? "AVG_Idle"
                 : (data.FindAnimation("Idle") != null ? "Idle" : null);
        }

        /* ===== 双人（GTwinsSpineCharObj.PlayAni @0x2862C64）的命名真值 =====
         * 与单人两处不同：
         *   ① aniID 1..4 用 **EAvgAniKind 枚举名**（Hit/Idle/AVG_Hit/AVG_Idle），
         *      不是 GSpineCharObj 的固定 CHAR_HIT_NAME；>4 才是 Act_{0:D2}。
         *   ② idleID 同样按枚举名/Act_NN 原样排队（loop:true），**不是**"回 AVG_Idle"：
         *      idle=ani 表示让该动作循环；idle=ani+1 表示接下一段（Act_13→Act_14 等）。
         * 数据实测：12014/12017/12020 的 idle 全等于 ani；12001/13001 多为 ani+1
         * （12001 grp12: Act_11→Act_12→Act_12；grp13: Act_13→Act_14）。 */
        static string TwinKindName(int id)
        {
            switch (id)
            {
                case 1: return "Hit";
                case 2: return "Idle";
                case 3: return "AVG_Hit";
                case 4: return "AVG_Idle";
                default: return null;
            }
        }

        string TwinAniNameOf(int id, SkeletonAnimation skel)
        {
            var data = skel?.skeleton?.Data;
            if (data == null || id < 1) return null;
            string name = id <= 4 ? TwinKindName(id) : string.Format("Act_{0:D2}", id);
            return data.FindAnimation(name) != null ? name : null;
        }

        string TwinIdleNameOf(int id, SkeletonAnimation skel)
        {
            var data = skel?.skeleton?.Data;
            if (data == null || id < 1) return null;
            string name = id <= 4 ? TwinKindName(id) : string.Format("Act_{0:D2}", id);
            return data.FindAnimation(name) != null ? name : null;
        }

        /* 语音时长（回退 0 = 未知）：bundle 名表条目在装载前 DurationOf 恒 0，
         * 不能再用 1.5 s 之类的短兜底当推进门（那会让下一句在语音播完前就起播）。
         * 时长未知时由 TickInteract 的 IsVoicePlaying 完播检测接管。 */
        float AudioDurationOf(string rel) => data.DurationOf(rel);

        /// <summary>本句语音是否还在播（真值 SoundBox.mIsPlaying||mIsLoading @0x21621fc）。</summary>
        bool VoicePlayingNow()
        {
            var sys = boot != null ? boot.Audio : null;
            return sys != null && sys.IsVoicePlaying;
        }

        /* 逐句推进（UpdateInteract 等价）：媒体估计时间到 + **语音真的播完** + 0.5 s 收尾 才推进。
         * 【2026-12-03 实机反馈】上一版只用「时长 + 0.5 s」当门：双人块 se12020xx 来自 bundle，
         * 名表时长装载前为 0（旧兜底 1.5 s），异步装载/长语音就会"上一句没播完就跳下一句"。
         * 真值 UI_SpineChar.UpdateInteract @0x2447964 是轮询 SoundBox 的
         * IsPlaying(0x28)/IsLoading(0x5D)，播完才把 mCounter 归零、再走 0.5 s 收尾。
         * 落地分三段：① lineTimer = max(音长, 动作时长) 倒计时；② 到点后语音还在播就停在 0 等；
         * ③ 语音结束（或本来就无语音）→ 进入一次性的 0.5 s 尾巴 → 下一句。 */
        void TickInteract(float dt)
        {
            if (!interactActive || nowLines == null) return;
            if (lineTimer < 0f) return;          // 无计时（防御）
            if (lineTimer > 0f)
            {
                lineTimer -= dt;
                if (lineTimer > 0f) return;
            }
            // ② 媒体估计已到：语音还在播/还在装载 → 计时停在 0，等它真的播完
            if (lineWaitingVoice)
            {
                if (VoicePlayingNow()) { lineTimer = 0f; return; }
                lineWaitingVoice = false;
            }
            // ③ 一次性 0.5 s 收尾（真值 PlaySoundEnd/PlayAniEnd 把 mCounter 归零后的 mCountEnd）
            if (!lineTailStarted)
            {
                lineTailStarted = true;
                lineTimer = TouchLineTailSec;
                return;
            }
            lineTimer = 0f;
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
            lineTailStarted = false;
            /* 【真值】UI_SpineChar.InteractEnd @0x244a188-0x244a1b4：先对
             * mSpineObjDic[mInteractingID] 做无参虚调用（vtable 0x188 → ResetEmo）。
             * GSpineCharObj.ResetEmo @0x2861088：nowEmoID != 0 → ChangeEmo(0,false)；
             * GTwins 版本对左右两副骨各判一次。ChangeEmo(0) 点亮的是各破衣档皮肤里
             * Emo_00 键对应的附件（Lv1/Lv2/Lv3 的待机脸不同，这是皮肤自带的），
             * 所以"回到待机时各破衣状态对应的表情"不需要额外映射表。
             * 旧实现漏了这条调用 → 触摸后表情一直停在最后一句的 emo 上。 */
            if (actors != null) actors.ResetEmoToIdleAll(10);
            /* 台词气泡收掉（真值 UI_SpineChar.InteractEnd @0x244a1b8 / 0x244a1c8：
             * mSingleTalkGrp.SetActive(false) + mMultiTalkGrp.SetActive(false)）。
             * 【2026-12-02 实机反馈 #5】旧实现注释写"气泡保留"—— 那是漏读了 InteractEnd
             * 的两条 SetActive(false)；游戏里气泡在计时到点后自己消失，这里照抄。
             * lastText 不清：BtnTalk 再打开时按真值 UpdateTalkIcon 重新 SetActive 同一句。 */
            HideTouchBubble();
            /* 交互结束 → 下一次待机 180 s（UI_Home.OnInteractEnd @0x232577C 无条件写
             * 0xBE2060=(0.0,180.0)；UI_ChaInfo 版本只在角色 GameObject 隐藏时写，
             * 但本页是常驻鉴赏页，按 UI_Home 这条可重复触发的口径落地）。 */
            idleCounter = 0f;
            idleWait = TouchIdleEndWaitSec;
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
                /* 破衣升档演出 = UI_Home/ef62058（7 个粒子发射器，2.0s 不循环）：
                 * 整屏雾/水/白渐变 + 随机水珠(Twinkle) + 白烟(Smoke) + 下落闪光(Blink)。
                 * 真值与口径见 PlayBreakFlash 上方注释；只在真的升档时播（同档重复点不重播）。*/
                PlayBreakFlash(target);
            }
            breakClickCount -= add * BreakClothPerLevel;
        }

        /* ================================================================ 破衣演出（UI_Home/ef62058 复刻）
         * 真值：work/out/破衣特效_重逆向_2026-12-04/逆向报告.md（已核实，见同目录 核实结论_2026-12-04.md）。
         * 游戏里这套不是"白底图 + 雾 + 水"三张图叠的，而是 UI_Home 下 ef62058 的 7 个粒子发射器：
         * 系统 lengthInSec=2.0、不循环、playOnAwake；触发 = ClickMainPic 在 isBreakCloth 且
         * SetSkin 成功那一支 SetGobjActive(false→true)。（旧实现按 ef61103 的两层图 + 纯白闪，已废。）
         *
         * 层（按 sortingOrder 从下到上；尺寸/位置 = 序列化真值 × BfUnitX/Y）：
         *   5 Glow      EF_ScreenSmoke_001 整屏雾    1800×3000 @ (0,1500) life1.5 burst1
         *   5 Glow(2)   Ef_gradient2       整屏白渐变 3000×3000 @ (0,1500) α0.282 life1.5
         *   5 Smoke     smoke_sheet(6×6)   Box 1200×2000 @ (0,-343) burst10 life1.0~1.5 vy100~500
         *   6 Glow(1)   EF_ScreenWater_001 整屏水    1500×3000 @ (0,1500) life1.5 sizeY 1.005→1.2
         *   6 Blink     Ef_s4_Add          1200×2000 随机 burst10 + 10/s(0.64s) life0.5~0.8 vy-150~0
         *   7 Twinkle   EF_Water_002(4×4)  Box 1298×2700 2 burst + 50/s(0.37s) life1.32~2.0
         *   8 Distortion noise_07          屏幕空间折射 —— UI 层无法复现（报告 §八-2），不做。
         *
         * 曲线：整屏三层 alpha 都是 0→1@12.5%→0；Twinkle α1 保持到 47.9% 再淡出；
         *       Blink 的 ColorModule 是关的（没有颜色曲线），闪烁来自 sizeOverLife 锯齿。
         *
         * 坐标：游戏设计稿 1242×2688 → 播放器 720×1600（x×0.5797 / y×0.5952，两轴不同）。
         * **原点口径（2026-12-05 实机 bug 修复）**：真值里整屏三层的 shape 位置是 (0,1500)、
         * startSize 高 3000 —— 这个 1500 只有按「屏幕底边」解释才等于半个屏高，图从底边往上
         * 铺满一屏（0..3000）。上一版按「屏幕中心」解释，三层只覆盖 0..3000（= 中心线以上的
         * 上半屏），实机反馈「破衣只覆盖上半个屏幕」正是这个原因（下半屏只剩 10 颗淡烟 +
         * 11 颗小水珠）。同一口径下其余层全部自洽：Twinkle Box 1298×2700 @(0,0) 从底边铺满，
         * Smoke @(0,-343) 从底边冒烟，Blink 底部 0..1000，Distortion @(0,819) 罩全屏。
         * 故播放器统一取「底边原点」：画布高 1600、中心为 0 → 底边 BfOriginY=-800，
         * 游戏 y → 画布 y = BfOriginY + y × BfUnitY。
         *
         * 只在「档位真的变化」时播；同档继续点不重播。Tick 在 TickTouch 里推进
         * （与触摸时钟同源，冒烟用 PumpTouchFrame 泵）。全部 raycastTarget=false。 */
        const float BreakFlashDur = 2.0f;      // ef62058 lengthInSec
        const float BfUnitX = 720f / 1242f;    // 游戏设计稿 1242×2688 → 720×1600
        const float BfUnitY = 1600f / 2688f;
        /// <summary>画布底边（画布高 1600、中心为 0）。破衣层的游戏 y 全部以底边为原点。</summary>
        const float BfOriginY = -800f;
        GameObject breakFlashGo;
        Image bfFog, bfWaterSheet, bfGradient;
        RectTransform bfFogRt, bfWaterSheetRt, bfGradientRt;
        int bfSmokeBase, bfBlinkBase, bfTwinkleBase;
        float breakFlashT = -1f;               // <0 = 不在播

        /// <summary>一颗 UI 粒子（ef62058 的 Twinkle / Smoke / Blink 三个随机发射器用）。</summary>
        class BfPart
        {
            public Image img;
            public RectTransform rt;
            public Sprite[] frames;    // null = 单帧（Blink）
            public int frame;          // frames != null 时的当前帧
            public float birth, life;  // 绝对起播时刻 / 寿命
            public float x, y, vy;     // 画布坐标 + 速度（px/s，+y 向上）
            public float w, h;         // 基准尺寸（px）
            public bool puffs;         // true = alpha 0→1@12.5%→0（Smoke）
            public bool flicker;       // true = sizeOverLife 锯齿（Blink）
            public Color tint = Color.white;
        }
        readonly List<BfPart> bfParts = new List<BfPart>();
        readonly Dictionary<string, Sprite[]> bfSheetCache = new Dictionary<string, Sprite[]>();

        /// <summary>破衣升档演出。level 只为兼容旧调用保留 —— 游戏里 ef62058 只有一套，
        /// 不随 1/2/3 档变强（旧实现的"档位越高越白"是播放器自创，已按真值去掉）。</summary>
        public void PlayBreakFlash(int level = 1)
        {
            if (IsHeadless || viewerRootGo == null) return;
            EnsureBreakFlash();
            if (breakFlashGo == null) return;
            breakFlashT = 0f;
            SpawnBreakParticles();
            breakFlashGo.SetActive(true);
            breakFlashGo.transform.SetParent(viewerRootGo.transform, false);
            breakFlashGo.transform.SetAsLastSibling();   // 永远压在 UI 最上层（不被后续建的节点盖住）
            ApplyBreakFlashFrame(0f);
        }

        void EnsureBreakFlash()
        {
            if (breakFlashGo != null || viewerRootGo == null) return;
            breakFlashGo = new GameObject("BreakFlash", typeof(RectTransform), typeof(CanvasGroup));
            breakFlashGo.transform.SetParent(viewerRootGo.transform, false);
            Stretch((RectTransform)breakFlashGo.transform);
            var cg = breakFlashGo.GetComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.interactable = false;

            /* 建节点顺序 = ef62058 的 sortingOrder：5 雾/白渐变/烟 → 6 水/闪点 → 7 水珠。
             * 尺寸与位置全部取序列化真值（1800×3000 @ y1500 等），乘两轴换算系数。 */
            bfFog = NewBfLayer("Fog", "screen_smoke", 1800f, 3000f, 1500f, out bfFogRt);
            bfGradient = NewBfLayer("WhiteGradient", "ef_gradient2", 3000f, 3000f, 1500f, out bfGradientRt);
            bfSmokeBase = CreateBfPool("Smoke", 10);            // sort 5
            bfWaterSheet = NewBfLayer("WaterSheet", "screen_water", 1500f, 3000f, 1500f, out bfWaterSheetRt);
            bfBlinkBase = CreateBfPool("Blink", 13);            // sort 6
            bfTwinkleBase = CreateBfPool("Twinkle", 11);        // sort 7

            breakFlashGo.SetActive(false);
        }

        /// <summary>整屏层：sprite + 序列化尺寸/位置（游戏单位），建在 BreakFlash 下。</summary>
        Image NewBfLayer(string name, string spriteKey, float gw, float gh, float gy, out RectTransform rt)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(breakFlashGo.transform, false);
            rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(gw * BfUnitX, gh * BfUnitY);
            rt.anchoredPosition = new Vector2(0f, BfOriginY + gy * BfUnitY);
            var img = go.GetComponent<Image>();
            img.sprite = LoadedSprite(spriteKey);
            img.preserveAspect = false;
            img.raycastTarget = false;
            img.color = new Color(1f, 1f, 1f, 0f);
            img.enabled = img.sprite != null;      // 缺素材时不要留一个白方块
            return img;
        }

        /// <summary>随机粒子池（先建好、播的时候只改参数，避免每次破衣都 Instantiate 一堆节点）。</summary>
        int CreateBfPool(string prefix, int count)
        {
            int baseIdx = bfParts.Count;
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject(prefix + i, typeof(RectTransform), typeof(Image));
                go.transform.SetParent(breakFlashGo.transform, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = Vector2.zero;
                var img = go.GetComponent<Image>();
                img.raycastTarget = false;
                img.color = new Color(1f, 1f, 1f, 0f);
                img.enabled = false;
                bfParts.Add(new BfPart { img = img, rt = rt });
            }
            return baseIdx;
        }

        /// <summary>图集切帧（cols×rows，行优先、左→右、上→下，与 UVModule 一致）。</summary>
        Sprite[] SheetFrames(string key, int cols, int rows)
        {
            if (bfSheetCache.TryGetValue(key, out var cached)) return cached;
            var tex = LoadTex("gallery/ui/" + key + ".png");
            if (tex == null) { bfSheetCache[key] = null; return null; }
            var arr = new Sprite[cols * rows];
            float fw = tex.width / (float)cols, fh = tex.height / (float)rows;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    float x = c * fw, y = tex.height - (r + 1) * fh;   // 纹理 y 轴向上
                    arr[r * cols + c] = Sprite.Create(tex, new Rect(x, y, fw, fh),
                        new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                }
            bfSheetCache[key] = arr;
            return arr;
        }

        /// <summary>每次起播重新抽参数（等价于 ParticleSystem 的 autoRandomSeed）。</summary>
        void SpawnBreakParticles()
        {
            var dropFrames = SheetFrames("ef_water_002", 4, 4);     // Twinkle 4×4（只用前 8 帧）
            var puffFrames = SheetFrames("smoke_sheet", 6, 6);      // Smoke 6×6 逐帧
            var sparkSp = LoadedSprite("ef_s4");                    // Blink 单帧

            // Twinkle：2 burst + rate 50/s 衰减到 0（0.185×2.0s≈0.37s）≈ 9 颗 = 11 颗
            for (int i = 0; i < 11; i++)
            {
                var p = bfParts[bfTwinkleBase + i];
                p.birth = i < 2 ? 0f : Random.Range(0f, 0.37f);
                p.life = Random.Range(1.32f, 2.0f);
                p.x = Random.Range(-649f, 649f) * BfUnitX;          // Box 1298×2700，中心 (0,0)→底边向上 0..2700
                p.y = BfOriginY + Random.Range(0f, 2700f) * BfUnitY;
                p.vy = 200f * BfUnitY;
                p.w = Random.Range(50f, 100f) * BfUnitX;            // sizeX [50,100]
                p.h = Random.Range(300f, 600f) * BfUnitY;           // sizeY [300,600]
                p.puffs = false; p.flicker = false;
                p.tint = Color.white;
                p.frames = dropFrames;
                p.frame = -1;
                p.img.sprite = dropFrames != null && dropFrames.Length > 0
                    ? dropFrames[Random.Range(0, Mathf.Min(8, dropFrames.Length))]   // startFrame∈[0,0.5]
                    : null;
            }

            // Smoke：burst 10，Box 1200×2000 @ (0,-343)，寿命 1.0~1.5，vy 100~500，6×6 逐帧
            for (int i = 0; i < 10; i++)
            {
                var p = bfParts[bfSmokeBase + i];
                p.birth = 0f;
                p.life = Random.Range(1.0f, 1.5f);
                p.x = Random.Range(-600f, 600f) * BfUnitX;
                p.y = BfOriginY + (-343f + Random.Range(-1000f, 1000f)) * BfUnitY;
                p.vy = Random.Range(100f, 500f) * BfUnitY;
                float sz = Random.Range(500f, 2000f);               // 非 3D，sizeY 不参与
                p.w = sz * BfUnitX; p.h = sz * BfUnitY;
                p.puffs = true; p.flicker = false;
                p.tint = Color.white;
                p.frames = puffFrames;
                p.frame = -1;
                p.img.sprite = puffFrames != null && puffFrames.Length > 0 ? puffFrames[0] : null;
            }

            // Blink：burst 10 + rate 10/s 衰减（0.321×2.0s≈0.64s）≈ 3 颗；寿命 0.5~0.8，
            // vy -150~0（下落），闪烁来自 sizeOverLife；ColorModule 关闭 → α 恒 1，颜色走 startColor。
            for (int i = 0; i < 13; i++)
            {
                var p = bfParts[bfBlinkBase + i];
                p.birth = i < 10 ? 0f : Random.Range(0f, 0.64f);
                p.life = Random.Range(0.5f, 0.8f);
                p.x = Random.Range(-600f, 600f) * BfUnitX;          // Box 1200×2000 @ (0,0)
                p.y = BfOriginY + Random.Range(-1000f, 1000f) * BfUnitY;
                p.vy = Random.Range(-150f, 0f) * BfUnitY;
                float sz = Random.Range(50f, 100f);
                p.w = sz * BfUnitX; p.h = sz * BfUnitY;
                p.puffs = false; p.flicker = true;
                p.tint = new Color(1f, 0.6557f, 0.8808f, 1f);       // startColor maxColor
                p.frames = null; p.frame = -1;
                p.img.sprite = sparkSp;
            }
        }

        /// <summary>整屏三层的颜色曲线：0 → 1.0 @12.5% 寿命 → 0 @100%（ef62058 真值）。</summary>
        static float BfScreenAlpha(float u)
        {
            if (u <= 0f || u >= 1f) return 0f;
            return u < 0.125f ? u / 0.125f : 1f - (u - 0.125f) / 0.875f;
        }

        /// <summary>Blink 的 sizeOverLife 锯齿（真值关键帧，非正弦）。</summary>
        static float BfFlicker(float u)
        {
            // (t,v): 0→1, .1751→.2867, .2043→.7904, .4461→.1587, .4799→.6559, .7358→.0599, .7562→.4087, 1→0
            float[] kt = { 0f, 0.1751f, 0.2043f, 0.4461f, 0.4799f, 0.7358f, 0.7562f, 1f };
            float[] kv = { 1f, 0.2867f, 0.7904f, 0.1587f, 0.6559f, 0.0599f, 0.4087f, 0f };
            u = Mathf.Clamp01(u);
            for (int i = 1; i < kt.Length; i++)
            {
                if (u > kt[i]) continue;
                float f = (u - kt[i - 1]) / Mathf.Max(1e-5f, kt[i] - kt[i - 1]);
                return Mathf.Lerp(kv[i - 1], kv[i], f);
            }
            return 0f;
        }

        static void SetBfAlpha(Image img, float a)
        {
            if (img == null) return;
            img.color = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
            if (img.sprite != null) img.enabled = a > 0.001f;
        }

        void ApplyBreakFlashFrame(float t)
        {
            if (breakFlashGo == null) return;
            /* 整屏三层：life 1.5s，alpha 0→1@12.5%→0；白渐变的有效起始色是 α0.282。
             * 水层另有 sizeOverLife.y = 1.2 × curve(0.8374→1)。 */
            float u15 = t / 1.5f;
            float aScreen = BfScreenAlpha(u15);
            SetBfAlpha(bfFog, aScreen);
            SetBfAlpha(bfGradient, aScreen * 0.282f);
            SetBfAlpha(bfWaterSheet, aScreen);
            if (bfWaterSheetRt != null)
            {
                float ys = 1.2f * Mathf.Lerp(0.8374f, 1f, Mathf.Clamp01(u15));
                bfWaterSheetRt.sizeDelta = new Vector2(1500f * BfUnitX, 3000f * BfUnitY * ys);
            }

            for (int i = 0; i < bfParts.Count; i++)
            {
                var p = bfParts[i];
                if (p.img == null || p.img.sprite == null) { if (p.img != null) p.img.enabled = false; continue; }
                float age = t - p.birth;
                if (age < 0f || age >= p.life) { p.img.enabled = false; continue; }
                float u = age / p.life;

                float a;
                if (p.puffs) a = BfScreenAlpha(u);                       // Smoke：同整屏曲线
                else if (p.flicker) a = 1f;                              // Blink：无颜色曲线
                else a = u < 0.479f ? 1f : 1f - (u - 0.479f) / 0.521f;   // Twinkle：47.9% 后淡出

                float y = p.y + p.vy * age;
                if (!p.puffs && !p.flicker)
                {
                    // Twinkle 的 y 速度按曲线在 14.9% 寿命内从 1 衰减到 0.0029
                    float k = p.life * 0.1491f;
                    float vt = Mathf.Min(age, k);
                    y = p.y + p.vy * (vt - vt * vt / (2f * Mathf.Max(1e-3f, k)));
                }

                float scale;
                if (p.puffs) scale = Mathf.Lerp(0.6894f, 1f, u);         // Smoke sizeOverLife 0.69→1
                else if (p.flicker) scale = BfFlicker(u);                 // Blink 锯齿
                else scale = u < 0.1f ? u / 0.1f : Mathf.Lerp(1f, 0.8153f, (u - 0.1f) / 0.9f);

                p.rt.anchoredPosition = new Vector2(p.x, y);
                p.rt.sizeDelta = new Vector2(p.w * scale, p.h * scale);

                if (p.puffs && p.frames != null && p.frames.Length > 1)
                {
                    int f = Mathf.Clamp(Mathf.FloorToInt(u * p.frames.Length), 0, p.frames.Length - 1);
                    if (f != p.frame) { p.frame = f; p.img.sprite = p.frames[f]; }
                }

                if (a <= 0.002f) { p.img.enabled = false; continue; }
                p.img.color = new Color(p.tint.r, p.tint.g, p.tint.b, Mathf.Clamp01(a));
                p.img.enabled = true;
            }
        }

        void TickBreakFlash(float dt)
        {
            if (breakFlashT < 0f || breakFlashGo == null) return;
            breakFlashT += dt;
            if (breakFlashT >= BreakFlashDur) { StopBreakFlash(); return; }
            ApplyBreakFlashFrame(breakFlashT);
        }

        /// <summary>立刻收掉（换角色/关页/播完）。</summary>
        void StopBreakFlash()
        {
            breakFlashT = -1f;
            if (breakFlashGo != null) breakFlashGo.SetActive(false);
            SetBfAlpha(bfFog, 0f);
            SetBfAlpha(bfWaterSheet, 0f);
            SetBfAlpha(bfGradient, 0f);
            for (int i = 0; i < bfParts.Count; i++)
                if (bfParts[i].img != null) bfParts[i].img.enabled = false;
        }

        /// <summary>破衣演出是否在播（冒烟断言）。</summary>
        public bool BreakFlashPlaying => breakFlashT >= 0f && breakFlashGo != null && breakFlashGo.activeSelf;
        /// <summary>演出总时长（= ef62058 lengthInSec，冒烟按它泵帧）。</summary>
        public float BreakFlashDuration => BreakFlashDur;
        /// <summary>整屏三层里的最大 alpha（冒烟断言峰值/收尾）。</summary>
        public float BreakFlashWhiteAlpha => Mathf.Max(
            bfFog != null ? bfFog.color.a : 0f,
            Mathf.Max(bfWaterSheet != null ? bfWaterSheet.color.a : 0f,
                      bfGradient != null ? bfGradient.color.a : 0f));
        /// <summary>「雾+水」两层里较大的 alpha（冒烟沿用旧名）。</summary>
        public float BreakFlashCumAlpha => Mathf.Max(
            bfFog != null ? bfFog.color.a : 0f,
            bfWaterSheet != null ? bfWaterSheet.color.a : 0f);
        /// <summary>核心两层素材（screen_smoke / screen_water）是否都装载成功。</summary>
        public bool BreakFlashHasSprite => bfFog != null && bfFog.sprite != null
                                        && bfWaterSheet != null && bfWaterSheet.sprite != null
                                        && bfGradient != null && bfGradient.sprite != null;
        /// <summary>整屏三层是否真的覆盖满画布（探针用）。画布 720×1600、中心为 0；
        /// 2026-12-05 的实机 bug（原点按中心解释 → 只盖上半屏）就靠这条守住。</summary>
        public bool BreakFlashCoversScreen
        {
            get
            {
                bool Covers(RectTransform rt)
                {
                    if (rt == null) return false;
                    if (rt.sizeDelta.x < 720f - 1f) return false;
                    float bottom = rt.anchoredPosition.y - rt.sizeDelta.y / 2f;
                    float top = rt.anchoredPosition.y + rt.sizeDelta.y / 2f;
                    return bottom <= -800f + 1f && top >= 800f - 1f;
                }
                return Covers(bfFogRt) && Covers(bfGradientRt) && Covers(bfWaterSheetRt);
            }
        }

        /// <summary>整屏三层在画布上的实际覆盖（探针/日志用）。</summary>
        public string BreakFlashCoverInfo
        {
            get
            {
                string One(string n, RectTransform rt)
                {
                    if (rt == null) return n + "=null";
                    float b = rt.anchoredPosition.y - rt.sizeDelta.y / 2f;
                    float t = rt.anchoredPosition.y + rt.sizeDelta.y / 2f;
                    return $"{n}=[{b:F0}..{t:F0}]w{rt.sizeDelta.x:F0}";
                }
                return One("fog", bfFogRt) + " " + One("water", bfWaterSheetRt) + " " + One("grad", bfGradientRt);
            }
        }

        /// <summary>所有随机粒子是否都拿到了 sprite（探针用）。</summary>
        public bool BreakFlashPartsSprited
        {
            get
            {
                if (bfParts.Count == 0) return false;
                foreach (var p in bfParts)
                    if (p.img == null || p.img.sprite == null) return false;
                return true;
            }
        }

        /// <summary>破衣素材装载明细（探针用）。三层大图之外，随机粒子用的三组图集
        /// （Twinkle ef_water_002 4×4 / Smoke smoke_sheet 6×6 / Blink ef_s4 单帧）也必须
        /// 真的拿到 sprite —— 只在 BreakFlashHasSprite 里查两张大图会漏掉下半屏的内容。</summary>
        public string BreakFlashSpritesInfo
        {
            get
            {
                int total = 0, withSprite = 0, frames = 0;
                int low = 0, high = 0;
                foreach (var p in bfParts)
                {
                    total++;
                    if (p.img != null && p.img.sprite != null)
                    {
                        withSprite++;
                        frames += p.frames != null ? p.frames.Length : 1;
                        if (p.img.enabled)
                        {
                            if (p.rt.anchoredPosition.y < 0f) low++; else high++;
                        }
                    }
                }
                return $"fog={(bfFog != null && bfFog.sprite != null)} "
                     + $"water={(bfWaterSheet != null && bfWaterSheet.sprite != null)} "
                     + $"grad={(bfGradient != null && bfGradient.sprite != null)} "
                     + $"parts={withSprite}/{total} frames={frames} onScreen(low/high)={low}/{high}";
            }
        }
        /// <summary>雾层的 alpha（探针可用）。</summary>
        public float BreakFlashSmokeAlpha => bfFog != null ? bfFog.color.a : 0f;
        /// <summary>水层的 alpha（探针可用）。</summary>
        public float BreakFlashWaterAlpha => bfWaterSheet != null ? bfWaterSheet.color.a : 0f;
        /// <summary>当前在屏上的随机粒子数（Twinkle + Smoke + Blink）。</summary>
        public int BreakFlashLiveParts
        {
            get
            {
                int n = 0;
                for (int i = 0; i < bfParts.Count; i++)
                    if (bfParts[i].img != null && bfParts[i].img.enabled) n++;
                return n;
            }
        }

        // 待机（UI_ChaInfo.Update / PlayDefaultInteract）：counter<0 不计，超时抽 touchID=100
        /* 【2026-12-01 用户反馈 #3】语音页打开时**禁止待机自动播报**：
         * 旧实现 TickIdle 只看 interactActive，语音页一开 8 秒后仍会抽 touchID=100 →
         * 正在挑语音听的时候突然冒出角色待机台词/待机语音，把用户点的那条压掉。
         * 口径：语音页开 = 待机计时冻结（不累加、不触发）；关页后从 0 重新计冷却。 */
        void TickIdle(float dt)
        {
            if (!idleEnabled || !SpineLoaded || interactActive || VoicePageVisible)
            {
                idleCounter = -TouchIdleCooldownSec;
                return;
            }
            idleCounter += dt;
            if (idleCounter < idleWait) return;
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
        Image touchBubbleImage;
        Sprite talkBubbleSprite, talkBubbleNameSprite;
        Text touchBubbleText;
        CanvasGroup touchBubbleGroup;
        // 原版对白字体 NotoSansCJKtc-Medium（Resources/Fonts，与 UI_Avg/图鉴卡同一支）。
        // 气泡此前用系统 UI 字体（雅黑/MiSans），字面与行高都和游戏截图对不上。
        Font talkFont;

        // 设计稿换算 + 气泡版式常量（全部由 prefab 真值直接乘出来，改版式只改这里）
        const float UiSX = 720f / 1242f;                       // 0.5797
        const float UiSY = 1600f / 2688f;                      // 0.5952
        const float TalkWidth = 800f * UiSX;                   // 463.8
        const float TalkTopY = -340f * UiSY;                   // 单人：UI_ChaInfo/GrpTalk/Talk
        const float TalkTopYMulti = -216f * UiSY;              // 双人：UI_Main/Top/TalkName/Talk
        /* 【2026-12-03 实机反馈 #6：按 prefab 真值，不再按截图反推】
         * UI_ChaInfo/GrpTalk/Talk 与 UI_Main/Top/TalkName/Talk 的 VerticalLayoutGroup：
         *   padding L58 R30 T40 B90；Text fontSize 36 × localScale 1.2，lineSpacing 1。
         * 本页 1242×2688 → 720×1600：L/R 用 UiSX，T/B 用 UiSY；字号有效值 36×1.2×UiSX≈25。
         * 上一版 T14/B37 是 2026-12-02 从 863×1920 截图反推的，与 prefab 不符，已废。 */
        const float TalkPadL = 58f * UiSX;                    // 33.6
        const float TalkPadR = 30f * UiSX;                    // 17.4
        const float TalkPadT = 40f * UiSY;                    // 23.8
        const float TalkPadB = 90f * UiSY;                    // 53.6
        const int TalkFontSize = 25;                           // 36×1.2×UiSX ≈ 25
        /* 【2026-12-01 气泡口径（对照用户实机截图定稿）】
         * 用 863×1920 截图量出来：气泡宽 548/863、高 133/1920（单行）→ 换算设计稿
         * ≈800×186，而 UIBak_048 的原始尺寸是 436×200、m_Border=(218,128,215,71)。
         * 即游戏就是把这颗 sprite 按九宫格塞进 800×180~330 的设计框：
         *   · 横向：L+R=433≈436 → 中段拉宽到 800-433=367；
         *   · 纵向：T+B=199≈200 → 中段几乎为 0，所以**单行时整图近似等比缩放**
         *     （186/200≈0.93），多行时才把中间段纵向拉开（尾巴尺寸保持不变）。
         * 所以正确做法 = Sliced + 正确倍率（1.725）+ 高度下限 = 素材设计高 119
         * （= 200×0.5952，恰好等于 T+B 的上屏值 41+74=115，再小就会压扁饰件）。
         * 之前那版把倍率写成 57.97（乘除方向反了）→ 边框只剩 3.8px、九宫格失效，
         * 整图被当白带拉伸、"两端尖"—— 这才是玩家说的"废案气泡"。 */
        const float TalkMinH = 199f * UiSY;                    // 118.4：prefab Talk 初始高（单行）
        static readonly Color TalkTextColor = new Color(0.310f, 0.294f, 0.443f, 1f);  // 真值 #4F4B71
        // 九宫格倍率（**2026-12-01 二次修正，实测口径**）：
        //   Unity 实际上屏边框 = sprite.border ÷ pixelsPerUnitMultiplier（sprite PPU=100、
        //   canvas referencePixelsPerUnit=100；CgHomeUi.PillMultiplier 的
        //   `border_UIpx = 136 × showH/108 ⇔ mult = 108/showH` 同一条公式）。
        //   本页设计稿 1242 宽 → 720 画布（k=0.5797），要让边框落到 218×0.5797=126px，
        //   必须 mult = 1/k = 1242/720 = 1.725（不是 100k，那是把乘除方向搞反，边框只剩 3.8px
        //   ≈ 直角）。旧值 1.725 本来就是对的，被误改过一次已回滚。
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
            touchBubbleImage = img;
            talkBubbleSprite = LoadedSprite("talk_bubble");
            talkBubbleNameSprite = LoadedSprite("talk_bubble_name");
            var sp = talkBubbleSprite;
            if (sp != null)
            {
                img.sprite = sp;
                /* 九宫格（倍率见 UiSliceMul）：单行时高度≈T+B，视觉等同等比缩放；
                 * 多行往下加高时只拉伸中段，尾巴与八边轮廓尺寸不变（与游戏同一套行为）。 */
                img.type = Image.Type.Sliced;
                img.pixelsPerUnitMultiplier = UiSliceMul;
            }
            TalkBubbleSpriteKey = sp != null ? "talk_bubble" : "";
            img.color = Color.white;
            img.raycastTarget = false;

            // 文本按游戏内边距四边拉伸（不用 LayoutGroup：CSF 算出的高度会小于九宫格上下
            // 边距之和 —— 单行 21px 时只有 ~103px，而上下边距 41+74=115，气泡尾巴会被压扁）。
            if (talkFont == null) talkFont = CgPlayerBootstrap.LoadDialogueFont();
            touchBubbleText = NewText("Text", touchBubble.transform, talkFont, TalkFontSize,
                                      TalkTextColor, TextAnchor.UpperLeft);
            touchBubbleText.lineSpacing = 1f;
            var trt = (RectTransform)touchBubbleText.transform;
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(TalkPadL, TalkPadB);
            trt.offsetMax = new Vector2(-TalkPadR, -TalkPadT);

            touchBubbleGroup = touchBubble.GetComponent<CanvasGroup>();
            touchBubbleGroup.blocksRaycasts = false;
            touchBubble.SetActive(false);

            /* 【2026-12-02 双人说话者名条（实机反馈 #3）】
             * 真值（uis.bundle `UI_Main/Top/TalkName/Name` 序列化，见 work/tmp/main_talkname.txt）：
             *   Name = UISprite `UIbak_039`（48×48，m_Border=23/23/23/23，Sliced）
             *          + UIEffect.GradientColor（横向：左 #FD5392 → 右 #F86F64）
             *          尺寸 328×64；子 Text 288×54、字号 36、白字、MiddleLeft。
             * 位置（UI_Main/Top 设计坐标真值）：Talk 左=-400、Name 左=-340 → 内缩 60；
             *   Talk 顶=-216、Name 中心=-210（高 64）→ 名条底边在气泡顶边下方 26，与顶边重叠。
             *   不参与气泡高度、也不占正文行。 */
            namePlate = new GameObject("NamePlate", typeof(RectTransform), typeof(Image));
            namePlate.transform.SetParent(touchBubble.transform, false);
            var nrt = (RectTransform)namePlate.transform;
            nrt.anchorMin = nrt.anchorMax = new Vector2(0f, 1f);   // 气泡左上角
            nrt.pivot = new Vector2(0f, 0f);                       // 以底边定位（向上长）
            nrt.sizeDelta = new Vector2(NamePlateW, NamePlateH);
            nrt.anchoredPosition = new Vector2(NamePlateX, NamePlateY);
            var nimg = namePlate.GetComponent<Image>();
            // 渐变烘进 48×48 原图（与语音行同一套 GradientSprite；边距用真值 23）
            var plateSprite = GradientSprite("name_plate", NamePlateGradLeft, NamePlateGradRight,
                                             new Vector4(23f, 23f, 23f, 23f));
            /* 老数据根兜底：name_plate.png 是 2026-12-02 新增的种子文件，只换 APK 不重跑
             * 导入管线的设备上还没有它；dlg_soft.png 是同一张 UIbak_039（11-08 起就在），
             * 用同一套渐变+边距重建即可，避免升级后名条变纯白块。 */
            if (plateSprite == null)
                plateSprite = GradientSprite("dlg_soft", NamePlateGradLeft, NamePlateGradRight,
                                             new Vector4(23f, 23f, 23f, 23f));
            nimg.sprite = plateSprite;
            if (nimg.sprite != null)
            {
                nimg.type = Image.Type.Sliced;
                nimg.pixelsPerUnitMultiplier = UiSliceMul;
            }
            nimg.raycastTarget = false;
            NamePlateSpriteKey = nimg.sprite != null ? "name_plate" : "";
            // 真值 Name 节点还挂了一颗 Shadow：色 #4F4B71 @0.706、偏移 (0,-2) 设计px。
            var nsh = namePlate.AddComponent<Shadow>();
            nsh.effectColor = new Color(0.310f, 0.294f, 0.443f, 0.706f);
            nsh.effectDistance = new Vector2(0f, -2f * UiSY);
            nsh.useGraphicAlpha = true;

            namePlateText = NewText("Text", namePlate.transform, talkFont, NamePlateFontSize,
                                    Color.white, TextAnchor.MiddleLeft);
            namePlateText.horizontalOverflow = HorizontalWrapMode.Overflow;
            namePlateText.verticalOverflow = VerticalWrapMode.Truncate;
            var ntrt = (RectTransform)namePlateText.transform;
            ntrt.anchorMin = Vector2.zero; ntrt.anchorMax = Vector2.one;
            ntrt.offsetMin = new Vector2(NamePlatePadX, 0f);
            ntrt.offsetMax = new Vector2(-NamePlatePadX, 0f);
            namePlate.SetActive(false);
        }

        // ---- 双人说话者名条（游戏真值 × 本页换算，见 EnsureTouchBubble 注释）
        const float NamePlateW = 328f * UiSX;          // 190.1
        const float NamePlateH = 64f * UiSY;           // 38.1
        const float NamePlateX = 60f * UiSX;           // 34.8（Name 左=-340 vs Talk 左=-400）
        const float NamePlateY = -26f * UiSY;          // -15.5（Name 底边在气泡顶边下方 26 设计px，与顶边重叠）
        const float NamePlatePadX = 20f * UiSX;        // 11.6
        const int NamePlateFontSize = 21;              // 36 × UiSY
        static readonly Color NamePlateGradLeft = new Color(0.992f, 0.325f, 0.573f, 1f);   // #FD5392
        static readonly Color NamePlateGradRight = new Color(0.973f, 0.435f, 0.392f, 1f);  // #F86F64
        GameObject namePlate;
        Text namePlateText;
        public string NamePlateSpriteKey { get; private set; } = "";

        // 成员显示名（双人成员 id 在 chars[] 里时用它，否则退回网格条目的全名）
        string SpeakerNameOf(int npcID)
        {
            int i = chars.FindIndex(c => c.id == npcID);
            if (i >= 0) return chars[i].name;
            string n = grid != null ? grid.NameOfSpine(npcID) : null;
            if (!string.IsNullOrEmpty(n)) return n;
            // 双人成员若不在 chars[]（gallery.chars 只收有 CG 的 214 人）→ 用 GData.GetCharName
            // 等价表（charnames_<lang>）。抚摸行的 talkerID 是成员 id，这里必须给出本名而不是数字。
            if (data != null)
            {
                n = data.GetCharName(npcID);
                if (!string.IsNullOrEmpty(n) && n != npcID.ToString()) return n;
            }
            return npcID.ToString();
        }

        void ShowTouchBubble(string text, int talker = 0)
        {
            EnsureTouchBubble();
            if (touchBubble == null) return;
            if (!talkVisible) return;          // BtnTalk 关掉气泡 → 只播动作/语音
            touchBubbleText.text = text;
            bool withName = IsTwinsMode && talker > 0;
            var rt = (RectTransform)touchBubble.transform;
            /* 【2026-12-03 #6】单人 = UI_ChaInfo/Talk（y=-340、UIBak_048）；
             * 双人 = UI_Main/Top/TalkName/Talk（y=-216、UIBak_048a）。 */
            rt.anchoredPosition = new Vector2(0f, withName ? TalkTopYMulti : TalkTopY);
            if (touchBubbleImage != null)
            {
                bool useNameSprite = withName && talkBubbleNameSprite != null;
                var sp = useNameSprite ? talkBubbleNameSprite : talkBubbleSprite;
                if (sp != null)
                {
                    touchBubbleImage.sprite = sp;
                    touchBubbleImage.type = Image.Type.Sliced;
                    touchBubbleImage.pixelsPerUnitMultiplier = UiSliceMul;
                }
                TalkBubbleSpriteKey = sp == null ? "" : (useNameSprite ? "talk_bubble_name" : "talk_bubble");
            }
            if (namePlate != null)
            {
                namePlate.SetActive(withName);
                if (withName)
                {
                    namePlateText.text = SpeakerNameOf(talker);
                    // 游戏里 Name 节点是 CSF(HorizontalFit=PreferredSize)：328 只是最小宽，
                    // 名字更长时向右长（pivot 在左下，所以只往右扩，不挪左缘）。
                    float need = namePlateText.preferredWidth + NamePlatePadX * 2f;
                    var nr = (RectTransform)namePlate.transform;
                    nr.sizeDelta = new Vector2(Mathf.Max(NamePlateW, need), NamePlateH);
                }
            }
            // 高度 = 文本首选高 + prefab 上下内边距（40/90 设计px），下限 199×UiSY。
            // 名条在气泡外，**不参与**正文排版与高度计算。
            /* 【2026-12-02 实机反馈 #4 根因】不能直接读 Text.preferredHeight：
             * 气泡此时还没 SetActive(true)，Text 的 rect 宽还是 0/旧值，Wrap 下它按
             * “一行”返回高度（实测两行文本也只给 ~36px）→ 气泡永远是 119 最小高、
             * 第二行被挤到气泡外。这里用 TextGenerator 按**固定内宽**算折行高度，
             * 与激活状态无关。 */
            float innerW = TalkWidth - TalkPadL - TalkPadR;
            float prefH = PreferredTextHeight(touchBubbleText, text, innerW);
            float h = Mathf.Max(TalkMinH, prefH + TalkPadT + TalkPadB);
            rt.sizeDelta = new Vector2(TalkWidth, h);
            touchBubble.SetActive(true);
            touchBubbleGroup.alpha = 1f;
            LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        /// <summary>按指定宽度算 Text 的折行高度（不依赖节点是否激活 / 当前 rect 宽）。</summary>
        static float PreferredTextHeight(Text t, string s, float width)
        {
            if (t == null) return 0f;
            var settings = t.GetGenerationSettings(new Vector2(Mathf.Max(1f, width), 0f));
            settings.horizontalOverflow = HorizontalWrapMode.Wrap;
            settings.verticalOverflow = VerticalWrapMode.Overflow;
            settings.lineSpacing = t.lineSpacing;
            return t.cachedTextGeneratorForLayout.GetPreferredHeight(s ?? "", settings)
                   / Mathf.Max(0.0001f, t.pixelsPerUnit);
        }

        void HideTouchBubble()
        {
            if (touchBubble != null) touchBubble.SetActive(false);
        }

        /// <summary>台词气泡当前显示的说话者名；单人/未显示 = ""。</summary>
        public string TouchBubbleSpeaker
            => namePlate != null && namePlate.activeSelf ? namePlateText.text : "";

        /// <summary>名条尺寸（设计换算后的画布值）；未显示时为 zero。冒烟用。</summary>
        public Vector2 TouchBubbleNamePlateSize
            => namePlate != null && namePlate.activeSelf
               ? ((RectTransform)namePlate.transform).sizeDelta : Vector2.zero;

        /// <summary>名条底边相对气泡顶边的 y（负 = 与气泡顶边重叠；prefab 真值 -26 设计px）。冒烟用。</summary>
        public float TouchBubbleNamePlateY
            => namePlate != null ? ((RectTransform)namePlate.transform).anchoredPosition.y : 0f;

        /// <summary>名条文字首选宽（Canvas 单位）；0 = 字体/文本未就绪（自适应会失效）。冒烟用。</summary>
        public float TouchBubbleNameTextWidth
            => namePlateText != null ? namePlateText.preferredWidth : 0f;

        /// <summary>气泡正文字体名/字号/当前高度（冒烟用：必须是原版 Noto、25 号、两行约 144）。</summary>
        public string TouchBubbleFontName => touchBubbleText != null && touchBubbleText.font != null
            ? touchBubbleText.font.name : "";
        public int TouchBubbleFontSize => touchBubbleText != null ? touchBubbleText.fontSize : 0;
        public float TouchBubbleHeight => touchBubble != null
            ? ((RectTransform)touchBubble.transform).sizeDelta.y : 0f;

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
            var tc = VoiceCharOf(SelectedId);
            if (tc == null) { Debug.Log($"[TKFM] [voice] {SelectedId} 无语音页数据"); return; }
            /* 【2026-12-01 用户反馈 #3】进语音页先把「正在播的触摸语音」掐掉，并让触摸段结束：
             * 否则待机台词/上一句触摸的 se<id> 会跟玩家点的那条语音叠在一起播（AudioSys 的
             * 人声是双单槽，触摸语音与语音页共用，不 Stop 就会两条同时在响）。 */
            interactActive = false;
            nowLines = null;
            lineTimer = -1f;
            lineWaitingVoice = false;
            lineTailStarted = false;
            idleCounter = -TouchIdleCooldownSec;
            if (boot?.Audio != null) boot.Audio.StopVoiceBox();
            EnsureVoicePanel();
            if (voicePanel == null) return;
            voicePanel.SetActive(true);
            RebuildVoiceSlots();
        }

        public void CloseVoicePage()
        {
            if (voicePanel != null) voicePanel.SetActive(false);
            voicePlayingIdx = -1;
            voiceExtraPlaying = -1;
            voicePlayLeft = 0f;
            // 双人触摸组：整组队列/高亮一并清掉，避免关页后继续换句播
            voiceGroupQueue = null; voiceGroupQueueIdx = 0;
            voiceGroupQueueRow = -1; voiceGroupQueueLineRow = -1;
            voiceGroupVoicePending = false; voiceGroupTailStarted = false;
            voiceTouchGroupPlaying = -1; voiceTouchLinePlaying = -1;
            if (boot?.Audio != null) boot.Audio.StopVoiceBox();
            idleCounter = -TouchIdleCooldownSec;      // 关页后待机重新从冷却开始计
        }

        /* 语音页版式（UI_ChaInfo/Voice 序列化真值；设计稿 1242×2688 → 本页 720×1600）：
         *   Mask       全屏 UIBak_001 × 黑 a=0.502（点击 = 关闭）
         *   Background UIBak_045（250²，m_Border=123）→ 宽撑满、高 1300×0.595=774 的圆角卡片
         *   TitleText  CommonStr 10408「声音鉴赏」→ 2026-12-04 按用户要求显示「语音鉴赏」；
         *              重字 72×0.595≈43，色 (0.30,0.28,0.52)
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
            title.text = "语音鉴赏";        // 2026-12-04 用户指定改名（原 CommonStr 10408「声音鉴赏」）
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
            if (oimg.sprite != null) { oimg.type = Image.Type.Sliced; oimg.pixelsPerUnitMultiplier = UiSliceMul; }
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
            var tc = VoiceCharOf(SelectedId);
            if (tc == null) return;
            for (int i = voiceListRoot.childCount - 1; i >= 0; i--)
            {
                var old = voiceListRoot.GetChild(i).gameObject;
                old.SetActive(false);          // Play 模式 Destroy 延迟到帧尾，先隐藏防同帧叠层
                DestroyNow(old);
            }
            voiceSlotButtons.Clear(); voiceSlotTexts.Clear();
            voiceSlotBgs.Clear(); voiceSlotIcons.Clear(); voiceSlotAccents.Clear(); voiceSlotHasAudio.Clear();
            voiceSlotDetails.Clear(); voiceSlotIds.Clear(); voiceTextMap.Clear();
            voiceExtraRows.Clear();
            // 双人触摸组浏览器（twins==1）的列表与播放队列
            voiceIsTouchBrowser = tc.twins == 1;
            voiceTouchGroups.Clear(); voiceTouchLines.Clear();
            voiceTouchGroupPlaying = -1; voiceTouchLinePlaying = -1;
            voiceGroupQueue = null; voiceGroupQueueIdx = 0;
            voiceGroupQueueRow = -1; voiceGroupQueueLineRow = -1;
            voiceGroupVoicePending = false; voiceGroupTailStarted = false;
            BuildVoiceTextMap(tc);
            voicePlayingIdx = -1;
            voiceExtraPlaying = -1;
            voicePlayLeft = 0f;
            // 全角色可用语音计数（22 槽 + extra / 双人 = 本地有音频的有声句数）；
            // 双人空态按「表里有没有有声句」判，不按本地音频（编辑器数据根可能没导出语音文件，
            // 行仍应列出、图标压暗，与 22 槽缺音频的口径一致）。
            voicePagePlayableTotal = 0;
            int twinVoicedLines = 0;
            if (voiceIsTouchBrowser)
            {
                foreach (var pool in tc.pools.Values)
                    foreach (var g in pool)
                        foreach (var l in g.lines)
                            if (l.voice > 0)
                            {
                                twinVoicedLines++;
                                if (data.ResolveVoice("se" + l.voice) != null)
                                    voicePagePlayableTotal++;
                            }
            }
            else
            {
                for (int i = 0; i < 22; i++)
                {
                    int v = i < tc.voicePage.Count ? tc.voicePage[i] : 0;
                    if (voiceDiffMode && SelectedId == 10176) v += 51;
                    if (v > 0 && data.ResolveVoice("se" + v) != null) voicePagePlayableTotal++;
                }
                for (int i = 0; i < tc.voiceExtra.Count; i++)
                    if (tc.voiceExtra[i] > 0 && data.ResolveVoice("se" + tc.voiceExtra[i]) != null)
                        voicePagePlayableTotal++;
            }
            if (voiceIsTouchBrowser ? twinVoicedLines == 0 : voicePagePlayableTotal == 0)
                AddVoiceEmptyState();
            if (voiceRowSpriteNormal == null)
                voiceRowSpriteNormal = GradientSprite("dlg_soft", VoiceRowGradLeft, VoiceRowGradRight,
                                                      new Vector4(23, 23, 23, 23));
            if (voiceRowSpriteActive == null)
                voiceRowSpriteActive = GradientSprite("dlg_soft", VoiceRowGradLeftOn, VoiceRowGradRightOn,
                                                      new Vector4(23, 23, 23, 23));
            if (voiceDiffBtn != null) voiceDiffBtn.gameObject.SetActive(!voiceIsTouchBrowser && SelectedId == 10176);
            voiceDiffMode = voiceDiffMode && !voiceIsTouchBrowser && SelectedId == 10176;

            /* 双人组合块到此分流：没有 22 槽（游戏真值就没有），改「分区 → 组 → 句」浏览器。
             * 有声句 > 0 就建行（本地缺音频只压暗图标，不隐藏行）。 */
            if (voiceIsTouchBrowser)
            {
                if (twinVoicedLines > 0) BuildTouchVoiceBrowser(tc);
                ApplyVoiceSlotHighlight();
                ApplyVoiceExtraHighlight();
                ApplyVoiceTouchHighlight();
                VoiceUnlockedCount = 0;
                return;
            }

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
                var rowRt = (RectTransform)rowGo.transform;
                rowRt.sizeDelta = new Vector2(0f, VoiceRowH);
                rowRt.pivot = new Vector2(0.5f, 1f);   // 展开台词时向下长，行顶不动
                var rowImg = rowGo.GetComponent<Image>();
                if (voiceRowSpriteNormal != null)
                {
                    rowImg.sprite = voiceRowSpriteNormal;
                    rowImg.type = Image.Type.Sliced;
                    rowImg.pixelsPerUnitMultiplier = UiSliceMul;
                }
                rowImg.color = Color.white;                     // 无锁：不再有 0.392 未解锁态
                var rowBtn = rowGo.GetComponent<Button>();
                rowBtn.targetGraphic = rowImg;
                rowBtn.transition = Selectable.Transition.None;
                rowBtn.interactable = true;                     // 全部可点（缺音频 = 点了静默）
                rowBtn.onClick.AddListener(() => PlayVoiceSlot(idx));

                // 左侧强调条（选中态才显示；真值没有这个元素 —— 纯播放器侧的"当前在播"提示，
                // 因为游戏的 VoiceObj 只有按下态，没有常亮态，实机听感上分不清在播哪条）
                var accent = new GameObject("Accent", typeof(RectTransform), typeof(Image));
                accent.transform.SetParent(rowGo.transform, false);
                var art = (RectTransform)accent.transform;
                art.anchorMin = new Vector2(0f, 0f); art.anchorMax = new Vector2(0f, 1f);
                art.pivot = new Vector2(0f, 0.5f);
                art.sizeDelta = new Vector2(5f, -8f);
                art.anchoredPosition = new Vector2(3f, 0f);
                var aimg = accent.GetComponent<Image>();
                aimg.color = VoiceRowAccent;
                aimg.raycastTarget = false;
                accent.SetActive(false);

                var pi = UiIcon("Icon", rowGo.transform, "gallery/ui/voice_play.png", new Vector2(40f, 40f));
                Anchor((RectTransform)pi.transform,
                       new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                       new Vector2(40f, 40f), new Vector2(22f, -VoiceRowH * 0.5f));
                pi.preserveAspect = true;
                // 缺音频的槽：播放图标压暗（只作提示，不影响点击）
                if (!hasAudio) pi.color = new Color(1f, 1f, 1f, 0.45f);

                var label = NewText("Text", rowGo.transform, font, 29, Color.white, TextAnchor.MiddleLeft);
                label.text = voiceLabels.TryGetValue(10601 + i, out var lb) ? lb : ("语音 " + n);
                Anchor((RectTransform)label.transform,
                       new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0.5f),
                       new Vector2(-96f, 48f), new Vector2(72f, -VoiceRowH * 0.5f));
                label.alignment = TextAnchor.MiddleLeft;

                /* 台词（选中后才展开）：挂在整行底部，行高由 ApplyVoiceSlotHighlight 按文本
                 * 首选高加长（VoiceRowH + detailH）；未选中时 SetActive(false) 且行高回到 71。 */
                var detail = NewText("Detail", rowGo.transform, font, VoiceDetailFontSize,
                                     VoiceDetailColor, TextAnchor.UpperLeft);
                detail.horizontalOverflow = HorizontalWrapMode.Wrap;
                detail.verticalOverflow = VerticalWrapMode.Truncate;
                detail.raycastTarget = false;
                var drt = (RectTransform)detail.transform;
                drt.anchorMin = new Vector2(0f, 0f); drt.anchorMax = new Vector2(1f, 0f);
                drt.pivot = new Vector2(0.5f, 0f);
                drt.sizeDelta = new Vector2(-VoiceDetailPadR - 72f, 0f);
                drt.anchoredPosition = new Vector2((72f - VoiceDetailPadR) * 0.5f, 8f);
                detail.gameObject.SetActive(false);

                voiceSlotButtons.Add(rowBtn);
                voiceSlotTexts.Add(label);
                voiceSlotBgs.Add(rowImg);
                voiceSlotIcons.Add(pi);
                voiceSlotAccents.Add(accent);
                voiceSlotHasAudio.Add(hasAudio);
                voiceSlotDetails.Add(detail);
                voiceSlotIds.Add(vid);
            }
            BuildVoiceExtraRows(tc);
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
            VoiceUnlockedCount = unlocked;
        }

        /* 【2026-12-03 #7】22 槽之后的「其他音频」：n>=23（23 胜利 / 24 败北 / 25..27 剧情 /
         * 28+ 差分·其他）。分类头行不占 22 槽语义；每行可点，走 se<id>_jp。 */
        // 白卡上的分区/空态文字必须用深紫，不能用行内台词那种浅色（实机反馈看不清）。
        static readonly Color VoiceExtraHeaderColor = new Color(0.31f, 0.294f, 0.443f, 1f);  // #4F4B71

        void AddVoiceEmptyState()
        {
            var t = NewText("VoiceEmpty", voiceListRoot, font, 24, VoiceExtraHeaderColor, TextAnchor.MiddleCenter);
            t.text = "该角色没有可用语音";
            t.raycastTarget = false;
            ((RectTransform)t.transform).sizeDelta = new Vector2(0f, 56f);
        }

        void AddVoiceExtraHeader(string text)
        {
            var t = NewText("VoiceExtraHeader", voiceListRoot, font, 24, VoiceExtraHeaderColor, TextAnchor.MiddleLeft);
            t.text = text;
            t.raycastTarget = false;
            ((RectTransform)t.transform).sizeDelta = new Vector2(0f, 42f);
        }

        void BuildVoiceExtraRows(TouchChar tc)
        {
            if (tc == null || tc.voiceExtra.Count == 0) return;
            AddVoiceExtraHeader("其他音频");
            string lastCat = null;
            for (int i = 0; i < tc.voiceExtra.Count; i++)
            {
                int n = i < tc.voiceExtraN.Count ? tc.voiceExtraN[i] : 0;
                int vid = tc.voiceExtra[i];
                string cat = n == 23 ? "胜利" : n == 24 ? "败北"
                           : (n >= 25 && n <= 27) ? "CG循环声" : "差分/其他";
                if (cat != lastCat) { AddVoiceExtraHeader(cat); lastCat = cat; }
                AddVoiceExtraRow(i, n, vid, cat);
            }
        }

        void AddVoiceExtraRow(int idx, int n, int vid, string cat)
        {
            bool hasAudio = vid > 0 && data.ResolveVoice("se" + vid) != null;
            var rowGo = new GameObject("VoiceExtra" + n, typeof(RectTransform), typeof(Image), typeof(Button));
            rowGo.transform.SetParent(voiceListRoot, false);
            var rowRt = (RectTransform)rowGo.transform;
            rowRt.sizeDelta = new Vector2(0f, VoiceRowH);
            rowRt.pivot = new Vector2(0.5f, 1f);
            var rowImg = rowGo.GetComponent<Image>();
            if (voiceRowSpriteNormal != null)
            {
                rowImg.sprite = voiceRowSpriteNormal;
                rowImg.type = Image.Type.Sliced;
                rowImg.pixelsPerUnitMultiplier = UiSliceMul;
            }
            rowImg.color = Color.white;
            var rowBtn = rowGo.GetComponent<Button>();
            rowBtn.targetGraphic = rowImg;
            rowBtn.transition = Selectable.Transition.None;
            rowBtn.interactable = true;
            rowBtn.onClick.AddListener(() => PlayVoiceExtra(idx));

            var accent = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accent.transform.SetParent(rowGo.transform, false);
            var art = (RectTransform)accent.transform;
            art.anchorMin = new Vector2(0f, 0f); art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.sizeDelta = new Vector2(5f, -8f);
            art.anchoredPosition = new Vector2(3f, 0f);
            var aimg = accent.GetComponent<Image>();
            aimg.color = VoiceRowAccent;
            aimg.raycastTarget = false;
            accent.SetActive(false);

            var pi = UiIcon("Icon", rowGo.transform, "gallery/ui/voice_play.png", new Vector2(40f, 40f));
            Anchor((RectTransform)pi.transform,
                   new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(40f, 40f), new Vector2(22f, -VoiceRowH * 0.5f));
            pi.preserveAspect = true;
            if (!hasAudio) pi.color = new Color(1f, 1f, 1f, 0.45f);

            var label = NewText("Text", rowGo.transform, font, 29, Color.white, TextAnchor.MiddleLeft);
            label.text = cat + " " + n;
            Anchor((RectTransform)label.transform,
                   new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(-96f, 48f), new Vector2(72f, -VoiceRowH * 0.5f));

            // 点击额外行也在行底展开台词/「（无文本）」，口径同 22 槽。
            var detail = NewText("Detail", rowGo.transform, font, VoiceDetailFontSize,
                                 VoiceDetailColor, TextAnchor.UpperLeft);
            detail.horizontalOverflow = HorizontalWrapMode.Wrap;
            detail.verticalOverflow = VerticalWrapMode.Truncate;
            detail.raycastTarget = false;
            var drt = (RectTransform)detail.transform;
            drt.anchorMin = new Vector2(0f, 0f); drt.anchorMax = new Vector2(1f, 0f);
            drt.pivot = new Vector2(0.5f, 0f);
            drt.sizeDelta = new Vector2(-VoiceDetailPadR - 72f, 0f);
            drt.anchoredPosition = new Vector2((72f - VoiceDetailPadR) * 0.5f, 8f);
            detail.gameObject.SetActive(false);

            voiceExtraRows.Add(new VoiceExtraRow
            {
                btn = rowBtn, bg = rowImg, icon = pi, label = label, detail = detail, accent = accent,
                n = n, id = vid, category = cat,
            });
        }

        /* ================================================================ 双人「触摸组」浏览器
         * 真值（work/out/双人模式全量逆向_2026-12-03.md）：
         *   · UI_ChaInfo 只吃 TPlayerChar，组合 id 不是玩家角色 → 游戏没有双人 22 槽语音页；
         *   · 双人的语音/文本唯一入口 = 触摸组：每次点击按 touchID 在该池内 Random 取一组
         *     （GData.GetInteractData @0x255E928），组内逐句 NextInteract（文本→emo→动作→se）；
         *   · 每句的 actorID 决定动作/表情落哪副骨，talkerID 决定气泡/列表里的说话人名。
         * 所以本页按 分区 → 组 → 句 呈现：组行 = 一次点击（可整组顺序播），句行 = 单句 se。
         * 22 槽页只留给单人（twins==0），两条路径互不影响（VoiceIsTouchBrowser 分流）。 */

        static string TouchZoneLabel(int touchID)
        {
            switch (touchID)
            {
                case 0: return "全身";
                case 1: return "胸";
                case 2: return "头";
                case 98: return "胜利";
                case 99: return "败北";
                case 100: return "待机";
                default: return "部位" + touchID;
            }
        }

        void AddVoiceTouchHeader(string text)
        {
            var t = NewText("VoiceTouchHeader", voiceListRoot, font, 24, VoiceExtraHeaderColor, TextAnchor.MiddleLeft);
            t.text = text;
            t.raycastTarget = false;
            ((RectTransform)t.transform).sizeDelta = new Vector2(0f, 42f);
        }

        /// <summary>双人页主体：按 touchID 升序（0/1/2/…/100）列分区，再列该池的每个组。</summary>
        void BuildTouchVoiceBrowser(TouchChar tc)
        {
            AddVoiceTouchHeader("触摸对白（分区 → 组 → 句）");
            var hint = NewText("VoiceTouchHint", voiceListRoot, font, 22, VoiceExtraHeaderColor, TextAnchor.UpperLeft);
            string members = "";
            var mem = SelectedTwinsMembers;
            if (mem != null && mem.Length > 0)
            {
                var names = new List<string>();
                foreach (var m in mem) names.Add(SpeakerNameOf(m));
                members = " · 成员 " + string.Join(" / ", names);
            }
            hint.text = "组合 " + SelectedId + members + "\n一次点击 = 随机一组；组内逐句（文本/表情/动作/语音）";
            hint.horizontalOverflow = HorizontalWrapMode.Wrap;
            hint.verticalOverflow = VerticalWrapMode.Truncate;
            hint.raycastTarget = false;
            ((RectTransform)hint.transform).sizeDelta = new Vector2(0f, 58f);

            var tids = new List<int>(tc.pools.Keys);
            tids.Sort();
            foreach (int tid in tids)
            {
                var pool = tc.pools[tid];
                bool anyVoiced = false;
                foreach (var g in pool)
                    foreach (var l in g.lines)
                        if (l.voice > 0) { anyVoiced = true; break; }
                if (!anyVoiced) continue;
                AddVoiceTouchHeader($"分区 {tid} · {TouchZoneLabel(tid)}");
                for (int gi = 0; gi < pool.Count; gi++)
                {
                    int voiced = 0;
                    foreach (var l in pool[gi].lines) if (l.voice > 0) voiced++;
                    if (voiced == 0) continue;
                    AddVoiceTouchGroupRow(tid, gi, pool[gi], voiced);
                    int groupRow = voiceTouchGroups.Count - 1;
                    for (int li = 0; li < pool[gi].lines.Count; li++)
                    {
                        var line = pool[gi].lines[li];
                        if (line.voice <= 0) continue;
                        AddVoiceTouchLineRow(line, groupRow, li);
                    }
                }
            }
        }

        void AddVoiceTouchGroupRow(int tid, int gi, TouchGroup g, int voiced)
        {
            int idx = voiceTouchGroups.Count;
            var rowGo = new GameObject($"VoiceTouchGroup{tid}_{gi}",
                                       typeof(RectTransform), typeof(Image), typeof(Button));
            rowGo.transform.SetParent(voiceListRoot, false);
            var rowRt = (RectTransform)rowGo.transform;
            rowRt.sizeDelta = new Vector2(0f, VoiceRowH);
            rowRt.pivot = new Vector2(0.5f, 1f);
            var rowImg = rowGo.GetComponent<Image>();
            if (voiceRowSpriteNormal != null)
            {
                rowImg.sprite = voiceRowSpriteNormal;
                rowImg.type = Image.Type.Sliced;
                rowImg.pixelsPerUnitMultiplier = UiSliceMul;
            }
            rowImg.color = Color.white;
            var rowBtn = rowGo.GetComponent<Button>();
            rowBtn.targetGraphic = rowImg;
            rowBtn.transition = Selectable.Transition.None;
            rowBtn.onClick.AddListener(() => PlayVoiceTouchGroup(idx));

            var accent = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accent.transform.SetParent(rowGo.transform, false);
            var art = (RectTransform)accent.transform;
            art.anchorMin = new Vector2(0f, 0f); art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.sizeDelta = new Vector2(5f, -8f);
            art.anchoredPosition = new Vector2(3f, 0f);
            var aimg = accent.GetComponent<Image>();
            aimg.color = VoiceRowAccent;
            aimg.raycastTarget = false;
            accent.SetActive(false);

            var pi = UiIcon("Icon", rowGo.transform, "gallery/ui/voice_play.png", new Vector2(40f, 40f));
            Anchor((RectTransform)pi.transform,
                   new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(40f, 40f), new Vector2(22f, -VoiceRowH * 0.5f));
            pi.preserveAspect = true;

            var label = NewText("Text", rowGo.transform, font, 26, Color.white, TextAnchor.MiddleLeft);
            string first = g.lines.Count > 0 && g.lines[0].talker > 0 ? SpeakerNameOf(g.lines[0].talker) : "";
            label.text = $"第{gi + 1}组 · {voiced}句" + (first.Length > 0 ? " · " + first : "");
            Anchor((RectTransform)label.transform,
                   new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(-96f, 44f), new Vector2(72f, -VoiceRowH * 0.5f));

            voiceTouchGroups.Add(new VoiceTouchGroupRow
            {
                btn = rowBtn, bg = rowImg, icon = pi, label = label, accent = accent,
                touchID = tid, gi = gi, group = g,
            });
        }

        void AddVoiceTouchLineRow(TouchLine line, int groupRow, int lineIdx)
        {
            int idx = voiceTouchLines.Count;
            var rowGo = new GameObject($"VoiceTouchLine{groupRow}_{lineIdx}",
                                       typeof(RectTransform), typeof(Image), typeof(Button));
            rowGo.transform.SetParent(voiceListRoot, false);
            var rowRt = (RectTransform)rowGo.transform;
            rowRt.sizeDelta = new Vector2(0f, VoiceRowH);
            rowRt.pivot = new Vector2(0.5f, 1f);
            var rowImg = rowGo.GetComponent<Image>();
            if (voiceRowSpriteNormal != null)
            {
                rowImg.sprite = voiceRowSpriteNormal;
                rowImg.type = Image.Type.Sliced;
                rowImg.pixelsPerUnitMultiplier = UiSliceMul;
            }
            rowImg.color = Color.white;
            var rowBtn = rowGo.GetComponent<Button>();
            rowBtn.targetGraphic = rowImg;
            rowBtn.transition = Selectable.Transition.None;
            rowBtn.onClick.AddListener(() => PlayVoiceTouchLine(idx));

            var accent = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accent.transform.SetParent(rowGo.transform, false);
            var art = (RectTransform)accent.transform;
            /* 【2026-12-04】强调条是**左侧 5px 竖条**，横向必须锚在左边缘（0,1），
             * 否则 anchorMax.x=1 会让它跟着父宽拉伸 → sizeDelta.x=5 变成「父宽+5」，
             * 整行被 VoiceRowAccent(#FFE9A8) 铺满。它画在行底图之上、文字之下，
             * 表现就是"双人语音页整行淡黄高亮"（选中渐变被它盖住，改了也看不出效果）。
             * 其余三处（22 槽 / 其他音频 / 组行）本来就是 (0,1)，只有这里写错。 */
            art.anchorMin = new Vector2(0f, 0f); art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.sizeDelta = new Vector2(5f, -8f);
            art.anchoredPosition = new Vector2(3f, 0f);
            var aimg = accent.GetComponent<Image>();
            aimg.color = VoiceRowAccent;
            aimg.raycastTarget = false;
            accent.SetActive(false);

            var pi = UiIcon("Icon", rowGo.transform, "gallery/ui/voice_play.png", new Vector2(32f, 32f));
            Anchor((RectTransform)pi.transform,
                   new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(32f, 32f), new Vector2(46f, -VoiceRowH * 0.5f));
            pi.preserveAspect = true;
            bool hasAudio = line.voice > 0 && data.ResolveVoice("se" + line.voice) != null;
            if (!hasAudio) pi.color = new Color(1f, 1f, 1f, 0.45f);

            var label = NewText("Text", rowGo.transform, font, 24, Color.white, TextAnchor.MiddleLeft);
            string name = line.talker > 0 ? SpeakerNameOf(line.talker) : "";
            string text = string.IsNullOrEmpty(line.text) ? "（无文本）" : line.text;
            label.text = (name.Length > 0 ? "【" + name + "】" : "") + text;
            // 行内只显示一行：横向换行 + 纵向 Truncate（行高固定 71，超出部分裁掉；
            // 完整台词在点击后的 Detail 里给出）。
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            Anchor((RectTransform)label.transform,
                   new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0.5f),
                   new Vector2(-104f, 48f), new Vector2(88f, -VoiceRowH * 0.5f));

            // 点击展开全文（行标签会被截断；详情同时给出 se 编号，便于核对音频）
            var detail = NewText("Detail", rowGo.transform, font, VoiceDetailFontSize,
                                 VoiceDetailColor, TextAnchor.UpperLeft);
            detail.horizontalOverflow = HorizontalWrapMode.Wrap;
            detail.verticalOverflow = VerticalWrapMode.Truncate;
            detail.raycastTarget = false;
            var drt = (RectTransform)detail.transform;
            drt.anchorMin = new Vector2(0f, 0f); drt.anchorMax = new Vector2(1f, 0f);
            drt.pivot = new Vector2(0.5f, 0f);
            drt.sizeDelta = new Vector2(-VoiceDetailPadR - 88f, 0f);
            drt.anchoredPosition = new Vector2((88f - VoiceDetailPadR) * 0.5f, 8f);
            detail.gameObject.SetActive(false);

            voiceTouchLines.Add(new VoiceTouchLineRow
            {
                btn = rowBtn, bg = rowImg, icon = pi, label = label, detail = detail, accent = accent,
                line = line, groupRow = groupRow, hasAudio = hasAudio,
            });
        }

        /// <summary>组内第 k 条有声句对应的句行（播放高亮用）。</summary>
        int FindVoiceTouchLineRow(int groupRow, int k)
        {
            int seen = 0;
            for (int i = 0; i < voiceTouchLines.Count; i++)
            {
                if (voiceTouchLines[i].groupRow != groupRow) continue;
                if (seen == k) return i;
                seen++;
            }
            return -1;
        }

        /// <summary>整组顺序播（= 一次点击的完整音频序列；句间 0.5 s，与 NextInteract 同口径）。</summary>
        public void PlayVoiceTouchGroup(int i)
        {
            if (i < 0 || i >= voiceTouchGroups.Count) return;
            var row = voiceTouchGroups[i];
            voiceGroupQueue = new List<TouchLine>();
            foreach (var l in row.group.lines) if (l.voice > 0) voiceGroupQueue.Add(l);
            voiceGroupQueueIdx = 0;
            voiceGroupQueueRow = i;
            voiceGroupQueueLineRow = -1;
            voiceTouchGroupPlaying = i;
            voiceTouchLinePlaying = -1;
            voicePlayingIdx = -1;
            voiceExtraPlaying = -1;
            voicePlayLeft = 0f;
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
            if (voiceGroupQueue.Count == 0)
            {
                voiceGroupQueue = null;
                voiceTouchGroupPlaying = -1;
                ApplyVoiceTouchHighlight();
                return;
            }
            PlayNextVoiceGroupLine();
        }

        /// <summary>单句播（只放这一句的 se，不改变组队列）。</summary>
        public void PlayVoiceTouchLine(int i)
        {
            if (i < 0 || i >= voiceTouchLines.Count) return;
            voiceGroupQueue = null; voiceGroupQueueIdx = 0; voiceGroupQueueRow = -1;
            voiceGroupVoicePending = false; voiceGroupTailStarted = false;
            voiceTouchGroupPlaying = -1;
            voiceTouchLinePlaying = i;
            voicePlayingIdx = -1;
            voiceExtraPlaying = -1;
            PlayVoiceClip(voiceTouchLines[i].line.voice);
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
            ApplyVoiceTouchHighlight();
        }

        void PlayNextVoiceGroupLine()
        {
            if (voiceGroupQueue == null || voiceGroupQueueIdx >= voiceGroupQueue.Count)
            {
                voiceGroupQueue = null; voiceGroupQueueIdx = 0;
                voiceGroupQueueRow = -1; voiceGroupQueueLineRow = -1;
                voiceGroupVoicePending = false;
                voiceGroupTailStarted = false;
                voiceTouchGroupPlaying = -1; voiceTouchLinePlaying = -1;
                voicePlayLeft = 0f;
                ApplyVoiceTouchHighlight();
                return;
            }
            var line = voiceGroupQueue[voiceGroupQueueIdx];
            int li = FindVoiceTouchLineRow(voiceGroupQueueRow, voiceGroupQueueIdx);
            voiceGroupQueueIdx++;
            voiceGroupQueueLineRow = li;
            voiceTouchLinePlaying = li;
            ApplyVoiceTouchHighlight();
            PlayVoiceClip(line.voice);
        }

        /// <summary>播一条 se（时长未知时交给 IsVoicePlaying 完播检测，播完再 0.5 s 收尾）。
        /// 无音频也走 1.5 s + 0.5 s 的短计时，保证整组不卡死。</summary>
        void PlayVoiceClip(int vid)
        {
            var sys = boot != null ? boot.Audio : null;
            string name = "se" + vid;
            string rel = data.ResolveVoice(name);
            lastVoiceRel = rel ?? "";
            if (rel == null || sys == null)
            {
                Debug.Log($"[TKFM] [voice] {name} 无音频");
                voicePlayLeft = 1.5f + TouchLineTailSec;
                voiceGroupVoicePending = false;
                voiceGroupTailStarted = true;     // 无音频：直接走短计时，不再加尾巴
                return;
            }
            sys.StopVoiceBox();
            sys.PlayVoice(name);
            float d = data.DurationOf(rel);
            voicePlayLeft = d > 0.05f ? d : 0f;   // 0 = 未知，由 TickVoicePlayback 轮询完播
            voiceGroupVoicePending = true;
            voiceGroupTailStarted = false;
        }

        void ApplyVoiceTouchHighlight()
        {
            for (int i = 0; i < voiceTouchGroups.Count; i++)
            {
                var r = voiceTouchGroups[i];
                bool on = i == voiceTouchGroupPlaying;
                if (r.bg != null && voiceRowSpriteActive != null && voiceRowSpriteNormal != null)
                    r.bg.sprite = on ? voiceRowSpriteActive : voiceRowSpriteNormal;
                if (r.accent != null) r.accent.SetActive(on);
                if (r.icon != null)
                {
                    r.icon.color = on ? Color.white : new Color(1f, 1f, 1f, 0.85f);
                    r.icon.rectTransform.localScale = on ? new Vector3(1.18f, 1.18f, 1f) : Vector3.one;
                }
                if (r.label != null) r.label.color = on ? VoiceLabelOn : Color.white;
            }
            for (int i = 0; i < voiceTouchLines.Count; i++)
            {
                var r = voiceTouchLines[i];
                bool on = i == voiceTouchLinePlaying;
                if (r.bg != null && voiceRowSpriteActive != null && voiceRowSpriteNormal != null)
                    r.bg.sprite = on ? voiceRowSpriteActive : voiceRowSpriteNormal;
                if (r.accent != null) r.accent.SetActive(on);
                if (r.icon != null)
                {
                    r.icon.color = on ? Color.white : new Color(1f, 1f, 1f, r.hasAudio ? 0.85f : 0.45f);
                    r.icon.rectTransform.localScale = on ? new Vector3(1.18f, 1.18f, 1f) : Vector3.one;
                }
                if (r.label != null) r.label.color = on ? VoiceLabelOn : Color.white;
                ApplyVoiceTouchDetail(i, on);
            }
        }

        void ApplyVoiceTouchDetail(int i, bool on)
        {
            if (i < 0 || i >= voiceTouchLines.Count) return;
            var row = voiceTouchLines[i];
            if (row.detail == null || row.bg == null) return;
            var rowRt = (RectTransform)row.bg.transform;
            if (!on)
            {
                if (row.detail.gameObject.activeSelf) row.detail.gameObject.SetActive(false);
                rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH);
                return;
            }
            string text = row.line.text;
            string meta = "se" + row.line.voice + " · 分区 " + voiceTouchGroups[row.groupRow].touchID;
            row.detail.text = (string.IsNullOrEmpty(text) ? "（无文本）" : text) + "\n" + meta;
            float w = ((RectTransform)voiceListRoot).rect.width - 88f - VoiceDetailPadR;
            if (w < 200f) w = VoiceListInnerW - 88f - VoiceDetailPadR;
            float h = Mathf.Clamp(PreferredTextHeight(row.detail, row.detail.text, w) + 10f, 32f, 128f);
            var drt = (RectTransform)row.detail.transform;
            drt.sizeDelta = new Vector2(-VoiceDetailPadR - 88f, h - 8f);
            row.detail.gameObject.SetActive(true);
            rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH + h);
        }

        // ---- 双人触摸组：冒烟/诊断钩子 ----
        public bool VoiceIsTouchBrowser => voiceIsTouchBrowser;
        public int VoiceTouchGroupCount => voiceTouchGroups.Count;
        public int VoiceTouchLineCount => voiceTouchLines.Count;
        public int VoiceTouchPlayingGroup => voiceTouchGroupPlaying;
        public int VoiceTouchPlayingLine => voiceTouchLinePlaying;
        public int VoiceTouchGroupLineCount(int i)
        {
            if (i < 0 || i >= voiceTouchGroups.Count) return 0;
            int n = 0;
            foreach (var l in voiceTouchGroups[i].group.lines) if (l.voice > 0) n++;
            return n;
        }
        public string VoiceTouchGroupLabel(int i)
            => i >= 0 && i < voiceTouchGroups.Count && voiceTouchGroups[i].label != null
               ? voiceTouchGroups[i].label.text : "";
        public string VoiceTouchLineLabel(int i)
            => i >= 0 && i < voiceTouchLines.Count && voiceTouchLines[i].label != null
               ? voiceTouchLines[i].label.text : "";
        public string VoiceTouchLineDetailText(int i)
            => i >= 0 && i < voiceTouchLines.Count && voiceTouchLines[i].detail != null
               && voiceTouchLines[i].detail.gameObject.activeSelf
               ? voiceTouchLines[i].detail.text : "";
        public bool VoiceTouchGroupHighlighted(int i)
            => i >= 0 && i < voiceTouchGroups.Count && i == voiceTouchGroupPlaying
               && voiceTouchGroups[i].accent != null && voiceTouchGroups[i].accent.activeSelf;
        public bool VoiceTouchLineHighlighted(int i)
            => i >= 0 && i < voiceTouchLines.Count && i == voiceTouchLinePlaying
               && voiceTouchLines[i].accent != null && voiceTouchLines[i].accent.activeSelf;
        public int[] VoiceTouchGroupTouchIds
        {
            get
            {
                var ids = new List<int>();
                foreach (var g in voiceTouchGroups) if (!ids.Contains(g.touchID)) ids.Add(g.touchID);
                return ids.ToArray();
            }
        }
        public void PlayVoiceTouchGroupForTest(int i) => PlayVoiceTouchGroup(i);
        public void PlayVoiceTouchLineForTest(int i) => PlayVoiceTouchLine(i);
        /// <summary>冒烟驱动：edit-mode 里 Time.unscaledDeltaTime 不可控，用手泵推进语音计时。</summary>
        public void PumpVoiceForTest(float dt) => TickVoicePlaybackInternal(dt);

        public void PlayVoiceExtra(int idx)
        {
            if (idx < 0 || idx >= voiceExtraRows.Count) return;
            var row = voiceExtraRows[idx];
            string name = "se" + row.id;
            string rel = data.ResolveVoice(name);
            voicePlayingIdx = -1;
            voiceExtraPlaying = idx;
            // 双人组浏览器与 22 槽/extra 互斥：清掉组队列与句行高亮
            voiceGroupQueue = null; voiceGroupQueueIdx = 0;
            voiceGroupQueueRow = -1; voiceGroupQueueLineRow = -1;
            voiceGroupVoicePending = false; voiceGroupTailStarted = false;
            voiceTouchGroupPlaying = -1; voiceTouchLinePlaying = -1;
            voicePlayLeft = 0f;
            lastVoiceRel = rel ?? "";
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
            if (rel == null || boot?.Audio == null)
            {
                Debug.Log($"[TKFM] [voice] extra {name} 无音频");
                return;
            }
            boot.Audio.StopVoiceBox();
            boot.Audio.PlayVoice(name);
            float d = data.DurationOf(rel);
            voicePlayLeft = d > 0.05f ? d : 3f;
        }

        void ApplyVoiceExtraHighlight()
        {
            for (int i = 0; i < voiceExtraRows.Count; i++)
            {
                var row = voiceExtraRows[i];
                bool on = i == voiceExtraPlaying;
                if (row.bg != null && voiceRowSpriteActive != null && voiceRowSpriteNormal != null)
                    row.bg.sprite = on ? voiceRowSpriteActive : voiceRowSpriteNormal;
                if (row.accent != null) row.accent.SetActive(on);
                if (row.icon != null)
                {
                    bool has = row.id > 0 && data.ResolveVoice("se" + row.id) != null;
                    row.icon.color = on ? Color.white : new Color(1f, 1f, 1f, has ? 1f : 0.45f);
                    row.icon.rectTransform.localScale = on ? new Vector3(1.18f, 1.18f, 1f) : Vector3.one;
                }
                if (row.label != null) row.label.color = on ? VoiceLabelOn : Color.white;
                ApplyVoiceExtraDetail(i, on);
            }
        }

        /// <summary>额外行展开/收起台词（点击播放即展开；无文本显示「（无文本）」）。</summary>
        void ApplyVoiceExtraDetail(int i, bool on)
        {
            if (i < 0 || i >= voiceExtraRows.Count) return;
            var row = voiceExtraRows[i];
            if (row.detail == null || row.bg == null) return;
            var rowRt = (RectTransform)row.bg.transform;
            if (!on)
            {
                if (row.detail.gameObject.activeSelf) row.detail.gameObject.SetActive(false);
                rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH);
                return;
            }
            string text = VoiceTextOf(row.id);
            bool has = !string.IsNullOrEmpty(text);
            row.detail.text = has ? text : "（无文本）";
            row.detail.color = has ? VoiceDetailColor : VoiceDetailEmptyColor;
            float w = ((RectTransform)voiceListRoot).rect.width - 72f - VoiceDetailPadR;
            if (w < 200f) w = VoiceListInnerW - 72f - VoiceDetailPadR;
            float h = Mathf.Clamp(PreferredTextHeight(row.detail, row.detail.text, w) + 10f, 32f, 96f);
            var drt = (RectTransform)row.detail.transform;
            drt.sizeDelta = new Vector2(-VoiceDetailPadR - 72f, h - 8f);
            row.detail.gameObject.SetActive(true);
            rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH + h);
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
            var tc = VoiceCharOf(SelectedId);
            if (tc == null || idx < 0 || idx >= tc.voicePage.Count) return;
            int vid = tc.voicePage[idx];
            if (voiceDiffMode && SelectedId == 10176) vid += 51;
            var sys = boot != null ? boot.Audio : null;
            string name = "se" + vid;
            string rel = data.ResolveVoice(name);
            voicePlayingIdx = idx;          // 先记播放槽（edit-mode 无 Audio 也保留观测值）
            voiceExtraPlaying = -1;
            // 双人组浏览器与 22 槽/extra 互斥：清掉组队列与句行高亮
            voiceGroupQueue = null; voiceGroupQueueIdx = 0;
            voiceGroupQueueRow = -1; voiceGroupQueueLineRow = -1;
            voiceGroupVoicePending = false; voiceGroupTailStarted = false;
            voiceTouchGroupPlaying = -1; voiceTouchLinePlaying = -1;
            voicePlayLeft = 0f;
            lastVoiceRel = rel ?? "";
            if (rel == null || sys == null)
            {
                ApplyVoiceSlotHighlight();  // 仍高亮（让玩家看到"点到了哪一条"）
                ApplyVoiceExtraHighlight();
                Debug.Log($"[TKFM] [voice] {name} 无音频");
                return;
            }
            sys.StopVoiceBox();
            sys.PlayVoice(name);
            // 高亮时长 = 该条语音时长（缺时长按 3 s）→ TickVoicePlayback 到点清掉
            float d = data.DurationOf(rel);
            voicePlayLeft = d > 0.05f ? d : 3f;
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
        }

        /* 语音 → 台词表（2026-12-02 #6）：同一角色所有触摸行里，voiceID 相同的行带上
         * InteractiveStr 的 sc 台词。语音页槽 (cid*100+n) 与触摸行共用 voiceID 时就能显示；
         * 全量 5830 槽里 1596 槽有文本（27.4%），其余是游戏里本来就没有对应台词文本的语音。 */
        void BuildVoiceTextMap(TouchChar tc)
        {
            voiceTextMap.Clear();
            if (tc == null) return;
            foreach (var pool in tc.pools.Values)
                foreach (var g in pool)
                    foreach (var l in g.lines)
                    {
                        if (l.voice <= 0 || string.IsNullOrEmpty(l.text)) continue;
                        if (!voiceTextMap.ContainsKey(l.voice)) voiceTextMap[l.voice] = l.text;
                    }
        }

        /// <summary>某个 voiceID 的台词；null = 无文本（语音页显示「（无文本）」）。</summary>
        public string VoiceTextOf(int vid)
            => vid > 0 && voiceTextMap.TryGetValue(vid, out var s) ? s : null;

        /// <summary>第 idx 槽的 voiceID（含 10176 差分套偏移），冒烟断言用。</summary>
        public int VoiceSlotId(int idx)
            => idx >= 0 && idx < voiceSlotIds.Count ? voiceSlotIds[idx] : 0;

        /// <summary>第 idx 槽当前展开的台词（未展开/未选中 = ""）。冒烟断言用。</summary>
        public string VoiceSlotDetailText(int idx)
            => idx >= 0 && idx < voiceSlotDetails.Count && voiceSlotDetails[idx].gameObject.activeSelf
               ? voiceSlotDetails[idx].text : "";

        /// <summary>第 idx 槽的行高（展开台词时会 > VoiceRowH）。</summary>
        public float VoiceSlotHeight(int idx)
            => idx >= 0 && idx < voiceSlotBgs.Count ? ((RectTransform)voiceSlotBgs[idx].transform).sizeDelta.y : 0f;

        /* 选中态视觉（用户反馈 #3）：底图换亮一档的渐变 + 左侧白强调条 + 播放图标满白放大，
         * 其余槽回到常态（缺音频的图标仍压暗）。整表重刷，22 条成本可忽略。
         * 【2026-12-02 #6】选中槽同时向下展开台词（无文本也展开，写「（无文本）」）。 */
        void ApplyVoiceSlotHighlight()
        {
            for (int i = 0; i < voiceSlotBgs.Count; i++)
            {
                bool on = i == voicePlayingIdx;
                var bg = voiceSlotBgs[i];
                if (bg != null && voiceRowSpriteActive != null && voiceRowSpriteNormal != null)
                    bg.sprite = on ? voiceRowSpriteActive : voiceRowSpriteNormal;
                if (i < voiceSlotAccents.Count && voiceSlotAccents[i] != null)
                    voiceSlotAccents[i].SetActive(on);
                if (i < voiceSlotIcons.Count && voiceSlotIcons[i] != null)
                {
                    var ic = voiceSlotIcons[i];
                    bool has = i < voiceSlotHasAudio.Count && voiceSlotHasAudio[i];
                    ic.color = on ? Color.white : new Color(1f, 1f, 1f, has ? 1f : 0.45f);
                    ic.rectTransform.localScale = on ? new Vector3(1.18f, 1.18f, 1f) : Vector3.one;
                }
                if (i < voiceSlotTexts.Count && voiceSlotTexts[i] != null)
                    voiceSlotTexts[i].color = on ? VoiceLabelOn : Color.white;
                ApplyVoiceSlotDetail(i, on);
            }
        }

        /// <summary>展开/收起某槽的台词行，并同步行高（其余槽不变）。</summary>
        void ApplyVoiceSlotDetail(int i, bool on)
        {
            if (i < 0 || i >= voiceSlotDetails.Count) return;
            var rowRt = (RectTransform)voiceSlotBgs[i].transform;
            var detail = voiceSlotDetails[i];
            if (!on)
            {
                if (detail.gameObject.activeSelf) detail.gameObject.SetActive(false);
                rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH);
                return;
            }
            int vid = i < voiceSlotIds.Count ? voiceSlotIds[i] : 0;
            string text = VoiceTextOf(vid);
            bool has = !string.IsNullOrEmpty(text);
            detail.text = has ? text : "（无文本）";
            detail.color = has ? VoiceDetailColor : VoiceDetailEmptyColor;
            // 行内可用宽 = 卡宽 - 左对齐 72 - 右留白；按首选高加长（夹在 1~3 行之间）
            float w = ((RectTransform)voiceListRoot).rect.width - 72f - VoiceDetailPadR;
            if (w < 200f) w = VoiceListInnerW - 72f - VoiceDetailPadR;   // 布局未算完时的兜底
            float h = Mathf.Clamp(PreferredTextHeight(detail, detail.text, w) + 10f, 32f, 96f);
            var drt = (RectTransform)detail.transform;
            drt.sizeDelta = new Vector2(-VoiceDetailPadR - 72f, h - 8f);
            detail.gameObject.SetActive(true);
            rowRt.sizeDelta = new Vector2(rowRt.sizeDelta.x, VoiceRowH + h);
        }

        // 语音播放态刷新：到点清高亮；整组队列到点换下一句
        void TickVoicePlayback() => TickVoicePlaybackInternal(Time.unscaledDeltaTime);

        void TickVoicePlaybackInternal(float dt)
        {
            /* 双人整组队列：voicePlayLeft = 音长（0 = 时长未知）+ 0.5 s 收尾。
             * 【2026-12-03】与触摸 TickInteract 同口径：语音还在播/还在装载（IsVoicePlaying）
             * 就不换句，播完再走 0.5 s；无音频的句子用 PlayVoiceClip 的 1.5 s 兜底计时。 */
            if (voiceGroupQueue != null && voiceGroupQueueRow >= 0)
            {
                if (voicePlayLeft > 0f)
                {
                    voicePlayLeft -= dt;
                    if (voicePlayLeft > 0f) return;
                }
                if (voiceGroupVoicePending)
                {
                    if (VoicePlayingNow()) { voicePlayLeft = 0f; return; }   // 没播完 → 计时停在 0
                    voiceGroupVoicePending = false;
                }
                if (!voiceGroupTailStarted)
                {
                    voiceGroupTailStarted = true;
                    voicePlayLeft = TouchLineTailSec;   // 一次性 0.5 s 收尾
                    return;
                }
                voicePlayLeft = 0f;
                PlayNextVoiceGroupLine();
                return;
            }
            bool any = voicePlayingIdx >= 0 || voiceExtraPlaying >= 0 || voiceTouchLinePlaying >= 0;
            if (!any || voicePlayLeft <= 0f) return;
            voicePlayLeft -= dt;
            if (voicePlayLeft > 0f) return;
            // 单条试听：时长表没值/装载慢时高亮也别提前熄（真值 IsVoicePlaying 口径）
            if (VoicePlayingNow())
            {
                voicePlayLeft = 0.2f;
                return;
            }
            voicePlayLeft = 0f;
            if (!VoicePageVisible)
            {
                voicePlayingIdx = -1; voiceExtraPlaying = -1; voiceTouchLinePlaying = -1;
                return;
            }
            voicePlayingIdx = -1;
            voiceExtraPlaying = -1;
            voiceTouchLinePlaying = -1;
            ApplyVoiceSlotHighlight();
            ApplyVoiceExtraHighlight();
            ApplyVoiceTouchHighlight();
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
        const float VoiceListInnerW = 678f - VoiceRowPadX * 2f;   // 列表内容宽 616（行实际宽）
        // 语音台词（2026-12-02 #6）：字号 22（≈38 设计px）、行高按 Noto 1.44、左右与标签对齐
        const int VoiceDetailFontSize = 22;
        const float VoiceDetailPadR = 18f;
        static readonly Color VoiceDetailColor = new Color(0.906f, 0.882f, 0.973f, 1f);  // #E7E1F8
        static readonly Color VoiceDetailEmptyColor = new Color(0.72f, 0.70f, 0.82f, 1f); // 「（无文本）」压暗
        // VOICE_UNUSED_ALPHA=0.392（未解锁行的灰显）随羁绊锁一起删除（2026-12-01）。
        // 语音行渐变（BtnPlay 的 UIEffect.GradientColor 真值：左深紫 → 右亮紫，横向）
        static readonly Color VoiceRowGradLeft = new Color(0.173f, 0.102f, 0.263f, 1f);
        static readonly Color VoiceRowGradRight = new Color(0.376f, 0.318f, 0.678f, 1f);
        // 选中态（播放器侧新增，无游戏真值）：**压暗**一档 + 左侧金强调条 + 图标放大/字色提亮。
        // 【2026-12-03 实机反馈】旧值比常态更亮（右端 #8A76F2），展开的台词（#E7E1F8）压在上面
        // 看不清；改成同色系压暗（左 #25173A → 右 #493A79），浅色文字对比 ≈7:1。
        static readonly Color VoiceRowGradLeftOn = new Color(0.145f, 0.086f, 0.227f, 1f);
        static readonly Color VoiceRowGradRightOn = new Color(0.286f, 0.227f, 0.475f, 1f);
        static readonly Color VoiceRowAccent = new Color(1f, 0.914f, 0.659f, 1f);   // #FFE9A8
        static readonly Color VoiceLabelOn = new Color(1f, 0.949f, 0.816f, 1f);     // #FFF2D0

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
