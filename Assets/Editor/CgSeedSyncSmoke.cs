// 种子同步冒烟（2026-12-06 任务 B1）：
//   Unity.exe -batchmode -projectPath D:/Unity/exp/p3895 \
//     -executeMethod CgSeedSyncSmoke.Run -logFile out/seed_sync_smoke.log -quit
//
// 覆盖：
//   1) 空数据根 → CgSeedSync.SyncAll 种子全就位（ui/gallery/ui/memories/ui/banner/memories.json）；
//   2) 同名同长但内容被改 → 被纠正（旧「同长度即跳过」的洞）；
//   3) 缺失文件 → 补齐；
//   4) 已同步 → 再 SyncAll 零写入（LastCopied=0 且 LastWriteTimeUtc 不变）；
//   5) 版本戳：首跑同步、戳一致不读种子（LastSeedReads=0）、戳变化重跑并写新戳；
//   6) 消费端兜底：数据根没有 memories.json / memories/ui / banner 时，
//      CgMemoriesUi.ReadMemoriesJson / ResolveUiSprite / ResolveBannerSprite / ui.json 仍从内置种子取到。
// 临时目录放 D:/Unity/exp/out/seed_sync_smoke（不碰设备数据根与 work/）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using TkfmPlayer;
using UnityEditor;
using UnityEngine;

public static class CgSeedSyncSmoke
{
    const string TMP = "D:/Unity/exp/out/seed_sync_smoke";

