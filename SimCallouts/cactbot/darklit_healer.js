// Futures Rewritten, Darklit Dragonsong: says whether you are chained to a healer.
// Goes in the raidboss folder of your cactbot user directory. Reload the overlay afterwards.
// To check that it is loaded, type this in the game chat, anywhere:  /echo healer test
// Healers and players without a chain hear nothing: cactbot's own callout covers them.

// Kept here rather than in cactbot's data, which it clears whenever combat starts or ends.
let darklitStarted = 0;
let chainedTo = [];

// What AsuMech calls its simulated players.
const simulatedRoles = {
  'Warrior': 'tank',
  'Paladin': 'tank',
  'White Mage': 'healer',
  'Scholar': 'healer',
  'Dragoon': 'dps',
  'Monk': 'dps',
  'Bard': 'dps',
  'Black Mage': 'dps',
};

const lookUpRoles = async (names) => {
  const roles = {};
  try {
    const lookup = window.callOverlayHandler({ call: 'getCombatants', names: names });
    const giveUp = new Promise((resolve) => setTimeout(resolve, 500));
    const found = await Promise.race([lookup, giveUp]);
    for (const player of found?.combatants ?? []) {
      if (player.Job)
        roles[player.Name] = Util.jobToRole(Util.jobEnumToJob(player.Job));
    }
  } catch (e) {
    console.log('Darklit healer callout: job lookup failed', e);
  }
  return roles;
};

Options.Triggers.push({
  zoneId: ZoneId.FuturesRewrittenUltimate,
  triggers: [
    {
      id: 'User FRU P4 Darklit Start',
      type: 'StartsUsing',
      netRegex: { id: '9D6D', capture: false }, // Darklit Dragonsong
      run: () => {
        darklitStarted = Date.now();
        chainedTo = [];
      },
    },
    {
      id: 'User FRU P4 Darklit Chain Collect',
      type: 'Tether',
      netRegex: { id: '006E' }, // Refulgent Chain, also used by Light Rampant
      condition: (data, matches) => [matches.source, matches.target].includes(data.me),
      run: (data, matches) => chainedTo.push(matches.source === data.me ? matches.target : matches.source),
    },
    {
      id: 'User FRU P4 Darklit Chained To Healer',
      type: 'Tether',
      netRegex: { id: '006E' },
      condition: (data, matches) =>
        Date.now() - darklitStarted < 15000 && data.role !== 'healer' && [matches.source, matches.target].includes(data.me),
      delaySeconds: 0.3, // until both of your chains are in
      durationSeconds: 9,
      suppressSeconds: 10,
      promise: async (data) => {
        const roles = Object.fromEntries(
          chainedTo.map((name) => [name, data.party.nameToRole_[name] ?? simulatedRoles[name]]),
        );
        const unknown = chainedTo.filter((name) => !roles[name]);
        data.userDarklitRoles = unknown.length > 0 ? { ...roles, ...await lookUpRoles(unknown) } : roles;
      },
      alertText: (data, _matches, output) => {
        const roles = data.userDarklitRoles;
        const healer = chainedTo.find((name) => roles[name] === 'healer');
        if (healer)
          return output.healer({ player: data.party.member(healer) });
        if (chainedTo.length === 2 && chainedTo.every((name) => roles[name]))
          return output.noHealer();
        // Never guess: with a role or a chain missing, just name who you are chained to.
        return output.unknown({ players: chainedTo.map((name) => data.party.member(name)) });
      },
      // Change the wording here.
      outputStrings: {
        healer: 'Chained to healer (${player})',
        noHealer: 'NOT chained to healer',
        unknown: 'Chained to ${players}',
      },
    },
  ],
});

Options.Triggers.push({
  zoneId: ZoneId.MatchAll,
  triggers: [
    {
      id: 'User Darklit Healer Test',
      type: 'GameLog',
      netRegex: { code: '0038', line: 'healer test.*?', capture: false },
      alertText: (_data, _matches, output) => output.loaded(),
      outputStrings: { loaded: 'Healer callout is loaded' },
    },
  ],
});
