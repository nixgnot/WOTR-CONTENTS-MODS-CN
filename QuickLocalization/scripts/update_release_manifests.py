#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
同步并校验 QuickLocalization 的发版清单元文件：
- QuickLocalization/Info.json
- QuickLocalization/Repository.json
- QuickLocalization/ModFinderManifest.json
"""

import argparse
import json
import re
import sys
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
INFO_PATH = ROOT / "Info.json"
REPO_PATH = ROOT / "Repository.json"
MF_PATH = ROOT / "ModFinderManifest.json"

VERSION_PATTERN = re.compile(r"^\d+(?:\.\d+)*[a-zA-Z]?$")


def normalize_version(raw: str) -> str:
    v = raw.strip()
    if v.startswith("v"):
        v = v[1:]
    if not VERSION_PATTERN.match(v):
        raise ValueError(f"版本号 '{raw}' 不符合 ModFinder 格式 (例如 1.5.0 或 v1.5.0)")
    return v


def read_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: Path, data: dict):
    with path.open("w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.write("\n")


def check_consistency() -> int:
    info = read_json(INFO_PATH)
    repo = read_json(REPO_PATH)
    mf = read_json(MF_PATH)

    ver_info = normalize_version(info["Version"])
    mod_id = info["Id"]

    releases = repo.get("Releases") or []
    assert releases and releases[0]["Id"] == mod_id, "Repository.json Releases[0].Id 与 Info.json 不一致"
    ver_repo = normalize_version(releases[0]["Version"])
    assert ver_repo == ver_info, f"Repository.json 版本 ({ver_repo}) != Info.json 版本 ({ver_info})"

    assert mf["Id"]["Id"] == mod_id and mf["Id"]["Type"] == "UMM", "ModFinderManifest.json Id 不匹配"
    ver_mf = normalize_version(mf["Version"]["Latest"]["Version"])
    assert ver_mf == ver_info, f"ModFinderManifest.json 版本 ({ver_mf}) != Info.json 版本 ({ver_info})"
    assert releases[0]["DownloadUrl"] == mf["Version"]["Latest"]["Url"], "Repository.json 与 ModFinderManifest.json 下载地址不一致"

    print(f"✅ 清单一致性校验通过 (Id={mod_id}, Version={ver_info})")
    return 0


def update_manifests(raw_version: str, asset_url: str = None, changelog: str = None) -> int:
    ver = normalize_version(raw_version)
    tag = f"v{ver}"
    url = asset_url or f"https://github.com/nixgnot/WOTR-CONTENTS-MODS-CN/releases/download/{tag}/QuickLocalization-{ver}.zip"
    now_iso = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    info = read_json(INFO_PATH)
    info["Version"] = ver
    write_json(INFO_PATH, info)

    repo = read_json(REPO_PATH)
    repo["Releases"] = [
        {
            "Id": info["Id"],
            "Version": ver,
            "DownloadUrl": url,
        }
    ]
    write_json(REPO_PATH, repo)

    mf = read_json(MF_PATH)
    mf["Version"]["Latest"] = {
        "Version": ver,
        "Url": url,
        "Changelog": "",
    }
    mf["Version"]["LastUpdated"] = now_iso
    mf["LastChecked"] = now_iso

    history = [h for h in mf["Version"].get("VersionHistory", []) if normalize_version(h.get("Version", "0")) != ver]
    entry_notes = (changelog or f"QuickLocalization v{ver}").replace("\r\n", "\n").strip()
    history.insert(0, {"Version": ver, "Url": None, "Changelog": entry_notes})
    mf["Version"]["VersionHistory"] = history[:10]
    write_json(MF_PATH, mf)

    print(f"✅ 已同步更新 Info.json, Repository.json, ModFinderManifest.json -> v{ver}")
    return check_consistency()


def main():
    parser = argparse.ArgumentParser(description="更新或校验 QuickLocalization 发版清单")
    parser.add_argument("--check", action="store_true", help="仅检查各清单版本号与下载链接是否一致")
    parser.add_argument("--version", help="目标版本号 (例如 1.5.0 或 v1.5.0)")
    parser.add_argument("--asset-url", help="覆盖默认的 Release Zip 下载链接")
    parser.add_argument("--changelog", help="Release 更新日志文本")
    parser.add_argument("--changelog-file", help="从文件读取 Release 更新日志文本")
    args = parser.parse_args()

    if args.check:
        sys.exit(check_consistency())

    if not args.version:
        parser.error("请指定 --check 或 --version")

    notes = args.changelog
    if args.changelog_file:
        notes = Path(args.changelog_file).read_text(encoding="utf-8")

    sys.exit(update_manifests(args.version, args.asset_url, notes))


if __name__ == "__main__":
    main()
