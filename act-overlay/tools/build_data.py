"""Builds act-overlay/src/data.js: everything the ACT overlay needs, from the plugin's own data.

Usage (from the repo root):
  python3 -I act-overlay/tools/build_data.py <path to Action.csv (ffxiv-datamining, en)> [<cactbot checkout>]

Inputs:
  WrathCombo/Resources/MitPlans/*.json   the shipped fight plans
  act-overlay/tools/vocab.json           the plugin's plan action names -> ids (dumped from the built
                                         plugin by tools/vocabdump; regenerate when the vocabulary changes)
  WrathCombo/Data/BattleData/*.cs        the plugin's known raidwide / tankbuster / ignore lists
  Action.csv                             names, icons, recasts, charges, levels, cast shapes
  cactbot (optional)                     the fight timelines (ui/raidboss/data/*/ultimate/*.txt, 07-dt/raid/r9s-r12s.txt) and
                                         log line layouts (resources/netlog_defs.ts), Apache-2.0, for the
                                         upcoming-hits table; without it the previous data.js timelines are kept
"""
import csv
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
action_csv = sys.argv[1]
cactbot_dir = sys.argv[2] if len(sys.argv) > 2 else None
vocab_dump = json.load(open(os.path.join(ROOT, 'act-overlay/tools/vocab.json'), encoding='utf-8'))
VOCAB = vocab_dump['vocabulary']
EUKRASIAN = {k.lower() for k in vocab_dump['eukrasian']}
FOLLOW_UPS = vocab_dump['followUps']
MAX_LEAD = {int(k): v for k, v in vocab_dump['maxLead'].items()}


def key(name):
    return name.replace(' ', '').replace("'", '').replace('-', '').lower()


VOCAB_BY_KEY = {key(k): v for k, v in VOCAB.items()}

# --- game data -------------------------------------------------------------------------------
rows = {}
by_name = {}
with open(action_csv, encoding='utf-8-sig') as f:
    r = csv.reader(f)
    header = next(r)
    next(r)
    col = {h: i for i, h in enumerate(header)}
    for row in r:
        try:
            aid = int(row[0])
        except ValueError:
            continue
        info = {
            'name': row[col['Name']],
            'icon': int(row[col['Icon']] or 0),
            'cast': int(row[col['Cast100ms']] or 0),
            'recast': int(row[col['Recast100ms']] or 0),
            'charges': int(row[col['MaxCharges']] or 0),
            'level': int(row[col['ClassJobLevel']] or 0),
            'castType': int(row[col['CastType']] or 0),
            'range': int(row[col['EffectRange']] or 0),
            'player': row[col['IsPlayerAction']] == 'True',
            'category': int(row[col['ClassJobCategory']] or 0),
            'classJob': int(row[col['ClassJob']] or -1),
            'attack': int(row[col['ActionCategory']] or 0),
        }
        rows[aid] = info
        if info['name']:
            by_name.setdefault(info['name'].strip().lower(), []).append(aid)


def is_enemy(aid):
    i = rows.get(aid)
    return i is not None and not i['player'] and i['category'] == 0


# --- plan actions ------------------------------------------------------------------------------
# Presses that count as "used" for a plan action: the action, its level upgrades and other forms.
UPGRADES = {
    'Sheltron': ['Holy Sheltron'], 'Raw Intuition': ['Bloodwhetting'], 'Vengeance': ['Damnation'],
    'Shadow Wall': ['Shadowed Vigil'], 'Nebula': ['Great Nebula'], 'Heart of Stone': ['Heart of Corundum'],
    'Sentinel': ['Guardian'], 'Third Eye': ['Tengentsu'], 'Physis': ['Physis II'], 'Medica II': ['Medica III'],
    'Aspected Helios': ['Helios Conjunction'], 'Succor': ['Concitation', 'Accession'],
    'Adloquium': ['Manifestation'], 'Whispering Dawn': ["Angel's Whisper"], 'Fey Illumination': ['Seraphic Illumination'],
    'Dark Mind': [], 'The Blackest Night': [], 'Rampart': [],
}


