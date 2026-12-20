![Meitou Recruit](images/banner.jpg)

# Meitou Recruit

Grow your faction three ways: hire anyone for a steep price, win over the prisoners you treat well, or starve them until they break.

<!-- screenshot: images/hire.png (a conversation with the "[Recruit] Join me. I'll pay you X cats." reply) -->

| | |
|---|---|
| **Tested on** | Meitou 0.39.1 (code-mod API 10) |
| **License** | [PolyForm Noncommercial 1.0.0](LICENSE.md) |

An unofficial community mod for [Meitou](https://github.com/VlcekM/MeitouClient), the open-source Kenshi client. The Meitou team didn't make it and doesn't endorse it.

## Install

1. [Subscribe on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3859914666).
2. Enable **Recruit** in the Meitou launcher's mod list.
3. Start with **Play** and load your save. **Continue** loads the mods the save was made with, so a newly enabled mod won't load.

Steam keeps it up to date.

<details>
<summary><b>Install without Steam</b></summary>

1. Download **Recruit.zip** from the [latest release](https://github.com/sivert-io/meitou-recruit/releases/latest).
2. Unzip it into Kenshi's `mods` folder, so you get `Kenshi\mods\Recruit\Recruit.dll`. With Steam that's usually `C:\Program Files (x86)\Steam\steamapps\common\Kenshi\mods`.
3. Enable it and start with **Play**, as above.

To update, close the game and unzip the new release over the old folder. The game locks the mod while it runs.

</details>

<details>
<summary><b>Build from source</b></summary>

Needs the .NET 11 SDK. Run `.\build.ps1`. It builds the mod and copies it to Kenshi's `mods\Recruit`. Set `KENSHI_PATH` or pass `-KenshiPath` if Kenshi isn't in Steam's default folder.

</details>

## How to use it

**To hire someone:** talk to any human who isn't hostile to you. Pick **"[Recruit] Join me. I'll pay you X cats."** If you can't afford it, the reply shows the price and what you have.

**To win over a prisoner:**

**1.** Put them in one of your own cages.

**2.** Keep them fed. Select one of your people, right-click the prisoner and pick **Feed**. Your character will fetch food if they have none in their inventory.

![Feed in the right-click menu](images/rc_1_feed.png)

**3.** Treat their wounds too (bandage, splint). It speeds things up.

**4.** The same menu shows their **Loyalty** and **Despair**. When either reaches 100%, this row turns into **Recruit**. Click it and they join the squad of whoever you had selected.

![Loyalty and Despair in the right-click menu](images/rc_2_loyalty.png)

You can also **Talk To** them. The **[Recruit]** reply shows how far along they are, and lets them join once they're ready.

![The Recruit reply when talking to a prisoner](images/rc_3_talk.png)

**To let someone look after prisoners for you:** open one of your people's character panel and click the **Jailer** line to turn it on. See [Jailers](#jailers).

## Hiring

Animals can't be bought. Everyone else has a price, and it climbs with how good a fighter they are and how big your faction already is.

| Recruit | Empty faction | 10 members | 20 members |
|---|---|---|---|
| Weak drifter (level 5) | ~36k | ~71k | ~107k |
| Decent fighter (level 25) | ~142k | ~284k | ~427k |
| Elite (level 50) | ~376k | ~751k | ~1.1M |

Those are the defaults: 20,000 base, curve 2, 10% per member.

<details>
<summary><b>The price formula</b></summary>

Price = base × (1 + combat level / 15)<sup>curve</sup> × (1 + members × per-member %), rounded to 100 cats.

</details>

## Winning prisoners over

Prisoners in your own cages build **Loyalty** while you look after them.

| What happens | Loyalty |
|---|---|
| Each game hour fed (hunger 1.5+) and unhurt (worst wound at half health or better) | +1.5%, half speed for a combat level 40 fighter |
| Each game hour starving or badly hurt | −3% |
| **Feed** them yourself | +6%, once every 6 game hours |
| Treat their wounds yourself (bandage, splint) | +5%, once every 4 game hours |

A weak prisoner you look after joins in about 3 days. An elite one takes 5 or more.

**Feed** gives them the cheapest food the selected person carries, in their inventory or backpack. If they carry none, they walk to your nearest storage with food, take the cheapest one, walk back and feed the prisoner. Storage set to Forbidden for taking is skipped. Giving them another order on the way cancels it.

## Jailers

Turn on **Jailer** in a person's character panel and they look after the prisoners in your cages by themselves:

- A prisoner whose hunger drops under 50% gets fed. The food comes from the jailer's own bag, or the cheapest in storage.
- A hurt prisoner gets bandaged. The jailer takes a first aid kit from storage if they don't carry one.
- Feeding and treating give the usual Loyalty bonuses.

To break a prisoner instead, right-click them and pick **Jailers: don't feed**. Jailers leave that prisoner hungry but still treat their wounds. Pick **Jailers: feed again** to undo it.

A jailer stops what they're doing to look after a prisoner, then goes back to it. They only look after cages within range, so a jailer out travelling won't walk home.

## Breaking them

Let a caged prisoner go hungry and a **Despair** bar shows up on their panel. It rises every hour they starve, faster if they're also badly hurt, slower for hardened fighters. Feeding them brings it down.

- At 50% they mutter about the hunger.
- At 100% they're broken. They beg to be let out every few hours, and they'll join if you recruit them.

Starving them drains loyalty too, so pick one path. Watch their health: starvation can kill.

## Settings

Every number above is a slider on the Settings screen's **Mods** page: hire base price, price per member, fighter price curve, loyalty per hour, feed bonus, heal bonus and despair per hour.

For jailers:

| Setting | Default | What it does |
|---|---|---|
| Jailers feed below | 50% | Hunger under which a jailer brings food. 50% is where loyalty starts growing. |
| Jailers treat wounds | On | Jailers also bandage hurt prisoners. |
| Jailers recruit at 100% | Off | A jailer recruits a prisoner by themselves as soon as Loyalty or Despair is full. |
| Jailer range | 2500 | How far from a cage a jailer still looks after it. |

## Good to know

- Recruiting works both from the right-click menu and from **Talk To**.
- Some lines, like "Bastards, the lot of you.", are the game's own replies from hostile people, not the mod.
- When a hire can't happen (squads or faction full, not enough cats), nothing happens in game. The reason goes to Meitou's `log.txt`.
- If every squad is full when a prisoner joins, they still leave the cage but don't join. Make room first.
- The game's squad and faction size limits apply. The 256 Squad Limit mod raises them.

<details>
<summary><b>Releasing (for maintainers)</b></summary>

- **GitHub:** push a tag like `v0.2.0`. GitHub Actions builds the mod and attaches the zip to a release.
- **Steam Workshop:** run `.\publish.ps1 -User <steam name> -Note "What changed"`. It needs [SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD) and asks you to sign in. The first run creates a private item and saves its id in `workshop/id.txt` (commit it). Add `-Public` to make it public. An optional `workshop/preview.png` (under 1 MB) becomes the Workshop picture.

</details>

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md). Free to use, share and change for anything noncommercial. Commercial use isn't allowed.
