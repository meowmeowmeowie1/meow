// MyTweak mitigation overlay: ACT events -> engine -> what to press. Settings live in the overlay
// (OverlayPlugin's saveData, with localStorage as a fallback), are shared between overlays showing this
// page (OverlayPlugin broadcast), and can be imported from the plugin.
//
// Views (settings "Layout", or ?view=... in the overlay URL to pin one per overlay):
//   split    the callout in the middle and the table at the side (one overlay over the whole game window);
//            "Arrange" places and sizes each of the two anywhere in it
//   callout  only the callout: your mitigation in big bold text when it is time, your co-healer's / co-tank's under it
//   table    only the table: time left, cast name, mitigation needed (yours, theirs in small type)
//   list     the classic rows with icons
//   party    only the party panel: everyone's party mitigation, active / ready / on cooldown
(function () {
  'use strict';
  const data = window.MitData;
  const { Engine, key: actionKey, isTank, isHealer } = window.MitEngine;
  const api = window.OverlayApi;
  const STORE = 'mytweak-mit-overlay';
  const CHANNEL = 'mytweak-mits';
  const INSTANCE = Math.random().toString(36).slice(2);
  const VIEWS = ['split', 'callout', 'table', 'list', 'party'];
  const LAYOUTS = ['split', 'callout', 'table', 'list'];
  const params = new URLSearchParams(location.search);
  const urlView = VIEWS.includes(params.get('view')) ? params.get('view') : null;

  const DEFAULTS = {
    layout: 'split', tableSide: 'left', calloutX: 50, calloutY: 30, calloutScale: 1, tableAhead: 60, tableRows: 8,
    tableX: null, tableY: null, tableScale: 1, // tableX/Y: placed with Arrange (% of the window), null = at its side
    partner: 'auto', partnerInTable: true, partyPanel: true, calloutWhat: false,
    lead: 5, ahead: 30, maxRows: 4, role: 'both', jobOverride: '', generic: true,
    icons: true, labels: true, scale: 1, speak: false, hideIdle: false, notes: false,
    choices: {}, partnerChoices: {}, disabled: {}, overrides: {}, savedAt: 0,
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
  const FIGHTS = [[733, 'UCoB'], [777, 'UWU'], [887, 'TEA'], [968, 'DSR'], [1122, 'TOP'], [1238, 'FRU'], [1363, 'UMAD'],
    [1321, 'M9S'], [1323, 'M10S'], [1325, 'M11S'], [1327, 'M12S']];

  const toJob = v => {
    if (typeof v === 'number') return JOB_BY_ID[v] || '';
    if (/^\d+$/.test(String(v || ''))) return JOB_BY_ID[+v] || '';
    const s = String(v || '').toUpperCase().replace(/[^A-Z]/g, '');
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
    out.layout = LAYOUTS.includes(s.layout) ? s.layout : DEFAULTS.layout;
    out.tableSide = s.tableSide === 'right' ? 'right' : 'left';
    out.calloutX = clamp(s.calloutX, 5, 95, DEFAULTS.calloutX);
    out.calloutY = clamp(s.calloutY, 0, 95, DEFAULTS.calloutY);
    out.calloutScale = clamp(s.calloutScale, 0.5, 3, DEFAULTS.calloutScale);
    const placed = v => (v === null || v === undefined || v === '' ? null : clamp(v, 0, 95, null));
    out.tableX = placed(s.tableX);
    out.tableY = placed(s.tableY);
    if (out.tableX === null || out.tableY === null) out.tableX = out.tableY = null;
    out.tableScale = clamp(s.tableScale, 0.5, 2.5, DEFAULTS.tableScale);
    out.tableAhead = clamp(s.tableAhead, 10, 120, DEFAULTS.tableAhead);
    out.tableRows = Math.round(clamp(s.tableRows, 1, 20, DEFAULTS.tableRows));
    out.partner = s.partner === 'off' || PLAN_JOBS.includes(s.partner) ? s.partner : 'auto';
    out.lead = clamp(s.lead, 1, 15, DEFAULTS.lead);
    out.ahead = clamp(s.ahead, 5, 90, DEFAULTS.ahead);
    out.maxRows = Math.round(clamp(s.maxRows, 1, 10, DEFAULTS.maxRows));
    out.scale = clamp(s.scale, 0.5, 2.5, DEFAULTS.scale);
    out.role = ['both', 'mt', 'ot'].includes(s.role) ? s.role : 'both';
    out.jobOverride = PLAN_JOBS.includes(s.jobOverride) ? s.jobOverride : '';
    out.savedAt = clamp(s.savedAt, 0, 1e15, 0);
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes', 'partnerInTable', 'partyPanel', 'calloutWhat']) if (typeof s[b] === 'boolean') out[b] = s[b];
    const obj = v => (v && typeof v === 'object' && !Array.isArray(v) ? v : {});
    out.choices = {};
    for (const [k, v] of Object.entries(obj(s.choices))) if (typeof v === 'string' && v) out.choices[k] = v;
    out.partnerChoices = {};
    for (const [k, v] of Object.entries(obj(s.partnerChoices))) if (typeof v === 'string' && v) out.partnerChoices[k] = v;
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
  const connected = () => api.mode === 'act' || api.mode === 'websocket';
  let remoteLoaded = false; // OverlayPlugin's copy read (until then only localStorage is written)
  let saveTimer = 0;
  function save() {
    settings.savedAt = Date.now();
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      try { window.localStorage.setItem(STORE, JSON.stringify(settings)); } catch (e) { /* private mode */ }
      if (connected() && remoteLoaded) {
        api.call({ call: 'saveData', key: STORE, data: settings });
        // Other overlays showing this page (the callout and the table as two overlays) follow.
        api.call({ call: 'broadcast', source: CHANNEL, msg: { from: INSTANCE, settings } });
      }
    }, 300);
  }
  function apply(next) {
    settings = sanitize(next);
    engine.settings = settings;
    if (demo) demo.sim.settings = Object.assign({}, settings, { generic: true });
    const root = document.documentElement.style;
    root.setProperty('--scale', settings.scale);
    root.setProperty('--callout-scale', settings.calloutScale);
    root.setProperty('--callout-x', settings.calloutX + '%');
    root.setProperty('--callout-y', settings.calloutY + '%');
    root.setProperty('--table-scale', settings.tableScale);
    root.setProperty('--table-x', (settings.tableX ?? 0) + '%');
    root.setProperty('--table-y', (settings.tableY ?? 0) + '%');
    document.body.classList.toggle('table-free', settings.tableX !== null);
    document.body.classList.toggle('no-icons', !settings.icons);
    document.body.classList.toggle('no-labels', !settings.labels && settings.icons);
    document.body.classList.toggle('table-right', settings.tableSide === 'right');
    const view = urlView || settings.layout;
    for (const v of VIEWS) document.body.classList.toggle('view-' + v, v === view);
    document.body.classList.toggle('party-on', view === 'party' || (settings.partyPanel && view !== 'callout'));
  }

  // ---- engine and ACT events ------------------------------------------------------------------
  const engine = new Engine(data, settings);
  const castNames = new Map(); // enemy ability id -> name, from the log lines (generic rows)
  let combatKnown = false;
  let partyList = [];
  let demo = null;
  let subscribedAt = 0;

  // Log line times are this PC's clock; the smallest recent delay is the delivery lag baseline.
  const delays = [];
  // Only the game's combat lines (20-39) share one clock; chat (00) and other lines can be stamped by
  // the server or another clock, and mixing them in shifted every castbar into the past (a 5 s raidwide
  // showed for 1-2 s). Other lines use the time they arrive. The shift is capped at 3 s.
  const NETWORK_LINE = /^[23]\d$/;
  function eventTime(type, stamp) {
    const now = Date.now();
    if (!NETWORK_LINE.test(type || '')) return now;
    const m = /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d{1,3})\d*)?(.*)$/.exec(stamp || '');
    if (!m) return now;
    const t = Date.parse(`${m[1]}.${(m[2] || '0').padEnd(3, '0')}${m[3]}`);
    if (!Number.isFinite(t)) return now;
    delays.push(now - t);
    if (delays.length > 64) delays.shift();
    const base = Math.min(...delays);
    return Math.max(now - 3000, Math.min(now, t + base));
  }

  function myJobFromParty() {
    const me = partyList.find(m => m.id === engine.playerId);
    if (me && me.job) engine.setPlayer('', me.job);
  }

  function onLogLine(line, now) {
    switch (line[0]) {
      case '20': { // StartsCasting: 20|time|sourceId|source|abilityId|ability|targetId|target|castTime|...
        const id = parseInt(line[4], 16);
        if (!Number.isFinite(id)) break;
        if (line[5]) castNames.set(id, line[5]);
        if (castNames.size > 500) castNames.clear();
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
        if (line[2]) { engine.setPlayer(line[2], ''); myJobFromParty(); }
        break;
      case '03': // AddCombatant: 03|time|id|name|job(hex)|...: the player's job on every zone-in
        if (line[2] && hexId(line[2]) === engine.playerId) {
          const j = planJob(JOB_BY_ID[parseInt(line[4], 16)] || '');
          if (j) engine.setPlayer('', j);
        }
        break;
      case '12': { // PlayerStats: 12|time|job(decimal)|...: sent when the player's job or gear changes
        const j = planJob(JOB_BY_ID[parseInt(line[2], 10)] || '');
        if (j) engine.setPlayer('', j);
        break;
      }
      case '268': // Countdown: 268|time|id|worldId|countdownTime|result|name (result 00 = started)
        if (!line[5] || line[5] === '00') engine.setCountdown(parseFloat(line[4]) || 0, now);
        break;
      case '269': // CountdownCancel
        engine.setCountdown(0, now);
        break;
      case '260': // InCombat: 260|time|inACTCombat|inGameCombat|isACTChanged|isGameChanged
        setCombat(line[3] === '1', line[5] === '0', now);
        break;
      default:
    }
    engine.onLogLine(line, now); // the fight timeline's sync lines
  }

  /** fromState: the current state at load (not a change): a pull already running is joined mid-pull. */
  function setCombat(inCombat, fromState, now = Date.now()) {
    if (inCombat && !engine.inCombat && demo) { stopDemo(); $('s-demo').textContent = 'Play a demo'; }
    if (!combatKnown) {
      combatKnown = true;
      if (inCombat && fromState) engine.joinedMidPull = true; // which occurrence comes next is unknown
    }
    if (inCombat !== engine.inCombat) engine.setCombat(inCombat, now);
  }
  // OverlayPlugin sends the current state to a new subscriber at once: that one is not a change.
  const atLoad = () => Date.now() - subscribedAt < 3000;

  function setParty(party) {
    partyList = (party || []).filter(m => m && m.inParty !== false && m.id)
      .map(m => ({ id: hexId(m.id), job: planJob(toJob(m.job)), name: m.name || '' }));
    engine.setParty(partyList);
    myJobFromParty();
  }

  api.on('LogLine', e => { if (Array.isArray(e.line)) onLogLine(e.line, eventTime(e.line[0], e.line[1])); });
  api.on('ChangeZone', e => engine.setZone(Number(e.zoneID) || 0));
  api.on('ChangePrimaryPlayer', e => { if (e.charID) { engine.setPlayer(hexId(Number(e.charID)), ''); myJobFromParty(); } });
  api.on('PartyChanged', e => setParty(e.party));
  api.on('InCombat', e => setCombat(!!e.inGameCombat, atLoad()));
  // cactbot's events, when it is installed
  api.on('onPlayerChangedEvent', e => {
    const d = e.detail || {};
    if (d.id) engine.setPlayer(hexId(Number(d.id)), planJob(toJob(d.job)));
    else if (d.job) engine.setPlayer('', planJob(toJob(d.job)));
  });
  api.on('onInCombatChangedEvent', e => { if (e.detail) setCombat(!!e.detail.inGameCombat, atLoad()); });
  api.on('BroadcastMessage', e => {
    if (e.source !== CHANNEL || !e.msg || e.msg.from === INSTANCE || !e.msg.settings) return;
    apply(e.msg.settings);
    try { window.localStorage.setItem(STORE, JSON.stringify(settings)); } catch (err) { /* private mode */ }
    if (!panel.hidden) refreshPanel();
  });

  // ---- rendering --------------------------------------------------------------------------------
  const $ = id => document.getElementById(id);
  const rowsEl = $('rows');
  const tableEl = $('table');
  const statusEl = $('status');
  const calloutEl = $('callout');
  const partyEl = $('party');
  const rowEls = new Map(); // list view: row key -> element
  const spoken = new Set();

  function etaText(eta) {
    if (eta <= 0.05) return 'now';
    return eta < 10 ? eta.toFixed(1) : String(Math.round(eta));
  }

  let cur = engine; // the engine shown: the real one, or the demo's
  let last = { callout: null, table: null, party: null };
  function render(now) {
    const view = urlView || settings.layout;
    const out = cur.tick(now, view === 'list' ? 0 : settings.tableAhead);

    // status line
    const job = out.job || '?';
    const zone = FIGHTS.find(u => u[0] === cur.zone);
    const partner = out.partner ? ` · with ${out.partner.job}` : '';
    let status;
    if (demo) status = `Demo: ${demo.label}`;
    else if (api.mode === 'browser') status = 'Not in ACT: open settings for the demo';
    else if (api.mode === 'waiting') status = 'Connecting to ACT…';
    else if (!out.job) status = 'Waiting for your job…';
    else if (out.plan) status = `${zone ? zone[1] : 'Plan'} · ${job} · ${out.plan.name}${partner}${cur.joinedMidPull ? ' (joined mid-pull)' : ''}`;
    else if (zone) status = `${zone[1]} · ${job} · no plan has rows for ${job}`;
    else status = settings.generic ? `${job} · castbar suggestions` : `${job} · outside the ultimates (castbar suggestions off)`;
    if (statusEl.textContent !== status) statusEl.textContent = status;
    document.body.classList.toggle('hide-idle', settings.hideIdle);

    let idle;
    if (view === 'party') idle = !renderParty(now);
    else if (view === 'list') idle = renderList(out);
    else {
      const t = view === 'callout' ? 0 : renderTable(out);
      const c = view === 'table' ? 0 : renderCallout(out);
      idle = !t && !c;
    }
    if (view !== 'party' && view !== 'callout') {
      if (settings.partyPanel) renderParty(now);
      else if (last.party) { partyEl.innerHTML = ''; last.party = ''; }
    }
    document.body.classList.toggle('idle', idle && !arranging);
    if (arranging) showSamples();

    // Text to speech: each of my actions once per hit, when the callout says to press it (not while it
    // still says "in N"). An overlay pinned to the table or party panel stays quiet (the callout speaks).
    const dueNow = new Set();
    const quiet = urlView === 'table' || urlView === 'party';
    for (const r of out.rows.concat(out.generic, out.upcoming.filter(u => u.mine && u.due))) {
      if (!r.due) continue;
      const k = r.key || `g:${r.kind}:${r.id}:${r.start}`;
      for (const a of r.actions) dueNow.add(`${k}|${a.key}`);
      if (!settings.speak || quiet) continue;
      const now2 = r.actions.filter(a => a.state === 'ready' && !(a.wait > 0.05) && !spoken.has(`${k}|${a.key}`));
      if (!now2.length) continue;
      for (const a of now2) spoken.add(`${k}|${a.key}`);
      speak(now2.map(a => a.label).join(' and '));
    }
    for (const k of spoken) if (!dueNow.has(k)) spoken.delete(k);
  }

  function actText(a, small) {
    const cls = a.state === 'used' ? 'used' : a.state === 'cd' ? 'cd' : a.wait > 0.05 ? 'wait' : 'ready';
    const tail = a.state === 'used' ? ' ✓' : a.state === 'cd' ? ` ${Math.ceil(a.cd)}s` : a.wait > 0.05 ? ` in ${Math.ceil(a.wait)}` : '';
    return `<span class="a ${cls}">${esc(a.label)}${tail ? `<small>${esc(tail)}</small>` : ''}</span>`;
  }

  /** The callout: my actions due now (big), my partner's (small); pressed ones drop out. */
  function renderCallout(out) {
    const pick = rows => {
      const acts = new Map();
      let first = null;
      for (const r of rows) {
        if (!r.due) continue;
        const left = r.actions.filter(a => a.state !== 'used');
        if (!left.length) continue;
        if (!first || r.eta < first.eta) first = r;
        for (const a of left) if (!acts.has(a.key)) acts.set(a.key, a);
      }
      return first ? { first, acts: [...acts.values()] } : null;
    };
    const generic = out.generic.map(g => Object.assign({}, g, { entry: { name: g.kind === 'raidwide' ? 'Raidwide' : 'Tankbuster on you' } }));
    // Rows with no castbar (a raidwide known only from the timeline) come from the estimates.
    const me = pick(out.rows.concat(generic, out.upcoming.filter(r => r.mine && r.due)));
    const them = out.partner ? pick(out.partner.rows.concat(out.upcoming.filter(r => !r.mine && r.due))) : null;
    let html = '';
    if (me) {
      if (settings.calloutWhat) html += `<div class="c-what">${esc(me.first.entry.name || me.first.entry.id)} · ${etaText(me.first.eta)}</div>`;
      html += `<div class="c-me">${me.acts.map(a => actText(a)).join('<span class="sep"> + </span>')}</div>`;
    }
    if (them) {
      const other = settings.calloutWhat && (!me || them.first.entry.name !== me.first.entry.name) ? ` <span class="c-their-what">${esc(them.first.entry.name)}</span>` : '';
      html += `<div class="c-partner"><span class="job">${esc(out.partner.job)}</span> ${them.acts.map(a => actText(a, true)).join(' + ')}${other}</div>`;
    }
    if (html !== last.callout || (html && calloutEl.dataset.sample)) {
      const appeared = !last.callout && html;
      delete calloutEl.dataset.sample;
      calloutEl.innerHTML = html;
      calloutEl.classList.toggle('show', !!html);
      if (appeared) { calloutEl.classList.remove('pop'); void calloutEl.offsetWidth; calloutEl.classList.add('pop'); }
      last.callout = html;
    }
    return !!html;
  }

  /** The table: time left · cast name · mitigation needed (mine, then my partner's in small type). */
  function renderTable(out) {
    const rows = [];
    const add = (r, mine) => {
      if (r.eta > settings.tableAhead || r.eta < -1) return;
      const name = r.entry.name || r.entry.id;
      // Same hit: the same row, or (when the two sheets name it differently) my row at the same time.
      let row = rows.find(x => (x.entry === r.entry || x.name.toLowerCase() === name.toLowerCase()) && Math.abs(x.eta - r.eta) < 2) ||
        (!mine && rows.find(x => Math.abs(x.eta - r.eta) < 1 && x.mine.length && !x.theirs.length));
      if (!row) { row = { entry: r.entry, name, eta: r.eta, mine: [], theirs: [], projected: true, due: false }; rows.push(row); }
      row.eta = Math.min(row.eta, r.eta);
      row.projected = row.projected && !!r.projected;
      if (mine) { row.due = row.due || r.due; for (const a of r.actions) if (!row.mine.some(b => b.key === a.key)) row.mine.push(a); }
      else for (const a of r.actions) if (!row.theirs.some(b => b.key === a.key)) row.theirs.push(a);
    };
    for (const r of out.rows) add(r, true);
    for (const g of out.generic) add(Object.assign({}, g, { entry: { id: `g${g.id}`, name: g.kind === 'raidwide' ? `Raidwide${castNames.get(g.id) ? ` (${castNames.get(g.id)})` : ''}` : 'Tankbuster on you' } }), true);
    const showTheirs = settings.partnerInTable && out.partner;
    if (showTheirs) for (const r of out.partner.rows) add(r, false);
    for (const r of out.upcoming) if (r.mine || showTheirs) add(r, r.mine);
    const shown = rows.filter(r => r.mine.length || r.theirs.length).sort((a, b) => a.eta - b.eta).slice(0, settings.tableRows);
    const job = out.partner ? out.partner.job : '';
    const html = shown.map(r => {
      const mine = r.mine.map(a => actText(a)).join('<span class="sep">, </span>');
      const theirs = r.theirs.length ? `<span class="theirs"><span class="job">${esc(job)}</span> ${r.theirs.map(a => actText(a, true)).join(', ')}</span>` : '';
      return `<div class="t-row${r.due ? ' due' : ''}${r.projected ? ' est' : ''}${r.mine.length ? '' : ' only-theirs'}">` +
        `<span class="t-eta">${etaText(r.eta)}</span><span class="t-name">${esc(r.name)}</span><span class="t-mit">${mine}${theirs}</span></div>`;
    }).join('');
    if (html !== last.table || (html && tableEl.dataset.sample)) { delete tableEl.dataset.sample; tableEl.innerHTML = html; last.table = html; }
    return shown.length > 0;
  }

  /** The party panel: per member, their party mitigation: active (seconds left), ready, on cooldown (seconds until up). */
  function renderParty(now) {
    const members = cur.partyMits(now);
    let up = 0, down = 0;
    const lines = members.map(m => {
      const mits = m.mits.map(x => {
        if (x.state === 'cd') down++; else up++;
        const tail = x.state === 'active' ? `<small>${Math.ceil(x.left)}</small>` : x.state === 'cd' ? `<small>${Math.ceil(x.left)}s</small>` : '';
        return `<span class="m ${x.state}">${esc(x.label)}${tail}</span>`;
      }).join('');
      return `<div class="p-row${m.me ? ' me' : ''}"><span class="p-job">${esc(m.job)}</span><span class="p-mits">${mits}</span></div>`;
    });
    const html = members.length
      ? `<div class="p-head"><span>Party mits</span><span class="p-count"><b>${up}</b> up · <b>${down}</b> on cooldown</span></div>${lines.join('')}`
      : '';
    if (html !== last.party) { partyEl.innerHTML = html; last.party = html; }
    return members.length > 0;
  }

  // ---- list view (rows with icons) ---------------------------------------------------------------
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
      img.onload = () => { img.dataset.ok = '1'; if (img.parentElement) img.parentElement.classList.add('has-icon'); };
      img.src = u[1];
    };
    next();
  }
  const abbr = label => label.split(/[\s-]+/).filter(Boolean).map(w => w[0]).join('').slice(0, 3).toUpperCase();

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
    return el;
  }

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
      el.className = `act ${a.state}${due && a.state === 'ready' && !waiting ? ' press' : ''}`;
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

  function renderList(out) {
    const views = out.rows.map(rowView).concat(out.generic.map(genericView))
      .filter(v => v.eta <= settings.ahead && v.actions.length)
      .slice(0, settings.maxRows);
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
      if (el.title !== v.note) el.title = v.note;
      updateActions(actsEl, v.actions, v.due);
    });
    return views.length > 0;
  }

  function speak(text) {
    if (connected()) api.call({ call: 'say', text });
    else if (window.speechSynthesis) try { window.speechSynthesis.speak(new SpeechSynthesisUtterance(text)); } catch (e) { /* no voice */ }
  }

  // ---- demo: the first two minutes of a fight, played from its timeline ---------------------------
  function startDemo() {
    const zone = Number($('s-fight').value) || 1238;
    const job = settings.jobOverride || engine.playerJob || 'SGE';
    const tl = data.timelines[zone];
    const me = '10000001', boss = '40000001';
    // A party with a partner of my role, so their small-type rows show too.
    const partnerJob = settings.partner !== 'auto' && settings.partner !== 'off' ? settings.partner
      : isHealer(job) ? (job === 'WHM' ? 'SGE' : 'WHM') : isTank(job) ? (job === 'GNB' ? 'WAR' : 'GNB') : 'WHM';
    const party = [job, partnerJob];
    for (const j of ['PLD', 'WAR', 'WHM', 'SGE', 'MNK', 'DRG', 'BRD', 'BLM']) {
      const tanks = party.filter(isTank).length, heals = party.filter(isHealer).length;
      if (party.includes(j) || party.length >= 8) continue;
      if ((isTank(j) && tanks < 2) || (isHealer(j) && heals < 2) || (!isTank(j) && !isHealer(j) && party.length - tanks - heals < 4)) party.push(j);
    }
    const sim = new Engine(data, Object.assign({}, settings, { generic: true }));
    sim.setZone(zone);
    sim.setPlayer(me, job);
    sim.setParty(party.map((j, i) => ({ id: (0x10000001 + i).toString(16).toUpperCase(), job: j })));
    const t0 = Date.now() + 1500;
    const script = [];
    if (tl) {
      // Timeline order, taking each unconditional jump once.
      const forces = tl.syncs.filter(s => s.force && s.jump !== undefined && s.jump !== 0).sort((a, b) => a.t - b.t);
      const seen = new Set();
      let pos = 0, offset = 0;
      for (let seg = 0; seg < 4 && pos + offset < 130; seg++) {
        const f = forces.find(x => x.t >= pos && x.t + offset < 130);
        const stop = f ? f.t : pos + 130;
        for (const [t, ids] of tl.items) {
          if (t < pos || t > stop || t + offset > 130) continue;
          const id = ids[0], at = Math.round((t + offset) * 1000);
          if (seen.has(`${id}@${at}`)) continue;
          seen.add(`${id}@${at}`);
          const ct = data.castTimes[id];
          if (ct) script.push([t0 + at - ct * 1000, s => s.onStartsCasting(boss, id, '', ct, t0 + at - ct * 1000)]);
          script.push([t0 + at, s => s.onAbility(boss, id, t0 + at, me, '')]);
        }
        if (!f) break;
        offset += f.t - f.jump;
        pos = f.jump;
      }
      if (isTank(job)) for (let t = 0; t < 130; t += 3) script.push([t0 + t * 1000, s => s.onAbility(boss, 7, t0 + t * 1000, me, 'attack')]);
      script.sort((a, b) => a[0] - b[0]);
    }
    script.unshift([t0, s => s.setCombat(true, t0)]);
    const plan = sim.resolvePlan(job, zone);
    const name = (FIGHTS.find(u => u[0] === zone) || [0, 'fight'])[1];
    demo = { label: `${name} pull as ${job}${plan ? '' : ' (no plan for this job)'}`, sim, script, endAt: t0 + 132000 };
    cur = sim;
  }
  function stopDemo() { demo = null; cur = engine; }

  // ---- Arrange: move and resize the callout and the table inside the one overlay ----------------------
  // Drag a box to move it, its corner square to resize it. Positions are % of the overlay (so they follow
  // a resize of the game window); sizes scale everything in the box. Needs the overlay to take the mouse
  // (click-through off in ACT).
  let arranging = false;
  // OverlayPlugin says whether the overlay is locked: unlocked, a drag outside the boxes moves the whole overlay.
  let overlayLocked = null;
  document.addEventListener('onOverlayStateUpdate', e => {
    overlayLocked = !!(e && e.detail && e.detail.isLocked);
    showLockHint();
  });
  function showLockHint() {
    const el = $('a-lock');
    if (el) el.textContent = overlayLocked === false ? ' The overlay is unlocked: a drag outside the two boxes moves the whole overlay.' : '';
  }
  const SAMPLE_CALLOUT = '<div class="c-me"><span class="a ready">Your mitigation</span></div>' +
    '<div class="c-partner"><span class="job">Co</span> your co-healer\'s / co-tank\'s</div>';
  const SAMPLE_TABLE = [['12', 'Next raidwide', 'Your mitigation'], ['31', 'Tankbuster', 'Another action'], ['58', 'Raidwide', 'And so on']]
    .map(([t, n, m]) => `<div class="t-row"><span class="t-eta">${t}</span><span class="t-name">${n}</span><span class="t-mit"><span class="a ready">${m}</span></span></div>`).join('');
  function showSamples() {
    // Something to grab while nothing is coming: placeholders, replaced as soon as a real row shows.
    if (!calloutEl.classList.contains('show') && !calloutEl.dataset.sample) { calloutEl.innerHTML = SAMPLE_CALLOUT; calloutEl.dataset.sample = '1'; }
    if (!tableEl.children.length) { tableEl.innerHTML = SAMPLE_TABLE; tableEl.dataset.sample = '1'; }
  }
  function clearSamples() {
    if (calloutEl.dataset.sample) { calloutEl.innerHTML = last.callout || ''; delete calloutEl.dataset.sample; }
    if (tableEl.dataset.sample) { tableEl.innerHTML = last.table || ''; delete tableEl.dataset.sample; }
  }
  function setArranging(on) {
    if (on && !urlView && settings.layout !== 'split') { settings.layout = 'split'; apply(settings); }
    arranging = on;
    document.body.classList.toggle('arranging', on);
    $('arrange-bar').hidden = !on;
    if (on) { panel.hidden = true; showSamples(); showLockHint(); }
    else { clearSamples(); save(); }
  }
  function bindArrange() {
    $('a-done').onclick = () => setArranging(false);
    $('a-reset').onclick = () => {
      Object.assign(settings, { calloutX: DEFAULTS.calloutX, calloutY: DEFAULTS.calloutY, calloutScale: DEFAULTS.calloutScale, tableX: null, tableY: null, tableScale: 1 });
      apply(settings); save();
    };
    document.addEventListener('pointerdown', ev => {
      if (!arranging || ev.button !== 0) return;
      const box = ev.target.closest('#callout-box, #side');
      if (!box) return;
      ev.preventDefault();
      const table = box.id === 'side';
      const resize = !!ev.target.closest('.grip');
      const W = window.innerWidth, H = window.innerHeight;
      const rect = box.getBoundingClientRect();
      // A table still docked at its side starts from where it is now.
      if (table && settings.tableX === null) {
        settings.tableX = clamp(rect.left / W * 100, 0, 95, 1);
        settings.tableY = clamp(rect.top / H * 100, 0, 95, 22);
        apply(settings);
      }
      const start = { x: ev.clientX, y: ev.clientY, width: Math.max(20, rect.width), s: Object.assign({}, settings) };
      const move = e => {
        const dx = e.clientX - start.x, dy = e.clientY - start.y;
        if (resize) {
          const k = Math.max(0.1, (start.width + dx) / start.width);
          if (table) settings.tableScale = clamp(start.s.tableScale * k, 0.5, 2.5, 1);
          else settings.calloutScale = clamp(start.s.calloutScale * k, 0.5, 3, 1);
        } else if (table) {
          settings.tableX = clamp(start.s.tableX + dx / W * 100, 0, 95, 1);
          settings.tableY = clamp(start.s.tableY + dy / H * 100, 0, 95, 22);
        } else {
          settings.calloutX = clamp(start.s.calloutX + dx / W * 100, 5, 95, 50);
          settings.calloutY = clamp(start.s.calloutY + dy / H * 100, 0, 95, 30);
        }
        apply(settings);
      };
      const up = () => {
        window.removeEventListener('pointermove', move);
        window.removeEventListener('pointerup', up);
        window.removeEventListener('pointercancel', up);
        save();
      };
      window.addEventListener('pointermove', move);
      window.addEventListener('pointerup', up);
      window.addEventListener('pointercancel', up);
    });
  }

  // ---- settings panel ------------------------------------------------------------------------------
  const panel = $('settings');
  function fill(sel, options, value) {
    sel.innerHTML = options.map(([v, label, disabled]) => `<option value="${esc(v)}"${disabled ? ' disabled' : ''}>${esc(label)}</option>`).join('');
    sel.value = value;
    syncSelect(sel);
  }

  // OverlayPlugin draws overlays off-screen, where a <select>'s drop-down list never opens: each select in
  // the settings is shown as a button with a list that opens inside the panel (the select keeps the value).
  function enhanceSelect(sel) {
    if (sel._pick) return sel._pick;
    const wrap = document.createElement('div');
    wrap.className = 'pick';
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'pick-btn';
    const list = document.createElement('div');
    list.className = 'pick-list';
    list.hidden = true;
    wrap.append(btn, list);
    sel.after(wrap);
    sel.classList.add('picked');
    btn.onclick = () => {
      if (sel.disabled) return;
      const open = list.hidden;
      for (const other of document.querySelectorAll('.pick-list')) other.hidden = true;
      list.hidden = !open;
    };
    list.onclick = ev => {
      const o = ev.target.closest('[data-i]');
      if (!o || o.classList.contains('off')) return;
      sel.selectedIndex = Number(o.dataset.i);
      list.hidden = true;
      syncSelect(sel);
      sel.dispatchEvent(new Event('change', { bubbles: true }));
    };
    sel._pick = { btn, list };
    return sel._pick;
  }
  function syncSelect(sel) {
    const p = enhanceSelect(sel);
    const cur = sel.options[sel.selectedIndex];
    p.btn.textContent = `${cur ? cur.textContent : ''} ▾`;
    p.btn.disabled = sel.disabled;
    p.list.innerHTML = [...sel.options].map((o, i) =>
      `<div class="pick-opt${o.disabled ? ' off' : ''}${i === sel.selectedIndex ? ' on' : ''}" data-i="${i}">${esc(o.textContent)}</div>`).join('');
  }
  const panelJob = () => settings.jobOverride || engine.job || 'SGE';

  function refreshPanel() {
    const detected = engine.playerJob ? `Automatic (now ${engine.playerJob})` : 'Automatic (from the game)';
    fill($('s-job'), [['', detected]].concat(PLAN_JOBS.map(j => [j, j])), settings.jobOverride);
    fill($('s-role'), [['both', 'Automatic (castbar target, else the tank the boss is hitting)'], ['mt', 'I am MT'], ['ot', 'I am OT']], settings.role);
    const p = engine.partner();
    fill($('s-partner'), [['auto', `Automatic: my co-healer / co-tank${p ? ` (now ${p.job})` : ''}`], ['off', 'Off']].concat(PLAN_JOBS.map(j => [j, j])), settings.partner);
    fill($('s-layout'), [['split', 'Callout in the middle + table at the side'], ['callout', 'Callout only'], ['table', 'Table only'], ['list', 'List with icons']], urlView === 'party' ? 'split' : settings.layout);
    $('s-layout').disabled = !!urlView;
    syncSelect($('s-layout'));
    $('s-layout-note').textContent = urlView ? `This overlay shows "${urlView}" (set by ?view= in its URL).` : '';
    $('s-arrange').disabled = urlView === 'table' || urlView === 'list' || urlView === 'party';
    const placedByHand = settings.tableX !== null;
    fill($('s-side'), (placedByHand ? [['', 'Placed with Arrange (pick a side to put it back there)', true]] : []).concat([['left', 'Left'], ['right', 'Right']]),
      placedByHand ? '' : settings.tableSide);
    for (const [id, k] of [['s-lead', 'lead'], ['s-ahead', 'ahead'], ['s-rows', 'maxRows'], ['s-scale', 'scale'], ['s-cy', 'calloutY'],
      ['s-cscale', 'calloutScale'], ['s-tscale', 'tableScale'], ['s-tahead', 'tableAhead'], ['s-trows', 'tableRows']]) $(id).value = settings[k];
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes', 'partnerInTable', 'partyPanel', 'calloutWhat']) $('s-' + b).checked = settings[b];
    const here = FIGHTS.find(u => u[0] === engine.zone);
    if (!$('s-fight').options.length) fill($('s-fight'), FIGHTS.map(([t, n]) => [t, n]), here ? here[0] : 1238);
    else if (here && !panel.dataset.fightPicked) { $('s-fight').value = here[0]; syncSelect($('s-fight')); }
    refreshPlans();
  }

  function refreshPlans() {
    const zone = Number($('s-fight').value);
    const job = panelJob();
    $('s-planjob').textContent = job;
    const plans = engine.plansIn(zone);
    const chosen = settings.choices[`${zone}/${job}`] || '';
    const opts = [['', 'Automatic (best match for your job and party)']]
      .concat(plans.map(p => [p.name, engine.canPick(p, job) ? p.name : `${p.name} (no rows for ${job})`, !engine.canPick(p, job)]));
    fill($('s-plan'), opts, plans.some(p => p.name === chosen) ? chosen : '');
    const plan = engine.resolvePlan(job, zone);
    // The co-healer's / co-tank's plan (their job from the party, or the one set under "Also show").
    const p = engine.partner();
    const pj = p ? p.job : '';
    $('s-pplanjob').textContent = pj || 'co-healer / co-tank';
    if (pj) {
      const pchosen = settings.partnerChoices[`${zone}/${pj}`] || '';
      const auto = engine.partnerPlanFor(pj, zone, plan);
      fill($('s-pplan'), [['', `Automatic${auto ? ` (now ${auto.name})` : ''}: mine when it has ${pj} rows, else their best`]]
        .concat(plans.map(x => [x.name, engine.canPick(x, pj) ? x.name : `${x.name} (no rows for ${pj})`, !engine.canPick(x, pj)])),
      plans.some(x => x.name === pchosen) ? pchosen : '');
      $('s-pplan').disabled = false;
      syncSelect($('s-pplan'));
    } else {
      fill($('s-pplan'), [['', 'Join a party (or set "Also show" to a job) to pick it']], '');
      $('s-pplan').disabled = true;
      syncSelect($('s-pplan'));
    }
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
    const changed = () => { apply(settings); save(); };
    for (const [id, k] of [['s-lead', 'lead'], ['s-ahead', 'ahead'], ['s-rows', 'maxRows'], ['s-tahead', 'tableAhead'], ['s-trows', 'tableRows']])
      $(id).onchange = () => { settings[k] = Number($(id).value); changed(); };
    for (const [id, k] of [['s-scale', 'scale'], ['s-cy', 'calloutY'], ['s-cscale', 'calloutScale'], ['s-tscale', 'tableScale']])
      $(id).oninput = () => { settings[k] = Number($(id).value); changed(); };
    $('s-arrange').onclick = () => setArranging(true);
    for (const b of ['generic', 'icons', 'labels', 'speak', 'hideIdle', 'notes', 'partnerInTable', 'partyPanel', 'calloutWhat']) $('s-' + b).onchange = () => { settings[b] = $('s-' + b).checked; changed(); };
    $('s-job').onchange = () => { settings.jobOverride = $('s-job').value; changed(); refreshPlans(); };
    $('s-role').onchange = () => { settings.role = $('s-role').value; changed(); };
    $('s-partner').onchange = () => { settings.partner = $('s-partner').value; changed(); refreshPlans(); };
    $('s-layout').onchange = () => { settings.layout = $('s-layout').value; changed(); };
    $('s-side').onchange = () => {
      if (!$('s-side').value) return;
      settings.tableSide = $('s-side').value;
      settings.tableX = settings.tableY = null; // docked at that side again
      changed(); refreshPanel();
    };
    $('s-fight').onchange = () => { panel.dataset.fightPicked = '1'; refreshPlans(); };
    $('s-plan').onchange = () => {
      const k = `${$('s-fight').value}/${panelJob()}`;
      if ($('s-plan').value) settings.choices[k] = $('s-plan').value; else delete settings.choices[k];
      changed(); refreshPlans();
    };
    $('s-pplan').onchange = () => {
      const p = engine.partner();
      if (!p) return;
      const k = `${$('s-fight').value}/${p.job}`;
      if ($('s-pplan').value) settings.partnerChoices[k] = $('s-pplan').value; else delete settings.partnerChoices[k];
      changed(); refreshPlans();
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
      changed();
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
    // Two clicks (a confirm() dialog may not show inside ACT's overlay browser).
    let armed = 0;
    $('s-reset').onclick = () => {
      if (Date.now() - armed > 4000) { armed = Date.now(); $('s-reset').textContent = 'Click again to reset everything'; return; }
      armed = 0;
      $('s-reset').textContent = 'Reset all settings';
      apply({}); save(); refreshPanel();
    };
  }
  function setAllHits(on) {
    const job = panelJob();
    const plan = engine.resolvePlan(job, Number($('s-fight').value));
    if (!plan) return;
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
  bindArrange();
  subscribedAt = Date.now();
  api.start();
  // OverlayPlugin's own storage survives ACT restarts even where the browser cache does not; the newer
  // copy wins. Nothing is written there before it has been read.
  api.ready.then(() => api.call({ call: 'loadData', key: STORE })).then(res => {
    const stored = res && res.data && typeof res.data === 'object' ? res.data : null;
    if (stored && (Number(stored.savedAt) || 0) >= (settings.savedAt || 0)) {
      apply(Object.assign({}, settings, stored));
      if (!panel.hidden) refreshPanel();
    }
    remoteLoaded = true;
  });

  window.setInterval(() => {
    const now = Date.now();
    if (demo) {
      while (demo.script.length && demo.script[0][0] <= now) demo.script.shift()[1](demo.sim);
      if (now > demo.endAt) { stopDemo(); $('s-demo').textContent = 'Play a demo'; }
    }
    try { render(now); } catch (e) { console.error(e); }
  }, 100);

  // Tests drive the overlay through this.
  window.MitOverlay = { engine, settings: () => settings, apply, onLogLine, setParty, setCombat, render: () => render(Date.now()), arrange: setArranging };
})();
