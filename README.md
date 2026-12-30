![Meitou Recruit](images/banner.jpg)

# Meitou Recruit

Grow your faction three ways: hire people and pay them, win over the prisoners you treat well, or starve them until they break.

| | |
|---|---|
| **Website** | [mods.sivert.io/recruit](https://mods.sivert.io/recruit) |
| **Tested on** | Meitou 0.59.2 |
| **License** | [PolyForm Noncommercial 1.0.0](LICENSE.md) |

An unofficial community mod for [Meitou](https://github.com/VlcekM/MeitouClient), the open-source Kenshi client. The Meitou team didn't make it and doesn't endorse it.

## Install

1. [Subscribe on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3859914666).
2. Enable **Recruit** in the Meitou launcher's mod list.
3. Click **Main menu** in the launcher and load your save from there. Don't use **Continue** the first time. It loads the mods your save was made with, so this one won't be on.

![Main menu in the Meitou launcher, next to Continue](images/launcher.jpg)

Steam keeps it up to date.

<details>
<summary><b>Install without Steam</b></summary>

1. Download **Recruit.zip** from the [latest release](https://github.com/sivert-io/meitou-recruit/releases/latest).
2. Unzip it into Kenshi's `mods` folder, so you get `Kenshi\mods\Recruit\Recruit.dll`. With Steam that's usually `C:\Program Files (x86)\Steam\steamapps\common\Kenshi\mods`.
3. Enable it and start with **Main menu**, as above.

To update, close the game and unzip the new release over the old folder. The game locks the mod while it runs.

</details>

<details>
<summary><b>Build from source</b></summary>

Needs the .NET 11 SDK. Run `.\build.ps1`. It builds the mod and copies it to Kenshi's `mods\Recruit`. Set `KENSHI_PATH` or pass `-KenshiPath` if Kenshi isn't in Steam's default folder.

</details>

## How to use it

**The first time you load a game,** the mod asks how hiring should work in it. Pick one and click **Save**. The game is paused until you do. You can change it later with the **Hiring** button, or in the **Mods** menu if you have more of my mods. See [Hiring](#hiring) for what each one does.

![Pick how hiring should work: Simple, Wages or Realistic](images/hiring.jpg)

**To hire someone:** talk to any human who isn't hostile to you and pick the **[Recruit]** reply. It says what they want. If you can't afford it, it also shows what you have.

**To win over a prisoner:**

**1.** Put them in one of your own cages.

**2.** Keep them fed. Select one of your people, right-click the prisoner and pick **Feed**. Your character will fetch food if they have none in their inventory.

![Feed in the right-click menu](images/rc_1_feed.jpg)

**3.** Treat their wounds too (bandage, splint). It speeds things up.

**4.** The same menu shows their **Loyalty** and **Despair**. When either reaches 100% you get a message, and this row turns into **Recruit**. Click it and they join the squad of whoever you had selected.

Don't want to wait around? Pick **Recruit when ready** and they join by themselves at 100%.

![Loyalty and Despair in the right-click menu](images/rc_2_loyalty.jpg)

You can also **Talk To** them. If they're in the mood to talk, the **[Recruit]** reply shows how far along they are, and lets them join once they're ready.

**They get a name.** When a "Dust Bandit" joins you, hired or from a cage, they get a random name from the game's own list. Characters who already have a name keep it. You can turn this off in the settings.

**To let your people do it:** you don't have to do anything. Someone nearby keeps your prisoners hungry but awake until they break, and you decide who gets to join. To pick who does it, or to win prisoners over instead, see [Jailers](#jailers).

![Jailers: win over in the right-click menu](images/rc_4_win_over.jpg)

## Hiring

Animals can't be hired. Everyone else can, and you pick how it works for each game:

| Mode | What they want | If you can't pay |
|---|---|---|
| **Simple** | One price, and they're yours for good. It goes up as your faction grows. | They don't join. |
| **Wages** (recommended) | A small fee to join, then monthly pay until they settle in. | They complain and stop settling in, but they stay. |
| **Realistic** | Like Wages, but they want more money. | They wait a few days, then leave with their gear. |

If you close the window without picking, it's Simple.

People you already have never ask for pay, and neither does anyone from your cages. Switch to Simple later and everyone you pay stays and works for free.

### Wages and Realistic

Better fighters want more, and so do people who are good at a trade like smithing or science. The size of your faction doesn't matter.

| Recruit | Wages | Realistic |
|---|---|---|
| Weak drifter (level 5) | 2,800 now, 1,400 a month | 7,100 now, 3,600 a month |
| Decent fighter (level 25) | 6,500 now, 3,200 a month | 28,400 now, 14,200 a month |
| Elite (level 50) | 11,600 now, 5,800 a month | 75,100 now, 37,600 a month |

- **Payday** is every 30 days, and it's paid by itself. You get a reminder 3 days before with what it will cost.
- **Settling in** takes 120 days. Their pay drops the whole way there. At 100% they're one of you and work for free. Select them to see how far they are.
- **If you miss a payday,** they get their money as soon as you have enough. Until then they don't settle in. In Realistic a new person leaves after 4 days. Someone who has settled in waits up to twice as long. You get a warning the day before.
- **You can talk to them about pay.** Right-click them and ask for lower pay, or ask them to work for free. A new person says no. Someone who's been with you for a while might say yes. In Realistic you can also ask for a few more days when you're late.

### Simple

The price climbs with how good a fighter they are and how big your faction already is.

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
| A meal, from you or a jailer | +6% for plain food, up to +18% for the best, once every 6 game hours |
| Treat their wounds yourself (bandage, splint) | +5%, once every 4 game hours |

A weak prisoner you look after joins in about 3 days. An elite one takes 5 or more. That's for an average one, because [no two are the same](#no-two-are-the-same).

Better food gives more loyalty. It goes by price: dried meat gives +6%, a meatwrap about +13%, a ration pack +18%.

**Feed** uses the food the selected person carries, in their inventory or backpack. If they carry none, they walk to your nearest storage with food, take some, walk back and feed the prisoner. A prisoner set to **Win over** gets the best food worth up to 800 cats, so your ration packs are saved for travel. They only get pricier food if there's nothing else. Anyone else gets the cheapest. Storage set to Forbidden for taking is skipped. Giving them another order on the way cancels it.

## No two are the same

Some prisoners come round in half the time. Others take twice as long. It's random, and it's two separate rolls: how hard they are to win over, and how hard they are to break. So someone who'd hold a grudge for days might crack fast when they're hungry.

Hold your mouse over their Loyalty to see it, like "This one is hard to win over but easy to break." If it says nothing, they're about average. It never changes, so saving and loading won't give you another roll.

This doesn't touch skeletons. You can turn it off in the settings.

## Skeletons

Skeletons live for thousands of years and never eat, so a cage doesn't work on them the way it does on people.

- Waiting does nothing. They gain no Loyalty by sitting in a cage, and hunger can't break them.
- Repairs win them over. Every repair raises Loyalty, and when nothing is broken anymore it's at 100%.
- It takes a skeleton repair kit. A normal first aid kit doesn't work on them. Jailers fetch one from storage and do it for you.
- One with nothing to repair can't be won over, but you can pay it. Right-click it in the cage and pick **Pay X cats to join**.

You can hire a free skeleton by talking to it, like anyone else.

## Jailers

Jailers look after the prisoners in your cages by themselves. You're told when one is ready to join, and they wait in the cage until you say yes. There are two ways to do it:

| Mode | What jailers do |
|---|---|
| **Break** (default) | Leave prisoners hungry, so Despair grows. They get a ration of your cheapest food just before they would pass out, so they stay awake and alive. |
| **Win over** | Feed them the best food you have, up to the price limit in the settings, so Loyalty grows. |

Both treat wounds, with a first aid kit from storage if the jailer has none.

**They also take the prisoner's things.** Armour, clothes, weapons, food and anything in their bag goes into your storage. Any cats go straight to you. A prisoner with a lot on them can take a few trips. If your storage is full they keep the rest, and you get a message. Prosthetic limbs and shackles stay on. The gear is marked as stolen just like when you loot someone yourself.

**With [Work Manager](https://github.com/sivert-io/meitou-work-manager):** open the Work window and click **Jailers** at the top of the station list. Pick the mode there, and who does the job. Every prisoner is listed with their Hunger, Loyalty, Despair and a rough guess of the time left, and you can break, win over or recruit each one from there. There's also an **Off**, which leaves prisoners alone.

**Without it:** right-click one of your people and pick **Make jailer**. The row shows up once you have a prisoner in a cage.

![Make jailer in the right-click menu](images/rc_5_make_jailer.jpg)

**For one prisoner:** right-click them and pick **Jailers: win over** or **Jailers: break**. The rest stay on the mode you chose.

If you haven't picked a jailer, or the ones you picked are dead, knocked out or too far away, someone near the cages does it. People with nothing to do go first, then those in training, and people at a workbench last. A jailer stops what they're doing to look after a prisoner, then goes back to it. They only look after cages within range, so a jailer out travelling won't walk home.

If there's no food for a hungry prisoner, you get a message. Jailers still treat wounds in the meantime.

You can move a prisoner to another cage. They keep their Loyalty and Despair for a day outside a cage.

## Breaking them

Let a caged prisoner go hungry and **Despair** shows up next to their Loyalty, in the badge above their panel. It rises every hour they starve, faster if they're also badly hurt, slower for hardened fighters. Feeding them brings it down.

- At 50% they mutter about the hunger.
- At 100% they're broken, and stay that way. They beg to be let out every few hours, and they'll join if you recruit them.

Starving them drains loyalty too, so pick one path. Starvation can kill. Jailers give a ration before it gets that far, as long as there's food in storage and someone in range.

## Settings

The numbers are sliders on the Settings screen's **Mods** page: hire base price, price per member, fighter price curve, loyalty per hour, feed bonus, heal bonus and despair per hour.

For people you pay:

| Setting | Default | What it does |
|---|---|---|
| Pay per month | 2,000 | What someone with no skills gets a month in Realistic. In Wages it's half of that or less. |
| Up front | 20% | How much of the hire base price they want when they join. In Wages it's half of that or less. |
| Days between paydays | 30 | Everyone is paid on the same day. |
| Payday reminder | 3 days | How long before payday you get a reminder. |
| Patience | 4 days | Realistic: how long a new person waits for late pay. |
| Days to settle in | 120 | How long before they work for free. |

**Everyone is different** (on by default) makes some prisoners tougher than others. Turn it off and they all take the same time.

For jailers:

| Setting | Default | What it does |
|---|---|---|
| Jailers feed below | 50% | Hunger under which prisoners being won over get food. 50% is where loyalty starts growing. |
| Jailers treat wounds | On | Jailers also bandage hurt prisoners. |
| Jailers take their things | On | Jailers take a prisoner's armour, clothes, weapons and items, and put them in your storage. |
| Give recruits a name | On | Someone called "Dust Bandit" gets a random name when they join. |
| Always have a jailer | On | With no picked jailer able to do it, someone nearby does the job, idle people first. |
| Prisoner food limit | 800 | When winning prisoners over, food worth more cats than this is saved for your own people, unless there's nothing else. |
| Recruit without asking | Off | Jailers recruit every prisoner as soon as Loyalty or Despair is full, without asking you. |
| Jailer range | 2500 | How far from a cage a jailer still looks after it. |

## Good to know

- With [Alt Overview](https://github.com/sivert-io/meitou-alt-overview), hold Alt to see Loyalty and Despair over each cage.
- Recruits join without their old gear, because it's in your storage. Give them something to wear.
- Recruiting works both from the right-click menu and from **Talk To**.
- Some lines, like "Bastards, the lot of you.", are the game's own replies from hostile people, not the mod.
- When a hire can't happen (squads or faction full, not enough cats), nothing happens in game. The reason goes to Meitou's `log.txt`.
- If every squad is full, prisoners stay in the cage until you make room.
- The game's squad and faction size limits apply. The 256 Squad Limit mod raises them.
- Works with the Fiefdom mod. Jailers skip prisoners you've sentenced to freedom, slavery or death.

## Something not working?

- Check that the mod is on in the launcher, and that you started with **Main menu**, not **Continue**.
- No **Make jailer** when you right-click your own people? You need a prisoner in one of your own cages first.
- No **[Recruit]** reply? The person can't be hostile to you, and animals can't be hired.
- Still stuck? [Open an issue](https://github.com/sivert-io/meitou-recruit/issues) with your Meitou version and what you see. A screenshot helps a lot.

<details>
<summary><b>Releasing (for maintainers)</b></summary>

- **GitHub:** push a tag like `v0.2.0`. GitHub Actions builds the mod and attaches the zip to a release.
- **Steam Workshop:** run `.\publish.ps1 -Note "What changed"` on Windows. It uploads through the Steam that's running, so there's nothing to sign in to. You need Kenshi installed. The first run creates a private item and saves its id in `workshop/id.txt` (commit it). Add `-Public` to make it public. An optional `workshop/preview.png` (under 1 MB) becomes the Workshop picture.

</details>

## License

[PolyForm Noncommercial 1.0.0](LICENSE.md). Free to use, share and change for anything noncommercial. Commercial use isn't allowed.

## My other mods

Each mod works on its own. [Get them all in one collection.](https://steamcommunity.com/sharedfiles/filedetails/?id=3861093187) Or see them all at [mods.sivert.io](https://mods.sivert.io).

[![Meitou Work Manager](https://raw.githubusercontent.com/sivert-io/meitou-work-manager/main/images/banner.jpg)](https://github.com/sivert-io/meitou-work-manager)

**[Meitou Work Manager](https://github.com/sivert-io/meitou-work-manager)**: Puts everyone in your base on the job they're best at.

[![Meitou Alt Overview](https://raw.githubusercontent.com/sivert-io/meitou-alt-overview/main/images/banner.jpg)](https://github.com/sivert-io/meitou-alt-overview)

**[Meitou Alt Overview](https://github.com/sivert-io/meitou-alt-overview)**: Hold Alt to see what every farm and machine is doing.

[![Meitou Item Finder](https://raw.githubusercontent.com/sivert-io/meitou-item-finder/main/images/banner.jpg)](https://github.com/sivert-io/meitou-item-finder)

**[Meitou Item Finder](https://github.com/sivert-io/meitou-item-finder)**: Type a name, and every chest, machine and person that has it lights up.

[![Meitou Alarm Bell](https://raw.githubusercontent.com/sivert-io/meitou-alarm-bell/main/images/banner.jpg)](https://github.com/sivert-io/meitou-alarm-bell)

**[Meitou Alarm Bell](https://github.com/sivert-io/meitou-alarm-bell)**: Ring a bell when raiders come. Fighters take their posts, everyone else hides.

[![Meitou Raid Warning](https://raw.githubusercontent.com/sivert-io/meitou-raid-warning/main/images/banner.jpg)](https://github.com/sivert-io/meitou-raid-warning)

**[Meitou Raid Warning](https://github.com/sivert-io/meitou-raid-warning)**: See who's coming to your base, how many they are and when they get there.

[![Meitou Auto Equip](https://raw.githubusercontent.com/sivert-io/meitou-auto-equip/main/images/banner.jpg)](https://github.com/sivert-io/meitou-auto-equip)

**[Meitou Auto Equip](https://github.com/sivert-io/meitou-auto-equip)**: One click, and everyone puts on the best gear you own.

[![Meitou Shop](https://raw.githubusercontent.com/sivert-io/meitou-shop/main/images/banner.jpg)](https://github.com/sivert-io/meitou-shop)

**[Meitou Shop](https://github.com/sivert-io/meitou-shop)**: People from the towns near you come to your base and buy your stuff.

[![Meitou Rescuer](https://raw.githubusercontent.com/sivert-io/meitou-rescuer/main/images/banner.jpg)](https://github.com/sivert-io/meitou-rescuer)

**[Meitou Rescuer](https://github.com/sivert-io/meitou-rescuer)**: Your wounded get carried to a bed.

[![Meitou Stock Warning](https://raw.githubusercontent.com/sivert-io/meitou-stock-warning/main/images/banner.jpg)](https://github.com/sivert-io/meitou-stock-warning)

**[Meitou Stock Warning](https://github.com/sivert-io/meitou-stock-warning)**: Tells you before the food runs out.

[![Meitou Unload](https://raw.githubusercontent.com/sivert-io/meitou-unload/main/images/banner.jpg)](https://github.com/sivert-io/meitou-unload)

**[Meitou Unload](https://github.com/sivert-io/meitou-unload)**: Everyone empties their bags into the right chests.

[![Meitou Sell Junk](https://raw.githubusercontent.com/sivert-io/meitou-sell-junk/main/images/banner.jpg)](https://github.com/sivert-io/meitou-sell-junk)

**[Meitou Sell Junk](https://github.com/sivert-io/meitou-sell-junk)**: Sell all your rusted swords with one click.
