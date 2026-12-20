using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Recruit;

// One prisoner's progress, keyed by the character's lasting id
sealed class Prisoner
{
    public float Loyalty;
    public float Despair;   // 0..100, rises while starving; 100 = broken
    public bool SaidHungry, SaidBroken;
    public double LastBegged = double.NegativeInfinity;
    public double LastFed = double.NegativeInfinity;
    public double LastHealed = double.NegativeInfinity;
}

// The simulation side: loyalty each game hour, the feed and heal bonuses, and the hire, feed and invite commands
sealed class RecruitSystem(ModContext context, PopulationSystem? population, DialogueSystem? dialogue, Meitou.Simulation.Trading.TradeSystem? trade) : ITickSystem, IHealthChangeObserver, IModSaveData, IWorldReady
{
    const double FeedCooldownHours = 6;
    const double HealCooldownHours = 4;
    const double BegEveryHours = 5;

    static readonly string[] HungryLines = ["So... hungry...", "Please. Just some food.", "I can't feel my stomach anymore."];
    static readonly string[] BegLines =
    [
        "Please, let me out of here! I'll do anything!",
        "I'll work for you, fight for you, anything! Just let me out!",
        "I swear I'll serve you. Please... food...",
    ];

    // Loyalty (0..100) by lasting id, copied for the interface thread after every change
    internal static volatile IReadOnlyDictionary<ulong, (float Loyalty, float Despair)> Published =
        new Dictionary<ulong, (float Loyalty, float Despair)>();

    readonly Dictionary<ulong, Prisoner> _prisoners = [];
    double _lastHour = double.NaN;

    public void Ready(World world, bool fromSave)
    {
        _lastHour = world.GameHours;
        Publish();
    }

    // Every game hour: each living prisoner in one of the player's cages gains loyalty while kept fed and unhurt, and loses it while starving or
    // badly hurt. Prisoners no longer in the player's cages are forgotten
    public void SlowWorld(World world)
    {
        if (double.IsNaN(_lastHour)) _lastHour = world.GameHours;
        double hours = world.GameHours - _lastHour;
        if (hours < 1) return;
        _lastHour = world.GameHours;

        var kept = new HashSet<ulong>();
        foreach (var cage in world.Fixtures.Cages)
        {
            if (cage.Rack || cage.Occupant.IsNone || cage.Owner != world.Player.Faction) continue;
            if (Cold(world, cage.Occupant) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med } cold) continue;
            if (SquadRegistry.IsAnimal(cold)) continue;

            ulong id = world.LastingIds.GetOrGive(cage.Occupant).Value;
            kept.Add(id);
            var prisoner = Get(id);

            float level = CombatLevel(cold);
            double perHour = RecruitMod.Settings.LoyaltyPerHour * Rules.LoyaltySpeed(level);
            bool starving = med.Hunger < 1;
            bool badlyHurt = med.WorstPart < 0.25f;
            bool wellKept = med.Hunger >= 1.5f && med.WorstPart >= 0.5f;

            if (starving || badlyHurt) prisoner.Loyalty -= (float)(RecruitMod.Settings.LoyaltyPerHour * 2 * hours);
            else if (wellKept) prisoner.Loyalty += (float)(perHour * hours);
            prisoner.Loyalty = Math.Clamp(prisoner.Loyalty, 0, 100);

            // The other path: starving wears them down (faster if also badly hurt, slower for hardened fighters); eating again restores them
            double despairRate = RecruitMod.Settings.DespairPerHour;
            if (starving) prisoner.Despair += (float)(despairRate * Rules.LoyaltySpeed(level) * (badlyHurt ? 1.5 : 1) * hours);
            else if (med.Hunger >= 1.5f) prisoner.Despair -= (float)(despairRate * 2 * hours);
            prisoner.Despair = Math.Clamp(prisoner.Despair, 0, 100);
            if (prisoner.Despair < 40) prisoner.SaidHungry = prisoner.SaidBroken = false;

            if (prisoner.Despair >= 100)
            {
                if (!prisoner.SaidBroken || world.GameHours - prisoner.LastBegged >= BegEveryHours)
                {
                    Say(world, cage.Occupant, BegLines[(int)((id + (ulong)world.GameHours) % (ulong)BegLines.Length)]);
                    prisoner.SaidBroken = true;
                    prisoner.LastBegged = world.GameHours;
                }
            }
            else if (prisoner.Despair >= 50 && !prisoner.SaidHungry)
            {
                Say(world, cage.Occupant, HungryLines[(int)(id % (ulong)HungryLines.Length)]);
                prisoner.SaidHungry = true;
            }
        }

