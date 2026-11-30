// 设备端解析管线 · P3/P4 PacketData 表解析（import_parse_pipeline_plan_2026-11-15.md）。
//
// 移植源 = PC 侧 export_char_names.py / build_gallery.py（decode_character_str /
// parse_character_table / parse_femdom / parse_femdom_str）+ export_unity.py 文本导出段。
// 输入 = stringdata / maindata bundle 里的 TextAsset（PacketData 二进制），全部 2026-11-15
// 用 tkfm.zip 原文与 PC 产物逐字段对账通过（TextData_sc/jp、CharacterStr_sc/jp、
// Character_C 3054 行、Femdom_C 214 角色、FemdomStr_sc 642 房间 100% 一致）。
//
// 本文件禁止引用 UnityEngine / UnityEditor。
using System;
using System.Collections.Generic;
using System.Text;

namespace TkfmPlayer
{
    /// <summary>Character_C 一行（55B 定长）：u16 id, npcID, talkID + u8 diff, rare, prop, kind…</summary>
    public struct CgCharRow
    {
        public int Id, Npc, Talk, Diff, Rare, Prop, Kind;
        public int SortVal;    // 2026-11-25: TCharData.sortVal @0x92 = 55B 行偏移 47 u16（游戏图鉴官方顺序键）
        public int IsOpen;     // 2026-11-26: isOpen @0x90 = 55B 行偏移 46 u8
                               //（游戏可选角色真值 = isOpen==1 && rare>=1 → 214 人；分类页用它
                               // 区分 solo 与 enemy/NPC/换装。PC parse_character_table 同字段）
    }

    public static class CgPacketTables
    {
        // ------------------------------------------------------------ P3 文本表
        /// <summary>
        /// TextData_<lang>：u32 count + count × { u32 textID, u16 len, UTF-8 }。
        /// 14.9 万条/语言；键 = 十进制字符串（PC 侧 text/<lang>.json 同构）。
        /// </summary>
        public static bool TryReadTextData(byte[] d, out Dictionary<string, string> map, out string err)
        {
            map = new Dictionary<string, string>(150000);
            err = null;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            int pos = 4;
            for (int i = 0; i < cnt; i++)
            {
                if (!Checked(d, pos + 6, out err)) return false;
                int tid = ReadI32(d, pos);
                int len = ReadU16(d, pos + 4);
                pos += 6;
                if (!Checked(d, pos + len, out err)) return false;
                map[tid.ToString()] = Decode(d, pos, len, out _);
                pos += len;
            }
            return true;
        }

        /// <summary>
        /// CharacterStr_<lang>：u32 count + count × { u16 charID, 3 × (u16 len + UTF-8) }。
        /// 返回 charID → [名字(称号+名), 简介, 备用]。
        /// </summary>
        public static bool TryReadCharacterStr(byte[] d, out Dictionary<int, string[]> rows, out string err)
        {
            rows = new Dictionary<int, string[]>();
            err = null;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            int pos = 4;
            for (int i = 0; i < cnt; i++)
            {
                if (!Checked(d, pos + 2, out err)) return false;
                int cid = ReadU16(d, pos);
                pos += 2;
                var arr = new string[3];
                for (int k = 0; k < 3; k++)
                {
                    if (!Checked(d, pos + 2, out err)) return false;
                    int len = ReadU16(d, pos);
                    pos += 2;
                    if (!Checked(d, pos + len, out err)) return false;
                    arr[k] = Decode(d, pos, len, out _);
                    pos += len;
                }
                rows[cid] = arr;
            }
            if (rows.Count != cnt) { err = $"rows={rows.Count}/cnt={cnt}"; return false; }
            return true;
        }

        // ------------------------------------------------------------ P4 图鉴表
        /// <summary>Character_C：u32 count + count × 55B 定长行（大小不符 = 数据版本变了，报错）。</summary>
        public static bool TryReadCharacterC(byte[] d, out Dictionary<int, CgCharRow> rows, out string err)
        {
            rows = new Dictionary<int, CgCharRow>();
            err = null;
            const int ROW = 55;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            if (d.Length != 4 + cnt * ROW) { err = $"非定长 {ROW}B：cnt={cnt} size={d.Length}"; return false; }
            for (int i = 0; i < cnt; i++)
            {
                int o = 4 + i * ROW;
                rows[ReadU16(d, o)] = new CgCharRow
                {
                    Id = ReadU16(d, o),
                    Npc = ReadU16(d, o + 2),
                    Talk = ReadU16(d, o + 4),
                    Diff = d[o + 6],
                    Rare = d[o + 7],
                    Prop = d[o + 8],
                    Kind = d[o + 9],
                    SortVal = ReadU16(d, o + 47),
                    IsOpen = d[o + 46],
                };
            }
            return true;
        }

