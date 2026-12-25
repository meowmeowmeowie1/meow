// Runs SimCallouts' log lines through cactbot's own Futures Rewritten triggers. Usage: see run.sh.
import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';

import NetRegexes, { buildNetRegexForTrigger } from '../resources/netregexes';
import Util from '../resources/util';
import ZoneId from '../resources/zone_id';
import fru from '../ui/raidboss/data/07-dt/ultimate/futures_rewritten';

type Any = any; // eslint-disable-line @typescript-eslint/no-explicit-any
type Event = { t?: number; type: string } & Record<string, unknown>;

const lineTool = process.env['LINE_TOOL'] as string;
const toLines = (events: Event[]): string[][] => {
  const input = events.map((e) => JSON.stringify(e)).join('\n');
  const run = spawnSync('dotnet', [lineTool], { input, encoding: 'utf8' });
  if (run.status !== 0)
    throw new Error(run.stderr);
  return run.stdout.trim().split('\n').map((l) => JSON.parse(l) as string[]);
};

// Our user file, loaded the way cactbot loads one, after its own triggers.
const Options: Any = { Triggers: [] };
const page: Any = {};
new Function('Options', 'ZoneId', 'Util', 'window', readFileSync(process.env['USER_FILE'] as string, 'utf8'))(Options, ZoneId, Util, page);
const userSet = Options.Triggers[0];

