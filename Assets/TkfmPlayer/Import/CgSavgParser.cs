// 设备端解析管线 · P1 savg 反汇编器（import_parse_pipeline_plan_2026-11-15.md）。
//
// 移植源 = PC 侧 parse_avg.py（布局）+ export_avgdata（尾部 dataVer/particleAy/actorClothAy）。
// 输入 = avgdata_*.bundle 里的 TextAsset `savgNNNNN`（无扩展名，AGENTS.md §9 的原始资产），
// 输出 = dataRoot/scripts/savg<id>.json（播放器消费端 CgData.LoadScript 的契约）+ avgdata.json。
//
// 布局（work/out/CG离线播放器报告.md §4，2026-11-15 用 bundle 原文逐字段对账过）：
//   u16 avgID, initBgPicID, initBgmID, actorCount
//   u16×n actorAy（TAvgData.actorAy，charID 演员表）
//   u16 evtCount（parse_avg.py 的 `last`，只占位）
//   事件流 { u16 index, u16 op, u16 argc, i32×argc }*   —— index 必须严格 1,2,3…（否则停）
//   尾部 i32 dataVer; (ver>=1) u16 particleCount + i32×n particleAy;
//         (actorCount>0 且剩余够) u8×n actorClothAy；(dataVer>1) i32×n actorNameClrAy（名字自定义色 BGR）
//
// 宽容解析（计划 §六）：未知 op/字段只记日志继续，坏条目停流不抛异常。
// 本文件禁止引用 UnityEngine / UnityEditor（worker 线程 + batchmode 对账两用）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TkfmPlayer
{
    /// <summary>单个 savg 剧本的解析结果（= PC 侧 avg_scripts.json 的等价物）。</summary>
    public sealed class SavgScript
    {
        /// <summary>剧本号 = **资产名的号**（savg56502.bytes → 56502）。PC avg_scripts.json 的键、
        /// scripts/savg<id>.json 文件名与播放器剧本号都按它走。</summary>
        public int Sid;
        /// <summary>字节头部的 avgID（u16 @0）。2274 个里有 12 个与资产名不一致
        /// （savg56502 头部是 50802）—— 只作诊断，不参与命名。</summary>
        public int HeaderSid;
        public int InitBg, InitBgm;    // 头部 a/b
        public int[] Entries = Array.Empty<int>();      // actorAy（u16）
        public List<int[]> Cmds = new List<int[]>();    // [index, op, args...]
        public string FooterHex = "";
        // ---- 尾部字段（avgdata.json 用）
        public int DataVer;
        public int[] Particles = Array.Empty<int>();
        public byte[] ActorCloth = Array.Empty<byte>();
        public int[] ActorNameClr = Array.Empty<int>();   // actorNameClrAy（dataVer>1，每 actor 名字色 BGR，0=无）

        public static string AssetIdOf(int sid) => "savg" + sid.ToString();
        /* 落盘文件名 = **5 位补零**（savg00010.json）。这是 PC 管线（work/player/public/scripts）
         * 与游戏资产名（savgNNNNN）的既有口径，回忆板块的 memories.json 也按 5 位字符串引用剧本。
         * 旧实现用不补零的 "savg" + sid，于是设备端管线产出的 savg10.json 与回忆索引里的
         * "00010" 对不上（ScriptExists 全灭 → 主线 0 章），而图鉴的 10011/58901 恰好都是 5 位，
         * 一直没暴露。avgdata.json 的键仍走 AssetIdOf（不补零，与 PC export 规范一致）。 */
        public static string FileNameOf(int sid) => "savg" + sid.ToString("D5") + ".json";
        public static string PaddedNameOf(int sid) => "savg" + sid.ToString("D5");
    }

    public static class CgSavgParser
    {
        /// <summary>
        /// 解析 savg 字节码。sid = 资产名里的号（权威身份）。失败（太短/头部不全）返回 null；
        /// 命令流遇到断号即停（宽容）。footer = 命令流结束处到文件尾的原始字节（parse_avg.py 同口径）。
        /// </summary>
        public static SavgScript Parse(byte[] d, int sid, Action<string> warn = null)
        {
            if (d == null || d.Length < 8) return null;
            var s = new SavgScript();
            s.Sid = sid;
            s.HeaderSid = ReadU16(d, 0);
            if (s.HeaderSid != sid)
                warn?.Invoke($"头部 avgID={s.HeaderSid} 与资产名 savg{sid} 不一致（按资产名命名）");
            s.InitBg = ReadU16(d, 2);
            s.InitBgm = ReadU16(d, 4);
            int cnt = ReadU16(d, 6);
            int pos = 8;
            if (cnt > 0)
            {
                if (d.Length < pos + 2 * cnt)
                {
                    warn?.Invoke($"savg{sid}: actorAy 越界（{cnt} 个，只剩 {d.Length - pos}B）");
                    return s;   // 头部还是要交出去（播放期至少知道 initBg/initBgm）
                }
                s.Entries = new int[cnt];
                for (int i = 0; i < cnt; i++) s.Entries[i] = ReadU16(d, pos + 2 * i);
                pos += 2 * cnt;
            }
            if (d.Length - pos < 2) return s;      // evtCount 都没有：空剧本
            pos += 2;                              // evtCount（只占位）

            int idx = 0;
            while (pos + 6 <= d.Length)
            {
                int i = ReadU16(d, pos);
                int op = ReadU16(d, pos + 2);
                int argc = ReadU16(d, pos + 4);
                if (i != idx + 1 || pos + 6 + 4L * argc > d.Length) break;
                var args = new int[argc];
                for (int k = 0; k < argc; k++) args[k] = ReadI32(d, pos + 6 + 4 * k);
                s.Cmds.Add(args.Length == 0
                    ? new[] { i, op }
                    : new[] { i, op }.Append(args));
                idx++;
                pos += 6 + 4 * argc;
            }
            int cmdEnd = pos;

            // ---- 尾部（export_avgdata 同款边界：dataVer/particleAy/actorClothAy，宽容读）
            if (d.Length - cmdEnd >= 4)
            {
                s.DataVer = ReadI32(d, cmdEnd);
                pos = cmdEnd + 4;
                if (s.DataVer >= 1 && d.Length - pos >= 2)
                {
                    int pc = ReadU16(d, pos);
                    pos += 2;
                    if (pc > 0 && d.Length - pos >= 4L * pc)
                    {
                        s.Particles = new int[pc];
                        for (int k = 0; k < pc; k++) s.Particles[k] = ReadI32(d, pos + 4 * k);
                        pos += 4 * pc;
                    }
                    if (cnt > 0 && d.Length - pos >= cnt)
                    {
                        s.ActorCloth = new byte[cnt];
                        Buffer.BlockCopy(d, pos, s.ActorCloth, 0, cnt);
                        pos += cnt;
                        // dataVer>1：actorNameClrAy（i32×cnt，名字自定义色 BGR）—— GetNameColor 的 setClr 来源
                        if (s.DataVer > 1 && d.Length - pos >= 4L * cnt)
                        {
                            s.ActorNameClr = new int[cnt];
                            for (int k = 0; k < cnt; k++) s.ActorNameClr[k] = ReadI32(d, pos + 4 * k);
                            pos += 4 * cnt;
                        }
                    }
                }
            }
            s.FooterHex = Hex(d, cmdEnd, d.Length - cmdEnd);
            return s;
        }

        /// <summary>
        /// 序列化成 PC 侧 scripts/savg<id>.json 的同构 JSON：
        /// {"file":"savgNNNNN","a":bg,"b":bgm,"entries":[..],"cmds":[[i,op,[args]],..],"footer":"hex"}。
        /// 键序与 ensure_public_script 一致（file,a,b,entries,cmds,footer），紧凑分隔符 + 换行结尾。
        /// </summary>
        public static string ToJson(SavgScript s)
        {
            var sb = new StringBuilder(64 + s.Cmds.Count * 24);
            sb.Append("{\"file\":\"").Append(SavgScript.PaddedNameOf(s.Sid))
              .Append("\",\"a\":").Append(s.InitBg)
              .Append(",\"b\":").Append(s.InitBgm)
              .Append(",\"entries\":[");
            for (int i = 0; i < s.Entries.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(s.Entries[i]);
            }
            sb.Append("],\"cmds\":[");
            bool first = true;
            foreach (var c in s.Cmds)
            {
                if (!first) sb.Append(',');
                first = false;
                // PC 侧 cmds 恒为 3 元素 [index, op, [args]]（零参也是空数组，不省略）
                sb.Append('[').Append(c[0]).Append(',').Append(c[1]).Append(",[");
                for (int k = 2; k < c.Length; k++)
                {
                    if (k > 2) sb.Append(',');
                    sb.Append(c[k]);
                }
                sb.Append("]]");
            }
            sb.Append("],\"footer\":\"").Append(s.FooterHex).Append("\"}\n");
            return sb.ToString();
        }

        /// <summary>写 scripts/savg<id>.json（原子：tmp + replace，中断不留半个文件）。</summary>
        public static void WriteScriptJson(string scriptsDir, SavgScript s)
        {
            Directory.CreateDirectory(scriptsDir);
            string dst = Path.Combine(scriptsDir, SavgScript.FileNameOf(s.Sid));
            string tmp = dst + ".tmp";
            File.WriteAllText(tmp, ToJson(s), new UTF8Encoding(false));
            if (File.Exists(dst)) File.Delete(dst);      // Unity .NET 4.x profile 没有 File.Move(overwrite)
            File.Move(tmp, dst);
        }

        static int[] Append(this int[] head, int[] tail)
        {
            var r = new int[head.Length + tail.Length];
            head.CopyTo(r, 0);
            tail.CopyTo(r, head.Length);
            return r;
        }

        static int ReadU16(byte[] d, int pos) => d[pos] | (d[pos + 1] << 8);

        static int ReadI32(byte[] d, int pos) =>
            d[pos] | (d[pos + 1] << 8) | (d[pos + 2] << 16) | (d[pos + 3] << 24);

        public static string Hex(byte[] d, int pos, int len)
        {
            if (len <= 0) return "";
            var sb = new StringBuilder(len * 2);
            for (int i = 0; i < len; i++)
                sb.Append(d[pos + i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
