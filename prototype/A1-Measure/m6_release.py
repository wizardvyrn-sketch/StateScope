"""A-1 measurement 6: ids and class names in the debug and the release (R8 + resource shrinker) build. python -X utf8 m6_release.py <label>"""
import json, sys, time
import a1lib as L
label = sys.argv[1]
b = L.Bridge()
L.launch(".DynActivity"); time.sleep(1.5)
r, _ = b.call(op="tree")
wins = [w for w in r["windows"] if w.get("pkg") == L.SAMPLE and "root" in w]
nodes = [n for w in wins for n in L.walk(w["root"])]
out = {"label": label,
       "nodes": [{k: n.get(k) for k in ("id", "cls", "text")} for n in nodes if n.get("id") or "dev." in (n.get("cls") or "") or n.get("text")],
       "by_name_found": b.call(op="find", match={"id": "dyn_by_name"})[0]["found"],
       "static_found": b.call(op="find", match={"id": "dyn_static"})[0]["found"],
       "xml_btn_found": b.call(op="find", match={"id": "xml_btn"})[0]["found"],
       "xml_label_found": b.call(op="find", match={"id": "xml_label"})[0]["found"]}
# a click by id still works?
c = b.call(op="act", action="click", match={"id": "xml_btn"})[0]
out["click_xml_btn"] = (c.get("found"), c.get("performed"))
json.dump(out, open(f"out/result-m6-{label}.json", "w"), indent=1)
for n in out["nodes"]: print(n)
print({k: v for k, v in out.items() if k != "nodes"})
