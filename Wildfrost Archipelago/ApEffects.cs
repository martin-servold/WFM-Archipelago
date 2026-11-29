using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace WildfrostArchipelago
{
    /// <summary>
    /// Filler with an effect: Bling (gain 25-50), traps and boons (decided by the user 2026-10-31).
    /// Bling changes apply during a run; battle effects wait for the player's turn in the next battle
    /// and run through the game's ActionQueue. Each copy is told apart by its index in the slot's
    /// item list, since a reconnect resends every item: the highest index handled and the effects
    /// still waiting are saved in the AP profile. Main thread only.
    /// </summary>
    internal static class ApEffects
    {
        private const string HandledKey = "apEffectsHandled";
        private const string PendingKey = "apEffectsPending";
        private const int BlingMin = 25, BlingMax = 50;
        private const float SlapcrackersHitDelay = 0.66f;

        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            { "bling", "Bling" },
            { "trap:lose_bling", "Bling Thief Trap" },
            { "trap:slapcrackers", "Slapcrackers Trap: one of your rows takes 1 damage x4" },
            { "trap:berry_bell", "Berry Bell Trap: an enemy row gains 1 health" },
            { "trap:demonize", "Demonize Trap: one of your units is Demonized" },
            { "trap:teeth", "Teeth Trap: an enemy gains 1 Teeth" },
            { "boon:slapcrackers", "Slapcrackers Boon: an enemy row takes 1 damage x4" },
            { "boon:pinkberry", "Pinkberry Juice Boon: a unit gains 4 health" },
            { "boon:kill", "Kill Enemy Boon" },
            { "boon:demonize", "Demonize Boon: an enemy is Demonized" },
            // More effects (the user's picks, 2026-11-28/29).
            { "trap:snow", "Snow Trap: one of your units gets 2 Snow" },
            { "trap:ink", "Ink Trap: one of your units gets 2 Ink" },
            { "trap:spice", "Spice Trap: an enemy gets 3 Spice" },
            { "trap:shell", "Shell Trap: an enemy gets 3 Shell" },
            { "trap:wave_bell", "Wave Bell Trap: the next wave comes a turn sooner" },
            { "boon:snow", "Snow Boon: an enemy gets 2 Snow" },
            { "boon:ink", "Ink Boon: an enemy gets 2 Ink" },
            { "boon:spice", "Spice Boon: one of your units gets 3 Spice" },
            { "boon:shell", "Shell Boon: your leader gets 3 Shell" },
        };

        // Effects that can't do anything yet (the wave bell at 1, or with no wave left) are held: the Wave Bell
        // Trap until the bell can count down again, at the latest the next battle. Not saved: a reload is a new
        // battle anyway.
        private static readonly List<string> waiting = new List<string>();
        private static Battle waitingFor;

        // Arrived before the AP profile was loaded (items come in right after login).
        private static readonly List<KeyValuePair<int, string>> unsaved = new List<KeyValuePair<int, string>>();
        private static List<string> pending;

        public static bool IsEffect(string key) => Descriptions.ContainsKey(key);

        public static void Received(string key, int index)
        {
            unsaved.Add(new KeyValuePair<int, string>(index, key));
            Tick();
        }

        public static void Reset()
        {
            unsaved.Clear();
            pending = null;
        }

        /// <summary>Every frame.</summary>
        public static void Tick()
        {
            if (!ApMode.Active) return;
            if (pending == null) pending = SaveSystem.LoadProgressData(PendingKey, new List<string>());

            if (unsaved.Count > 0)
            {
                int handled = SaveSystem.LoadProgressData(HandledKey, 0);
                foreach (var item in unsaved.OrderBy(i => i.Key).Where(i => i.Key > handled))
                {
                    pending.Add(item.Value);
                    handled = item.Key;
                }
                unsaved.Clear();
                SaveSystem.SaveProgressData(HandledKey, handled);
                Save();
            }
            if (pending.Count == 0) return;

            // Bling belongs to a run, and is only changed on the map, where the run is saved straight
            // after: the run's Bling is saved with the campaign, and only at the game's own save points,
            // while the pending list is saved at once, so quitting before the next one lost the Bling.
            var bling = pending.Where(k => k == "bling" || k == "trap:lose_bling").ToList();
            if (bling.Count > 0 && References.Player != null && DeathLinkHandler.OnMap())
            {
                foreach (string key in bling)
                {
                    pending.Remove(key);
                    ChangeBling(key == "bling");
                }
                Campaign.PromptSave();
                Save();
            }

            var battle = Battle.instance;
            if (battle == null || battle.phase != Battle.Phase.Play || !ActionQueue.Empty) return;
            if (waitingFor != battle) { waiting.Clear(); waitingFor = battle; }
            var effects = pending.Where(k => k.StartsWith("trap:") || k.StartsWith("boon:")).Where(k => k != "trap:lose_bling").ToList();
            // A trap or boon this client doesn't know (saved by a newer client) is logged and dropped, so it
            // never reaches the battle's action queue (the user's call, 2026-11-28: resilience).
            foreach (string key in effects.Where(k => !Descriptions.ContainsKey(k)).ToList())
            {
                ArchipelagoMod.Client?.Log($"Unknown effect {key}: skipped (update the Archipelago mod)");
                pending.Remove(key);
                effects.Remove(key);
                Save();
            }
            // A held Wave Bell Trap goes as soon as the bell can count down again: the next wave's countdown in
            // this battle, or the next battle's (the user's call, 2026-11-29).
            if (waiting.Contains("trap:wave_bell") && WaveBell() != null) waiting.RemoveAll(k => k == "trap:wave_bell");
            foreach (string key in waiting) effects.Remove(key);
            if (effects.Count == 0) return;
            foreach (string key in effects)
            {
                pending.Remove(key);
                ActionQueue.Add(new ActionSequence(Run(key)));
            }
            Save();
        }

        private static void Save() => SaveSystem.SaveProgressData(PendingKey, pending);

        private static void ChangeBling(bool gain)
        {
            var player = References.Player;
            int amount = UnityEngine.Random.Range(BlingMin, BlingMax + 1);
            int have = player.data?.inventory?.gold.Value ?? 0;
            if (gain) player.GainGold(amount);
            else player.SpendGold(amount = System.Math.Min(amount, have));
            ArchipelagoMod.Client?.Log(gain ? $"Bling: +{amount}" : $"Bling Thief Trap: -{amount} Bling");
        }

        // Several effects queue at once, and one can end the battle (a trap killing the leader); the
        // rest then ran on through the battle's end, killing and moving units the game was already
        // clearing away, and unloading the battle threw (2026-11-03). Those wait for the next battle.
        // The leader's death only ends the battle once the game gets to it, and a second trap started
        // in between and was used up on nothing (2026-11-03).
        private static bool Over(Battle battle) =>
            Battle.instance != battle || battle.phase != Battle.Phase.Play || !Units(battle.player).Any(IsLeader);

        // The miniboss flag, as the game itself uses: Companion Start's leaders have their own card types
        // (CompanionLeader, ClunkerLeader). Matching the name "Leader" found no leader in those runs, so every
        // effect counted the battle as over, put itself back and was queued again the next frame: a save
        // every frame, and the effect never ran (the user's run, 2026-11-26).
        private static bool IsLeader(Entity entity) => entity.data?.cardType != null && entity.data.cardType.miniboss;

        private static void Requeue(string key)
        {
            if (pending == null) return;
            pending.Add(key);
            Save();
        }

        private static IEnumerator Run(string key)
        {
            var battle = Battle.instance;
            if (battle == null || Over(battle))
            {
                Requeue(key);
                yield break;
            }
            if (key == "trap:wave_bell" && WaveBell() == null)
            {
                Requeue(key);
                waiting.Add(key);
                yield break;
            }
            Announce(key);
            bool landed = false;
            switch (key)
            {
                case "trap:slapcrackers": yield return Slapcrackers(battle, battle.player, () => landed = true); break;
                case "boon:slapcrackers": yield return Slapcrackers(battle, battle.enemy, () => landed = true); break;
                case "trap:berry_bell": AddHealth(RandomRow(battle.enemy, HasHealth).Where(HasHealth), 1); break;
                case "boon:pinkberry": AddHealth(Pick(Units(battle.player).Where(HasHealth)), 4); break;
                case "trap:demonize": yield return Status(Pick(Units(battle.player)), "demonize", "Demonize"); break;
                case "boon:demonize": yield return Status(Pick(Units(battle.enemy)), "demonize", "Demonize"); break;
                case "trap:teeth": yield return Status(Pick(Units(battle.enemy)), "teeth", "Teeth"); break;
                case "trap:snow": yield return Status(Pick(Units(battle.player).Where(CanSnow)), "snow", "Snow", 2); break;
                case "trap:ink": yield return Status(Pick(Units(battle.player)), "ink", "Null", 2); break;
                case "trap:spice": yield return Status(Pick(Units(battle.enemy).Where(HasAttack)), "spice", "Spice", 3); break;
                case "trap:shell": yield return Status(Pick(Units(battle.enemy)), "shell", "Shell", 3); break;
                case "trap:wave_bell": BringWaveCloser(); break;
                case "boon:snow": yield return Status(Pick(Units(battle.enemy).Where(CanSnow)), "snow", "Snow", 2); break;
                case "boon:ink": yield return Status(Pick(Units(battle.enemy)), "ink", "Null", 2); break;
                case "boon:spice": yield return Status(Pick(Units(battle.player).Where(HasAttack)), "spice", "Spice", 3); break;
                case "boon:shell": yield return Status(Units(battle.player).FirstOrDefault(IsLeader), "shell", "Shell", 3); break;
                case "boon:kill":
                    var target = Pick(Units(battle.enemy).Where(e => !IsBossLike(e)));
                    if (target != null) yield return target.Kill(DeathType.Normal);
                    break;
            }
            // The game moves units up into empty slots at the end of each turn (Battle.UpdateBoard).
            // These effects come between turns, so without this a unit they killed left a gap until
            // the player's next card.
            // A Slapcrackers counts as used once any of its hits lands; one that landed none waits.
            if (key.EndsWith(":slapcrackers") && !landed) Requeue(key);
            if (Over(battle)) yield break;
            foreach (var side in new[] { battle.enemy, battle.player })
            {
                if (UpdateBoard.Invoke(battle, new object[] { side }) is IEnumerator update) yield return update;
            }
        }

        private static readonly System.Reflection.MethodInfo UpdateBoard = HarmonyLib.AccessTools.Method(typeof(Battle), "UpdateBoard");

        private static void Announce(string key)
        {
            string text = Descriptions[key] + "!";
            var runner = UnityEngine.Object.FindObjectOfType<ArchipelagoOverlay>();
            if (runner != null) runner.StartCoroutine(ApPatches.ShowPrompt(text));
        }

        private static List<Entity> Units(Character owner) =>
            Battle.GetCardsOnBoard(owner).Where(e => e != null && e.IsAliveAndExists()).ToList();

        private static Entity Pick(IEnumerable<Entity> units)
        {
            var list = units.ToList();
            return list.Count == 0 ? null : list[UnityEngine.Random.Range(0, list.Count)];
        }

        /// <summary>A random row of the side's units; with a filter, only a row holding a unit that passes it.</summary>
        private static List<Entity> RandomRow(Character owner, System.Func<Entity, bool> needs = null)
        {
            var rows = Units(owner).GroupBy(e => Battle.instance.GetRowIndices(e).FirstOrDefault())
                .Where(row => needs == null || row.Any(needs)).ToList();
            return rows.Count == 0 ? new List<Entity>() : rows[UnityEngine.Random.Range(0, rows.Count)].ToList();
        }

        // Clunkers that only have Scrap have no health to raise (seen by players, 2026-11-02): health
        // effects pick a unit, or a row, that has some.
        private static bool HasHealth(Entity entity) => entity.data != null && entity.data.hasHealth;

        // Bosses, small bosses (Frost Guardian, Bam/Boo) and minibosses (leaders) are never picked.
        private static bool IsBossLike(Entity entity)
        {
            var type = entity.data?.cardType;
            return type != null && (type.miniboss || type.name == "Boss" || type.name == "BossSmall" || type.name == "Miniboss" || type.name == "Leader");
        }

        // Aimless: each of the four hits picks a unit in the row anew. No attacker, so nothing
        // retaliates (Teeth and the like hit back at the attacker).
        private static IEnumerator Slapcrackers(Battle battle, Character owner, System.Action landed)
        {
            var row = RandomRow(owner);
            for (int i = 0; i < 4; i++)
            {
                if (Over(battle)) yield break;
                var target = Pick(row.Where(e => e != null && e.IsAliveAndExists()));
                if (target == null) yield break;
                // Spaced out like the card's own hits, so each one reads on its own.
                if (i > 0) yield return new UnityEngine.WaitForSeconds(SlapcrackersHitDelay);
                landed();
                yield return new Hit(null, target, 1) { canRetaliate = false }.Process();
            }
        }

        private static void AddHealth(IEnumerable<Entity> units, int amount)
        {
            foreach (var unit in units.Where(u => u != null))
            {
                unit.hp.max += amount;
                unit.hp.current += amount;
                unit.PromptUpdate();
            }
        }

        private static void AddHealth(Entity unit, int amount)
        {
            if (unit != null) AddHealth(new[] { unit }, amount);
        }

        private static IEnumerator Status(Entity target, string type, string name, int amount = 1)
        {
            if (target == null || !target.IsAliveAndExists()) yield break;
            var effects = AddressableLoader.GetGroup<StatusEffectData>("StatusEffectData");
            var data = effects.FirstOrDefault(s => s != null && s.name == name) ?? effects.FirstOrDefault(s => s != null && s.type == type);
            if (data == null)
            {
                ArchipelagoMod.Client?.LogDebug($"No status effect {name} found");
                yield break;
            }
            yield return StatusEffectSystem.Apply(target, null, data, amount);
        }

        // Snow immunity (StatusEffectImmuneToX) caps Snow at one stack: an immune unit already Snowed would just
        // drop it, so it isn't a target; one without Snow still takes its one stack (the user's call, 2026-11-29:
        // those are often the most important to Snow).
        // Snow stops a counter, so a unit without one (most clunkers) isn't a target either (the user's call, 2026-11-29).
        private static bool CanSnow(Entity entity) =>
            entity.counter.max > 0
            && !(entity.statusEffects != null
              && entity.statusEffects.Any(s => s is StatusEffectImmuneToX && HarmonyLib.Traverse.Create(s).Field("immunityType").GetValue<string>() == "snow")
              && entity.statusEffects.Any(s => s != null && s.type == "snow" && s.count > 0));

        // Spice adds to a unit's attack: only units that attack get it.
        private static bool HasAttack(Entity entity) => entity.data != null && entity.data.hasAttack;

        // The enemy wave bell: it counts down 1 each turn and deploys the next wave at 0. Normal battles use
        // WaveDeploySystemOverflow (the bell you can ring early for Bling); WaveDeploySystem is the older one
        // (found in game 2026-11-29: looking only for that one, the trap never found a bell). Null when there's
        // no wave left, or the bell is at 1 already (one less is the same turn).
        private static UnityEngine.MonoBehaviour WaveBell()
        {
            foreach (var bell in new UnityEngine.MonoBehaviour[]
                     { UnityEngine.Object.FindObjectOfType<WaveDeploySystemOverflow>(), UnityEngine.Object.FindObjectOfType<WaveDeploySystem>() })
            {
                if (bell == null) continue;
                var t = HarmonyLib.Traverse.Create(bell);
                if (!t.Field("inBattle").GetValue<bool>()) continue;
                var waves = bell is WaveDeploySystemOverflow
                    ? t.Field("waves").GetValue<List<BattleWaveManager.Wave>>()
                    : t.Field("waveManager").GetValue<BattleWaveManager>()?.list;
                if (waves == null || t.Field("currentWave").GetValue<int>() >= waves.Count) continue;
                return t.Field("counter").GetValue<int>() > 1 ? bell : null;
            }
            return null;
        }

        private static void BringWaveCloser()
        {
            var bell = WaveBell();
            if (bell == null) return;
            var t = HarmonyLib.Traverse.Create(bell);
            // Its own SetCounter: the number shown, and the Overflow bell's glow when the wave is next turn.
            t.Method("SetCounter", t.Field("counter").GetValue<int>() - 1).GetValue();
        }
    }
}
