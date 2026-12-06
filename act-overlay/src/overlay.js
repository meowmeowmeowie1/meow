// MyTweak mitigation overlay: ACT events -> engine -> what to press. Settings live in the overlay
// (OverlayPlugin's saveData, with localStorage as a fallback) and can be imported from the plugin.
(function () {
  'use strict';
  const data = window.MitData;
  const { Engine, key: actionKey } = window.MitEngine;
  const api = window.OverlayApi;
  const STORE = 'mytweak-mit-overlay';

  const DEFAULTS = {
    lead: 5, ahead: 30, maxRows: 4, role: 'both', jobOverride: '', generic: true,
    icons: true, labels: true, scale: 1, speak: false, hideIdle: false, notes: false,
    choices: {}, disabled: {}, overrides: {},
  };
  // ClassJob ids (the game's ClassJob sheet) -> abbreviation
  const JOB_BY_ID = ['ADV', 'GLA', 'PGL', 'MRD', 'LNC', 'ARC', 'CNJ', 'THM', 'CRP', 'BSM', 'ARM', 'GSM', 'LTW', 'WVR',
    'ALC', 'CUL', 'MIN', 'BTN', 'FSH', 'PLD', 'MNK', 'WAR', 'DRG', 'BRD', 'WHM', 'BLM', 'ACN', 'SMN', 'SCH', 'ROG', 'NIN',
    'MCH', 'DRK', 'AST', 'SAM', 'RDM', 'BLU', 'GNB', 'DNC', 'RPR', 'SGE', 'VPR', 'PCT'];
  // A base class plays its job's plan rows (a GLA in a party is a tank).
  const CLASS_TO_JOB = { GLA: 'PLD', PGL: 'MNK', MRD: 'WAR', LNC: 'DRG', ARC: 'BRD', CNJ: 'WHM', THM: 'BLM', ACN: 'SMN', ROG: 'NIN' };
  const JOB_NAMES = { PALADIN: 'PLD', WARRIOR: 'WAR', DARKKNIGHT: 'DRK', GUNBREAKER: 'GNB', WHITEMAGE: 'WHM', SCHOLAR: 'SCH',
    ASTROLOGIAN: 'AST', SAGE: 'SGE', MONK: 'MNK', DRAGOON: 'DRG', NINJA: 'NIN', SAMURAI: 'SAM', REAPER: 'RPR', VIPER: 'VPR',
    BARD: 'BRD', MACHINIST: 'MCH', DANCER: 'DNC', BLACKMAGE: 'BLM', SUMMONER: 'SMN', REDMAGE: 'RDM', PICTOMANCER: 'PCT' };
  const PLAN_JOBS = ['PLD', 'WAR', 'DRK', 'GNB', 'WHM', 'SCH', 'AST', 'SGE', 'MNK', 'DRG', 'NIN', 'SAM', 'RPR', 'VPR',
    'BRD', 'MCH', 'DNC', 'BLM', 'SMN', 'RDM', 'PCT'];
  const ULTIMATES = [[733, 'UCoB'], [777, 'UWU'], [887, 'TEA'], [968, 'DSR'], [1122, 'TOP'], [1238, 'FRU'], [1363, 'UMAD']];

  const toJob = v => {
    if (typeof v === 'number') return JOB_BY_ID[v] || '';
    const s = String(v || '').toUpperCase().replace(/[^A-Z]/g, '');
    if (/^\d+$/.test(String(v || ''))) return JOB_BY_ID[+v] || '';
    return JOB_NAMES[s] || (s.length === 3 ? s : '');
  };
  const planJob = j => CLASS_TO_JOB[j] || j;
  const hexId = n => (typeof n === 'number' ? n.toString(16) : String(n || '')).toUpperCase();
  const esc = s => String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const clamp = (v, lo, hi, dflt) => { v = Number(v); return Number.isFinite(v) ? Math.min(hi, Math.max(lo, v)) : dflt; };

  // ---- settings ------------------------------------------------------------------------------
  let settings = Object.assign({}, DEFAULTS);
  function sanitize(s) {
    const out = Object.assign({}, DEFAULTS);
    if (!s || typeof s !== 'object') return out;
    out.lead = clamp(s.lead, 1, 15, DEFAULTS.lead);
    out.ahead = clamp(s.ahead, 5, 90, DEFAULTS.ahead);
    out.maxRows = Math.round(clamp(s.maxRows, 1, 10, DEFAULTS.maxRows));
    out.scale = clamp(s.scale, 0.5, 2.5, DEFAULTS.scale);
    out.role = ['both', 'mt', 'ot'].includes(s.role) ? s.role : 'both';
    out.jobOverride = PLAN_JOBS.includes(s.jobOverride) ? s.jobOverride : '';
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes']) if (typeof s[b] === 'boolean') out[b] = s[b];
    const obj = v => (v && typeof v === 'object' && !Array.isArray(v) ? v : {});
    out.choices = {};
    for (const [k, v] of Object.entries(obj(s.choices))) if (typeof v === 'string' && v) out.choices[k] = v;
    out.disabled = {};
    for (const [k, v] of Object.entries(obj(s.disabled))) if (Array.isArray(v)) out.disabled[k] = v.filter(x => typeof x === 'string');
    out.overrides = {};
    for (const [plan, rows] of Object.entries(obj(s.overrides))) {
      const r = {};
      for (const [row, jobs] of Object.entries(obj(rows))) {
        const j = {};
        for (const [job, names] of Object.entries(obj(jobs))) if (Array.isArray(names)) j[job.toUpperCase()] = names.filter(n => typeof n === 'string');
        if (Object.keys(j).length) r[row] = j;
      }
      if (Object.keys(r).length) out.overrides[plan] = r;
    }
    return out;
  }
  function loadLocal() {
    try { const raw = window.localStorage.getItem(STORE); return raw ? JSON.parse(raw) : null; } catch (e) { return null; }
  }
  let saveTimer = 0;
  function save() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      const json = JSON.stringify(settings);
      try { window.localStorage.setItem(STORE, json); } catch (e) { /* private mode */ }
      if (api.mode === 'act' || api.mode === 'websocket') api.call({ call: 'saveData', key: STORE, data: settings });
    }, 300);
  }
  function apply(next) {
    settings = sanitize(next);
    engine.settings = settings;
    document.documentElement.style.setProperty('--scale', settings.scale);
    document.body.classList.toggle('no-icons', !settings.icons);
    document.body.classList.toggle('no-labels', !settings.labels && settings.icons);
  }

  // ---- engine and ACT events ------------------------------------------------------------------
  const engine = new Engine(data, settings);
  const castNames = new Map(); // enemy ability id -> name, from the log lines (generic rows)
  let combatKnown = false;
  let partyList = [];
  let demo = null;

  // Log line times are this PC's clock; the smallest recent delay is the delivery lag baseline.
  const delays = [];
  function eventTime(stamp) {
    const now = Date.now();
    const m = /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d{1,3})\d*)?(.*)$/.exec(stamp || '');
    if (!m) return now;
    const t = Date.parse(`${m[1]}.${(m[2] || '0').padEnd(3, '0')}${m[3]}`);
    if (!Number.isFinite(t)) return now;
    delays.push(now - t);
    if (delays.length > 64) delays.shift();
    const base = Math.min(...delays);
    return Math.min(now, t + base);
  }

  function onLogLine(line, now) {
    switch (line[0]) {
      case '20': { // StartsCasting: 20|time|sourceId|source|abilityId|ability|targetId|target|castTime|...
        const id = parseInt(line[4], 16);
        if (!Number.isFinite(id)) return;
        if (line[5]) castNames.set(id, line[5]);
        engine.onStartsCasting(line[2] || '', id, line[6] || '', parseFloat(line[8]) || 0, now);
        break;
      }
      case '21': case '22': { // ActionEffect / AOEActionEffect: 21|time|sourceId|source|abilityId|ability|targetId|target|...
        const id = parseInt(line[4], 16);
        if (Number.isFinite(id)) engine.onAbility(line[2] || '', id, now, line[6] || '', line[5] || '');
        break;
      }
      case '23': { // NetworkCancelAbility: 23|time|sourceId|source|abilityId|ability|reason
        const id = parseInt(line[4], 16);
        if (Number.isFinite(id)) engine.onCancel(line[2] || '', id);
        break;
      }
      case '02': // ChangePrimaryPlayer: 02|time|id|name
        if (line[2]) engine.setPlayer(line[2], '');
        break;
      case '03': // AddCombatant: 03|time|id|name|job(hex)|...: the player's job when no other event gave it
        if (line[2] && hexId(line[2]) === engine.playerId && !engine.playerJob) engine.setPlayer('', planJob(JOB_BY_ID[parseInt(line[4], 16)] || ''));
        break;
      case '260': // InCombat: 260|time|inACTCombat|inGameCombat|...
        setCombat(line[3] === '1');
        break;
      default:
    }
  }

  function setCombat(inCombat) {
    if (!combatKnown) {
      combatKnown = true;
      if (inCombat) engine.joinedMidPull = true; // started during a pull: which occurrence comes next is unknown
    }
    if (inCombat !== engine.inCombat) engine.setCombat(inCombat);
  }

  function setParty(party) {
    partyList = (party || []).filter(m => m && m.inParty !== false && m.id)
      .map(m => ({ id: hexId(m.id), job: planJob(toJob(m.job)), name: m.name || '' }));
    engine.setParty(partyList);
  }

  api.on('LogLine', e => { if (!demo && Array.isArray(e.line)) onLogLine(e.line, eventTime(e.line[1])); });
  api.on('ChangeZone', e => { if (!demo) engine.setZone(Number(e.zoneID) || 0); });
  api.on('ChangePrimaryPlayer', e => { if (!demo && e.charID) engine.setPlayer(hexId(Number(e.charID)), ''); });
  api.on('PartyChanged', e => { if (!demo) setParty(e.party); });
  api.on('onPlayerChangedEvent', e => {
    const d = e.detail || {};
    if (demo) return;
    if (d.id) engine.setPlayer(hexId(Number(d.id)), planJob(toJob(d.job)));
    else if (d.job) engine.setPlayer('', planJob(toJob(d.job)));
  });
  api.on('onInCombatChangedEvent', e => { if (!demo && e.detail) setCombat(!!e.detail.inGameCombat); });

  // ---- rendering --------------------------------------------------------------------------------
  const $ = id => document.getElementById(id);
  const rowsEl = $('rows');
  const statusEl = $('status');
  const rowEls = new Map(); // row key -> element
  const spoken = new Set();

  // Icons: the game icon id -> image URLs to try in order; a host that failed is skipped afterwards.
  const ICON_HOSTS = [
    (f, i) => `https://v2.xivapi.com/api/asset?path=ui/icon/${f}/${i}_hr1.tex&format=png`,
    (f, i) => `https://xivapi.com/i/${f}/${i}.png`,
  ];
  const deadHosts = new Set();
  function setIcon(img, icon) {
    const f = String(Math.floor(icon / 1000) * 1000).padStart(6, '0');
    const i = String(icon).padStart(6, '0');
    const urls = ICON_HOSTS.map((h, n) => [n, h(f, i)]).filter(([n]) => !deadHosts.has(n));
    const next = () => {
      const u = urls.shift();
      if (!u) { img.remove(); return; }
      img.onerror = () => { if (!img.dataset.ok) deadHosts.add(u[0]); next(); };
      img.onload = () => { img.dataset.ok = '1'; img.parentElement && img.parentElement.classList.add('has-icon'); };
      img.src = u[1];
    };
    next();
  }

  function etaText(eta) {
    if (eta <= 0.05) return 'now';
    return eta < 10 ? eta.toFixed(1) : String(Math.round(eta));
  }

  function actionEl(a) {
    const el = document.createElement('div');
    el.className = 'act';
    el.innerHTML = `<div class="icon"><span class="abbr">${esc(abbr(a.label))}</span></div><div class="lbl">${esc(a.label)}</div><div class="badge"></div>`;
    if (a.icon) {
      const img = document.createElement('img');
      img.alt = '';
      el.firstChild.appendChild(img);
      setIcon(img, a.icon);
    }
    el.dataset.key = a.key;
    return el;
  }
  const abbr = label => label.split(/[\s-]+/).filter(Boolean).map(w => w[0]).join('').slice(0, 3).toUpperCase();

  function updateActions(container, actions, due) {
    const keys = actions.map(a => a.key).join('|');
    if (container.dataset.keys !== keys) {
      container.textContent = '';
      for (const a of actions) container.appendChild(actionEl(a));
      container.dataset.keys = keys;
    }
    actions.forEach((a, n) => {
      const el = container.children[n];
      const waiting = a.wait > 0.05;
      el.className = `act ${a.state}${due && a.state === 'ready' && !waiting ? ' press' : ''}${el.classList.contains('has-icon') ? ' has-icon' : ''}`;
      const badge = a.state === 'used' ? '✓' : a.state === 'cd' ? `${Math.ceil(a.cd)}s` : waiting ? `in ${Math.ceil(a.wait)}` : '';
      const b = el.lastChild;
      if (b.textContent !== badge) b.textContent = badge;
    });
  }

  function rowView(r) {
    const e = r.entry;
    const bits = [];
    if (e.phase) bits.push(e.phase);
    if (e.role !== 'ANY') bits.push(e.role);
    if (e.target === 'cotank') bits.push('on co-tank');
    else if (e.target === 'mt' || e.target === 'ot') bits.push('on ' + e.target.toUpperCase());
    return { key: r.key, name: e.name || e.id, sub: bits.join(' · '), note: e.note || '', eta: r.eta, due: r.due, actions: r.actions };
  }
  function genericView(g) {
    const name = g.kind === 'raidwide' ? 'Raidwide' : 'Tankbuster on you';
    return { key: `g:${g.kind}:${g.id}`, name, sub: castNames.get(g.id) || '', note: '', eta: g.eta, due: g.due, actions: g.actions };
  }

  let cur = engine; // the engine shown: the real one, or the demo's
  function render(now) {
    const out = cur.tick(now);
    const views = out.rows.map(rowView).concat(out.generic.map(genericView))
      .filter(v => v.eta <= settings.ahead && v.actions.length)
      .slice(0, settings.maxRows);

    // status line
    const job = out.job || '?';
    const zone = ULTIMATES.find(u => u[0] === cur.zone);
    let status;
    if (demo) status = `Demo: ${demo.label}`;
    else if (api.mode === 'browser') status = 'Not in ACT: open settings for the demo';
    else if (api.mode === 'waiting') status = 'Connecting to ACT…';
    else if (!out.job) status = 'Waiting for your job…';
    else if (out.plan) status = `${zone ? zone[1] : 'Plan'} · ${job} · ${out.plan.name}${cur.joinedMidPull ? ' (joined mid-pull)' : ''}`;
    else if (zone) status = `${zone[1]} · ${job} · no plan has rows for ${job}`;
    else status = settings.generic ? `${job} · castbar suggestions` : `${job} · outside the ultimates (castbar suggestions off)`;
    if (statusEl.textContent !== status) statusEl.textContent = status;
    document.body.classList.toggle('idle', views.length === 0);
    document.body.classList.toggle('hide-idle', settings.hideIdle);

    const keep = new Set(views.map(v => v.key));
    for (const [k, el] of rowEls) if (!keep.has(k)) { el.remove(); rowEls.delete(k); }
    views.forEach((v, n) => {
      let el = rowEls.get(v.key);
      if (!el) {
        el = document.createElement('div');
        el.className = 'row';
        el.innerHTML = '<div class="eta"></div><div class="what"><div class="name"></div><div class="sub"></div><div class="note"></div></div><div class="acts"></div>';
        rowEls.set(v.key, el);
      }
      if (rowsEl.children[n] !== el) rowsEl.insertBefore(el, rowsEl.children[n] || null);
      el.classList.toggle('due', v.due);
      el.classList.toggle('done', v.actions.every(a => a.state !== 'ready'));
      const [etaEl, whatEl, actsEl] = el.children;
      const t = etaText(v.eta);
      if (etaEl.textContent !== t) etaEl.textContent = t;
      if (whatEl.children[0].textContent !== v.name) whatEl.children[0].textContent = v.name;
      if (whatEl.children[1].textContent !== v.sub) whatEl.children[1].textContent = v.sub;
      const note = settings.notes && v.due ? v.note : '';
      if (whatEl.children[2].textContent !== note) whatEl.children[2].textContent = note;
      if (v.note && el.title !== v.note) el.title = v.note;
      updateActions(actsEl, v.actions, v.due);

      if (v.due && settings.speak && !spoken.has(v.key)) {
        spoken.add(v.key);
        const ready = v.actions.filter(a => a.state === 'ready').map(a => a.label);
        if (ready.length) speak(ready.join(' and '));
      }
    });
    if (spoken.size > 200) spoken.clear();
  }

  function speak(text) {
    if (api.mode === 'act' || api.mode === 'websocket') api.call({ call: 'say', text });
    else if (window.speechSynthesis) try { window.speechSynthesis.speak(new SpeechSynthesisUtterance(text)); } catch (e) { /* no voice */ }
  }

  // ---- demo: a scripted pull through the real engine ----------------------------------------------
  function startDemo() {
    const job = settings.jobOverride || engine.playerJob || 'WAR';
    const zone = Number($('s-fight').value) || 968;
    const plan = engine.resolvePlan(job, zone);
    const steps = [];
    const boss = '40000001';
    const me = '10000001';
    if (plan) {
      // Up to five castbar rows of this job's plan, one every 9 s, each castbar 5 s long.
      const seen = new Set();
      for (const e of plan.entries) {
        if (steps.length >= 5) break;
        if (!(engine.effectiveActions(plan, e)[job] || []).length) continue;
        if (e.after || e.phaseAfter.length || e.hit > 1 || e.occurrence > 1 || !e.cast.length) continue;
        const id = e.cast[0];
        if (seen.has(id)) continue;
        seen.add(id);
        steps.push(id);
      }
    }
    const generic = !steps.length;
    const rw = data.generic.knownRaidwide[0] || 1;
    const sim = new Engine(data, Object.assign({}, settings, { generic: true }));
    sim.setZone(generic ? 1 : zone);
    sim.setPlayer(me, job);
    sim.setParty([{ id: me, job }]);
    sim.setCombat(true);
    const t0 = Date.now() + 1000;
    const script = [];
    (generic ? [rw, rw] : steps).forEach((id, n) => {
      const start = t0 + n * 9000;
      script.push([start, s => s.onStartsCasting(boss, id, n % 2 ? boss : me, 5, start)]);
      script.push([start + 5000, s => s.onAbility(boss, id, start + 5000, me, '')]);
    });
    const endAt = t0 + Math.max(1, script.length / 2) * 9000 + 4000;
    demo = { label: generic ? `castbar suggestions as ${job}` : `${plan.name} as ${job}`, sim, script, endAt };
    cur = sim;
  }
  function stopDemo() { demo = null; cur = engine; }

  // ---- settings panel ------------------------------------------------------------------------------
  const panel = $('settings');
  function fill(sel, options, value) {
    sel.innerHTML = options.map(([v, label, disabled]) => `<option value="${esc(v)}"${disabled ? ' disabled' : ''}>${esc(label)}</option>`).join('');
    sel.value = value;
  }
  function panelJob() { return $('s-job').value || engine.job || 'WAR'; }

  function refreshPanel() {
    const detected = engine.playerJob ? `Automatic (now ${engine.playerJob})` : 'Automatic (from the game)';
    fill($('s-job'), [['', detected]].concat(PLAN_JOBS.map(j => [j, j])), settings.jobOverride);
    fill($('s-role'), [['both', 'Automatic (castbar target, else the boss\'s first auto-attack)'], ['mt', 'I am MT'], ['ot', 'I am OT']], settings.role);
    $('s-lead').value = settings.lead;
    $('s-ahead').value = settings.ahead;
    $('s-rows').value = settings.maxRows;
    $('s-scale').value = settings.scale;
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes']) $('s-' + b).checked = settings[b];
    const here = ULTIMATES.find(u => u[0] === engine.zone);
    if (!$('s-fight').options.length) fill($('s-fight'), ULTIMATES.map(([t, n]) => [t, n]), here ? here[0] : 968);
    else if (here && !panel.dataset.fightPicked) $('s-fight').value = here[0];
    refreshPlans();
  }

  function refreshPlans() {
    const zone = Number($('s-fight').value);
    const job = settings.jobOverride || engine.job || 'WAR';
    $('s-planjob').textContent = job;
    const plans = engine.plansIn(zone);
    const chosen = settings.choices[`${zone}/${job}`] || '';
    const opts = [['', 'Automatic (best match for your job and party)']]
      .concat(plans.map(p => [p.name, engine.canPick(p, job) ? p.name : `${p.name} (no rows for ${job})`, !engine.canPick(p, job)]));
    fill($('s-plan'), opts, plans.some(p => p.name === chosen) ? chosen : '');
    const plan = engine.resolvePlan(job, zone);
    const list = $('s-hits');
    if (!plan) { list.innerHTML = `<div class="hint">No plan for ${esc(job)} in this fight.</div>`; return; }
    const html = [];
    let phase = null;
    for (const e of plan.entries) {
      const acts = engine.effectiveActions(plan, e)[job];
      if (!acts || !acts.length) continue;
      if (e.phase !== phase) { phase = e.phase; html.push(`<div class="phase">${esc(phase || 'Rows')}</div>`); }
      const on = engine.isEnabled(plan, e);
      const who = e.role !== 'ANY' ? ` <span class="role">${esc(e.role)}</span>` : '';
      const labels = acts.map(n => (data.actions[actionKey(n)] || {}).label || n).join(', ');
      html.push(`<label class="hit${e.canFire ? '' : ' nofire'}" title="${esc(e.note)}"><input type="checkbox" data-plan="${esc(plan.name)}" data-id="${esc(e.id)}" data-default="${e.enabled !== false}"${on ? ' checked' : ''}>` +
        `<span class="t">${esc(e.time)}</span> <span class="n">${esc(e.name || e.id)}</span>${who} <span class="a">${esc(labels)}</span></label>`);
    }
    list.innerHTML = `<div class="hint">${esc(plan.name)}${plan.source ? ` · <span class="src">${esc(plan.source.split(' ')[0])}</span>` : ''}</div>` + html.join('');
  }

  function bindPanel() {
    $('gear').onclick = () => { panel.hidden = !panel.hidden; if (!panel.hidden) refreshPanel(); };
    $('s-close').onclick = () => { panel.hidden = true; };
    const num = (id, k) => { $(id).onchange = () => { settings[k] = Number($(id).value); apply(settings); save(); }; };
    num('s-lead', 'lead'); num('s-ahead', 'ahead'); num('s-rows', 'maxRows');
    $('s-scale').oninput = () => { settings.scale = Number($('s-scale').value); apply(settings); save(); };
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes']) $('s-' + b).onchange = () => { settings[b] = $('s-' + b).checked; apply(settings); save(); };
    $('s-job').onchange = () => { settings.jobOverride = $('s-job').value; apply(settings); save(); refreshPlans(); };
    $('s-role').onchange = () => { settings.role = $('s-role').value; apply(settings); save(); };
    $('s-fight').onchange = () => { panel.dataset.fightPicked = '1'; refreshPlans(); };
    $('s-plan').onchange = () => {
      const k = `${$('s-fight').value}/${settings.jobOverride || engine.job || 'WAR'}`;
      if ($('s-plan').value) settings.choices[k] = $('s-plan').value; else delete settings.choices[k];
      apply(settings); save(); refreshPlans();
    };
    $('s-hits').onchange = ev => {
      const box = ev.target;
      if (!box || !box.dataset || !box.dataset.id) return;
      const plan = box.dataset.plan, id = box.dataset.id, byDefault = box.dataset.default === 'true';
      const list = new Set(settings.disabled[plan] || []);
      list.delete(id); list.delete('+' + id);
      if (byDefault && !box.checked) list.add(id);
      if (!byDefault && box.checked) list.add('+' + id);
      if (list.size) settings.disabled[plan] = [...list]; else delete settings.disabled[plan];
      apply(settings); save();
    };
    $('s-allon').onclick = () => setAllHits(true);
    $('s-alloff').onclick = () => setAllHits(false);
    $('s-import').onclick = () => {
      const msg = $('s-import-msg');
      let parsed;
      try { parsed = JSON.parse($('s-import-text').value); } catch (e) { msg.textContent = 'That is not the text the plugin copies (not JSON).'; return; }
      if (!parsed || parsed.mytweakOverlay !== 1) { msg.textContent = 'Paste the text from MyTweak: Mitigation page, "Copy my settings for the ACT overlay".'; return; }
      const next = Object.assign({}, settings, {
        choices: parsed.choices || {}, disabled: parsed.disabled || {}, overrides: parsed.overrides || {},
      });
      if (['both', 'mt', 'ot'].includes(parsed.role)) next.role = parsed.role;
      if (Number.isFinite(parsed.lead)) next.lead = parsed.lead;
      apply(next); save(); refreshPanel();
      const n = Object.keys(settings.disabled).length + Object.keys(settings.overrides).length + Object.keys(settings.choices).length;
      msg.textContent = `Imported (${n} plan settings).`;
      $('s-import-text').value = '';
    };
    $('s-demo').onclick = () => { if (demo) stopDemo(); else startDemo(); $('s-demo').textContent = demo ? 'Stop the demo' : 'Play a demo'; };
    $('s-reset').onclick = () => {
      if (!window.confirm('Reset every overlay setting, hit toggle and plan choice?')) return;
      apply({}); save(); refreshPanel();
    };
  }
  function setAllHits(on) {
    const plan = engine.resolvePlan(settings.jobOverride || engine.job || 'WAR', Number($('s-fight').value));
    if (!plan) return;
    const job = settings.jobOverride || engine.job || 'WAR';
    const list = new Set(settings.disabled[plan.name] || []);
    for (const e of plan.entries) {
      if (!(engine.effectiveActions(plan, e)[job] || []).length) continue;
      list.delete(e.id); list.delete('+' + e.id);
      if (on && e.enabled === false) list.add('+' + e.id);
      if (!on && e.enabled !== false) list.add(e.id);
    }
    if (list.size) settings.disabled[plan.name] = [...list]; else delete settings.disabled[plan.name];
    apply(settings); save(); refreshPlans();
  }

  // ---- start ---------------------------------------------------------------------------------------
  apply(Object.assign({}, DEFAULTS, loadLocal() || {}));
  bindPanel();
  api.start();
  // OverlayPlugin's own storage survives ACT restarts even where the browser cache does not.
  setTimeout(() => {
    if (api.mode !== 'act' && api.mode !== 'websocket') return;
    api.call({ call: 'loadData', key: STORE }).then(res => {
      if (res && res.data && typeof res.data === 'object') { apply(Object.assign({}, settings, res.data)); if (!panel.hidden) refreshPanel(); }
    });
  }, 500);

  window.setInterval(() => {
    const now = Date.now();
    if (demo) {
      while (demo.script.length && demo.script[0][0] <= now) demo.script.shift()[1](demo.sim);
      if (now > demo.endAt) { stopDemo(); $('s-demo').textContent = 'Play a demo'; }
    }
    try { render(now); } catch (e) { console.error(e); }
  }, 100);

  // Tests drive the overlay through this.
  window.MitOverlay = { engine, settings: () => settings, apply, onLogLine, setParty, setCombat, render: () => render(Date.now()) };
})();