        foreach (ulong gone in _prisoners.Keys.Where(id => !kept.Contains(id)).ToList()) _prisoners.Remove(gone);
        Publish();
    }

    // Treating a prisoner's wounds yourself (bandage, splint, wound closing) gives the heal bonus
    public void HealthChanged(World world, in HealthChange change)
    {
        if (change.Kind != HealthChangeKind.FirstAid || change.After <= change.Before) return;
        if (Cold(world, change.Character) is not { IsImprisoned: true } cold || cold.LastingId.Value == 0) return;
        if (!_prisoners.TryGetValue(cold.LastingId.Value, out var prisoner)) return;
        if (world.GameHours - prisoner.LastHealed < HealCooldownHours) return;

        prisoner.LastHealed = world.GameHours;
        prisoner.Loyalty = Math.Clamp(prisoner.Loyalty + RecruitMod.Settings.HealBonus, 0, 100);
        Publish();
    }

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            switch (command)
            {
                case HireCommand hire: Hire(world, hire); break;
                case FeedCommand feed: Feed(world, feed); break;
                case InviteCommand invite: Invite(world, invite); break;
            }
        }
    }

    void Hire(World world, HireCommand command)
    {
        if (Cold(world, command.Npc) is not { IsPlayer: false, IsImprisoned: false, DiedTick: < 0 } npc || SquadRegistry.IsAnimal(npc)) return;
        if (Cold(world, command.Talker) is not { IsPlayer: true } talker) return;
        if (world.Player.Money < command.Price)
        {
            context.Log($"{npc.Name}: not enough cats ({world.Player.Money} of {command.Price})");
            return;
        }

        if (!Join(world, command.Npc, talker))
        {
            context.Log($"{npc.Name} could not join: every squad or the faction is full");
            return;
        }

        world.Player.Money -= command.Price;
        context.Log($"hired {npc.Name} for {command.Price} cats");
    }

    void Feed(World world, FeedCommand command)
    {
        if (Cold(world, command.Feeder) is not { IsPlayer: true, Inventory: { } bag }) return;
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med } prisonerCold) return;
        if (!InPlayerCage(world, prisonerCold)) return;

        // The cheapest food the feeder carries (by the market's base value), so the good food stays for your own people
        var market = trade?.Market(world);
        // Their own inventory and the backpack they wear both count
        var pack = bag.Backpack?.Contents;
        var (from, food) = bag.Items.Select(item => (Bag: bag, Item: item))
            .Concat(pack is null ? [] : pack.Items.Select(item => (Bag: pack, Item: item)))
            .Where(x => x.Item.ItemFunction == 3 && x.Item.Quantity > 0)
            .OrderBy(x => market?.BaseValue(x.Item) ?? 0)
            .ThenBy(x => x.Item.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (food is null || from is null)
        {
            Say(world, command.Feeder, "I've got no food on me.", onlyWhenFree: false);
            return;
        }
        from.RemoveOne(food);

        med.Hunger = MathF.Min(3, med.Hunger + 1);
        med.Fed = MathF.Max(med.Fed, 0.5f);

        var prisoner = Get(world.LastingIds.GetOrGive(command.Prisoner).Value);
        if (world.GameHours - prisoner.LastFed >= FeedCooldownHours)
        {
            prisoner.LastFed = world.GameHours;
            prisoner.Loyalty = Math.Clamp(prisoner.Loyalty + RecruitMod.Settings.FeedBonus, 0, 100);
        }
        Publish();
    }

    void Invite(World world, InviteCommand command)
    {
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true, DiedTick: < 0 } prisonerCold) return;
        if (Cold(world, command.Talker) is not { IsPlayer: true } talker || !InPlayerCage(world, prisonerCold)) return;
        ulong id = prisonerCold.LastingId.Value;
        if (id == 0 || !_prisoners.TryGetValue(id, out var prisoner)) return;
        if (command.Broken ? prisoner.Despair < 100 : prisoner.Loyalty < 100) return;

        // The engine won't add someone still in a cage, so the cage is opened first
        world.Fixtures.Release(world, command.Prisoner, world.Player.Faction);
        if (!Join(world, command.Prisoner, talker))
        {
            context.Log($"{prisonerCold.Name} was let out but every squad or the faction is full");
            return;
        }

        _prisoners.Remove(id);
        Publish();
        context.Log(command.Broken ? $"{prisonerCold.Name} swore themselves to you after being broken" : $"{prisonerCold.Name} joined after being won over");
    }

    // The talker's squad first, then the player's other squads in id order
    bool Join(World world, CharacterId who, CharacterCold talker)
    {
        if (population is null) return false;
        if (population.JoinPlayerSquad(world, who, talker.SquadId)) return true;
        foreach (var squad in world.Squads.All.Where(s => s.Faction == talker.Faction && s.Id != talker.SquadId).OrderBy(s => s.Id))
        {
            if (population.JoinPlayerSquad(world, who, squad.Id)) return true;
        }
        return false;
    }

    static bool InPlayerCage(World world, CharacterCold cold) =>
        cold.InWhat is { } cageId && world.Fixtures.Find(cageId) is { } cage && cage.Owner == world.Player.Faction;

    static CharacterCold? Cold(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;

    static float CombatLevel(CharacterCold cold) => cold.Stats is { } stats ? Rules.CombatLevel(stat => stats.Stored(stat)) : 0;

    Prisoner Get(ulong id)
    {
        if (!_prisoners.TryGetValue(id, out var prisoner)) _prisoners[id] = prisoner = new Prisoner();
        return prisoner;
    }

    void Say(World world, CharacterId who, string line, bool onlyWhenFree = true)
    {
        if (dialogue is null) return;
        dialogue.Say(world, who, line, new SpeechOptions { Seconds = 6, Logged = true, OnlyWhenFree = onlyWhenFree });
    }

    void Publish() => Published = _prisoners.ToDictionary(pair => pair.Key, pair => (pair.Value.Loyalty, pair.Value.Despair));

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(2);
        writer.Write(_prisoners.Count);
        foreach (var (id, prisoner) in _prisoners.OrderBy(pair => pair.Key))
        {
            writer.Write(id);
            writer.Write(prisoner.Loyalty);
            writer.Write(prisoner.LastFed);
            writer.Write(prisoner.LastHealed);
            writer.Write(prisoner.Despair);
            writer.Write(prisoner.SaidHungry);
            writer.Write(prisoner.SaidBroken);
            writer.Write(prisoner.LastBegged);
        }
    }

    public void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        int version = reader.ReadInt32();
        if (version is not (1 or 2)) return;
        int count = reader.ReadInt32();
        _prisoners.Clear();
        for (int i = 0; i < count; i++)
        {
            ulong id = reader.ReadUInt64();
            var prisoner = _prisoners[id] = new Prisoner
            {
                Loyalty = Math.Clamp(reader.ReadSingle(), 0, 100),
                LastFed = reader.ReadDouble(),
                LastHealed = reader.ReadDouble(),
            };
            if (version >= 2)
            {
                prisoner.Despair = Math.Clamp(reader.ReadSingle(), 0, 100);
                prisoner.SaidHungry = reader.ReadBoolean();
                prisoner.SaidBroken = reader.ReadBoolean();
                prisoner.LastBegged = reader.ReadDouble();
            }
        }
        Publish();
    }
}