        /// <summary>Femdom_C 解析结果：角色行（3 房间的 roomID+picName）+ 房间表（roomID → doneAvgID）。</summary>
        public sealed class FemdomTable
        {
            public Dictionary<int, int[]> RoomIds = new Dictionary<int, int[]>();       // charID → roomID[3]
            public Dictionary<int, string[]> PicNames = new Dictionary<int, string[]>(); // charID → picName[3]
            public Dictionary<int, int> RoomAvg = new Dictionary<int, int>();          // roomID → doneAvgID
        }

        /// <summary>
        /// Femdom_C（dump.cs TFemdomCharData/TFemdomRoomData，2026-11-07 逆向）：
        ///   u32 角色数 + 角色行{u16 charID, 3×(u32 roomID, u16 len, str picName)}
        ///   + u32 房间数 + 642 × 38B 房间行{u32 roomID, 4×u16 itemIDAy, i32 doneAvgID, 22B 尾}
        /// 房间行经 roomID 与角色行连接（段内序有非严格升序，不能按下标配对）。
        /// </summary>
        public static bool TryReadFemdomC(byte[] d, out FemdomTable t, out string err)
        {
            t = new FemdomTable();
            err = null;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            int pos = 4;
            for (int i = 0; i < cnt; i++)
            {
                if (!Checked(d, pos + 2, out err)) return false;
                int cid = ReadU16(d, pos);
                pos += 2;
                var rids = new int[3];
                var pics = new string[3];
                for (int k = 0; k < 3; k++)
                {
                    if (!Checked(d, pos + 6, out err)) return false;
                    rids[k] = ReadI32(d, pos);
                    int len = ReadU16(d, pos + 4);
                    pos += 6;
                    if (!Checked(d, pos + len, out err)) return false;
                    pics[k] = Decode(d, pos, len, out _);
                    pos += len;
                }
                t.RoomIds[cid] = rids;
                t.PicNames[cid] = pics;
            }
            if (!Checked(d, pos + 4, out err)) return false;
            int rcnt = ReadI32(d, pos);
            pos += 4;
            if (rcnt != cnt * 3 || !Checked(d, pos + rcnt * 38, out err)) { err = $"房间行 {rcnt} != {cnt * 3}"; return false; }
            for (int i = 0; i < rcnt; i++)
            {
                int o = pos + i * 38;
                t.RoomAvg[ReadI32(d, o)] = ReadI32(d, o + 12);
            }
            return true;
        }

        /// <summary>
        /// FemdomStr_<lang>（dump.cs TFemdomStrData / GetFemdomStr(roomID)）：
        ///   u32 行数 + 行×{u32 roomID, u16 len, str roomName, ×n (u16 len, str talkStr)}
        /// talkStr 条数不落盘，靠"下一行头"探测定界：u32 ∈ [100000,999999] 且后随
        /// u16 ∈ (0,200) 且字节为合法 UTF-8（PC 侧同款启发式，642/642 行精确耗尽验证）。
        /// </summary>
        public static bool TryReadFemdomStr(byte[] d, out Dictionary<int, string> rooms, out string err)
        {
            rooms = new Dictionary<int, string>();
            err = null;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            int pos = 4;
            while (rooms.Count < cnt)
            {
                if (!Checked(d, pos + 6, out err)) return false;
                int rid = ReadI32(d, pos);
                int len = ReadU16(d, pos + 4);
                pos += 6;
                if (!Checked(d, pos + len, out err)) return false;
                rooms[rid] = Decode(d, pos, len, out _);
                pos += len;
                // 跳过本房间的 talkStr，直到下一个像房间头的位置
                while (true)
                {
                    if (d.Length - pos < 6) break;
                    int nid = ReadI32(d, pos);
                    int nl = ReadU16(d, pos + 4);
                    bool isRoom = nid >= 100000 && nid <= 999999 && nl > 0 && nl < 200 && pos + 6 + nl <= d.Length;
                    if (isRoom)
                    {
                        // 房间名必须是合法 UTF-8（台词首字节会让"u32 房间号"落到区间外或解码失败）
                        try
                        {
                            Encoding.UTF8.GetString(d, pos + 6, nl);
                        }
                        catch (ArgumentNullException) { isRoom = false; }
                        catch (System.Text.DecoderFallbackException) { isRoom = false; }
                        catch (ArgumentOutOfRangeException) { isRoom = false; }
                    }
                    if (isRoom) break;
                    if (!Checked(d, pos + 2, out err)) return false;
                    int tl = ReadU16(d, pos);
                    pos += 2 + tl;
                }
            }
            return true;
        }

