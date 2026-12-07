// Timeline tests: cactbot sync rules, and a replayed pull of each ultimate built from its own timeline,
// checking the table's early estimates against the hits the castbars then give.
// Run: node act-overlay/test/timeline.test.js
'use strict';
global.window = global;
require('../src/data.js');
const { Engine, Timeline } = require('../src/engine.js');
const data = window.MitData;
let fails = 0;
const Expect = (name, cond, detail = '') => { console.log(`${cond ? 'PASS' : 'FAIL'} ${name} ${detail}`); if (!cond) fails++; };
const hex = n => n.toString(16).toUpperCase();

// ---- 1. sync rules --------------------------------------------------------------------------------
{
  const def = {
    syncs: [
      { t: 0, s: 0, e: 1, type: 'InCombat', params: [[3, ['1']]] },
      { t: 10, s: 7.5, e: 12.5, type: 'Ability', params: [[4, ['AAAA']]] },
      { t: 80, s: 77.5, e: 82.5, type: 'Ability', params: [[4, ['AAAA']]] }, // AAAA twice: windows decide
      { t: 110, s: 107.5, e: 112.5, type: 'Ability', params: [[4, ['FFFF']]] }, // FFFF once: re-locks anywhere
      { t: 50, s: 47.5, e: 52.5, type: 'Ability', params: [[4, ['BBBB']]], jump: 100 },
      { t: 30, s: 27.5, e: 32.5, type: 'Ability', params: [[4, ['CCCC']]], force: true, jump: 5 },
      { t: 200, s: 0, e: 205, type: 'MapEffect', params: [[3, ['00020001']], [4, ['17']]] },
      { t: 300, s: 0, e: 100000, type: 'ActorControl', params: [[3, ['4000000F']]], jump: 0 },
    ].sort((a, b) => a.e - b.e),
    items: [[10, [0xAAAA]], [20, [0xDDDD]], [30, [0xCCCC]], [60, [0xEEEE]], [110, [0xFFFF]]],
  };
  const tl = new Timeline(def, data.logDefs);
  const L = (type, idx, val) => { const l = [type, 'ts']; l[idx] = val; for (let i = 0; i < 8; i++) if (l[i] === undefined) l[i] = ''; return l; };
  Expect('stopped at first', !tl.running);
  tl.onLine(L('260', 3, '1'), 1000);
  Expect('InCombat line starts it at 0', tl.running && Math.abs(tl.position(1000)) < 1e-9);
  tl.onLine(L('21', 4, 'AAAA'), 1000 + 8500);
  Expect('a sync in its window moves it to its time', Math.abs(tl.position(9500) - 10) < 1e-9, tl.position(9500));
  tl.onLine(L('22', 4, 'aaaa'), 1000 + 30000);
  Expect('outside the window: no sync (case-insensitive ids, 22 lines too)', Math.abs(tl.position(31000) - 31.5) < 1e-9, tl.position(31000));
  // forcejump at 30 -> 5
  const base = 9500 - 10000; // position 0 at t=-500
  tl.advance(base + 31000);
  Expect('forcejump loops back', Math.abs(tl.position(base + 31000) - 6) < 1e-6, tl.position(base + 31000));
  const up = tl.upcoming(base + 31000, 40).map(u => [Math.round(u.rem * 10) / 10, u.ids[0]]);
  Expect('upcoming follows the loop', JSON.stringify(up) === JSON.stringify([[4, 0xAAAA], [14, 0xDDDD], [24, 0xCCCC], [29, 0xAAAA], [39, 0xDDDD]]), JSON.stringify(up));
  tl.onLine(L('257', 3, '00020001').map((v, i) => (i === 4 ? '17' : v)), base + 40000);
  Expect('a wide-window MapEffect sync jumps to its phase', Math.abs(tl.position(base + 40000) - 200) < 1e-9);
  tl.onLine(L('21', 4, 'FFFF'), base + 40500);
  Expect('an ability unique to the timeline re-locks it outside its window', Math.abs(tl.position(base + 40500) - 110) < 1e-9, tl.position(base + 40500));
  tl.onLine(L('33', 3, '4000000F'), base + 41000);
  Expect('jump 0 stops it', !tl.running);
  tl.onLine(L('257', 3, '00020001').map((v, i) => (i === 4 ? '17' : v)), 50000);
  Expect('a stopped timeline still takes syncs whose window starts at 0', tl.running && Math.abs(tl.position(50000) - 200) < 1e-9);
}

