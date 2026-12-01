// 设备端解析管线 · P2 page_scripts + P4 gallery.json（import_parse_pipeline_plan_2026-11-15.md）。
//
// 移植源 = PC 侧 build_gallery.py（main 流程的设备端等价物）。
// 差异口径（设备端）：
//   - 剧本来源 = P1 解析的 avgdata bundle 全量（2274 个），不是 PC 的 index.json/avg_scripts.json；
//     cat/lines/cmds/cgRefs/entries 直接从 SavgScript 现算（export_scripttext.py 同规则）。
//   - page_ok（web atlas 自洽）设备端没有 web 资产，等价物 = 页键存在于 manifest.pages
//     （L2a 全量化的页 = 本地 bundle 里真的有的页）。
//   - preview/portrait 以“导出计划/实际落盘”为准（cgPreviewExists/portraitIds 两个探针），
//     P9 落盘后 RefreshPaths 用 File.Exists 复核（PC = 写 JSON 时查文件）。
// 消费端契约 = CgGallery.cs 的 gallery.json v2（characters/cgs/filters/stats/chars）。
// 本文件禁止引用 UnityEngine / UnityEditor。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TkfmPlayer
{
    public static class CgGalleryBuilder
    {
        public const int Version = 2;

        // 特殊剧情 NPC（服务生 哈比 / 牛女 米诺 / 黑暗决斗者）：不进图鉴（2026-11-07 用户确认）
        public static readonly int[] ExcludeCharIds = { 29151, 42001, 47375 };
        const int Protagonist = 1;

        static readonly IReadOnlyDictionary<int, string> RareLabel =
            new Dictionary<int, string> { { 0, "N" }, { 1, "R" }, { 2, "SR" }, { 3, "SSR" }, { 4, "SSR" }, { 5, "SSR" } };
        static readonly IReadOnlyDictionary<int, string> PropLabel =
            new Dictionary<int, string> { { 1, "火" }, { 2, "水" }, { 3, "风" }, { 4, "光" }, { 5, "暗" } };
        static readonly IReadOnlyDictionary<int, string> KindLabel =
            new Dictionary<int, string> { { 1, "攻击" }, { 2, "守护" }, { 3, "治疗" }, { 4, "辅助" }, { 5, "妨碍" } };

        /// <summary>P2：扫描全部剧本的 op16 → page↔script 映射真值。</summary>
        public sealed class PageScriptMap
        {
            /// <summary>页号 → 剧本号（manifest.page_scripts 契约：键 = cgNNNNN）。</summary>
            public readonly Dictionary<int, int> ByPage = new Dictionary<int, int>();
            /// <summary>剧本号 → 主页面号（首个 op16 args[7]==1，gallery cgs[].page 真值）。</summary>
            public readonly Dictionary<int, int> PrimaryOf = new Dictionary<int, int>();
            /// <summary>剧本号 → op16 引用的全部页号（升序）。</summary>
            public readonly Dictionary<int, int[]> CgRefs = new Dictionary<int, int[]>();
        }

        public static PageScriptMap ScanOp16(IEnumerable<SavgScript> scripts)
        {
            var refs = new Dictionary<int, List<int>>();      // page → sids
            var map = new PageScriptMap();
            foreach (var s in scripts)
            {
                var seen = new SortedSet<int>();
                foreach (var c in s.Cmds)
                {
                    if (c.Length < 3 || c[1] != 16 || c[2] == 0) continue;
                    int page = c[2];                       // args[0] = CG 页号
                    seen.Add(page);
                    if (!refs.TryGetValue(page, out var l)) refs[page] = l = new List<int>();
                    l.Add(s.Sid);
                    if (c.Length > 9 && c[9] == 1 && !map.PrimaryOf.ContainsKey(page))
                        map.PrimaryOf[page] = s.Sid;       // args[7] == 1 = 正片开场的“主页面”标记
                }
                if (seen.Count > 0) map.CgRefs[s.Sid] = seen.ToArray();
            }
            // 页 → 剧本：主页面剧本优先；否则 cat=cg（10000..18999）最小号；再否则最小号。
            foreach (var kv in refs)
            {
                int page = kv.Key;
                var sids = kv.Value;
                if (map.PrimaryOf.TryGetValue(page, out var prim) && sids.Contains(prim))
                    map.ByPage[page] = prim;
                else
                {
                    var cg = sids.Where(x => x >= 10000 && x < 19000).ToArray();
                    IEnumerable<int> pool = cg.Length > 0 ? cg : sids;
                    map.ByPage[page] = pool.Min();
                }
            }
            return map;
        }

        /// <summary>
        /// 组装 gallery.json（v2）。返回（json 文本, 角色数, 槽位数）。
        /// portraitIds = 已有/确定落盘 gallery/chars/<id>.png 的角色；
        /// native = (charID, slot) → cgpack 贴图名（cgsNNNNN_N[[_m]]，非 _m 优先），
        ///          确定会由 P9 落盘；落盘后 RefreshPaths 以实际文件复核。
        /// </summary>
        public static (string Json, int Chars, int Slots) Build(
            IReadOnlyDictionary<int, CgCharRow> charRows,
            IReadOnlyDictionary<int, string[]> namesSc,
            IReadOnlyDictionary<int, string[]> namesJp,
            CgPacketTables.FemdomTable femdom,
            IReadOnlyDictionary<int, string> femdomStr,
            IReadOnlyDictionary<string, string> textSc,
            IReadOnlyList<SavgScript> scripts,
            PageScriptMap op16,
            ICollection<string> pageKeys,
            ICollection<int> portraitIds,
            IReadOnlyDictionary<(int, int), string> native,
            List<(string sid, string reason)> skipped)
        {
            return Build(charRows, namesSc, namesJp, femdom, femdomStr, textSc, scripts, op16, pageKeys,
                         portraitIds, native, skipped, null, null);
        }

        /// <summary>spine 分类页输入（设备端 = cb bundle 扫描结果，见 CgDevicePipeline.ScanCbSpines）。</summary>
        public sealed class SpineIndex
        {
            /// <summary>cb 号 → bundle 文件名。</summary>
            public readonly Dictionary<int, string> Bundle = new Dictionary<int, string>();
            /// <summary>cb 号 → prefab 名列表（cb&lt;号&gt;_0/_1/_2；皮肤容器可能是别的号）。</summary>
            public readonly Dictionary<int, List<string>> Prefabs = new Dictionary<int, List<string>>();
            /// <summary>cb 号 → 双人合并骨的成员 ID（model_&lt;成员ID&gt;；非双人为空表）。</summary>
            public readonly Dictionary<int, List<int>> TwinsMembers = new Dictionary<int, List<int>>();
        }

        public static (string Json, int Chars, int Slots) Build(
            IReadOnlyDictionary<int, CgCharRow> charRows,
            IReadOnlyDictionary<int, string[]> namesSc,
            IReadOnlyDictionary<int, string[]> namesJp,
            CgPacketTables.FemdomTable femdom,
            IReadOnlyDictionary<int, string> femdomStr,
            IReadOnlyDictionary<string, string> textSc,
            IReadOnlyList<SavgScript> scripts,
            PageScriptMap op16,
            ICollection<string> pageKeys,
            ICollection<int> portraitIds,
            IReadOnlyDictionary<(int, int), string> native,
            List<(string sid, string reason)> skipped,
            SpineIndex spineIndex,
            ICollection<int> portraitDiskIds)
        {
            var rplus = new HashSet<int>(charRows.Where(kv => kv.Value.Rare >= 1).Select(kv => kv.Key));
            var byShort = new Dictionary<string, List<int>>();
            foreach (var cid in rplus)
            {
                if (!namesSc.TryGetValue(cid, out var arr) || arr.Length == 0) continue;
                string s = ShortName(arr[0]);
                if (s.Length == 0) continue;
                if (!byShort.TryGetValue(s, out var l)) byShort[s] = l = new List<int>();
                l.Add(cid);
            }

            int MapChar(int cid)
            {
                if (cid == Protagonist) return 0;
                foreach (var q in new[] { cid, cid - 40000 })
                    if (q != Protagonist && rplus.Contains(q)) return q;
                if (!namesSc.TryGetValue(cid, out var arr) || arr.Length == 0) return 0;
                string s = ShortName(arr[0]);
                if (s.Length == 0 || !byShort.TryGetValue(s, out var cand) || cand.Count == 0) return 0;
                int best = cand[0];
                foreach (var x in cand)
                    if (Math.Abs(x - cid) < Math.Abs(best - cid)) best = x;
                return best;
            }

            // 2026-11-25：剧本→角色归属真值 = Femdom_C 房间反查（doneAvgID→cid），
            // 与 PC 侧 build_gallery.py 同口径。官方 9 个 CG 剧本的 actor id 错位：
            // 复活兔撒旦 10027 的 savg10271/10272 entries=[50002]（本尊 10002 的 NPC 号）、
            // 花嫁伊布力斯 10081 的 savg10811..10813 entries=[50003]（10003 的号）。
            // 这 6 个错位角色中，10052/10075/10110/10189 另有正常参演剧本进 byChar 而幸存，
            // 10027/10081 全部剧本都错归 → byChar 无条目 → 槽位装配（下以 byChar 为主体）
            // 直接漏掉两人，实机 212 = 214−2。房间反查优先后 entries 只补共演 cast。
            var roomSidToCid = new Dictionary<int, int>();
            foreach (var kv in femdom.RoomIds)
                foreach (int rid in kv.Value)
                    if (femdom.RoomAvg.TryGetValue(rid, out int avg) && avg != 0)
                        roomSidToCid[avg] = kv.Key;

            // ---- cat=cg 剧本逐条：参与者 / 主页面 / 标题启发式
            var scriptInfo = new Dictionary<string, JObject>();
            var byChar = new Dictionary<int, List<(int prio, string sid)>>();
            string sidOf(int v) => v.ToString();

            foreach (var s in scripts)
            {
                if (s.Sid < 10000 || s.Sid >= 19000) continue;   // categorize: 10000..18999 = cg
                var participants = new List<int>();
                // 房间主人优先（真值）：即便 entries 错位也能归回本人且排第一
                if (roomSidToCid.TryGetValue(s.Sid, out int owner) && rplus.Contains(owner))
                    participants.Add(owner);
                foreach (var e in s.Entries)
                {
                    int q = MapChar(e);
                    if (q != 0 && !participants.Contains(q)) participants.Add(q);
                }
                if (participants.Count == 0) { skipped?.Add((sidOf(s.Sid), "no-r-plus-character")); continue; }

                // 主页面：首个 args[7]==1 且页在本地的 op16；回退 = 任意被引用且在本地
                string previewPage = null;
                foreach (var c in s.Cmds)
                {
                    if (c.Length < 3 || c[1] != 16 || c[2] == 0) continue;
                    string k = "cg" + c[2];
                    if (c.Length > 9 && c[9] == 1 && previewPage == null && pageKeys.Contains(k))
                        previewPage = k;
                }
                if (previewPage == null && op16.CgRefs.TryGetValue(s.Sid, out var refsArr))
                    foreach (var r in refsArr)
                    {
                        string k = "cg" + r;
                        if (pageKeys.Contains(k)) { previewPage = k; break; }
                    }
                if (previewPage == null) skipped?.Add((sidOf(s.Sid), "no-playable-page"));

                // 标题启发式 = TextData[first op1 textID - 1]（仅 FemdomStr 缺房间时的回退）
                int first = 0;
                foreach (var c in s.Cmds)
                    if (c.Length >= 5 && c[1] == 1) { first = c[4]; break; }
                textSc.TryGetValue(first > 0 ? (first - 1).ToString() : "", out var rawTitle);
                string heuristic = CleanTitle(rawTitle, s.Sid);

                int lines = 0;
                foreach (var c in s.Cmds) if (c.Length >= 3 && c[1] == 1) lines++;

                var cast = participants
                    .Select(q => namesSc.TryGetValue(q, out var arr) && arr.Length > 0 ? ShortName(arr[0]) : "")
                    .Distinct().ToList();
                scriptInfo[sidOf(s.Sid)] = new JObject
                {
                    ["script"] = sidOf(s.Sid),
                    ["page"] = previewPage ?? "",
                    ["title"] = heuristic,
                    ["lines"] = lines,
                    ["cmds"] = s.Cmds.Count,
                    ["cast"] = new JArray(cast),
                    ["players"] = new JArray(participants),
                };
                int primary = participants[0];
                foreach (var q in participants)
                {
                    if (!byChar.TryGetValue(q, out var l)) byChar[q] = l = new List<(int, string)>();
                    l.Add((q == primary ? 0 : 1, sidOf(s.Sid)));
                }
            }
            foreach (var ex in ExcludeCharIds) byChar.Remove(ex);

            // ---- 槽位真值 = Femdom_C 调教房间表；无表的角色不进图鉴（PC 同款）
            // 2026-11-25：主体从 byChar 改为 Femdom 房间表。旧写法以剧本参与者为主体，
            // 任一角色只要剧本 entries 全错位就进不了图鉴（10027/10081 实机丢失）；
            // 房间表主体与 PC build_gallery.py 一致，剧本归属只影响 cast/预览展示。
            var slots = new SortedDictionary<int, List<(int slot, int sid, string pic, int rid)>>();
            foreach (var kv in femdom.RoomIds)
            {
                int cid = kv.Key;
                if (!rplus.Contains(cid) || ExcludeCharIds.Contains(cid)) continue;
                var rids = kv.Value;
                var pics = femdom.PicNames.TryGetValue(cid, out var pn) ? pn : new[] { "", "", "" };
                var list = new List<(int, int, string, int)>();
                for (int k = 0; k < 3; k++)
                {
                    int avg = femdom.RoomAvg.TryGetValue(rids[k], out var a) ? a : 0;
                    if (avg != 0) list.Add((k + 1, avg, pics[k], rids[k]));
                }
                slots[cid] = list;
            }

            // ---- 角色条目：按游戏官方顺序 sortVal 升序、并列 id（与 PC build_gallery.py 同口径）
            var charsArr = new JArray();
            int slotTotal = 0;
            var orderedCids = slots.Keys
                .OrderBy(cid => charRows.TryGetValue(cid, out var r) ? r.SortVal : int.MaxValue)
                .ThenBy(cid => cid).ToList();
            foreach (int cid in orderedCids)
            {
                var kv = new KeyValuePair<int, List<(int slot, int sid, string pic, int rid)>>(cid, slots[cid]);
                if (!charRows.TryGetValue(cid, out var row)) continue;   // 防御：Femdom 有而 Character_C 无
                string full = namesSc.TryGetValue(cid, out var scArr) && scArr.Length > 0 && scArr[0].Length > 0
                    ? scArr[0] : "角色 " + cid;
                string jp = namesJp.TryGetValue(cid, out var jpArr) && jpArr.Length > 0 ? jpArr[0] : "";
                string tag = full.IndexOf('\u3000') >= 0 ? full.Split('\u3000')[0] : "";
                var cgs = new JArray();
                foreach (var (slot, sid, pic, rid) in kv.Value)
                {
                    var info = scriptInfo.TryGetValue(sid.ToString(), out var i)
                        ? (JObject)i.DeepClone()
                        : JObject.FromObject(new
                        {
                            script = sid.ToString(),
                            page = "",
                            title = "",
                            lines = 0,
                            cmds = 0,
                            cast = new JArray(),
                            players = new JArray(),
                        });
                    if (femdomStr.TryGetValue(rid, out var roomName))
                        info["title"] = roomName;
                    // preview：原生（cgpack）优先；回退页兜底（web 渲染路径，设备可能没有 previews/）
                    string nativeTex = native != null && native.TryGetValue((cid, slot), out var nt) ? nt : null;
                    if (!string.IsNullOrEmpty(nativeTex))
                    {
                        info["preview"] = "gallery/cgpreviews/" + nativeTex + ".png";
                        info["previewNative"] = true;
                        info["slot"] = slot;
                    }
                    else if ((string)info["page"] != "")
                    {
                        info["preview"] = "gallery/previews/" + info["page"] + ".jpg";
                        info["previewNative"] = false;
                        info["slot"] = slot;
                    }
                    else
                    {
                        info["preview"] = "";
                        info["previewNative"] = false;
                        info["slot"] = slot;
                    }
                    cgs.Add(info);
                }
                slotTotal += cgs.Count;
                charsArr.Add(new JObject
                {
                    ["id"] = cid,
                    ["sortVal"] = row.SortVal,       // 游戏图鉴官方展示顺序键（PC 同款）
                    ["name"] = full,
                    ["jp"] = jp,
                    ["short"] = ShortName(full),
                    ["tag"] = tag,
                    ["rarity"] = row.Rare,
                    ["rarityLabel"] = RareLabel.TryGetValue(row.Rare, out var rl) ? rl : "SSR",
                    ["element"] = row.Prop,
                    ["elementLabel"] = PropLabel.TryGetValue(row.Prop, out var pl) ? pl : "无",
                    ["kind"] = row.Kind,
                    ["kindLabel"] = KindLabel.TryGetValue(row.Kind, out var kl) ? kl : "无",
                    ["portrait"] = portraitIds != null && portraitIds.Contains(cid) ? "gallery/chars/" + cid + ".png" : "",
                    ["cgs"] = cgs,
                });
            }

            var filters = new JObject
            {
                ["rarity"] = new JArray(
                    new JObject { ["value"] = 0, ["label"] = "N", ["disabled"] = true, ["note"] = "N 稀有度无 CG" },
                    new JObject { ["value"] = 1, ["label"] = "R" },
                    new JObject { ["value"] = 2, ["label"] = "SR" },
                    new JObject { ["value"] = 3, ["label"] = "SSR" }),
                ["element"] = new JArray(PropLabel.OrderBy(kv => kv.Key)
                    .Select(kv => new JObject { ["value"] = kv.Key, ["label"] = kv.Value })),
                ["kind"] = new JArray(KindLabel.OrderBy(kv => kv.Key)
                    .Select(kv => new JObject { ["value"] = kv.Key, ["label"] = kv.Value })),
            };

            // ---- spine 分类页（2026-11-26，PC build_gallery.py build_spines 的设备端等价物）
            // 分类规则与 PC 逐条同构：
            //   twins（prefab 内 model_<成员ID> ≥ 2）> solo（isOpen==1）> enemy（有行）> unclassified
            var spinesArr = new JArray();
            var spineCounts = new Dictionary<string, int>();
            if (spineIndex != null)
            {
                var items = BuildSpineItems(charRows, namesSc, spineIndex, portraitDiskIds);
                foreach (var it in items)
                {
                    spinesArr.Add(it);
                    string cat = (string)it["category"];
                    spineCounts[cat] = (spineCounts.TryGetValue(cat, out var n0) ? n0 : 0) + 1;
                }
                filters["spineCategory"] = new JArray(SpineCategoryOrder.Select(c => (object)new JObject
                {
                    ["value"] = c,
                    ["label"] = SpineCategoryLabels[c],
                    ["count"] = spineCounts.TryGetValue(c, out var cn) ? cn : 0,
                }));
                // 0 值项 = "无属性/无职业"（敌人段 20/15 条），前端必须可选中，否则永远筛不到
                filters["spineElement"] = new JArray(
                    new object[] { new JObject { ["value"] = 0, ["label"] = "无", ["note"] = "无 Character_C 行或 prop=0" } }
                    .Concat(PropLabel.OrderBy(kv => kv.Key).Select(kv =>
                        (object)new JObject { ["value"] = kv.Key, ["label"] = kv.Value })));
                filters["spineKind"] = new JArray(
                    new object[] { new JObject { ["value"] = 0, ["label"] = "无", ["note"] = "无 Character_C 行或 kind=0" } }
                    .Concat(KindLabel.OrderBy(kv => kv.Key).Select(kv =>
                        (object)new JObject { ["value"] = kv.Key, ["label"] = kv.Value })));
            }

            int nativeCount = 0, portraitCount = 0;
            foreach (JObject ch in charsArr)
            {
                if ((string)ch["portrait"] != "") portraitCount++;
                foreach (JObject cg in ch["cgs"])
                    if ((bool)cg["previewNative"]) nativeCount++;
            }

            var skippedArr = new JArray();
            if (skipped != null)
                foreach (var (sid, reason) in skipped) skippedArr.Add(new JArray(sid, reason));

            var root = new JObject
            {
                ["version"] = Version,
                ["generator"] = "TkfmPlayer device pipeline",
                ["source"] = "avgdata/stringdata/maindata bundles · 对齐 work/tools/build_gallery.py v2",
                ["characters"] = charsArr,
                ["spines"] = spinesArr,
                ["filters"] = filters,
                ["stats"] = new JObject
                {
                    ["chars"] = charsArr.Count,
                    ["cgs"] = slotTotal,
                    ["native"] = nativeCount,
                    ["portraits"] = portraitCount,
                    ["spines"] = spinesArr.Count,
                    ["spineByCategory"] = new JObject(SpineCategoryOrder.Select(c =>
                        (object)new JProperty(c, spineCounts.TryGetValue(c, out var n1) ? n1 : 0))),
                },
                ["skipped"] = skippedArr,
                ["chars"] = charsArr,          // 兼容旧前端字段
            };
            return (root.ToString(Newtonsoft.Json.Formatting.None) + "\n", charsArr.Count, slotTotal);
        }

        // ================================================================ spine 分类（设备端）

        public static readonly string[] SpineCategoryOrder = { "solo", "enemy", "twins", "unclassified" };
        static readonly IReadOnlyDictionary<string, string> SpineCategoryLabels =
            new Dictionary<string, string>
            {
                { "solo", "单人角色" }, { "enemy", "敌人/NPC/换装" },
                { "twins", "双人模式" }, { "unclassified", "未归类" },
            };

        /// <summary>
        /// 由 cb bundle 扫描索引组装 spines[]（PC build_spines 的设备端等价物）。
        /// 分类：twins（成员 ≥ 2）&gt; solo（isOpen==1 &amp;&amp; rare&gt;=1）&gt; enemy（有行）&gt; unclassified。
        /// 名字：CharacterStr 全名；多单位容器（如 cb10931 打包 12002..12005）标注不冒用；
        /// bundle 号 ≠ prefab 号（cb21771→cb21711_0）按内部号取名。
        /// 缩略图：portraitDiskIds 里同号优先，否则按全名/短名**唯一**命中别名，歧义留空。
        /// </summary>
        static List<JObject> BuildSpineItems(IReadOnlyDictionary<int, CgCharRow> charRows,
            IReadOnlyDictionary<int, string[]> namesSc, SpineIndex idx, ICollection<int> portraitDiskIds)
        {
            var disk = new HashSet<int>(portraitDiskIds ?? new int[0]);
            var exact = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var shortMap = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var id in disk)
            {
                if (namesSc == null || !namesSc.TryGetValue(id, out var arr) || arr == null || arr.Length == 0) continue;
                string full = arr[0] ?? "";
                if (full.Length == 0) continue;
                if (!exact.TryGetValue(full, out var l1)) exact[full] = l1 = new List<int>();
                l1.Add(id);
                string s = ShortName(full);
                if (s.Length == 0) continue;
                if (!shortMap.TryGetValue(s, out var l2)) shortMap[s] = l2 = new List<int>();
                l2.Add(id);
            }
            string AliasThumb(string displayName)
            {
                foreach (var key in new[] { displayName, ShortName(displayName) })
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    var hits = (exact.TryGetValue(key, out var a) ? a : null)
                               ?? (shortMap.TryGetValue(key, out var b) ? b : null);
                    if (hits == null) continue;
                    var uniq = hits.Distinct().OrderBy(x => x).ToList();
                    if (uniq.Count == 1) return "gallery/chars/" + uniq[0] + ".png";
                }
                return "";
            }

            var list = new List<(string cat, int sortVal, int cb, JObject o)>();
            foreach (var kv in idx.Bundle)
            {
                int cb = kv.Key;
                // 无 Character_C 行的 cb（cb00000 占位 / cb10931 多单位容器 / cb21771 皮肤容器）
                // 全部字段按 0 处理 → unclassified。显式初值兑现 C# 的确定赋值检查
                //（`out row` 失败时 row 不是"确定已赋值"，用 default 会报 CS0170）。
                var row = new CgCharRow { Id = cb, IsOpen = 0, Rare = 0, Prop = 0, Kind = 0, SortVal = 0 };
                bool hasRow = false;
                if (charRows != null && charRows.TryGetValue(cb, out var got)) { row = got; hasRow = true; }
                // 【2026-11-29】NPC 号段行兜底（与 PC build_gallery.build_spines 同构）：
                // 卫星角色 cb10230 只有 NPC 行 50230（npc=10230），旧规则落到 unclassified。
                // 有 NPC 行 → enemy（NPC/演出单位），不是未归类。
                bool npcRowUsed = false;
                if (!hasRow && cb < 50000 && charRows != null
                    && charRows.TryGetValue(cb + 40000, out var npcGot))
                {
                    row = npcGot; hasRow = true; npcRowUsed = true;
                }
                var members = idx.TwinsMembers.TryGetValue(cb, out var mm) ? mm : new List<int>();
                var prefabs = idx.Prefabs.TryGetValue(cb, out var pf) ? pf : new List<string>();

                // 【2026-12-01 用户口径】N 卡从「敌人/换装」划入「单人」：solo 门槛只看
                // IsOpen==1，不再要求 Rare>=1（25 个 isOpen 的 N 卡单位：10901..10924 / 10933
                // 这批有立绘有触摸数据的可玩 N 角色）。未开放（IsOpen==0）的换装皮/剧情单位
                // 仍归 enemy。与 PC build_gallery.build_spines 同口径。
                string cat = members.Count >= 2 ? "twins"
                    : (hasRow && row.IsOpen == 1) ? "solo"
                    : hasRow ? "enemy" : "unclassified";

                // bundle 号 ≠ prefab 号：内部 prefab 的 cb 号（cb21771 → 21711）
                var inner = new SortedSet<int>();
                foreach (var p in prefabs)
                {
                    var mm2 = System.Text.RegularExpressions.Regex.Match(p, @"^cb(\d+)_\d+$");
                    if (mm2.Success && int.Parse(mm2.Groups[1].Value) != cb)
                        inner.Add(int.Parse(mm2.Groups[1].Value));
                }

                string name = namesSc != null && namesSc.TryGetValue(cb, out var na) && na.Length > 0 ? na[0] : "";
                if (string.IsNullOrEmpty(name) && npcRowUsed && namesSc != null
                    && namesSc.TryGetValue(cb + 40000, out var nna) && nna.Length > 0)
                    name = nna[0];
                if (string.IsNullOrEmpty(name))
                {
                    if (inner.Count == 1) name = namesSc != null && namesSc.TryGetValue(inner.Min, out var ni) && ni.Length > 0 ? ni[0] : "";
                    else if (inner.Count > 1) name = "（多单位容器）";
                }
                if (string.IsNullOrEmpty(name)) name = cb == 0 ? "缺失占位立绘" : "（无名）";
                if (cat == "twins")
                    name = string.Join(" & ", members.Select(m =>
                        namesSc != null && namesSc.TryGetValue(m, out var nm2) && nm2.Length > 0 ? nm2[0] : m.ToString()));

                string thumb = disk.Contains(cb) ? "gallery/chars/" + cb + ".png"
                    : AliasThumb(name.Split(new[] { " & " }, StringSplitOptions.None)[0]);

                var o = new JObject
                {
                    ["cb"] = cb,
                    ["id"] = cb,
                    ["name"] = name,
                    ["category"] = cat,
                    ["rarity"] = hasRow ? row.Rare : 0,
                    ["rarityLabel"] = RareLabel.TryGetValue(hasRow ? row.Rare : 0, out var rl) ? rl : "N",
                    ["element"] = hasRow ? row.Prop : 0,
                    ["elementLabel"] = hasRow && PropLabel.TryGetValue(row.Prop, out var el) ? el : "无",
                    ["kind"] = hasRow ? row.Kind : 0,
                    ["kindLabel"] = hasRow && KindLabel.TryGetValue(row.Kind, out var kl) ? kl : "无",
                    ["sortVal"] = hasRow ? row.SortVal : 0,
                    ["thumbnail"] = thumb,
                    ["prefabs"] = new JArray(prefabs.ToArray<object>()),
                    ["models"] = new JArray(members.Select(m => (object)("model_" + m))),
                    ["bundle"] = kv.Value ?? "",
                    ["twinsMembers"] = new JArray(members.Select(m => (object)m)),
                    ["innerCb"] = inner.Count == 1 ? inner.Min : 0,
                };
                int catRank = Array.IndexOf(SpineCategoryOrder, cat);
                int sv = hasRow && row.SortVal > 0 ? row.SortVal : 999999;
                list.Add((cat, sv, cb, o));
            }
            return list.OrderBy(x => Array.IndexOf(SpineCategoryOrder, x.cat))
                       .ThenBy(x => x.sortVal).ThenBy(x => x.cb)
                       .Select(x => x.o).ToList();
        }

        /// <summary>short_name：全名按全角空格取末段（build_gallery.py 同款）。</summary>
        public static string ShortName(string name) => (name ?? "").Split('\u3000').Last().Trim();

        /// <summary>clean_title（build_gallery.py 同款）：AVG ID 摘要行清洗 + 引号剥离 + 截断 40。</summary>
        public static string CleanTitle(string rawText, int sid)
        {
            string t = (rawText ?? "").Trim();
            if (t.Length == 0) return "CG " + sid;
            var m = System.Text.RegularExpressions.Regex.Match(
                t, @"^\s*AVG\s*ID\s*[:：]\s*(?:\d+\s*)?(.*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) t = m.Groups[1].Value.Trim();
            t = t.Trim(TrimChars).Trim();
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ");
            if (t.Length == 0) return "CG " + sid;
            return t.Length <= 40 ? t : t.Substring(0, 39) + "…";
        }

        static readonly char[] TrimChars = { '\u201C', '\u201D', '"', '\u300C', '\u300D', '\u300E', '\u300F', ' ' };

        /// <summary>
        /// P9 落盘后的字段复核：preview/portrait 以实际文件为准重写（PC = 写 JSON 时查文件存在）。
        /// galleryJsonPath 所在目录 = gallery/ 相对路径的根（dataRoot）。
        /// </summary>
        public static void RefreshPaths(string galleryJsonPath)
        {
            var root = JObject.Parse(File.ReadAllText(galleryJsonPath));
            string baseDir = Path.GetDirectoryName(galleryJsonPath);
            bool Exists(string rel) => File.Exists(Path.Combine(baseDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            int nat = 0, por = 0;
            foreach (var c in (JArray)root["characters"])
            {
                int id = (int)c["id"];
                string portrait = "gallery/chars/" + id + ".png";
                c["portrait"] = Exists(portrait) ? portrait : "";
                if ((string)c["portrait"] != "") por++;
                foreach (var cg in (JArray)c["cgs"])
                {
                    if ((bool)cg["previewNative"])
                    {
                        string p = (string)cg["preview"];
                        if (string.IsNullOrEmpty(p) || !Exists(p))
                        {
                            cg["preview"] = "";
                            cg["previewNative"] = false;
                        }
                    }
                    if ((bool)cg["previewNative"]) nat++;
                }
            }
            ((JObject)root["stats"])["native"] = nat;
            ((JObject)root["stats"])["portraits"] = por;
            File.WriteAllText(galleryJsonPath, root.ToString(Newtonsoft.Json.Formatting.None) + "\n", new UTF8Encoding(false));
        }
    }
}
