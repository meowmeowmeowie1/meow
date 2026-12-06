// MyTweak mitigation overlay: the engine (no DOM). A port of the plugin's plan timing
// (WrathCombo/Combos/PvE/Content/MitigationPlans.cs, the <timing> block and due rows), fed by ACT
// network log lines instead of the game's castbars. Works in the browser (window.MitEngine) and in
// Node (module.exports) for the tests.
(function (root) {
  'use strict';

  const RESOLVE_GAP_MS = 2000; // effects closer than this belong to the same occurrence
  const TOGETHER_MS = 1000; // castbars that started within this of each other were cast together
  const GRACE_MS = 1000; // a hit that landed less than this ago is still "due"
  const LATER_HIT_WINDOW_MS = 2500; // "just after hit N" rows: due for at least one GCD
  const MAX_LOOKAHEAD_MS = 90000;
  const SAME_HIT_MS = 2500; // a hit expected within this of a known one is the same hit
  const HIT_EXPIRY_MS = 8000;
  const NONE = -Infinity;

  const TANKS = new Set(['PLD', 'WAR', 'DRK', 'GNB', 'GLA', 'MRD']);
  const HEALERS = new Set(['WHM', 'SCH', 'AST', 'SGE', 'CNJ']);
  const isTank = j => TANKS.has(j);
  const isHealer = j => HEALERS.has(j);
  const key = n => String(n || '').replace(/[ '\-]/g, '').toLowerCase();

  /** A real object id (not empty, 0 or the game's "no object" E0000000). */
  const isObject = id => !!id && !/^0+$/.test(id) && id.toUpperCase() !== 'E0000000';

  // ---- trigger groups ------------------------------------------------------------------------
  class TriggerGroup {
    constructor(ids) {
      this.ids = new Set(ids);
      this.completed = 0;
      this.firstEffect = NONE;
      this.lastEffect = NONE;
      this.waveEnd = NONE;
      this.anchorTick = NONE;
      this.starts = [];
    }

    inLatestOccurrence(tick) {
      return this.lastEffect !== NONE &&
        (tick - this.lastEffect <= RESOLVE_GAP_MS || tick <= this.waveEnd + RESOLVE_GAP_MS);
    }

    /** visible: castbars of this group up right now ({start, end, caster, target}). */
    onResolved(now, resolvedStart, visible, seenEnd) {
      if (!this.inLatestOccurrence(now)) {
        this.completed++;
        this.starts.push(now);
        this.firstEffect = now;
        this.anchorTick = seenEnd !== undefined ? seenEnd : now;
        this.waveEnd = this.waveEndAt(now, resolvedStart, visible);
      }
      this.lastEffect = now;
    }

    waveEndAt(now, resolvedStart, visible) {
      let first = resolvedStart;
      for (const c of visible) if (c.start <= now && c.start < first) first = c.start;
      let end = now;
      for (const c of visible) if (c.start <= now && c.start - first <= TOGETHER_MS && c.end > end) end = c.end;
      return end;
    }

    pendingCast(visible) {
      let best = null;
      for (const c of visible) {
        if (this.inLatestOccurrence(c.end)) continue;
        if (best === null || c.end < best.end) best = c;
      }
      return best;
    }

    countSince(tick) {
      if (tick === NONE) return this.completed;
      let n = 0;
      for (let i = this.starts.length - 1; i >= 0 && this.starts[i] > tick; i--) n++;
      return n;
    }

    reset() {
      this.completed = 0;
      this.starts = [];
      this.firstEffect = this.lastEffect = this.waveEnd = this.anchorTick = NONE;
    }
  }

  /**
   * When a row's hit lands (port of TryGetHitTick). Returns null, or {hitTick, aimedAt}.
   * visibleOf(group) gives the group's castbars.
   */
  function hitTick(entry, castGroup, anchorGroup, now, playerId, phaseStart, visibleOf) {
    const want = entry.occurrence || 0;
    const laterHit = (entry.hit || 0) > 1;
    const hitOffset = laterHit ? Math.round((entry.hit - 1) * (entry.interval || 0) * 1000) : 0;

    if (!entry.after) {
      if (!castGroup) return null;
      const visible = visibleOf(castGroup);
      if (!laterHit) {
        const pending = castGroup.pendingCast(visible);
        if (!pending || (want !== 0 && castGroup.countSince(phaseStart) + 1 !== want)) return null;
        // Several castbars of one hit (a buster on each tank): the one aimed at me decides.
        for (const o of visible) {
          if (isObject(o.target) && o.target === playerId && o.target !== o.caster && Math.abs(o.end - pending.end) <= TOGETHER_MS &&
            !castGroup.inLatestOccurrence(o.end)) return { hitTick: pending.end, aimedAt: playerId };
        }
        const atSomeone = isObject(pending.target) && pending.target !== pending.caster;
        return { hitTick: pending.end, aimedAt: atSomeone ? pending.target : '' };
      }
      const done = castGroup.countSince(phaseStart);
      if (done === 0 || (want !== 0 && done !== want) || now < castGroup.firstEffect) return null;
      const tick = castGroup.firstEffect + hitOffset;
      if (tick - now >= -GRACE_MS || now - castGroup.firstEffect <= LATER_HIT_WINDOW_MS) return { hitTick: tick, aimedAt: '' };
      return null;
    }

    if (!anchorGroup) return null;
    const anchorDone = anchorGroup.countSince(phaseStart);
    const next = anchorGroup.pendingCast(visibleOf(anchorGroup));
    let anchorEnd;
    if (next && (want === 0 || anchorDone + 1 === want)) anchorEnd = next.end;
    else if (anchorDone > 0 && (want === 0 || anchorDone === want)) anchorEnd = anchorGroup.anchorTick;
    else return null;
    const firstHit = anchorEnd + Math.round(entry.after.delay * 1000);
    const tick = firstHit + hitOffset;
    if (laterHit && now < firstHit) return null;
    const eta = tick - now;
    if ((eta >= -GRACE_MS || (laterHit && now - firstHit <= LATER_HIT_WINDOW_MS)) && eta <= MAX_LOOKAHEAD_MS)
      return { hitTick: tick, aimedAt: '' };
    return null;
  }

  /** The end of a castbar of the set seen ending around now (up to 3 s before the effect), else now. */
  function seenEndNear(visible, now) {
    let best = now, bestGap = Infinity;
    for (const c of visible) {
      const gap = now - c.end;
      if (gap >= -500 && gap <= 3000 && Math.abs(gap) < bestGap) { bestGap = Math.abs(gap); best = Math.min(c.end, now); }
    }
    return best;
  }

  function undelta(list) {
    const out = new Set();
    let v = 0;
    for (const d of list) { v += d; out.add(v); }
    return out;
  }

  // ---- the engine --------------------------------------------------------------------------------
  class Engine {
    constructor(data, settings) {
      this.data = data;
      this.settings = settings; // {lead, role, choices, disabled, overrides, generic, jobOverride}
      this.zone = 0;
      this.playerId = '';
      this.playerJob = '';
      this.partyJobs = new Set();
      this.partyIds = new Set();
      this.partyJobOf = new Map(); // id -> job
      this.inCombat = false;
      this.joinedMidPull = false; // the pull was already running when we started: counts are unknown
      this.mainTank = ''; // the first tank an enemy auto-attacked this pull (sticky, like the plugin)
      this.casts = new Map(); // caster|ability -> {id, start, end, caster, target}
      this.markers = new Map(); // marker id -> first tick this pull
      this.uses = new Map(); // ability id -> [ticks] (my own presses)
      this.live = new Map(); // entry -> {key, hitTick, since}
      this.serial = 0;
      this.plan = null;
      this.planKey = '';
      this.groups = new Map();
      this.groupsById = new Map();
      this.markerIds = new Set();
      this.generic = data.generic ? {
        raidwideShape: undelta(data.generic.raidwideShapeDelta),
        singleTarget: undelta(data.generic.singleTargetDelta),
        knownRaidwide: new Set(data.generic.knownRaidwide),
        knownTankbuster: new Set(data.generic.knownTankbuster),
        ignore: new Set(data.generic.ignore),
      } : null;
      this.followUps = new Set(data.followUps || []);
      this.familyOf = new Map(); // used ability id -> plan keys
      for (const [k, a] of Object.entries(data.actions)) for (const id of a.family) {
        if (!this.familyOf.has(id)) this.familyOf.set(id, []);
        this.familyOf.get(id).push(k);
      }
    }

    get job() { return this.settings.jobOverride || this.playerJob; }

    // ---- inputs ----
    setZone(territory) {
      if (territory !== this.zone) { this.zone = territory; this.resetPull(); this.planKey = ''; }
    }
    setPlayer(idHex, job) {
      if (idHex) this.playerId = idHex.toUpperCase();
      if (job) this.playerJob = job.toUpperCase();
    }
    setParty(members) { // [{id, job}] (job: 3-letter abbreviation)
      this.partyIds = new Set(members.map(m => String(m.id).toUpperCase()));
      this.partyJobs = new Set(members.map(m => m.job).filter(Boolean));
      this.partyJobOf = new Map(members.map(m => [String(m.id).toUpperCase(), m.job]));
    }
    setCombat(inCombat) {
      if (this.inCombat && !inCombat) this.resetPull();
      if (!inCombat) this.joinedMidPull = false;
      this.inCombat = inCombat;
    }
    resetPull() {
      for (const g of this.groups.values()) g.reset();
      this.casts.clear();
      this.markers.clear();
      this.live.clear();
      this.mainTank = '';
    }

    onStartsCasting(caster, ability, target, castSeconds, now) {
      caster = caster.toUpperCase();
      if (caster.startsWith('1')) return; // players
      this.casts.set(caster + '|' + ability, {
        id: ability, start: now, end: now + Math.round(castSeconds * 1000), caster, target: (target || '').toUpperCase(),
      });
    }

    onCancel(caster, ability) {
      this.casts.delete(caster.toUpperCase() + '|' + ability);
    }

    onAbility(caster, ability, now, target, name) {
      caster = caster.toUpperCase();
      if (caster === this.playerId) { // my own press
        if (!this.uses.has(ability)) this.uses.set(ability, []);
        const list = this.uses.get(ability);
        // One press of an area action logs a line per target: count it once.
        if (list.length && now - list[list.length - 1] < 1000) return;
        list.push(now);
        if (list.length > 8) list.shift();
        return;
      }
      if (caster.startsWith('1')) return; // other players never count as a boss mechanic
      if (!this.mainTank && target && (ability === 7 || /^attack$/i.test(name || ''))) {
        const t = target.toUpperCase();
        if (isTank(this.partyJobOf.get(t) || '')) this.mainTank = t;
      }
      if (this.markerIds.has(ability) && !this.markers.has(ability)) this.markers.set(ability, now);
      const castKey = caster + '|' + ability;
      const own = this.casts.get(castKey);
      const groups = this.groupsById.get(ability);
      if (groups) {
        for (const g of groups) {
          const visible = this.visibleOf(g, now);
          // The castbar that just ended, if seen: plans count "after" delays from the castbar end.
          g.onResolved(now, own ? own.start : now, visible, seenEndNear(visible, now));
        }
      }
      if (own && now >= own.end - 1500) this.casts.delete(castKey);
    }

    visibleOf(group, now) {
      const out = [];
      for (const c of this.casts.values()) if (group.ids.has(c.id) && now <= c.end + 1000) out.push(c);
      return out;
    }

    expireCasts(now) {
      for (const [k, c] of this.casts) if (now > c.end + 3000) this.casts.delete(k);
    }

    // ---- plan choice (port of ResolvePlan / FitsParty) ----
    plansIn(zone) { return this.data.plans.filter(p => p.territory.includes(zone)); }

    effectiveActions(plan, entry) {
      const out = Object.assign({}, entry.actions);
      const rows = (this.settings.overrides || {})[plan.name];
      const mine = rows && rows[entry.id];
      if (mine) for (const [job, names] of Object.entries(mine)) out[job.toUpperCase()] = (names || []).filter(n => this.data.actions[key(n)]);
      return out;
    }

    canPick(plan, job) {
      if (plan.rowCount[job]) return true;
      return plan.entries.some(e => (this.effectiveActions(plan, e)[job] || []).length > 0);
    }

    fitsParty(plan, job) {
      if (!isTank(job) && !isHealer(job)) return true;
      const same = plan.jobs.filter(j => (isTank(job) ? isTank(j) : isHealer(j)));
      return !(same.length <= 2 && same.some(j => !this.partyJobs.has(j)));
    }

    /** The plan for a job in a duty (default: the current one); the party counts only in the current duty. */
    resolvePlan(job, zone = this.zone) {
      const here = this.plansIn(zone);
      const choice = (this.settings.choices || {})[`${zone}/${job}`];
      if (choice) {
        const chosen = here.find(p => p.name.toLowerCase() === choice.toLowerCase() && this.canPick(p, job));
        if (chosen) return chosen;
      }
      const party = zone === this.zone && this.partyJobs.size > 1;
      let best = null, bestFits = false, bestMain = false, bestRows = -1;
      for (const p of here) {
        if (!this.canPick(p, job)) continue;
        const fits = !party || this.fitsParty(p, job);
        const main = !p.alternative;
        const rows = p.rowCount[job] || 0;
        const better = best === null || (fits !== bestFits ? fits : main !== bestMain ? main : rows > bestRows);
        if (better) { best = p; bestFits = fits; bestMain = main; bestRows = rows; }
      }
      return best;
    }

    /** Picks (and indexes) the plan; a change mid-pull waits until the pull ends. */
    refreshPlan() {
      const job = this.job;
      const next = job ? this.resolvePlan(job) : null;
      const k = next ? next.name : '';
      if (k === this.planKey && (next === null || this.plan === next)) return;
      if (this.inCombat && this.plan && this.pullInProgress()) return;
      this.plan = next;
      this.planKey = k;
      this.indexPlan();
    }

    pullInProgress() {
      if (this.live.size > 0) return true;
      for (const g of this.groups.values()) if (g.completed > 0) return true;
      return false;
    }

    indexPlan() {
      this.groups.clear();
      this.groupsById.clear();
      this.markerIds.clear();
      this.live.clear();
      if (!this.plan) return;
      const get = ids => {
        if (!ids.length) return null;
        const k = ids.slice().sort((a, b) => a - b).join(',');
        if (!this.groups.has(k)) {
          const g = new TriggerGroup(ids);
          this.groups.set(k, g);
          for (const id of ids) {
            if (!this.groupsById.has(id)) this.groupsById.set(id, []);
            this.groupsById.get(id).push(g);
          }
        }
        return this.groups.get(k);
      };
      for (const e of this.plan.entries) {
        e._cast = get(e.cast);
        e._anchor = e.after ? get(e.after.cast) : null;
        for (const m of e.phaseAfter) this.markerIds.add(m);
        for (const m of e.phaseBefore) this.markerIds.add(m);
      }
    }

    isEnabled(plan, entry) {
      const stored = new Set(((this.settings.disabled || {})[plan.name]) || []);
      return entry.enabled !== false ? !stored.has(entry.id) : stored.has('+' + entry.id);
    }

    conditionsMet(entry) {
      for (const c of entry.conditions || []) {
        const m = /^(no|has)([A-Za-z]{3})$/i.exec(String(c).trim());
        if (!m) continue;
        const has = this.partyJobs.has(m[2].toUpperCase());
        if ((m[1].toLowerCase() === 'has') !== has) return false;
      }
      return true;
    }

    markerTick(ids) {
      let t = Infinity;
      for (const id of ids) if (this.markers.has(id)) t = Math.min(t, this.markers.get(id));
      return t === Infinity ? null : t;
    }

    // ---- what to show ----
    /** Rows due now and coming up, soonest first, with this job's actions and their state. */
    tick(now) {
      this.expireCasts(now);
      this.refreshPlan();
      const job = this.job;
      const result = { plan: this.plan, job, rows: [], generic: [] };
      if (!job) return result;
      if (this.plan) this.planRows(now, job, result);
      if (this.settings.generic !== false && (!this.plan || !result.rows.length)) this.genericRows(now, job, result);
      return result;
    }

    planRows(now, job, result) {
      const plan = this.plan;
      const role = this.settings.role || 'both';
      const lead = this.settings.lead || 5;
      const seen = new Set();
      for (const entry of plan.entries) {
        const acts = this.effectiveActions(plan, entry)[job];
        if (!acts || !acts.length) continue;
        if (!this.isEnabled(plan, entry) || !this.conditionsMet(entry)) continue;
        let phaseStart = NONE;
        if (entry.phaseAfter.length) {
          const t = this.markerTick(entry.phaseAfter);
          if (t === null) continue;
          phaseStart = t;
        }
        if (entry.phaseBefore.length && this.markerTick(entry.phaseBefore) !== null) continue;
        const hit = hitTick(entry, entry._cast, entry._anchor, now, this.playerId, phaseStart, g => this.visibleOf(g, now));
        if (!hit) continue;

        if (this.joinedMidPull && entry.occurrence > 0) continue; // which occurrence it is, is unknown

        // MT / OT: a castbar aimed at a party member decides; otherwise the chosen role, else the tank
        // the boss auto-attacked first this pull; not known yet: both tanks' rows show.
        if (isTank(job) && (entry.role === 'MT' || entry.role === 'OT')) {
          let mainIsMe = null;
          if (hit.aimedAt && this.partyIds.has(hit.aimedAt)) mainIsMe = hit.aimedAt === this.playerId;
          else if (role === 'mt') mainIsMe = true;
          else if (role === 'ot') mainIsMe = false;
          else if (this.mainTank) mainIsMe = this.mainTank === this.playerId;
          if (mainIsMe !== null && (entry.role === 'MT') !== mainIsMe) continue;
        }

        let live = this.live.get(entry);
        if (!live || Math.abs(live.hitTick - hit.hitTick) > SAME_HIT_MS) {
          live = { key: `${entry.id}#${++this.serial}`, hitTick: hit.hitTick, since: now };
          this.live.set(entry, live);
        } else live.hitTick = hit.hitTick;
        seen.add(entry);

        const eta = (hit.hitTick - now) / 1000;
        const rowLead = entry.lead != null ? entry.lead : lead;
        const windowStart = live.hitTick - Math.max(rowLead, 10) * 1000 - 5000;
        result.rows.push({
          entry, eta, due: eta <= rowLead, key: live.key,
          aimedAtMe: hit.aimedAt ? hit.aimedAt === this.playerId : null,
          actions: acts.map(n => this.actionState(n, now, windowStart, eta)),
        });
      }
      for (const [entry, live] of this.live) if (!seen.has(entry) && now - live.hitTick > HIT_EXPIRY_MS) this.live.delete(entry);
      result.rows.sort((a, b) => a.eta - b.eta);
    }

    /** used: pressed for this hit; cd: on cooldown (seconds left); level / max lead hints. */
    actionState(name, now, windowStart, eta) {
      const a = this.data.actions[key(name)];
      if (!a) return { key: name, label: name, icon: 0, state: 'unknown' };
      let lastUse = -Infinity, usesInWindow = [];
      for (const id of a.family) for (const t of this.uses.get(id) || []) {
        if (t > lastUse) lastUse = t;
        if (a.recast > 2.5 && now - t < a.recast * 1000) usesInWindow.push(t);
      }
      const used = lastUse >= windowStart;
      let cd = 0;
      if (!used && a.recast > 2.5 && usesInWindow.length >= a.charges) {
        usesInWindow.sort((x, y) => x - y);
        cd = Math.max(0, (usesInWindow[usesInWindow.length - a.charges] + a.recast * 1000 - now) / 1000);
      }
      const maxLead = this.data.maxLead[a.id];
      return {
        key: a.key, label: a.label, icon: a.icon, gcd: a.gcd,
        state: used ? 'used' : cd > 0 ? 'cd' : 'ready', cd,
        wait: maxLead && eta > maxLead ? eta - maxLead : 0, // short layers: press closer to the hit
      };
    }

    genericRows(now, job, result) {
      if (!this.generic || !this.inCombat) return;
      const g = this.generic;
      let rw = null, tb = null;
      for (const c of this.casts.values()) {
        if (now > c.end) continue;
        const eta = (c.end - now) / 1000;
        if (!g.ignore.has(c.id) && (g.knownRaidwide.has(c.id) || g.raidwideShape.has(c.id)) && (!rw || eta < rw.eta))
          rw = { kind: 'raidwide', eta, id: c.id };
        if (isObject(c.target) && c.target === this.playerId && c.target !== c.caster &&
          (g.knownTankbuster.has(c.id) || g.singleTarget.has(c.id)) && (!tb || eta < tb.eta))
          tb = { kind: 'tankbuster', eta, id: c.id };
      }
      const lead = this.settings.lead || 5;
      if (tb && isTank(job)) result.generic.push(Object.assign(tb, { due: tb.eta <= lead, actions: GENERIC.tankbuster[job].map(n => this.actionState(n, now, now - 15000, tb.eta)) }));
      if (rw && GENERIC.raidwide[job]) result.generic.push(Object.assign(rw, { due: rw.eta <= lead, actions: GENERIC.raidwide[job].map(n => this.actionState(n, now, now - 15000, rw.eta)) }));
    }
  }

  // The plugin's generic picks (AutoMitigation.AddRaidwideCandidates / AddTankbusterCandidates).
  const GENERIC = {
    raidwide: {
      PLD: ['Reprisal', 'DivineVeil'], WAR: ['Reprisal', 'ShakeItOff'], DRK: ['Reprisal', 'DarkMissionary'], GNB: ['Reprisal', 'HeartOfLight'],
      MNK: ['Feint'], DRG: ['Feint'], NIN: ['Feint'], SAM: ['Feint'], RPR: ['Feint'], VPR: ['Feint'],
      BRD: ['Troubadour'], MCH: ['Tactician'], DNC: ['ShieldSamba'],
      BLM: ['Addle', 'Manaward'], SMN: ['Addle', 'RadiantAegis'], RDM: ['Addle', 'MagickBarrier'], PCT: ['Addle', 'TemperaCoat'],
      WHM: ['Temperance'], SCH: ['Expedient'], SGE: ['Kerachole', 'Holos'], AST: ['CollectiveUnconscious'],
    },
    tankbuster: {
      // Named by their level 100 forms (the labels); a press of any form counts.
      PLD: ['HolySheltron', 'Guardian', 'Rampart'], WAR: ['Bloodwhetting', 'Damnation', 'Rampart'],
      DRK: ['TheBlackestNight', 'ShadowedVigil', 'Rampart'], GNB: ['HeartOfCorundum', 'GreatNebula', 'Rampart'],
    },
  };

  const api = { Engine, TriggerGroup, hitTick, seenEndNear, key, GENERIC, NONE };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.MitEngine = api;
})(typeof window !== 'undefined' ? window : globalThis);