// ---- 2. replayed pulls --------------------------------------------------------------------------
// The pull follows the timeline's own times, except that each phase sync (a window reaching back to 0)
// comes `early` seconds earlier than written, as when a phase is pushed early.
function replay(zone, myJob, partnerJob, early) {
  const tl = data.timelines[zone];
  const settings = { lead: 5, role: 'both', choices: {}, disabled: {}, overrides: {}, generic: false, partner: 'auto' };
  const e = new Engine(data, settings);
  const me = '10000001', partner = '10000002', boss = '40000001';
  const jobs = [myJob, partnerJob].concat(['PLD', 'WAR', 'DRK', 'GNB', 'WHM', 'SCH', 'AST', 'SGE', 'MNK', 'DRG', 'BRD', 'BLM']
    .filter(j => j !== myJob && j !== partnerJob)).slice(0, 8);
  const isHealer = j => ['WHM', 'SCH', 'AST', 'SGE'].includes(j);
  const isTank = j => ['PLD', 'WAR', 'DRK', 'GNB'].includes(j);
  // two tanks, two healers, four DPS
  const party = [myJob, partnerJob];
  for (const j of jobs.slice(2)) {
    const tanks = party.filter(isTank).length, heals = party.filter(isHealer).length, dps = party.length - tanks - heals;
    if ((isTank(j) && tanks < 2) || (isHealer(j) && heals < 2) || (!isTank(j) && !isHealer(j) && dps < 4)) party.push(j);
    if (party.length === 8) break;
  }
  e.setZone(zone);
  e.setPlayer(me, myJob);
  e.setParty(party.map((j, i) => ({ id: i === 0 ? me : i === 1 ? partner : (0x10000001 + i).toString(16).toUpperCase(), job: j })));

  // The pull plays the timeline in order, taking each unconditional jump once (one loop of a looping
  // phase); branches decided by a sync with a jump (failure loops, enrages, random orders) are left out.
  // Each phase sync (a window reaching back to the start) comes `early` seconds earlier than written.
  const branch = [];
  for (const s of tl.syncs) if (s.jump !== undefined && !s.force && (s.type === 'Ability' || s.type === 'StartsUsing'))
    for (const v of s.params.find(p => p[0] === 4)[1]) branch.push([parseInt(v, 16), s.t]);
  const isBranch = (id, t) => branch.some(([bid, bt]) => bid === id && Math.abs(bt - t) < 15);
  const phases = new Set(tl.syncs.filter(s => s.s <= 0 && s.t > 0 && s.jump === undefined).map(s => s.t));
  const forces = tl.syncs.filter(s => s.force && s.jump !== undefined).sort((a, b) => a.t - b.t);
  const lines = tl.syncs.filter(s => s.jump === undefined && !['Ability', 'StartsUsing', 'InCombat'].includes(s.type) &&
    !s.params.some(([, v]) => /[^0-9A-Za-z ]/.test(v[0])));
  // Enrage sections parked far past the fight (reached only by a branch, after a gap of over 3000 s) are not played.
  let lastPhase = Infinity;
  for (let i = 1; i < tl.items.length; i++) if (tl.items[i][0] - tl.items[i - 1][0] > 3000) { lastPhase = tl.items[i - 1][0] - 1000; break; }
  const events = [];
  const seen = new Set();
  const taken = new Set();
  let pos = 0, offset = 0, inclusive = true;
  const push = (t, ev) => events.push([Math.round((t + offset) * 1000), ...ev]);
  for (let guard = 0; guard < 100; guard++) {
    const f = forces.find(x => !taken.has(x) && (inclusive ? x.t >= pos : x.t > pos));
    const stop = f ? f.t : Infinity;
    const inSeg = t => (inclusive ? t >= pos : t > pos) && t <= stop && t <= lastPhase + 1000;
    const seg = [];
    for (const [t, ids] of tl.items) if (inSeg(t)) seg.push([t, 'item', ids]);
    for (const l of lines) if (inSeg(l.t)) seg.push([l.t, 'line', l]);
    seg.sort((a, b) => a[0] - b[0]);
    for (const [t, kind, x] of seg) {
      if (phases.has(t)) offset -= early;
      if (kind === 'line') {
        const line = [data.logDefs[x.type].types[0], 'ts'];
        for (const [idx, v] of x.params) line[idx] = v[0];
        for (let i = 0; i < line.length; i++) if (line[i] === undefined) line[i] = '';
        push(t, ['line', line]);
        continue;
      }
      const id = x[0];
      const k = `${id}@${Math.round((t + offset) * 2)}`;
      if (seen.has(k) || isBranch(id, t)) continue;
      seen.add(k);
      const ct = data.castTimes[id];
      if (ct) push(t - ct, ['cast', id, ct]);
      push(t, ['ability', id]);
    }
    if (!f) break;
    taken.add(f);
    offset += f.t - f.jump;
    pos = f.jump;
    inclusive = true;
  }
  events.sort((a, b) => a[0] - b[0]);
  const end = events.length ? events[events.length - 1][0] + 5000 : 0;

  const T0 = 1e9;
  e.setCombat(false, T0 - 1000);
  e.setCombat(true, T0);
  const predictions = new Map(); // entry|who -> [{at, hit}]
  const actual = []; // {entry, who, hit}
  const firstLive = new Map();
  let lastShiftAt = T0;
  let prevBase = e.timeline.base;
  let ei = 0;
  for (let now = T0; now <= T0 + end; now += 250) {
    while (ei < events.length && T0 + events[ei][0] <= now) {
      const [t, kind, a, b] = events[ei++];
      const at = T0 + t;
      if (kind === 'cast') {
        e.onStartsCasting(boss, a, me, b, at);
        e.onLogLine(['20', 'ts', boss, 'Boss', hex(a), 'x', me, 'Me', String(b)], at);
      } else if (kind === 'ability') {
        e.onAbility(boss, a, at, me, 'x');
        e.onLogLine(['21', 'ts', boss, 'Boss', hex(a), 'x', me, 'Me', '0'], at);
      } else e.onLogLine(a, at);
    }
    if (e.timeline.base !== prevBase) {
      if (Math.abs(e.timeline.base - prevBase) > 500) lastShiftAt = now;
      prevBase = e.timeline.base;
    }
    const r = e.tick(now, 60);
    for (const row of r.upcoming) {
      const k = `${row.entry.id}|${row.mine}`;
      if (!predictions.has(k)) predictions.set(k, []);
      predictions.get(k).push({ at: now, hit: now + row.eta * 1000, stable: now - lastShiftAt > 1000 });
    }
    for (const [rows, mine] of [[r.rows, true], [r.partner ? r.partner.rows : [], false]]) {
      for (const row of rows) {
        const k = `${row.entry.id}|${mine}|${row.key}`;
        if (!firstLive.has(k)) {
          firstLive.set(k, true);
          actual.push({ k: `${row.entry.id}|${mine}`, hit: now + row.eta * 1000, entry: row.entry });
        }
      }
    }
  }
  // Each actual hit: did the table show it before its castbar, and how close was the estimate?
  let predicted = 0, close = 0, errs = [];
  for (const a of actual) {
    const ps = (predictions.get(a.k) || []).filter(p => p.stable && a.hit - p.at >= 3000 && a.hit - p.at <= 25000 && Math.abs(p.hit - a.hit) < 15000);
    if (!ps.length) continue;
    predicted++;
    const worst = Math.max(...ps.map(p => Math.abs(p.hit - a.hit)));
    if (worst <= 1500) close++;
    else errs.push(`${a.entry.id} off by ${(worst / 1000).toFixed(1)}s`);
  }
  // Estimates that no hit followed (rows the castbars could have given).
  let phantom = 0;
  const phantoms = [];
  for (const [k, ps] of predictions) {
    const entry = k.split('|')[0];
    const acts = actual.filter(a => a.k === k);
    for (const p of ps) {
      if (!p.stable || p.hit - p.at > 20000 || p.hit - p.at < 3000) continue;
      const ok = acts.some(a => Math.abs(a.hit - p.hit) < 15000);
      const fire = (e.plan.entries.concat(e.partnerPlan ? e.partnerPlan.entries : [])).find(x => x.id === entry);
      if (!ok && fire && fire.canFire) { phantom++; phantoms.push(entry); break; }
    }
  }
  const per = mine => {
    const acts = actual.filter(a => a.k.endsWith(`|${mine}`));
    let ahead = 0;
    for (const a of acts) if ((predictions.get(a.k) || []).some(p => p.stable && a.hit - p.at >= 3000 && a.hit - p.at <= 25000 && Math.abs(p.hit - a.hit) <= 1500)) ahead++;
    return { rows: acts.length, ahead };
  };
  return { plan: e.plan && e.plan.name, partnerPlan: e.partnerPlan && e.partnerPlan.name, actual: actual.length, predicted, close, errs, phantom, phantoms: [...new Set(phantoms)],
    me: per(true), them: per(false), myRows: e.plan ? e.plan.rowCount[myJob] || 0 : 0, theirRows: e.partnerPlan ? e.partnerPlan.rowCount[partnerJob] || 0 : 0 };
}

