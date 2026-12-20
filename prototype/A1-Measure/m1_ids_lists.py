"""A-1 measurement 1: Compose testTag as resource id (testTagsAsResourceId on / off), own RecyclerView and LazyColumn (rows not in the tree).
Needs a running emulator with out/bridge.apk and the sample app installed.  python -X utf8 m1_ids_lists.py [debug|release]
"""
import json
import sys
import time

import a1lib as L

variant = sys.argv[1] if len(sys.argv) > 1 else "debug"
res = {"variant": variant}
b = L.Bridge()


def tree_of(pkg=L.SAMPLE):
    r, ms = b.call(op="tree")
    wins = [w for w in r["windows"] if w.get("pkg") == pkg and "root" in w]
    return r, ms, wins


def ids_of(wins):
    out = []
    for w in wins:
        for n in L.walk(w["root"]):
            if n.get("id"):
                out.append(n["id"])
    return out


# ---- Compose testTag, rid off / on
for rid in ("false", "true"):
    L.launch(".ComposeActivity", "--ez", "rid", rid, "--ei", "n", "100")
    time.sleep(1.5)
    r, ms, wins = tree_of()
    nodes = [n for w in wins for n in L.walk(w["root"])]
    ids = [n["id"] for n in nodes if n.get("id")]
    tags = ["txt_status", "btn_inc", "btn_inc_later", "fld_name", "txt_picked", "list", "row_0"]
    res[f"compose_rid_{rid}"] = {
        "nodes": len(nodes),
        "ids_total": len(ids),
        "ids_sample": ids[:10],
        "tags_found_as_id": [t for t in tags if any(i == t or i.endswith(":id/" + t) for i in ids)],
        "tags_found_by_find": {t: b.call(op="find", match={"id": t})[0]["found"] for t in tags},
        "desc_only_found": b.call(op="find", match={"desc": "cd_only"})[0]["found"],
        "row_ids_in_tree": len([i for i in ids if i.startswith("row_")]),
        "read_ms": r["stat"]["read_ms"],
        "texts": sorted({n.get("text") for n in nodes if n.get("text")})[:12],
        "compose_view_cls": sorted({n["cls"] for n in nodes if "Compose" in n["cls"]})[:3],
    }
    # an action by tag (only meaningful when the id is visible)
    a, _ = b.call(op="act", action="click", match={"id": "btn_inc"})
    res[f"compose_rid_{rid}"]["act_btn_inc"] = {k: a.get(k) for k in ("found", "performed", "via_ancestor")}

# ---- LazyColumn: which rows are in the tree, scrolling (rid on)
L.launch(".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "300")
time.sleep(1.5)


def rows_in_tree():
    r, ms, wins = tree_of()
    rows = []
    for w in wins:
        for n in L.walk(w["root"]):
            i = n.get("id") or ""
            if i.startswith("row_"):
                rows.append(int(i[4:]))
    lst = [n for w in wins for n in L.walk(w["root"]) if n.get("id") == "list"]
    return sorted(rows), (lst[0] if lst else None), ms


rows0, lst, ms = rows_in_tree()
res["lazy"] = {"rows_0": [rows0[0], rows0[-1], len(rows0)] if rows0 else [], "list_node": {k: lst.get(k) for k in ("cls", "rows", "cols", "st")} if lst else None}
res["lazy"]["row_250_found_before_scroll"] = b.call(op="find", match={"id": "row_250"})[0]["found"]
sc, _ = b.call(op="act", action="scroll", match={"id": "list"})
time.sleep(0.8)
rows1, lst1, _ = rows_in_tree()
res["lazy"]["scroll_forward_performed"] = sc.get("performed")
res["lazy"]["rows_after_scroll"] = [rows1[0], rows1[-1], len(rows1)] if rows1 else []
sr, _ = b.call(op="act", action="scroll_row", match={"id": "list"}, row=250)
time.sleep(0.8)
rows2, _, _ = rows_in_tree()
res["lazy"]["scroll_row_250_performed"] = sr.get("performed")
res["lazy"]["rows_after_scroll_row"] = [rows2[0], rows2[-1], len(rows2)] if rows2 else []
res["lazy"]["row_250_found_after"] = b.call(op="find", match={"id": "row_250"})[0]["found"]
c, _ = b.call(op="act", action="click", match={"id": "row_250"})
time.sleep(0.4)
picked, _ = b.call(op="find", match={"id": "txt_picked"})
res["lazy"]["click_row_250"] = {k: c.get(k) for k in ("found", "performed", "via_ancestor")}
res["lazy"]["picked_text"] = [n.get("text") for n in picked["nodes"]]

# ---- own RecyclerView (views): rows, collection info, scroll
L.launch(".RvActivity", "--ei", "n", "300")
time.sleep(1.5)
r, ms, wins = tree_of()
nodes = [n for w in wins for n in L.walk(w["root"])]
labels = [n for n in nodes if (n.get("id") or "").endswith(":id/row_label")]
lst = [n for n in nodes if (n.get("id") or "").endswith(":id/rv_list")]
res["rv"] = {
    "nodes": len(nodes),
    "labels_in_tree": len(labels),
    "first_last": [labels[0].get("text"), labels[-1].get("text")] if labels else [],
    "list_node": {k: lst[0].get(k) for k in ("cls", "rows", "cols", "st")} if lst else None,
    "label_row_index_first": labels[0].get("row") if labels else None,
    "read_ms": r["stat"]["read_ms"],
}
f_before = b.call(op="find", match={"text": "Row 200"})[0]["found"]
res["rv"]["row_200_found_before_scroll"] = f_before
sc, _ = b.call(op="act", action="scroll_row", match={"id": "rv_list"}, row=200)
time.sleep(0.8)
res["rv"]["scroll_row_200_performed"] = sc.get("performed")
f_after = b.call(op="find", match={"text": "Row 200"})
res["rv"]["row_200_found_after"] = f_after[0]["found"]
c, _ = b.call(op="act", action="click", match={"text": "Row 200"})
time.sleep(0.4)
st, _ = b.call(op="find", match={"id": "rv_status"})
res["rv"]["click_row_200"] = {k: c.get(k) for k in ("found", "performed", "via_ancestor")}
res["rv"]["status_text"] = [n.get("text") for n in st["nodes"]]
sf, _ = b.call(op="act", action="scroll", match={"id": "rv_list"})
res["rv"]["scroll_forward_performed"] = sf.get("performed")

b.close()
out = f"out/result-m1-{variant}.json"
json.dump(res, open(out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(json.dumps(res, ensure_ascii=False, indent=1))