# Level-88 traits that shorten a recast (the Action sheet has the base recast). Not active in the
# ultimates synced below 88 (UCoB and UWU at 70, TEA at 80).
TRAIT_RECAST = {'Zoe': (88, 90), 'Shield Samba': (88, 90), 'Troubadour': (88, 90), 'Tactician': (88, 90),
                'Deployment Tactics': (88, 90)}


def player_ids(name):
    # Player actions, including transformed forms the game does not flag as player actions
    # (Eukrasian shields): anything tied to a job.
    return [i for i in by_name.get(name.lower(), [])
            if rows[i]['player'] or rows[i]['category'] != 0 or rows[i]['classJob'] > 0]


actions = {}  # plan key (lower) -> info
for k, aid in VOCAB.items():
    lk = key(k)
    if lk in actions and actions[lk]['id'] == aid and (lk in EUKRASIAN) == actions[lk]['eukrasian']:
        continue
    info = rows.get(aid, {})
    name = info.get('name', k)
    eukrasian = lk in EUKRASIAN
    family = {aid}
    icon = info.get('icon', 0)
    if eukrasian:
        shield = 'Eukrasian ' + name
        family = set(player_ids(shield)) | set(player_ids(shield + ' II'))
        label = shield
        icons = [rows[i]['icon'] for i in sorted(family) if rows[i]['icon'] and rows[i]['name'] == shield]
        icon = icons[0] if icons else icon
    else:
        label = name
        for up in UPGRADES.get(name, []):
            family |= set(player_ids(up))
    # The plan names the form it means (Bloodwhetting, not Raw Intuition): show that one.
    named = [i for i in sorted(family) if key(rows[i]['name']) == lk and rows[i]['icon']]
    if named:
        label = rows[named[0]]['name']
        icon = rows[named[0]]['icon']
    actions[lk] = {
        'key': k, 'id': aid, 'label': label, 'icon': icon,
        'recast': info.get('recast', 0) / 10, 'charges': max(1, info.get('charges', 0)),
        'level': max(info.get('level', 0), 30) if eukrasian else info.get('level', 0),
        'eukrasian': eukrasian, 'family': sorted(family),
        'traitRecast': list(TRAIT_RECAST[name]) if name in TRAIT_RECAST else None,
        'gcd': info.get('attack', 0) in (2, 3),  # spell / weaponskill
    }

# --- plans --------------------------------------------------------------------------------------
plans = []
plan_dir = os.path.join(ROOT, 'WrathCombo/Resources/MitPlans')
for fn in sorted(os.listdir(plan_dir)):
    if not fn.endswith('.json'):
        continue
    p = json.load(open(os.path.join(plan_dir, fn), encoding='utf-8'))
    entries = []
    row_count = {}
    for e in p['entries']:
        t = e.get('trigger') or {}
        cast = set(t.get('cast') or [])
        for n in t.get('castName') or []:
            cast |= {i for i in by_name.get(n.strip().lower(), []) if is_enemy(i)}
        after = t.get('after')
        acts = {}
        for job, names in (e.get('actions') or {}).items():
            names = [n for n in names if n and key(n) in VOCAB_BY_KEY]
            if names:
                acts[job.upper()] = names
                row_count[job.upper()] = row_count.get(job.upper(), 0) + 1
        can_fire = bool(after and after.get('cast')) or (t.get('hit', 0) > 1 and bool(cast)) or \
            any(rows.get(i, {}).get('cast', 0) > 0 for i in cast)
        entries.append({
            'id': e['id'], 'phase': e.get('phase', ''), 'name': e.get('name', ''), 'time': e.get('time', ''),
            'role': (e.get('role') or 'ANY').upper(), 'target': (e.get('target') or 'self').lower(),
            'lead': e.get('lead'), 'conditions': e.get('conditions') or [],
            'enabled': e.get('enabled', True), 'manual': bool(e.get('manual')), 'note': (e.get('note') or '')[:400],
            'cast': sorted(cast), 'castName': t.get('castName') or [],
            'after': {'cast': sorted(set(after['cast'])), 'delay': after.get('delay', 0)} if after and after.get('cast') else None,
            'hits': max(t.get('hits') or 1, (after or {}).get('hits') or 1), 'interval': t.get('interval') or (after or {}).get('interval') or 0,
            'hit': t.get('hit') or 0, 'occurrence': t.get('occurrence') or 0,
            'phaseAfter': t.get('phaseAfter') or [], 'phaseBefore': t.get('phaseBefore') or [],
            'actions': acts, 'canFire': can_fire,
        })
    prepull = {}
    for job, names in (p.get('prepull') or {}).items():
        names = [n for n in names if n and key(n) in VOCAB_BY_KEY]
        if names:
            prepull[job.upper()] = names
    plans.append({
        'prepull': prepull, 'prepullNote': p.get('prepullNote', ''),
        'name': p['name'], 'fight': p['fight'], 'territory': p['territory'], 'source': p.get('source', ''),
        'alternative': p.get('alternative', False), 'jobs': sorted(row_count), 'rowCount': row_count,
        'entries': entries,
    })