if (require.main !== module) { module.exports = { replay }; return; }

for (const [zone, mine, partner, early] of [[1238, 'SGE', 'WHM', 0], [1238, 'SGE', 'WHM', 15], [1238, 'SGE', 'WHM', -3], [1238, 'SGE', 'WHM', -8], [968, 'WAR', 'GNB', 0], [1122, 'SCH', 'AST', 0], [887, 'PLD', 'DRK', 0], [777, 'WHM', 'SGE', 0], [733, 'AST', 'SGE', 0], [1363, 'SGE', 'WHM', 0],
  [1321, 'SGE', 'WHM', 0], [1323, 'SCH', 'AST', 0], [1325, 'WHM', 'SGE', 0], [1327, 'AST', 'SCH', 0], [1327, 'SGE', 'WHM', 0]]) {
  const r = replay(zone, mine, partner, early);
  const label = `${zone} ${mine}+${partner}${early > 0 ? ` (phases ${early}s early)` : early < 0 ? ` (phases ${-early}s late)` : ''}`;
  console.log(`  ${label}: plans ${r.plan} / ${r.partnerPlan}; ${r.actual} castbar rows, ${r.predicted} shown ahead, ${r.close} within 1.5 s; ${r.phantom} estimates without a hit ${r.phantoms.slice(0, 6).join(', ')}`);
  if (r.errs.length) console.log(`    off: ${r.errs.slice(0, 8).join('; ')}`);
  // Branching timelines (UCoB, UMAD) replay less faithfully here than in a real pull: a lower bar.
  Expect(`${label}: most castbar rows were in the table ahead of time`, r.actual > 0 && r.predicted / r.actual >= (zone === 1238 ? 0.9 : 0.5), `${r.predicted}/${r.actual}`);
  Expect(`${label}: estimates within 1.5 s of the hit`, r.predicted > 0 && r.close / r.predicted >= 0.9, `${r.close}/${r.predicted}`);
}

