// MyTweak mitigation overlay: the engine (no DOM). A port of the plugin's plan timing
// (WrathCombo/Combos/PvE/Content/MitigationPlans.cs, the <timing> block and due rows), fed by ACT
// network log lines instead of the game's castbars, plus a fight timeline (cactbot's, kept in step with
// the fight by its sync lines) for the hits whose castbar has not started yet. Works in the browser
// (window.MitEngine) and in Node (module.exports) for the tests.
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
  // Level sync of each ultimate (traits that shorten recasts are learnt at 88); elsewhere: max level.
  const ZONE_LEVEL = { 733: 70, 777: 70, 887: 80, 968: 90, 1122: 90, 1238: 100, 1363: 100 };
  const isTank = j => TANKS.has(j);
  const isHealer = j => HEALERS.has(j);
  const key = n => String(n || '').replace(/[ '\-]/g, '').toLowerCase();

  /** A real object id (not empty, 0 or the game's "no object" E0000000). */
  const isObject = id => !!id && !/^0+$/.test(id) && id.toUpperCase() !== 'E0000000';
  /** Players' ids start with 1 (NPCs, pets and helpers with 4). */
  const isPlayer = id => /^1/.test(id);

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

  // ---- fight timeline ------------------------------------------------------------------------------
  /**
   * A cactbot fight timeline: stopped until a sync line matches (the pull's InCombat), then running;
   * each sync in its window moves it to the sync's time (or its jump), forcejumps loop it. Same rules as
   * cactbot's raidboss Timeline (ui/raidboss/timeline.ts).
   */
  class Timeline {
    constructor(def, logDefs) {
      this.items = def.items || []; // [hit time, [ability ids]] sorted by time
      this.syncs = [];
      this.byLineType = new Map();
      for (const s of def.syncs || []) {
        const ld = logDefs[s.type];
        if (!ld) continue;
        const sync = Object.assign({}, s, {
          tests: s.params.map(([idx, vals]) => [idx, new RegExp(`^(?:${vals.join('|')})$`, 'i')]),
          pairTests: (s.pairs || []).map(([k, v]) => [new RegExp(`^(?:${k})$`, 'i'), new RegExp(`^(?:${v})$`, 'i')]),
        });
        this.syncs.push(sync);
        for (const t of ld.types) {
          if (!this.byLineType.has(t)) this.byLineType.set(t, []);
          this.byLineType.get(t).push(sync);
        }
      }
      this.forces = this.syncs.filter(s => s.force && s.jump !== undefined).sort((a, b) => a.t - b.t);
      // Re-lock: an ability or castbar that appears once in the whole timeline places the fight exactly,
      // even outside its sync window (a phase that ran longer or shorter than written, a missed sync).
      const count = new Map();
      for (const [, ids] of this.items) for (const id of new Set(ids)) count.set(id, (count.get(id) || 0) + 1);
      const syncCount = new Map();
      const plainIds = s => {
        if ((s.type !== 'Ability' && s.type !== 'StartsUsing') || s.jump !== undefined || s.pairs || s.params.length !== 1 || s.params[0][0] !== 4) return null;
        const vals = s.params[0][1];
        return vals.every(v => /^[0-9A-Fa-f]{1,6}$/.test(v)) ? vals.map(v => parseInt(v, 16)) : null;
      };
      for (const s of this.syncs) { const ids = plainIds(s); if (ids) for (const id of ids) syncCount.set(id, (syncCount.get(id) || 0) + 1); }
      this.relock = new Map(); // line type -> syncs usable to re-lock
      for (const s of this.syncs) {
        const ids = plainIds(s);
        if (!ids || !ids.every(id => syncCount.get(id) === 1 && (count.get(id) || 0) <= 1)) continue;
        for (const t of logDefs[s.type].types) {
          if (!this.relock.has(t)) this.relock.set(t, []);
          this.relock.get(t).push(s);
        }
      }
      this.stop();
    }

    get running() { return this.base !== null; }
    stop() { this.base = null; this.overhang = null; this.nextForce = 0; }
    position(now) { return this.base === null ? 0 : (now - this.base) / 1000; }

    syncTo(t, now) {
      this.base = now - t * 1000;
      this.nextForce = 0;
      while (this.nextForce < this.forces.length && this.forces[this.nextForce].t <= t) this.nextForce++;
    }

    jumpFor(sync, now) {
      this.overhang = null;
      if (sync.jump === undefined) this.syncTo(sync.t, now);
      else if (sync.jump === 0) this.stop();
      else this.syncTo(sync.jump, now);
    }

    /** A log line (fields as ACT sends them). */
    onLine(line, now) {
      const list = this.byLineType.get(line[0]);
      if (!list) return false;
      const pos = this.position(now);
      for (const s of list) {
        if (pos < s.s || pos > s.e) continue;
        if (Timeline.matches(s, line)) { this.jumpFor(s, now); return true; }
      }
      const o = this.overhang;
      if (o && pos >= o.s && pos < o.e && list.includes(o.src) && Timeline.matches(o.src, line)) { this.jumpFor(o.src, now); return true; }
      // Outside every window: an ability unique to the timeline still says exactly where the fight is.
      if (this.running) for (const s of this.relock.get(line[0]) || []) {
        if (Math.abs(s.t - pos) <= 180 && Timeline.matches(s, line)) { this.jumpFor(s, now); return true; }
      }
      return false;
    }

    static matches(s, line) {
      if (!s.tests.every(([idx, re]) => re.test(line[idx] || ''))) return false;
      // CombatantMemory key / value pairs: anywhere from field 4 on
      return s.pairTests.every(([k, v]) => {
        for (let i = 4; i + 1 < line.length; i += 2) if (k.test(line[i] || '') && v.test(line[i + 1] || '')) return true;
        return false;
      });
    }

    /** Unconditional jumps whose time has come. */
    advance(now) {
      for (let guard = 0; guard < 16 && this.running && this.nextForce < this.forces.length; guard++) {
        const f = this.forces[this.nextForce];
        const pos = this.position(now);
        if (f.t > pos) return;
        const over = pos - f.t;
        if (f.jump === 0) { this.stop(); return; }
        this.syncTo(f.jump, now - over * 1000);
        // cactbot keeps the jump's sync window open past the jump ("overhanging" window).
        this.overhang = { src: f, s: f.jump, e: f.e - f.t + f.jump };
      }
    }

    /** Hits coming in the next `horizon` seconds, in play order, following unconditional jumps. */
    upcoming(now, horizon) {
      const out = [];
      if (!this.running) return out;
      let from = this.position(now), rem0 = 0, first = true, fi = this.nextForce;
      for (let seg = 0; seg < 8 && rem0 < horizon; seg++) {
        let f = null;
        while (fi < this.forces.length && this.forces[fi].t <= from) fi++;
        if (fi < this.forces.length) f = this.forces[fi];
        const end = Math.min(from + (horizon - rem0), f ? f.t : Infinity);
        for (const [t, ids] of this.items) {
          if (t > end) break;
          if (first ? t > from : t >= from) out.push({ rem: rem0 + (t - from), ids });
        }
        if (!f || f.t > from + (horizon - rem0) || f.jump === 0) break;
        rem0 += f.t - from;
        from = f.jump;
        first = false;
        fi = 0;
      }
      return out;
    }
  }

  // ---- the engine --------------------------------------------------------------------------------
  class Engine {
    constructor(data, settings) {
      this.data = data;
      this.settings = settings; // {lead, role, choices, disabled, overrides, generic, jobOverride, partner}
      this.zone = 0;
      this.playerId = '';
      this.playerJob = '';
      this.partyJobs = new Set();
      this.partyIds = new Set();
      this.partyJobOf = new Map(); // id -> job
      this.inCombat = false;
      this.joinedMidPull = false; // the pull was already running when we started: counts are unknown
      this.mainTank = ''; // the tank the enemies auto-attack (sticky; follows tank swaps, like the plugin)
      this.autoTargets = new Map(); // tank id -> last time an enemy auto-attacked them
      this.casts = new Map(); // caster|ability -> {id, start, end, caster, target}
      this.markers = new Map(); // marker id -> first tick this pull
      this.usesBy = new Map(); // party member id -> ability id -> [ticks]
      this.live = new Map(); // entry -> {key, hitTick}
      this.serial = 0;
      this.plan = null;
      this.partnerPlan = null;
      this.planKey = '';
      this.groups = new Map();
      this.groupsById = new Map();
      this.castOf = new Map(); // plan entry -> its castbar group (per engine: the demo has its own)
      this.anchorOf = new Map(); // plan entry -> its "after" anchor group
      this.markerIds = new Set();
      this.timeline = null;
      this.countdownEnd = 0; // the pull countdown's end (ms), 0 = none
      this.generic = data.generic ? {
        raidwideShape: undelta(data.generic.raidwideShapeDelta),
        singleTarget: undelta(data.generic.singleTargetDelta),
        knownRaidwide: new Set(data.generic.knownRaidwide),
        knownTankbuster: new Set(data.generic.knownTankbuster),
        ignore: new Set(data.generic.ignore),
      } : null;
      this.autoAttacks = data.generic && data.generic.autoAttackDelta ? undelta(data.generic.autoAttackDelta) : new Set();
    }

    get job() { return this.settings.jobOverride || this.playerJob; }
    /** My own presses (ability id -> ticks). */
    get uses() { return this.usesOf(this.playerId); }
    usesOf(id) {
      if (!this.usesBy.has(id)) this.usesBy.set(id, new Map());
      return this.usesBy.get(id);
    }

    // ---- inputs ----
    setZone(territory) {
      if (territory === this.zone) return;
      this.zone = territory;
      this.resetPull();
      this.planKey = '';
      const def = (this.data.timelines || {})[territory];
      this.timeline = def ? new Timeline(def, this.data.logDefs || {}) : null;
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
    setCombat(inCombat, now = Date.now()) {
      if (this.inCombat && !inCombat) this.resetPull();
      if (!inCombat) this.joinedMidPull = false;
      // The pull starts the timeline (cactbot's first sync is the InCombat line at 0).
      if (inCombat && !this.inCombat && this.timeline && !this.joinedMidPull && this.timeline.syncs.some(s => s.type === 'InCombat')) this.timeline.syncTo(0, now);
      if (inCombat) this.countdownEnd = 0;
      this.inCombat = inCombat;
    }
    resetPull() {
      for (const g of this.groups.values()) g.reset();
      this.casts.clear();
      this.markers.clear();
      this.live.clear();
      this.usesBy.clear();
      this.mainTank = '';
      this.autoTargets.clear();
      if (this.timeline) this.timeline.stop();
    }

    /** The game's pull countdown: seconds left, or 0 when it is cancelled. */
    setCountdown(seconds, now) { this.countdownEnd = seconds > 0 ? now + seconds * 1000 : 0; }

    /** Pre-pull actions of a plan (its "prepull" field) while the countdown runs. */
    prepullRow(now, who) {
      if (!this.countdownEnd || this.inCombat || !who.plan || !who.plan.prepull) return null;
      const acts = who.plan.prepull[who.job];
      if (!acts || !acts.length) return null;
      const eta = (this.countdownEnd - now) / 1000;
      if (eta < -1) { this.countdownEnd = 0; return null; }
      const lead = this.settings.lead || 5;
      if (!who.plan._prepullEntry) {
        who.plan._prepullEntry = { id: 'prepull', phase: 'Pre-pull', name: 'Pre-pull', time: '', role: 'ANY', target: 'self', note: who.plan.prepullNote || '', occurrence: 0, actions: who.plan.prepull, phaseAfter: [], phaseBefore: [], canFire: true };
      }
      return {
        entry: who.plan._prepullEntry, eta, due: eta <= lead, key: `prepull@${this.countdownEnd}`, projected: false, aimedAtMe: null,
        actions: acts.map(n => this.actionState(n, now, this.countdownEnd - 15000, eta, who.id)),
      };
    }

    /** Any log line: the timeline's sync lines (in combat; the pull itself starts the timeline). */
    onLogLine(line, now) {
      if (this.timeline && this.inCombat) this.timeline.onLine(line, now);
    }

    onStartsCasting(caster, ability, target, castSeconds, now) {
      caster = caster.toUpperCase();
      if (isPlayer(caster)) return; // players
      this.casts.set(caster + '|' + ability, {
        id: ability, start: now, end: now + Math.round(castSeconds * 1000), caster, target: (target || '').toUpperCase(),
      });
    }

    onCancel(caster, ability) {
      this.casts.delete(caster.toUpperCase() + '|' + ability);
    }

    onAbility(caster, ability, now, target, name) {
      caster = caster.toUpperCase();
      if (isPlayer(caster)) { // a press: mine, or a party member's (my co-healer / co-tank)
        if (caster !== this.playerId && !this.partyIds.has(caster)) return;
        const uses = this.usesOf(caster);
        if (!uses.has(ability)) uses.set(ability, []);
        const list = uses.get(ability);
        // One press of an area action logs a line per target: count it once.
        if (list.length && now - list[list.length - 1] < 1000) return;
        list.push(now);
        if (list.length > 8) list.shift();
        return;
      }
      if (target && (ability === 7 || this.autoAttacks.has(ability) || /^attack$/i.test(name || ''))) this.onAutoAttack(target.toUpperCase(), now);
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

    /** Main tank: the one tank the enemies auto-attacked in the last 4 s (the plugin reads the boss's target). */
    onAutoAttack(target, now) {
      if (!isTank(this.partyJobOf.get(target) || '')) return;
      this.autoTargets.set(target, now);
      const recent = [];
      for (const [id, at] of this.autoTargets) if (now - at <= 4000) recent.push(id);
      if (recent.length === 1) this.mainTank = recent[0];
      else if (!this.mainTank && recent.length) this.mainTank = recent.sort()[0];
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
      const party = this.partyJobs.size > 1; // the party counts for any fight (the plugin's page does the same)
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

    // ---- partner: my co-healer (healers) or co-tank (tanks) ----
    /** {job, id} of the partner shown in small type, or null. settings.partner: 'auto' | 'off' | a job. */
    partner() {
      const me = this.job;
      const want = this.settings.partner || 'auto';
      if (!me || want === 'off') return null;
      if (want !== 'auto') {
        let id = '';
        for (const [pid, j] of this.partyJobOf) if (j === want && pid !== this.playerId) { id = pid; break; }
        return { job: want, id };
      }
      const same = isHealer(me) ? isHealer : isTank(me) ? isTank : null;
      if (!same) return null;
      for (const [pid, j] of this.partyJobOf) if (pid !== this.playerId && same(j)) return { job: j, id: pid };
      return null;
    }

    /** The partner's plan: the one picked for them, else mine when it has rows for their job (one sheet for both), else theirs. */
    partnerPlanFor(job, zone = this.zone, mine = this.resolvePlan(this.job, zone)) {
      const choice = (this.settings.partnerChoices || {})[`${zone}/${job}`];
      if (choice) {
        const chosen = this.plansIn(zone).find(p => p.name.toLowerCase() === choice.toLowerCase() && this.canPick(p, job));
        if (chosen) return chosen;
      }
      if (mine && this.canPick(mine, job)) return mine;
      return this.resolvePlan(job, zone);
    }

    /** Picks (and indexes) the plans; a change mid-pull waits until the pull ends. */
    refreshPlan() {
      const job = this.job;
      const next = job ? this.resolvePlan(job) : null;
      const p = job ? this.partner() : null;
      const nextPartner = p ? this.partnerPlanFor(p.job, this.zone, next) : null;
      const k = `${next ? next.name : ''}|${nextPartner ? nextPartner.name : ''}`;
      if (k === this.planKey && this.plan === next && this.partnerPlan === nextPartner) return;
      if (this.inCombat && (this.plan || this.partnerPlan) && this.pullInProgress()) return;
      this.plan = next;
      this.partnerPlan = nextPartner;
      this.planKey = k;
      this.indexPlans();
    }

    pullInProgress() {
      if (this.live.size > 0) return true;
      for (const g of this.groups.values()) if (g.completed > 0) return true;
      return false;
    }

    indexPlans() {
      this.groups.clear();
      this.groupsById.clear();
      this.castOf.clear();
      this.anchorOf.clear();
      this.markerIds.clear();
      this.live.clear();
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
      for (const plan of new Set([this.plan, this.partnerPlan])) {
        if (!plan) continue;
        for (const e of plan.entries) {
          this.castOf.set(e, get(e.cast));
          this.anchorOf.set(e, e.after ? get(e.after.cast) : null);
          for (const m of e.phaseAfter) this.markerIds.add(m);
          for (const m of e.phaseBefore) this.markerIds.add(m);
        }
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
    /**
     * Rows due now and coming up, soonest first, with this job's actions and their state; the partner's
     * rows; and the timeline's estimate of the hits whose castbar has not started yet.
     */
    tick(now, horizon = 0) {
      this.expireCasts(now);
      if (this.timeline) this.timeline.advance(now);
      this.refreshPlan();
      const job = this.job;
      const result = { plan: this.plan, job, rows: [], generic: [], partner: null, upcoming: [] };
      if (!job) return result;
      const whos = [];
      const me = { id: this.playerId, job, plan: this.plan, role: this.settings.role || 'both', mine: true };
      if (this.plan) whos.push(me);
      const p = this.partner();
      if (p && this.partnerPlan) {
        const myRole = me.role;
        const them = { id: p.id, job: p.job, plan: this.partnerPlan, role: myRole === 'mt' ? 'ot' : myRole === 'ot' ? 'mt' : 'both', mine: false };
        whos.push(them);
        result.partner = { job: p.job, id: p.id, plan: this.partnerPlan, rows: [] };
      }
      const seen = new Set();
      for (const who of whos) {
        const rows = this.planRows(now, who, seen);
        const pre = this.prepullRow(now, who);
        if (pre) rows.unshift(pre);
        if (who.mine) result.rows = rows; else result.partner.rows = rows;
      }
      for (const [entry, live] of this.live) if (!seen.has(entry) && now - live.hitTick > HIT_EXPIRY_MS) this.live.delete(entry);
      if (horizon > 0) result.upcoming = this.projectRows(now, horizon, whos, result);
      // Generic suggestions only where no plan covers my job (as the plugin): inside a planned duty they would
      // spend the plan's cooldowns.
      if (this.settings.generic !== false && !this.plan) this.genericRows(now, job, result);
      return result;
    }

    /** Whether an entry is shown for this person at all (actions, toggle, party conditions, mid-pull). */
    entryActions(who, entry) {
      const acts = this.effectiveActions(who.plan, entry)[who.job];
      if (!acts || !acts.length) return null;
      if (!this.isEnabled(who.plan, entry) || !this.conditionsMet(entry)) return null;
      if (this.joinedMidPull && entry.occurrence > 0) return null; // which occurrence it is, is unknown
      return acts;
    }

    /** MT / OT rows: a castbar aimed at a party member decides; otherwise the role, else the boss's first auto-attack. */
    forThem(who, entry, aimedAt) {
      if (!isTank(who.job) || (entry.role !== 'MT' && entry.role !== 'OT')) return true;
      let mainIsThem = null;
      if (aimedAt && this.partyIds.has(aimedAt)) mainIsThem = aimedAt === who.id;
      else if (who.role === 'mt') mainIsThem = true;
      else if (who.role === 'ot') mainIsThem = false;
      else if (this.mainTank && who.id) mainIsThem = this.mainTank === who.id;
      return mainIsThem === null || (entry.role === 'MT') === mainIsThem;
    }

    planRows(now, who, seen) {
      const plan = who.plan;
      const lead = this.settings.lead || 5;
      const out = [];
      for (const entry of plan.entries) {
        const acts = this.entryActions(who, entry);
        if (!acts) continue;
        let phaseStart = NONE;
        if (entry.phaseAfter.length) {
          const t = this.markerTick(entry.phaseAfter);
          if (t === null) continue;
          phaseStart = t;
        }
        if (entry.phaseBefore.length && this.markerTick(entry.phaseBefore) !== null) continue;
        const hit = hitTick(entry, this.castOf.get(entry), this.anchorOf.get(entry), now, who.id, phaseStart, g => this.visibleOf(g, now));
        if (!hit || !this.forThem(who, entry, hit.aimedAt)) continue;

        let live = this.live.get(entry);
        if (!live || Math.abs(live.hitTick - hit.hitTick) > SAME_HIT_MS) {
          live = { key: `${entry.id}#${++this.serial}`, hitTick: hit.hitTick };
          this.live.set(entry, live);
        } else live.hitTick = hit.hitTick;
        seen.add(entry);

        const eta = (hit.hitTick - now) / 1000;
        const rowLead = entry.lead != null ? entry.lead : lead;
        const windowStart = live.hitTick - Math.max(rowLead, 10) * 1000 - 5000;
        out.push({
          entry, eta, due: eta <= rowLead, key: live.key, projected: false,
          aimedAtMe: hit.aimedAt ? hit.aimedAt === who.id : null,
          actions: acts.map(n => this.actionState(n, now, windowStart, eta, who.id)),
        });
      }
      out.sort((a, b) => a.eta - b.eta);
      return out;
    }

    /**
     * The timeline's estimate of the rows whose hit is within `horizon` seconds but not on a castbar yet:
     * the next timeline hits of each row's trigger, counted from how many happened this pull.
     */
    projectRows(now, horizon, whos, result) {
      const tl = this.timeline;
      if (!tl || !tl.running || !this.inCombat) return [];
      const up = tl.upcoming(now, horizon + 60);
      if (!up.length) return [];
      const lead = this.settings.lead || 5;
      const out = [];
      const liveRows = result.rows.concat(result.partner ? result.partner.rows : []);
      for (const who of whos) {
        for (const entry of who.plan.entries) {
          const acts = this.entryActions(who, entry);
          if (!acts) continue;
          const group = entry.after ? this.anchorOf.get(entry) : this.castOf.get(entry);
          if (!group) continue;
          const trig = group.ids;
          // Phase markers: counted since the marker, which may itself be coming up.
          let floor = -Infinity, ceil = Infinity, done;
          if (entry.phaseAfter.length) {
            const t = this.markerTick(entry.phaseAfter);
            if (t !== null) done = group.countSince(t);
            else {
              const m = up.find(u => u.ids.some(id => entry.phaseAfter.includes(id)));
              if (!m) continue;
              floor = m.rem;
              done = 0;
            }
          } else done = group.completed;
          if (entry.phaseBefore.length) {
            if (this.markerTick(entry.phaseBefore) !== null) continue;
            const m = up.find(u => u.ids.some(id => entry.phaseBefore.includes(id)));
            if (m) ceil = m.rem;
          }
          // The trigger's next hits on the timeline, effects within 2 s being one hit.
          const clusters = [];
          let last = -Infinity;
          for (const u of up) {
            if (u.rem <= floor || u.rem >= ceil || !u.ids.some(id => trig.has(id))) continue;
            if (u.rem - last > RESOLVE_GAP_MS / 1000) clusters.push(u.rem);
            last = u.rem;
          }
          // A castbar of the trigger that is up is the next hit, at its own end (it may run late).
          const pending = group.pendingCast(this.visibleOf(group, now));
          const pe = pending ? (pending.end - now) / 1000 : NaN;
          if (pending && pe > floor && pe < ceil) {
            const tol = Math.min(5, clusters.length > 1 ? (clusters[1] - clusters[0]) / 2 : 5);
            if (clusters.length && Math.abs(clusters[0] - pe) <= tol) clusters[0] = pe; else clusters.unshift(pe);
          }
          // The rest of the hit happening right now is not the next one.
          else if (clusters.length && group.inLatestOccurrence(now) && clusters[0] <= RESOLVE_GAP_MS / 1000) clusters.shift();
          const want = entry.occurrence || 0;
          const offset = (entry.after ? entry.after.delay : 0) + ((entry.hit || 0) > 1 ? (entry.hit - 1) * (entry.interval || 0) : 0);
          let shown = 0;
          clusters.forEach((c, k) => {
            if (shown >= 2) return;
            const occ = done + k + 1;
            if (want !== 0 && occ !== want) return;
            const eta = c + offset;
            if (eta < 0 || eta > horizon) return;
            if (!this.forThem(who, entry, '')) return;
            // A castbar already gave this hit: the exact row wins.
            if (liveRows.some(r => r.entry === entry && Math.abs(r.eta - eta) < 10)) return;
            shown++;
            const hitAt = now + eta * 1000;
            const rowLead = entry.lead != null ? entry.lead : lead;
            out.push({
              entry, eta, due: !entry.canFire && eta <= rowLead, key: `${entry.id}~${occ}`, projected: true, mine: who.mine, aimedAtMe: null,
              actions: acts.map(n => this.actionState(n, now, hitAt - Math.max(rowLead, 10) * 1000 - 5000, eta, who.id)),
            });
          });
        }
      }
      out.sort((a, b) => a.eta - b.eta);
      return out;
    }

    /** used: pressed for this hit; cd: on cooldown (seconds left); wait: short layers, press closer to the hit. */
    actionState(name, now, windowStart, eta, whoId = this.playerId) {
      const a = this.data.actions[key(name)];
      if (!a) return { key: name, label: name, icon: 0, state: 'unknown', cd: 0, wait: 0 };
      const uses = this.usesBy.get(whoId);
      const level = ZONE_LEVEL[this.zone] || 100;
      const recast = a.traitRecast && level >= a.traitRecast[0] ? a.traitRecast[1] : a.recast;
      let lastUse = -Infinity;
      const usesInWindow = [];
      if (uses) for (const id of a.family) for (const t of uses.get(id) || []) {
        if (t > lastUse) lastUse = t;
        if (recast > 2.5 && now - t < recast * 1000) usesInWindow.push(t);
      }
      const used = lastUse >= windowStart;
      let cd = 0;
      if (!used && recast > 2.5 && usesInWindow.length >= a.charges) {
        usesInWindow.sort((x, y) => x - y);
        cd = Math.max(0, (usesInWindow[usesInWindow.length - a.charges] + recast * 1000 - now) / 1000);
      }
      const maxLead = this.data.maxLead[a.id];
      return {
        key: a.key, label: a.label, icon: a.icon, gcd: a.gcd,
        state: used ? 'used' : cd > 0 ? 'cd' : 'ready', cd,
        wait: maxLead && eta > maxLead ? eta - maxLead : 0,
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
          rw = { kind: 'raidwide', eta, id: c.id, start: c.start };
        if (isObject(c.target) && c.target === this.playerId && c.target !== c.caster &&
          (g.knownTankbuster.has(c.id) || g.singleTarget.has(c.id)) && (!tb || eta < tb.eta))
          tb = { kind: 'tankbuster', eta, id: c.id, start: c.start };
      }
      const lead = this.settings.lead || 5;
      if (tb && isTank(job)) result.generic.push(Object.assign(tb, { due: tb.eta <= lead, actions: GENERIC.tankbuster[job].map(n => this.actionState(n, now, now - 15000, tb.eta)) }));
      if (rw && GENERIC.raidwide[job]) result.generic.push(Object.assign(rw, { due: rw.eta <= lead, actions: GENERIC.raidwide[job].map(n => this.actionState(n, now, now - 15000, rw.eta)) }));
    }
  }

  // Party-wide mitigation per job, for the party panel, with how long each lasts (level 100; the role
  // actions last 10 s below level 98).
  const PARTY_MITS = {
    PLD: ['Reprisal', 'DivineVeil', 'PassageOfArms'], WAR: ['Reprisal', 'ShakeItOff'], DRK: ['Reprisal', 'DarkMissionary'],
    GNB: ['Reprisal', 'HeartOfLight'],
    WHM: ['Temperance', 'LiturgyOfTheBell', 'PlenaryIndulgence', 'Asylum'],
    SCH: ['Expedient', 'SacredSoil', 'FeyIllumination', 'Seraphism', 'SummonSeraph'],
    AST: ['CollectiveUnconscious', 'NeutralSect', 'Macrocosmos', 'EarthlyStar'],
    SGE: ['Kerachole', 'Holos', 'Panhaima', 'PhysisII', 'Philosophia'],
    MNK: ['Feint', 'Mantra'], DRG: ['Feint'], NIN: ['Feint'], SAM: ['Feint'], RPR: ['Feint'], VPR: ['Feint'],
    BRD: ['Troubadour', 'NaturesMinne'], MCH: ['Tactician', 'Dismantle'], DNC: ['ShieldSamba', 'Improvisation'],
    BLM: ['Addle'], SMN: ['Addle'], RDM: ['Addle', 'MagickBarrier'], PCT: ['Addle', 'TemperaCoat'],
  };
  const MIT_SECONDS = {
    Reprisal: 15, Feint: 15, Addle: 15, DivineVeil: 30, PassageOfArms: 18, ShakeItOff: 30, DarkMissionary: 15, HeartOfLight: 15,
    Mantra: 15, Troubadour: 15, NaturesMinne: 15, Tactician: 15, Dismantle: 10, ShieldSamba: 15, Improvisation: 15,
    MagickBarrier: 10, TemperaCoat: 10, Temperance: 20, LiturgyOfTheBell: 20, PlenaryIndulgence: 10, Asylum: 24, Expedient: 20,
    SacredSoil: 15, FeyIllumination: 20, Seraphism: 20, SummonSeraph: 22, CollectiveUnconscious: 5, NeutralSect: 20,
    Macrocosmos: 15, EarthlyStar: 20, Kerachole: 15, Holos: 20, Panhaima: 15, PhysisII: 15, Philosophia: 20,
  };
  const ROLE_MITS = new Set(['Reprisal', 'Feint', 'Addle']);

  /**
   * The party's party-wide mitigation: per member, each action active (seconds left), ready, or on
   * cooldown (seconds until ready), from their presses in the log. Actions above the fight's level sync
   * are left out.
   */
  Engine.prototype.partyMits = function (now) {
    const level = ZONE_LEVEL[this.zone] || 100;
    const out = [];
    for (const [id, job] of this.partyJobOf) {
      const names = PARTY_MITS[job];
      if (!names) continue;
      const mits = [];
      for (const name of names) {
        const a = this.data.actions[key(name)];
        if (!a || (a.level && a.level > level)) continue;
        const st = this.actionState(name, now, now, 0, id);
        const lasts = (ROLE_MITS.has(name) && level < 98 ? 10 : MIT_SECONDS[name] || 0) * 1000;
        let last = -Infinity;
        const uses = this.usesBy.get(id);
        if (uses) for (const fid of a.family) for (const t of uses.get(fid) || []) if (t > last) last = t;
        const left = last + lasts - now;
        mits.push({ key: a.key, label: a.label, state: left > 0 ? 'active' : st.state === 'cd' ? 'cd' : 'ready', left: left > 0 ? left / 1000 : st.cd });
      }
      if (mits.length) out.push({ id, job, me: id === this.playerId, mits });
    }
    const order = j => (isTank(j) ? 0 : isHealer(j) ? 1 : 2);
    return out.sort((x, y) => order(x.job) - order(y.job) || (x.job < y.job ? -1 : x.job > y.job ? 1 : 0));
  };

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

  const api = { Engine, Timeline, TriggerGroup, hitTick, seenEndNear, key, GENERIC, NONE, isTank, isHealer, PARTY_MITS };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.MitEngine = api;
})(typeof window !== 'undefined' ? window : globalThis);