plans.sort(key=lambda x: (x['fight'].lower(), x['name'].lower()))

# --- generic castbar reaction --------------------------------------------------------------------
known = {'raidwide': set(), 'tankbuster': set(), 'ignore': set()}
bd_dir = os.path.join(ROOT, 'WrathCombo/Data/BattleData')
for fn in os.listdir(bd_dir):
    text = open(os.path.join(bd_dir, fn), encoding='utf-8-sig').read()
    for kind, field in (('raidwide', '_raidwideAIDs'), ('tankbuster', '_tankbusterAIDs'), ('ignore', '_ignoreRaidwideAIDs')):
        for m in re.finditer(field + r'\s*=\s*new\s+uint\[\]\s*\{(.*?)\}', text, re.S):
            body = re.sub(r'//[^\n]*', '', m.group(1))
            known[kind] |= {int(x, 0) for x in re.findall(r'\b(0x[0-9A-Fa-f]+|\d+)\b', body)}

# Enemy auto-attacks (ActionCategory 1): the tank they hit is the main tank. Many have no English name.
auto_attacks = sorted(i for i, v in rows.items() if is_enemy(i) and (v['attack'] == 1 or v['name'].strip().lower() == 'attack'))
raidwide_shape = sorted(i for i, v in rows.items() if is_enemy(i) and v['cast'] > 0 and v['castType'] in (2, 5) and v['range'] >= 30)
single_target = sorted(i for i, v in rows.items() if is_enemy(i) and v['cast'] > 0 and v['castType'] == 1)


def delta(ids):
    out, prev = [], 0
    for i in ids:
        out.append(i - prev)
        prev = i
    return out


# --- fight timelines (cactbot) ----------------------------------------------------------------
# The upcoming-hits table needs to know when a castbar will come before it starts: the fight timeline,
# kept in step with the fight by its sync lines, like cactbot's raidboss timeline.
TIMELINE_FILES = {
    733: '04-sb/ultimate/unending_coil_ultimate.txt', 777: '04-sb/ultimate/ultima_weapon_ultimate.txt',
    887: '05-shb/ultimate/the_epic_of_alexander.txt', 968: '06-ew/ultimate/dragonsongs_reprise_ultimate.txt',
    1122: '06-ew/ultimate/the_omega_protocol.txt', 1238: '07-dt/ultimate/futures_rewritten.txt',
    1363: '07-dt/ultimate/dancing_mad.txt',
    # AAC Heavyweight (M9S-M12S) savage
    1321: '07-dt/raid/r9s.txt', 1323: '07-dt/raid/r10s.txt', 1325: '07-dt/raid/r11s.txt', 1327: '07-dt/raid/r12s.txt',
}
NAME_KEYS = {'source', 'target', 'name'}  # localized: ignored when an id-like key is also given


