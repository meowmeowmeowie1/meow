// Renders the bundled overlay in Chromium with a fake OverlayPlugin and drives it with ACT events.
// Run: node act-overlay/test/render.test.js [screenshot dir]
'use strict';
const path = require('path');
const { chromium } = require('playwright');
const DIST = path.join(__dirname, '..', 'dist', 'mytweak-mit-overlay.html');
const SHOTS = process.argv[2] || null;
let fails = 0;
const Expect = (name, cond, detail = '') => { console.log(`${cond ? 'PASS' : 'FAIL'} ${name} ${detail}`); if (!cond) fails++; };

// ACT's timestamp format: local time, 7 fraction digits, offset.
function actTime(ms) {
  const d = new Date(ms);
  const off = -d.getTimezoneOffset();
  const p = (n, w = 2) => String(Math.abs(n)).padStart(w, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}.${p(d.getMilliseconds(), 3)}0000` +
    `${off >= 0 ? '+' : '-'}${p(Math.trunc(off / 60))}:${p(off % 60)}`;
}

(async () => {
  const browser = await chromium.launch();
  const errors = [];
  const page = await browser.newPage({ viewport: { width: 480, height: 300 } });
  page.on('pageerror', e => errors.push(String(e)));
  // Icon downloads are blocked here on purpose: their load errors are expected.
  page.on('console', m => { if (m.type() === 'error' && !/Failed to load resource/.test(m.text())) errors.push(m.text()); });
  await page.route(/^https?:/, r => r.abort()); // no network: icons fall back to text
  await page.addInitScript(() => {
    window.__sent = [];
    window.__store = {};
    window.OverlayPluginApi = {
      ready: true,
      callHandler(msg, cb) {
        const m = JSON.parse(msg);
        window.__sent.push(m);
        let res = {};
        if (m.call === 'loadData') res = { key: m.key, data: window.__store[m.key] };
        if (m.call === 'saveData') window.__store[m.key] = m.data;
        if (cb) setTimeout(() => cb(JSON.stringify(res)), 0);
      },
    };
  });
  await page.goto('file://' + DIST + '?view=list');
  await page.waitForFunction(() => window.__sent.some(m => m.call === 'subscribe'), null, { timeout: 5000 });
  const subscribed = await page.evaluate(() => window.__sent.find(m => m.call === 'subscribe').events);
  Expect('subscribes to the ACT events it needs', ['LogLine', 'ChangeZone', 'ChangePrimaryPlayer', 'PartyChanged', 'InCombat', 'BroadcastMessage', 'onPlayerChangedEvent', 'onInCombatChangedEvent'].every(e => subscribed.includes(e)), subscribed.join(','));

  const send = msg => page.evaluate(m => window.__OverlayCallback(m), msg);
  const line = (...f) => send({ type: 'LogLine', line: f.map(String), rawLine: f.join('|') });
  const now = () => page.evaluate(() => Date.now());
  const rows = () => page.evaluate(() => [...document.querySelectorAll('#rows .row')].map(r => ({
    name: r.querySelector('.name').textContent, sub: r.querySelector('.sub').textContent, eta: r.querySelector('.eta').textContent,
    due: r.classList.contains('due'), acts: [...r.querySelectorAll('.act')].map(a => ({ label: a.querySelector('.lbl').textContent, cls: a.className, badge: a.querySelector('.badge').textContent })),
  })));
  const status = () => page.evaluate(() => document.getElementById('status').textContent);
  const wait = ms => page.waitForTimeout(ms);

  await send({ type: 'ChangePrimaryPlayer', charID: 0x10000001, charName: 'Me' });
  await send({ type: 'ChangeZone', zoneID: 968, zoneName: "Dragonsong's Reprise (Ultimate)" });
  await send({ type: 'PartyChanged', party: [
    { id: '10000001', name: 'Me', job: 21, inParty: true }, { id: '10000002', name: 'Co', job: 37, inParty: true },
    { id: '10000003', name: 'H1', job: 24, inParty: true }, { id: '10000004', name: 'H2', job: 40, inParty: true },
    { id: '10000005', name: 'D1', job: 20, inParty: true }, { id: '10000006', name: 'D2', job: 22, inParty: true },
    { id: '10000007', name: 'D3', job: 23, inParty: true }, { id: '10000008', name: 'D4', job: 25, inParty: true }] });
  await send({ type: 'onPlayerChangedEvent', detail: { id: 0x10000001, name: 'Me', job: 'WAR', level: 100 } });
  await send({ type: 'onInCombatChangedEvent', detail: { inACTCombat: false, inGameCombat: false } });
  await wait(300);
  Expect('status names the fight, job and plan', /DSR · WAR · LPDU DSR Tank Mit/.test(await status()), await status());
  Expect('idle: no rows', (await rows()).length === 0);

  await send({ type: 'onInCombatChangedEvent', detail: { inACTCombat: true, inGameCombat: true } });
  // The boss autos me first (I am MT), then starts Heavenly Heel (0x63C7) on me: 4 s.
  let t = await now();
  await line('21', actTime(t), '40000010', 'King Thordan', '7', 'attack', '10000001', 'Me', '0', '0');
  await line('20', actTime(t), '40000010', 'King Thordan', '63C7', 'Heavenly Heel', '10000001', 'Me', '4.000', '0', '0', '0', '0');
  await wait(400);
  let r = await rows();
  Expect('castbar: Heel row is due with Reprisal', r.some(x => /Heel/i.test(x.name) && x.due && x.acts.some(a => a.label === 'Reprisal' && /press/.test(a.cls))), JSON.stringify(r.map(x => [x.name, x.eta, x.due])));
  Expect('castbar: Ascalon\'s Might shown ahead (≈10 s), not due yet', r.some(x => /Ascalon/i.test(x.name) && !x.due && parseFloat(x.eta) > 9 && parseFloat(x.eta) < 10.5));
  if (SHOTS) await page.screenshot({ path: path.join(SHOTS, '1-castbar.png') });

  // Heel resolves; I press Reprisal (0x1D6F) then Vengeance (0x2C).
  t = await now();
  await line('21', actTime(t), '40000010', 'King Thordan', '63C7', 'Heavenly Heel', '10000001', 'Me', '0', '0');
  await line('21', actTime(t), '10000001', 'Me', '1D6F', 'Reprisal', '40000010', 'King Thordan', '0', '0');
  await wait(4000);
  r = await rows();
  const might = r.find(x => /Ascalon/i.test(x.name));
  Expect('Might is due 6.5 s after the Heel', might && might.due, JSON.stringify(r.map(x => [x.name, x.eta, x.due])));
  Expect('Might shows Vengeance and Bloodwhetting', might && might.acts.map(a => a.label).join('+') === 'Vengeance+Bloodwhetting', might && might.acts.map(a => a.label).join('+'));
  if (SHOTS) await page.screenshot({ path: path.join(SHOTS, '2-might-due.png') });
  t = await now();
  await line('21', actTime(t), '10000001', 'Me', '2C', 'Vengeance', '10000001', 'Me', '0', '0');
  await wait(300);
  r = await rows();
  const might2 = r.find(x => /Ascalon/i.test(x.name));
  Expect('pressed Vengeance shows ✓', might2 && might2.acts[0].badge === '✓' && /used/.test(might2.acts[0].cls), might2 && JSON.stringify(might2.acts[0]));
  if (SHOTS) await page.screenshot({ path: path.join(SHOTS, '3-used.png') });

  // Settings: the hit list, turning the Might row off hides it.
  await page.click('#gear');
  await wait(200);
  const hits = await page.evaluate(() => document.querySelectorAll('#s-hits .hit').length);
  Expect('settings list this job\'s hits', hits > 10, `${hits} hits`);
  if (SHOTS) await page.screenshot({ path: path.join(SHOTS, '4-settings.png'), fullPage: false });
  await page.evaluate(() => {
    const box = document.querySelector('#s-hits input[data-id="p2-ascalons-might-2"]');
    box.checked = false; box.dispatchEvent(new Event('change', { bubbles: true }));
  });
  await page.click('#s-close');
  await wait(300);
  r = await rows();
  Expect('a hit turned off is hidden', !r.some(x => /Ascalon/i.test(x.name)), JSON.stringify(r.map(x => x.name)));
  await wait(400);
  const saved = await page.evaluate(() => window.__store['mytweak-mit-overlay']);
  Expect('the toggle is saved through OverlayPlugin', saved && (saved.disabled['LPDU DSR Tank Mit 7.0'] || []).includes('p2-ascalons-might-2'), JSON.stringify(saved && saved.disabled));

  // Import from the plugin: role, lead and a hit back on.
  await page.click('#gear');
  await page.fill('#s-import-text', JSON.stringify({ mytweakOverlay: 1, role: 'ot', lead: 7, choices: {}, disabled: {}, overrides: { 'LPDU DSR Tank Mit 7.0': { 'p2-ascalons-might-2': { WAR: ['Rampart'] } } } }));
  await page.click('#s-import');
  const msg = await page.evaluate(() => document.getElementById('s-import-msg').textContent);
  const st = await page.evaluate(() => window.MitOverlay.settings());
  Expect('import applies role, lead, toggles and overrides', st.role === 'ot' && st.lead === 7 && !Object.keys(st.disabled).length && st.overrides['LPDU DSR Tank Mit 7.0'], msg);
  await page.click('#s-close');

  // Wipe: out of combat clears the rows.
  await send({ type: 'onInCombatChangedEvent', detail: { inACTCombat: false, inGameCombat: false } });
  await wait(300);
  Expect('wipe clears the rows', (await rows()).length === 0);

  // Generic mode outside the ultimates, as a tank: a castbar on me.
  await send({ type: 'ChangeZone', zoneID: 1, zoneName: 'Somewhere' });
  await send({ type: 'onInCombatChangedEvent', detail: { inACTCombat: true, inGameCombat: true } });
  const tb = await page.evaluate(() => [...new Set(window.MitData.generic.knownTankbuster)][0]);
  t = await now();
  await line('20', actTime(t), '40000020', 'Boss', tb.toString(16).toUpperCase(), 'Big Hit', '10000001', 'Me', '5.000', '0');
  await wait(300);
  r = await rows();
  Expect('generic: tankbuster row with the WAR buster picks', r.some(x => x.name === 'Tankbuster on you' && x.sub === 'Big Hit' && x.acts.length === 3), JSON.stringify(r.map(x => [x.name, x.sub, x.acts.map(a => a.label)])));
  if (SHOTS) await page.screenshot({ path: path.join(SHOTS, '5-generic.png') });

  Expect('no page errors', errors.length === 0, errors.join(' | '));

  // A plain browser (no OverlayPlugin): the demo works.
  const page2 = await browser.newPage({ viewport: { width: 480, height: 300 } });
  const errors2 = [];
  page2.on('pageerror', e => errors2.push(String(e)));
  await page2.route(/^https?:/, r => r.abort());
  await page2.goto('file://' + DIST);
  await page2.waitForTimeout(3600);
  Expect('plain browser: says it is not in ACT', /Not in ACT/.test(await page2.evaluate(() => document.getElementById('status').textContent)));
  await page2.click('#gear');
  const pick = async (pg, id, text) => { await pg.click(`#${id} + .pick .pick-btn`); await pg.click(`#${id} + .pick .pick-opt:text-is("${text}")`); };
  await pick(page2, 's-job', 'SGE');
  await pick(page2, 's-fight', 'FRU');
  await page2.click('#s-demo');
  await page2.click('#s-close');
  await page2.waitForTimeout(3000);
  const demoRows = await page2.evaluate(() => [...document.querySelectorAll('#table .t-name')].map(n => n.textContent));
  Expect('demo (FRU as SGE) fills the table from the timeline', demoRows.length > 0, demoRows.join(', '));
  if (SHOTS) await page2.screenshot({ path: path.join(SHOTS, '6-demo.png') });
  Expect('no page errors in the plain browser', errors2.length === 0, errors2.join(' | '));

  // ---- FRU as SGE with a WHM co-healer: the callout in the middle, the table at the side ----
  const page3 = await browser.newPage({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: SHOTS ? 2 : 1 });
  const errors3 = [];
  page3.on('pageerror', e => errors3.push(String(e)));
  page3.on('console', m => { if (m.type() === 'error' && !/Failed to load resource/.test(m.text())) errors3.push(m.text()); });
  await page3.route(/^https?:/, r => r.abort());
  await page3.addInitScript(() => {
    window.__sent = [];
    window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { window.__sent.push(JSON.parse(msg)); if (cb) setTimeout(() => cb('{}'), 0); } };
  });
  await page3.goto('file://' + DIST);
  await page3.waitForFunction(() => window.__sent.some(m => m.call === 'subscribe'), null, { timeout: 5000 });
  const send3 = msg => page3.evaluate(m => window.__OverlayCallback(m), msg);
  const line3 = (...f) => send3({ type: 'LogLine', line: f.map(String) });
  await send3({ type: 'InCombat', inACTCombat: false, inGameCombat: false }); // OverlayPlugin's state at subscribe
  await send3({ type: 'ChangePrimaryPlayer', charID: 0x10000001, charName: 'Me' });
  await send3({ type: 'ChangeZone', zoneID: 1238 });
  await send3({ type: 'PartyChanged', party: [
    { id: '10000001', name: 'Me', job: 40, inParty: true }, { id: '10000002', name: 'Co', job: 24, inParty: true },
    { id: '10000003', job: 19, inParty: true }, { id: '10000004', job: 21, inParty: true }, { id: '10000005', job: 20, inParty: true },
    { id: '10000006', job: 22, inParty: true }, { id: '10000007', job: 23, inParty: true }, { id: '10000008', job: 25, inParty: true }] });
  await page3.waitForTimeout(300);
  const st3 = await page3.evaluate(() => document.getElementById('status').textContent);
  Expect('FRU: job from the party list (no cactbot), co-healer found, in-depth Sage plan picked', /FRU · SGE · FRU SGE In-Depth \(pastebin G4qb2d26\) · with WHM/.test(st3), st3);
  // The rest uses the party sheet (both healers on one sheet): pick it, as a player would in the settings.
  await page3.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { choices: { '1238/SGE': 'FRU Party Mit (sheet RzN4)' } })));
  await page3.waitForTimeout(200);
  const st3b = await page3.evaluate(() => document.getElementById('status').textContent);
  Expect('picked plan applies', /FRU Party Mit \(sheet RzN4\) · with WHM/.test(st3b), st3b);
  // The pull (a change, not the state at load): the timeline starts and the table lists what is coming.
  await send3({ type: 'InCombat', inACTCombat: true, inGameCombat: true });
  await page3.waitForTimeout(600);
  const table = () => page3.evaluate(() => [...document.querySelectorAll('#table .t-row')].map(r => ({
    eta: r.children[0].textContent, name: r.children[1].textContent, mit: r.children[2].textContent,
    mine: [...r.querySelectorAll('.t-mit > .a')].map(a => a.textContent), theirs: r.querySelector('.theirs') ? r.querySelector('.theirs').textContent : '',
  })));
  let t3 = await table();
  Expect('not joined mid-pull', !/mid-pull/.test(await page3.evaluate(() => document.getElementById('status').textContent)));
  Expect('table lists the coming hits from the timeline before any castbar', t3.length >= 2 && /Cyclonic Break/.test(t3[0].name) && t3[0].mine.join() === 'Kerachole', JSON.stringify(t3.slice(0, 4)));
  Expect('table has the co-healer\'s actions in small type', t3.some(r => /WHM/.test(r.theirs)), JSON.stringify(t3.map(r => r.theirs)));
  const deco = await page3.evaluate(() => {
    const t = document.getElementById('table');
    const cells = [...t.querySelectorAll('.t-row > span')];
    return { header: !!t.querySelector('th, thead, .header'), borders: cells.some(c => parseFloat(getComputedStyle(c).borderTopWidth) > 0 || parseFloat(getComputedStyle(c).borderBottomWidth) > 0) };
  });
  Expect('table: no header, no row lines', !deco.header && !deco.borders, JSON.stringify(deco));
  // The party panel: everyone's party mitigation; a WAR Reprisal shows active, then on cooldown.
  const party = () => page3.evaluate(() => {
    const el = document.getElementById('party');
    return { shown: getComputedStyle(el).display !== 'none' && el.children.length > 0, rows: [...el.querySelectorAll('.p-row')].map(r => ({
      job: r.querySelector('.p-job').textContent, me: r.classList.contains('me'),
      mits: [...r.querySelectorAll('.m')].map(m => ({ t: m.textContent, s: m.className.replace('m ', '') })) })) };
  });
  let pp = await party();
  Expect('party panel: every member with their party mits', pp.shown && pp.rows.length === 8 && pp.rows.some(r => r.job === 'SGE' && r.me) &&
    pp.rows.find(r => r.job === 'WHM').mits.map(m => m.t).join() === 'Temperance,Liturgy of the Bell,Plenary Indulgence,Asylum', JSON.stringify(pp.rows.map(r => r.job)));
  const repId = await page3.evaluate(() => window.MitData.actions.reprisal.id);
  await line3('21', actTime(await page3.evaluate(() => Date.now())), '10000004', 'Tank', repId.toString(16).toUpperCase(), 'Reprisal', '40000001', 'Boss', '0');
  await page3.waitForTimeout(300);
  pp = await party();
  const rep = pp.rows.find(r => r.job === 'WAR').mits.find(m => /Reprisal/.test(m.t));
  Expect('party panel: a Reprisal just used is active with its seconds left', rep && rep.s === 'active' && /Reprisal1[45]/.test(rep.t), JSON.stringify(rep));
  const pld = pp.rows.find(r => r.job === 'PLD').mits.find(m => /Reprisal/.test(m.t));
  Expect('party panel: the other tank\'s Reprisal is still ready', pld && pld.s === 'ready', JSON.stringify(pld));
  Expect('party panel: up / on cooldown count', /up · .*on cooldown/.test(await page3.evaluate(() => document.querySelector('#party .p-head').textContent)));
  Expect('callout hidden while nothing is due', !(await page3.evaluate(() => document.getElementById('callout').classList.contains('show'))));
  // Burnished Glory castbar (0x9CEA, 4 s): SGE Philosophia, WHM Liturgy of the Bell, due at once.
  const now3 = await page3.evaluate(() => Date.now());
  await line3('20', actTime(now3), '40000001', 'Fatebreaker', '9CEA', 'Burnished Glory', '40000001', 'Fatebreaker', '4.000', '0');
  await page3.waitForTimeout(400);
  const callout = await page3.evaluate(() => {
    const c = document.getElementById('callout');
    const me = c.querySelector('.c-me'), them = c.querySelector('.c-partner'), what = c.querySelector('.c-what');
    const px = el => el ? parseFloat(getComputedStyle(el).fontSize) : 0;
    const box = c.getBoundingClientRect();
    return { show: c.classList.contains('show'), what: what && what.textContent, me: me && me.textContent, them: them && them.textContent,
      meSize: px(me), themSize: px(them), meWeight: me ? getComputedStyle(me).fontWeight : '', centre: Math.abs((box.left + box.right) / 2 - innerWidth / 2) };
  });
  Expect('callout: my action mid-screen, big and bold', callout.show && /Philosophia/.test(callout.me) && callout.meSize >= 40 && +callout.meWeight >= 800 && callout.centre < 2, JSON.stringify(callout));
  Expect('callout: co-healer\'s action under it, smaller', /WHM/.test(callout.them || '') && /Liturgy of the Bell/.test(callout.them) && callout.themSize < callout.meSize / 1.8, JSON.stringify(callout));
  Expect('callout: no mechanic name above it by default', !callout.what, callout.what);
  await page3.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { calloutWhat: true })));
  await page3.waitForTimeout(250);
  const what = await page3.evaluate(() => (document.querySelector('#callout .c-what') || {}).textContent || '');
  Expect('callout: the toggle adds the mechanic name and the time', /Burnished Glory/.test(what), what);
  await page3.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { calloutWhat: false })));
  await page3.addStyleTag({ content: 'html { background: linear-gradient(160deg, #3c4a5e, #1d2633 60%, #2e2a24) !important; }' });
  if (SHOTS) await page3.screenshot({ path: path.join(SHOTS, '7-fru-sge-callout-table.png') });
  const whmTemp = await page3.evaluate(() => window.MitData.actions.temperance.id);
  await line3('21', actTime(await page3.evaluate(() => Date.now())), '10000002', 'Co', whmTemp.toString(16).toUpperCase(), 'Temperance', '10000002', 'Co', '0');
  const keraId = await page3.evaluate(() => window.MitData.actions.kerachole.id);
  await line3('21', actTime((await page3.evaluate(() => Date.now())) - 20000), '10000001', 'Me', keraId.toString(16).toUpperCase(), 'Kerachole', '10000001', 'Me', '0');
  await page3.waitForTimeout(300);
  if (SHOTS) await page3.screenshot({ path: path.join(SHOTS, '8-fru-party-panel.png') });
  // I press Philosophia (0x5EEE... the plan's id): it drops out of the callout; the WHM's line stays.
  const philo = await page3.evaluate(() => window.MitData.actions.philosophia.id);
  await line3('21', actTime(await page3.evaluate(() => Date.now())), '10000001', 'Me', philo.toString(16).toUpperCase(), 'Philosophia', '10000001', 'Me', '0');
  await page3.waitForTimeout(300);
  const after = await page3.evaluate(() => ({ me: (document.querySelector('#callout .c-me') || {}).textContent || '', them: (document.querySelector('#callout .c-partner') || {}).textContent || '' }));
  Expect('pressed: my action leaves the callout, the co-healer\'s stays until they press it', !/Philosophia/.test(after.me) && /Liturgy/.test(after.them), JSON.stringify(after));
  const lit = await page3.evaluate(() => window.MitData.actions.liturgyofthebell.id);
  await line3('21', actTime(await page3.evaluate(() => Date.now())), '10000002', 'Co', lit.toString(16).toUpperCase(), 'Liturgy of the Bell', '10000002', 'Co', '0');
  await page3.waitForTimeout(300);
  Expect('the co-healer pressed theirs: the callout clears', !(await page3.evaluate(() => document.getElementById('callout').classList.contains('show'))));
  // The toggle hides the party panel.
  await page3.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { partyPanel: false })));
  await page3.waitForTimeout(250);
  Expect('party panel toggle off hides it', !(await party()).shown);
  await page3.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { partyPanel: true })));
  Expect('no page errors (FRU split view)', errors3.length === 0, errors3.join(' | '));

  // ---- drop-downs are lists in the page (an overlay's <select> list never opens): turn the co-healer off ----
  {
    const pg = await browser.newPage({ viewport: { width: 900, height: 900 } });
    await pg.route(/^https?:/, r => r.abort());
    await pg.addInitScript(() => { window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { if (cb) setTimeout(() => cb('{}'), 0); } }; });
    await pg.goto('file://' + DIST);
    await pg.waitForTimeout(300);
    const s = m => pg.evaluate(x => window.__OverlayCallback(x), m);
    await s({ type: 'ChangePrimaryPlayer', charID: 0x10000001 });
    await s({ type: 'ChangeZone', zoneID: 1238 });
    await s({ type: 'PartyChanged', party: [{ id: '10000001', job: 40, inParty: true }, { id: '10000002', job: 24, inParty: true }] });
    await pg.click('#gear');
    const native = await pg.evaluate(() => [...document.querySelectorAll('#settings select')].every(x => getComputedStyle(x).display === 'none'));
    Expect('settings: no native drop-downs left visible', native);
    await pg.click('#s-partner + .pick .pick-btn');
    const opts = await pg.evaluate(() => [...document.querySelectorAll('#s-partner + .pick .pick-opt')].map(o => o.textContent).slice(0, 2));
    await pg.click('#s-partner + .pick .pick-opt:text-is("Off")');
    await pg.waitForTimeout(200);
    const st = await pg.evaluate(() => ({ partner: window.MitOverlay.settings().partner, btn: document.querySelector('#s-partner + .pick .pick-btn').textContent, status: document.getElementById('status').textContent }));
    Expect('settings: "Also show" opens and Off turns the co-healer off', st.partner === 'off' && /^Off/.test(st.btn) && !/with WHM/.test(st.status), JSON.stringify({ opts, st }));
    await pg.click('#s-role + .pick .pick-btn');
    await pg.click('#s-role + .pick .pick-opt:text-is("I am OT")');
    Expect('settings: tank role list works too', (await pg.evaluate(() => window.MitOverlay.settings().role)) === 'ot');
  }

  // ---- "Hide the header": the gear stays visible and clickable ----
  {
    const pg = await browser.newPage({ viewport: { width: 1280, height: 720 } });
    await pg.route(/^https?:/, r => r.abort());
    await pg.addInitScript(() => { window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { if (cb) setTimeout(() => cb('{}'), 0); } }; });
    for (const view of ['', '?view=callout', '?view=table']) {
      await pg.goto('file://' + DIST + view);
      await pg.waitForTimeout(300);
      await pg.evaluate(() => window.MitOverlay.apply(Object.assign({}, window.MitOverlay.settings(), { hideIdle: true })));
      await pg.mouse.move(-50, -50); await pg.waitForTimeout(250);
      const g = await pg.evaluate(() => { const el = document.getElementById('gear'); const r = el.getBoundingClientRect(); return { op: parseFloat(getComputedStyle(el).opacity), vis: getComputedStyle(el).visibility, x: r.x + r.width / 2, y: r.y + r.height / 2, status: getComputedStyle(document.getElementById('status')).visibility }; });
      Expect(`hidden header ${view || '(split)'}: the gear stays visible`, g.op > 0.3 && g.vis === 'visible' && g.status === 'hidden', JSON.stringify(g));
      await pg.mouse.click(g.x, g.y); await pg.waitForTimeout(200);
      Expect(`hidden header ${view || '(split)'}: the gear opens the settings`, !(await pg.evaluate(() => document.getElementById('settings').hidden)));
      await pg.click('#s-close');
    }
  }

  // ---- castbar timing: a chat line stamped by another clock must not shift castbars ----
  {
    const pg = await browser.newPage({ viewport: { width: 1280, height: 720 } });
    await pg.route(/^https?:/, r => r.abort());
    await pg.addInitScript(() => { window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { if (cb) setTimeout(() => cb('{}'), 0); } }; });
    await pg.goto('file://' + DIST);
    await pg.waitForTimeout(300);
    const s = m => pg.evaluate(x => window.__OverlayCallback(x), m);
    await s({ type: 'InCombat', inACTCombat: false, inGameCombat: false });
    await s({ type: 'ChangePrimaryPlayer', charID: 0x10000001 });
    await s({ type: 'ChangeZone', zoneID: 1 });
    await s({ type: 'PartyChanged', party: [{ id: '10000001', job: 40, inParty: true }] });
    await pg.waitForTimeout(3200);
    await s({ type: 'InCombat', inACTCombat: true, inGameCombat: true });
    const t = await pg.evaluate(() => Date.now());
    await s({ type: 'LogLine', line: ['00', actTime(t + 3000), '0044', 'Boss', 'chat stamped 3 s ahead'] });
    const rw = await pg.evaluate(() => window.MitData.generic.knownRaidwide[0]);
    await s({ type: 'LogLine', line: ['20', actTime(t), '40000001', 'Boss', rw.toString(16).toUpperCase(), 'Big Raidwide', '40000001', 'Boss', '5.000', '0'] });
    await pg.waitForTimeout(200);
    const eta = await pg.evaluate(() => parseFloat((document.querySelector('#table .t-eta') || {}).textContent));
    Expect('castbar timing: a 5 s raidwide shows its full time (chat lines on another clock ignored)', eta >= 4.5, String(eta));
  }

  // ---- a pull right after the overlay loads (no combat state before it) is a normal pull ----
  const page4 = await browser.newPage({ viewport: { width: 480, height: 300 } });
  await page4.route(/^https?:/, r => r.abort());
  await page4.addInitScript(() => { window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { if (cb) setTimeout(() => cb('{}'), 0); } }; });
  await page4.goto('file://' + DIST);
  await page4.waitForTimeout(3300);
  await page4.evaluate(() => window.__OverlayCallback({ type: 'onInCombatChangedEvent', detail: { inACTCombat: true, inGameCombat: true } }));
  Expect('first combat event long after load: not mid-pull', !(await page4.evaluate(() => window.MitOverlay.engine.joinedMidPull)));
  const page5 = await browser.newPage({ viewport: { width: 480, height: 300 } });
  await page5.route(/^https?:/, r => r.abort());
  await page5.addInitScript(() => { window.OverlayPluginApi = { ready: true, callHandler(msg, cb) { if (cb) setTimeout(() => cb('{}'), 0); } }; });
  await page5.goto('file://' + DIST);
  await page5.waitForTimeout(300);
  await page5.evaluate(() => window.__OverlayCallback({ type: 'InCombat', inACTCombat: true, inGameCombat: true }));
  Expect('in combat already when the overlay loads: joined mid-pull', await page5.evaluate(() => window.MitOverlay.engine.joinedMidPull));

  // ---- settings saved in OverlayPlugin load even when the API comes late, and are not overwritten first ----
  const page6 = await browser.newPage({ viewport: { width: 480, height: 300 } });
  await page6.route(/^https?:/, r => r.abort());
  await page6.addInitScript(() => {
    window.__saved = [];
    setTimeout(() => {
      window.OverlayPluginApi = { ready: true, callHandler(msg, cb) {
        const m = JSON.parse(msg);
        if (m.call === 'saveData') window.__saved.push(m.data);
        const res = m.call === 'loadData' ? { data: { role: 'ot', lead: 8, savedAt: 5 } } : {};
        if (cb) setTimeout(() => cb(JSON.stringify(res)), 50);
      } };
    }, 900);
  });
  await page6.goto('file://' + DIST);
  await page6.waitForTimeout(1600);
  const st6 = await page6.evaluate(() => window.MitOverlay.settings());
  Expect('OverlayPlugin settings load when the API arrives late', st6.role === 'ot' && st6.lead === 8, JSON.stringify({ role: st6.role, lead: st6.lead }));

  // ---- Arrange: one overlay over the game window; drag the callout and the table, resize each ----
  const page7 = await browser.newPage({ viewport: { width: 1600, height: 900 } });
  const errors7 = [];
  page7.on('pageerror', e => errors7.push(String(e)));
  await page7.route(/^https?:/, r => r.abort());
  await page7.addInitScript(() => {
    window.__store = window.__store || {};
    try { Object.assign(window.__store, JSON.parse(sessionStorage.getItem('__store') || '{}')); } catch (e) { /* first load */ }
    window.OverlayPluginApi = { ready: true, callHandler(msg, cb) {
      const m = JSON.parse(msg);
      let res = {};
      if (m.call === 'loadData') res = { key: m.key, data: window.__store[m.key] };
      if (m.call === 'saveData') { window.__store[m.key] = m.data; sessionStorage.setItem('__store', JSON.stringify(window.__store)); }
      if (cb) setTimeout(() => cb(JSON.stringify(res)), 0);
    } };
  });
  await page7.goto('file://' + DIST);
  await page7.waitForTimeout(600);
  await page7.click('#gear');
  await page7.click('#s-arrange');
  await page7.waitForTimeout(250);
  const boxes = () => page7.evaluate(() => {
    const r = id => { const b = document.getElementById(id).getBoundingClientRect(); return { x: b.left, y: b.top, w: b.width, h: b.height }; };
    return { callout: r('callout-box'), table: r('side'), arranging: document.body.classList.contains('arranging'), bar: !document.getElementById('arrange-bar').hidden,
      sample: !!document.querySelector('#callout .c-me') && document.querySelectorAll('#table .t-row').length > 0, settings: document.getElementById('settings').hidden };
  });
  const b0 = await boxes();
  Expect('arrange: settings close, the bar and both boxes (with placeholders) show', b0.arranging && b0.bar && b0.sample && b0.settings, JSON.stringify(b0));
  // OverlayPlugin moves the whole (unlocked) overlay window on a drag that starts in a "drag" app-region; the
  // boxes being arranged must be "no-drag" so each moves on its own, and the rest stays "drag" as before.
  const regions = () => page7.evaluate(() => Object.fromEntries(['body', '#side', '#callout-box', '#settings', '#arrange-bar'].map(q =>
    [q, getComputedStyle(document.querySelector(q)).getPropertyValue('-webkit-app-region')])));
  const r7 = await regions();
  Expect('arrange: the boxes take the mouse even on an unlocked overlay (app-region no-drag), the page still drags it',
    r7.body === 'drag' && r7['#side'] === 'no-drag' && r7['#callout-box'] === 'no-drag' && r7['#arrange-bar'] === 'no-drag', JSON.stringify(r7));
  await page7.evaluate(() => document.dispatchEvent(new CustomEvent('onOverlayStateUpdate', { detail: { isLocked: false } })));
  Expect('arrange: says when the overlay is unlocked', /unlocked/.test(await page7.evaluate(() => document.getElementById('a-lock').textContent)));
  if (SHOTS) await page7.screenshot({ path: path.join(SHOTS, '9-arrange.png') });
  const drag = async (fx, fy, dx, dy) => { await page7.mouse.move(fx, fy); await page7.mouse.down(); await page7.mouse.move(fx + dx / 2, fy + dy / 2); await page7.mouse.move(fx + dx, fy + dy); await page7.mouse.up(); await page7.waitForTimeout(150); };
  // The callout: from the middle to the lower right.
  await drag(b0.callout.x + b0.callout.w / 2, b0.callout.y + b0.callout.h / 2, 400, 250);
  // The table: from the left side to the top middle (it was docked at its side until now).
  await drag(b0.table.x + 60, b0.table.y + 40, 500, -150);
  const b1 = await boxes();
  Expect('arrange: the callout moved on its own', Math.abs(b1.callout.x - b0.callout.x - 400) < 3 && Math.abs(b1.callout.y - b0.callout.y - 250) < 3, JSON.stringify([b0.callout, b1.callout]));
  Expect('arrange: the table moved on its own', Math.abs(b1.table.x - b0.table.x - 500) < 3 && Math.abs(b1.table.y - b0.table.y + 150) < 3, JSON.stringify([b0.table, b1.table]));
  // Resize each with its corner square.
  const grip = async id => page7.evaluate(i => { const g = document.querySelector(`#${i} .grip`).getBoundingClientRect(); return { x: g.left + g.width / 2, y: g.top + g.height / 2 }; }, id);
  let g = await grip('callout-box');
  await drag(g.x, g.y, 120, 0);
  g = await grip('side');
  await drag(g.x, g.y, -100, 0);
  const st7 = await page7.evaluate(() => window.MitOverlay.settings());
  const b2 = await boxes();
  Expect('arrange: the callout corner makes it bigger', st7.calloutScale > 1.2 && b2.callout.w > b1.callout.w * 1.2, JSON.stringify({ scale: st7.calloutScale, w: [b1.callout.w, b2.callout.w] }));
  Expect('arrange: the table corner makes it smaller', st7.tableScale < 0.85 && b2.table.w < b1.table.w * 0.85, JSON.stringify({ scale: st7.tableScale, w: [b1.table.w, b2.table.w] }));
  Expect('arrange: the table stays where it was put while it is resized', Math.abs(b2.table.x - b1.table.x) < 3 && Math.abs(b2.table.y - b1.table.y) < 3, JSON.stringify([b1.table, b2.table]));
  await page7.click('#a-done');
  await page7.waitForTimeout(500);
  const b3 = await boxes();
  const r8 = await regions();
  Expect('arrange: after Done the whole page drags the overlay again (settings excepted)', r8.body === 'drag' && r8['#side'] === 'drag' && r8['#callout-box'] === 'drag' && r8['#settings'] === 'no-drag', JSON.stringify(r8));
  Expect('arrange: Done ends it and the placeholders go', !b3.arranging && !b3.bar && !(await page7.evaluate(() => document.getElementById('callout').classList.contains('show') || document.querySelectorAll('#table .t-row').length > 0)), JSON.stringify(b3));
  if (SHOTS) await page7.screenshot({ path: path.join(SHOTS, '10-arranged.png') });
  // The places and sizes are kept (OverlayPlugin's storage) across a reload.
  await page7.reload();
  await page7.waitForTimeout(800);
  const st8 = await page7.evaluate(() => window.MitOverlay.settings());
  Expect('arrange: places and sizes survive a reload', Math.abs(st8.calloutX - st7.calloutX) < 0.01 && Math.abs(st8.calloutY - st7.calloutY) < 0.01 && st8.tableX !== null &&
    Math.abs(st8.tableX - st7.tableX) < 0.01 && Math.abs(st8.calloutScale - st7.calloutScale) < 0.01 && Math.abs(st8.tableScale - st7.tableScale) < 0.01, JSON.stringify([st7, st8].map(s => [s.calloutX, s.calloutY, s.calloutScale, s.tableX, s.tableY, s.tableScale])));
  // Picking a table side docks it at that side again.
  await page7.click('#gear');
  const pick7 = async (id, text) => { await page7.click(`#${id} + .pick .pick-btn`); await page7.click(`#${id} + .pick .pick-opt:text-is("${text}")`); };
  await pick7('s-side', 'Right');
  await page7.click('#s-close');
  await page7.waitForTimeout(200);
  const b4 = await boxes();
  const st9 = await page7.evaluate(() => window.MitOverlay.settings());
  Expect('arrange: a table side puts the table back at that side', st9.tableX === null && st9.tableSide === 'right' && b4.table.x + b4.table.w > 1600 - 40, JSON.stringify({ x: st9.tableX, side: st9.tableSide, box: b4.table }));
  Expect('no page errors while arranging', errors7.length === 0, errors7.join(' | '));

  await browser.close();
  console.log(fails === 0 ? 'ALL PASS' : `${fails} FAILURES`);
  process.exit(fails ? 1 : 0);
})().catch(e => { console.error(e); process.exit(1); });
