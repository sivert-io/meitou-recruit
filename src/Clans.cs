using System.Text;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Recruit;

// On a server every clan can have its own people, buildings and money. The mod's simulation side is written for one of them, so here each clan gets
// one of its own. In your own game, or when everyone plays the same faction, there is just the one. My other mods have the same file

// The clan whose turn it is
static class Clan
{
    [ThreadStatic] static PlayerFaction? _me;

    public static PlayerFaction Me => _me ?? throw new InvalidOperationException("Nobody's turn.");
    public static int Faction => Me.Index;
    public static bool First { get; private set; } = true;
    public static int? Now => _me?.Index;

    // One of their own people
    public static bool Mine(CharacterCold cold) => cold.IsPlayer && Me.Includes(cold);

    public static CharacterCold? Ours(World world, int slot) => world.Characters.Cold(slot) is { } cold && Mine(cold) ? cold : null;

    public static void Post(World world, string message) => world.Post(Me, message);

    public static PlayerFaction? Turn(PlayerFaction? whose, bool first)
    {
        var before = _me;
        (_me, First) = (whose, first);
        return before;
    }
}

// The simulation side for one clan. Screen: what it has put out for the interface, which is static since a game of your own has only one
interface IClanBrain<TView> : IWorldReady
{
    object Screen { get; set; }
    object Blank { get; }
    TView Shown { get; }
}

abstract class PerClan<TView>(Func<IClanBrain<TView>> make) : ITickSystem, IWorldReady, ISnapshotSource
{
    sealed class Side(IClanBrain<TView> brain)
    {
        public readonly IClanBrain<TView> Brain = brain;
        public object Screen = brain.Blank;
        public long Asked = long.MinValue;
        public PlayerFaction? Me;
    }

    static readonly byte[] Mark = Encoding.ASCII.GetBytes("SVCLANS1");

    readonly List<Side> _sides = [new(make())];
    readonly Dictionary<int, byte[]> _saved = [];       // what other clans had in the save, by their place in the list, until they're here
    int _turn = -1;

    void Run(int side, Action<IClanBrain<TView>> what)
    {
        var at = _sides[side];
        var before = _turn;
        bool first = Clan.First, swap = _sides.Count > 1 && before != side;
        if (swap && before >= 0) Keep(_sides[before]);
        if (swap) Show(at);
        _turn = side;
        var was = Clan.Turn(at.Me, side == 0);
        try { what(at.Brain); }
        finally
        {
            Clan.Turn(was, first);
            _turn = before;
            if (swap)
            {
                Keep(at);
                if (before >= 0) Show(_sides[before]);
            }
        }

        static void Keep(Side side) => (side.Screen, side.Asked) = (side.Brain.Screen, Coop.AskedUntil);
        static void Show(Side side) => (side.Brain.Screen, Coop.AskedUntil) = (side.Screen, side.Asked);
    }

    protected void Each(World world, Action<IClanBrain<TView>> what)
    {
        Meet(world);
        for (int i = 0; i < _sides.Count; i++)
            if (i == 0 || _sides[i].Me is { Exists: true, Dissolved: false }) Run(i, what);
    }

    // Clans can be founded at any time, and only a server has more than one
    void Meet(World world)
    {
        var clans = world.Players.Factions;
        _sides[0].Me = clans[0];
        if (!Coop.Server(world)) return;
        while (_sides.Count < clans.Count)
        {
            int place = _sides.Count;
            if (place == 1) (_sides[0].Screen, _sides[0].Asked) = (_sides[0].Brain.Screen, Coop.AskedUntil);
            _sides.Add(new Side(make()) { Me = clans[place] });
            bool known = _saved.Remove(place, out var data);
            Run(place, brain =>
            {
                if (known && brain is IModSaveData saves) saves.Read(new MemoryStream(data!));
                brain.Ready(world, known);
            });
        }
    }

    public void Ready(World world, bool fromSave)
    {
        _sides.RemoveRange(1, _sides.Count - 1);
        _sides[0].Me = world.Players.Factions[0];
        Run(0, brain => brain.Ready(world, fromSave));
        Meet(world);
    }

    public void SlowWorld(World world) => Each(world, brain => brain.SlowWorld(world));

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        Meet(world);
        if (_sides.Count == 1)
        {
            Run(0, brain => brain.Inputs(world, commands));
            return;
        }
        if (commands.Count == 0) return;
        // Everyone decides for their own clan only
        for (int i = 0; i < _sides.Count; i++)
        {
            var theirs = commands.Where(c => world.Players.SeatOf(c)?.Faction == _sides[i].Me).ToList();
            if (theirs.Count > 0) Run(i, brain => brain.Inputs(world, theirs));
        }
    }

    object? ISnapshotSource.Publish(World world)
    {
        Meet(world);
        var all = new List<(int, TView)>(_sides.Count);
        for (int i = 0; i < _sides.Count; i++)
        {
            int clan = _sides[i].Me!.Index;
            Run(i, brain => all.Add((clan, brain.Shown)));
        }
        return Send(all);
    }

    protected abstract object Send(List<(int Clan, TView View)> all);

    // The first clan is saved the way it always was. The others come after it, where an older version of the mod doesn't look
    public void Write(Stream stream)
    {
        ((IModSaveData)_sides[0].Brain).Write(stream);
        var others = new SortedDictionary<int, byte[]>(_saved);
        for (int i = 1; i < _sides.Count; i++)
        {
            var one = new MemoryStream();
            ((IModSaveData)_sides[i].Brain).Write(one);
            others[i] = one.ToArray();
        }
        if (others.Count == 0) return;
        var tail = new MemoryStream();
        using var writer = new BinaryWriter(tail);
        writer.Write(others.Count);
        foreach (var (place, data) in others)
        {
            writer.Write(place);
            writer.Write(data.Length);
            writer.Write(data);
        }
        writer.Write((int)tail.Length);
        writer.Write(Mark);
        writer.Flush();
        tail.WriteTo(stream);
    }

    public void Read(Stream stream)
    {
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        byte[] all = copy.ToArray();
        _saved.Clear();
        _sides.RemoveRange(1, _sides.Count - 1);
        int own = all.Length;
        if (all.Length > Mark.Length + 8 && all.AsSpan(^Mark.Length..).SequenceEqual(Mark))
        {
            int length = BitConverter.ToInt32(all, all.Length - Mark.Length - 4);
            int start = all.Length - Mark.Length - 4 - length;
            if (length >= 4 && start >= 0)
            {
                own = start;
                using var reader = new BinaryReader(new MemoryStream(all, start, length));
                for (int n = reader.ReadInt32(); n > 0; n--)
                {
                    int place = reader.ReadInt32();
                    _saved[place] = reader.ReadBytes(reader.ReadInt32());
                }
            }
        }
        ((IModSaveData)_sides[0].Brain).Read(new MemoryStream(all, 0, own));
    }
}
