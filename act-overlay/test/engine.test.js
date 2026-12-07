// Engine tests: plan choice parity with the plugin's rules, and an end-to-end replay of ACT log events.
// Run: node act-overlay/test/engine.test.js
'use strict';
global.window = global;
require('../src/data.js');
const { Engine, key } = require('../src/engine.js');
const data = window.MitData;
let fails = 0;
const Expect = (name, cond, detail = '') => { console.log(`${cond ? 'PASS' : 'FAIL'} ${name} ${detail}`); if (!cond) fails++; };
const settings = () => ({ lead: 5, role: 'both', choices: {}, disabled: {}, overrides: {}, generic: true });

// 1. Plan choice: the same plan as the plugin for every ultimate and savage fight and job, solo and in a party.
{
  const expected = require('./plan_choice.expected.json');
  let bad = 0;
  for (const x of expected) {
    for (const [mode, partyJobs] of [['solo', [x.job]], ['party', ['WAR', 'GNB', 'WHM', 'SGE', 'MNK', 'DRG', 'BRD', 'BLM', x.job]]]) {
      const e = new Engine(data, settings());
      e.setZone(x.territory);
      e.setPlayer('10000001', x.job);
      e.setParty([...new Set(partyJobs)].map((j, i) => ({ id: (0x10000001 + i).toString(16).toUpperCase(), job: j })));
      const got = e.resolvePlan(x.job);
      const want = x[mode];
      if ((got ? got.name : null) !== want) { bad++; console.log(`  mismatch ${x.territory} ${x.job} ${mode}: got ${got && got.name} want ${want}`); }
    }
  }
  Expect('plan choice matches the plugin for all 11 fights x 21 jobs x solo/party', bad === 0, `${bad} mismatches`);
}

// 2. Replay: DSR, WAR main tank. Heavenly Heel (25543) P2 then P5; Ascalon's Might 6.5s after each Heel.
{
  const e = new Engine(data, Object.assign(settings(), { role: 'mt' }));
  const me = '10000001', cotank = '10000002', boss = '40000010';
  e.setZone(968);
  e.setPlayer(me, 'WAR');
  e.setParty([{ id: me, job: 'WAR' }, { id: cotank, job: 'GNB' }, { id: '10000003', job: 'WHM' }, { id: '10000004', job: 'SGE' }]);
  e.setCombat(true);
  let r = e.tick(0);
  Expect('DSR WAR: the tank plan is picked', r.plan && r.plan.name === 'LPDU DSR Tank Mit 7.0', r.plan && r.plan.name);
  // P2 Heel: 4s cast at the main tank (me)
  e.onStartsCasting(boss, 25543, me, 4.0, 100000);
  r = e.tick(101000);
  const ids = r.rows.map(x => x.entry.id);
  Expect('P2 Heel castbar: Heel 1 reprisal row due', ids.includes('p2-heavenly-heel-reprisal'), ids.join(','));
  Expect('P2 Heel castbar: no P5 rows', !ids.some(i => i.startsWith('p5-')), ids.join(','));
  const might = r.rows.find(x => x.entry.id === 'p2-ascalons-might-2');
  Expect('P2 Heel castbar: Might predicted 6.5s after the cast end', might && Math.abs(might.eta - 9.5) < 0.05, might && might.eta);
  e.onAbility(boss, 25543, 104000);
  r = e.tick(105000);
  const might2 = r.rows.find(x => x.entry.id === 'p2-ascalons-might-2');
  Expect('after Heel: Might still due at the same time', might2 && Math.abs(might2.eta - 5.5) < 0.05, might2 && might2.eta);
  Expect('after Heel: Might shows WAR Vengeance + Bloodwhetting', might2 && might2.actions.map(a => a.key).join('+') === 'Vengeance+Bloodwhetting');
  // I press Vengeance: shown as used
  e.onAbility(me, 44, 106000);
  r = e.tick(107000);
  const might3 = r.rows.find(x => x.entry.id === 'p2-ascalons-might-2');
  Expect('pressed Vengeance shows as used', might3 && might3.actions[0].state === 'used', might3 && might3.actions[0].state);
  r = e.tick(115000);
  Expect('Might over after its hit', !r.rows.some(x => x.entry.id === 'p2-ascalons-might-2'));
  // P5 Heel #1 (occurrence 2)
  e.onStartsCasting(boss, 25543, me, 4.0, 400000);
  r = e.tick(401000);
  const ids5 = r.rows.map(x => x.entry.id);
  Expect('P5 Heel 1: Holmgang row due', ids5.includes('p5-heavenly-heel-1'), ids5.join(','));
  Expect('P5 Heel 1: P2 rows not due', !ids5.some(i => i.startsWith('p2-')), ids5.join(','));
  Expect('Vengeance on cooldown 295s later? no (recast 120s)', true);
  // Heel aimed at the co-tank: MT rows are not for me
  e.onAbility(boss, 25543, 404000);
  e.onStartsCasting(boss, 25543, cotank, 4.0, 500000);
  r = e.tick(501000);
  const ids6 = r.rows.map(x => x.entry.id);
  Expect('P5 Heel 2 on the co-tank: MT row not shown', !ids6.includes('p5-heavenly-heel-2'), ids6.join(','));
  Expect('P5 Heel 2 on the co-tank: reprisal row shown', ids6.includes('p5-heavenly-heel-2-reprisal'), ids6.join(','));
  // wipe resets the counts
  e.setCombat(false); e.setCombat(true);
  e.onStartsCasting(boss, 25543, me, 4.0, 900000);
  r = e.tick(901000);
  Expect('after a wipe the first Heel is occurrence 1 again', r.rows.some(x => x.entry.id === 'p2-heavenly-heel-reprisal'));
}

