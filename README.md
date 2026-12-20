# Meitou Recruit

An unofficial community code mod for [Meitou](https://github.com/VlcekM/MeitouClient), the open-source Kenshi client. Not made or endorsed by the Meitou team.

Two ways to grow your faction.

## Hire anyone (for a price)

Talk to any human NPC who isn't hostile to you. A new reply shows up: **"[Recruit] Join me. I'll pay you X cats."** If you can't afford it, the
line shows the price and how much you have. Animals can't be bought.

Price = base x (1 + combat level / 15)^curve x (1 + members x per-member %), rounded to 100 cats. With the defaults (20,000 base, curve 2,
10 % per member):

| Recruit | Empty faction | 10 members | 20 members |
| --- | --- | --- | --- |
| Weak drifter (level 5) | ~36k | ~71k | ~107k |
| Decent fighter (level 25) | ~142k | ~284k | ~427k |
| Elite (level 50) | ~376k | ~751k | ~1.1M |

## Win over prisoners

Prisoners in **your own** cages get a **Loyalty** line on their character panel.

- Each game hour they're fed (hunger 1.5+) and unhurt (worst wound at half health or better) they gain 1.5 %, slower for strong fighters
  (half speed at combat level 40).
- Starving or badly hurt, they lose 3 % an hour.
- **Feed** (right-click the caged prisoner with one of your people selected) gives them the cheapest food that character carries, in their inventory or their backpack. They eat it on the spot, so it doesn't go into their inventory. If the feeder has no food, they say so. The loyalty bonus counts once every 6 game hours.
- Treating their wounds yourself (bandage, splint): +5 %, once every 4 game hours.
- The same right-click menu shows their loyalty and despair. Once either is at 100 %, it shows **Recruit** instead, so you don't need to wait for the game to let you talk.
- At 100 %, talk to them: **"[Recruit] You've been treated well here. Join us."** They leave the cage and join the squad you talked from.

That's about 3 days for a weak prisoner you look after, and 5+ for an elite one.

All numbers are sliders on the Settings screen's Mods page.

## Or break them

Let a caged prisoner go hungry and a **Despair** bar appears on their panel. It rises every hour they're starving, faster if they're also badly hurt and slower for hardened fighters. Feeding them brings it back down.

- At 50% they mutter about the hunger.
- At 100% they're broken. They beg to be let out every few hours, and a new talk option appears: "Swear yourself to me, and you'll eat." Pick it and they join.

Starving them also drains loyalty, so pick one path. Watch their health: starvation can kill. Set the speed with **Despair per hour** in Settings > Mods.

## Build and install

Needs the .NET 11 SDK. `.\build.ps1` builds and copies the mod to Kenshi's `mods\Recruit`. Enable **Recruit** in the launcher, then start with
**Play** and load your save. **Continue** loads a save with the mods it was saved with and skips newly enabled ones.

## Known limits

- When a hire can't happen (squads or faction full, not enough cats), nothing happens in game. The reason is written to Meitou's `log.txt`.
- If every squad is full when a won-over prisoner says yes, they still leave the cage but don't join. Make room first.
- Meitou's `JoinPlayerSquad` applies the game's squad and faction size limits. The 256 Squad Limit mod raises them.

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md): free to use, share and change for any noncommercial purpose. Commercial use isn't allowed.
