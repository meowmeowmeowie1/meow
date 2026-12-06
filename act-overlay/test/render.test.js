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
  await page.goto('file://' + DIST);
  await page.waitForFunction(() => window.__sent.some(m => m.call === 'subscribe'), null, { timeout: 5000 });
  const subscribed = await page.evaluate(() => window.__sent.find(m => m.call === 'subscribe').events);
  Expect('subscribes to the ACT events it needs', ['LogLine', 'ChangeZone', 'ChangePrimaryPlayer', 'PartyChanged', 'onPlayerChangedEvent', 'onInCombatChangedEvent'].every(e => subscribed.includes(e)), subscribed.join(','));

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
  await page2.selectOption('#s-job', 'SGE');
  await page2.click('#s-demo');
  await page2.click('#s-close');
  await page2.waitForTimeout(2500);
  const demoRows = await page2.evaluate(() => [...document.querySelectorAll('#rows .row .name')].map(n => n.textContent));
  Expect('demo shows plan rows', demoRows.length > 0, demoRows.join(', '));
  if (SHOTS) await page2.screenshot({ path: path.join(SHOTS, '6-demo.png') });
  Expect('no page errors in the plain browser', errors2.length === 0, errors2.join(' | '));

  await browser.close();
  console.log(fails === 0 ? 'ALL PASS' : `${fails} FAILURES`);
  process.exit(fails ? 1 : 0);
})().catch(e => { console.error(e); process.exit(1); });
