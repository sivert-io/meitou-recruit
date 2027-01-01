using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace Recruit;

// In a shared game the mod's simulation side only runs on the server, and everyone playing has just the interface, the one hosting too. So the
// server sends along what the interface shows. My other mods have the same file

// What goes from the server to the players, for each clan. Received: it came from a server, and wasn't made in this game
sealed record Shared<T>(List<(int Clan, T View)> Clans, bool Received);

static class Coop
{
    const int AskedForMs = 4000;
    public static long AskedUntil = long.MinValue;     // for the clan whose turn it is

    // Whether this game is someone else's, or the one you host: the simulation runs on a server
    public static volatile bool Joined;

    // The other players' clans. The game calls their people player characters too, but they aren't ours to give jobs
    public static int[] Others = [];
    public static bool Theirs(CharacterSnapshot person) => Array.IndexOf(Others, person.Faction) >= 0;

    public static bool Server(World world) => world.Settings.Server is not null;

    // The server can't see if a window is open, so the players' windows keep asking while they are
    public static void Ask(World world)
    {
        if (Server(world)) AskedUntil = Environment.TickCount64 + AskedForMs;
    }

    public static bool Asked => Environment.TickCount64 < AskedUntil;

    // How often an open window asks for news. In your own game only while it's paused, since the simulation's own turns don't come then
    public static bool Due(bool paused, long asked, int everyMs) => (paused || Joined) && Environment.TickCount64 - asked > (Joined ? Math.Max(1000, everyMs) : everyMs);
}

static class Coop<T> where T : notnull
{
    static Shared<T>? _sent, _applied;
    static int _appliedFor;

    // The same object for as long as nothing changed, so it's only packed once
    public static object Send(List<(int Clan, T View)> now)
    {
        if (_sent is null || !_sent.Clans.SequenceEqual(now)) _sent = new Shared<T>(now, false);
        return _sent;
    }

    // Every frame: what the server sent takes the place of what the simulation would have filled in here
    public static void Receive(WorldSnapshot snapshot, Action<T> apply)
    {
        var got = snapshot.Extra<Shared<T>>();
        if (got is { Received: false }) (Coop.Joined, Coop.Others) = (false, []);
        if (got is not { Received: true }) return;
        Coop.Joined = true;
        int mine = snapshot.Viewer.Faction;
        if (ReferenceEquals(got, _applied) && mine == _appliedFor) return;
        Coop.Others = [.. got.Clans.Select(c => c.Clan).Where(c => c != mine)];
        int at = got.Clans.FindIndex(c => c.Clan == mine);
        if (at < 0) return;     // a clan from just now: its turn comes in a moment
        (_applied, _appliedFor) = (got, mine);
        apply(got.Clans[at].View);
    }
}

sealed class SharedCodec<T> : ISnapshotExtraCodec<Shared<T>> where T : notnull
{
    const int Most = 8 << 20;   // more than this isn't ours

    static readonly JsonSerializerOptions Options = new() { IncludeFields = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    Shared<T>? _packed;
    byte[] _bytes = [];

    public void Write(BinaryWriter writer, Shared<T> shared)
    {
        if (!ReferenceEquals(shared, _packed))
        {
            var packed = new MemoryStream();
            using (var small = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) JsonSerializer.Serialize(small, shared.Clans, Options);
            (_bytes, _packed) = (packed.ToArray(), shared);
        }
        writer.Write(_bytes.Length);
        writer.Write(_bytes);
    }

    public Shared<T> Read(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length is < 0 or > Most) throw new InvalidDataException("Something broken from the server.");
        using var small = new DeflateStream(new MemoryStream(reader.ReadBytes(length)), CompressionMode.Decompress);
        return new Shared<T>(JsonSerializer.Deserialize<List<(int, T)>>(small, Options) ?? throw new InvalidDataException("Something empty from the server."), true);
    }
}
