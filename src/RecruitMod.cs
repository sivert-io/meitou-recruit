using Meitou.Data.Gameplay.Bodies;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Recruit;

// Recruit: two ways to grow your faction past the usual recruits.
// - Hire: talk to any human NPC who isn't hostile and pay a steep price, higher for strong fighters and for every member you already have.
//   Animals can't be bought.
// - Win over: prisoners in your own cages build loyalty while they're kept fed and unhurt, faster when you feed them (right-click, Feed) and
//   treat their wounds yourself. At full loyalty, talk to them and invite them to join.
// - Break: or let them go hungry. Starving prisoners lose hope; once broken they beg to be let out and will swear themselves to you.
public sealed class RecruitMod : IMod
{
    internal static readonly RecruitSettings Settings = new();

    public void Initialize(ModContext context)
    {
        context.AddSettings(Settings);
        context.RegisterCommand("recruit.hire", new HireCodec());
        context.RegisterCommand("recruit.feed", new FeedCodec());
        context.RegisterCommand("recruit.jailer", new JailerCodec());
        context.RegisterCommand("recruit.prisonermode", new PrisonerModeCodec());
        context.RegisterCommand("recruit.approve", new ApproveCodec());
        context.RegisterCommand("recruit.invite", new InviteCodec());
        context.AddSystem("recruit", build => new RecruitSystem(context, build.Find<Meitou.Simulation.Population.PopulationSystem>(),
            build.Find<Meitou.Simulation.Dialogue.DialogueSystem>(), build.Find<Meitou.Simulation.Trading.TradeSystem>()),
            SystemAnchor.End);
        context.AddFrame(frame => RecruitUi.Snapshot = frame.Snapshot);
        context.AddUi(new RecruitUi());
        ShareJailers(context);
    }

    // Lets Work Manager show and set jailers and prisoners in its window, and Alt Overview label the prisoners. A manifest dependency would refuse one of the mods when they're in the wrong load
    // order, so the two share plain delegates through the process instead; without the other mods nobody reads them
    static void ShareJailers(ModContext context)
    {
        var process = AppDomain.CurrentDomain;
        process.SetData("sivert.recruit.jailer.get", (Func<ulong, bool>)(id => RecruitSystem.PublishedJailers.Contains(id)));
        process.SetData("sivert.recruit.jailer.set",
            (Action<CharacterId, bool>)((who, on) => context.Enqueue(new JailerCommand(who, on) { Tick = context.Tick })));
        process.SetData("sivert.recruit.mode.get", (Func<int>)(() => (int)RecruitSystem.PublishedMode));
        process.SetData("sivert.recruit.mode.set",
            (Action<int>)(mode => context.Enqueue(new PrisonerModeCommand(CharacterId.None, (PrisonerMode)mode) { Tick = context.Tick })));
        process.SetData("sivert.recruit.prisoners.get",
            (Func<IReadOnlyList<(CharacterId, string, int, bool, bool, float, float, float, float)>>)(() => RecruitSystem.PublishedRows));
        process.SetData("sivert.recruit.asks", (Func<bool>)(() => !Settings.RecruitWithoutAsking));
        process.SetData("sivert.recruit.prisoner.mode.set",
            (Action<CharacterId, int>)((who, mode) => context.Enqueue(new PrisonerModeCommand(who, (PrisonerMode)mode) { Tick = context.Tick })));
        process.SetData("sivert.recruit.prisoner.approve.set",
            (Action<CharacterId, bool>)((who, on) => context.Enqueue(new ApproveCommand(who, on) { Tick = context.Tick })));
    }
}

// The sliders on the Settings screen's Mods page
public sealed class RecruitSettings
{
    [Setting("Hire base price", Hint = "Cats for the weakest recruit in an empty faction", Min = 1000, Max = 200000, Step = 1000)]
    public int BasePrice { get; set; } = 20000;

    [Setting("Price per member (%)", Hint = "Each member you already have adds this much to every hire's price", Min = 0, Max = 50, Step = 1)]
    public int PerMemberPercent { get; set; } = 10;

    [Setting("Fighter price curve", Hint = "Higher makes strong fighters cost much more", Min = 0.5, Max = 4, Step = 0.25)]
    public double FighterCurve { get; set; } = 2;

    [Setting("Loyalty per hour (%)", Hint = "Loyalty a well-kept prisoner gains each game hour, before the fighter slowdown", Min = 0.1, Max = 10,
        Step = 0.1)]
    public double LoyaltyPerHour { get; set; } = 1.5;

    [Setting("Feed bonus (%)", Hint = "Loyalty for feeding a prisoner plain food (once every 6 game hours). Better food gives up to 3 times as much", Min = 0, Max = 30, Step = 1)]
    public int FeedBonus { get; set; } = 6;

    [Setting("Heal bonus (%)", Hint = "Loyalty for treating a prisoner's wounds (once every 4 game hours)", Min = 0, Max = 30, Step = 1)]
    public int HealBonus { get; set; } = 5;

