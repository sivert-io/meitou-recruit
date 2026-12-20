# Meitou Recruit

Grow your faction three ways: hire anyone for a steep price, win over the prisoners you treat well, or starve them until they break.

<!-- screenshot: images/hire.png (a conversation with the "[Recruit] Join me. I'll pay you X cats." reply) -->

| | |
|---|---|
| **Tested on** | Meitou 0.39.1 (code-mod API 10) |
| **License** | [PolyForm Noncommercial 1.0.0](LICENSE.md) |

An unofficial community mod for [Meitou](https://github.com/VlcekM/MeitouClient), the open-source Kenshi client. The Meitou team didn't make it and doesn't endorse it.

## Install

1. Download **Recruit.zip** from the [latest release](https://github.com/sivert-io/meitou-recruit/releases/latest).
2. Unzip it into Kenshi's `mods` folder, so you get `Kenshi\mods\Recruit\Recruit.dll`. With Steam that's usually `C:\Program Files (x86)\Steam\steamapps\common\Kenshi\mods`.
3. Enable **Recruit** in the Meitou launcher's mod list.
4. Start with **Play** and load your save. **Continue** loads the mods the save was made with, so a newly enabled mod won't load.

To update, close the game and unzip the new release over the old folder. The game locks the mod while it runs.

<details>
<summary><b>Build from source</b></summary>

Needs the .NET 11 SDK. Run `.\build.ps1`. It builds the mod and copies it to Kenshi's `mods\Recruit`. Set `KENSHI_PATH` or pass `-KenshiPath` if Kenshi isn't in Steam's default folder.

</details>

## How to use it

**To hire someone:** talk to any human who isn't hostile to you. Pick **"[Recruit] Join me. I'll pay you X cats."** If you can't afford it, the reply shows the price and what you have.

**To win over a prisoner:**

1. Put them in one of your own cages.
2. Keep them fed and their wounds treated. Right-click them with one of your people selected and pick **Feed**.
3. The same menu shows their **Loyalty** and **Despair**. When either reaches 100%, it says **Recruit**. Click it and they join the squad of whoever you had selected.

<!-- screenshot: images/prisoner.png (the right-click menu on a caged prisoner with Feed and the Loyalty row) -->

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

**Feed** gives them the cheapest food the selected person carries, in their inventory or backpack. They eat it on the spot. If the feeder has no food, they say so.

## Breaking them

Let a caged prisoner go hungry and a **Despair** bar shows up on their panel. It rises every hour they starve, faster if they're also badly hurt, slower for hardened fighters. Feeding them brings it down.

- At 50% they mutter about the hunger.
- At 100% they're broken. They beg to be let out every few hours, and they'll join if you recruit them.

Starving them drains loyalty too, so pick one path. Watch their health: starvation can kill.

## Settings

Every number above is a slider on the Settings screen's **Mods** page: hire base price, price per member, fighter price curve, loyalty per hour, feed bonus, heal bonus and despair per hour.

## Good to know

- The game only opens a conversation with a caged prisoner when it wants to. That's why recruiting a prisoner lives in the right-click menu. Their talk option still works when the game does let you talk.
- Some lines, like "Bastards, the lot of you.", are the game's own replies from hostile people, not the mod.
- When a hire can't happen (squads or faction full, not enough cats), nothing happens in game. The reason goes to Meitou's `log.txt`.
- If every squad is full when a prisoner joins, they still leave the cage but don't join. Make room first.
- The game's squad and faction size limits apply. The 256 Squad Limit mod raises them.

<details>
<summary><b>Releasing (for maintainers)</b></summary>

- **GitHub:** push a tag like `v0.2.0`. GitHub Actions builds the mod and attaches the zip to a release.
- **Steam Workshop:** run `.\publish.ps1 -User <steam name> -Note "What changed"`. It needs [SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD) and asks you to sign in. The first run creates a private item and saves its id in `workshop-id.txt` (commit it). Add `-Public` to make it public. An optional `images/preview.png` (under 1 MB) becomes the Workshop picture.

</details>

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md). Free to use, share and change for anything noncommercial. Commercial use isn't allowed.
