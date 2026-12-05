#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
自动更新 info.json 文件的脚本
扫描 QuickLocalization用汉化文本 目录下的文件，更新文件列表、SHA256 哈希、关联 Mod ID 和标准 UTC 最后修改时间。
保留 desc/target/files/lastUpdate 字段，严格向后兼容旧版 QuickLocalization。
"""

import hashlib
import json
import os
import re
import subprocess
import sys
from datetime import datetime, timezone
from functools import lru_cache
from pathlib import Path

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


def compute_sha256(file_path: Path) -> str:
    h = hashlib.sha256()
    with file_path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def to_utc_iso(dt: datetime) -> str:
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    else:
        dt = dt.astimezone(timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%SZ")


def get_git_last_commit_time(file_path: str) -> str:
    """获取指定路径的最后提交时间，统一返回标准 UTC ISO-8601 (yyyy-MM-ddTHH:mm:ssZ)"""
    try:
        cmd = ["git", "log", "-1", "--format=%aI", "--", file_path]
        result = subprocess.run(cmd, capture_output=True, text=True, cwd=os.getcwd())

        if result.returncode == 0 and result.stdout.strip():
            git_time = result.stdout.strip()
        else:
            cmd = ["git", "log", "-1", "--format=%aI"]
            result = subprocess.run(cmd, capture_output=True, text=True, cwd=os.getcwd())
            if result.returncode == 0 and result.stdout.strip():
                git_time = result.stdout.strip()
            else:
                return to_utc_iso(datetime.now(timezone.utc))

        if git_time.endswith("Z"):
            git_time = git_time[:-1] + "+00:00"
        dt = datetime.fromisoformat(git_time)
        return to_utc_iso(dt)
    except Exception as e:
        print(f"获取 {file_path} 提交时间失败: {e}")
        return to_utc_iso(datetime.now(timezone.utc))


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

    if not full_path.exists():
        print(f"目录不存在: {full_path}")
        return []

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
        relative_dir_path = str(dir_path).replace("\\", "/")
        last_update = get_git_last_commit_time(relative_dir_path)

        existing_item = existing_by_target.get(dir_name)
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

    info["LocalizationList"] = scan_directory("QuickLocalization用汉化文本/Localization", info.get("LocalizationList", []))
    info["TTTLocalizationList"] = scan_directory("QuickLocalization用汉化文本/TTTLocalization", info.get("TTTLocalizationList", []))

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

    info_path = Path("info.json")
    if info_path.exists():
        info = json.loads(info_path.read_text(encoding="utf-8"))
        for section in ("LocalizationList", "TTTLocalizationList"):
            for item in info.get(section, []):
                assert item.get("target"), f"{section} 存在空 target"
                assert item.get("lastUpdate", "").endswith("Z"), f"{item['target']} 的 lastUpdate 不是标准 UTC Z 格式"
                hashes = item.get("fileHashes") or {}
                assert len(hashes) == len(item.get("files", [])), f"{item['target']} 缺少部分 fileHashes"
                assert item.get("modIds"), f"{item['target']} 缺少 modIds"
    print("✅ self-test 通过")


if __name__ == "__main__":
    try:
        if "--self-test" in sys.argv:
            self_test()
        else:
            main()
            print("\n✅ 更新完成")
    except Exception as e:
        print(f"\n❌ 执行失败: {e}")
        sys.exit(1)
