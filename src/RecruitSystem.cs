using System.Numerics;
using System.Reflection;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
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
    public PrisonerMode Mode = PrisonerMode.Follow;        // how jailers handle them, when not as everyone else
    public double LastFoodTry = double.NegativeInfinity;   // a jailer's last trip for food that failed
    public double LastTreatTry = double.NegativeInfinity;  // a jailer's last first aid order for them
    public bool Approved;   // the player said yes: they join by themselves once ready
    public bool Told;       // the player was told they're ready
    public double LastCaged = double.NegativeInfinity;   // last seen in one of the player's cages

    public bool Ready => Loyalty >= 100 || Despair >= 100;
}

// The simulation side for one clan: loyalty each game hour, the feed and heal bonuses, and the hire, feed and invite commands
sealed partial class RecruitSystem(ModContext context, PopulationSystem? population, DialogueSystem? dialogue, Meitou.Simulation.Trading.TradeSystem? trade) : IHealthChangeObserver, IModSaveData, IClanBrain<RecruitView>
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

    // Lasting ids of the player's characters with the Jailer job, how prisoners are handled, and the prisoners handled another way, copied for
    // the interface thread
    internal static volatile IReadOnlySet<ulong> PublishedJailers = new HashSet<ulong>();
    internal static volatile PrisonerMode PublishedMode = PrisonerMode.Break;
    static volatile IReadOnlyDictionary<ulong, PrisonerMode> PublishedModes = new Dictionary<ulong, PrisonerMode>();

    internal static PrisonerMode ModeOf(ulong prisoner) => PublishedModes.TryGetValue(prisoner, out var own) ? own : PublishedMode;

    // The prisoners in the player's cages, for Work Manager's window, Alt Overview's labels and the right-click menu. HoursLeft: about how long
    // until they're ready, -1 when neither number is going up. Plain types, since the other mods read it without knowing this one
    internal static volatile IReadOnlyList<(CharacterId Who, string Name, int Mode, bool Approved, bool Out, float Hunger, float Loyalty, float Despair, float HoursLeft)>
        PublishedRows = [];

    // Every skeleton around. They don't eat and time means nothing to them, so only repairs win them over
    internal static volatile IReadOnlySet<CharacterId> PublishedSkeletons = new HashSet<CharacterId>();

    static void FindSkeletons(World world)
    {
        var found = new HashSet<CharacterId>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { DiedTick: < 0 } cold && IsSkeleton(cold)) found.Add(world.Characters.IdOf(slot));
        PublishedSkeletons = found;
    }

    static bool IsSkeleton(CharacterCold cold) => cold.Race is { IsRobot: true };

    readonly Dictionary<ulong, Prisoner> _prisoners = [];
    bool _recruitNow;   // someone was approved since the last tick
    readonly HashSet<ulong> _jailers = [];
    PrisonerMode _mode = PrisonerMode.Break;   // for every prisoner without one of their own
    bool _testSeeded, _testEdged;
    const int JailerEveryTicks = 300;   // about a tenth of a game hour
    const float TreatAbove = 0.05f;     // first aid need over which a jailer treats
    const double TreatRetryHours = 1;
    const float RationMargin = 0.03f;   // a prisoner being broken gets a ration this far above the hunger that makes them pass out
    const float Ration = 0.5f, RationTop = 0.98f;   // never up to 1, so they stay starving and Despair keeps rising
    const double NoRoomEveryHours = 6;
    double _saidNoRoom = double.NegativeInfinity;
    const double NoFoodEveryHours = 12;
    double _saidNoFood = double.NegativeInfinity, _saidNoParts = double.NegativeInfinity;
    const double KeepProgressHours = 24;   // out of the cage for this long (carried to another, treated, escaped) before their progress is lost
    const int KitFunction = 1, RobotKitFunction = 12;       // ItemInfo.FirstAidKitFunction and RobotKitFunction

    // A feeder with no food walks to the nearest store of the player's that holds some, takes the cheapest unit, then walks to the cage and
    // feeds the prisoner. Not saved: a load drops errands in progress
    sealed class Errand
    {
        public CharacterId Prisoner;
        public string Store = "";
        public bool AtCage;          // false: walking to the store, true: walking back with the food
        public bool Kit;             // fetching a first aid kit, then treating, instead of food
        public bool Ration;          // only enough food to keep them alive
        public bool Strip;           // walking to the cage to take their things
        public bool Stash;           // walking to a chest with a prisoner's things; no prisoner needed anymore
        public int Misses;           // chests in a row that took nothing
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
        RecruitMod.Now = RecruitMod.Settings;
        _lastHour = world.GameHours;
        FindSavedLoads(world);
        Publish();
        PublishPayMode();
        PublishWages(world.GameHours);
        FindSkeletons(world);
        FindOffers(world);
        LookOver(world, tell: false);
    }

    // Every game hour: each living prisoner in one of the player's cages gains loyalty while kept fed and unhurt, and loses it while starving or
    // badly hurt. Prisoners out of the player's cages for a day are forgotten
    public void SlowWorld(World world)
    {
        // Test switch for the headless checker, which can't press the Jailer toggle: everyone of the player's becomes a jailer
        if (Testing && !_testSeeded && Here(world))
        {
            int without = 0, asked = 0;
            for (int slot = 0; slot < world.Characters.Next.Length; slot++)
            {
                if (Clan.Ours(world, slot) is not { IsPlayer: true, IsImprisoned: false, DiedTick: < 0 } c || SquadRegistry.IsAnimal(c)) continue;
                asked++;
                if (c.LastingId.Value == 0) without++;
                SetJailer(world, new JailerCommand(world.Characters.IdOf(slot), true) { Tick = world.Tick });
            }
            Trace($"test: asked {asked}, {without} without a lasting id, {_jailers.Count} became jailers");
            if (TestMode is "auto" or "autowin" or "approve" or "names" or "strip") _jailers.Clear();
            _mode = TestMode is "1" or "autowin" ? PrisonerMode.WinOver : PrisonerMode.Break;
            _testSeeded = true;
            var market = trade?.Market(world);
            foreach (var food in world.Machines.All.Where(m => world.Buildings.Find(m.Site)?.Owner == Clan.Faction).Select(m => m.Storage).Concat(world.Fixtures.All.Where(f => f.Owner == Clan.Faction).Select(f => f.Contents)).Where(i => i is not null)
                         .SelectMany(i => i!.Items).Where(i => i.IsFood).DistinctBy(i => i.Name))
                Trace($"food: {food.Name} worth {market?.BaseValue(food)}, nutrition {food.Nutrition:0.00}");
            Trace($"test: {_jailers.Count} jailers");
        }
        // Once the cages are filled, bring everyone in them to the edge, so a short run shows rations and recruiting; the first is about to join
        if (Testing && !_testEdged && world.Fixtures.Cages.Any(c => !c.Occupant.IsNone && c.Owner == Clan.Faction))
        {
            _testEdged = true;
            DressUp(world);
            Trace($"gear in the world: {GearCount(world)}");
            float close = TestMode == "names" ? 100 : 98;
            foreach (var cage in world.Fixtures.Cages)
            {
                if (cage.Occupant.IsNone || cage.Owner != Clan.Faction || Cold(world, cage.Occupant) is not { Medical: { } body } held) continue;
                var one = Get(world.LastingIds.GetOrGive(cage.Occupant).Value);
                one.Approved = TestMode is "approve" or "names";
                if (TestMode == "strip") body.Hunger = 1.8f;
                else if (_mode == PrisonerMode.Break) (body.Hunger, body.Fed, one.Despair) = (0.36f, 0, close);
                else one.Loyalty = close;
                Trace($"edge: {held.Name} at {close}");
                if (TestMode != "names") close = 40;
            }
        }
        if (world.Tick % 30 == 0)
        {
            FindSkeletons(world);
            FindOffers(world);
        }
        StepWages(world);
        if (_errands.Count > 0) StepErrands(world);
        if (_loads.Count > 0 || _loadsForSave.Count > 0) NoteLoads(world);
        if (_recruitNow || world.Tick % JailerEveryTicks == 0) RecruitApproved(world);
        if (world.Tick % JailerEveryTicks == 0)
        {
            FinishLoads(world);
            StepJailers(world);
            LookOver(world, tell: true);
        }
        if (double.IsNaN(_lastHour)) _lastHour = world.GameHours;
        double hours = world.GameHours - _lastHour;
        if (hours < 1) return;
        _lastHour = world.GameHours;
        if (Testing) Trace($"gear in the world: {GearCount(world)}");

        var kept = new HashSet<ulong>();
        foreach (var cage in world.Fixtures.Cages)
        {
            if (cage.Rack || cage.Occupant.IsNone || cage.Owner != Clan.Faction) continue;
            if (Cold(world, cage.Occupant) is not { IsPlayer: false, IsImprisoned: true, DiedTick: < 0, Medical: { } med } cold) continue;
            if (SquadRegistry.IsAnimal(cold)) continue;

            ulong id = world.LastingIds.GetOrGive(cage.Occupant).Value;
            kept.Add(id);
            var prisoner = Get(id);
            prisoner.LastCaged = world.GameHours;
            if (IsSkeleton(cold)) continue;

            float level = CombatLevel(cold);
            var will = Rules.Will(id);
            double perHour = RecruitMod.Settings.LoyaltyPerHour * Rules.LoyaltySpeed(level) / will.Loyalty;
            bool starving = med.Hunger < 1;
            bool badlyHurt = med.WorstPart < 0.25f;
            bool wellKept = med.Hunger >= 1.5f && med.WorstPart >= 0.5f;

            // Whoever got to 100 stays there, so nobody slips away while they wait for the player's yes
            if (prisoner.Loyalty >= 100) { }
            else if (starving || badlyHurt) prisoner.Loyalty -= (float)(RecruitMod.Settings.LoyaltyPerHour * 2 * hours);
            else if (wellKept) prisoner.Loyalty += (float)(perHour * hours);
            prisoner.Loyalty = Math.Clamp(prisoner.Loyalty, 0, 100);

            // The other path: starving wears them down (faster if also badly hurt, slower for hardened fighters); eating again restores them
            double despairRate = RecruitMod.Settings.DespairPerHour;
            if (starving) prisoner.Despair += (float)(despairRate * Rules.LoyaltySpeed(level) / will.Despair * (badlyHurt ? 1.5 : 1) * hours);
            else if (med.Hunger >= 1.5f && prisoner.Despair < 100) prisoner.Despair -= (float)(despairRate * 2 * hours);
            prisoner.Despair = Math.Clamp(prisoner.Despair, 0, 100);
            if (prisoner.Despair < 40) prisoner.SaidHungry = prisoner.SaidBroken = false;

            if (Testing)
                Trace($"{world.GameHours:0.0}h {cold.Name}: hunger {med.Hunger:0.00}, carries {Carried(cold).Where(i => i.IsFood).Sum(i => i.Quantity)} food, loyalty {prisoner.Loyalty:0}, despair {prisoner.Despair:0}, will {will.Loyalty:0.00}/{will.Despair:0.00}, {Handling(prisoner)}, ration under {RationBelow(world.SystemOf<FirstAidSystem>(), cold):0.00}{(med.Unconscious ? ", OUT" : "")}");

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

        foreach (var (id, prisoner) in _prisoners.Where(pair => !kept.Contains(pair.Key)).ToList())
        {
            if (double.IsNegativeInfinity(prisoner.LastCaged)) prisoner.LastCaged = world.GameHours;   // not known yet: an older save
            else if (world.GameHours - prisoner.LastCaged >= KeepProgressHours) _prisoners.Remove(id);
        }
        Publish();
    }

    // Treating a prisoner's wounds yourself (bandage, splint, wound closing) gives the heal bonus
    public void HealthChanged(World world, in HealthChange change)
    {
        if (change.Kind != HealthChangeKind.FirstAid || change.After <= change.Before) return;
        if (Cold(world, change.Character) is not { IsImprisoned: true } cold || cold.LastingId.Value == 0) return;
        if (!_prisoners.TryGetValue(cold.LastingId.Value, out var prisoner)) return;
        if (IsSkeleton(cold))
        {
            // Repaired all the way is won over all the way: each bit fixed counts for its share of what was still broken
            if (change.Value != HealthValue.Bandage || prisoner.Loyalty >= 100) return;
            float left = cold.Medical is { } med ? med.BandageRoom(cold.Race!, true) : 0, done = change.After - change.Before;
            prisoner.Loyalty = left <= MedicalState.FirstAidThreshold ? 100 : MathF.Min(99, prisoner.Loyalty + (100 - prisoner.Loyalty) * done / (done + left));
            Publish();
            return;
        }
        if (world.GameHours - prisoner.LastHealed < HealCooldownHours) return;

        prisoner.LastHealed = world.GameHours;
        prisoner.Loyalty = Math.Clamp(prisoner.Loyalty + (float)(RecruitMod.Settings.HealBonus / Rules.Will(cold.LastingId.Value).Loyalty), 0, 100);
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
                case PayTalkCommand talk: TalkPay(world, talk); break;
                case PayModeCommand pay: SetPayMode(world, pay.Mode); break;
                case JailerCommand jailer: SetJailer(world, jailer); break;
                case PrisonerModeCommand mode: SetMode(world, mode); break;
                case ApproveCommand approve: Approve(world, approve); break;
            }
        }
        if (commands.Any(c => c is FeedCommand or InviteCommand or PrisonerModeCommand or ApproveCommand)) LookOver(world, tell: false);
    }

    void Hire(World world, HireCommand command)
    {
        if (Cold(world, command.Npc) is not { IsPlayer: false, DiedTick: < 0 } npc || SquadRegistry.IsAnimal(npc)) return;
        // A skeleton in your own cage can be paid too, since one with nothing broken can't be won over
        bool caged = npc.IsImprisoned;
        if (caged && !(IsSkeleton(npc) && InPlayerCage(world, npc))) return;
        if (Ours(world, command.Talker) is not { IsPlayer: true } talker) return;
        // The price is worked out here, never taken from the one who asks
        var (price, pay) = Asks(npc, SquadManagement.FactionHeads(world, Clan.Me));
        if (Clan.Me.Money < price)
        {
            context.Log($"{npc.Name}: not enough cats ({Clan.Me.Money} of {price})");
            return;
        }

        if (caged)
        {
            if (!Room(world, talker, command.Talker)) return;
            world.Fixtures.Release(world, command.Npc, Clan.Faction);
        }
        string was = npc.Name;
        if (!Join(world, command.Npc, talker))
        {
            Say(world, command.Talker, NoRoomLine, onlyWhenFree: false);
            context.Log($"{npc.Name} could not join: every squad or the faction is full");
            return;
        }

        Clan.Me.Money -= price;
        StartWage(world, npc.LastingId.Value, pay);
        if (caged && _prisoners.Remove(npc.LastingId.Value)) Publish();
        context.Log($"hired {was}{Named(was, npc)} for {price} cats");
    }

    void Feed(World world, FeedCommand command)
    {
        if (Ours(world, command.Feeder) is not { IsPlayer: true, IsImprisoned: false, DiedTick: < 0, Inventory: not null, Medical: not { Unconscious: true } } feeder) return;
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true, DiedTick: < 0, Medical: not null } prisonerCold) return;
        if (!InPlayerCage(world, prisonerCold) || IsSkeleton(prisonerCold)) return;
        Drop(world, command.Feeder);

        if (CagePosition(world, prisonerCold) is { } cage && Where(world, command.Feeder) is { } here && Flat(here, cage) > CageReach)
        {
            if (Carried(feeder).Any(i => i.IsFood && i.Quantity > 0))
            {
                var errand = new Errand { Prisoner = command.Prisoner, AtCage = true, Started = world.GameHours };
                if (Walk(world, command.Feeder, cage, errand)) _errands[command.Feeder] = errand;
                return;
            }
        }
        else if (FeedFromBag(world, command.Feeder, command.Prisoner)) return;
        StartErrand(world, command.Feeder, command.Prisoner);
    }

    // How much a meal suits a prisoner, lower first. One being won over gets the best food up to the setting's price (better food, more loyalty),
    // and only without any of that the cheapest above it; everyone else gets the cheapest, so the good food stays for your own people
    Func<ItemInstance, float> Taste(World world, bool best)
    {
        var market = trade?.Market(world);
        return item =>
        {
            float value = market?.BaseValue(item) ?? 0;
            return best && value <= RecruitMod.Settings.PrisonerFoodLimit ? -value : value;
        };
    }

    static IEnumerable<ItemInstance> Carried(CharacterCold cold) =>
        cold.Inventory is { } bag ? bag.Items.Concat(bag.Backpack?.Contents?.Items ?? Enumerable.Empty<ItemInstance>()) : [];

    // Food for a prisoner from what the feeder carries, in their inventory or the backpack they wear. False when they carry none
    // A ration only keeps them alive: no lasting meal and no loyalty
    bool FeedFromBag(World world, CharacterId feeder, CharacterId prisonerId, bool ration = false)
    {
        if (Cold(world, feeder) is not { Inventory: { } bag }) return false;
        if (Cold(world, prisonerId) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med }) return false;

        bool best = !ration && Handling(Get(world.LastingIds.GetOrGive(prisonerId).Value)) == PrisonerMode.WinOver;
        var market = trade?.Market(world);
        var taste = Taste(world, best);
        var pack = bag.Backpack?.Contents;
        var (from, food) = bag.Items.Select(item => (Bag: bag, Item: item))
            .Concat(pack is null ? [] : pack.Items.Select(item => (Bag: pack, Item: item)))
            .Where(x => x.Item.IsFood && x.Item.Quantity > 0)
            .OrderBy(x => taste(x.Item))
            .ThenBy(x => x.Item.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (food is null || from is null) return false;
        from.RemoveOne(food);
        world.Machines.Touch();

        if (Testing) Trace($"meal: {food.Name}, worth {market?.BaseValue(food)}, nutrition {food.Nutrition:0.00}{(ration ? ", ration" : "")}");
        if (ration)
        {
            med.Hunger = MathF.Max(med.Hunger, MathF.Min(RationTop, med.Hunger + Ration));
            return true;
        }

        med.Hunger = MathF.Min(3, med.Hunger + 1);
        med.Fed = MathF.Max(med.Fed, 0.5f);

        ulong lasting = world.LastingIds.GetOrGive(prisonerId).Value;
        var prisoner = Get(lasting);
        if (world.GameHours - prisoner.LastFed >= FeedCooldownHours)
        {
            prisoner.LastFed = world.GameHours;
            prisoner.Loyalty = Math.Clamp(prisoner.Loyalty + (float)(RecruitMod.Settings.FeedBonus * Bonus(market?.BaseValue(food) ?? 0) / Rules.Will(lasting).Loyalty), 0, 100);
        }
        Publish();
        return true;
    }

    // How much more loyalty a meal gives than plain food, by its price: 1 for dried meat, about 2 for a meatwrap, 3 for a ration pack
    static float Bonus(int value) => Math.Clamp(1 + 2 * (value - PlainFood) / (FineFood - PlainFood), 1, 3);
    const float PlainFood = 100, FineFood = 1000;

    void StartErrand(World world, CharacterId feeder, CharacterId prisoner)
    {
        bool best = Handling(Get(world.LastingIds.GetOrGive(prisoner).Value)) == PrisonerMode.WinOver;
        if (FindStore(world, feeder, i => i.IsFood, Taste(world, best)) is not { } store)
        {
            Say(world, feeder, "There's no food in storage.", onlyWhenFree: false);
            return;
        }
        var errand = new Errand { Prisoner = prisoner, Store = store.Id, Started = world.GameHours };
        if (!Walk(world, feeder, store.Position, errand)) return;
        _errands[feeder] = errand;
        Say(world, feeder, "I'll get some food.", onlyWhenFree: false);
    }

    // Forgets an errand, and the walk with it when that's all they have to do. An order of the player's stays
    void Drop(World world, CharacterId who)
    {
        if (!_errands.Remove(who, out var errand) || errand.Order is null || !world.Characters.TryResolveNext(who, out int slot)) return;
        if (world.Characters.Cold(slot) is { } cold && ReferenceEquals(cold.OrderQueue.Front, errand.Order) && cold.OrderQueue.Count == 1) PlayerOrders.Stop(world, slot, cold);
    }

    // The boxes of the townspeople in the Fiefdom mod, and those where everything gets burned
    (HashSet<string> Stock, HashSet<string> Burning) _town = ([], []);
    long _townAt = -1;
    (HashSet<string> Stock, HashSet<string> Burning) TownBoxes(World world)
    {
        if (_townAt != world.Tick) (_town, _townAt) = ((Town.Stock(world), Town.Burning(world)), world.Tick);
        return _town;
    }

    // The player's store holding the item that suits best, then the one the storage levels rank highest, then the nearest: machine storages and
    // unlocked containers, none that is Forbidden for taking or further away than jailers go
    (string Id, Vector3 Position, float Taste)? FindStore(World world, CharacterId who, Func<ItemInstance, bool> wanted, Func<ItemInstance, float> taste)
    {
        if (Where(world, who) is not { } here) return null;
        int faction = Clan.Faction;
        var town = TownBoxes(world);
        (string Id, Vector3 Position, float Taste)? best = null;
        var bestRank = StoragePriority.Forbidden;
        float bestD = float.MaxValue;

        void Consider(string id, Vector3 at, Inventory stock)
        {
            if (Flat(here, at) > RecruitMod.Settings.JailerRange || town.Stock.Contains(id) || town.Burning.Contains(id)) return;
            float suits = stock.Items.Where(i => wanted(i) && i.Quantity > 0).Select(taste).DefaultIfEmpty(float.MaxValue).Min();
            if (suits == float.MaxValue) return;
            var rank = world.StorageRank(who, id, StorageUse.Take, null);
            if (rank == StoragePriority.Forbidden) return;
            float d = Flat(here, at);
            bool better = best is not { } so || suits < so.Taste || suits == so.Taste && (rank > bestRank || rank == bestRank && d < bestD);
            if (better) (best, bestRank, bestD) = ((id, at, suits), rank, d);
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
            if (errand.Stash)
            {
                if (Ours(world, feeder) is { IsPlayer: true, DiedTick: < 0 } carrier && world.GameHours - errand.Started <= ErrandHours)
                {
                    if (carrier.OrderQueue.Front is { } order)
                    {
                        if (!ReferenceEquals(order, errand.Order)) _errands.Remove(feeder);     // put away later, when they're free again
                        continue;
                    }
                    _errands.Remove(feeder);
                    PutAway(world, feeder, carrier, errand.Store, errand.Misses);
                }
                else Drop(world, feeder);
                continue;
            }
            if (Ours(world, feeder) is not { IsPlayer: true, DiedTick: < 0 } cold || world.GameHours - errand.Started > ErrandHours
                    || Cold(world, errand.Prisoner) is not { IsImprisoned: true, DiedTick: < 0 } prisonerCold || !InPlayerCage(world, prisonerCold))
            {
                Drop(world, feeder);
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
                    && Take(world, cold, errand.Store, errand.Kit ? i => IsKitFor(i, prisonerCold) : i => i.IsFood,
                        Taste(world, best: !errand.Kit && !errand.Ration && Handling(Get(prisonerCold.LastingId.Value)) == PrisonerMode.WinOver));
                if (!taken)
                {
                    if (!errand.Kit) Get(prisonerCold.LastingId.Value).LastFoodTry = world.GameHours;
                    Say(world, feeder, errand.Kit ? IsSkeleton(prisonerCold) ? "Couldn't get a repair kit." : "Couldn't get a first aid kit." : "Couldn't get the food.", onlyWhenFree: false);
                    _errands.Remove(feeder);
                    continue;
                }
                Trace($"{cold.Name} took {(errand.Kit ? IsSkeleton(prisonerCold) ? "a repair kit" : "a first aid kit" : "food")} from {errand.Store}");
                if (errand.Kit)
                {
                    // The game's own first aid order walks to the cage door and bandages them
                    _errands.Remove(feeder);
                    world.GiveOrder(feeder, AidOrder(prisonerCold), target: errand.Prisoner);
                    continue;
                }
                errand.AtCage = true;
                if (CagePosition(world, prisonerCold) is not { } cage || !Walk(world, feeder, cage, errand)) _errands.Remove(feeder);
                continue;
            }

            _errands.Remove(feeder);
            if (errand.Strip)
            {
                if (CagePosition(world, prisonerCold) is { } door && Flat(here, door) <= CageReach)
                {
                    Strip(world, feeder, cold, errand.Prisoner, prisonerCold, door);
                    Stash(world, feeder, cold);
                }
                continue;
            }
            bool fed = CagePosition(world, prisonerCold) is { } cagePos && Flat(here, cagePos) <= CageReach && FeedFromBag(world, feeder, errand.Prisoner, errand.Ration);
            if (!fed) Get(prisonerCold.LastingId.Value).LastFoodTry = world.GameHours;
            Trace($"{cold.Name} {(fed ? "fed" : "could not feed")} {prisonerCold.Name}");
        }
    }

    // One unit of what suits best in the store into the feeder's bag (worn backpack first)
    bool Take(World world, CharacterCold cold, string storeId, Func<ItemInstance, bool> wanted, Func<ItemInstance, float> taste)
    {
        if (StoreStock(world, storeId) is not { } stock || cold.Inventory is not { } bag) return false;
        var food = stock.Items.Where(i => wanted(i) && i.Quantity > 0)
            .OrderBy(taste)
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
        if (Ours(world, command.Who) is not { IsPlayer: true, IsImprisoned: false } || SquadRegistry.IsAnimal(Cold(world, command.Who)!)) return;
        ulong id = world.LastingIds.GetOrGive(command.Who).Value;
        if (command.On) _jailers.Add(id);
        else
        {
            _jailers.Remove(id);
            Drop(world, command.Who);
        }
        Publish();
    }

    void SetMode(World world, PrisonerModeCommand command)
    {
        if (command.Prisoner.IsNone)
        {
            if (command.Mode == PrisonerMode.Follow) return;
            // Everyone, so also those who had their own
            _mode = command.Mode;
            foreach (var each in _prisoners.Values) each.Mode = PrisonerMode.Follow;
        }
        else
        {
            if (Cold(world, command.Prisoner) is not { IsImprisoned: true } cold || !InPlayerCage(world, cold)) return;
            Get(world.LastingIds.GetOrGive(command.Prisoner).Value).Mode = command.Mode == _mode ? PrisonerMode.Follow : command.Mode;
        }
        Publish();
    }

    void Approve(World world, ApproveCommand command)
    {
        if (Cold(world, command.Prisoner) is not { IsImprisoned: true } cold || !InPlayerCage(world, cold) || SquadRegistry.IsAnimal(cold)) return;
        Get(world.LastingIds.GetOrGive(command.Prisoner).Value).Approved = command.On;
        _recruitNow |= command.On;
    }

    // Everyone the player said yes to who is ready joins the squad of whoever is closest, jailers or not
    void RecruitApproved(World world)
    {
        _recruitNow = false;
        foreach (var cage in world.Fixtures.Cages.ToList())
        {
            if (cage.Rack || cage.Occupant.IsNone || cage.Owner != Clan.Faction) continue;
            if (Cold(world, cage.Occupant) is not { IsPlayer: false, IsImprisoned: true, DiedTick: < 0 } cold || SquadRegistry.IsAnimal(cold)) continue;
            if (!_prisoners.TryGetValue(cold.LastingId.Value, out var prisoner) || !prisoner.Approved || !prisoner.Ready) continue;
            var talker = Closest(world, [cage.Position], float.MaxValue, byWork: false);
            if (talker.IsNone) return;
            Trace($"approved: {cold.Name} joins");
            Invite(world, new InviteCommand(cage.Occupant, talker, Broken: prisoner.Loyalty < 100) { Tick = world.Tick });
        }
    }

    // Lists the prisoners for the windows and labels, and tells the player once about each who is ready and waits for a yes
    void LookOver(World world, bool tell)
    {
        var constants = world.SystemOf<FirstAidSystem>()?.Constants;
        var rows = new List<(CharacterId, string, int, bool, bool, float, float, float, float)>();
        foreach (var cage in world.Fixtures.Cages)
        {
            if (cage.Rack || cage.Occupant.IsNone || cage.Owner != Clan.Faction) continue;
            if (Cold(world, cage.Occupant) is not { IsPlayer: false, IsImprisoned: true, DiedTick: < 0, Medical: { } med } cold || SquadRegistry.IsAnimal(cold)) continue;
            var prisoner = Get(world.LastingIds.GetOrGive(cage.Occupant).Value);
            if (tell) prisoner.LastCaged = world.GameHours;
            if (!prisoner.Ready) prisoner.Told = false;
            else if (tell && !prisoner.Told && !prisoner.Approved && !RecruitMod.Settings.RecruitWithoutAsking)
            {
                prisoner.Told = true;
                Clan.Post(world, $"{cold.Name} is ready to join. Right-click them and pick Recruit.");
                Trace($"told: {cold.Name} is ready");
            }
            rows.Add((cage.Occupant, cold.Name, (int)Handling(prisoner), prisoner.Approved, med.Unconscious, med.Hunger, prisoner.Loyalty, prisoner.Despair,
                HoursLeft(prisoner, med, cold, constants)));
        }
        PublishedRows = rows;
    }

    // A rough guess from the hourly rates; meals and first aid make winning over a bit faster
    float HoursLeft(Prisoner prisoner, MedicalState med, CharacterCold cold, GameConstants? constants)
    {
        if (prisoner.Ready) return 0;
        if (IsSkeleton(cold)) return -1;
        var mode = Handling(prisoner);
        double speed = Rules.LoyaltySpeed(CombatLevel(cold));
        var will = Rules.Will(cold.LastingId.Value);
        if (mode == PrisonerMode.Break || mode == PrisonerMode.Off && med.Hunger < 1)
        {
            double perHour = RecruitMod.Settings.DespairPerHour * speed / will.Despair * (med.WorstPart < 0.25f ? 1.5 : 1);
            double drain = constants is null ? 0.01 : (cold.Race?.HungerRate ?? 1) * constants.BedHungerRate / constants.StarvationTime;
            double wait = med.Hunger < 1 ? 0 : drain > 0 ? (med.Hunger - 1) / drain : -1;
            return wait < 0 ? -1 : (float)(wait + (100 - prisoner.Despair) / perHour);
        }
        return mode == PrisonerMode.WinOver || med.Hunger >= 1.5f && med.WorstPart >= 0.5f
            ? (float)((100 - prisoner.Loyalty) / (RecruitMod.Settings.LoyaltyPerHour * speed / will.Loyalty)) : -1;
    }

    PrisonerMode Handling(Prisoner prisoner) => prisoner.Mode == PrisonerMode.Follow ? _mode : prisoner.Mode;

    // Who does the rounds: the jailers who can, and for cages none of them looks after (nobody picked, or they're dead, knocked out, locked up or
    // out of range) one person nearby, whoever has the least important work (not while another helper is on an errand)
    List<CharacterId> Rounds(World world)
    {
        var sentenced = Town.Sentenced(world);
        var cages = world.Fixtures.Cages.Where(c => !c.Rack && !c.Occupant.IsNone && c.Owner == Clan.Faction && !sentenced.Contains(c.Id)).Select(c => c.Position).ToList();
        if (cages.Count == 0) return [];

        var rounds = new List<CharacterId>();
        foreach (ulong lasting in _jailers.Order())
        {
            var id = world.LastingIds.Find(new LastingId(lasting));
            if (Ours(world, id) is not { IsPlayer: true, IsImprisoned: false, DiedTick: < 0, Medical: { Unconscious: false } } || Where(world, id) is not { } at) continue;
            if (Resting(Cold(world, id)!)) continue;
            rounds.Add(id);
            cages.RemoveAll(cage => Flat(at, cage) <= RecruitMod.Settings.JailerRange);
        }

        if (cages.Count == 0 || !RecruitMod.Settings.AutoJailer) return rounds;
        if (_errands.Keys.Any(id => Cold(world, id) is not { } cold || !_jailers.Contains(cold.LastingId.Value))) return rounds;
        var helper = Closest(world, cages, RecruitMod.Settings.JailerRange, byWork: true);
        if (!helper.IsNone && !rounds.Contains(helper)) rounds.Add(helper);
        return rounds;
    }

    // Squads that run themselves, like the townspeople in the Fiefdom mod, get their orders from whoever runs them
    static bool Led(World world, CharacterCold cold) => world.Squads.Find(cold.SquadId) is not { Independent: true };

    // The free person of the player's closest to any of the places. By work: the idle first, then those training, on ordinary work, and at a
    // bench last; nobody who is treating, carrying or fighting
    static CharacterId Closest(World world, List<Vector3> places, float range, bool byWork)
    {
        var table = world.Characters;
        CharacterId best = CharacterId.None;
        float bestD = range;
        int bestWork = int.MaxValue;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (Clan.Ours(world, slot) is not { IsPlayer: true, IsImprisoned: false, DiedTick: < 0, InCombat: false, Medical: { Unconscious: false } } cold) continue;
            if (cold.Faction != Clan.Faction || SquadRegistry.IsAnimal(cold) || cold.SlaveState != 0 || cold.OrderQueue.Front is not null || !Led(world, cold)) continue;
            if (byWork && Resting(cold)) continue;
            int work = byWork ? Work(world, cold, (CharacterTask)table.Next[slot].Task) : 0;
            float d = places.Min(at => Flat(table.Next[slot].Position, at));
            if (work > AtBench || d >= range || work > bestWork || work == bestWork && d >= bestD) continue;
            (best, bestD, bestWork) = (table.IdOf(slot), d, work);
        }
        return best;
    }

    // All their jobs are switched off, by the player or by the Alarm Bell mod while people hide: no rounds either
    static bool Resting(CharacterCold cold) => (cold.Orders & CharacterOrders.AllJobsOff) != 0;

    const int AtBench = 4;

    // How much someone's work minds being interrupted: 0 idle, 1 training, 2 walking or resting, 3 farming, mining or hauling, 4 at a bench
    static int Work(World world, CharacterCold cold, CharacterTask task) => task switch
    {
        CharacterTask.Idle or CharacterTask.Wander => 0,
        CharacterTask.Treat or CharacterTask.Attack or CharacterTask.PickUp or CharacterTask.PutDown or CharacterTask.StealthKo => AtBench + 1,
        CharacterTask.Operate when cold.OperateSite is { } site && world.Machines.Find(site) is { } machine =>
            machine.Data.IsTraining ? 1 : machine.Data.IsCrafting || machine.Data.IsResearch ? AtBench : 3,
        CharacterTask.GoTo or CharacterTask.Follow or CharacterTask.Rest => 2,
        _ => 3,
    };

    enum Need { Food, Aid, Strip }

    // Each idle jailer recruits whoever nearby is ready (when the setting says not to ask), then takes one prisoner in the player's cages: the nearest that needs food first, else the
    // nearest that needs first aid, else the nearest who still has their things. Winning them over feeds them under the setting's hunger; breaking only when they'd pass out without. Food comes from their
    // own bag, or from storage when that has something that suits better (cheaper for a ration); a first aid kit from their bag or storage. With no
    // food anywhere the player is told, and wounds are treated meanwhile
    void StepJailers(World world)
    {
        var firstAid = world.SystemOf<FirstAidSystem>();
        var claimed = _errands.Values.Select(e => e.Prisoner).ToHashSet();
        var sentenced = Town.Sentenced(world);      // Fiefdom's townspeople take care of them
        foreach (var jailer in Rounds(world))
        {
            if (Ours(world, jailer) is not { IsPlayer: true, IsImprisoned: false, InCombat: false, DiedTick: < 0, Medical: { Unconscious: false } } cold)
                continue;
            if (_errands.ContainsKey(jailer) || cold.OrderQueue.Front is not null || Where(world, jailer) is not { } here) continue;

            (CharacterId Id, CharacterCold Cold, Vector3 Cage, Need Need, bool Ration)? best = null;
            float bestD = float.MaxValue;
            bool? food = null;   // whether there is any to give, looked up once someone is hungry
            foreach (var cage in world.Fixtures.Cages)
            {
                if (cage.Rack || cage.Occupant.IsNone || cage.Owner != Clan.Faction || claimed.Contains(cage.Occupant) || sentenced.Contains(cage.Id)) continue;
                if (Cold(world, cage.Occupant) is not { IsImprisoned: true, DiedTick: < 0, Medical: { } med } prisonerCold || SquadRegistry.IsAnimal(prisonerCold))
                    continue;
                float d = Flat(here, cage.Position);
                if (d > RecruitMod.Settings.JailerRange) continue;
                ulong prisonerLasting = world.LastingIds.GetOrGive(cage.Occupant).Value;
                var prisoner = Get(prisonerLasting);

                if (RecruitMod.Settings.RecruitWithoutAsking && !prisonerCold.IsPlayer && Handling(prisoner) != PrisonerMode.Off && prisoner.Ready && Room(world, cold, jailer))
                {
                    Trace($"jailer {cold.Name}: recruiting {prisonerCold.Name}");
                    Invite(world, new InviteCommand(cage.Occupant, jailer, Broken: prisoner.Loyalty < 100) { Tick = world.Tick });
                    claimed.Add(cage.Occupant);
                    continue;
                }

                var mode = Handling(prisoner);
                if (mode == PrisonerMode.Off) continue;
                bool ration = mode == PrisonerMode.Break;
                bool hungry = !IsSkeleton(prisonerCold) && world.GameHours - prisoner.LastFoodTry >= TreatRetryHours && med.Hunger < (ration ? RationBelow(firstAid, prisonerCold) : MedicalState.MaxHunger * RecruitMod.Settings.JailerFeedBelow / 100f);
                if (hungry && !(food ??= Carried(cold).Any(i => i.IsFood && i.Quantity > 0) || FindStore(world, jailer, i => i.IsFood, _ => 0) is not null))
                {
                    hungry = false;
                    TellNoFood(world);
                }
                bool hurt = !hungry && RecruitMod.Settings.JailerTreats && world.GameHours - prisoner.LastTreatTry >= TreatRetryHours && (IsSkeleton(prisonerCold) ? med.NeedsAid(prisonerCold.Race!, true) : AidNeed(firstAid, prisonerCold) > TreatAbove);
                if (!hungry && !hurt && (best is { Need: < Need.Strip } || !CanStrip(world, jailer, cold, prisonerCold, cage.Position))) continue;
                var need = hungry ? Need.Food : hurt ? Need.Aid : Need.Strip;
                // food beats first aid, and that beats taking their things; then the nearer
                bool better = best is null || need < best.Value.Need || need == best.Value.Need && d < bestD;
                if (better) (best, bestD) = ((cage.Occupant, prisonerCold, cage.Position, need, ration), d);
            }
            if (best is not { } pick) continue;
            claimed.Add(pick.Id);

            Trace($"jailer {cold.Name}: {(pick.Need == Need.Strip ? "searching" : pick.Need == Need.Aid ? "treating" : pick.Ration ? "giving a ration to" : "feeding")} {pick.Cold.Name}");
            if (pick.Need == Need.Strip)
            {
                var errand = new Errand { Prisoner = pick.Id, Strip = true, AtCage = true, Started = world.GameHours };
                if (Walk(world, jailer, pick.Cage, errand)) _errands[jailer] = errand;
                continue;
            }
            if (pick.Need == Need.Food)
            {
                var errand = new Errand { Prisoner = pick.Id, Ration = pick.Ration, Started = world.GameHours };
                var taste = Taste(world, best: !pick.Ration);
                float own = Carried(cold).Where(i => i.IsFood && i.Quantity > 0).Select(taste).DefaultIfEmpty(float.MaxValue).Min();
                var found = FindStore(world, jailer, i => i.IsFood, taste);
                if (own < float.MaxValue && (found is null || own <= found.Value.Taste))
                {
                    errand.AtCage = true;
                    if (Walk(world, jailer, pick.Cage, errand)) _errands[jailer] = errand;
                }
                else if (found is { } store)
                {
                    errand.Store = store.Id;
                    if (Walk(world, jailer, store.Position, errand)) _errands[jailer] = errand;
                }
                continue;
            }

            Get(pick.Cold.LastingId.Value).LastTreatTry = world.GameHours;
            bool Fits(ItemInstance i) => IsKitFor(i, pick.Cold);
            if (Carried(cold).Any(i => Fits(i) && i.Quantity > 0)) world.GiveOrder(jailer, AidOrder(pick.Cold), target: pick.Id);
            else if (FindStore(world, jailer, Fits, Taste(world, best: false)) is { } kitStore)
            {
                var errand = new Errand { Prisoner = pick.Id, Store = kitStore.Id, Kit = true, Started = world.GameHours };
                if (Walk(world, jailer, kitStore.Position, errand)) _errands[jailer] = errand;
            }
            else if (IsSkeleton(pick.Cold) && world.GameHours - _saidNoParts >= NoFoodEveryHours)
            {
                _saidNoParts = world.GameHours;
                Clan.Post(world, $"{pick.Cold.Name} needs repairs, and there's no skeleton repair kit in storage.");
            }
        }
    }

    void TellNoFood(World world)
    {
        if (world.GameHours - _saidNoFood < NoFoodEveryHours) return;
        _saidNoFood = world.GameHours;
        Clan.Post(world, "Your prisoners are hungry, and there's no food in storage for them.");
        Trace("told: no food");
    }

    // The game knocks a starving character out under a hunger that depends on their toughness: 0.9 for the weakest, lower for tougher ones
    static float RationBelow(FirstAidSystem? firstAid, CharacterCold c) => firstAid is null ? 0.93f
        : Math.Clamp(MedicalState.StarvationKoThreshold(firstAid.Constants, c.Stats?.ScaledToughness ?? 0, foodInStomach: false) + RationMargin, 0.2f, 0.95f);

    static bool IsKitFor(ItemInstance item, CharacterCold patient) => item.ItemFunction == (IsSkeleton(patient) ? RobotKitFunction : KitFunction);

    static TaskType AidOrder(CharacterCold patient) => IsSkeleton(patient) ? TaskType.FirstAidRobot : TaskType.FirstAidOrder;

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
        if (Cold(world, command.Prisoner) is not { IsPlayer: false, IsImprisoned: true, DiedTick: < 0 } prisonerCold) return;
        if (Ours(world, command.Talker) is not { IsPlayer: true } talker || !InPlayerCage(world, prisonerCold)) return;
        ulong id = prisonerCold.LastingId.Value;
        if (id == 0 || !_prisoners.TryGetValue(id, out var prisoner)) return;
        if (command.Broken ? prisoner.Despair < 100 : prisoner.Loyalty < 100) return;

        // The engine won't add someone still in a cage, so the cage is opened first; not when no squad has room, or they'd walk off free
        if (!Room(world, talker, command.Talker)) return;
        world.Fixtures.Release(world, command.Prisoner, Clan.Faction);
        string was = prisonerCold.Name;
        if (!Join(world, command.Prisoner, talker))
        {
            context.Log($"{prisonerCold.Name} was let out but every squad or the faction is full");
            return;
        }

        _prisoners.Remove(id);
        Publish();
        string who = was + Named(was, prisonerCold);
        Trace(command.Broken ? $"{who} swore themselves to you after being broken" : $"{who} joined after being won over");
    }

    static string Named(string was, CharacterCold cold) => cold.Name == was ? "" : $", now {cold.Name},";

    // "Dust Bandit" gets a name of their own from the game's lists. Someone the game already named, or who is one of a kind, keeps theirs.
    // The roll follows from the world and the person, so it comes out the same for everyone in a shared world
    void GiveName(World world, CharacterCold cold)
    {
        if (!RecruitMod.Settings.NameRecruits || population?.Data is not { Appearances: { } names } data) return;
        if (data.Db.Find(cold.RecordId) is not { } record || record.GetBool("named") || UniqueCharacters.IsUnique(record)) return;
        if (cold.Name != record.Name) return;       // renamed already

        var taken = new HashSet<string>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (Clan.Ours(world, slot) is { IsPlayer: true } own) taken.Add(own.Name);
        for (ulong attempt = 0; attempt < 20; attempt++)
        {
            ulong roll = Rng.Hash(world.Seed, cold.LastingId.Value << 8 | attempt, RngPurpose.Name);
            if (names.RandomName(cold.Appearance?.Female ?? false, roll) is not { } name) return;
            if (taken.Contains(name)) continue;
            cold.Name = name;
            return;
        }
    }

    const string NoRoomLine = "There's no room in any of our squads.";

    // The game's own test of a full squad or faction. It's private, so if a later version drops it the mod just tries to join
    static readonly MethodInfo? SquadFull = typeof(PopulationSystem).GetMethod("PlayerSquadFull", BindingFlags.Instance | BindingFlags.NonPublic,
        [typeof(World), typeof(Squad)]);

    // Whether any of the player's squads takes one more; if none does, the talker says so now and then
    bool Room(World world, CharacterCold talker, CharacterId who)
    {
        if (population is null) return false;
        if (SquadFull is null || world.Squads.All.Any(s => s.Faction == talker.Faction && !s.Independent && SquadFull.Invoke(population, [world, s]) is false)) return true;
        if (world.GameHours - _saidNoRoom >= NoRoomEveryHours)
        {
            _saidNoRoom = world.GameHours;
            Say(world, who, NoRoomLine, onlyWhenFree: false);
        }
        return false;
    }

    // The talker's squad first, then the player's other squads in id order
    bool Join(World world, CharacterId who, CharacterCold talker)
    {
        if (population is null) return false;
        if (JoinAny(world, who, talker) is false) return false;
        if (Cold(world, who) is { } cold)
        {
            world.LastingIds.GetOrGive(who);
            GiveName(world, cold);
        }
        return true;
    }

    bool JoinAny(World world, CharacterId who, CharacterCold talker)
    {
        if (Led(world, talker) && population!.JoinPlayerSquad(world, who, talker.SquadId)) return true;
        foreach (var squad in world.Squads.All.Where(s => s.Faction == talker.Faction && !s.Independent && s.Id != talker.SquadId).OrderBy(s => s.Id))
        {
            if (population!.JoinPlayerSquad(world, who, squad.Id)) return true;
        }
        return false;
    }

    static bool InPlayerCage(World world, CharacterCold cold) =>
        cold.InWhat is { } cageId && world.Fixtures.Find(cageId) is { } cage && cage.Owner == Clan.Faction;

    // A server keeps the player's people out of the world until someone joins, so the test switches wait for that
    static bool Here(World world)
    {
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (Ours(world, world.Characters.IdOf(slot)) is { IsPlayer: true }) return true;
        return false;
    }

    // The same, but only one of the clan's own people
    static CharacterCold? Ours(World world, CharacterId id) => Cold(world, id) is { } cold && Clan.Mine(cold) ? cold : null;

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
    static readonly string? TestMode = Environment.GetEnvironmentVariable("MEITOU_RECRUIT_JAILERS");   // "1": win over, "break": break, "auto" and "autowin": the same with nobody picked, "approve": "auto" with everyone approved, "names": the same with everyone ready to join, "strip": nobody picked, and nobody hungry
    static readonly bool Testing = TestMode is "1" or "break" or "auto" or "autowin" or "approve" or "names" or "strip";
    void Trace(string message)
    {
        context.Log(message);
        if (Testing) File.AppendAllText(Path.Combine(context.Folder, "jailer-test.txt"), message + Environment.NewLine);
    }

    void Publish()
    {
        Published = _prisoners.ToDictionary(pair => pair.Key, pair => (pair.Value.Loyalty, pair.Value.Despair));
        PublishedJailers = _jailers.ToHashSet();
        PublishedMode = _mode;
        PublishedModes = _prisoners.Where(pair => pair.Value.Mode != PrisonerMode.Follow).ToDictionary(pair => pair.Key, pair => pair.Value.Mode);
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(9);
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
            writer.Write((byte)prisoner.Mode);
            writer.Write(prisoner.Approved);
            writer.Write(prisoner.Told);
            writer.Write(prisoner.LastCaged);
        }
        writer.Write(_jailers.Count);
        foreach (ulong jailer in _jailers.Order()) writer.Write(jailer);
        writer.Write((byte)_mode);
        WriteLoads(writer);
        WriteWages(writer);
    }

    public void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        int version = reader.ReadInt32();
        if (version is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9)) return;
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
            if (version == 3 && reader.ReadBoolean()) prisoner.Mode = PrisonerMode.Break;   // was "Jailers: don't feed"
            if (version >= 4) prisoner.Mode = Known(reader.ReadByte(), PrisonerMode.Follow);
            if (version >= 5) (prisoner.Approved, prisoner.Told) = (reader.ReadBoolean(), reader.ReadBoolean());
            if (version >= 6) prisoner.LastCaged = reader.ReadDouble();
        }
        _jailers.Clear();
        if (version >= 3)
        {
            int jailers = reader.ReadInt32();
            for (int i = 0; i < jailers; i++) _jailers.Add(reader.ReadUInt64());
        }
        // Older jailers fed everyone, so they go on doing that; without any, prisoners start on the default
        _mode = version >= 4 ? Known(reader.ReadByte(), PrisonerMode.Break) : _jailers.Count > 0 ? PrisonerMode.WinOver : PrisonerMode.Break;
        _savedLoads.Clear();
        if (version >= 7) ReadLoads(reader);
        _hired.Clear();
        _answers.Clear();
        (_payday, _reminded, _lastWages) = (double.NaN, false, double.NaN);
        (_pay, _asked) = version >= 9 ? ((PayMode)reader.ReadByte(), reader.ReadBoolean()) : (PayMode.Simple, false);
        if (!Enum.IsDefined(_pay)) _pay = PayMode.Simple;
        if (version >= 8) ReadWages(reader);
        if (version == 8 && _hired.Count > 0) _pay = PayMode.Realistic;   // the only way it worked back then
        Publish();

        static PrisonerMode Known(byte saved, PrisonerMode otherwise) => Enum.IsDefined((PrisonerMode)saved) ? (PrisonerMode)saved : otherwise;
    }
}
