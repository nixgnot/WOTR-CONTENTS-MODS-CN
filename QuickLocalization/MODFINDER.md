# QuickLocalization 自动更新与 ModFinder 接入指南

## 一、三层自动更新体系
1. **汉化包增量更新**（`info.json` + `LocalizationScanner`）：
   - `update_info.py` 在每次汉化文本推送后自动计算每个目录的 `fileHashes` (SHA256)、`modIds` 与标准 UTC `lastUpdate`。
   - QuickLocalization 客户端优先通过 `fileHashes` 做逐文件差分更新，并原子落盘至本地。
2. **UMM 原生本体更新**（`Info.json` + `Repository.json`）：
   - `Info.json` 已补充 `HomePage` 与 `Repository`，指向仓库中的 `QuickLocalization/Repository.json`。
   - QuickLocalization 启动检查更新时亦会自动校验本体新版本并在面板顶部提示。
3. **ModFinder 外部清单接入**（`QuickLocalization/ModFinderManifest.json`）：
   - 本仓库 `README.md` 体积较大（>400KB）且同时存在非 QL 的转载 Release，因此采用 ModFinder 官方 `MasterManifest.ExternalManifestUrls` 机制，由本仓库直接托管精简的单 Mod 清单文件 [ModFinderManifest.json](ModFinderManifest.json)。

---

## 二、向 ModFinder 提交 PR 的操作步骤

向 [Pathfinder-WOTR-Modding-Community/ModFinder](https://github.com/Pathfinder-WOTR-Modding-Community/ModFinder) 提交 PR，修改 `ManifestUpdater/Resources/master_manifest.json`：

```json
{
  "GeneratedManifestUrl": "https://raw.githubusercontent.com/Pathfinder-WOTR-Modding-Community/ModFinder/main/ManifestUpdater/Resources/generated_manifest.json",
  "ExternalManifestUrls": [
    "https://raw.githubusercontent.com/nixgnot/WOTR-CONTENTS-MODS-CN/main/QuickLocalization/ModFinderManifest.json"
  ]
}
```

### 清单关键约束核对
- `Id.Id` = `"QuickLocalization"`，`Id.Type` = `"UMM"`（与 `QuickLocalization/Info.json` 完全一致）。
- Release Zip（例如 `QuickLocalization-1.5.0.zip`）内**只包含** `QuickLocalization/{QuickLocalization.dll, Info.json, config.json}`，不包含玩家本地 `Localization/`、`TTTLocalization/`、`Settings.xml`、`Feedback/` 等目录，确保通过 ModFinder / UMM 更新时不会覆盖玩家个人汉化或设置。
- GitHub Release 的 Tag 必须使用小写 `v` 前缀或纯版本号（例如 `v1.5.0`），并与 `Info.json` 中的 `Version`（`1.5.0`）保持一致。

---

## 三、发版标准流程

1. 同步更新清单元文件（或在合并前跑一次校验）：
   ```powershell
   python QuickLocalization/scripts/update_release_manifests.py --version 1.5.0
   ```
2. 本地测试、构建并打干净发布包（加 `-Deploy` 可同步安全部署到本地游戏测试）：
   ```powershell
   pwsh -File QuickLocalization/scripts/build-and-package.ps1
   ```
3. 将生成的 `QuickLocalization/dist/QuickLocalization-<version>.zip` 作为 **第一个资产** 上传到 GitHub Release，Tag 填 `v<version>`（如 `v1.5.0`）。
4. 发布 Release 后，`.github/workflows/release-ql.yml` 会自动将 `Repository.json` 和 `ModFinderManifest.json` 同步至最新版本号、下载链接与 Release Notes。
