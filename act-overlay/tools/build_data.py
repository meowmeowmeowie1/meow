"""Builds act-overlay/src/data.js: everything the ACT overlay needs, from the plugin's own data.

Usage (from the repo root):
  python3 -I act-overlay/tools/build_data.py <path to Action.csv (ffxiv-datamining, en)>

Inputs:
  WrathCombo/Resources/MitPlans/*.json   the shipped fight plans
  act-overlay/tools/vocab.json           the plugin's plan action names -> ids (dumped from the built
                                         plugin by tools/vocabdump; regenerate when the vocabulary changes)
  WrathCombo/Data/BattleData/*.cs        the plugin's known raidwide / tankbuster / ignore lists
  Action.csv                             names, icons, recasts, charges, levels, cast shapes
"""
import csv
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
action_csv = sys.argv[1]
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
            'enabled': e.get('enabled', True), 'note': (e.get('note') or '')[:400],
            'cast': sorted(cast),
            'after': {'cast': sorted(set(after['cast'])), 'delay': after.get('delay', 0)} if after and after.get('cast') else None,
            'hits': max(t.get('hits') or 1, (after or {}).get('hits') or 1), 'interval': t.get('interval') or (after or {}).get('interval') or 0,
            'hit': t.get('hit') or 0, 'occurrence': t.get('occurrence') or 0,
            'phaseAfter': t.get('phaseAfter') or [], 'phaseBefore': t.get('phaseBefore') or [],
            'actions': acts, 'canFire': can_fire,
        })
    plans.append({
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

raidwide_shape = sorted(i for i, v in rows.items() if is_enemy(i) and v['cast'] > 0 and v['castType'] in (2, 5) and v['range'] >= 30)
single_target = sorted(i for i, v in rows.items() if is_enemy(i) and v['cast'] > 0 and v['castType'] == 1)


def delta(ids):
    out, prev = [], 0
    for i in ids:
        out.append(i - prev)
        prev = i
    return out


data = {
    'version': 1,
    'actions': actions,
    'followUps': FOLLOW_UPS,
    'maxLead': MAX_LEAD,
    'plans': plans,
    'generic': {
        'raidwideShapeDelta': delta(raidwide_shape),
        'singleTargetDelta': delta(single_target),
        'knownRaidwide': sorted(known['raidwide']),
        'knownTankbuster': sorted(known['tankbuster']),
        'ignore': sorted(known['ignore']),
    },
}
out = os.path.join(ROOT, 'act-overlay/src/data.js')
with open(out, 'w', encoding='utf-8', newline='\n') as f:
    f.write('// Generated by act-overlay/tools/build_data.py from the MyTweak plugin data. Do not edit.\n')
    f.write('window.MitData = ')
    json.dump(data, f, ensure_ascii=False, separators=(',', ':'))
    f.write(';\n')
print(f'{out}: {os.path.getsize(out)} bytes, {len(plans)} plans, {len(actions)} actions, '
      f'{len(raidwide_shape)} raidwide-shaped, {len(single_target)} single-target, '
      f'known rw {len(known["raidwide"])} tb {len(known["tankbuster"])} ignore {len(known["ignore"])}')
missing = [a['key'] for a in actions.values() if not a['label'] or a['icon'] == 0]
if missing:
    print('actions without game data:', missing)
