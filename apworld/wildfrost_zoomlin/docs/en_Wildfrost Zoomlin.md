# Wildfrost Zoomlin

## Where is the options page?

Wildfrost Zoomlin is a custom world, so it has no options page on archipelago.gg. Install `wildfrost_zoomlin.apworld`
(from the [latest release](https://github.com/martin-servold/WFM-Archipelago/releases/latest) or the mod's folder),
restart the Archipelago Launcher, open **Options Creator** and pick Wildfrost Zoomlin. Set your slot name and options,
then use **Export Options** to save the file.

## What does randomization do to this game?

Wildfrost's own unlocks are replaced. Every card, companion, charm, pet and tribe that can show up in a run comes from
the multiworld, and anything you haven't received yet is removed from rewards, shops and events. Nothing is unlocked at
the start: companions and items arrive in packs of 3 from one clan (pack contents are shuffled per seed), and
charms are their own multi-world item, each named for itself (for example "Greed Charm"). Until you have a card
of some kind, the map nodes that would offer that kind give 1 Bling instead.

## What is the goal of Wildfrost when randomized?

Win with your clans (Snowdwellers, Shademancers and Clunkmasters). The **Goal** option sets what a win is:

- **Final Boss:** win a run.
- **True Final Boss:** beat the True Final Boss, which needs 10 storm points of storm bells (the default).
- **Overcranked True Final Boss:** beat the True Final Boss on an Overcranked run (every bell on).

With **Progression Direction: Reverse**, the Goal option is ignored: runs start Overcranked, and the goal is always the
True Final Boss on a run with no bells.

**Goal Clans Required** (default 1) sets how many clans need such a win. The default finishes the seed with one
win against the True Final Boss.

The run that completes the last clan finishes the seed.

## What counts as a location check?

- **Battles:** winning each distinct battle in each area with each tribe, for example "Area 2 Battle - The Demonhorn
  Goats (Shademancers)". The battles you meet change from run to run, so finding them all takes several runs. 
  
  With 5
  or more tribes (moded content that adds tribes), only the bosses count, as long as at least 15% of the checks still
  hold Bling, boons or traps.
- **Bosses:** defeating each area's possible bosses.
- **Challenges:** completing any of the game's challenges.
- **New Challenges** (on by default): 25 challenges made for Archipelago

Logic expects no cards for the first five fights of a run. From the
second boss on, a clan is expected to have at least some content unlocked to progress. Only
General packs and charms and that clan's own count. 

**Force Storm Bells Up To** adds some buffer to the logic. 

Some challenges expect particular cards from the packs, and a tribe that can play them.

You start with one tribe, picked at random from the seed's tribes (Mod Content tribes included); the others are items.

Daily Voyages are switched off while you play an Archipelago slot, since their deck of the day isn't the multiworld's.

On the map, a battle whose check you haven't sent yet with this run's tribe has an orange dot at its top right.

## Which items can be in another player's world?

Card packs (3 companions or items of a clan), every charm on its own, the pets, the other tribes you don't start with, the
map events the miner unlocks in vanilla (the Charm Merchant, Shade Sculptor and Gnome Traveller), and the Progressive Storm Bells.

Each Progressive Storm Bell raises/lowers the storm point limit by 2.

How many bells a seed has depends on the goal: a True Final Boss goal only has the five
it needs, an Overcranked goal or Reverse has all eleven; and a Final Boss goal has all eleven
as filler, since its win needs none. 

**Extra Storm Bells** option (1 by default) adds spare copies so the ones you need turn up sooner. 

**Force Storm Bells Up To**
(10 by default): a run won't start until the bells you've selected add up to your current storm
point limit. 0 turns it off.

## Do I start with a pet?

Yes, you start with one of the pets at random. The others are items in the
multiworld.

## Can I pick my leader?

**Leader Reroll** (on by default), the leader select screen has a button under the leaders, or R, that deals new ones. Handy for a check that needs a particular kind of leader.

## Can I skip fighting my old deck at the Final Boss?

**Disable Possessed Final Boss** (off by default), the Final Boss always fights with its own
default deck.

## Can the game run faster?

**Game Speed Up** (the default), F6 speeds the game up to 1.5x or 2x while you play this slot.

## What does DeathLink do?

With **DeathLink** on, losing a run sends a death to everyone else with DeathLink. What a received death does is set by
**Death Link Damage Percent** (0 to 100, default 100), with a message naming who died:

- **100:** your leader flees. The current battle is lost and the run ends.
- **1 to 99:** your leader loses that share of its max health (rounded up) on your turn in the next battle.
- **0:** no damage.

Below 100, a death your leader survives also adds a **Gunk Fruit** to your deck for the rest of the run, and to your hand if you're in a battle.

A death that arrives outside a run is ignored.

## What are the filler items?

Effects that help you in battle or give you bling.

EG: Demonize on an enemy, Snow an Enemy.

With **Trap Percentage** above 0 (10 by default), some filler is set as traps instead.

EG: lose 25-50 Bling, Demonize on one of your units, Snow your units, 

Battle effects received outside a battle wait for the next battle to start.