def parse_json5(text):
    """The small JSON5 subset cactbot timelines use: objects, arrays, quoted strings, barewords."""
    pos = 0

    def ws():
        nonlocal pos
        while pos < len(text) and text[pos] in ' \t\r\n':
            pos += 1

    def value():
        nonlocal pos
        ws()
        c = text[pos]
        if c == '{':
            pos += 1
            obj = {}
            while True:
                ws()
                if text[pos] == '}':
                    pos += 1
                    return obj
                k = value()
                ws()
                assert text[pos] == ':', text
                pos += 1
                obj[k] = value()
                ws()
                if text[pos] == ',':
                    pos += 1
        if c == '[':
            pos += 1
            arr = []
            while True:
                ws()
                if text[pos] == ']':
                    pos += 1
                    return arr
                arr.append(value())
                ws()
                if text[pos] == ',':
                    pos += 1
        if c in '"\'':
            q = c
            pos += 1
            out = []
            while text[pos] != q:
                if text[pos] == '\\':
                    pos += 1
                out.append(text[pos])
                pos += 1
            pos += 1
            return ''.join(out)
        m = re.match(r'[A-Za-z0-9_.$-]+', text[pos:])
        assert m, text[pos:]
        pos += m.end()
        return m.group(0)

    v = value()
    return v


def parse_logdefs(path):
    """Log line layouts by name: {Name: {'type': '21', 'fields': {...}}}."""
    text = open(path, encoding='utf-8').read()
    defs = {}
    for m in re.finditer(r"\n  (\w+): \{\n    type: '([^']+)',\n    name: '(\w+)',(.*?)\n  \},", text, re.S):
        fm = re.search(r'\n    fields: \{(.*?)\n    \},', m.group(4), re.S)
        if not fm:
            continue
        fields = {k: int(v) for k, v in re.findall(r'^\s+(\w+): (\d+),', fm.group(1), re.M)}
        defs[m.group(3)] = {'type': m.group(2), 'fields': fields}
    return defs


SYNC_RE = re.compile(r'(?P<type>[A-Z][A-Za-z0-9]+)\s*(?P<params>\{.*\})(?P<args>\s.*)?$')
WINDOW_RE = re.compile(r'(?:^|\s)window\s+(?:(?P<a>[0-9]+(?:\.[0-9]+)?),)?(?P<b>[0-9]+(?:\.[0-9]+)?)')
JUMP_RE = re.compile(r'(?:^|\s)(?P<cmd>(?:force)?jump)\s+(?:"(?P<label>[^"]*)"|(?P<sec>[0-9]+(?:\.[0-9]+)?))')


def split_comment(rest):
    """(active part, comment) of a timeline line's tail; '#' inside quotes or braces is not a comment."""
    quote, depth = None, 0
    for i, c in enumerate(rest):
        if quote:
            if c == quote:
                quote = None
        elif c in '"\'':
            quote = c
        elif c in '{[':
            depth += 1
        elif c in '}]':
            depth -= 1
        elif c == '#' and depth == 0:
            return rest[:i], rest[i + 1:]
    return rest, ''


def parse_replace_sync(ts_path):
    """cactbot's translations of the names in sync lines: English name -> [localized names]."""
    out = {}
    if not os.path.exists(ts_path):
        return out
    text = open(ts_path, encoding='utf-8').read()
    for block in re.finditer(r"'replaceSync': \{(.*?)\n\s*\},", text, re.S):
        for k, v in re.findall(r"^\s*'((?:[^'\\]|\\.)*)': '((?:[^'\\]|\\.)*)',", block.group(1), re.M):
            k, v = k.replace("\\'", "'"), v.replace("\\'", "'")
            out.setdefault(k, [])
            if v not in out[k]:
                out[k].append(v)
    return out