        // ------------------------------------------------------------ 触摸/语音表（P4b，2026-11-30）
        /// <summary>
        /// maindata/Interactive（84230 B / 265 角色 / 3671 行 / 22 B 行）：
        ///   u32 titleCount + u32[] titleCharIDs
        ///   重复到 EOF：u32 unknown(=1), u16 charID, u16 twinsBase, u32 n,
        ///     n × {u8 grp, u16 actor, u8 touchID, i32 talkID, u16 ani, u16 idle,
        ///          u8 emo, i32 voice, u16 actTime, u16 talker, u8 isBreakCloth}
        /// 返回（原始记录数组, 标题语音角色表）。必须整表吃到 EOF。
        /// </summary>
        public struct TInteractRec
        {
            public int Grp, Actor, TouchID, TalkID, Ani, Idle, Emo, Voice, ActTime, Talker, IsBreakCloth;
        }
        public sealed class InteractTable
        {
            public readonly List<int> TitleCharIds = new List<int>();
            public readonly Dictionary<int, List<TInteractRec>> Chars = new Dictionary<int, List<TInteractRec>>();
            public readonly Dictionary<int, int> TwinsBase = new Dictionary<int, int>();
        }

        public static bool TryReadInteractive(byte[] d, out InteractTable t, out string err)
        {
            t = new InteractTable();
            err = null;
            const int REC = 22;
            if (!Checked(d, 4, out err)) return false;
            int ntitle = ReadI32(d, 0);
            int pos = 4;
            if (!Checked(d, pos + ntitle * 4, out err)) return false;
            for (int i = 0; i < ntitle; i++) t.TitleCharIds.Add(ReadI32(d, pos + i * 4));
            pos += ntitle * 4;
            while (pos < d.Length)
            {
                if (!Checked(d, pos + 12, out err)) return false;
                pos += 4;                                  // unknown
                int cid = ReadU16(d, pos);
                int twins = ReadU16(d, pos + 2);
                int cnt = ReadI32(d, pos + 4);
                pos += 8;
                if (cnt < 0 || !Checked(d, pos + cnt * REC, out err)) { err = $"记录数越界 cnt={cnt}"; return false; }
                if (!t.Chars.TryGetValue(cid, out var list)) t.Chars[cid] = list = new List<TInteractRec>();
                t.TwinsBase[cid] = twins;
                for (int i = 0; i < cnt; i++)
                {
                    int o = pos + i * REC;
                    list.Add(new TInteractRec
                    {
                        Grp = d[o],
                        Actor = ReadU16(d, o + 1),
                        TouchID = d[o + 3],
                        TalkID = ReadI32(d, o + 4),
                        Ani = ReadU16(d, o + 8),
                        Idle = ReadU16(d, o + 10),
                        Emo = d[o + 12],
                        Voice = ReadI32(d, o + 13),
                        ActTime = ReadU16(d, o + 17),
                        Talker = ReadU16(d, o + 19),
                        IsBreakCloth = d[o + 21],
                    });
                }
                pos += cnt * REC;
            }
            if (pos != d.Length) { err = $"尾部没对齐 pos={pos} size={d.Length}"; return false; }
            return true;
        }

        /// <summary>CommonStr_{jp,sc}（TIntTextData 同构）→ 需要的 id 集合。
        /// 只取语音页标签 10601..10622 与羁绊提示 10410，避免把 2000 行系统串全搬进
        /// touch.json。返回 id → 文本。</summary>
        public static bool TryReadCommonStr(byte[] d, out Dictionary<int, string> map, out string err)
        {
            map = new Dictionary<int, string>();
            err = null;
            if (!Checked(d, 4, out err)) return false;
            int cnt = ReadI32(d, 0);
            int pos = 4;
            for (int i = 0; i < cnt; i++)
            {
                if (!Checked(d, pos + 6, out err)) return false;
                int tid = ReadI32(d, pos);
                int len = ReadU16(d, pos + 4);
                pos += 6;
                if (!Checked(d, pos + len, out err)) return false;
                if ((tid >= 10601 && tid <= 10622) || tid == 10410)
                    map[tid] = Decode(d, pos, len, out _);
                pos += len;
            }
            if (pos != d.Length) { err = $"尾部没对齐 pos={pos} size={d.Length}"; return false; }
            return true;
        }

        // ------------------------------------------------------------ 工具
        static bool Checked(byte[] d, int need, out string err)
        {
            if (d == null || need > d.Length) { err = $"越界 need={need} size={(d == null ? -1 : d.Length)}"; return false; }
            err = null;
            return true;
        }

        static int ReadU16(byte[] d, int pos) => d[pos] | (d[pos + 1] << 8);

        static int ReadI32(byte[] d, int pos) =>
            d[pos] | (d[pos + 1] << 8) | (d[pos + 2] << 16) | (d[pos + 3] << 24);

        /// <summary>UTF-8 解码（非法字节按替换符，与 Python decode('utf-8') 的宽松行为对齐——
        /// 游戏字符串本体都是合法 UTF-8，这里只是防御）。</summary>
        static string Decode(byte[] d, int pos, int len, out bool bad)
        {
            bad = false;
            if (len <= 0) return "";
            try
            {
                var strict = new UTF8Encoding(false, true);
                return strict.GetString(d, pos, len);
            }
            catch
            {
                bad = true;
                return Encoding.UTF8.GetString(d, pos, len);   // 替换符兜底
            }
        }
    }
}
