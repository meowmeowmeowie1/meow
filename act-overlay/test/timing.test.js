// The plugin's timing scenarios (the C# simulation of MitigationPlans' <timing> block), run against the
// overlay engine's port. Same inputs, same expected numbers. Run: node act-overlay/test/timing.test.js
'use strict';
const E = require('../src/engine.js');
let fails = 0;
const T = s => Math.round(s * 1000);
function Expect(name, cond, detail = '') { console.log(`${cond ? 'PASS' : 'FAIL'} ${name} ${detail}`); if (!cond) fails++; }

// The C# TriggerGroup API (scan-based castbars) on top of the engine's group.
class G {
  constructor() { this.g = new E.TriggerGroup([1]); this.visible = []; }
  BeginScan() { this.visible = []; }
  ObserveCast(start, end, caster, target) { this.visible.push({ start, end, caster: String(caster), target: String(target) }); }
  OnResolved(now, start) { this.g.onResolved(now, start === undefined ? now : start, this.visible, E.seenEndNear(this.visible, now)); }
  Reset() { this.g.reset(); this.visible = []; }
  get Completed() { return this.g.completed; }
}
function Scan(g, now, ...casts) {
  g.BeginScan();
  for (const [start, end] of casts) if (now >= start && now < end) g.ObserveCast(T(start), T(end), 100, 0);
}
const Tr = o => Object.assign({ occurrence: 0, hit: 0, interval: 0, after: null }, o);
const After = d => ({ cast: [1], delay: d });
function hit(tr, c, a, now, playerId = '1', since = E.NONE) {
  const vis = new Map([[c && c.g, c && c.visible], [a && a.g, a && a.visible]]);
  return E.hitTick(tr, c && c.g, a && a.g, now, playerId, since, grp => vis.get(grp) || []);
}
function Due(tr, c, a, now) {
  const r = hit(tr, c, a, T(now));
  return { ok: !!r, eta: r ? (r.hitTick - T(now)) / 1000 : NaN };
}
const near = (x, y) => Math.abs(x - y) < 0.01;