def parse_timeline(path, logdefs):
    syncs, items, labels, pending_labels = [], [], {}, []
    unsupported = {}
    translations = parse_replace_sync(path[:-4] + '.ts')
    for raw in open(path, encoding='utf-8'):
        line = raw.strip()
        if not line or line.startswith('#'):
            continue
        m = re.match(r'^(?P<t>[0-9]+(?:\.[0-9]+)?)\s+label\s+"(?P<label>[^"]*)"', line)
        if m:
            labels[m.group('label')] = float(m.group('t'))
            continue
        m = re.match(r'^(?P<t>[0-9]+(?:\.[0-9]+)?)\s+"(?P<name>.*?)"(?:\s+(?P<rest>.*))?$', line)
        if not m:
            continue
        t = float(m.group('t'))
        active, comment = split_comment(m.group('rest') or '')
        for part, live in ((active, True), (comment, False)):
            sm = SYNC_RE.search(part.strip())
            if not sm:
                continue
            kind = sm.group('type')
            try:
                params = parse_json5(sm.group('params'))
            except (AssertionError, IndexError):
                continue
            ids = params.get('id')
            ids = [ids] if isinstance(ids, str) else ids if isinstance(ids, list) else []
            # Hit times for the table: an effect at its time, a castbar at its end.
            if kind in ('Ability', 'StartsUsing') and ids and all(re.fullmatch(r'[0-9A-Fa-f]{1,6}', i) for i in ids):
                nums = sorted({int(i, 16) for i in ids})
                if kind == 'Ability':
                    items.append([round(t, 2), nums])
                else:
                    casts = [rows.get(i, {}).get('cast', 0) for i in nums]
                    if max(casts) > 0:
                        items.append([round(t + max(casts) / 10, 2), nums])
            if not live:
                continue
            if kind not in logdefs or kind == 'None':
                unsupported[kind] = unsupported.get(kind, 0) + 1
                continue
            fields = logdefs[kind]['fields']
            keep = {}
            ok = True
            for k, v in params.items():
                if k == 'capture':
                    continue
                # CombatantMemory: key / value pairs anywhere after the id (fields 4, 5, 6, ...)
                if k == 'pair' and isinstance(v, list) and all(isinstance(x, dict) and 'key' in x and 'value' in x for x in v):
                    keep['pair'] = [[x['key'], x['value']] for x in v]
                    continue
                vals = [v] if isinstance(v, str) else v if isinstance(v, list) and all(isinstance(x, str) for x in v) else None
                if vals is None or k not in fields:
                    ok = False
                    break
                keep[k] = vals
            if not ok:
                unsupported[kind] = unsupported.get(kind, 0) + 1
                continue
            if any(k not in NAME_KEYS for k in keep):
                keep = {k: v for k, v in keep.items() if k not in NAME_KEYS}
            else:  # only a name: add cactbot's translations so other client languages sync too
                keep = {k: v + [re.escape(t) for n in v for t in translations.get(n, [])] for k, v in keep.items()}
            args = sm.group('args') or ''
            start, end = t - 2.5, t + 2.5
            wm = WINDOW_RE.search(args)
            if wm:
                if wm.group('a') is not None:
                    start, end = t - float(wm.group('a')), t + float(wm.group('b'))
                else:
                    start, end = t - float(wm.group('b')) / 2, t + float(wm.group('b')) / 2
            sync = {'t': t, 's': round(start, 3), 'e': round(end, 3), 'type': kind,
                    'params': [[fields[k], vals] for k, vals in sorted(keep.items()) if k != 'pair']}
            if 'pair' in keep:
                sync['pairs'] = keep['pair']
            jm = JUMP_RE.search(args)
            if jm:
                if jm.group('sec') is not None:
                    sync['jump'] = float(jm.group('sec'))
                else:
                    pending_labels.append((sync, jm.group('label')))
                if jm.group('cmd') == 'forcejump':
                    sync['force'] = True
            syncs.append(sync)
    for sync, label in pending_labels:
        if label in labels:
            sync['jump'] = labels[label]
        else:
            print(f'{path}: unknown label {label!r}')
    syncs.sort(key=lambda x: x['e'])
    items.sort(key=lambda x: x[0])
    return {'syncs': syncs, 'items': items}, unsupported


