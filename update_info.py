#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
自动更新 info.json 文件的脚本
扫描 QuickLocalization用汉化文本 目录下的文件，更新文件列表、SHA256 哈希、关联 Mod ID 和标准 UTC 最后修改时间。
保留 desc/target/files/lastUpdate 字段，严格向后兼容旧版 QuickLocalization。
"""

import argparse
import hashlib
import json
import re
import subprocess
import sys
import zipfile
from datetime import datetime, timezone
from functools import lru_cache
from pathlib import Path

PACK_ROOT = Path("QuickLocalization用汉化文本")
PACK_KINDS = ("Localization", "TTTLocalization")

# 仓库目录名与实际 UMM/Owlcat ModId 存在历史命名差异时的兜底映射
TARGET_TO_MOD_IDS = {
    "AddedFeats": ["AddedFeats", "AddedFeats_Recompile"],
    "CharacterOptionsPlus(Fix)": ["CharacterOptionsPlus"],
    "Cowboys&Demons": ["Cowboys&Demons", "CowboysAndDemons"],
    "DragonFix": ["DragonFixes", "DragonFix"],
    "ExpandedContent(Fix)": ["ExpandedContent"],
    "HomebrewArchetypes(Fix)": ["HomebrewArchetypes"],
    "MythicArcanist(Fix)": ["MythicArcanist"],
    "Nine Swords": ["VoidHeadWOTRNineSwords", "Nine Swords"],
    "PathofWar": ["PathofWar", "PathOfWar"],
    "RespecMod": ["RespecWrath", "RespecMod"],
    "TTT-Base(Fix)": ["TabletopTweaks-Base"],
    "TTT-Rework(Fix)": ["TabletopTweaks-Reworks"],
    "Trained Magus&Scion": ["Trained Magus&Scion", "TrainedMagusAndScion"],
    "WOTR_PATH_OF_XXX": ["WOTR_PATH_OF_BLING", "WOTR_PATH_OF_RAGE", "WOTR_PATH_OF_HELL"],
    "WorldCrawl": ["WorldCrawl", "WrathScaling"],
    "BrokenFeatures": ["CyniikalBrokenFeatures", "BrokenFeatures"],
    "EbonsContentMod": ["EbonsContentMod", "EbonsContent"],
}


@lru_cache(maxsize=1)
def lf_paths():
    """只还原 Git 检出时展开的换行。仓库中也有原本就是 CRLF 的译文。"""
    try:
        result = subprocess.run(
            ["git", "ls-files", "--eol", "-z", "--", str(PACK_ROOT)],
            capture_output=True,
        )
    except FileNotFoundError:
        return set()
    if result.returncode:
        return set()
    return {
        Path(row.split("\t", 1)[1])
        for row in result.stdout.decode("utf-8").split("\0")
        if row.startswith("i/lf ")
    }


def archive_bytes(path: Path) -> bytes:
    data = path.read_bytes()
    return data.replace(b"\r\n", b"\n") if path in lf_paths() else data


def compute_sha256(file_path: Path) -> str:
    return hashlib.sha256(archive_bytes(file_path)).hexdigest()


def to_utc_iso(dt: datetime) -> str:
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    else:
        dt = dt.astimezone(timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%SZ")


def last_update_time(directory: Path, hashes: dict, existing: dict) -> str:
    """保留未变译文的时间，已提交时取 Git 时间，本地修改或无 Git 时取文件时间。"""
    previous = existing.get("fileHashes") or {}
    timestamp = existing.get("lastUpdate") or ""
    if hashes == previous and timestamp.endswith("Z"):
        return timestamp
    try:
        path = directory.as_posix()
        status = subprocess.run(["git", "status", "--porcelain", "--", path], capture_output=True, check=True)
        if not status.stdout:
            cmd = ["git", "log", "-1", "--format=%at", "--", path]
            seconds = subprocess.run(cmd, capture_output=True, check=True).stdout.strip()
            if seconds:
                return to_utc_iso(datetime.fromtimestamp(int(seconds), timezone.utc))
    except (OSError, subprocess.CalledProcessError):
        pass

    changed = [directory / name for name, digest in hashes.items() if previous.get(name) != digest]
    if not changed or previous.keys() - hashes.keys():
        changed.append(directory)
    mtime = max(p.stat().st_mtime for p in changed)
    return to_utc_iso(datetime.fromtimestamp(mtime, timezone.utc))


def extract_mod_ids(dir_path: Path, dir_name: str, kind: str, json_files: list) -> list:
    """从 TTT ModPath 与内置映射提取该汉化包关联的 ModId 列表"""
    mod_ids = []
    seen = set()

    def add_id(val: str):
        v = (val or "").strip()
        if v and v.lower() not in seen:
            seen.add(v.lower())
            mod_ids.append(v)

    for known in TARGET_TO_MOD_IDS.get(dir_name, []):
        add_id(known)

    if kind == "TTTLocalization":
        for fname in json_files:
            try:
                data = json.loads((dir_path / fname).read_text(encoding="utf-8-sig"))
                if isinstance(data, dict):
                    mod_path = data.get("ModPath") or ""
                    if isinstance(mod_path, str) and mod_path.strip():
                        first_seg = mod_path.replace("\\", "/").strip("/").split("/")[0]
                        add_id(first_seg)
            except Exception:
                pass

    if not mod_ids:
        add_id(dir_name)

    return mod_ids


@lru_cache(maxsize=1)
def readme_index():
    """解析 README，返回 (小节 [(名称, 正文)], 表格短名 {名称: 短名})"""
    try:
        text = Path("README.md").read_text(encoding="utf-8")
    except OSError:
        return [], {}
    headings = list(re.finditer(r"^### \[([^\]]+)\]\([^)]*\)\s*$", text, re.M))
    sections = []
    for i, match in enumerate(headings):
        end = headings[i + 1].start() if i + 1 < len(headings) else len(text)
        sections.append((match.group(1), text[match.end() : end]))
    rows = {
        m.group(1): m.group(2).strip()
        for m in re.finditer(r"^\| *\[([^\]]+)\]\(#[^)]+\) *\|([^|]*)\|", text, re.M)
    }
    return sections, rows


def readme_desc(target: str, kind: str) -> str:
    """用 README 对应 MOD 小节的「短名 - 简介」作 desc，找不到返回空串"""
    sections, rows = readme_index()
    needle = f"QuickLocalization用汉化文本/{kind}/{target}"
    label = body = None
    for section_label, section_body in sections:
        if needle in section_body:
            label, body = section_label, section_body
            break
    if label is None:
        for section_label, section_body in sections:
            if section_label == target:
                label, body = section_label, section_body
                break
    short = rows.get(label) if label else rows.get(target)
    intro = None
    if body:
        for line in body.splitlines():
            text = line.strip()
            if text.startswith("+ "):
                text = text[2:].strip()
                if text.startswith(("**注意", "特别注意", "**建议")):
                    continue
                intro = text.replace("<br>", "").strip()
                break
    if short and intro:
        return f"{short} - {intro}"
    return short or intro or ""


def scan_directory(base_path: str, target_list: list) -> list:
    """扫描指定目录，返回更新后的完整条目列表（自动清除已从磁盘删除的孤立条目）"""
    full_path = Path(base_path)
    kind = full_path.name
    print(f"\n扫描目录: {full_path}")

    if not full_path.is_dir():
        raise FileNotFoundError(f"目录不存在: {full_path}")

    existing_by_target = {item["target"]: item for item in target_list if isinstance(item, dict) and "target" in item}
    updated_list = []

    directories = sorted((d for d in full_path.iterdir() if d.is_dir()), key=lambda d: d.name)
    print(f"找到 {len(directories)} 个子目录: {[d.name for d in directories]}")

    for dir_path in directories:
        dir_name = dir_path.name
        json_files = sorted(f.name for f in dir_path.iterdir() if f.is_file() and f.suffix.lower() == ".json")

        if not json_files:
            print(f"  {dir_name}: 跳过，没有JSON文件")
            continue

        file_hashes = {fname: compute_sha256(dir_path / fname) for fname in json_files}
        mod_ids = extract_mod_ids(dir_path, dir_name, kind, json_files)
        existing_item = existing_by_target.get(dir_name)
        last_update = last_update_time(dir_path, file_hashes, existing_item or {})
        if existing_item:
            desc = existing_item.get("desc") or ""
            if not desc or desc == dir_name:
                desc = readme_desc(dir_name, kind) or dir_name
        else:
            desc = readme_desc(dir_name, kind)
            if not desc:
                desc = dir_name
                print(f"::warning:: {kind}/{dir_name} 在 README 中找不到介绍，desc 暂用目录名")

        entry = {
            "desc": desc,
            "target": dir_name,
            "files": json_files,
            "lastUpdate": last_update,
            "fileHashes": file_hashes,
            "modIds": mod_ids,
        }
        updated_list.append(entry)
        print(f"  {dir_name}: {len(json_files)} 个文件, modIds={mod_ids}")

    updated_list.sort(key=lambda x: x["target"])
    return updated_list


def main():
    print("=== 开始更新 info.json ===")
    info_path = Path("info.json")
    if info_path.exists():
        try:
            info = json.loads(info_path.read_text(encoding="utf-8"))
        except Exception as e:
            print(f"读取 info.json 失败: {e}，重建结构")
            info = {"LocalizationList": [], "TTTLocalizationList": []}
    else:
        info = {"LocalizationList": [], "TTTLocalizationList": []}

    for kind in PACK_KINDS:
        section = kind + "List"
        info[section] = scan_directory(PACK_ROOT / kind, info.get(section, []))

    with open(info_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(info, f, ensure_ascii=False, indent=2)
        f.write("\n")

    print(f"\ninfo.json 更新完成: 常规 {len(info['LocalizationList'])} 个, TTT {len(info['TTTLocalizationList'])} 个")


def self_test():
    """断言 README 解析、SHA256 与 info.json 结构均正确"""
    for target, kind in [
        ("WorldCrawl", "Localization"),
        ("BrawlerClassWrath", "Localization"),
        ("TTT-Base(Fix)", "TTTLocalization"),
    ]:
        desc = readme_desc(target, kind)
        assert desc and desc != target, f"{target} 未从 README 解析出简介"

    info = json.loads(Path("info.json").read_text(encoding="utf-8"))
    payload = {}
    for kind in PACK_KINDS:
        section = kind + "List"
        root = PACK_ROOT / kind
        files = {
            (d.name, f.name): f
            for d in root.iterdir() if d.is_dir() and not d.is_symlink()
            for f in d.iterdir() if f.is_file() and not f.is_symlink() and f.suffix.lower() == ".json"
        }
        targets = set()
        for item in info[section]:
            target = item["target"]
            if not target or target in targets or not item.get("modIds"):
                raise ValueError(f"{section} 的 target 重复、为空或缺少 modIds: {target}")
            targets.add(target)
            datetime.strptime(item["lastUpdate"], "%Y-%m-%dT%H:%M:%SZ")
            hashes = item["fileHashes"]
            if not hashes or sorted(hashes) != sorted(item["files"]):
                raise ValueError(f"{target} 的文件列表与哈希键不一致")
            for name, expected in hashes.items():
                path = files.pop((target, name), None)
                if path is None:
                    raise ValueError(f"清单文件不存在或路径无效: {kind}/{target}/{name}")
                data = archive_bytes(path)
                if hashlib.sha256(data).hexdigest() != expected:
                    raise ValueError(f"SHA256 不匹配: {path}")
                payload[f"QuickLocalization/{kind}/{target}/{name}"] = data
        if not targets or files:
            raise ValueError(f"{section} 为空或有文件未列入清单: {list(files)}")
    print(f"✅ self-test 通过，已核对 {len(payload)} 个文件")
    return payload


def offline_pack(output: Path):
    """仅包含已校验的译文，固定排序、时间与文件权限以便复现。"""
    if output.suffix.lower() != ".zip":
        raise ValueError("离线包路径必须以 .zip 结尾")
    payload = self_test()
    output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(output, "w") as archive:
        for name, data in sorted(payload.items()):
            entry = zipfile.ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED)
    print(f"离线汉化包: {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--self-test", action="store_true", help="核对清单、文件列表与 SHA256")
    mode.add_argument("--offline-pack", type=Path, metavar="FILE.zip", help="按现有清单校验并生成纯译文离线包")
    args = parser.parse_args()
    try:
        if args.self_test:
            self_test()
        elif args.offline_pack:
            offline_pack(args.offline_pack)
        else:
            main()
            print("\n✅ 更新完成")
    except Exception as e:
        print(f"\n❌ 执行失败: {e}")
        sys.exit(1)
