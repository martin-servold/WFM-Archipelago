using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace WildfrostArchipelago
{
    /// <summary>
    /// The pool takeover. Each patch only acts while ApMode.Active (the AP profile is loaded), so the
    /// player's own profiles stay vanilla. The decisions themselves live in ApMode.
    /// </summary>
    internal static class ApPatches
    {
        // CharacterRewards.RemoveLockedCards strips these from the run's reward pools at campaign
        // start and load. Vanilla returns the tail of an unlock-ordered list; AP returns every card
        // not yet received. Cards received mid-run join the run's pools at once (ApMode.AddToRun).
        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetLockedItems))]
        private static class LockedItems
        {
            private static void Postfix(ref List<string> __result)
            {
                if (ApMode.Active) __result = ApMode.LockedCards("Item");
            }
        }

        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetLockedCompanions))]
        private static class LockedCompanions
        {
            private static void Postfix(ref List<string> __result)
            {
                if (ApMode.Active) __result = ApMode.LockedCards("Companion");
            }
        }

        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetLockedCharms))]
        private static class LockedCharms
        {
            private static void Postfix(ref List<string> __result)
            {
                if (ApMode.Active) __result = ApMode.LockedCards("Charm");
            }
        }

        // Tribe select and the town hall flags. Tribe select removes the locked classes from the game
        // mode's own ClassData list by object, and those are other instances than References.Classes
        // (Clunk stayed selectable), so every loaded instance of a locked tribe is returned.
        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetLockedClasses))]
        private static class LockedClasses
        {
            private static void Postfix(ref List<ClassData> __result)
            {
                if (!ApMode.Active) return;
                __result = References.Classes
                    .Concat(AddressableLoader.GetGroup<ClassData>("ClassData"))
                    .Concat(AddressableLoader.GetGroup<GameMode>("GameMode").SelectMany(m => m.classes ?? new ClassData[0]))
                    .Where(c => c != null && ApMode.TribeLocked(c.name))
                    .Distinct()
                    .ToList();
            }
        }

        // Vanilla reads petHutUnlocks; Wolfie (Snoof) has no unlock and is always there, except in seeds
        // that made it an item (ApMode.PetUnlocked). With no pet, the run starts without one (Gain).
        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetUnlockedPets))]
        private static class UnlockedPets
        {
            private static void Postfix(ref string[] __result)
            {
                if (!ApMode.Active) return;
                __result = MetaprogressionSystem.GetPetDict()
                    .Where(p => ApMode.PetUnlocked(p.Key, p.Value))
                    .Select(p => p.Key)
                    .ToArray();
            }
        }

        // Inside the pet house, a pet without an unlock (Snoof) is always shown, since vanilla always has
        // it; under AP it's an item (seen 2026-11-02). Once the cards are dealt, one not received is
        // taken out of its slot, and the slot gets back the empty look the locked ones have.
        [HarmonyPatch(typeof(PetHutSequence), "CreateCards")]
        private static class PetHutLockedPets
        {
            private static void Postfix(PetHutSequence __instance, ref IEnumerator __result)
            {
                if (ApMode.Active) __result = ThenHideLocked(__result, __instance);
            }

            private static IEnumerator ThenHideLocked(IEnumerator deal, PetHutSequence hut)
            {
                yield return deal;
                var slots = Traverse.Create(hut).Field("cardSlots").GetValue<CardContainer[]>();
                if (slots == null) yield break;
                var pets = MetaprogressionSystem.GetPetDict();
                foreach (var slot in slots.Where(s => s != null))
                {
                    foreach (var card in slot.ToList())
                    {
                        string pet = card?.data?.name;
                        if (pet == null || !pets.TryGetValue(pet, out string unlock) || ApMode.PetUnlocked(pet, unlock)) continue;
                        slot.Remove(card);
                        UnityEngine.Object.Destroy(card.gameObject);
                        var image = slot.GetComponent<UnityEngine.UI.Image>();
                        if (image != null) image.enabled = true;
                    }
                }
            }
        }

        // The pet house's flag in town shows "selectedPet" as a place in the full pet list (GetPetDict
        // order: Snoof, Booshu, Loki, ...), but Gain saves the pet's place among the unlocked ones. In
        // vanilla pets unlock in list order, so the two agree; under AP any mix can be unlocked, and a
        // lone Loki (place 0 of 1) showed Snoof's flag (seen 2026-11-02). Saved as its place in the
        // full list instead.
        [HarmonyPatch(typeof(SelectStartingPet), nameof(SelectStartingPet.Gain))]
        private static class PetHutFlag
        {
            private static void Postfix(SelectStartingPet __instance)
            {
                if (!ApMode.Active || __instance.selectedPetIndex < 0) return;
                var pets = Traverse.Create(__instance).Field("pets").GetValue<List<Entity>>();
                string pet = pets != null && __instance.selectedPetIndex < pets.Count ? pets[__instance.selectedPetIndex]?.data?.name : null;
                int place = MetaprogressionSystem.GetPetDict().Keys.ToList().IndexOf(pet);
                if (place >= 0) SaveSystem.SaveProgressData("selectedPet", place);
            }
        }

        // Everything else that asks "is X unlocked" (special map events, buildings, IsUnlocked)
        // reads this list.
        [HarmonyPatch(typeof(MetaprogressionSystem), nameof(MetaprogressionSystem.GetUnlockedList))]
        private static class UnlockedList
        {
            private static void Postfix(ref List<string> __result)
            {
                if (ApMode.Active) __result = ApMode.UnlockedList(__result ?? new List<string>());
            }
        }

        // Shroomers, Spikers, Bombers (Tribe 1) and Baby Berries, Inkers, Mimiks (Tribe 2) only
        // appear once their tribe challenge is done. Under AP they're always there, or in seeds from
        // before 0.5.0 once the tribe's item arrives (ApMode.BattleLocked).
        [HarmonyPatch(typeof(BattleLockData), nameof(BattleLockData.IsLocked))]
        private static class BattleLock
        {
            private static bool Prefix(BattleLockData __instance, ref bool __result)
            {
                if (!ApMode.Active) return true;
                bool? locked = ApMode.BattleLocked(__instance.linkToChallenge?.name);
                if (locked == null) return true;
                __result = locked.Value;
                return false;
            }
        }

        // CheckSave writes each completed challenge's reward into `unlocked` (ignored under AP by
        // UnlockedList) and `townNew`, which plays the town's "new unlock" pop-ups. Drop the pop-ups
        // for rewards the multiworld controls, since they unlock nothing.
        [HarmonyPatch(typeof(ChallengeSystem), "CheckSave")]
        private static class ChallengeRewards
        {
            private static void Postfix()
            {
                if (!ApMode.Active) return;
                var townNew = SaveSystem.LoadProgressData("townNew", new List<string>());
                if (townNew.RemoveAll(ApMode.IsControlledUnlock) > 0) SaveSystem.SaveProgressData("townNew", townNew);
            }
        }

        // Nothing is unlocked at the start of a seed, so a run's reward pools can be empty. A charm
        // node then throws while the map is set up (it reads the name of the charm it didn't draw),
        // so does the Charm Shop event (one item and charms), and item and companion nodes would
        // offer nothing. While a pool the node needs has no card left this run, the node becomes a
        // Bling node instead, remembering what it was ("apWas").
        // Nodes draw when they're entered, not when the map is made (the user's call, 2026-11-02): the
        // map rolls every node at run start, and with a few cards in a pool the shops and boss rewards
        // took them all before any charm node was reached. So a roll at map setup puts its cards back
        // into the deck at once (unseen), and EnterNodeReroll rolls the node again on entry, marking it
        // drawn ("apDrawn"). Every reward node is marked as one ("apCards").
        [HarmonyPatch]
        private static class EmptyPoolNodes
        {
            private static readonly Dictionary<System.Type, string[]> PoolsOfNode = new Dictionary<System.Type, string[]>
            {
                { typeof(CampaignNodeTypeCharm), new[] { "Charms" } },
                { typeof(CampaignNodeTypeCharmShop), new[] { "Items", "Charms" } },
                { typeof(CampaignNodeTypeItem), new[] { "Items" } },
                { typeof(CampaignNodeTypeCompanion), new[] { "Units" } },
                // Shops cope with empty pools (they show fewer things), so they only get re-rolled.
                { typeof(CampaignNodeTypeShop), new string[0] },
                { typeof(CampaignNodeTypeClunkShop), new string[0] },
            };

            private static IEnumerable<MethodBase> TargetMethods() =>
                PoolsOfNode.Keys.Select(t => (MethodBase)AccessTools.Method(t, "SetUp"));

            /// <summary>Whether a node of this type would roll for real now, rather than become Bling.</summary>
            public static bool CanFill(CampaignNodeType type) =>
                type == null || HasForcedCards(type) || !PoolsOfNode.TryGetValue(type.GetType(), out string[] pools) || pools.All(HasCardsLeft);

            // Some item nodes always give a set card (the Lumin Vase pieces), drawing only the rest
            // of their choices from the pool. They have something to give even with the pool empty.
            private static readonly AccessTools.FieldRef<CampaignNodeTypeItem, List<CardData>> Forced =
                AccessTools.FieldRefAccess<CampaignNodeTypeItem, List<CardData>>("force");

            private static bool HasForcedCards(CampaignNodeType type) =>
                type is CampaignNodeTypeItem item && Forced(item)?.Count > 0;

            /// <summary>Set while a re-roll that must keep its node type (it holds a secret card) sets up.</summary>
            public static bool KeepType;

            /// <summary>Set while a node draws on entry: what it draws is shown, so it stays out of the deck.</summary>
            public static bool AtEntry;

            // __state is the node type it stood in for, when it became a Bling node.
            private static bool Prefix(CampaignNodeType __instance, CampaignNode node, ref IEnumerator __result, out string __state)
            {
                __state = null;
                if (!ApMode.Active || KeepType || CanFill(__instance)) return true;
                var gold = FindNodeType("CampaignNodeGold");
                if (gold == null) return true;
                SwapType(node, gold);
                __state = __instance.name;
                __result = gold.SetUp(node);
                return false;
            }

            // SetUp ends by assigning a new node.data, so the marks are written once it has run.
            private static void Postfix(CampaignNodeType __instance, CampaignNode node, ref IEnumerator __result, string __state)
            {
                if (ApMode.Active && PoolsOfNode.ContainsKey(__instance.GetType())) __result = Mark(__result, node, __state ?? __instance.name, KeepType, AtEntry);
            }

            // The map sets up all its nodes at once, so every node's check above can pass before any
            // of them draws, and the last ones to draw then find the deck empty (the charm node
            // indexes its draw without checking; item and companion nodes just come up empty). Such a
            // node becomes Bling after all, unless it must keep its type (a re-roll holding a secret card).
            private static IEnumerator Mark(IEnumerator setUp, CampaignNode node, string type, bool keepType, bool atEntry)
            {
                bool swapped = node.type.name != type;
                bool drewNothing = false;
                while (true)
                {
                    object current;
                    try
                    {
                        if (!setUp.MoveNext()) break;
                        current = setUp.Current;
                    }
                    catch (System.IndexOutOfRangeException) when (!swapped)
                    {
                        drewNothing = true;
                        break;
                    }
                    yield return current;
                }
                if (!swapped && !keepType && node.data != null && EnterNodeReroll.HoldsNothing(node)) drewNothing = true;
                var gold = drewNothing ? FindNodeType("CampaignNodeGold") : null;
                if (gold != null)
                {
                    ArchipelagoMod.Client?.LogDebug($"No {Describe(type)} left for this node when it drew: it gives Bling instead");
                    SwapType(node, gold);
                    swapped = true;
                    yield return gold.SetUp(node);
                }
                string was = swapped ? type : null;
                if (node.data == null) node.data = new Dictionary<string, object>();
                node.data[RolledKey] = true;
                if (was != null) node.data[WasKey] = was;
                if (atEntry) node.data[DrawnKey] = true;
                else ReturnToDeck(EnsurePools(), NamesIn(node));
            }
        }

        private const string RolledKey = "apCards";
        private const string WasKey = "apWas";
        private const string DrawnKey = "apDrawn";

        private static HashSet<string> NamesIn(CampaignNode node)
        {
            var names = new HashSet<string>();
            foreach (var value in node.data?.Values ?? Enumerable.Empty<object>()) CollectNames(value, names, 0);
            return names;
        }

        // A boss rolls its rewards with the map too (and so does the Final Boss, a battle node with
        // hasRewards); like the reward nodes, those go back into the deck, and the boss draws them
        // again when its fight is entered (EnterNodeReroll).
        [HarmonyPatch(typeof(CampaignNodeTypeBoss), nameof(CampaignNodeTypeBoss.GetRewards), typeof(CampaignNode))]
        private static class BossRewardsOnEntry
        {
            private static void Postfix(CampaignNode node)
            {
                if (!ApMode.Active || node?.data == null) return;
                if (EmptyPoolNodes.AtEntry) node.data[DrawnKey] = true;
                else ReturnToDeck(EnsurePools(), NamesIn(node));
            }
        }

        /// <summary>
        /// At 10 storm points AddSecretCardsSystem puts the Lumin Vase pieces (Broken Vase, Lumin
        /// Goop) into rolled nodes once the map is made and makes those nodes glow: in place of one of
        /// an item node's cards, of a shop's item without charms, or of a Charm Shop card. Under AP
        /// that went wrong three ways (all found 2026-10-31): a re-roll threw the piece away; a shop
        /// with no plain item (few item cards yet) got nothing; and an item node that rolled no cards
        /// threw. So a re-roll keeps its piece, the placement makes sure the piece landed, and a
        /// glowing node entered without a piece gets the one that is missing from the run.
        /// </summary>
        private static class SecretCards
        {
            private static readonly string[] Known = { "BrokenVase", "LuminSealant" };

            private static HashSet<string> Names()
            {
                var system = UnityEngine.Resources.FindObjectsOfTypeAll<AddSecretCardsSystem>().FirstOrDefault();
                return new HashSet<string>((system != null ? Traverse.Create(system).Field("cardsToAdd").GetValue<string[]>() : null) ?? Known);
            }

            /// <summary>The secret cards this node holds.</summary>
            public static List<string> In(CampaignNode node)
            {
                var names = new HashSet<string>();
                foreach (var value in node.data?.Values ?? Enumerable.Empty<object>()) CollectNames(value, names, 0);
                return names.Where(Names().Contains).ToList();
            }

            /// <summary>
            /// Into the node, as the game does: an item node gets it added while it has fewer cards
            /// than its choices, otherwise in place of a card (one without charms if there is one);
            /// a shop in place of a plain item, or as an extra one; a Charm Shop in place of a card.
            /// </summary>
            public static void PutBack(CampaignNode node, string card, string message)
            {
                if (In(node).Contains(card)) return;
                var data = AddressableLoader.Get<CardData>("CardData", card);
                if (data == null) return;
                if (node.data.TryGetValue("shopData", out object shopValue) && shopValue is ShopRoutine.Data shop)
                    IntoShop(shop, data);
                else if (node.data.TryGetValue("data", out object charmValue) && charmValue is EventRoutineCharmShop.Data charmShop)
                    IntoCharmShop(charmShop, data);
                else if (node.type is CampaignNodeTypeItem || node.type is CampaignNodeTypeCurseItems)
                    IntoCards(node, card);
                else
                    return;
                ArchipelagoMod.Client?.LogDebug(string.Format(message, data.title));
            }

            private static void IntoCards(CampaignNode node, string card)
            {
                var cards = node.data.TryGetValue("cards", out object value) && value is SaveCollection<string> list
                    ? (list.collection ?? new string[0]).ToList()
                    : new List<string>();
                int choices = Traverse.Create(node.type).Field("choices").GetValue<int>();
                if (cards.Count < System.Math.Max(choices, 1))
                {
                    cards.Add(card);
                }
                else
                {
                    var free = Enumerable.Range(0, cards.Count).Where(i => !node.data.ContainsKey($"upgrades{i}")).ToList();
                    var options = free.Count > 0 ? free : Enumerable.Range(0, cards.Count).ToList();
                    int index = options[UnityEngine.Random.Range(0, options.Count)];
                    cards[index] = card;
                    node.data.Remove($"upgrades{index}");
                }
                node.data["cards"] = new SaveCollection<string>(cards.ToArray());
            }

            private static void IntoShop(ShopRoutine.Data shop, CardData card)
            {
                if (shop.items == null) shop.items = new List<ShopRoutine.Item>();
                var item = new ShopRoutine.Item("Items", card, 0, UnityEngine.Random.Range(0.8f, 1.2f));
                var plain = Enumerable.Range(0, shop.items.Count)
                    .Where(i => shop.items[i].category == "Items" && !(shop.upgrades != null && i < shop.upgrades.Count && shop.upgrades[i]?.Length > 0))
                    .ToList();
                if (plain.Count > 0)
                {
                    int index = plain[UnityEngine.Random.Range(0, plain.Count)];
                    item.priceFactor = shop.items[index].priceFactor;
                    shop.items[index] = item;
                    return;
                }
                // Charms on shop items are kept by index, so a new one gets none.
                if (shop.upgrades != null && shop.upgrades.Count == shop.items.Count) shop.upgrades.Add(new string[0]);
                shop.items.Add(item);
            }

            private static void IntoCharmShop(EventRoutineCharmShop.Data shop, CardData card)
            {
                if (shop.cards == null) shop.cards = new List<EventRoutineCharmShop.UpgradedCard>();
                var upgraded = new EventRoutineCharmShop.UpgradedCard
                {
                    cardDataName = card.name,
                    upgradeNames = new string[0],
                    price = UnityEngine.Mathf.RoundToInt(card.value * UnityEngine.Random.Range(0.8f, 1.2f)),
                    priceFactor = 1f,
                    purchased = false,
                };
                if (shop.cards.Count > 0) shop.cards[UnityEngine.Random.Range(0, shop.cards.Count)] = upgraded;
                else shop.cards.Add(upgraded);
            }

            /// <summary>A glowing node without a piece gets the one missing from the run, if any.</summary>
            public static void Repair(CampaignNode node)
            {
                if (!node.glow || node.cleared || In(node).Count > 0) return;
                var given = CardsGivenOut();
                if (given.Contains("LuminVase")) return;
                string missing = Names().FirstOrDefault(c => !given.Contains(c));
                if (missing != null) PutBack(node, missing, "This glowing node had lost its {0}: put back");
            }

            // The placement: an item node with no cards threw before placing anything (and stopped
            // the other piece too), and a shop without a plain item got nothing.
            [HarmonyPatch(typeof(AddSecretCardsSystem), "AddCardToNode")]
            private static class Placement
            {
                private static System.Exception Finalizer(System.Exception __exception, CampaignNode node, string cardName)
                {
                    if (!ApMode.Active || node?.data == null) return __exception;
                    if (__exception != null && !(__exception is System.ArgumentOutOfRangeException || __exception is System.IndexOutOfRangeException))
                        return __exception;
                    PutBack(node, cardName, "Placed {0} in a glowing node (the game couldn't)");
                    return null;
                }
            }
        }

        /// <summary>
        /// The scripts of the storm bells rung this run (Campaign.Data.Modifiers' setup and start scripts).
        /// Some change the map's shops and reward nodes once it's made, which drawing on entry undoes:
        /// ScriptAdjustShopPrices and ScriptChangeShopPrices set a shop's crown, charm and item prices
        /// (crowns going up with each one bought; found by the user 2026-11-08, crowns stayed 75), so a
        /// re-rolled node gets them run again on it alone.
        /// </summary>
        internal static class BellScripts
        {
            public static IEnumerable<T> Active<T>() where T : Script =>
                Campaign.Data?.Modifiers?.Where(m => m != null).OrderBy(m => m.scriptPriority)
                    .SelectMany(m => (m.setupScripts ?? new Script[0]).Concat(m.startScripts ?? new Script[0])).OfType<T>()
                ?? Enumerable.Empty<T>();

            /// <summary>Runs this run's scripts of a type on one node: they go over Campaign.nodes, so that list holds only it meanwhile.</summary>
            public static void RunOn<T>(CampaignNode node) where T : Script
            {
                var campaign = References.Campaign;
                if (campaign?.nodes == null || node == null) return;
                foreach (var script in Active<T>().ToList())
                {
                    var nodes = campaign.nodes;
                    campaign.nodes = new List<CampaignNode> { node };
                    try
                    {
                        Drain(script.Run());
                        ArchipelagoMod.Client?.LogDebug($"Ran the storm bell's {typeof(T).Name} on the re-rolled {Describe(node.type?.name)} node");
                    }
                    catch (System.Exception e)
                    {
                        ArchipelagoMod.Client?.LogDebug($"{typeof(T).Name} on the re-rolled node failed: {e.Message}");
                    }
                    finally
                    {
                        campaign.nodes = nodes;
                    }
                }
            }

            private static void Drain(IEnumerator routine)
            {
                while (routine != null && routine.MoveNext())
                    if (routine.Current is IEnumerator inner) Drain(inner);
            }
        }

        /// <summary>
        /// The storm bell that curses card rewards (ScriptDowngradeCardRewards) puts negative charms on
        /// cards in the nodes' saved data once the map is made: "upgrades&lt;i&gt;" for an item or companion
        /// node's i-th card, ShopRoutine.Data.upgrades for a shop, UpgradedCard.upgradeNames for the Charm
        /// Merchant. Drawing on entry rolls the node again and lost them (found by the user 2026-11-08,
        /// as with the cursed crowns). The re-rolled node gets as many again, placed by the bell's own
        /// script (TryAddDowngrade with its PopulatePool, the vanilla rules for which charm goes on which
        /// card), so which curses they are can change (the user's call). Any the node can't take go to
        /// another undrawn reward node of the same map tier, as vanilla spreads them over a tier; that
        /// node keeps them through its own re-roll. A curse never takes a node's last clean card.
        /// </summary>
        internal static class CurseCharms
        {
            private static bool IsCurse(string name)
            {
                var upgrade = string.IsNullOrEmpty(name) ? null : AddressableLoader.Get<CardUpgradeData>("CardUpgradeData", name);
                return upgrade != null && upgrade.type == CardUpgradeData.Type.Charm && upgrade.tier < 0;
            }

            private static IEnumerable<string> Names(object value) =>
                value is SaveCollection<string> list ? list.collection ?? new string[0] : value as string[] ?? new string[0];

            /// <summary>How many negative charms are on this node's cards.</summary>
            public static int In(CampaignNode node)
            {
                int count = 0;
                if (node?.data == null) return count;
                foreach (var pair in node.data)
                {
                    if (pair.Key.StartsWith("upgrades")) count += Names(pair.Value).Count(IsCurse);
                    else if (pair.Value is ShopRoutine.Data shop && shop.upgrades != null)
                        count += shop.upgrades.Where(u => u != null).SelectMany(u => u).Count(IsCurse);
                    else if (pair.Value is EventRoutineCharmShop.Data charmShop && charmShop.cards != null)
                        count += charmShop.cards.Where(c => c?.upgradeNames != null).SelectMany(c => c.upgradeNames).Count(IsCurse);
                }
                return count;
            }

            /// <summary>A node's cards (a shop's items) and how many of them have a negative charm.</summary>
            private static (int cards, int cursed) Tally(CampaignNode node)
            {
                if (node.data.TryGetValue("shopData", out object shopValue) && shopValue is ShopRoutine.Data shop && shop.items != null)
                {
                    var items = Enumerable.Range(0, shop.items.Count).Where(i => shop.items[i].category == "Items").ToList();
                    return (items.Count, items.Count(i => shop.upgrades != null && i < shop.upgrades.Count && (shop.upgrades[i] ?? new string[0]).Any(IsCurse)));
                }
                if (node.data.TryGetValue("data", out object charmValue) && charmValue is EventRoutineCharmShop.Data charmShop && charmShop.cards != null)
                    return (charmShop.cards.Count, charmShop.cards.Count(c => (c?.upgradeNames ?? new string[0]).Any(IsCurse)));
                int cards = node.data.TryGetValue("cards", out object list) ? Names(list).Count() : 0;
                return (cards, Enumerable.Range(0, cards).Count(i => node.data.TryGetValue($"upgrades{i}", out object u) && Names(u).Any(IsCurse)));
            }

            // A curse only goes where a clean card is left to pick (the user's call, 2026-11-08): a node
            // showing one card never gets one, as cursing every choice felt unfair. The Charm Merchant is
            // left to vanilla: it holds one card, and its plain charms are there to pick as well.
            private static bool Fair(CampaignNode node)
            {
                if (node.data.TryGetValue("data", out object charmValue) && charmValue is EventRoutineCharmShop.Data) return true;
                var (cards, cursed) = Tally(node);
                return cursed + 1 < cards;
            }

            private static readonly System.Reflection.MethodInfo TryAdd = AccessTools.Method(typeof(ScriptDowngradeCardRewards), "TryAddDowngrade",
                new[] { typeof(CampaignNode), typeof(List<CardUpgradeData>) });
            private static readonly System.Reflection.MethodInfo Pool = AccessTools.Method(typeof(ScriptDowngradeCardRewards), "PopulatePool");

            public static void PutBack(CampaignNode node, int count)
            {
                if (count <= 0 || node?.data == null) return;
                var script = BellScripts.Active<ScriptDowngradeCardRewards>().FirstOrDefault();
                if (script == null || TryAdd == null || Pool == null)
                {
                    ArchipelagoMod.Client?.LogDebug($"The re-rolled node had {count} cursed cards, but the curse script wasn't found to place them again");
                    return;
                }
                var pool = (List<CardUpgradeData>)Pool.Invoke(script, null);
                bool Place(CampaignNode at) => Fair(at) && (bool)TryAdd.Invoke(script, new object[] { at, pool });
                int placed = 0;
                while (placed < count && Place(node)) placed++;
                if (placed > 0) ArchipelagoMod.Client?.LogDebug($"Cursed {placed} cards in the re-rolled node, as the map had");
                if (placed == count) return;
                // Vanilla spreads curses over a map tier's reward nodes: the rest go to the tier's undrawn ones.
                var others = References.Campaign?.nodes?.Where(n => n != null && n != node && !n.cleared && n.data != null
                    && n.areaIndex == node.areaIndex && n.tier == node.tier
                    && n.data.ContainsKey(RolledKey) && !n.data.ContainsKey(DrawnKey)).OrderBy(_ => UnityEngine.Random.value).ToList()
                    ?? new List<CampaignNode>();
                foreach (var other in others)
                {
                    while (placed < count && Place(other))
                    {
                        placed++;
                        ArchipelagoMod.Client?.LogDebug($"A curse the re-rolled node couldn't take went to a {Describe(other.type?.name)} node of the same tier");
                    }
                    if (placed == count) return;
                }
                ArchipelagoMod.Client?.LogDebug($"{count - placed} curses found no card to go on in this tier");
            }
        }

        private static CampaignNodeType FindNodeType(string name) =>
            AddressableLoader.GetGroup<CampaignNodeType>("CampaignNodeType").FirstOrDefault(t => t.name == name);

        // Entering a reward node that hasn't drawn yet rolls it now, from what this run hasn't shown,
        // and a Bling node that stood in for one turns back into it if it can be filled. A stand-in
        // that stays Bling says so, since its map icon shows the node it replaced. A boss draws its
        // rewards when its fight is entered. Cleared nodes are left alone.
        [HarmonyPatch(typeof(Campaign), "EnterNode")]
        private static class EnterNodeReroll
        {
            private static void Postfix(CampaignNode node, ref IEnumerator __result)
            {
                if (!ApMode.Active || node == null || node.cleared || node.data == null) return;
                // Any battle with boss rewards: the Final Boss is a plain battle node with hasRewards,
                // not a CampaignNodeTypeBoss. It kept the bells it rolled with the map, which had gone
                // back into the deck, and offered bells taken at an earlier boss (2026-11-06).
                if (node.type is CampaignNodeTypeBattle && node.data.ContainsKey("rewards") && !node.data.ContainsKey(DrawnKey))
                {
                    DrawBossRewards(node);
                    return;
                }
                bool undrawn = node.data.ContainsKey(RolledKey) && !node.data.ContainsKey(DrawnKey) && !Opened(node);
                if (undrawn)
                {
                    __result = Reroll(node, __result);
                    return;
                }
                SecretCards.Repair(node);
                if (node.data.ContainsKey(WasKey)) __result = AnnounceBling(node, __result);
            }

            // A chest or charm opened (or a shop visited) before the game was quit is saved that way,
            // and continuing enters it again: its cards were already seen, so it keeps them, or a
            // re-roll undid the shop's purchases. (Saves from before draws on entry have no apDrawn.)
            internal static bool Opened(CampaignNode node) =>
                node.data.TryGetValue("open", out object open) && open is bool isOpen && isOpen
                || node.data.TryGetValue("openCount", out object count) && System.Convert.ToInt32(count) > 0;

            // An item or companion node that drew no cards (it drew from the wrong pools before the
            // RunRewards fix, or lost the map setup's race for the last cards) rolls again rather
            // than open empty.
            internal static bool HoldsNothing(CampaignNode node) =>
                (node.type is CampaignNodeTypeItem || node.type is CampaignNodeTypeCompanion)
                && (!node.data.TryGetValue("cards", out object cards) || !(cards is SaveCollection<string> list) || list.Count == 0);

            private static IEnumerator Reroll(CampaignNode node, IEnumerator enter)
            {
                var was = node.data.TryGetValue(WasKey, out object name) ? FindNodeType(name as string) : null;
                var secrets = SecretCards.In(node);
                string crown = ShopCrown(node);
                int curses = CurseCharms.In(node);
                // SetUp replaces node.data; clearing it first keeps old keys from leaking into one that adds.
                node.data.Clear();
                if (was != null) SwapType(node, was);
                // What it rolled with the map already went back into the deck then (Mark), or, in a run
                // continued from a save, the rebuilt pools left it in. Putting it back again here gave
                // out cards shown since, twice (a boss offered charms already in the deck, 2026-11-02).
                EnsurePools();
                ArchipelagoMod.Client?.LogDebug($"Entered this {Describe(node.type.name)} node: it draws now");
                // A node holding a secret card stays what it is even with its pool empty.
                EmptyPoolNodes.KeepType = secrets.Count > 0;
                EmptyPoolNodes.AtEntry = true;
                IEnumerator setUp;
                try
                {
                    setUp = node.type.SetUp(node);
                }
                finally
                {
                    EmptyPoolNodes.KeepType = EmptyPoolNodes.AtEntry = false;
                }
                yield return setUp;
                KeepShopCrown(node, crown);
                // The storm bells' shop prices (the cursed crowns and curses are kept above and below).
                BellScripts.RunOn<ScriptAdjustShopPrices>(node);
                BellScripts.RunOn<ScriptChangeShopPrices>(node);
                CurseCharms.PutBack(node, curses);
                foreach (string card in secrets) SecretCards.PutBack(node, card, "Kept {0} in the re-rolled node");
                SecretCards.Repair(node);
                // The game saved when the leader moved here, before this draw; without a save now, quitting
                // in the node (a shop) and continuing drew it again (found by the user 2026-12-02).
                Campaign.PromptSave();
                yield return AnnounceBling(node, enter);
            }

            // The rewards rolled with the map went back into the deck then (BossRewardsOnEntry); drawn now.
            private static void DrawBossRewards(CampaignNode node)
            {
                EnsurePools();
                string crown = BossCrown(node);
                node.data.Remove("rewards");
                EmptyPoolNodes.AtEntry = true;
                try
                {
                    CampaignNodeTypeBoss.GetRewards(node);
                }
                finally
                {
                    EmptyPoolNodes.AtEntry = false;
                }
                KeepBossCrown(node, crown);
                Campaign.PromptSave();  // as in Reroll: kept if the game is quit in the fight
            }

            // The cursed crowns storm bell (ScriptCurseCrowns) curses crowns once the map is made: a
            // boss's crown reward (BossRewardDataCrown upgradeDataName) and a shop's crown (ShopRoutine
            // crownType). Drawing on entry rolled both again, and a fresh roll is a plain Crown, so
            // cursed crowns never turned up under AP (found by the user 2026-11-07). The crown the map
            // gave the node is kept through the draw.
            private static BossRewardDataCrown.Data CrownReward(CampaignNode node) =>
                node.data.TryGetValue("rewards", out object value) && value is CampaignNodeTypeBoss.RewardData rewards
                    ? rewards.rewards?.OfType<BossRewardDataCrown.Data>().FirstOrDefault()
                    : null;

            private static string BossCrown(CampaignNode node) => CrownReward(node)?.upgradeDataName;

            private static void KeepBossCrown(CampaignNode node, string crown)
            {
                var reward = CrownReward(node);
                if (string.IsNullOrEmpty(crown) || reward == null || reward.upgradeDataName == crown) return;
                ArchipelagoMod.Client?.LogDebug($"Kept the boss's {crown} through the draw (was {reward.upgradeDataName})");
                reward.upgradeDataName = crown;
            }

            private static string ShopCrown(CampaignNode node) =>
                node.data.TryGetValue("shopData", out object value) && value is ShopRoutine.Data shop ? shop.crownType : null;

            private static void KeepShopCrown(CampaignNode node, string crown)
            {
                if (string.IsNullOrEmpty(crown) || node.data == null || !node.data.TryGetValue("shopData", out object value)
                    || !(value is ShopRoutine.Data shop) || shop.crownType == crown) return;
                ArchipelagoMod.Client?.LogDebug($"Kept the shop's {crown} through the re-roll (was {shop.crownType})");
                shop.crownType = crown;
            }

            private static IEnumerator AnnounceBling(CampaignNode node, IEnumerator enter)
            {
                if (node.data.TryGetValue(WasKey, out object was))
                {
                    ArchipelagoMod.Client?.LogDebug($"No {Describe(was as string)} left this run: this node gives Bling instead");
                }
                yield return enter;
            }
        }

        private static readonly Dictionary<string, string> NodeDescriptions = new Dictionary<string, string>
        {
            { "CampaignNodeItem", "item" },
            { "CampaignNodeCompanion", "companion" },
            { "CampaignNodeCharm", "charm" },
            { "CampaignNodeCharmShop", "Charm Merchant" },
            { "CampaignNodeShop", "shop" },
            { "CampaignNodeClunkShop", "Clunk shop" },
        };

        private static string Describe(string nodeType) =>
            nodeType != null && NodeDescriptions.TryGetValue(nodeType, out string text) ? text : nodeType;

        // Just the type. CampaignNode.SetType also resets the node's zone name and hides it again.
        private static void SwapType(CampaignNode node, CampaignNodeType type) =>
            AccessTools.Property(typeof(CampaignNode), nameof(CampaignNode.type)).SetValue(node, type, null);

        // The populator sets up one node of each linked pair and copies its data to the other
        // (CopyData). A stand-in's partner then held Bling data under its reward type, and the
        // continue screen threw reading its cards. The partner becomes Bling too.
        [HarmonyPatch(typeof(CampaignNode), nameof(CampaignNode.CopyData))]
        private static class LinkedStandIn
        {
            private static void Postfix(CampaignNode __instance, CampaignNode otherNode)
            {
                if (ApMode.Active && otherNode?.data != null && otherNode.data.ContainsKey(WasKey) && __instance.type != otherNode.type)
                {
                    SwapType(__instance, otherNode.type);
                }
            }
        }

        // A stand-in gives 1 Bling, not the Bling node's usual roll (decided by the user 2026-11-02): the
        // stand-ins were most of the early Bling, which bought charms and fed the Greed Charm. The amount
        // is read when the node is entered, so it's set then; real Bling nodes keep their roll.
        [HarmonyPatch(typeof(CampaignNodeTypeGold), nameof(CampaignNodeTypeGold.Run))]
        private static class StandInBling
        {
            private const int Amount = 1;

            private static void Prefix(CampaignNode node)
            {
                if (ApMode.Active && node?.data != null && node.data.ContainsKey(WasKey)) node.data["amount"] = Amount;
            }
        }

        // Saves made before that fix: a node with stand-in data loads as the Bling node it is.
        [HarmonyPatch(typeof(CampaignNodeSaveData), nameof(CampaignNodeSaveData.Load))]
        private static class StandInSaveRepair
        {
            private static void Postfix(CampaignNode __result)
            {
                if (!ApMode.Active || __result?.data == null || !__result.data.ContainsKey(WasKey) || __result.type?.name == "CampaignNodeGold") return;
                var gold = FindNodeType("CampaignNodeGold");
                if (gold != null) SwapType(__result, gold);
            }
        }

        // Map icons come from the node type when the map is built. A Bling stand-in shows the node it
        // replaced, so the map looks like vanilla and the node's real contents are a surprise only
        // when there is nothing left to give (EnterNodeReroll says so).
        // Item and companion icons also pick a bigger sprite by how many cards the node holds, and a
        // stand-in holds none, so it showed the small one: it gets the original's card count meanwhile.
        [HarmonyPatch(typeof(MapNew), "CreateNode")]
        private static class StandInIcon
        {
            private static void Prefix(CampaignNode campaignNode, out CampaignNodeType __state)
            {
                __state = null;
                if (!ApMode.Active || campaignNode?.data == null || !campaignNode.data.TryGetValue(WasKey, out object was)) return;
                var original = FindNodeType(was as string);
                if (original == null) return;
                __state = campaignNode.type;
                SwapType(campaignNode, original);
                int cards = CardCount(original);
                if (cards > 0 && !campaignNode.data.ContainsKey(IconCardsKey))
                {
                    campaignNode.data[IconCardsKey] = new SaveCollection<string>(Enumerable.Repeat("Junk", cards).ToArray());
                    lent.Add(campaignNode);
                }
            }

            private static void Postfix(CampaignNode campaignNode, CampaignNodeType __state)
            {
                if (__state == null) return;
                SwapType(campaignNode, __state);
                if (lent.Remove(campaignNode)) campaignNode.data.Remove(IconCardsKey);
            }

            private const string IconCardsKey = "cards";
            private static readonly HashSet<CampaignNode> lent = new HashSet<CampaignNode>();

            // What a real node of this type holds: its choices plus its set cards.
            private static int CardCount(CampaignNodeType type)
            {
                if (!(type is CampaignNodeTypeItem) && !(type is CampaignNodeTypeCompanion)) return 0;
                var t = Traverse.Create(type);
                return t.Field("choices").GetValue<int>() + (t.Field("force").GetValue<List<CardData>>()?.Count ?? 0);
            }
        }

        // Hovering a node shows its label. A reward node's label (a stand-in's: the node it replaced)
        // says when entering it now would give Bling, so the player knows before choosing the path, and
        // a battle's says whether its check for this tribe was sent (CheckMarker). The label's own
        // text is kept, so the added line changes as cards arrive and checks are sent.
        [HarmonyPatch(typeof(MapNode), "Hover")]
        private static class MapLabel
        {
            private static readonly ConditionalWeakTable<TextMeshFitter, string> originalText = new ConditionalWeakTable<TextMeshFitter, string>();

            private static void Postfix(MapNode __instance)
            {
                var node = __instance.campaignNode;
                if (!ApMode.Active || node?.data == null) return;
                string line = StandInLine(node) ?? CheckMarker.LabelLine(node);
                var label = Traverse.Create(__instance).Field("label").GetValue<MapNodeLabel>();
                var fitter = label == null ? null : Traverse.Create(label).Field("textFitter").GetValue<TextMeshFitter>();
                if (fitter == null) return;
                if (!originalText.TryGetValue(fitter, out string text))
                {
                    if (line == null) return;
                    text = fitter.text;
                    originalText.Add(fitter, text);
                }
                fitter.text = line != null ? $"{text}\n<size=70%>{line}</size>" : text;
            }

            private static string StandInLine(CampaignNode node)
            {
                if (node.cleared) return null;
                if (node.data.TryGetValue(WasKey, out object was))
                {
                    return EmptyPoolNodes.CanFill(FindNodeType(was as string)) ? null : $"No {Describe(was as string)} left: Bling";
                }
                // A node that draws when entered (EnterNodeReroll) gives Bling if its pool is empty by
                // then; one holding a secret card keeps its type.
                bool undrawn = node.data.ContainsKey(RolledKey) && !node.data.ContainsKey(DrawnKey) && !EnterNodeReroll.Opened(node);
                if (undrawn && SecretCards.In(node).Count == 0)
                {
                    return EmptyPoolNodes.CanFill(node.type) ? null : $"No {Describe(node.type.name)} left: Bling";
                }
                // An empty node from before empty draws became stand-ins re-rolls on entry, and gives
                // Bling if there is still nothing to draw.
                bool empty = EnterNodeReroll.HoldsNothing(node) && !EnterNodeReroll.Opened(node) && SecretCards.In(node).Count == 0;
                return empty && !EmptyPoolNodes.CanFill(node.type) ? $"No {Describe(node.type.name)} left: Bling" : null;
            }
        }

        // In-battle hints (redraw bell, aimless enemies, reactions, wave bell, charms, crowns,
        // injuries) count per profile until the player has done each thing enough, so a fresh AP
        // profile would teach a player who has finished the game. These systems are created with
        // the run, so they are stopped from subscribing to anything when they start.
        [HarmonyPatch]
        private static class TutorialHints
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                new[]
                {
                    typeof(DynamicTutorialSystem), typeof(DynamicReactionTutorialSystem), typeof(DynamicWaveBellTutorialSystem),
                    typeof(TutorialCharmSystem), typeof(TutorialCrownSystem), typeof(TutorialInjurySystem),
                }.Select(t => (MethodBase)AccessTools.DeclaredMethod(t, "OnEnable")).Where(m => m != null);

            private static bool Prefix() => !ApMode.Active;
        }

        // Each run's pools are a deck: drawn cards leave it, and vanilla reshuffles the whole pool in
        // when it runs out. Vanilla pools are big enough that this rarely happens; AP pools of a few
        // cards would offer the same cards at every node. So under AP a card pool is only shuffled
        // in once per run, and each card is offered at most once (cards received mid-run are added
        // to the deck by AddToDeck). Modifier pools (the boss reward bells) refill as usual, but
        // without the bells this run has already shown (PoolRefill.Postfix).
        private static readonly ConditionalWeakTable<CharacterRewards.Pool, object> shuffledIn =
            new ConditionalWeakTable<CharacterRewards.Pool, object>();

        private static readonly AccessTools.FieldRef<CharacterRewards.Pool, List<DataFile>> Deck =
            AccessTools.FieldRefAccess<CharacterRewards.Pool, List<DataFile>>("current");

        [HarmonyPatch(typeof(CharacterRewards.Pool), "Populate")]
        private static class PoolRefill
        {
            private static bool Prefix(CharacterRewards.Pool __instance)
            {
                if (!ApMode.Active || !IsCardPool(__instance)) return true;
                if (shuffledIn.TryGetValue(__instance, out _)) return false;
                shuffledIn.Add(__instance, null);
                return true;
            }

            // A bell pool that ran out was shuffled in whole again, and a boss offered a bell an
            // earlier boss had shown (Noomlin twice, 2026-11-02). Those stay out unless every bell
            // has been shown.
            private static void Postfix(CharacterRewards.Pool __instance)
            {
                if (!ApMode.Active || IsCardPool(__instance)) return;
                var deck = Deck(__instance);
                if (deck == null || deck.Count == 0) return;
                var seen = CardsGivenOut(shownOnly: true);
                var shown = deck.Where(f => f != null && seen.Contains(f.name)).ToList();
                if (shown.Count == 0 || shown.Count == deck.Count) return;
                foreach (var file in shown) deck.Remove(file);
                ArchipelagoMod.Client?.LogDebug($"Boss reward pool refilled without {shown.Count} already shown");
            }
        }

        private static bool IsCardPool(CharacterRewards.Pool pool) =>
            pool.list != null && pool.list.Any(f => f is CardData || f is CardUpgradeData);

        private static bool RefillBlocked(CharacterRewards.Pool pool) =>
            ApMode.Active && shuffledIn.TryGetValue(pool, out _) && IsCardPool(pool);

        /// <summary>A card received mid-run: into the pool, and into the deck if it was already shuffled.</summary>
        public static void AddToDeck(CharacterRewards rewards, string poolType, DataFile file)
        {
            var pools = PoolLookup(rewards);
            if (pools == null || !pools.TryGetValue(poolType, out CharacterRewards.Pool pool))
            {
                rewards.Add(poolType, new[] { file });
                return;
            }
            if (pool.list == null || !pool.list.Contains(file)) pool.Add(file);
            var deck = Deck(pool);
            if (shuffledIn.TryGetValue(pool, out _) && !deck.Contains(file)) deck.Insert(UnityEngine.Random.Range(0, deck.Count + 1), file);
        }

        /// <summary>
        /// The run's rewards with its pools built. Continuing a saved run doesn't rebuild them
        /// (every node was rolled when the map was made, so vanilla never draws again), and a
        /// re-roll or a card received mid-run then drew from nothing. Built here as a new run
        /// does, which also strips the cards not received yet. A new run's pools have given out
        /// nothing, but this run's have: the cards in the deck and on the map's nodes are taken
        /// out again, or a re-rolled shop offered a card a reward node already had.
        /// </summary>
        public static CharacterRewards EnsurePools()
        {
            var rewards = RunRewards();
            var classData = References.PlayerData?.classData;
            if (rewards == null || classData == null) return rewards;
            var pools = PoolLookup(rewards);
            if (pools == null || pools.Count == 0)
            {
                rewards.Populate(classData);
                rewards.RemoveLockedCards();
                var seen = CardsGivenOut(shownOnly: true);
                pools = PoolLookup(rewards);
                foreach (var pool in pools?.Values ?? Enumerable.Empty<CharacterRewards.Pool>())
                {
                    var taken = pool.list?.Where(f => f != null && seen.Contains(f.name)).ToList();
                    if (taken?.Count > 0) pool.PullOut(taken);
                }
                ArchipelagoMod.Client?.LogDebug($"Run reward pools rebuilt; {seen.Count} cards already in the deck or on the map left out");
            }
            return rewards;
        }

        // Names of the cards this run has given out: the deck (and its charms) and what the map nodes
        // hold, whatever shape their data takes (card lists, shop stock, single names, boss rewards).
        // shownOnly: just the nodes that drew on entry (or were opened or cleared); the others' rolls
        // went back into the deck.
        private static HashSet<string> CardsGivenOut(bool shownOnly = false)
        {
            var names = new HashSet<string>();
            var inventory = References.PlayerData?.inventory;
            if (inventory != null)
            {
                foreach (var card in inventory.deck.Concat(inventory.reserve))
                {
                    names.Add(card.name);
                    foreach (var charm in card.upgrades ?? new List<CardUpgradeData>()) names.Add(charm.name);
                }
                foreach (var charm in inventory.upgrades ?? new List<CardUpgradeData>()) names.Add(charm.name);
            }
            foreach (var node in Campaign.instance?.nodes ?? new List<CampaignNode>())
            {
                if (node?.data == null) continue;
                if (shownOnly && !node.cleared && !node.data.ContainsKey(DrawnKey) && !EnterNodeReroll.Opened(node)) continue;
                foreach (var value in node.data.Values) CollectNames(value, names, 0);
            }
            return names;
        }

        private static void CollectNames(object value, HashSet<string> names, int depth)
        {
            if (value == null || depth > 4) return;
            switch (value)
            {
                case string name:
                    names.Add(name);
                    return;
                case SaveCollection<string> list:
                    foreach (var name in list.collection ?? new string[0]) names.Add(name);
                    return;
                case ShopRoutine.Data shop:
                    foreach (var item in shop.items ?? new List<ShopRoutine.Item>()) names.Add(item.cardDataName);
                    foreach (var charm in shop.charms ?? new List<string>()) names.Add(charm);
                    return;
                case IDictionary dictionary:
                    foreach (var inner in dictionary.Values) CollectNames(inner, names, depth + 1);
                    return;
                case IEnumerable many:
                    foreach (var inner in many) CollectNames(inner, names, depth + 1);
                    return;
                case UnityEngine.Object _:
                    return;
            }
            // The game's own save objects, such as a boss node's rewards (a charm reward holds its
            // charm's name in upgradeName): their public fields.
            var type = value.GetType();
            if (type.Assembly != typeof(CampaignNode).Assembly) return;
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                CollectNames(field.GetValue(value), names, depth + 1);
        }

        /// <summary>
        /// Cards a node rolled with the map go back into the deck at once: it hasn't shown them, and it
        /// draws again when entered. Only for card pools already shuffled in (the others still hold
        /// every card for their first draw) and for the bell pools, which vanilla shuffles in itself.
        /// Bells drawn at setup used to stay out, and with each boss drawing twice the bell pool ran
        /// out and was shuffled in whole again (2026-11-02).
        /// </summary>
        private static void ReturnToDeck(CharacterRewards rewards, HashSet<string> names)
        {
            if (names.Count == 0) return;
            foreach (var pool in PoolLookup(rewards)?.Values ?? Enumerable.Empty<CharacterRewards.Pool>())
            {
                if (IsCardPool(pool) && !shuffledIn.TryGetValue(pool, out _)) continue;
                var deck = Deck(pool);
                foreach (var file in pool.list?.Where(f => f != null && names.Contains(f.name)).Distinct().ToList() ?? new List<DataFile>())
                {
                    if (!deck.Contains(file)) deck.Insert(UnityEngine.Random.Range(0, deck.Count + 1), file);
                }
            }
        }

        // The run's rewards are on the player, where reward nodes draw from. Not any CharacterRewards
        // in the scene: the gnome traveller (Curse Items) adds its own to the Campaign object at map
        // setup, with every tribe's items, and keeps it for the run. Finding that one instead, cards
        // received mid-run joined its pools, the empty-pool check looked at it, and a treasure drew
        // from the player's empty deck and came up empty (2026-10-31).
        private static CharacterRewards RunRewards() => References.Player != null ? References.Player.GetComponent<CharacterRewards>() : null;

        private static IDictionary<string, CharacterRewards.Pool> PoolLookup(CharacterRewards rewards) =>
            rewards == null ? null : AccessTools.Field(typeof(CharacterRewards), "poolLookup")?.GetValue(rewards) as IDictionary<string, CharacterRewards.Pool>;

        // Whether this run can still draw a card of the pool type. Before the run's rewards exist,
        // whether any received card fits the tribe. A continued run has no pools until something
        // builds them, so they are built here, as entering a node would: the map labels asked before
        // that, fell back to the received cards, and missed that those were all in the deck already
        // (seen 2026-10-31).
        private static bool HasCardsLeft(string poolType)
        {
            var pools = PoolLookup(References.Player != null ? EnsurePools() : RunRewards());
            if (pools == null || !pools.TryGetValue(poolType, out CharacterRewards.Pool pool)) return ApMode.RunHasCards(poolType);
            return (RefillBlocked(pool) ? Deck(pool) : pool.list)?.Count > 0;
        }

        // Pool.Pull loops until it has itemCount cards, refilling from the pool's list, and without
        // duplicates it needs that many different cards. Vanilla pools are always big enough; AP
        // pools can be empty or hold two charms when a shop wants three, and then the run start hangs
        // forever. Cap the request at the number of different cards that can be drawn.
        [HarmonyPatch(typeof(CharacterRewards.Pool), nameof(CharacterRewards.Pool.Pull), typeof(int), typeof(bool))]
        private static class PoolPull
        {
            private static void Prefix(CharacterRewards.Pool __instance, ref int itemCount, bool allowDuplicates) =>
                itemCount = ApMode.Active ? DrawableCount(__instance, itemCount, allowDuplicates, null) : itemCount;
        }

        [HarmonyPatch(typeof(CharacterRewards.Pool), nameof(CharacterRewards.Pool.Pull), typeof(int), typeof(bool), typeof(System.Predicate<DataFile>))]
        private static class PoolPullMatching
        {
            private static void Prefix(CharacterRewards.Pool __instance, ref int itemCount, bool allowDuplicates, System.Predicate<DataFile> match) =>
                itemCount = ApMode.Active ? DrawableCount(__instance, itemCount, allowDuplicates, match) : itemCount;
        }

        // GetFromOriginalList has the same loop, over the whole pool rather than the deck.
        [HarmonyPatch(typeof(CharacterRewards.Pool), nameof(CharacterRewards.Pool.GetFromOriginalList), typeof(int), typeof(bool))]
        private static class PoolOriginal
        {
            private static void Prefix(CharacterRewards.Pool __instance, ref int itemCount, bool allowDuplicates) =>
                itemCount = ApMode.Active ? DrawableCount(__instance, itemCount, allowDuplicates, null, fromDeck: false) : itemCount;
        }

        [HarmonyPatch(typeof(CharacterRewards.Pool), nameof(CharacterRewards.Pool.GetFromOriginalList), typeof(int), typeof(bool), typeof(System.Predicate<DataFile>))]
        private static class PoolOriginalMatching
        {
            private static void Prefix(CharacterRewards.Pool __instance, ref int itemCount, bool allowDuplicates, System.Predicate<DataFile> match) =>
                itemCount = ApMode.Active ? DrawableCount(__instance, itemCount, allowDuplicates, match, fromDeck: false) : itemCount;
        }

        private static int DrawableCount(CharacterRewards.Pool pool, int itemCount, bool allowDuplicates, System.Predicate<DataFile> match, bool fromDeck = true)
        {
            // Without refills only the deck is left; otherwise the whole pool can be shuffled in.
            bool blocked = fromDeck && RefillBlocked(pool);
            var drawable = ((blocked ? Deck(pool) : pool.list) ?? new List<DataFile>()).Where(f => match == null || match(f)).ToList();
            if (drawable.Count == 0) return 0;
            if (allowDuplicates) return blocked ? System.Math.Min(itemCount, drawable.Count) : itemCount;
            return System.Math.Min(itemCount, drawable.Distinct().Count());
        }

        // A boss node rolls its rewards when the map is set up, and the random charm reward indexes
        // the first charm it draws without checking there is one. With no charm for this run that
        // throws; the reward is dropped instead (the reward screen shows however many there are).
        [HarmonyPatch(typeof(BossRewardDataRandomCharm), nameof(BossRewardDataRandomCharm.Pull))]
        private static class BossRandomCharm
        {
            private static System.Exception Finalizer(System.Exception __exception, ref BossRewardData.Data __result)
            {
                if (!(__exception is System.IndexOutOfRangeException) || !ApMode.Active) return __exception;
                __result = null;
                return null;
            }
        }

        [HarmonyPatch(typeof(CampaignNodeTypeBoss), nameof(CampaignNodeTypeBoss.GetRewards), typeof(BossRewardPool))]
        private static class BossRewards
        {
            private static void Postfix(List<BossRewardData.Data> __result)
            {
                if (ApMode.Active) __result?.RemoveAll(d => d == null);
            }
        }

        // The end-of-run Town Progress panel names each completed challenge's vanilla reward, which
        // unlocks nothing under AP. The overlay shows what the check actually found.
        [HarmonyPatch(typeof(ChallengeProgressDisplay), nameof(ChallengeProgressDisplay.SetRewardText))]
        private static class ChallengeRewardText
        {
            private static void Postfix(ChallengeProgressDisplay __instance)
            {
                if (ApMode.Active && __instance.text != null) __instance.text.text = NewChallenges.RewardText;
            }
        }

        // The same panel fills one challenge at a time, about 2.5 to 4.5 seconds each, and the end
        // screen waits for it. Under AP every challenge is open from the start, so a run moves many
        // of them and the screen took a minute or more (2026-11-03). The same sequence with shorter
        // timings: a 1.5s fill, so the bar reads before it says check sent (the user's call), a short
        // hold on completed ones, and almost no gap between them.
        [HarmonyPatch(typeof(ChallengeProgressSequence), nameof(ChallengeProgressSequence.Start))]
        private static class FastTownProgress
        {
            private const float Gap = 0.05f, FillTime = 1.5f, CompletedHold = 0.5f;

            private static readonly AccessTools.FieldRef<ChallengeProgressSequence, ChallengeProgressDisplay> Prefab =
                AccessTools.FieldRefAccess<ChallengeProgressSequence, ChallengeProgressDisplay>("progressPrefab");
            private static readonly AccessTools.FieldRef<ChallengeProgressSequence, UnityEngine.Transform> Group =
                AccessTools.FieldRefAccess<ChallengeProgressSequence, UnityEngine.Transform>("progressGroup");
            private static readonly AccessTools.FieldRef<ChallengeProgressSequence, List<ChallengeProgressDisplay>> Panels =
                AccessTools.FieldRefAccess<ChallengeProgressSequence, List<ChallengeProgressDisplay>>("panels");
            private static readonly MethodInfo SetRunning = AccessTools.PropertySetter(typeof(ChallengeProgressSequence), "running");
            private static readonly MethodInfo UpdatePanelPositions = AccessTools.Method(typeof(ChallengeProgressSequence), "UpdatePanelPositions");

            private static bool Prefix(ChallengeProgressSequence __instance, ref IEnumerator __result)
            {
                if (!ApMode.Active || SetRunning == null || UpdatePanelPositions == null) return true;
                __result = Run(__instance);
                return false;
            }

            private static IEnumerator Run(ChallengeProgressSequence sequence)
            {
                SetRunning.Invoke(sequence, new object[] { true });
                try
                {
                    var moved = UnityEngine.Object.FindObjectOfType<ChallengeProgressSystem>()?.progress?
                        .Where(p => p.currentValue > p.originalValue).ToList() ?? new List<ChallengeProgress>();
                    foreach (var progress in moved)
                    {
                        var challenge = AddressableLoader.Get<ChallengeData>("ChallengeData", progress.challengeName);
                        if (challenge == null) continue;
                        yield return AddDisplay(sequence, challenge, progress.originalValue, progress.currentValue);
                        yield return new UnityEngine.WaitForSeconds(Gap);
                    }
                    // The New Challenges this run moved come after vanilla's (NewChallenges.TakeRunProgress).
                    foreach (var (challenge, from, to) in NewChallenges.TakeRunProgress())
                    {
                        yield return AddDisplay(sequence, challenge, from, to);
                        yield return new UnityEngine.WaitForSeconds(Gap);
                    }
                }
                finally
                {
                    SetRunning.Invoke(sequence, new object[] { false });
                }
            }

            private static IEnumerator AddDisplay(ChallengeProgressSequence sequence, ChallengeData challenge, int from, int to)
            {
                var panel = UnityEngine.Object.Instantiate(Prefab(sequence), Group(sequence));
                Panels(sequence).Insert(0, panel);
                UpdatePanelPositions.Invoke(sequence, null);
                panel.Assign(challenge);
                panel.SetFill(from, challenge.goal);

                int fillTo = System.Math.Min(challenge.goal, to);
                Events.InvokeProgressStart(UnityEngine.Mathf.Clamp01((float)from / challenge.goal));
                panel.animator.SetBool("Increasing", true);
                LeanTween.value(panel.gameObject, from, fillTo, FillTime).setEaseOutQuad()
                    .setOnUpdate((float value) =>
                    {
                        panel.SetFill(value, challenge.goal);
                        panel.SetRemainingText(challenge, value);
                    });
                yield return new UnityEngine.WaitForSeconds(FillTime);
                panel.animator.SetBool("Increasing", false);
                Events.InvokeProgressStop();
                if (fillTo < challenge.goal) yield break;
                Events.InvokeProgressDing();
                panel.animator.SetTrigger("Ping");
                panel.SetRewardText(challenge);
                yield return new UnityEngine.WaitForSeconds(CompletedHold);
            }
        }

        // Bell levels come from Progressive Storm Bells (ApMode.ApplyStormBells), not from wins.
        // This also skips gilding the bells used in a True Final Boss win, which in vanilla is what
        // unlocks Overcrank.
        [HarmonyPatch(typeof(StormBellUnlockSystem), "CampaignEnd")]
        private static class StormBellWins
        {
            private static bool Prefix() => !ApMode.Active;
        }

        // Even-step seeds ring up to 20 storm points (ApMode.EvenSteps). Both the bell board
        // (StormBellManager) and its limit display (StormBellPointLimit) read maxStormPoints with
        // Mathf.Min(saved, 10) on Awake; the 10 becomes ApMode.StormPointLimit, which is 10 off AP
        // and in older seeds. The board's other checks (ringable bells, trimming saved bells,
        // Randomize) all go by that capped value.
        [HarmonyPatch]
        private static class StormPointCap
        {
            private static IEnumerable<MethodBase> TargetMethods() => new[]
            {
                AccessTools.Method(typeof(StormBellManager), "Awake"),
                AccessTools.Method(typeof(StormBellPointLimit), "Awake"),
            };

            private static IEnumerable<HarmonyLib.CodeInstruction> Transpiler(IEnumerable<HarmonyLib.CodeInstruction> instructions, MethodBase original)
            {
                var min = AccessTools.Method(typeof(UnityEngine.Mathf), nameof(UnityEngine.Mathf.Min), new[] { typeof(int), typeof(int) });
                var limit = AccessTools.PropertyGetter(typeof(ApMode), nameof(ApMode.StormPointLimit));
                var code = instructions.ToList();
                bool done = false;
                for (int i = 0; i + 1 < code.Count && !done; i++)
                {
                    if (code[i].LoadsConstant(10) && code[i + 1].Calls(min))
                    {
                        code[i] = new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Call, limit).MoveLabelsFrom(code[i]);
                        done = true;
                    }
                }
                if (!done) UnityEngine.Debug.LogWarning($"Archipelago: storm point cap: no Mathf.Min(_, 10) in {original.DeclaringType?.Name}.{original.Name}");
                return code;
            }
        }

        // Reverse Storm Bells: the board's "Storm Strength Limit: N" reads "Storm Strength Minimum:"
        // and the floor instead (the user's call, 2026-11-06). The number is all StormBellPointLimit
        // shows (nothing else reads it); the words are a localized label beside it, renamed a frame
        // later, once localization has filled it in, with its localizer removed so it stays.
        [HarmonyPatch(typeof(StormBellPointLimit), "Awake")]
        private static class ReverseMinimumLabel
        {
            private static void Postfix(StormBellPointLimit __instance)
            {
                if (!ApMode.Active || !ApMode.ReverseBells) return;
                __instance.pointLimit = ApMode.ReverseFloorPoints;
                __instance.StartCoroutine(Rename(__instance));
            }

            private static IEnumerator Rename(StormBellPointLimit limit)
            {
                yield return null;
                var number = Traverse.Create(limit).Field("text").GetValue<TMPro.TMP_Text>();
                for (var root = limit.transform; root != null && root != limit.transform.root; root = root.parent)
                {
                    var label = root.GetComponentsInChildren<TMPro.TMP_Text>(true)
                        .FirstOrDefault(t => t != number && t.text != null && t.text.Contains("Limit"));
                    if (label == null) continue;
                    foreach (var c in label.GetComponents<UnityEngine.Component>().Where(c => c != null && c.GetType().Name.Contains("Locali")).ToList())
                        UnityEngine.Object.Destroy(c);
                    // The label's box is sized for "Limit" and centered, so the longer word ran into the
                    // number (2026-11-06): shrink to fit the box instead, never larger than before.
                    float size = label.fontSize;
                    label.enableWordWrapping = false;
                    label.fontSizeMax = size;
                    label.fontSizeMin = size * 0.6f;
                    label.enableAutoSizing = true;
                    label.text = label.text.Replace("Limit", "Minimum");
                    yield break;
                }
                ArchipelagoMod.Client?.LogDebug("Reverse bells: no \"Limit\" label near " + limit.name);
            }
        }

        [HarmonyPatch(typeof(StormBellManager), "Awake")]
        private static class OvercrankLever
        {
            private static void Postfix(StormBellManager __instance)
            {
                if (!ApMode.Active) return;
                var lever = Traverse.Create(__instance).Field("overcranker").GetValue<UnityEngine.GameObject>();
                if (lever != null) lever.SetActive(ApMode.ReverseBells || ApMode.StormBells >= ApMode.OvercrankBells);
            }
        }

        // force_storm_bells_up_to: a new run only starts once the rung bells reach the storm point limit
        // (or that number, if lower); at 22, and with every bell level, once the Overcrank lever is pulled.
        // The bells are set on the selection screen itself, so that is where it's checked: when a
        // leader is picked, and again when the screen begins the run.
        // The forced level follows the picked leader's tribe's packs (ApMode.ForcedBells).
        private static string StormPointsShortfall(CharacterSelectScreen screen)
        {
            if (!ApMode.Active) return null;
            var leader = Traverse.Create(screen).Field("leaderSelection").GetValue<SelectLeader>()?.current;
            string clan = leader?.data?.classData?.name;
            if (clan == null) return null;
            int need = ApMode.RequiredStormPoints(clan);
            int have = need == 0 ? 0 : StormBellManager.GetCurrentStormPoints(StormBellManager.GetActiveStormBells());
            if (ApMode.ReverseBells)
            {
                if (ApMode.RequiresOvercrank(clan) && !SaveSystem.LoadProgressData("stormPointOvercrank", false))
                    return "Reverse Storm Bells: runs start Overcranked until your first Progressive Storm Bell. Pull the Overcrank lever before starting.";
                if (have < need) return $"Reverse Storm Bells: runs start at {ApMode.ReverseFloorText} or more. Ring storm bells worth {need} points before starting (now {have}).";
                return null;
            }
            if (have < need) return $"This seed plays runs at full storm strength, as far as this tribe's packs carry it. Ring storm bells worth {need} points before starting (now {have}).";
            if (ApMode.RequiresOvercrank(clan) && !SaveSystem.LoadProgressData("stormPointOvercrank", false))
                return "This seed plays runs Overcranked once a tribe's packs carry it. Pull the Overcrank lever before starting.";
            return null;
        }

        // The latest prompt: an earlier one's timer doesn't hide a newer one (the user's screencast, 2026-11-29:
        // clicking the Daily Voyage again showed the prompt anew, and the first click's timer hid it early).
        private static int promptSerial;

        /// <summary>The game's prompt box for a few seconds (run it as a coroutine), and the overlay.</summary>
        public static IEnumerator ShowPrompt(string text, float seconds = 5f)
        {
            int mine = ++promptSerial;
            ArchipelagoMod.Client?.Log(text);
            // 7 wide: at 5 the longer trap and boon texts were cut off after three lines.
            PromptSystem.Create(Prompt.Anchor.Mid, 0f, 0f, 7f, Prompt.Emote.Type.Explain, Prompt.Emote.Position.Above);
            PromptSystem.SetTextAction(() => text);
            yield return new UnityEngine.WaitForSecondsRealtime(seconds);  // real time: Game Speed Up cut it short (the user, 2026-11-29)
            if (mine == promptSerial) PromptSystem.Hide();
        }

        // Picking a leader calls Continue, which opens the pet picker: block there, before anything
        // else has changed, so the player is still on the leader screen.
        [HarmonyPatch(typeof(CharacterSelectScreen), "Continue")]
        private static class ForcedStormPointsAtLeader
        {
            private static bool Prefix(CharacterSelectScreen __instance)
            {
                var pets = Traverse.Create(__instance).Field("petSelection").GetValue<SelectStartingPet>();
                if (pets == null || pets.running || pets.selectedPetIndex >= 0) return true;
                string shortfall = StormPointsShortfall(__instance);
                if (shortfall == null)
                {
                    string easier = ReverseEasier();
                    if (easier != null) __instance.StartCoroutine(ShowPrompt(easier));
                    return true;
                }
                __instance.StartCoroutine(ShowPrompt(shortfall));
                return false;
            }
        }

        // Reverse Storm Bells: a run rung harder than the floor may start (the user's call), with a note.
        private static string ReverseEasier()
        {
            if (!ApMode.Active || !ApMode.ReverseBells) return null;
            int floor = ApMode.RequiredStormPoints("");
            bool overcrank = SaveSystem.LoadProgressData("stormPointOvercrank", false);
            int have = StormBellManager.GetCurrentStormPoints(StormBellManager.GetActiveStormBells());
            bool harder = overcrank ? !ApMode.RequiresOvercrank("") : have > floor;
            return harder ? $"Reverse Storm Bells: you can lower your bells to {ApMode.ReverseFloorText} for this run. Starting as rung." : null;
        }

        // Backstop for bells switched off after the leader was picked (or a run with no pet picker).
        [HarmonyPatch(typeof(CharacterSelectScreen), "ContinueRoutine")]
        private static class ForcedStormPointsAtSelection
        {
            private static bool Prefix(CharacterSelectScreen __instance, ref IEnumerator __result)
            {
                string shortfall = StormPointsShortfall(__instance);
                if (shortfall == null) return true;
                __result = ShowPrompt(shortfall);
                // Continue has already closed the pet picker, and Back has no step for that state,
                // which left the screen stuck. Reopen the picker, as Continue does on the way in.
                var screen = Traverse.Create(__instance);
                var pets = screen.Field("petSelection").GetValue<SelectStartingPet>();
                var leader = screen.Field("leaderSelection").GetValue<SelectLeader>()?.current;
                if (pets != null && leader != null && pets.CanRun)
                {
                    pets.Run(leader.entity);
                    screen.Method("SetTitlePet").GetValue();
                }
                return false;
            }
        }

        // Town challenge stones. Under AP a stone means "a check still to do": the slot under it shows
        // what the multiworld has given, which isn't tied to the challenge any more. Vanilla removes a
        // completed challenge's stone; under AP it stays, saying "Check sent".
        private const string CheckSentText = "Check sent";

        private static bool ChallengeDone(ChallengeData challenge) =>
            SaveSystem.LoadProgressData("completedChallenges", new List<string>()).Contains(challenge.name);

        private static ChallengeProgressDisplay CreateStone(ChallengeDisplayCreator creator, ChallengeData challenge)
        {
            var creatorData = Traverse.Create(creator);
            var prefab = creatorData.Field("displayPrefab").GetValue<ChallengeProgressDisplay>();
            var parent = creatorData.Field("displayParent").GetValue<UnityEngine.Transform>() ?? creator.transform;
            if (prefab == null) return null;
            var stone = UnityEngine.Object.Instantiate(prefab, parent);
            stone.Assign(challenge);
            stone.SetFill(challenge.goal, challenge.goal);
            if (stone.text != null) stone.text.text = CheckSentText;
            return stone;
        }

        [HarmonyPatch(typeof(ChallengeDisplayCreator), nameof(ChallengeDisplayCreator.Check))]
        private static class CheckSentStone
        {
            // Check can run more than once for a slot; one "Check sent" stone per creator.
            private static readonly ConditionalWeakTable<ChallengeDisplayCreator, ChallengeProgressDisplay> shown =
                new ConditionalWeakTable<ChallengeDisplayCreator, ChallengeProgressDisplay>();

            private static void Postfix(ChallengeDisplayCreator __instance)
            {
                if (shown.TryGetValue(__instance, out var old))
                {
                    if (old != null) UnityEngine.Object.Destroy(old.gameObject);
                    shown.Remove(__instance);
                }
                var challenge = __instance.challenge;
                if (!ApMode.Active || challenge == null || challenge.reward == null || !challenge.reward.IsActive || !ChallengeDone(challenge)) return;
                var stone = CreateStone(__instance, challenge);
                if (stone != null) shown.Add(__instance, stone);
            }
        }

        // The balloon's Daily Voyage is a fixed deck and tribe of the day, outside the multiworld's
        // items, so under AP it would hand out checks for free (the user asked to block it, 2026-10-31).
        // Selecting the balloon says so instead of starting or continuing one.
        [HarmonyPatch(typeof(BuildingBalloon), nameof(BuildingBalloon.Select))]
        private static class NoDailyVoyage
        {
            private static bool Prefix(BuildingBalloon __instance)
            {
                if (!ApMode.Active) return true;
                __instance.StartCoroutine(ShowPrompt("Daily Voyages are off while playing Archipelago."));
                return false;
            }
        }

        // No tribe to play: every tribe received comes from a mod that isn't loaded (found by the user 2026-11-25,
        // a Modded Only seed with Companion Start off). Tribe select is left with no classes and dealing the
        // leaders divides by zero (the game's error screen). The town gate (Menu.StartGame) says which mods to
        // turn on and stays in town; leader select is the backstop for the other ways in (Quick Restart).
        private static string NoTribeText()
        {
            var loaded = new HashSet<string>(Bootstrap.Mods.Where(m => m != null && m.HasLoaded).Select(m => m.GUID));
            var missing = (ArchipelagoMod.Client?.SeedExtensions ?? new List<ArchipelagoClient.SeedExtension>())
                .Where(e => !loaded.Contains(e.Guid))
                .Select(e => e.Mod)
                .ToList();
            return missing.Count > 0
                ? $"None of your tribes is in the game: turn on {string.Join(", ", missing)} in the Mods screen to play them."
                : "None of your tribes is in the game.";
        }

        // StartGame() and StartGame(string) both end in this overload; naming it is required (three share the name).
        // The game's "defeat a boss without Snow" listener reads the status's data, the target's owner and card type,
        // and the battle's enemy without checking any. A status with no data (Another Snowfall's Heartforge enemy
        // spreading Spice, 2026-11-27) threw in the middle of a fight. Vanilla only listens while that challenge is
        // unfinished; under AP every challenge listens from the start, so it's skipped when any of those is missing.
        [HarmonyPatch(typeof(ChallengeListenerSystemDefeatBossWithoutSnow), "StatusApplied")]
        private static class BossWithoutSnowNullGuard
        {
            private static bool Prefix(StatusEffectApply apply) =>
                !ApMode.Active
                || apply?.effectData != null && apply.target?.owner != null && apply.target.data?.cardType != null
                   && References.Battle?.enemy != null;
        }

        [HarmonyPatch(typeof(Menu), nameof(Menu.StartGame), typeof(GameMode))]
        private static class NoTribeAtGate
        {
            private static bool Prefix(Menu __instance, GameMode gameMode)
            {
                if (!ApMode.Active || gameMode?.classes == null || !gameMode.mainGameMode) return true;
                if (gameMode.classes.Any(c => c != null && !ApMode.TribeLocked(c.name))) return true;
                __instance.StartCoroutine(ShowPrompt(NoTribeText()));
                return false;
            }
        }

        [HarmonyPatch(typeof(SelectLeader), "GenerateLeaders")]
        private static class NoTribeToPlay
        {
            private static bool Prefix(ref IEnumerator __result)
            {
                if (!ApMode.Active) return true;
                var screen = UnityEngine.Object.FindObjectOfType<CharacterSelectScreen>();
                var classes = screen == null ? null
                    : Traverse.Create(screen).Field("unlockedClassesForThisGameMode").GetValue<List<ClassData>>();
                if (classes == null || classes.Count > 0) return true;
                __result = BackToTown(screen);
                return false;
            }

            private static IEnumerator BackToTown(CharacterSelectScreen screen)
            {
                // Behind the scene's fade-in (it waits on the leaders), so the prompt isn't seen here (the user's
                // test 2026-11-25); it goes to the log, and the gate shows it once back in town.
                ArchipelagoMod.Client?.Log(NoTribeText());
                Traverse.Create(screen).Method("ReturnToMenu").GetValue();
                // The screen's Start waits on this: ending would carry it on to the pet picker, which built its
                // cards while the scene unloaded (a NullReferenceException in SelectStartingPet.CreateCard, the
                // user's test 2026-11-25). Never ending stops it there; the coroutine goes with the scene.
                while (true) yield return null;
            }
        }

        // The charm shrine's stones open by unlocked reward charm, which under AP shows what the
        // multiworld has given; that stays. A stone whose challenge is done and is a check gets the
        // "Check sent" banner the town's other challenge stones have (asked for by the user, 2026-10-31).
        [HarmonyPatch(typeof(ChallengeShrineSequence), "OnEnable")]
        private static class ShrineBanners
        {
            // In the snow below the stones' ground line, scaled to fit it. The shrine is a world-space
            // canvas, so the gap is in world units. Its stones are laid out after OnEnable, but their
            // container ("Challenge Stones") is already sized, and its bottom edge is the ground.
            private const float BannerScale = 0.5f, BelowGround = 0.1f;

            private static void Postfix(ChallengeShrineSequence __instance)
            {
                if (!ApMode.Active) return;
                var bannerPrefab = UnityEngine.Resources.FindObjectsOfTypeAll<ChallengeDisplayCreator>()
                    .Select(c => Traverse.Create(c).Field("displayPrefab").GetValue<ChallengeProgressDisplay>())
                    .FirstOrDefault(p => p != null);
                if (bannerPrefab == null) return;
                foreach (var stone in Traverse.Create(__instance).Field("challengeStones").GetValue<ChallengeStone[]>() ?? new ChallengeStone[0])
                {
                    var challenge = stone?.challenge;
                    if (challenge == null || !ChallengeDone(challenge) || ArchipelagoMod.Client?.IsLocation("challenge:" + challenge.name) != true) continue;
                    if (stone.GetComponentInChildren<ChallengeProgressDisplay>(true) != null) continue;
                    AddBanner(stone, bannerPrefab, challenge);
                }
            }

            private static void AddBanner(ChallengeStone stone, ChallengeProgressDisplay prefab, ChallengeData challenge)
            {
                var banner = UnityEngine.Object.Instantiate(prefab, stone.transform);
                banner.Assign(challenge);
                banner.SetFill(challenge.goal, challenge.goal);
                if (banner.text != null) banner.text.text = CheckSentText;
                // The stones size themselves around their children; the banner mustn't count, or it
                // lifts the stone off the ground.
                var layout = banner.gameObject.GetComponent<UnityEngine.UI.LayoutElement>() ?? banner.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                layout.ignoreLayout = true;
                banner.transform.localScale = UnityEngine.Vector3.one * BannerScale;
                if (banner.transform is UnityEngine.RectTransform rect) rect.pivot = new UnityEngine.Vector2(0.5f, 1f);
                // The stones are moved into place after this, carrying the banner, so it keeps itself on the ground.
                banner.gameObject.AddComponent<OnGround>().gap = BelowGround;
                // The snow in front of the stones would cover it: drawn above everything around it.
                var parentCanvas = stone.GetComponentInParent<UnityEngine.Canvas>();
                var canvas = banner.gameObject.GetComponent<UnityEngine.Canvas>() ?? banner.gameObject.AddComponent<UnityEngine.Canvas>();
                canvas.overrideSorting = true;
                if (parentCanvas != null) canvas.sortingLayerID = parentCanvas.sortingLayerID;
                canvas.sortingOrder = (parentCanvas != null ? parentCanvas.sortingOrder : 0) + 100;
            }
        }

        /// <summary>
        /// Keeps a shrine banner just below its stone's lowest block, which stands on the ground. Run
        /// each frame, after the game has laid the stones out (their pieces aren't placed yet in
        /// OnEnable, and the stones move afterwards, carrying the banner).
        /// </summary>
        private class OnGround : UnityEngine.MonoBehaviour
        {
            public float gap;
            private readonly UnityEngine.Vector3[] corners = new UnityEngine.Vector3[4];

            private void LateUpdate()
            {
                var stone = transform.parent;
                if (stone == null) return;
                float bottom = float.MaxValue;
                foreach (var image in stone.GetComponentsInChildren<UnityEngine.UI.Image>())
                {
                    if (image.transform.IsChildOf(transform)) continue;
                    ((UnityEngine.RectTransform)image.transform).GetWorldCorners(corners);
                    bottom = UnityEngine.Mathf.Min(bottom, corners[0].y);
                }
                if (bottom == float.MaxValue) return;
                transform.position = new UnityEngine.Vector3(stone.position.x, bottom - gap, stone.position.z);
            }
        }

        // The miner (IcebreakerHutSequence) has three challenges and one stone, showing the one after
        // however many of its rewards are unlocked. Under AP that count follows received items, and
        // the challenges are unchained, so all three are shown, stacked upward from its stone.
        [HarmonyPatch(typeof(IcebreakerHutSequence), "SetCurrentChallenge")]
        private static class MinerStones
        {
            private static readonly List<UnityEngine.GameObject> extra = new List<UnityEngine.GameObject>();

            private static void Postfix(IcebreakerHutSequence __instance)
            {
                foreach (var go in extra) if (go != null) UnityEngine.Object.Destroy(go);
                extra.Clear();
                if (!ApMode.Active) return;
                var hut = Traverse.Create(__instance);
                var challenges = hut.Field("challenges").GetValue<ChallengeData[]>();
                var creator = hut.Field("challengeDisplayCreator").GetValue<ChallengeDisplayCreator>();
                if (challenges == null || creator == null) return;

                // The creator's own stone shows the first one not done yet (or "Check sent" if all are).
                var first = challenges.FirstOrDefault(c => c != null && !ChallengeDone(c)) ?? challenges.LastOrDefault();
                if (first != null && creator.challenge != first)
                {
                    foreach (var display in creator.GetComponentsInChildren<ChallengeProgressDisplay>(true)) UnityEngine.Object.Destroy(display.gameObject);
                    var parent = Traverse.Create(creator).Field("displayParent").GetValue<UnityEngine.Transform>();
                    if (parent != null) foreach (var display in parent.GetComponentsInChildren<ChallengeProgressDisplay>(true)) UnityEngine.Object.Destroy(display.gameObject);
                    creator.challenge = first;
                    creator.Check();
                }

                int row = 1;
                foreach (var challenge in challenges.Where(c => c != null && c != first))
                {
                    var stone = ChallengeDone(challenge) ? CreateStone(creator, challenge) : CreateProgressStone(creator, challenge);
                    if (stone == null) continue;
                    var rect = stone.transform as UnityEngine.RectTransform;
                    float height = rect != null ? rect.rect.height * rect.localScale.y : 1f;
                    stone.transform.localPosition += new UnityEngine.Vector3(0f, row * height * 1.1f, 0f);
                    extra.Add(stone.gameObject);
                    row++;
                }
            }

            private static ChallengeProgressDisplay CreateProgressStone(ChallengeDisplayCreator creator, ChallengeData challenge)
            {
                var stone = CreateStone(creator, challenge);
                if (stone == null) return null;
                var progress = SaveSystem.LoadProgressData<List<ChallengeProgress>>("challengeProgress", null)?
                    .FirstOrDefault(p => p != null && p.challengeName == challenge.name)?.currentValue ?? 0;
                stone.Assign(challenge);
                stone.SetFill(progress, challenge.goal);
                return stone;
            }
        }

        // Log what a run actually draws from, so a test doesn't need to play far to see it worked.
        [HarmonyPatch(typeof(CharacterRewards), "RemoveLockedCards")]
        private static class RewardPoolsLog
        {
            private static void Postfix(CharacterRewards __instance)
            {
                if (!ApMode.Active || __instance != RunRewards()) return;
                var pools = PoolLookup(__instance);
                if (pools == null) return;
                string sizes = string.Join(", ", pools.Select(p => $"{p.Key} {p.Value.list?.Count}"));
                ArchipelagoMod.Client?.LogDebug("Run reward pools: " + sizes);
            }
        }

        // Map battles lean toward ones whose check hasn't been sent (the user's call, 2026-11-05:
        // "a finger on the scale", not a guarantee; one fight slot was rerolled 15+ times for its
        // last battle). Vanilla's Tier.PullBattle deals each tier's battles from a deck refilled
        // from its pool (minus locked ones) and takes one at random; under AP, an unchecked battle
        // counts UncheckedWeight times. Unknown (not connected yet) counts as checked.
        [HarmonyPatch]
        private static class WeightedBattles
        {
            private const float UncheckedWeight = 2f;

            private static MethodBase TargetMethod() =>
                AccessTools.Method(AccessTools.Inner(typeof(CampaignPopulator), "Tier"), "PullBattle");

            private static bool Prefix(object __instance, CampaignPopulator campaignPopulator, ref BattleData __result)
            {
                var client = ArchipelagoMod.Client;
                if (!ApMode.Active || client == null || References.PlayerData?.classData == null) return true;
                var tier = Traverse.Create(__instance);
                var battles = tier.Field("battles").GetValue<List<BattleData>>();
                var nodes = tier.Field("nodes").GetValue<List<CampaignNode>>();
                if (battles == null || nodes == null || nodes.Count == 0) return true;
                if (battles.Count == 0)
                {
                    var pool = tier.Field("campaignTier").Field("battlePool").GetValue<BattleData[]>();
                    if (pool == null) return true;
                    var locked = Traverse.Create(campaignPopulator);
                    foreach (var battle in pool)
                        if (battle != null && !locked.Method("BattleIsLocked", battle.name).GetValue<bool>()) battles.Add(battle);
                }
                if (battles.Count == 0) return true;

                int area = nodes[0].areaIndex;
                string tribe = LocationHooks.RunTribe();
                var weights = battles.Select(b => client.CheckSent($"battle:{area}:{b.name}:{tribe}") == false ? UncheckedWeight : 1f).ToList();
                float roll = UnityEngine.Random.Range(0f, weights.Sum());
                int pick = 0;
                while (pick < battles.Count - 1 && (roll -= weights[pick]) >= 0) pick++;
                __result = battles[pick];
                // Only slots with a choice and something unchecked; unchecked ones are starred.
                if (battles.Count > 1 && weights.Any(w => w != 1f))
                    client.LogDebug($"Area {area + 1} battle: {__result.name} from " +
                                    string.Join(", ", battles.Select((b, i) => weights[i] != 1f ? b.name + "*" : b.name)));
                battles.RemoveAt(pick);
                return false;
            }
        }

        // Reverse Storm Bells: the True Final Boss comes on a no-bell run, not at 10+ storm points.
        // AddSecretCardsSystem (the True Final Boss path) is the threshold's one caller; it also turns
        // itself off when the run has no modifier list, which a run with no bells has none of.
        // Forward seeds whose mod extensions leave too few storm bells for 10 points (PLAN.md §10) get a
        // lower threshold from slot_data instead.
        [HarmonyPatch(typeof(StormBellManager), nameof(StormBellManager.TrueFinalBossPointThresholdReached))]
        private static class ReverseTrueFinalBoss
        {
            private static bool Prefix(ref bool __result)
            {
                if (!ApMode.Active) return true;
                if (ApMode.ReverseBells)
                {
                    __result = NoBellRun();
                    return false;
                }
                if (ApMode.TrueFinalPoints >= 10) return true;
                __result = StormBellManager.GetCurrentStormPoints(StormBellManager.GetActiveStormBells()) >= ApMode.TrueFinalPoints
                           || SaveSystem.LoadProgressData("stormPointOvercrank", false);
                return false;
            }

            public static bool NoBellRun() =>
                StormBellManager.GetCurrentStormPoints(StormBellManager.GetActiveStormBells()) == 0
                && !SaveSystem.LoadProgressData("stormPointOvercrank", false);
        }

        [HarmonyPatch(typeof(AddSecretCardsSystem), "OnEnable")]
        private static class ReverseTrueFinalBossModifiers
        {
            private static void Prefix()
            {
                if (!ApMode.Active || !ApMode.ReverseBells || Campaign.Data == null || Campaign.Data.Modifiers != null) return;
                if (ReverseTrueFinalBoss.NoBellRun()) Campaign.Data.Modifiers = new List<GameModifierData>();
            }
        }

        // Disable Possessed Final Boss (decided by the user 2026-11-06): after a win the game saves the
        // deck as "finalBossDeck", and the next Final Boss fights with it (the possessed leader and
        // companions). LoadCards is its one reader for the battle (and the Frostoscope preview); null
        // makes GetBaseEnemies use the boss's defaultDeck. The save is left as it is.
        [HarmonyPatch(typeof(BattleGenerationScriptFinalBoss), nameof(BattleGenerationScriptFinalBoss.LoadCards))]
        private static class DefaultFinalBossDeck
        {
            private static bool Prefix(ref CardData[] __result)
            {
                if (!ApMode.Active || !ApMode.NoPossessedFinalBoss) return true;
                __result = null;
                return false;
            }
        }

        // Vanilla takes the saved deck's companions out of the reward pools at every run start, since
        // they're on the boss. Under AP that hid companions the player has received the packs for, which
        // logic counts on, so it's skipped whatever the option says (decided by the user 2026-11-07:
        // people should have access to the packs they've unlocked). The possessed boss still fights
        // with them; they can just be offered too.
        [HarmonyPatch(typeof(CharacterRewards), nameof(CharacterRewards.RemoveCompanionsInFinalBossBattle))]
        private static class KeepFinalBossCompanions
        {
            private static bool Prefix() => !ApMode.Active;
        }
    }
}
