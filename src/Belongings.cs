using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace Recruit;

// Jailers empty a prisoner's pockets and take what they wear, then carry it to storage. As much as fits in one trip, so a loaded prisoner takes a few
sealed partial class RecruitSystem
{
    // What someone still has to put away. The item itself, or one it was stacked with
    sealed record Load(ItemInstance Item, int Count);

    readonly Dictionary<CharacterId, List<Load>> _loads = [];
    readonly List<(ulong Who, string Record, int Count)> _savedLoads = [];   // read from a save, matched up with the items once the world is there
    double _saidNoStorage = double.NegativeInfinity;

    // Everything of the prisoner's, what's in bags before the bags. Not robot limbs, shackles, or anything of the player's own people
    static List<ItemInstance> Belongings(CharacterCold prisoner)
    {
        if (prisoner is not { IsPlayer: false, Inventory: { } inventory }) return [];
        return [.. inventory.All().Where(i => !InventoryCommands.IsLimbSection(i.Section) && !i.IsLocked && !i.LockedOn && !i.Death && i.Quantity > 0)
            .OrderBy(i => i.Contents is not null)];
    }

    static bool HasRoom(Inventory into, ItemInstance item)
    {
        string section = item.Section;
        item.Section = "main";
        bool room = into.HasRoomFor(item);
        item.Section = section;
        return room;
    }

    // The player's best chest for something within range: by the game's own storage priorities, then one made for that kind of thing, then the nearest
    (Machine Machine, Vector3 Position)? ChestFor(World world, CharacterId who, Vector3 from, ItemInstance item)
    {
        (Machine, Vector3)? best = null;
        (int, bool, float) bestRank = default;
        foreach (var machine in world.Machines.All)
        {
            if (machine is not { Data.IsStorage: true, Closed: false, ShopStock: false, Storage: { } storage }) continue;
            if (world.Buildings.Find(machine.Site) is not { Complete: true, Destroyed: false } site || site.Owner != Clan.Faction || TownBoxes(world).Burning.Contains(machine.Site)) continue;
            float d = Flat(from, site.Position);
            if (d > RecruitMod.Settings.JailerRange || !machine.Data.TakesLoot(item.Record, item.Type) || !HasRoom(storage, item)) continue;
            var priority = world.StorageRank(who, machine.Site, StorageUse.Put, item.Record);
            if (priority == StoragePriority.Forbidden) continue;
            var rank = ((int)priority, machine.Data.IsStorageBuilding, -d);
            if (best is null || rank.CompareTo(bestRank) > 0) (best, bestRank) = ((machine, site.Position), rank);
        }
        return best;
    }

    bool IsCats(ItemInstance item) => item.ItemFunction == PlayerSystem.MoneyFunction && population?.Data is not null;

    // Whether this jailer can take something off the prisoner now. Tells the player when there's no chest for any of it
    bool CanStrip(World world, CharacterId jailer, CharacterCold cold, CharacterCold prisoner, Vector3 cage)
    {
        if (!RecruitMod.Settings.JailerStrips || cold.Inventory is not { } bag || _loads.ContainsKey(jailer)) return false;
        bool homeless = false;
        foreach (var item in Belongings(prisoner))
        {
            if (IsCats(item)) return true;
            if (item.Contents is { Items.Count: > 0 }) continue;
            if (ChestFor(world, jailer, cage, item) is null) homeless = true;
            else if (HasRoom(bag, item)) return true;
        }
        if (homeless) TellNoStorage(world, $"There's no room in storage for {prisoner.Name}'s things, so they keep them for now.");
        return false;
    }

    void TellNoStorage(World world, string message)
    {
        if (world.GameHours - _saidNoStorage < NoFoodEveryHours) return;
        _saidNoStorage = world.GameHours;
        Clan.Post(world, message);
        Trace("told: no room in storage");
    }

