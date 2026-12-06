---
name: statescope-triage
description: Triage the "needs review" items of a StateScope run interactively — decide for each undefined state whether it is a bug suspect or a state missing from the model, propose model additions, and confirm them with rejudge. Use when the user asks to look at, classify or fix review items, or to update the model after a run.
---

# Triage StateScope review items

Unattended runs can classify review items with `statescope triage <runDir>` (it calls `claude -p`, budget ~50K tokens per run, U-6). Use this skill when the user wants to do it together, or to act on `triage.json`.

## Steps

1. Pick the run: `<defs>/runs/<runId>/` (latest = newest folder). Read `summary.md` first.
2. List the review items merged by identical state: MCP tool `list_review_items`, or `triage.json` if it exists.
3. For each item, read only the relevant part of the timeline (MCP `get_timeline` with `from`/`to` around `firstOffsetSeconds`, or `report.html`'s timeline). Look at images in `evidence/` only if the symbols cannot explain it — images are expensive.
4. Classify:
   - **bug-suspect**: the target system misbehaved; the model is right. Say what the user should check, with the timeline lines as evidence.
   - **model-candidate**: a legitimate state the model lacks. Draft the YAML (state name, screen, expect) for `model/<terminal>.yaml`.
5. Never edit the model without the user's OK (the model is human-reviewed, R-3). After they accept, apply the change, run `statescope validate <defs>`, then `statescope rejudge <runDir>` and show the verdict differences. `--write` only if they want the run's stored verdicts replaced.

## Notes

- Judgment is deterministic: same record + same model = same verdict. Rejudge never re-runs the scenario.
- A short undefined state (< `settings.undefinedSettle`, default 500ms) is not reported; if many transitions are flagged, consider whether the settle time or the state order is the real fix.
- Do not paste screen values from the record into the model unless they are fixed labels.
