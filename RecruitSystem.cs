using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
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
    public bool Starve;                                    // jailers leave them unfed
    public double LastTreatTry = double.NegativeInfinity;  // a jailer's last first aid order for them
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

    // Lasting ids of the player's characters with the Jailer job, and the prisoners jailers leave unfed, copied for the interface thread
    internal static volatile IReadOnlySet<ulong> PublishedJailers = new HashSet<ulong>();
    internal static volatile IReadOnlySet<ulong> PublishedStarved = new HashSet<ulong>();

    readonly Dictionary<ulong, Prisoner> _prisoners = [];
    readonly HashSet<ulong> _jailers = [];
    bool _testSeeded;
    const int JailerEveryTicks = 300;   // about a tenth of a game hour
    const float TreatAbove = 0.05f;     // first aid need over which a jailer treats
    const double TreatRetryHours = 1;
    const int KitFunction = 1;          // ItemInfo.FirstAidKitFunction

    // A feeder with no food walks to the nearest store of the player's that holds some, takes the cheapest unit, then walks to the cage and
    // feeds the prisoner. Not saved: a load drops errands in progress
    sealed class Errand
    {
        public CharacterId Prisoner;
        public string Store = "";
        public bool AtCage;          // false: walking to the store, true: walking back with the food
        public bool Kit;             // fetching a first aid kit, then treating, instead of food
        public OrderEntry? Order;    // the move we gave; any other order in front means the player took over
        public double Started;
    }
    readonly Dictionary<CharacterId, Errand> _errands = [];
    const float StoreReach = 120;    // flat distance from a store's centre (big buildings) or a container
    const float CageReach = 80;
    const double ErrandHours = 6;    // give up on an errand that takes longer than this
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
        // Test switch for the headless checker, which can't press the Jailer toggle: everyone of the player's becomes a jailer
        if (Testing && !_testSeeded)
        {
            for (int slot = 0; slot < world.Characters.Next.Length; slot++)
            {
                if (world.Characters.Cold(slot) is { IsPlayer: true, IsImprisoned: false, DiedTick: < 0 } c && !SquadRegistry.IsAnimal(c) && c.LastingId.Value != 0)
                    _jailers.Add(c.LastingId.Value);
            }
            _testSeeded = true;
            Trace($"test: {_jailers.Count} jailers");
        }
        if (_errands.Count > 0) StepErrands(world);
        if (_jailers.Count > 0 && world.Tick % JailerEveryTicks == 0) StepJailers(world);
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
                case JailerCommand jailer: SetJailer(world, jailer); break;
                case StarveCommand starve: SetStarve(world, starve); break;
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
        if (Cold(world, command.Feeder) is not { IsPlayer: true, Inventory: not null }) return;
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true, DiedTick: < 0, Medical: not null } prisonerCold) return;
        if (!InPlayerCage(world, prisonerCold)) return;
        _errands.Remove(command.Feeder);

        if (FeedFromBag(world, command.Feeder, command.Prisoner)) return;
        StartErrand(world, command.Feeder, command.Prisoner);
    }

    // The cheapest food the feeder carries (by the market's base value), so the good food stays for your own people. Their own inventory and
    // the backpack they wear both count. False when they carry none
    bool FeedFromBag(World world, CharacterId feeder, CharacterId prisonerId)
    {
        if (Cold(world, feeder) is not { Inventory: { } bag }) return false;
        if (Cold(world, prisonerId) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med }) return false;

        var market = trade?.Market(world);
        var pack = bag.Backpack?.Contents;
        var (from, food) = bag.Items.Select(item => (Bag: bag, Item: item))
            .Concat(pack is null ? [] : pack.Items.Select(item => (Bag: pack, Item: item)))
            .Where(x => x.Item.IsFood && x.Item.Quantity > 0)
            .OrderBy(x => market?.BaseValue(x.Item) ?? 0)
            .ThenBy(x => x.Item.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (food is null || from is null) return false;
        from.RemoveOne(food);
        world.Machines.Touch();

        med.Hunger = MathF.Min(3, med.Hunger + 1);
        med.Fed = MathF.Max(med.Fed, 0.5f);

        var prisoner = Get(world.LastingIds.GetOrGive(prisonerId).Value);
        if (world.GameHours - prisoner.LastFed >= FeedCooldownHours)
        {
            prisoner.LastFed = world.GameHours;
            prisoner.Loyalty = Math.Clamp(prisoner.Loyalty + RecruitMod.Settings.FeedBonus, 0, 100);
        }
        Publish();
        return true;
    }

    void StartErrand(World world, CharacterId feeder, CharacterId prisoner)
    {
        if (FindStore(world, feeder) is not { } store)
        {
            Say(world, feeder, "There's no food in storage.", onlyWhenFree: false);
            return;
        }
        var errand = new Errand { Prisoner = prisoner, Store = store.Id, Started = world.GameHours };
        if (!Walk(world, feeder, store.Position, errand)) return;
        _errands[feeder] = errand;
        Say(world, feeder, "I'll get some food.", onlyWhenFree: false);
    }

    // The player's store holding food that the storage levels rank highest, then the nearest: machine storages, then unlocked containers
    (string Id, Vector3 Position)? FindStore(World world, CharacterId who) => FindStore(world, who, i => i.IsFood);

    (string Id, Vector3 Position)? FindStore(World world, CharacterId who, Func<ItemInstance, bool> wanted)
    {
        if (Where(world, who) is not { } here) return null;
        int faction = world.Player.Faction;
        (string Id, Vector3 Position)? best = null;
        var bestRank = StoragePriority.Forbidden;
        float bestD = float.MaxValue;

        void Consider(string id, Vector3 at, Inventory stock)
        {
            if (!stock.Items.Any(i => wanted(i) && i.Quantity > 0)) return;
            var rank = world.StorageRank(who, id, StorageUse.Take, null);
            if (rank == StoragePriority.Forbidden) return;
            float d = Flat(here, at);
            if (rank > bestRank || rank == bestRank && d < bestD) (best, bestRank, bestD) = ((id, at), rank, d);
        }

        foreach (var m in world.Machines.All)
        {
            if (m.Storage is { } s && world.Buildings.Find(m.Site) is { Complete: true } site && site.Owner == faction) Consider(m.Site, site.Position, s);
        }
        foreach (var f in world.Fixtures.All)
        {
            if (f.Owner == faction && f.Contents is { } c && f.Lock is not { EffectivelyLocked: true }) Consider(f.Id, f.Position, c);
        }
        return best;
    }

    Inventory? StoreStock(World world, string id) =>
        world.Machines.All.FirstOrDefault(m => m.Site == id)?.Storage ?? world.Fixtures.All.FirstOrDefault(f => f.Id == id)?.Contents;

    Vector3? StorePosition(World world, string id) =>
        world.Buildings.Find(id)?.Position ?? world.Fixtures.All.FirstOrDefault(f => f.Id == id)?.Position;

    // Each tick: an errand whose move is still in front waits; one whose move is gone has arrived (or failed, when out of reach); one with
    // another order in front was taken over by the player
    void StepErrands(World world)
    {
        foreach (var (feeder, errand) in _errands.ToList())
        {
            if (Cold(world, feeder) is not { IsPlayer: true, DiedTick: < 0 } cold || world.GameHours - errand.Started > ErrandHours
                    || Cold(world, errand.Prisoner) is not { IsImprisoned: true, DiedTick: < 0 } prisonerCold || !InPlayerCage(world, prisonerCold))
            {
                _errands.Remove(feeder);
                continue;
            }
            var front = cold.OrderQueue.Front;
            if (front is not null && ReferenceEquals(front, errand.Order)) continue;
            if (front is not null)
            {
                _errands.Remove(feeder);
                continue;
            }
            if (Where(world, feeder) is not { } here) continue;

            if (!errand.AtCage)
            {
                bool taken = StorePosition(world, errand.Store) is { } at && Flat(here, at) <= StoreReach
                    && (errand.Kit ? TakeCheapest(world, cold, errand.Store, IsKit) : TakeFood(world, cold, errand.Store));
                if (!taken)
                {
                    Say(world, feeder, errand.Kit ? "Couldn't get a first aid kit." : "Couldn't get the food.", onlyWhenFree: false);
                    _errands.Remove(feeder);
                    continue;
                }
                Trace($"{cold.Name} took {(errand.Kit ? "a first aid kit" : "food")} from {errand.Store}");
                if (errand.Kit)
                {
                    // The game's own first aid order walks to the cage door and bandages them
                    _errands.Remove(feeder);
                    world.GiveOrder(feeder, TaskType.FirstAidOrder, target: errand.Prisoner);
                    continue;
                }
                errand.AtCage = true;
                if (CagePosition(world, prisonerCold) is not { } cage || !Walk(world, feeder, cage, errand)) _errands.Remove(feeder);
                continue;
            }

            _errands.Remove(feeder);
            bool fed = CagePosition(world, prisonerCold) is { } cagePos && Flat(here, cagePos) <= CageReach && FeedFromBag(world, feeder, errand.Prisoner);
            Trace($"{cold.Name} {(fed ? "fed" : "could not feed")} {prisonerCold.Name}");
        }
    }

    // One unit of the cheapest food in the store into the feeder's bag (worn backpack first)
    bool TakeFood(World world, CharacterCold cold, string storeId) => TakeCheapest(world, cold, storeId, i => i.IsFood);

    bool TakeCheapest(World world, CharacterCold cold, string storeId, Func<ItemInstance, bool> wanted)
    {
        if (StoreStock(world, storeId) is not { } stock || cold.Inventory is not { } bag) return false;
        var market = trade?.Market(world);
        var food = stock.Items.Where(i => wanted(i) && i.Quantity > 0)
            .OrderBy(i => market?.BaseValue(i) ?? 0)
            .ThenBy(i => i.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (food is null) return false;
        int moved = InventoryCommands.MoveInto(stock, food, 1, bag, bagFirst: true, out _, cold);
        world.Machines.Touch();
        return moved > 0;
    }

    bool Walk(World world, CharacterId who, Vector3 to, Errand errand)
    {
        var check = world.GiveOrder(who, TaskType.MoveCusOrdered, point: to);
        if (check.Verdict == OrderVerdict.Gone || Cold(world, who) is not { } cold) return false;
        errand.Order = cold.OrderQueue.Front;
        return errand.Order is not null;
    }

    void SetJailer(World world, JailerCommand command)
    {
        if (Cold(world, command.Who) is not { IsPlayer: true, IsImprisoned: false } || SquadRegistry.IsAnimal(Cold(world, command.Who)!)) return;
        ulong id = world.LastingIds.GetOrGive(command.Who).Value;
        if (command.On) _jailers.Add(id);
        else
        {
            _jailers.Remove(id);
            _errands.Remove(command.Who);
        }
        Publish();
    }

    void SetStarve(World world, StarveCommand command)
    {
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true } cold || !InPlayerCage(world, cold)) return;
        Get(world.LastingIds.GetOrGive(command.Prisoner).Value).Starve = command.On;
        Publish();
    }

    // Each idle jailer takes one prisoner in the player's cages nearby: the nearest hungry one (not marked to starve) first, else the nearest
    // that needs first aid. Food comes from their own bag or the cheapest in storage; a first aid kit from their bag or storage
    void StepJailers(World world)
    {
        var firstAid = world.SystemOf<FirstAidSystem>();
        var claimed = _errands.Values.Select(e => e.Prisoner).ToHashSet();
        foreach (ulong lasting in _jailers.ToList())
        {
            var jailer = world.LastingIds.Find(new LastingId(lasting));
            if (jailer.IsNone) continue;
            if (Cold(world, jailer) is not { IsPlayer: true, IsImprisoned: false, DiedTick: < 0, Medical: { Unconscious: false } } cold)
                continue;
            if (_errands.ContainsKey(jailer) || cold.OrderQueue.Front is not null || Where(world, jailer) is not { } here) continue;

            (CharacterId Id, CharacterCold Cold, Vector3 Cage, bool Food)? best = null;
            float bestD = float.MaxValue;
            foreach (var cage in world.Fixtures.Cages)
            {
                if (cage.Rack || cage.Occupant.IsNone || cage.Owner != world.Player.Faction || claimed.Contains(cage.Occupant)) continue;
                if (Cold(world, cage.Occupant) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med } prisonerCold || SquadRegistry.IsAnimal(prisonerCold))
                    continue;
                float d = Flat(here, cage.Position);
                if (d > RecruitMod.Settings.JailerRange) continue;
                ulong prisonerLasting = world.LastingIds.GetOrGive(cage.Occupant).Value;
                var prisoner = Get(prisonerLasting);

                if (RecruitMod.Settings.JailerAutoRecruit && (prisoner.Loyalty >= 100 || prisoner.Despair >= 100))
                {
                    Trace($"jailer {cold.Name}: recruiting {prisonerCold.Name}");
                    Invite(world, new InviteCommand(cage.Occupant, jailer, Broken: prisoner.Loyalty < 100) { Tick = world.Tick });
                    claimed.Add(cage.Occupant);
                    continue;
                }

                bool hungry = !prisoner.Starve && med.Hunger < MedicalState.MaxHunger * RecruitMod.Settings.JailerFeedBelow / 100f;
                bool hurt = !hungry && RecruitMod.Settings.JailerTreats && world.GameHours - prisoner.LastTreatTry >= TreatRetryHours && AidNeed(firstAid, prisonerCold) > TreatAbove;
                if (!hungry && !hurt) continue;
                // food beats first aid; then the nearer
                bool better = best is null || hungry && !best.Value.Food || hungry == best.Value.Food && d < bestD;
                if (better) (best, bestD) = ((cage.Occupant, prisonerCold, cage.Position, hungry), d);
            }
            if (best is not { } pick) continue;
            claimed.Add(pick.Id);

            Trace($"jailer {cold.Name}: {(pick.Food ? "feeding" : "treating")} {pick.Cold.Name}");
            if (pick.Food)
            {
                var errand = new Errand { Prisoner = pick.Id, Started = world.GameHours };
                if (Carries(cold, i => i.IsFood))
                {
                    errand.AtCage = true;
                    if (Walk(world, jailer, pick.Cage, errand)) _errands[jailer] = errand;
                }
                else if (FindStore(world, jailer) is { } store)
                {
                    errand.Store = store.Id;
                    if (Walk(world, jailer, store.Position, errand)) _errands[jailer] = errand;
                }
                continue;
            }

            Get(pick.Cold.LastingId.Value).LastTreatTry = world.GameHours;
            if (Carries(cold, IsKit)) world.GiveOrder(jailer, TaskType.FirstAidOrder, target: pick.Id);
            else if (FindStore(world, jailer, IsKit) is { } kitStore)
            {
                var errand = new Errand { Prisoner = pick.Id, Store = kitStore.Id, Kit = true, Started = world.GameHours };
                if (Walk(world, jailer, kitStore.Position, errand)) _errands[jailer] = errand;
            }
        }
    }

    static bool IsKit(ItemInstance item) => item.ItemFunction == KitFunction;

    static bool Carries(CharacterCold cold, Func<ItemInstance, bool> wanted) =>
        cold.Inventory is { } bag && (bag.Items.Any(i => wanted(i) && i.Quantity > 0) || bag.Backpack?.Contents?.Items.Any(i => wanted(i) && i.Quantity > 0) == true);

    // The game's own first aid need of a patient (bleeding and wounds a kit can treat)
    static float AidNeed(FirstAidSystem? firstAid, CharacterCold c) =>
        firstAid is not null && c.Medical is { } med && c.Race is { } race
            ? med.FirstAidNeed(race, false,
                MathF.Max(MedicalState.BloodCapacity(race, c.Stats?.Strength ?? 50, med.HasStatsObject, med.ScaleK, med.ScaleZ), 1),
                firstAid.Constants.ExtraBloodLossFromBodyparts)
            : 0;

    static Vector3? CagePosition(World world, CharacterCold prisoner) =>
        prisoner.InWhat is { } cageId && world.Fixtures.Find(cageId) is { } cage ? cage.Position : null;

    static Vector3? Where(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Next[slot].Position : null;

    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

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

    // The test switch's trace: the game log, plus jailer-test.txt in the mod's folder (the headless checker hides the log while it runs)
    static readonly bool Testing = Environment.GetEnvironmentVariable("MEITOU_RECRUIT_JAILERS") == "1";
    void Trace(string message)
    {
        context.Log(message);
        if (Testing) File.AppendAllText(Path.Combine(context.Folder, "jailer-test.txt"), message + Environment.NewLine);
    }

    void Publish()
    {
        Published = _prisoners.ToDictionary(pair => pair.Key, pair => (pair.Value.Loyalty, pair.Value.Despair));
        PublishedJailers = _jailers.ToHashSet();
        PublishedStarved = _prisoners.Where(pair => pair.Value.Starve).Select(pair => pair.Key).ToHashSet();
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(3);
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
            writer.Write(prisoner.Starve);
        }
        writer.Write(_jailers.Count);
        foreach (ulong jailer in _jailers.Order()) writer.Write(jailer);
    }

    public void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        int version = reader.ReadInt32();
        if (version is not (1 or 2 or 3)) return;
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
            if (version >= 3) prisoner.Starve = reader.ReadBoolean();
        }
        _jailers.Clear();
        if (version >= 3)
        {
            int jailers = reader.ReadInt32();
            for (int i = 0; i < jailers; i++) _jailers.Add(reader.ReadUInt64());
        }
        Publish();
    }
}