    // At the cage: takes whatever fits in the jailer's inventory and has a chest to go to. Cats go straight to the player
    void Strip(World world, CharacterId jailer, CharacterCold cold, CharacterId who, CharacterCold prisoner, Vector3 cage)
    {
        if (cold.Inventory is not { } bag || prisoner.Inventory is not { } theirs) return;
        bool marks = CrimeSystem.MarksTheft(world, cold, prisoner);
        var loads = new List<Load>();
        foreach (var item in Belongings(prisoner))
        {
            if (IsCats(item))
            {
                long cats = (long)(population!.Data.Items.Info(item.Record)?.Value ?? 0) * item.Quantity;
                if (!theirs.Remove(item)) continue;
                Clan.Me.Money += cats;
                Clan.Post(world, $"{cold.Name} found {cats:N0} cats on {prisoner.Name}.");
                continue;
            }
            if (item.Contents is { Items.Count: > 0 } || !HasRoom(bag, item) || ChestFor(world, jailer, cage, item) is null) continue;
            // Marked as taken from them, the same as when the player loots them by hand
            var was = item.Mark;
            if (marks && was == StolenMark.None) item.Mark = StolenMark.Of(prisoner, who);
            int moved = Shift(theirs, item, 0, bag);
            if (moved > 0) loads.Add(new Load(item, moved));
            else item.Mark = was;
        }
        Refresh(prisoner);
        Refresh(cold);
        Trace($"{cold.Name} took {loads.Sum(l => l.Count)} things off {prisoner.Name}, {Belongings(prisoner).Count} left: {string.Join(", ", loads.Select(l => l.Item.Name.Trim()))}");
        if (loads.Count > 0) _loads[jailer] = loads;
    }

    // Sends someone with things to put away to the nearest chest for any of it. What has nowhere to go stays with them
    void Stash(World world, CharacterId who, CharacterCold cold, int misses = 0)
    {
        if (!_loads.TryGetValue(who, out var loads) || Where(world, who) is not { } here) return;
        (Machine Machine, Vector3 Position)? next = null;
        foreach (var load in loads.ToList())
        {
            if (Held(cold, load) is not { } item) loads.Remove(load);
            else if (ChestFor(world, who, here, item) is { } chest)
            {
                if (next is null || Flat(here, chest.Position) < Flat(here, next.Value.Position)) next = chest;
            }
            else
            {
                loads.Remove(load);
                TellNoStorage(world, $"Storage is full, so {cold.Name} is still carrying a prisoner's things.");
            }
        }
        if (next is { } to)
        {
            var errand = new Errand { Stash = true, Store = to.Machine.Site, Misses = misses, Started = world.GameHours };
            if (Walk(world, who, to.Position, errand))
            {
                _errands[who] = errand;
                return;
            }
        }
        _loads.Remove(who);
    }

    // At the chest: everything that goes in it, then on to the next one
    void PutAway(World world, CharacterId who, CharacterCold cold, string storeId, int misses)
    {
        if (!_loads.TryGetValue(who, out var loads)) return;
        int put = 0;
        if (Where(world, who) is { } here && StorePosition(world, storeId) is { } at && Flat(here, at) <= StoreReach
            && world.Machines.Find(storeId) is { Closed: false, Storage: { } storage } machine)
            foreach (var load in loads.ToList())
            {
                if (Held(cold, load) is not { } item || !machine.Data.TakesLoot(item.Record, item.Type)) continue;
                int moved = Shift(cold.Inventory!, item, Math.Min(load.Count, item.Quantity), storage);
                if (moved == 0) continue;
                put += moved;
                loads.Remove(load);
                if (moved < load.Count) loads.Add(load with { Count = load.Count - moved });
            }
        Trace($"{cold.Name} put {put} things in {storeId}, {loads.Count} to go");
        if (put == 0)
        {
            // It filled up on the way, or they can't get there
            if (misses < 3) Stash(world, who, cold, misses + 1);
            else _loads.Remove(who);
            return;
        }
        world.Machines.Touch();
        Refresh(cold);
        if (loads.Count == 0) _loads.Remove(who);
        else Stash(world, who, cold);
    }

    // Out of the world while their player is offline
    static bool Away(World world, CharacterId who) => !who.IsNone && !world.Characters.TryResolveNext(who, out _)
        && world.Characters.IdOf(who.Slot) == who && world.Characters.Cold(who.Slot) is { DiedTick: < 0 } cold && Clan.Mine(cold);

    // Whoever was called away with a prisoner's things on them puts them away once they're free
    void FinishLoads(World world)
    {
        foreach (var who in _loads.Keys.ToList())
        {
            if (_errands.ContainsKey(who)) continue;
            if (Away(world, who)) continue;
            if (Ours(world, who) is not { IsPlayer: true, DiedTick: < 0 } cold) _loads.Remove(who);
            else if (cold is { IsImprisoned: false, InCombat: false, Medical: { Unconscious: false } } && cold.OrderQueue.Front is null && !Resting(cold)) Stash(world, who, cold);
        }
    }