timelines = {}
logdefs = {}
if cactbot_dir:
    all_defs = parse_logdefs(os.path.join(cactbot_dir, 'resources', 'netlog_defs.ts'))
    for terr, rel in TIMELINE_FILES.items():
        path = os.path.join(cactbot_dir, 'ui', 'raidboss', 'data', rel)
        tl, unsupported = parse_timeline(path, all_defs)
        timelines[terr] = tl
        print(f'timeline {terr} {os.path.basename(rel)}: {len(tl["syncs"])} syncs, {len(tl["items"])} hit times'
              + (f', skipped syncs {unsupported}' if unsupported else ''))
    used = {s['type'] for tl in timelines.values() for s in tl['syncs']}
    # "Ability" syncs match both single-target (21) and area (22) effect lines, as in cactbot.
    logdefs = {k: {'types': [v['type']] + (['22'] if k == 'Ability' else []), 'fields': v['fields']}
               for k, v in all_defs.items() if k in used}
else:
    prev = os.path.join(ROOT, 'act-overlay/src/data.js')
    if os.path.exists(prev):
        old = json.loads(open(prev, encoding='utf-8').read().split('window.MitData = ', 1)[1].rstrip().rstrip(';'))
        timelines = {int(k): v for k, v in old.get('timelines', {}).items()}
        logdefs = old.get('logDefs', {})
        print(f'kept the previous timelines ({len(timelines)}); pass a cactbot checkout to rebuild them')

# Castbar lengths of the enemy actions the plans and timelines use (the table's replay test needs them).
enemy_ids = {i for tl in timelines.values() for _, ids in tl['items'] for i in ids}
for p in plans:
    for e in p['entries']:
        enemy_ids |= set(e['cast']) | set((e['after'] or {}).get('cast', []))
cast_times = {i: rows[i]['cast'] / 10 for i in sorted(enemy_ids) if rows.get(i, {}).get('cast', 0) > 0}

data = {
    'version': 1,
    'actions': actions,
    'followUps': FOLLOW_UPS,
    'maxLead': MAX_LEAD,
    'plans': plans,
    'timelines': timelines,
    'logDefs': logdefs,
    'castTimes': cast_times,
    'generic': {
        'raidwideShapeDelta': delta(raidwide_shape),
        'singleTargetDelta': delta(single_target),
        'knownRaidwide': sorted(known['raidwide']),
        'knownTankbuster': sorted(known['tankbuster']),
        'ignore': sorted(known['ignore']),
        'autoAttackDelta': delta(auto_attacks),
    },
}
out = os.path.join(ROOT, 'act-overlay/src/data.js')
with open(out, 'w', encoding='utf-8', newline='\n') as f:
    f.write('// Generated by act-overlay/tools/build_data.py from the MyTweak plugin data. Do not edit.\n')
    f.write('// "timelines" and "logDefs" are derived from cactbot (https://github.com/OverlayPlugin/cactbot),\n')
    f.write('// Copyright cactbot contributors, Apache License 2.0.\n')
    f.write('window.MitData = ')
    json.dump(data, f, ensure_ascii=False, separators=(',', ':'))
    f.write(';\n')
print(f'{out}: {os.path.getsize(out)} bytes, {len(plans)} plans, {len(actions)} actions, '
      f'{len(raidwide_shape)} raidwide-shaped, {len(single_target)} single-target, '
      f'known rw {len(known["raidwide"])} tb {len(known["tankbuster"])} ignore {len(known["ignore"])}, '
      f'{len(auto_attacks)} enemy auto-attacks')
missing = [a['key'] for a in actions.values() if not a['label'] or a['icon'] == 0]
if missing:
    print('actions without game data:', missing)
