import json, glob, re, collections, datetime, sys
def ts(s):
    m = re.match(r'(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d+))?([+-]\d\d:\d\d)', s)
    return datetime.datetime.fromisoformat(m.group(1) + '.' + (m.group(2) or '0').ljust(6, '0')[:6] + m.group(3))
lines = []
for l in open('agent4.log', encoding='utf-8'):
    m = re.match(r'(\S+) \w+ android: .*after a window change \+(\d+)ms: (\d+)/(\d+)', l)
    if m: lines.append((ts(m.group(1)), int(m.group(2)), int(m.group(3)), int(m.group(4))))
out = {}
for label in ['api35-greet','api33-greet','api35-greet_id','api33-greet_id']:
    stat = collections.defaultdict(list)   # op -> list of (n_lines, ms of last 0-found read before found>0 / end, final found)
    und = []
    for d in sorted(glob.glob(f'runs163d/{label}-[0-9][0-9]/*/events.jsonl')):
        acts = []
        endt = None
        for l in open(d, encoding='utf-8'):
            e = json.loads(l)
            t = ts(e['rt'])
            if e['ev'] == 'action': acts.append((t, e.get('data', {}).get('key') or e['op'], e['op']))
            if e['ev'] == 'run.end': endt = t
        for i, (t, key, op) in enumerate(acts):
            nxt = acts[i + 1][0] if i + 1 < len(acts) else endt
            ls = [x for x in lines if t <= x[0] < nxt]
            if not ls: stat[key].append((0, 0, None)); continue
            zero = [x[1] for x in ls if x[2] == 0]
            # length of the 0-found stretch = ms of the last 0-found line (that is the last time we saw 0 elements)
            stat[key].append((len(ls), max(zero) if zero else 0, ls[-1][2]))
    print(label)
    for key, v in stat.items():
        n = len(v); withlines = sum(1 for x in v if x[0]); z = sorted(x[1] for x in v)
        fin0 = sum(1 for x in v if x[2] == 0)
        print(f'  {key:15s} actions {n:2d}  with lines {withlines:2d}  lines total {sum(x[0] for x in v):3d}  zero-read ms: median {z[len(z)//2]} max {z[-1]}  ended with 0 found: {fin0}')

print('--- back: ms until the Form elements were found again (first N/N line after the back), and undefined placement')
import statistics
for label in ['api35-greet','api33-greet','api35-greet_id','api33-greet_id']:
    rec = []; never = 0; fails = []
    for d in sorted(glob.glob(f'runs163d/{label}-[0-9][0-9]/*/events.jsonl')):
        evs = [json.loads(l) for l in open(d, encoding='utf-8')]
        acts = [(ts(e['rt']), e.get('data', {}).get('key') or e['op']) for e in evs if e['ev'] == 'action']
        endt = [ts(e['rt']) for e in evs if e['ev'] == 'run.end'][0]
        tb = [t for t, k in acts if k == 'back'][0]
        ls = [x for x in lines if tb <= x[0] <= endt]
        got = [x[1] for x in ls if x[2] == x[3]]
        if got: rec.append(got[0])
        else: never += 1
        # undefined verdicts: where in time
        vf = d.replace('events.jsonl', 'verdicts.json')
        v = open(vf, encoding='utf-8').read()
        m = re.search(r'undefined state for ([\d.]+)s', v)
        if m:
            t0 = [ts(e['rt']) for e in evs if e['ev'] == 'scenario.start'][0]
            tn = [t for t, k in acts if k == 'btn_next'][0]
            fails.append(('after btn_next' if (tb - tn).total_seconds() > 0 and True else '?', m.group(1)))
    rec.sort()
    print(label, 'recovered in', len(rec), '/ 20; ms of first full read: median', rec[len(rec)//2] if rec else None, 'max', rec[-1] if rec else None, '| not recovered within the follow-up window:', never, '| undefined verdicts:', fails)

print('--- raw sequences per action (pattern -> runs)')
for label in ['api35-greet','api33-greet','api35-greet_id','api33-greet_id']:
    pat = collections.defaultdict(collections.Counter)
    for d in sorted(glob.glob(f'runs163d/{label}-[0-9][0-9]/*/events.jsonl')):
        evs = [json.loads(l) for l in open(d, encoding='utf-8')]
        acts = [(ts(e['rt']), e.get('data', {}).get('key') or e['op']) for e in evs if e['ev'] == 'action']
        endt = [ts(e['rt']) for e in evs if e['ev'] == 'run.end'][0]
        for i, (t, k) in enumerate(acts):
            if k not in ('btn_confirm', 'btnOk', 'btn_next', 'back'): continue
            nxt = acts[i+1][0] if i+1 < len(acts) else endt
            seq = ' '.join(f'+{x[1]}:{x[2]}/{x[3]}' for x in lines if t <= x[0] < nxt)
            pat[k][re.sub(r'\+(\d{3})', '+~', seq) if False else seq] += 1
    print(label)
    for k, c in pat.items():
        print('  ', k, dict(c.most_common(6)))