    // The item while it's still in their inventory or backpack: not when they've put it on, used it up or handed it over
    static ItemInstance? Held(CharacterCold cold, Load load)
    {
        var loose = Carried(cold).Where(i => i.Quantity > 0 && InventoryCommands.IsGridSection(i.Section)).ToList();
        return loose.Contains(load.Item) ? load.Item : loose.Find(i => InventoryCommands.Stackable(i, load.Item) && i.Mark == load.Item.Mark);
    }

    // Moves so many of a stack (0: all) out of an inventory or a bag in it. Returns how many went
    static int Shift(Inventory from, ItemInstance item, int count, Inventory to)
    {
        var grid = from.Items.Contains(item) ? from : from.Items.Find(i => i.Contents?.Items.Contains(item) == true)?.Contents;
        return grid is null ? 0 : InventoryCommands.MoveUnits(grid, item, count, to);
    }

    void Refresh(CharacterCold cold)
    {
        if (population?.Data is { } data) CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
    }

    // For the headless test: dresses prisoners in copies of what's in the player's chests, since the saved ones were looted already
    void DressUp(World world)
    {
        var gear = world.Machines.All.Where(m => m.Data.IsStorage && world.Buildings.Find(m.Site)?.Owner == Clan.Faction).SelectMany(m => m.Storage?.Items ?? [])
            .Where(i => i.Type is Meitou.Data.Fcs.FcsRecordType.Armour or Meitou.Data.Fcs.FcsRecordType.Weapon or Meitou.Data.Fcs.FcsRecordType.Container && !i.IsLocked).ToList();
        foreach (var cage in world.Fixtures.Cages)
        {
            if (cage.Occupant.IsNone || Cold(world, cage.Occupant) is not { IsPlayer: false, Inventory: { } inventory } cold) continue;
            var on = gear.Select(i => i.WithQuantity(1)).Where(i => i.Contents is null ? InventoryCommands.TryEquip(inventory, i, cold) : InventoryCommands.TryWearBag(inventory, i, cold)).ToList();
            Refresh(cold);
            Trace($"dressed {cold.Name}: {string.Join(", ", on.Select(i => $"{i.Name.Trim()} ({i.Section})"))}");
        }
    }

    // For the headless test: nothing may go missing or be made on the way
    static string GearCount(World world)
    {
        static bool Gear(ItemInstance i) => i.Type is Meitou.Data.Fcs.FcsRecordType.Armour or Meitou.Data.Fcs.FcsRecordType.Weapon;
        var all = world.Machines.All.SelectMany(m => m.Storage?.All() ?? []).ToList();
        for (int slot = 0; slot < world.Characters.HighWater; slot++) all.AddRange(world.Characters.Cold(slot)?.Inventory?.All() ?? []);
        all.RemoveAll(i => !Gear(i));
        return $"{all.Sum(i => i.Quantity)} in {all.Count}, {string.Join(";", all.GroupBy(i => i.Name.Trim()).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Sum(i => i.Quantity)}"))}";
    }

    void WriteLoads(BinaryWriter writer)
    {
        var all = _loadsForSave;
        writer.Write(all.Count);
        foreach (var (who, record, count) in all)
        {
            writer.Write(who);
            writer.Write(record);
            writer.Write(count);
        }
    }

    void ReadLoads(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++) _savedLoads.Add((reader.ReadUInt64(), reader.ReadString(), reader.ReadInt32()));
    }

    // Kept up to date while things are carried, since saving can't look people up
    List<(ulong Who, string Record, int Count)> _loadsForSave = [];
    void NoteLoads(World world) => _loadsForSave = _loads.Count == 0 ? [] :
        [.. _loads.SelectMany(pair => pair.Value.Select(l => (Value: Away(world, pair.Key) ? world.Characters.Cold(pair.Key.Slot)!.LastingId.Value : world.LastingIds.GetOrGive(pair.Key).Value, l.Item.Record, l.Count))).OrderBy(l => l.Value)];

    void FindSavedLoads(World world)
    {
        foreach (var (lasting, record, count) in _savedLoads)
        {
            var who = world.LastingIds.Find(new LastingId(lasting));
            if (Ours(world, who) is not { IsPlayer: true } cold) continue;
            if (!_loads.TryGetValue(who, out var loads)) loads = [];
            if (Carried(cold).FirstOrDefault(i => i.Record == record && InventoryCommands.IsGridSection(i.Section) && !loads.Exists(l => l.Item == i)) is not { } item) continue;
            loads.Add(new Load(item, count));
            _loads[who] = loads;
        }
        _savedLoads.Clear();
        NoteLoads(world);
    }
}
