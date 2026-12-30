"""检查 FileShare.Presentation 英文语言包里是否存在源码中完全未引用的翻译 key。

用法：python tools/check_localization_keys.py
退出码 0 表示没有未使用项；1 表示发现未使用项。
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PACK_PATH = ROOT / "FileShare.Presentation" / "Localization" / "packs" / "en-US.json"
SOURCE_EXTS = {".cs", ".xaml", ".axaml"}
SKIP_PARTS = {"bin", "obj", ".git"}


def main() -> int:
    translations = json.loads(PACK_PATH.read_text(encoding="utf-8-sig"))["translations"]
    chunks: list[str] = []
    for path in ROOT.rglob("*"):
        if not path.is_file() or path.suffix.lower() not in SOURCE_EXTS:
            continue
        if any(part in SKIP_PARTS for part in path.parts):
            continue
        try:
            chunks.append(path.read_text(encoding="utf-8-sig", errors="ignore"))
        except OSError:
            continue
    corpus = "\n".join(chunks)

    def variants(key: str) -> set[str]:
        escaped = (
            key.replace("\\", "\\\\")
            .replace("\n", "\\n")
            .replace("\r", "\\r")
            .replace("\t", "\\t")
        )
        xml_escaped = key.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
        return {key, escaped, xml_escaped}

    unused = sorted(k for k in translations if not any(v in corpus for v in variants(k)))
    print(f"unused count {len(unused)}")
    for key in unused:
        print(f"{key!r} => {translations[key]}")
    return 1 if unused else 0


if __name__ == "__main__":
    sys.exit(main())