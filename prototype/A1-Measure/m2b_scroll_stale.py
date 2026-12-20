"""A-1 measurement 2b: after a scroll action, does a plain (cached) tree read show the new rows? Truth = the same read with the cache cleared.
RecyclerView (View) and LazyColumn (Compose), 10 scrolls each, read right after the action and again 0.5 s later.  python -X utf8 m2b_scroll_stale.py"""
import json, time
import a1lib as L
b = L.Bridge(); res = {}
def first_row(nocache, comp):
    r, _ = b.call(op="tree", nocache=nocache)
    xs = []
    for w in r["windows"]:
        if w.get("pkg") != L.SAMPLE or "root" not in w: continue
        for n in L.walk(w["root"]):
            i = n.get("id") or ""
            if comp and i.startswith("row_"): xs.append(int(i[4:]))
            if not comp and i.endswith(":id/row_label") and n.get("text"): xs.append(int(n["text"].split()[1]))
    return min(xs) if xs else None
for name, launch, listid, comp in (("recyclerview", (".RvActivity", "--ei", "n", "300"), "rv_list", False),
                                   ("lazycolumn", (".ComposeActivity", "--ez", "rid", "true", "--ei", "n", "300"), "list", True)):
    L.launch(*launch); time.sleep(2)
    st = {"scrolls": 10, "stale_right_after": 0, "stale_after_0.5s": 0, "scroll_performed": 0}
    for i in range(10):
        a, _ = b.call(op="act", action="scroll", match={"id": listid}); st["scroll_performed"] += bool(a.get("performed"))
        plain = first_row(False, comp); truth = first_row(True, comp)     # NB: the nocache read refreshes the cache for later reads
        st["stale_right_after"] += plain != truth
        time.sleep(0.5)
        # make the cache stale again by scrolling (no cache clear), wait, then read plain first
    # second pattern: scroll, wait 0.5 s, plain read, then truth
    for i in range(10):
        a, _ = b.call(op="act", action="scroll", match={"id": listid}); time.sleep(0.5)
        plain = first_row(False, comp); truth = first_row(True, comp)
        st["stale_after_0.5s"] += plain != truth
    res[name] = st
b.close()
json.dump(res, open("out/result-m2b-scroll-stale.json", "w"), indent=1); print(json.dumps(res, indent=1))