    [Setting("Despair per hour (%)", Hint = "How fast a starving prisoner breaks each game hour, before the fighter slowdown", Min = 0.5, Max = 20,
        Step = 0.5)]
    public double DespairPerHour { get; set; } = 4;

    [Setting("Everyone is different", Hint = "Some prisoners are easy to win over or break, others take up to twice as long. Hover over their loyalty to see which. Off: only their fighting skill counts")]
    public bool Willpower { get; set; } = true;

    [Setting("Jailers feed below (%)", Hint = "When winning prisoners over, jailers bring food under this hunger. 50% is where loyalty starts growing",
        Min = 10, Max = 95, Step = 5)]
    public int JailerFeedBelow { get; set; } = 50;

    [Setting("Jailers treat wounds", Hint = "Jailers also bandage hurt prisoners, with first aid kits from storage")]
    public bool JailerTreats { get; set; } = true;

    [Setting("Jailers take their things", Hint = "Jailers take a prisoner's armour, clothes, weapons and items, and put them in your storage")]
    public bool JailerStrips { get; set; } = true;

    [Setting("Prisoner food limit", Hint = "When winning prisoners over, food worth more cats than this is saved for your own people, unless there's nothing else",
        Min = 50, Max = 3000, Step = 50)]
    public int PrisonerFoodLimit { get; set; } = 800;

    [Setting("Recruit without asking", Hint = "On: a jailer recruits every prisoner as soon as Loyalty or Despair is full. Off: you're told, and you decide")]
    public bool RecruitWithoutAsking { get; set; }

    [Setting("Give recruits a name", Hint = "Someone called \"Dust Bandit\" gets a random name from the game's own list when they join you. Characters with a name keep it")]
    public bool NameRecruits { get; set; } = true;

    [Setting("Always have a jailer", Hint = "With nobody picked as jailer, someone nearby looks after your prisoners: whoever is idle first, people at a bench last")]
    public bool AutoJailer { get; set; } = true;

    [Setting("Jailer range", Hint = "How far from a cage a jailer still looks after it, so they don't walk home from across the map", Min = 500,
        Max = 10000, Step = 500)]
    public int JailerRange { get; set; } = 2500;
}

// What the interface and the simulation both work out the same way
static class Rules
{
    // Kenshi's own "combat level": the mean of the best attack, the best defence and the best of dexterity and strength
    public static float CombatLevel(Func<StatsEnumerated, float> skill) =>
        (MathF.Max(skill(StatsEnumerated.MartialArts), skill(StatsEnumerated.MeleeAttack))
         + MathF.Max(skill(StatsEnumerated.Dodge), skill(StatsEnumerated.MeleeDefence))
         + MathF.Max(skill(StatsEnumerated.Dexterity), skill(StatsEnumerated.Strength))) / 3;

    public static float CombatLevel(IReadOnlyList<float> stored) =>
        CombatLevel(stat => (int)stat < stored.Count ? stored[(int)stat] : 0);

    // Base price, times (1 + level/15)^curve, times (1 + members x per-member %), rounded to 100 cats
    public static long Price(float combatLevel, int factionHeads)
    {
        var s = RecruitMod.Settings;
        double fighter = Math.Pow(1 + Math.Max(0, combatLevel) / 15.0, s.FighterCurve);
        double crowd = 1 + Math.Max(0, factionHeads) * s.PerMemberPercent / 100.0;
        double price = s.BasePrice * fighter * crowd;
        return (long)Math.Round(price / 100) * 100;
    }

    // Strong fighters come round slower: half speed at combat level 40
    public static double LoyaltySpeed(float combatLevel) => 1 / (1 + Math.Max(0, combatLevel) / 40.0);

    // How long this one takes to win over and to break, against the usual: from half to double, most near 1. Worked out from their lasting id,
    // so it's theirs for good and needs no room in the save
    public static (double Loyalty, double Despair) Will(ulong id) => RecruitMod.Settings.Willpower ? (Stretch(id, 1), Stretch(id, 3)) : (1, 1);

    // Two even rolls added up, so the middle is the most common
    static double Stretch(ulong id, ulong salt) => Math.Pow(2, Roll(id, salt) + Roll(id, salt + 1) - 1);

    // An even 0..1 from the id (splitmix64)
    static double Roll(ulong id, ulong salt)
    {
        ulong z = unchecked(id * 8 + salt + 0x9E3779B97F4A7C15);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EB);
        return ((z ^ (z >> 31)) >> 11) / (double)(1UL << 53);
    }

    // The same in words, for the loyalty tooltip
    public static string Describe(ulong id)
    {
        if (!RecruitMod.Settings.Willpower) return "";
        var (loyalty, despair) = Will(id);
        string? win = loyalty switch { < 0.75 => "easy to win over", > 1.6 => "really holding a grudge", > 1.3 => "hard to win over", _ => null };
        string? broken = despair switch { < 0.75 => "easy to break", > 1.6 => "iron-willed", > 1.3 => "hard to break", _ => null };
        return win is null && broken is null ? "" : $" This one is {string.Join(win?.StartsWith("easy") == broken?.StartsWith("easy") ? " and " : " but ", new[] { win, broken }.OfType<string>())}.";
    }
}
