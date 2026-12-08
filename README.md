# tkfm-unity-player

《天下布魔》（`com.pinkcore.tkfm`）的**离线 CG 播放器 Unity 工程**。仓库只含播放器代码与少量内置 UI 种子/图标；游戏本体、APK 和资源 bundle 均不在仓库内。

## 功能

- **CG 播放**：按剧本 JSON `[i, op, [args]]` 逐指令复原运镜、人物/表情、部件显隐、特效、闪光/淡化、对白与语音；Web 端与 Unity 端行为逐项对账。
- **CG 图鉴**：角色/CG 分类筛选与搜索、缩略图分批装载、原生 CG 预览。
- **角色鉴赏**：网格选人、spine 立绘缩放/拖动、触摸分区反应、语音鉴赏、双人组合模式。
- **回忆界面**：按游戏 prefab 真值复原的页签、列表与背景粒子效果。
- **设备端数据导入**：Android SAF/zip 导入、增量更新、种子同步、结果页重启；首次导入无外部数据也能用内置 UI 种子出图。

## 环境与运行

- Unity **2022.3.62f2**（内置 URP 无关，使用内置渲染管线），spine-csharp/unity **3.8** 位于 `Assets/Spine`。
- 打开 `Assets/Scenes/TkfmPlayer.unity`，按 Play 即可。`Assets/Scenes/Probe.unity` 是真机探针场景。
- 数据根目录解析顺序：环境变量 `TKFM_PLAYERDATA` → 工程根 `playerdata-path.txt` → `../playerdata` → `persistentDataPath/playerdata` → Android `getFilesDir()/playerdata` → `StreamingAssets`。
  游戏数据（剧本、文本、音频、bundle、图鉴 JSON）需要自行从已安装的游戏导出；仓库不包含这些数据。Android 设备上可在应用内通过「导入/更新」页选择数据 zip。
- 构建 Android APK：以 batchmode 运行 `-executeMethod TkfmPlayerApkBuild.Build`（IL2CPP / ARM64 / GLES3，包名 `com.tkfm.cgplayer`）。

## 目录

| 路径 | 内容 |
|---|---|
| `Assets/TkfmPlayer/` | 播放器运行时代码：播放核心（`CgRunner`/`CgPage`/`CgStage`/`CgEffects`）、音频、UI、图鉴、角色鉴赏、回忆页、导入管线 |
| `Assets/TkfmPlayer/Import/` | 设备端数据管线：解包、剧本/表解析、图鉴构建、UI 种子同步 |
| `Assets/TkfmPlayer/Resources/UiSeed/` | 内置 UI 兜底素材（无外部数据时的最小显示集合） |
| `Assets/TkfmPlayer/Icons/Android/` | Android legacy/round/自适应图标各密度 |
| `Assets/Editor/` | 冒烟测试、出图探针、APK 构建入口 |
| `Assets/Spine/` | spine-csharp/unity 3.8（含 `rotate:270` 修复） |
| `AGENTS.md` / `TODO.md` | 详细索引、逆向口径与待办事项 |

## 验证

在 Unity 中以 batchmode 运行冒烟/探针入口（exit 0 表示全部通过），例如：

```bash
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgPlayerProbe.Run -logFile out/probe.log -quit
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgGallerySmoke.Run -logFile out/gallery_smoke.log -quit
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgCharaViewerSmoke.Run -logFile out/chara_smoke.log -quit
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgMemoriesSmoke.Run -logFile out/memories_smoke.log -quit
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgHomeSmoke.Run -logFile out/home_smoke.log -quit
Unity.exe -batchmode -projectPath <本仓库路径> -executeMethod CgUpdateImportSmoke.Run -logFile out/update_import_smoke.log -quit
```

更多命令、验收基线与真机参数见 `AGENTS.md` §二、§三。

## 说明

本项目为非官方的离线播放器实现，与游戏原作者/发行方无关联。仓库内少量 UI 种子图与图标用于复原离线界面，相关素材版权归原权利人所有；请不要将本仓库用于商业用途或分发游戏本体资源。
