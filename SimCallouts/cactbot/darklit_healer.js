// Futures Rewritten, Darklit Dragonsong: says whether you are chained to a healer.
// Goes in the raidboss folder of your cactbot user directory. Reload the overlay afterwards.
// Healers and players without a chain hear nothing: cactbot's own callout covers them.

Options.Triggers.push({
  zoneId: ZoneId.FuturesRewrittenUltimate,
  triggers: [
    {
      id: 'User FRU P4 Darklit Chained To Healer',
      type: 'Tether',
      netRegex: { id: '006E' }, // Refulgent Chain
      condition: (data, matches) =>
        data.phase === 'p4-dld' && data.role !== 'healer' && [matches.source, matches.target].includes(data.me),
      delaySeconds: 0.3, // until both of your chains are in
      durationSeconds: 9,
      suppressSeconds: 10,
      promise: async (data) => {
        const partners = data.p4DarklitTethers[data.me] ?? [];
        data.userDarklitRoles = Object.fromEntries(partners.map((name) => [name, data.party.nameToRole_[name]]));
        if (partners.every((name) => data.userDarklitRoles[name]))
          return;
        // A simulated party may be missing from the party list, but its jobs can be looked up.
        const found = await window.callOverlayHandler({ call: 'getCombatants', names: partners });
        for (const player of found?.combatants ?? []) {
          if (player.Job)
            data.userDarklitRoles[player.Name] ??= Util.jobToRole(Util.jobEnumToJob(player.Job));
        }
      },
      alertText: (data, _matches, output) => {
        const partners = Object.keys(data.userDarklitRoles ?? {});
        const healer = partners.find((name) => data.userDarklitRoles[name] === 'healer');
        if (healer)
          return output.healer({ player: data.party.member(healer) });
        if (partners.length === 2 && partners.every((name) => data.userDarklitRoles[name]))
          return output.noHealer();
        // Never guess: with a role or a chain missing, just name who you are chained to.
        return output.unknown({ players: partners.map((name) => data.party.member(name)) });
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