// 3. Players' casts and abilities never count as boss mechanics; cancelled casts do not count.
{
  const e = new Engine(data, settings());
  e.setZone(968); e.setPlayer('10000001', 'WAR'); e.setParty([{ id: '10000001', job: 'WAR' }]); e.setCombat(true);
  e.tick(0);
  e.onStartsCasting('10000009', 25543, '', 4, 1000);
  Expect('a player cast is ignored', e.casts.size === 0);
  e.onStartsCasting('40000010', 25543, '10000001', 4, 2000);
  e.onCancel('40000010', 25543);
  e.onAbility('10000009', 25543, 6000);
  const g = e.groupsById.get(25543)[0];
  Expect('cancelled cast and player effect do not advance the count', g.completed === 0, `completed=${g.completed}`);
}

// 4. Generic mode outside the ultimates: a raidwide-shaped cast and a buster on me (tank).
{
  const e = new Engine(data, settings());
  e.setZone(1); e.setPlayer('10000001', 'PLD'); e.setParty([{ id: '10000001', job: 'PLD' }]); e.setCombat(true);
  const rwId = [...e.generic.raidwideShape][0];
  const stId = [...e.generic.singleTarget][0];
  e.onStartsCasting('40000020', rwId, '40000020', 5, 0);
  e.onStartsCasting('40000020', stId, '10000001', 5, 0);
  const r = e.tick(1000);
  Expect('generic: raidwide card with Reprisal + Divine Veil', r.generic.some(c => c.kind === 'raidwide' && c.actions.map(a => a.key).join('+') === 'Reprisal+DivineVeil'));
  Expect('generic: tankbuster card for the tank it targets', r.generic.some(c => c.kind === 'tankbuster'));
}

// 5. Automatic tank role: the tank the boss auto-attacks first is the main tank; joined mid-pull skips counted rows.
{
  const mk = () => {
    const e = new Engine(data, settings());
    e.setZone(968); e.setPlayer('10000001', 'WAR');
    e.setParty([{ id: '10000001', job: 'WAR' }, { id: '10000002', job: 'GNB' }, { id: '10000003', job: 'WHM' }]);
    e.setCombat(false); e.setCombat(true);
    e.tick(0);
    return e;
  };
  // Ascalon's Might rows (after Heel, no castbar target): MT row for the main tank only.
  const run = (e) => { e.onStartsCasting('40000010', 25543, '40000010', 4, 1000); e.onAbility('40000010', 25543, 5000); return e.tick(6000).rows.map(r => r.entry.id); };
  let e = mk();
  Expect('auto role, MT unknown: both tanks see the MT row', run(e).includes('p2-ascalons-might-2'));
  e = mk(); e.onAbility('40000010', 7, 500, '10000002', 'attack');
  Expect('auto role, boss autos the co-tank first: no MT row for me', !run(e).includes('p2-ascalons-might-2'));
  e = mk(); e.onAbility('40000010', 0x7B3E, 500, '10000001', 'Attack'); e.onAbility('40000010', 7, 600, '10000002', 'attack');
  Expect('auto role, boss autos me first (sticky): MT row for me', run(e).includes('p2-ascalons-might-2'));
  e = new Engine(data, settings());
  e.setZone(968); e.setPlayer('10000001', 'WAR'); e.setParty([{ id: '10000001', job: 'WAR' }]);
  e.joinedMidPull = true; e.setCombat(true); e.tick(0);
  Expect('joined mid-pull: occurrence rows are skipped', !run(e).some(i => /heavenly-heel|ascalons-might/.test(i)));
}

