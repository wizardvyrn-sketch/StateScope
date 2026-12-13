#!/usr/bin/env python3
"""定義の書き方(キー)を、回帰の定義(サンプル・自己試験・別モジュールのサンプル)で使っているかを数える(1.55A、S-1)。

関門の合否にはしない(参考の数)。新しい書き方が単体テストだけで確かめられ、サンプル・自己試験の
シナリオで一度も使われていないことを、版ごとに見えるようにする。

書けるキーは Core の型から作った JSON Schema(`statescope schema`、型が唯一の正)から列挙する。
キーの道筋は `種類:親.子`。辞書の任意の名前は `*`、一覧は道筋に出さない(例: `model:terminals.*.states.*.expect`)。
同じ形の型の同じ名前のキー(期待値の演算子・操作の種類など、いくつもの場所に出るもの)は 1 つの「書き方」にまとめ、
一番短い道筋で示す(places = 出る場所の数)。どこか 1 か所で使えば「使っている」に数える。

    python -X utf8 scripts/definition_key_usage.py                 # 表(Markdown)
    python -X utf8 scripts/definition_key_usage.py --unused        # 回帰の定義で使っていないキーだけ
    python -X utf8 scripts/definition_key_usage.py --json out.json # 機械で読む形も書く
    python -X utf8 scripts/definition_key_usage.py --schemas <dir> # 作り済みの JSON Schema を使う(dotnet を呼ばない)

要るもの: Python 3.9 以上と PyYAML(`pip install pyyaml`)、--schemas が無ければ .NET 10 SDK。
「単体テストに出る」は tests/ の C# のソースに `キー:` の形の文字列があるかで見る(粗い目安)。
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

try:
    import yaml
except ImportError:  # pragma: no cover
    sys.exit("PyYAML is required: pip install pyyaml")

ROOT = Path(__file__).resolve().parent.parent


class DefLoader(yaml.SafeLoader):
    """YAML 1.2 に近い読み方: `on` / `off` / `yes` / `no` は文字のまま(YamlDotNet と同じ。シナリオの `on:` を True にしない)。"""


DefLoader.yaml_implicit_resolvers = {
    k: [(tag, rx) for tag, rx in v if tag != "tag:yaml.org,2002:bool"] for k, v in yaml.SafeLoader.yaml_implicit_resolvers.items()
}
DefLoader.add_implicit_resolver("tag:yaml.org,2002:bool", re.compile(r"^(?:true|True|TRUE|false|False|FALSE)$"), list("tTfF"))
KINDS = ["system", "screens", "model", "scenario", "known"]


def kind_of(defs: Path, file: Path) -> str | None:
    rel = file.relative_to(defs).as_posix()
    if rel == "system.yaml":
        return "system"
    if rel == "known.yaml":
        return "known"
    top = rel.split("/")[0]
    return {"screens": "screens", "model": "model", "scenarios": "scenario"}.get(top)


def definition_folders() -> list[Path]:
    """回帰の定義のフォルダ(system.yaml のあるフォルダ)。実の記録・秘密は読まない(YAML の定義だけ)。"""
    found = []
    for base in [ROOT / "sample", ROOT / "selftest", ROOT / "extensions"]:
        for system in sorted(base.rglob("system.yaml")):
            if any(p in ("bin", "obj", "runs", "secrets") for p in system.parts):
                continue
            found.append(system.parent)
    return found


class Schema:
    def __init__(self, root: dict):
        self.root = root

    def resolve(self, node: dict) -> dict:
        seen = 0
        while isinstance(node, dict) and "$ref" in node and seen < 20:
            ref = node["$ref"]
            node = self.root
            for part in ref.lstrip("#/").split("/"):
                if part:
                    node = node[part.replace("~1", "/").replace("~0", "~")]
            seen += 1
        return node

    def branches(self, node: dict) -> list[dict]:
        """anyOf / oneOf を開き、一覧(items)は中身にする。オブジェクトの形のものだけ返す。"""
        node = self.resolve(node)
        out = []
        for alt in node.get("anyOf", []) + node.get("oneOf", []):
            out += self.branches(alt)
        types = node.get("type")
        types = types if isinstance(types, list) else [types]
        if "array" in types and isinstance(node.get("items"), dict):
            out += self.branches(node["items"])
        if "properties" in node or isinstance(node.get("additionalProperties"), dict):
            out.append(node)
        return out


def all_paths(schema: Schema, kind: str) -> dict[str, str]:
    """キーの道筋 → 書き方の鍵(同じ形の型の同じ名前のキーは同じ鍵。期待値の演算子・操作の種類のように、いくつもの場所に出る形をまとめる)。"""
    paths: dict[str, str] = {}

    def walk(node: dict, prefix: str, depth: int):
        if depth > 12:
            return
        for b in schema.branches(node):
            shape = json.dumps(sorted((b.get("properties") or {}).keys()))
            for name, sub in (b.get("properties") or {}).items():
                p = f"{prefix}.{name}" if prefix else name
                if p not in paths:
                    paths[p] = f"{kind}|{shape}|{name}"
                    walk(sub, p, depth + 1)
            ap = b.get("additionalProperties")
            if isinstance(ap, dict) and schema.branches(ap):
                walk(ap, f"{prefix}.*" if prefix else "*", depth + 1)

    walk(schema.root, "", 0)
    return {f"{kind}:{p}": shape for p, shape in paths.items()}


def used_paths(schema: Schema, kind: str, data, unknown: set[str]) -> set[str]:
    used: set[str] = set()

    def walk(value, node: dict, prefix: str):
        if isinstance(value, list):
            for v in value:
                walk(v, node, prefix)
            return
        if not isinstance(value, dict):
            return
        branches = schema.branches(node)
        if not branches:
            return
        for key, v in value.items():
            key = str(key)
            sub = next((b["properties"][key] for b in branches if key in (b.get("properties") or {})), None)
            if sub is not None:
                p = f"{prefix}.{key}" if prefix else key
                used.add(p)
                walk(v, sub, p)
                continue
            ap = next((b["additionalProperties"] for b in branches if isinstance(b.get("additionalProperties"), dict)), None)
            if ap is not None:
                walk(v, ap, f"{prefix}.*" if prefix else "*")
            else:
                unknown.add(f"{kind}:{prefix}.{key}" if prefix else f"{kind}:{key}")

    walk(data, schema.root, "")
    return {f"{kind}:{p}" for p in used}


def make_schemas(out: Path) -> None:
    cmd = ["dotnet", "run", "--project", str(ROOT / "src" / "StateScope.Host"), "--", "schema", str(out)]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        sys.exit(f"statescope schema failed:\n{r.stdout}\n{r.stderr}")


def test_key_names() -> set[str]:
    names: set[str] = set()
    for f in (ROOT / "tests").rglob("*.cs"):
        if any(p in ("bin", "obj") for p in f.parts):
            continue
        names.update(re.findall(r"\b([A-Za-z][A-Za-z0-9]*)\s*:", f.read_text(encoding="utf-8", errors="replace")))
    return names


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--schemas", help="folder with *.schema.json from `statescope schema` (default: make them now)")
    ap.add_argument("--unused", action="store_true", help="list only keys that no regression definition uses")
    ap.add_argument("--json", help="also write the result as JSON to this file")
    args = ap.parse_args()

    with tempfile.TemporaryDirectory() as tmp:
        sdir = Path(args.schemas) if args.schemas else Path(tmp)
        if not args.schemas:
            make_schemas(sdir)
        schemas = {k: Schema(json.loads((sdir / f"{k}.schema.json").read_text(encoding="utf-8"))) for k in KINDS}

    every: dict[str, str] = {}
    for k in KINDS:
        every.update(all_paths(schemas[k], k))

    folders = definition_folders()
    users: dict[str, set[str]] = {}
    unknown: set[str] = set()
    for defs in folders:
        label = defs.relative_to(ROOT).as_posix()
        for f in sorted(defs.rglob("*.yaml")):
            kind = kind_of(defs, f)
            if kind is None:
                continue
            try:
                data = yaml.load(f.read_text(encoding="utf-8"), Loader=DefLoader)
            except yaml.YAMLError as e:
                print(f"warning: {f.relative_to(ROOT).as_posix()}: {e.__class__.__name__}", file=sys.stderr)
                continue
            for p in used_paths(schemas[kind], kind, data, unknown):
                users.setdefault(p, set()).add(label)

    in_tests = test_key_names()
    # 書き方ごと(同じ形の型の同じ名前のキー)にまとめる。代表は一番短い道筋
    groups: dict[str, list[str]] = {}
    for p, shape in every.items():
        groups.setdefault(shape, []).append(p)
    rows = []
    for shape, paths in groups.items():
        paths.sort(key=lambda x: (x.count("."), len(x), x))
        leaf = paths[0].split(":", 1)[1].split(".")[-1]
        where = sorted(set().union(*(users.get(p, set()) for p in paths)))
        status = "used" if where else ("tests-only" if leaf in in_tests else "nowhere")
        rows.append({"key": paths[0], "places": len(paths), "status": status, "definitions": where})
    rows.sort(key=lambda r: r["key"])

    counts = {s: sum(1 for r in rows if r["status"] == s) for s in ("used", "tests-only", "nowhere")}
    print(f"definition keys: {len(rows)} in {len(every)} places (used in regression definitions {counts['used']}, "
          f"only in unit tests {counts['tests-only']}, nowhere {counts['nowhere']}); "
          f"definition folders: {len(folders)}")
    if unknown:
        print(f"keys in definitions not in the schema (custom readers or typos): {', '.join(sorted(unknown))}")
    print()
    print("| key (shortest place) | places | status | regression definitions |")
    print("|---|---|---|---|")
    for r in rows:
        if args.unused and r["status"] == "used":
            continue
        print(f"| `{r['key']}` | {r['places']} | {r['status']} | {', '.join(r['definitions'])} |")
    if args.json:
        Path(args.json).write_text(json.dumps({"counts": counts, "folders": [d.relative_to(ROOT).as_posix() for d in folders],
                                               "unknown": sorted(unknown), "keys": rows}, ensure_ascii=False, indent=2), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