// Review fixes: generic suggestions stay out of the ultimates; a late castbar is not shown twice;
// rows with no castbar (Junction) become due from the timeline; UCoB's CombatantMemory and DSR's checkpoint.
{
  const S = () => ({ lead: 5, role: 'both', choices: {}, disabled: {}, overrides: {}, generic: true, partner: 'auto' });
  const party = (e, jobs) => e.setParty(jobs.map((j, i) => ({ id: (0x10000001 + i).toString(16).toUpperCase(), job: j })));
  const L = (type, f) => { const l = [type, 'ts']; for (const [i, v] of Object.entries(f)) l[i] = v; for (let i = 0; i < l.length; i++) if (l[i] === undefined) l[i] = ''; return l; };
  const T0 = 2e9;

  // generic: a raidwide-shaped castbar in FRU with no plan row up gives no suggestion
  let e = new Engine(data, S());
  e.setZone(1238); e.setPlayer('10000001', 'SGE'); party(e, ['SGE', 'WHM', 'PLD', 'WAR']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  const rw = [...e.generic.raidwideShape][0];
  e.onStartsCasting('40000009', rw, '40000009', 5, T0 + 1000);
  Expect('inside an ultimate: no generic suggestion (it would spend the plan\'s cooldowns)', e.tick(T0 + 2000, 60).generic.length === 0);

  // late castbar: Burnished Glory 1 (0x9CEA, timeline 86.0) 1 s late is one row, BG2 keeps its name
  e = new Engine(data, Object.assign(S(), { choices: { '1238/SGE': 'FRU Party Mit (sheet RzN4)' } }));
  e.setZone(1238); e.setPlayer('10000001', 'SGE'); party(e, ['SGE', 'WHM', 'PLD', 'WAR']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  e.onStartsCasting('40000001', 0x9CEA, '40000001', 5, T0 + 82000);
  let r = e.tick(T0 + 86500, 60);
  const bg = r.upcoming.filter(x => /Burnished Glory/.test(x.entry.name)).map(x => `${x.entry.name}@${x.eta.toFixed(0)}`);
  Expect('a castbar running late: its hit is not estimated again as the next one', !bg.some(n => /Burnished Glory 1@3\d/.test(n)) && bg.some(n => /Burnished Glory 2@3\d/.test(n)), bg.join(', '));

  // Junction (no castbar): due from the timeline when it is time
  e = new Engine(data, Object.assign(S(), { choices: { '1238/SGE': 'FRU Party Mit (sheet RzN4)' } }));
  e.setZone(1238); e.setPlayer('10000001', 'SGE'); party(e, ['SGE', 'WHM', 'PLD', 'WAR']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  e.timeline.syncTo(497, T0 + 1000);
  r = e.tick(T0 + 1000, 60);
  const j = r.upcoming.filter(x => /Junction/.test(x.entry.name));
  Expect('a raidwide with no castbar (Junction) is due from the timeline, for me and my co-healer', j.length === 2 && j.every(x => x.due), JSON.stringify(j.map(x => [x.mine, x.due, x.eta.toFixed(1)])));

  // UCoB: the Neurolink CombatantMemory line moves the timeline to its phase
  e = new Engine(data, S());
  e.setZone(733); e.setPlayer('10000001', 'SCH'); party(e, ['SCH', 'AST']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  e.onLogLine(L('261', { 2: 'Add', 3: '40001234', 4: 'BNpcID', 5: '1E88FF', 6: 'Name', 7: 'Neurolink' }), T0 + 60000);
  Expect('UCoB: Neurolink (CombatantMemory key / value pair) syncs the timeline to 100', Math.abs(e.timeline.position(T0 + 60000) - 100) < 1e-6, e.timeline.position(T0 + 60000));
  e.onLogLine(L('267', { 4: '0A34', 5: '46B4' }), T0 + 70000);
  Expect('UCoB: BattleTalk2 syncs too', Math.abs(e.timeline.position(T0 + 70000) - 1500) < 1e-6, e.timeline.position(T0 + 70000));

  // DSR has no engage sync (checkpoints): the pull does not start the timeline at 0
  e = new Engine(data, S());
  e.setZone(968); e.setPlayer('10000001', 'WAR'); party(e, ['WAR', 'GNB']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  Expect('DSR: no engage sync, so the timeline waits for a phase sync', !e.timeline.running);

  // FRU on a German client: the P3 sync matches the translated name
  e = new Engine(data, S());
  e.setZone(1238); e.setPlayer('10000001', 'SGE'); party(e, ['SGE', 'WHM']);
  e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
  e.timeline.syncTo(470, T0);
  e.onLogLine(L('25', { 2: '40000050', 3: 'Immerfrost-Kristall', 4: '10000001', 5: 'Me' }), T0 + 5000);
  Expect('FRU P3 sync on a German client', Math.abs(e.timeline.position(T0 + 5000) - 488.8) < 1e-6, e.timeline.position(T0 + 5000));
}

// Savage (M9S-M12S): the healer plans cover healers only, so a tank or DPS gets generic suggestions
// there and a healer does not; M12S's P2 checkpoint (a pull that starts in P2) moves the timeline to P2.
{
  const S = () => ({ lead: 5, role: 'both', choices: {}, disabled: {}, overrides: {}, generic: true, partner: 'auto' });
  const party = (e, jobs) => e.setParty(jobs.map((j, i) => ({ id: (0x10000001 + i).toString(16).toUpperCase(), job: j })));
  const L = (type, f) => { const l = [type, 'ts']; for (const [i, v] of Object.entries(f)) l[i] = v; for (let i = 0; i < l.length; i++) if (l[i] === undefined) l[i] = ''; return l; };
  const T0 = 3e9;
  const pull = (zone, job) => {
    const e = new Engine(data, S());
    e.setZone(zone); e.setPlayer('10000001', job); party(e, [job, 'PLD', 'SGE', 'WHM', 'MNK', 'DRG', 'BRD', 'BLM'].filter((j, i, a) => a.indexOf(j) === i).slice(0, 8));
    e.setCombat(false, T0 - 1000); e.setCombat(true, T0);
    return e;
  };
  let e = pull(1321, 'WAR');
  const rw = [...e.generic.raidwideShape][0];
  e.onStartsCasting('40000009', rw, '40000009', 5, T0 + 1000);
  let r = e.tick(T0 + 2000, 60);
  Expect('M9S as WAR: no plan covers the job, so a raidwide castbar gives a generic suggestion', !r.plan && r.generic.length > 0, JSON.stringify(r.generic.map(g => g.actions || g.name)));
  e = pull(1321, 'SGE');
  e.onStartsCasting('40000009', rw, '40000009', 5, T0 + 1000);
  r = e.tick(T0 + 2000, 60);
  Expect('M9S as SGE: the healer plan covers the job, so no generic suggestion', !!r.plan && r.generic.length === 0, `${r.plan} ${r.generic.length}`);

  // M12S P2 checkpoint: the pull starts at 0 and Lindschrat is added at once, which jumps to r12s-p2-start
  e = pull(1327, 'SGE');
  e.onLogLine(L('03', { 2: '40001234', 3: 'Lindschrat', 4: '00', 5: '64', 6: '0000', 7: '00', 9: '14380' }), T0 + 1000);
  Expect('M12S: a pull from the P2 checkpoint (Lindschrat added) jumps the timeline to P2', Math.abs(e.timeline.position(T0 + 1000) - 3000.5) < 1e-6, e.timeline.position(T0 + 1000));
  r = e.tick(T0 + 1000, 60);
  const next = r.upcoming.filter(x => x.mine).map(x => x.entry.id);
  Expect('M12S from the P2 checkpoint: the table shows the P2 rows, not P1\'s', next.length > 0 && next.every(id => id.startsWith('p2-')), next.join(', '));
  // the same through the zone's ActorControl line
  e = pull(1327, 'SGE');
  e.onLogLine(L('33', { 2: '80037A2B', 3: '80000027', 4: '15', 5: '02', 6: '330A' }), T0 + 300);
  Expect('M12S: the P2 checkpoint ActorControl line jumps the timeline to P2', Math.abs(e.timeline.position(T0 + 300) - 3000.5) < 1e-6, e.timeline.position(T0 + 300));
  // a P1 pull stays in P1
  e = pull(1327, 'SGE');
  r = e.tick(T0 + 1000, 60);
  const p1 = r.upcoming.filter(x => x.mine).map(x => x.entry.id);
  Expect('M12S from the start: the table shows the P1 rows', p1.length > 0 && p1[0].startsWith('p1-'), p1.join(', '));
}

// Every healer with every co-healer, in every ultimate and savage fight: both get a plan; in FRU, a full replayed pull.
{
  const H = ['WHM', 'SCH', 'AST', 'SGE'];
  const missing = [];
  for (const zone of [733, 777, 887, 968, 1122, 1238, 1363, 1321, 1323, 1325, 1327]) for (const me of H) for (const them of H) {
    if (me === them) continue;
    const e = new Engine(data, { lead: 5, role: 'both', choices: {}, disabled: {}, overrides: {}, generic: false, partner: 'auto' });
    e.setZone(zone); e.setPlayer('10000001', me);
    e.setParty([me, them, 'PLD', 'WAR', 'MNK', 'DRG', 'BRD', 'BLM'].map((j, i) => ({ id: (0x10000001 + i).toString(16).toUpperCase(), job: j })));
    const r = e.tick(0, 60);
    if (!r.plan || !r.partner || r.partner.job !== them || !r.partner.plan) missing.push(`${zone} ${me}+${them}`);
  }
  Expect('every healer pair in every ultimate and in M9S-M12S: my plan and my co-healer\'s', missing.length === 0, missing.join(', '));
  for (const me of H) for (const them of H) {
    if (me === them) continue;
    const r = replay(1238, me, them, 0);
    const ok = x => x.rows > 0 && x.ahead / x.rows >= 0.9;
    Expect(`FRU ${me}+${them}: my hits and my co-healer's in the table ahead of time`, ok(r.me) && ok(r.them),
      `mine ${r.me.ahead}/${r.me.rows} (${r.plan}), theirs ${r.them.ahead}/${r.them.rows} (${r.partnerPlan})`);
  }
}

console.log(fails === 0 ? 'ALL PASS' : `${fails} FAILURES`);
process.exit(fails ? 1 : 0);