const triggers = fru.triggers as Any[];
const allTriggers = [...triggers, ...userSet.triggers];
let failed = 0;
const check = (ok: boolean, what: string) => {
  if (!ok)
    failed++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`);
};

// 1. Each trigger's pattern accepts the line written for the event it waits for. AddedCombatant and
// CombatantMemory lines are not ours: ACT and IINACT write those from the game's memory.
const first = (v: unknown, otherwise: string): string =>
  v === undefined ? otherwise : String(Array.isArray(v) ? v[0] : v);
const ours = triggers.filter((t) => !['AddedCombatant', 'CombatantMemory'].includes(t.type));
const sample = ours.map((t): Event => {
  const p = t.netRegex as Record<string, unknown>;
  return {
    type: t.type, noHint: true,
    id: first(p['id'] ?? p['effectId'], '400').replace('4[0-9A-F]{7}', '40001234'),
    sourceId: '40001234', source: first(p['source'], 'Someone'), targetId: '10FF0001', target: first(p['target'], 'Me Myself'),
    name: 'Name', seconds: 5, x: 100, y: 80, heading: 1.5,
    category: first(p['category'], '3F'), param1: first(p['param1'], '0'), count: first(p['count'], '0'),
  };
});
const sampleLines = toLines(sample);
const unmatched = ours.filter((t, i) => !buildNetRegexForTrigger(t.type, t.netRegex).test(sampleLines[i]?.[0] ?? '')).map((t) => t.id);
check(unmatched.length === 0, `${ours.length - unmatched.length}/${ours.length} trigger patterns match our lines ${unmatched.join(', ')}`);
check(NetRegexes.network6d({ command: '4000000F' }).test(toLines([{ type: 'Wipe' }])[0]?.[0] ?? ''), 'the wipe line resets cactbot');

// 2. Whole mechanics, through the triggers in order, on a clock of their own.
const roles: Record<string, string> = {
  'Tank One': 'tank', 'Tank Two': 'tank', 'Healer One': 'healer', 'Healer Two': 'healer',
  'Melee One': 'dps', 'Melee Two': 'dps', 'Ranged One': 'dps', 'Caster One': 'dps',
};
const names = Object.keys(roles);
const byRole = (role: string) => names.filter((n) => roles[n] === role);

const play = async (me: string, events: Event[], partyKnown = true): Promise<string[]> => {
  const data: Any = {
    me, role: roles[me], job: 'NONE', lang: 'en', parserLang: 'en', displayLang: 'en', options: {}, inCombat: true,
    party: {
      nameToRole_: partyKnown ? roles : {}, partyNames: names,
      isTank: (n: string) => roles[n] === 'tank', isHealer: (n: string) => roles[n] === 'healer', isDPS: (n: string) => roles[n] === 'dps',
      isRole: (n: string, r: string) => roles[n] === r,
      member: (n?: string) => ({ toString: () => n ?? '???', name: n, job: 'NONE' }),
      otherTank: (n: string) => byRole('tank').find((o) => o !== n), otherHealer: (n: string) => byRole('healer').find((o) => o !== n),
      inParty: (n: string) => names.includes(n), tankNames: byRole('tank'), healerNames: byRole('healer'), dpsNames: byRole('dps'),
      jobName: () => 'NONE',
    },
    triggerSetConfig: Object.fromEntries((fru.config as Any[] ?? []).map((c) => [c.id, c.default])),
    ShortName: (n: string) => n, ParseLocaleFloat: parseFloat, CanStun: () => false, CanCleanse: () => false,
    CanFeint: () => false, CanAddle: () => false, CanSilence: () => false, CanSleep: () => false,
    ...(fru.initData?.() as Any),
  };
  const calls: string[] = [];
  const queue: { t: number; n: number; run: () => void | Promise<void> }[] = [];
  const suppressed: Record<string, number> = {};
  let n = 0;
  const at = (t: number, run: () => void | Promise<void>) => queue.push({ t, n: n++, run });
  const text = (strings: Any, key: string, params: Any = {}): string => {
    const found = strings?.[key];
    const en = typeof found === 'string' ? found : found?.en;
    return String(en ?? '???').replace(/\$\{(\w+)\}/g, (_, k: string) => [params[k]].flat().map(String).join(', '));
  };
  const fire = async (t: number, trigger: Any, matches: Any) => {
    const output: Any = new Proxy({} as Any, {
      get: (target, key: string) => (params: Any) => text(target.responseOutputStrings ?? trigger.outputStrings, key, params),
      set: (target, key: string, value) => Boolean(target[key] = value) || true,
    });
    if ((suppressed[trigger.id] ?? -1) > t)
      return;
    if (trigger.condition && !trigger.condition(data, matches, output))
      return;
    trigger.preRun?.(data, matches, output);
    const number = (v: Any) => typeof v === 'function' ? v(data, matches, output) : v ?? 0;
    const delay = number(trigger.delaySeconds);
    const suppress = number(trigger.suppressSeconds);
    if (suppress > 0)
      suppressed[trigger.id] = t + suppress;
    const show = async () => {
      await trigger.promise?.(data, matches, output);
      const response = typeof trigger.response === 'function' ? trigger.response(data, matches, output) : trigger.response;
      for (const key of ['alarmText', 'alertText', 'infoText']) {
        const value = response?.[key] ?? trigger[key];
        let result = typeof value === 'function' ? value(data, matches, output) : value;
        if (result && typeof result === 'object')
          result = result.en;
        if (result)
          calls.push(`${trigger.id}: ${result}`);
      }
      trigger.run?.(data, matches, output);
    };
    if (delay > 0)
      at(t + delay, show);
    else
      await show();
  };
  const lines = toLines(events);
  events.forEach((e, i) => at(e.t ?? 0, async () => {
    for (const line of lines[i] ?? []) {
      for (const trigger of allTriggers) {
        const match = buildNetRegexForTrigger(trigger.type, trigger.netRegex).exec(line);
        if (match)
          await fire(e.t ?? 0, trigger, match.groups ?? {});
      }
    }
  }));
  while (queue.length > 0) {
    queue.sort((a, b) => a.t - b.t || a.n - b.n);
    await queue.shift()?.run();
  }
  return calls;
};

const id = (name: string) => (0x10FF0001 + names.indexOf(name)).toString(16).toUpperCase();
const usurper = { sourceId: '40000001', source: 'Usurper of Frost' };
const oracle = { sourceId: '40000002', source: 'Oracle of Darkness' };
const on = (name: string) => ({ targetId: id(name), target: name });
const gains = (t: number, effect: string, name: string, seconds: number): Event =>
  ({ t, type: 'GainsEffect', ...oracle, ...on(name), id: effect, seconds });

const scene = async (title: string, me: string, events: Event[], mustFire: string[]) => {
  const calls = await play(me, events);
  console.log(`\n${title} (as ${me})`);
  calls.forEach((c) => console.log(`       ${c}`));
  for (const trigger of mustFire)
    check(calls.some((c) => c.startsWith(`${trigger}:`)), trigger);
};

// Diamond Dust as the simulator starts it: at Mirror Image, after cactbot's phase cast.
const diamondDust: Event[] = [
  { t: 2, type: 'StartsUsing', ...usurper, id: '9CF4', seconds: 3 },
  { t: 7, type: 'StartsUsing', ...usurper, id: '9D05', seconds: 4.7 },
  { t: 15, type: 'StartsUsing', sourceId: '40000003', source: 'Oracle\'s Reflection', id: '9D0A', seconds: 5.7 },
  { t: 15.1, type: 'StartsUsingExtra', sourceId: '40000010', id: '9D06', x: 100, y: 84, heading: 0 },
  { t: 15.1, type: 'StartsUsingExtra', sourceId: '40000011', id: '9D06', x: 100, y: 116, heading: 0 },
  ...['Melee One', 'Melee Two', 'Ranged One', 'Caster One'].map((n): Event => ({ t: 16, type: 'HeadMarker', ...on(n), id: '0159' })),
];
await scene('Diamond Dust', 'Melee One', diamondDust, ['FRU P2 Diamond Dust', 'FRU P2 House of Light/Frigid Stone']);

// Ultimate Relativity: starts at its own cast.
const relativity: Event[] = [
  { t: 1, type: 'StartsUsing', ...oracle, id: '9D4A', seconds: 9.7 },
  ...([['Melee One', '997', 11], ['Melee Two', '997', 11], ['Ranged One', '997', 21], ['Caster One', '997', 31],
    ['Tank One', '997', 31], ['Healer One', '997', 31], ['Tank Two', '997', 11], ['Healer Two', '99E', 21]] as [string, string, number][])
    .map(([name, effect, seconds]) => gains(12, effect, name, seconds)),
];
await scene('Ultimate Relativity', 'Melee One', relativity, ['FRU P3 Ultimate Relativity AoE', 'FRU P3 Ultimate Relativity Initial Debuff']);

// Light Rampant, puddles on two.
await scene('Light Rampant', 'Ranged One', [
  { t: 3, type: 'StartsUsing', ...usurper, id: '9D14', seconds: 4.7 },
  { t: 8.7, type: 'HeadMarker', ...on('Ranged One'), id: '0177' },
  { t: 8.7, type: 'HeadMarker', ...on('Healer One'), id: '0177' },
  { t: 32, type: 'StartsUsing', ...usurper, id: '9D1C', seconds: 4.7 },
], ['FRU P2 Light Rampant Setup', 'FRU P2 Light Rampant Banish III']);

// Darklit Dragonsong: starts at its own cast, both bosses casting.
await scene('Darklit Dragonsong', 'Tank One', [
  { t: 16, type: 'StartsUsing', ...usurper, id: '9D2F', seconds: 4.7 },
  { t: 16, type: 'StartsUsing', ...oracle, id: '9D6D', seconds: 4.7 },
  ...([['Tank One', 'Melee One'], ['Melee One', 'Healer One'], ['Healer One', 'Ranged One'], ['Ranged One', 'Tank One']] as [string, string][])
    .map(([a, b]): Event => ({ t: 22, type: 'Tether', sourceId: id(a), source: a, ...on(b), id: '006E' })),
  { t: 33, type: 'StartsUsing', ...oracle, id: '9D60', seconds: 2.7 },
], ['FRU P4 Darklit Dragonsong', 'FRU P4 Darklit Tower / Bait']);

// The user file: every chain shape, seen by every player, with roles from the party list, from the
// job lookup, and from neither.
check(userSet.zoneId === fru.zoneId, 'the user file is for the same zone');
const jobIds: Record<string, number> = { tank: 21, healer: 24, dps: 22 };
const healerCall = async (me: string, loop: string[], partyKnown: boolean, lookup: boolean) => {
  page.callOverlayHandler = (msg: Any) =>
    Promise.resolve({ combatants: lookup ? msg.names.map((n: string) => ({ Name: n, Job: jobIds[roles[n] as string] })) : [] });
  const calls = await play(me, [
    { t: 16, type: 'StartsUsing', ...usurper, id: '9D2F', seconds: 4.7 },
    ...loop.map((a, i): Event => {
      const b = loop[(i + 1) % loop.length] as string;
      return { t: 22, type: 'Tether', sourceId: id(a), source: a, ...on(b), id: '006E' };
    }),
  ], partyKnown);
  return calls.filter((c) => c.startsWith('User FRU')).map((c) => c.split(': ')[1]);
};
const [T, H, A, B] = ['Tank One', 'Healer One', 'Melee One', 'Ranged One'] as [string, string, string, string];
const wrong: string[] = [];
let tried = 0;
console.log('');
for (const loop of [[T, A, H, B], [T, H, A, B], [T, A, B, H]]) {
  for (const me of names) {
    const i = loop.indexOf(me);
    const partners = [loop[(i + 3) % 4], loop[(i + 1) % 4]];
    const expected = i < 0 || me === H ? [] : [partners.includes(H) ? `Chained to healer (${H})` : 'NOT chained to healer'];
    for (const [partyKnown, lookup] of [[true, false], [false, true]] as [boolean, boolean][]) {
      tried++;
      const got = await healerCall(me, loop, partyKnown, lookup);
      if (JSON.stringify(got) !== JSON.stringify(expected))
        wrong.push(`${me} in ${loop.join('-')}: ${got.join(' / ')}`);
    }
  }
}
check(wrong.length === 0, `chained to a healer or not: ${tried - wrong.length}/${tried} cases right ${wrong.join('; ')}`);
const blind = await healerCall(A, [T, A, H, B], false, false);
check(blind.length === 1 && !/healer \(|NOT/.test(blind[0] ?? ''), `with no roles at all it only names them: ${blind[0]}`);

// The phase hint is what makes these fire, and by itself it must call out nothing.
const without = await play('Melee One', relativity.map((e) => ({ ...e, noHint: true })));
check(!without.some((c) => c.startsWith('FRU P3 Ultimate Relativity Initial Debuff:')), 'without the phase hint that callout stays silent');
const hintOnly = await play('Tank One', [{ t: 0, type: 'StartsUsing', ...usurper, id: '9CF4', seconds: 3 }]);
check(hintOnly.length === 0, 'the phase hint itself makes no callout');

console.log(failed === 0 ? '\nall checks passed' : `\n${failed} checks failed`);
process.exit(failed === 0 ? 0 : 1);