{ // Akh Morn's Edge x3
  const g = new G(); const r1 = Tr({ occurrence: 1 }), r2 = Tr({ occurrence: 2 }), r3 = Tr({ occurrence: 3 });
  Scan(g, 1, [0, 6]); Expect('AM1 cast: row1 due', Due(r1, g, null, 1).ok);
  Expect('AM1 cast: row2 not due', !Due(r2, g, null, 1).ok);
  Expect('AM1 cast: row3 not due', !Due(r3, g, null, 1).ok);
  Scan(g, 5.95, [0, 6]); g.OnResolved(T(6.0)); g.OnResolved(T(6.3)); g.OnResolved(T(6.7));
  Expect('after AM1 resolved: Completed == 1', g.Completed === 1, `completed=${g.Completed}`);
  Scan(g, 7); Expect('between: row1 not due (no castbar)', !Due(r1, g, null, 7).ok);
  Scan(g, 40, [38, 44]); Expect('AM2 cast: row2 due', Due(r2, g, null, 40).ok);
  Expect('AM2 cast: row1 not due', !Due(r1, g, null, 40).ok);
  g.OnResolved(T(44.0)); g.OnResolved(T(44.5));
  Scan(g, 80, [78, 84]); Expect('AM3 cast: row3 due', Due(r3, g, null, 80).ok);
  Expect('AM3 cast: row2 not due', !Due(r2, g, null, 80).ok);
  Expect('occurrence 0 row due on any cast', Due(Tr({}), g, null, 80).ok);
}
{ // Sparse evaluation
  const g = new G(); const r2 = Tr({ occurrence: 2 }), r1 = Tr({ occurrence: 1 });
  g.OnResolved(T(6.0));
  Scan(g, 40, [38, 44]); Expect('sparse: AM2 counted as 2', Due(r2, g, null, 40).ok && !Due(r1, g, null, 40).ok);
}
{ // Sibling helper cast
  const g = new G(); const r1 = Tr({ occurrence: 1 }), r2 = Tr({ occurrence: 2 });
  Scan(g, 5.9, [0.4, 6.0], [0.5, 6.7]); g.OnResolved(T(6.0));
  Scan(g, 6.2, [0.5, 6.7]);
  Expect('sibling cast: neither row due', !Due(r2, g, null, 6.2).ok && !Due(r1, g, null, 6.2).ok);
  g.OnResolved(T(6.7)); Expect('sibling resolution same occurrence', g.Completed === 1);
}
{ // Quick follow-up cast
  const g = new G(); const r2 = Tr({ occurrence: 2 });
  g.OnResolved(T(6.0)); Scan(g, 7.0, [6.5, 9.5]);
  Expect('quick follow-up cast is occurrence 2', Due(r2, g, null, 7.0).ok);
  g.OnResolved(T(9.5)); Expect('its resolution 3.5s later counts as a new occurrence', g.Completed === 2, `completed=${g.Completed}`);
}
{ // R1/R2 Mercy Concealed
  const g = new G(); const r1 = Tr({ occurrence: 1 }), r2 = Tr({ occurrence: 2 });
  Scan(g, 1, [0, 3]); Expect('R1: mercy 1 row due on the visual', Due(r1, g, null, 1).ok && !Due(r2, g, null, 1).ok);
  Scan(g, 2.95, [0, 3]); g.OnResolved(T(3.0));
  Scan(g, 3.5, [3.1, 4.6]);
  Expect('R1: helper cones are not occurrence 2', !Due(r2, g, null, 3.5).ok);
  Expect('R1: helper cones do not re-hand-out occurrence 1', !Due(r1, g, null, 3.5).ok);
  g.OnResolved(T(4.6)); Expect('R1: still one occurrence', g.Completed === 1, `completed=${g.Completed}`);
  Scan(g, 46, [45, 48]); Expect('R2: second mercy is occurrence 2', Due(r2, g, null, 46).ok && !Due(r1, g, null, 46).ok);
}
{ // R5/R6 Gigaflare's Edge
  const g = new G();
  const h1 = Tr({ occurrence: 1 }), h2 = Tr({ occurrence: 1, hit: 2, interval: 4 }), h3 = Tr({ occurrence: 1, hit: 3, interval: 4 }), o2 = Tr({ occurrence: 2 });
  const casts = [[0, 8], [0, 9], [0, 13], [0, 17]];
  Scan(g, 1, ...casts); let d = Due(h1, g, null, 1); Expect('R5: hit-1 row timed on the soonest castbar', d.ok && near(d.eta, 7), `eta=${d.eta}`);
  Scan(g, 7.95, ...casts); g.OnResolved(T(8.0));
  Scan(g, 8.5, ...casts); Expect('R5: hit-1 row done after the first resolution', !Due(h1, g, null, 8.5).ok);
  Expect('R5: occurrence-2 row not due on the helpers', !Due(o2, g, null, 8.5).ok);
  g.OnResolved(T(9.0));
  Scan(g, 10, ...casts); d = Due(h2, g, null, 10); Expect('R5: hit-2 row from the first hit', d.ok && near(d.eta, 2), `eta=${d.eta}`);
  g.OnResolved(T(13.0)); Scan(g, 14, ...casts); d = Due(h3, g, null, 14); Expect('R6: hit-3 row stable', d.ok && near(d.eta, 2), `eta=${d.eta}`);
  Expect('R5: hit-2 row over 2s after its hit', !Due(h2, g, null, 14).ok);
  g.OnResolved(T(17.0)); Expect('R5: one occurrence for the whole wave', g.Completed === 1, `completed=${g.Completed}`);
  Scan(g, 61, [60, 68]); Expect('R5: next Gigaflare is occurrence 2', Due(o2, g, null, 61).ok && !Due(h1, g, null, 61).ok);
}
{ // cast + after
  const g = new G(); const tr = Tr({ after: After(12.1), occurrence: 1 });
  Scan(g, 1, [0, 5]); let d = Due(tr, g, g, 1); Expect('cast+after: timed from the delay while casting', d.ok && near(d.eta, 16.1), `eta=${d.eta}`);
  Scan(g, 4.95, [0, 5]); g.OnResolved(T(5.0)); Scan(g, 10); d = Due(tr, g, g, 10);
  Expect('cast+after: same hit after resolution (no jump)', d.ok && near(d.eta, 7.1), `eta=${d.eta}`);
}
{ // negative delay
  const g = new G(); const tr = Tr({ after: After(-7.9) });
  Scan(g, 1, [0, 10.9]); const d = Due(tr, null, g, 1); Expect('negative delay mid-cast', d.ok && near(d.eta, 2.0), `eta=${d.eta}`);
  Scan(g, 4.5, [0, 10.9]); Expect('negative delay: over after the hit', !Due(tr, null, g, 4.5).ok);
}
{ // Heel / Might
  const heel = new G(); const p2 = Tr({ occurrence: 1, after: After(6.5) }), p5 = Tr({ occurrence: 2, after: After(6.5) });
  Scan(heel, 100, [98, 102]); let d = Due(p2, null, heel, 100);
  Expect('P2 might predicted from Heel castbar', d.ok && near(d.eta, 8.5), `eta=${d.eta}`);
  Expect('P5 might not due on P2 Heel', !Due(p5, null, heel, 100).ok);
  heel.OnResolved(T(102.1)); Scan(heel, 103); d = Due(p2, null, heel, 103);
  Expect('P2 might from resolved Heel (castbar end 102.0)', d.ok && near(d.eta, 5.5), `eta=${d.eta}`);
  Scan(heel, 115); Expect('P2 might gone after its hit', !Due(p2, null, heel, 115).ok);
  Scan(heel, 500, [498, 502]); Expect('P5 Heel: P5 might due', Due(p5, null, heel, 500).ok);
  Expect('P5 Heel: P2 might not due', !Due(p2, null, heel, 500).ok);
}
{ // later hit
  const g = new G(); const shake = Tr({ occurrence: 1, hit: 2, interval: 1.1 });
  Scan(g, 3, [0, 8]); Expect('hit-2 row not due during the cast', !Due(shake, g, null, 3).ok);
  g.OnResolved(T(8.0)); Scan(g, 8.2); const d = Due(shake, g, null, 8.2);
  Expect('hit-2 row due right after hit 1', d.ok && near(d.eta, 0.9), `eta=${d.eta}`);
  Scan(g, 10.6); Expect('hit-2 row over 1.5s after its hit and 2.6s after hit 1', !Due(shake, g, null, 10.6).ok);
  const justAfter = Tr({ occurrence: 1, hit: 2, interval: 0 });
  Scan(g, 10.2); Expect("'just after the hit' row due for a GCD after hit 1", Due(justAfter, g, null, 10.2).ok);
  Scan(g, 10.6); Expect('... and not after that', !Due(justAfter, g, null, 10.6).ok);
}
{ // anchored later hit
  const a = new G(); const tr = Tr({ hit: 3, interval: 1.6, after: After(6.5) });
  a.OnResolved(T(10)); Scan(a, 12); Expect('anchored hit-3 row waits for the first hit', !Due(tr, null, a, 12).ok);
  Scan(a, 16.6); const d = Due(tr, null, a, 16.6); Expect('anchored hit-3 row due after hit 1', d.ok && near(d.eta, 3.1), `eta=${d.eta}`);
}
{ // wipe
  const g = new G(); g.OnResolved(T(5)); g.OnResolved(T(50)); g.Reset();
  const r1 = Tr({ occurrence: 1 }); Scan(g, 200, [198, 204]); Expect('after reset the first cast is occurrence 1 again', Due(r1, g, null, 200).ok);
}
{ // interrupted cast
  const g = new G(); const r1 = Tr({ occurrence: 1 });
  Scan(g, 2, [0, 5]); Scan(g, 3); Scan(g, 30, [29, 34]);
  Expect('interrupted cast not counted', Due(r1, g, null, 30).ok);
}
{ // aimed at
  const g = new G(); g.BeginScan(); g.ObserveCast(T(0), T(5), 100, 7);
  Expect('buster cast at player 7 reports 7', hit(Tr({}), g, null, T(1)).aimedAt === '7');
  g.BeginScan(); g.ObserveCast(T(0), T(5), 100, 0);
  Expect('self cast reports nobody (main tank)', hit(Tr({}), g, null, T(1)).aimedAt === '');
  g.BeginScan(); g.ObserveCast(T(0), T(5), 100, 100);
  Expect('cast at the caster itself reports nobody', hit(Tr({}), g, null, T(1)).aimedAt === '');
}
{ // soonest helper
  const g = new G(); Scan(g, 1, [0, 6], [0.2, 5]); const d = Due(Tr({}), g, null, 1); Expect('soonest helper castbar', d.ok && near(d.eta, 4), `eta=${d.eta}`);
}
{ // double buster
  const g = new G(); g.BeginScan(); g.ObserveCast(T(0), T(5.0), 100, 7); g.ObserveCast(T(0), T(5.1), 101, 1);
  const aimed = hit(Tr({}), g, null, T(1), '1').aimedAt; Expect('double buster: the copy aimed at me counts', aimed === '1', `aimed=${aimed}`);
}
{ // unscanned wave
  const g = new G(); g.ObserveCast(T(0), T(13), 101, 0); g.ObserveCast(T(0), T(17), 102, 0);
  g.OnResolved(T(8), T(0)); g.OnResolved(T(9)); g.OnResolved(T(13)); g.OnResolved(T(17));
  Expect('unscanned wave counted once', g.Completed === 1, `completed=${g.Completed}`);
}
{ // overlapping separate occurrences
  const g = new G(); g.ObserveCast(T(5), T(11), 101, 0);
  g.OnResolved(T(6), T(0));
  g.BeginScan(); g.OnResolved(T(11), T(5));
  Expect('overlapping next cast is a new occurrence', g.Completed === 2, `completed=${g.Completed}`);
}
{ // anchor time = castbar end
  const g = new G(); const tr = Tr({ after: After(5.0) });
  Scan(g, 9.9, [5, 10]); const d1 = Due(tr, null, g, 9.9);
  g.OnResolved(T(10.8)); Scan(g, 11); const d2 = Due(tr, null, g, 11);
  Expect('anchor time = castbar end, before and after the effect', d1.ok && d2.ok && near(d1.eta, 5.1) && near(d2.eta, 4.0), `eta1=${d1.eta} eta2=${d2.eta}`);
  const h = new G(); h.OnResolved(T(20)); Scan(h, 21); const d3 = Due(tr, null, h, 21);
  Expect('no castbar seen: the effect time is the anchor', d3.ok && near(d3.eta, 4.0), `eta=${d3.eta}`);
}
{ // phase markers
  const DueSince = (tr, g, now, since) => !!hit(tr, g, null, T(now), '1', T(since));
  const row = Tr({ occurrence: 2 });
  const g = new G();
  for (const t of [10, 15, 20, 25]) g.OnResolved(T(t));
  g.OnResolved(T(510)); Scan(g, 512, [511, 515]);
  Expect('phase: rewind cone 2 after a P1 pull', DueSince(row, g, 512, 500));
  Expect('phase: whole-pull count would have said 6', g.Completed === 5);
  const h = new G(); h.OnResolved(T(510)); Scan(h, 512, [511, 515]);
  Expect('phase: rewind cone 2 after a P2-checkpoint pull', DueSince(row, h, 512, 500));
  Expect('phase: cone 1 row not due at cone 2', !DueSince(Tr({ occurrence: 1 }), h, 512, 500));
}
console.log(fails === 0 ? 'ALL PASS' : `${fails} FAILURES`);
process.exit(fails ? 1 : 0);