    public static void Run()
    {
        var result = new Dictionary<string, object>();
        var fails = new List<string>();
        void Check(string name, bool ok, object detail = null)
        {
            result[name] = new { ok, detail };
            if (!ok) fails.Add(name + " => " + (detail ?? ""));
            Debug.Log($"[seed-smoke] {(ok ? "PASS" : "FAIL")} {name} {detail}");
        }

        CgMemoriesUi ui = null;
        try
        {
            if (Directory.Exists(TMP)) Directory.Delete(TMP, true);
            var root = Path.Combine(TMP, "playerdata");
            Directory.CreateDirectory(root);

            // 旧版错位落点先造出来，验证共享例程会清掉
            Directory.CreateDirectory(Path.Combine(root, "memories"));
            File.WriteAllText(Path.Combine(root, "memories", "memories.json"), "{\"legacy\":true}");

            // ---------------- 1) 空数据根 → 全量就位 ----------------
            var st = CgSeedSync.SyncAll(root);
            Check("empty.checked>100", st.Checked > 100, st.Checked);
            Check("empty.copied==checked", st.Copied == st.Checked, $"{st.Copied}/{st.Checked}");
            Check("empty.missing=0", st.Missing == 0, st.Missing);
            Check("empty.warnings=0", st.Warnings.Count == 0, string.Join(" | ", st.Warnings));
            Check("empty.ui-skin", File.Exists(Path.Combine(root, "ui", "skin.json")));
            Check("empty.gallery-ui-json", File.Exists(Path.Combine(root, "gallery", "ui", "ui.json")));
            Check("empty.memories-panel", File.Exists(Path.Combine(root, "memories", "ui", "panel.png")));
            Check("empty.memories-bgraw", File.Exists(Path.Combine(root, "memories", "ui", "bg_raw.png")));
            Check("empty.memories-uijson", File.Exists(Path.Combine(root, "memories", "ui", "ui.json")));
            Check("empty.memories-banner-back2", File.Exists(Path.Combine(root, "memories", "ui", "banner_back2.png")));
            Check("empty.banner-es001", File.Exists(Path.Combine(root, "memories", "banner", "es001.png")));
            Check("empty.memories-json-root", File.Exists(Path.Combine(root, "memories.json")));
            Check("empty.legacy-removed", !File.Exists(Path.Combine(root, "memories", "memories.json")));

            // ---------------- 2) 同名同长、内容不同 → 纠正 ----------------
            string corruptPath = Path.Combine(root, "memories", "ui", "bg_raw.png");
            byte[] good = File.ReadAllBytes(corruptPath);
            byte[] bad = (byte[])good.Clone();
            bad[bad.Length / 2] ^= 0xFF;                     // 长度不变、内容变
            File.WriteAllBytes(corruptPath, bad);
            st = CgSeedSync.SyncMemories(root);
            Check("corrupt.fixed", File.ReadAllBytes(corruptPath).SequenceEqual(good),
                  $"{good.Length}B vs {new FileInfo(corruptPath).Length}B");
            Check("corrupt.copied=1", st.Copied == 1, st.Copied);
            Check("corrupt.checked==seedfiles", st.Checked == st.SeedFiles, $"{st.Checked}/{st.SeedFiles}");

            // ---------------- 3) 缺失文件 → 补齐 ----------------
            string missingPath = Path.Combine(root, "ui", "ui_btn_pill_on.png");
            File.Delete(missingPath);
            st = CgSeedSync.SyncUi(root);
            var pillSeed = Resources.Load<TextAsset>("UiSeed/ui/ui_btn_pill_on.png");
            Check("missing.restored",
                  pillSeed != null && File.Exists(missingPath)
                  && File.ReadAllBytes(missingPath).SequenceEqual(pillSeed.bytes), missingPath);
            Check("missing.copied=1", st.Copied == 1, st.Copied);

            // ---------------- 4) 已同步 → 零写入、mtime 不变 ----------------
            string probe = Path.Combine(root, "memories", "ui", "title_bg.png");
            DateTime mtime = File.GetLastWriteTimeUtc(probe);
            byte[] probeBytes = File.ReadAllBytes(probe);
            st = CgSeedSync.SyncAll(root);
            Check("idempotent.copied=0", st.Copied == 0, st.Copied);
            Check("idempotent.checked>100", st.Checked > 100, st.Checked);
            Check("idempotent.mtime", File.GetLastWriteTimeUtc(probe) == mtime,
                  $"{mtime:O} -> {File.GetLastWriteTimeUtc(probe):O}");
            Check("idempotent.bytes", File.ReadAllBytes(probe).SequenceEqual(probeBytes));

            // ---------------- 5) 版本戳 ----------------
            CgSeedSync.ForceForTest = true;
            var logs = new List<string>();
            Action<string> log = s => { logs.Add(s); Debug.Log("[seed-smoke][log] " + s); };

            CgSeedSync.SyncOnBoot(root, log);
            string stamp = Path.Combine(root, CgSeedSync.StampFileName);
            Check("stamp.first-sync", !CgSeedSync.LastStampMatched && CgSeedSync.LastSeedReads > 0,
                  $"matched={CgSeedSync.LastStampMatched} reads={CgSeedSync.LastSeedReads}");
            Check("stamp.written", File.Exists(stamp) && File.ReadAllText(stamp).Contains("id="), stamp);
            string firstStamp = File.Exists(stamp) ? File.ReadAllText(stamp) : "";

            CgSeedSync.SyncOnBoot(root, log);
            Check("stamp.match-skip",
                  CgSeedSync.LastStampMatched && CgSeedSync.LastSeedReads == 0 && CgSeedSync.LastCopied == 0,
                  $"matched={CgSeedSync.LastStampMatched} reads={CgSeedSync.LastSeedReads}");
            Check("stamp.log-latest", logs.Any(l => l.Contains("[seed] 种子已是最新（戳一致）")),
                  string.Join(" | ", logs));

            // 戳变化 → 重新同步并写新戳
            File.WriteAllText(stamp, "v1\nid=deadbeef\n");
            CgSeedSync.SyncOnBoot(root, log);
            Check("stamp.changed-sync",
                  !CgSeedSync.LastStampMatched && CgSeedSync.LastSeedReads > 0,
                  $"matched={CgSeedSync.LastStampMatched} reads={CgSeedSync.LastSeedReads}");
            string newStamp = File.Exists(stamp) ? File.ReadAllText(stamp) : "";
            Check("stamp.rewritten",
                  newStamp.Contains("id=" + CgSeedSync.ComputeIdentity())
                  && !newStamp.Contains("id=deadbeef"),
                  newStamp.Replace("\n", " / "));

            // 同步后第二遍仍零补写（导入完继续启动的幂等要求）
            CgSeedSync.SyncOnBoot(root, log);
            Check("stamp.sync-zero-copy", CgSeedSync.LastStampMatched && CgSeedSync.LastSeedReads == 0,
                  $"matched={CgSeedSync.LastStampMatched} reads={CgSeedSync.LastSeedReads}");

            // 老数据根兼容：戳里没有 seeds 行也能读 id（只认 id=）
            File.WriteAllText(stamp, "v1\nid=" + firstStamp.Split('\n')
                .FirstOrDefault(x => x.StartsWith("id=", StringComparison.Ordinal))?.Substring(3) + "\n");
            CgSeedSync.SyncOnBoot(root, log);
            Check("stamp.id-only-compatible", CgSeedSync.LastStampMatched, CgSeedSync.LastSeedReads);

            // ---------------- 6) 消费端兜底（数据根没有 memories 素材） ----------------
            var seedless = Path.Combine(TMP, "seedless_root");
            Directory.CreateDirectory(seedless);
            File.WriteAllText(Path.Combine(seedless, "manifest.json"), "{\"pages\":{}}");

            string json = CgMemoriesUi.ReadMemoriesJson(seedless);
            Check("fallback.memories-json", json != null && json.Contains("\"chapters\""),
                  json == null ? "(null)" : $"{json.Length}B");

            var bg = CgMemoriesUi.ResolveUiSprite(seedless, "bg_raw", Vector4.zero);
            Check("fallback.bg_raw-sprite", bg != null && bg.texture != null,
                  bg == null ? "(null)" : $"{bg.texture.width}x{bg.texture.height}");
            var btn = CgMemoriesUi.ResolveUiSprite(seedless, "btn_back", Vector4.zero);
            Check("fallback.btn_back-sprite", btn != null, btn != null ? btn.name : "(null)");
            var banner = CgMemoriesUi.ResolveBannerSprite(seedless, "es001");
            Check("fallback.banner-sprite", banner != null && banner.texture != null,
                  banner == null ? "(null)" : $"{banner.texture.width}x{banner.texture.height}");

            // 完整 Initialize 路径：memories.json/ui.json 都从内置种子取
            var data = new CgData();
            data.LoadManifest(seedless);
            ui = CgMemoriesUi.Create(null, data, CgPlayerBootstrap.LoadUiFont());
            Check("fallback.ui-manifest", ui.UiManifestCount > 0, ui.UiManifestCount);
            Check("fallback.bg-used", ui.UiManifestCount > 0 && bg != null, ui.LastError ?? "(no error)");

            UnityEngine.Object.DestroyImmediate(ui.gameObject);
            ui = null;
            CgMemoriesUi.ReleaseResolvedSprites();
        }
        catch (Exception e)
        {
            Check("no-exception", false, e.ToString());
            Debug.LogException(e);
        }
        finally
        {
            CgSeedSync.ForceForTest = false;
            if (ui != null) UnityEngine.Object.DestroyImmediate(ui.gameObject);
            CgMemoriesUi.ReleaseResolvedSprites();
            Directory.CreateDirectory(TMP);
            File.WriteAllText(Path.Combine(TMP, "result.json"),
                              Newtonsoft.Json.JsonConvert.SerializeObject(result, Newtonsoft.Json.Formatting.Indented));
            if (fails.Count > 0) Debug.LogError("[seed-smoke] FAIL: " + string.Join(" | ", fails));
            else Debug.Log($"[seed-smoke] ALL PASS ({result.Count} checks)");
            EditorApplication.Exit(fails.Count == 0 ? 0 : 1);
        }
    }
}