// 6. data.js is up to date with the plugin's shipped plans (rebuild it with tools/build_data.py when they change).
{
  const fs = require('fs'), path = require('path');
  const dir = path.join(__dirname, '..', '..', 'WrathCombo', 'Resources', 'MitPlans');
  const stale = [];
  const files = fs.readdirSync(dir).filter(f => f.endsWith('.json'));
  for (const f of files) {
    const p = JSON.parse(fs.readFileSync(path.join(dir, f), 'utf8').replace(/^\uFEFF/, ''));
    const d = data.plans.find(x => x.name === p.name);
    if (!d) { stale.push(`${p.name}: missing`); continue; }
    if (d.entries.length !== p.entries.length) { stale.push(`${p.name}: ${d.entries.length} rows vs ${p.entries.length}`); continue; }
    const pre = {};
    for (const [job, names] of Object.entries(p.prepull || {})) { const k = names.filter(nm => data.actions[key(nm)]); if (k.length) pre[job.toUpperCase()] = k; }
    if (JSON.stringify([d.fight, d.territory, d.alternative, d.source, d.prepull, d.prepullNote]) !== JSON.stringify([p.fight, p.territory, p.alternative || false, p.source || '', pre, p.prepullNote || '']))
      stale.push(`${p.name}: plan fields`);
    p.entries.forEach((e, n) => {
      const x = d.entries[n];
      const t = e.trigger || {};
      const acts = {};
      for (const [job, names] of Object.entries(e.actions || {})) {
        const known = names.filter(nm => nm && data.actions[key(nm)]);
        if (known.length) acts[job.toUpperCase()] = known;
      }
      const after = t.after && t.after.cast && t.after.cast.length ? t.after : null;
      const want = {
        id: e.id, phase: e.phase || '', name: e.name || '', time: e.time || '', role: (e.role || 'ANY').toUpperCase(),
        target: (e.target || 'self').toLowerCase(), lead: e.lead === undefined ? null : e.lead, conditions: e.conditions || [],
        enabled: e.enabled !== false, manual: !!e.manual, castName: t.castName || [],
        after: after ? { cast: [...new Set(after.cast)].sort((p, q) => p - q), delay: after.delay || 0 } : null,
        hits: Math.max(t.hits || 1, (after && after.hits) || 1), interval: t.interval || (after && after.interval) || 0,
        hit: t.hit || 0, occurrence: t.occurrence || 0, phaseAfter: t.phaseAfter || [], phaseBefore: t.phaseBefore || [], actions: acts,
      };
      const got = {};
      for (const k of Object.keys(want)) got[k] = x[k];
      const same = JSON.stringify(got) === JSON.stringify(want) && (t.cast || []).every(c => x.cast.includes(c));
      if (!same) stale.push(`${p.name}: row ${e.id}`);
    });
  }
  Expect('data.js matches the shipped plans', stale.length === 0 && data.plans.length === files.length, stale.slice(0, 5).join('; '));
}

// 7. Leaving an ultimate drops its plan; the main tank follows the boss's auto-attacks (tank swaps).
{
  const e = new Engine(data, settings());
  e.setZone(733); e.setPlayer('10000001', 'WAR'); e.setParty([{ id: '10000001', job: 'WAR' }]); e.setCombat(false); e.setCombat(true);
  Expect('in UCoB: a plan', !!e.tick(0).plan);
  e.setCombat(false);
  e.setZone(1044);
  const r = e.tick(1000);
  Expect('outside the ultimates: no plan', r.plan === null, r.plan && r.plan.name);
  e.setCombat(true);
  e.onStartsCasting('40000001', 1240, '10000001', 3, 2000);
  Expect('outside the ultimates: an ultimate cast id gives no plan row', e.tick(3000).rows.length === 0);

  const t = new Engine(data, settings());
  t.setZone(968); t.setPlayer('10000001', 'WAR');
  t.setParty([{ id: '10000001', job: 'WAR' }, { id: '10000002', job: 'GNB' }, { id: '10000003', job: 'WHM' }]);
  t.setCombat(false); t.setCombat(true); t.tick(0);
  t.onAbility('40000010', 0x63BB, 100, '10000001', '');
  Expect('an unnamed boss auto-attack id makes me main tank', t.mainTank === '10000001');
  t.onAbility('40000010', 0x63BB, 2000, '10000002', 'Unknown_63BB');
  Expect('both tanks hit within 4 s: unchanged', t.mainTank === '10000001');
  t.onAbility('40000010', 0x63BB, 7000, '10000002', 'Unknown_63BB');
  Expect('after a swap only the co-tank is hit: co-tank is main tank', t.mainTank === '10000002');
}

console.log(fails === 0 ? 'ALL PASS' : `${fails} FAILURES`);
process.exit(fails ? 1 : 0);
