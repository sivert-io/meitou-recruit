using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Network;

namespace Recruit;

// In a shared game the mod's simulation side only runs on the server, and everyone playing has just the interface, the one hosting too. So the
// server sends along what the interface shows: loyalty, jailers, pay, and the settings that decide a price
sealed record RecruitView(
    IReadOnlyDictionary<ulong, (float Loyalty, float Despair)> Progress,
    IReadOnlySet<ulong> Jailers,
    PrisonerMode Mode,
    IReadOnlyDictionary<ulong, PrisonerMode> Modes,
    IReadOnlyList<(CharacterId Who, string Name, int Mode, bool Approved, bool Out, float Hunger, float Loyalty, float Despair, float HoursLeft)> Rows,
    IReadOnlySet<CharacterId> Skeletons,
    IReadOnlyDictionary<ulong, HiredView> Hired,
    Tuple<double, long> Payday,
    PayMode Pay,
    bool Asked,
    IReadOnlyDictionary<CharacterId, (long Fee, long Pay)> Offers)
{
    // Only set on one that came from a server. A game of your own has the values already
    public RecruitSettings? Settings { get; init; }
}

sealed class RecruitViewCodec : ISnapshotExtraCodec<RecruitView>
{
    const int Most = 100_000;   // more of anything than this isn't ours

    public void Write(BinaryWriter writer, RecruitView view)
    {
        writer.Write(view.Progress.Count);
        foreach (var (id, (loyalty, despair)) in view.Progress)
        {
            writer.Write(id);
            writer.Write(loyalty);
            writer.Write(despair);
        }
        writer.Write(view.Jailers.Count);
        foreach (ulong id in view.Jailers) writer.Write(id);
        writer.Write((byte)view.Mode);
        writer.Write(view.Modes.Count);
        foreach (var (id, mode) in view.Modes)
        {
            writer.Write(id);
            writer.Write((byte)mode);
        }
        writer.Write(view.Rows.Count);
        foreach (var row in view.Rows)
        {
            Ids.Write(writer, row.Who);
            writer.Write(row.Name);
            writer.Write(row.Mode);
            writer.Write(row.Approved);
            writer.Write(row.Out);
            writer.Write(row.Hunger);
            writer.Write(row.Loyalty);
            writer.Write(row.Despair);
            writer.Write(row.HoursLeft);
        }
        writer.Write(view.Skeletons.Count);
        foreach (var id in view.Skeletons) Ids.Write(writer, id);
        writer.Write(view.Hired.Count);
        foreach (var (id, deal) in view.Hired)
        {
            writer.Write(id);
            writer.Write(deal.Pay);
            writer.Write(deal.Settled);
            writer.Write(deal.Owed);
            writer.Write(deal.LeavesIn);
            writer.Write(deal.CanTalk);
            writer.Write(deal.AgreedToWait);
        }
        writer.Write(view.Payday.Item1);
        writer.Write(view.Payday.Item2);
        writer.Write((byte)view.Pay);
        writer.Write(view.Asked);
        writer.Write(view.Offers.Count);
        foreach (var (id, (fee, pay)) in view.Offers)
        {
            Ids.Write(writer, id);
            writer.Write(fee);
            writer.Write(pay);
        }

        var s = RecruitMod.Settings;
        writer.Write(s.MonthlyPay);
        writer.Write(s.UpFront);
        writer.Write(s.BasePrice);
        writer.Write(s.PerMemberPercent);
        writer.Write(s.FighterCurve);
        writer.Write(s.Willpower);
        writer.Write(s.RecruitWithoutAsking);
    }

    public RecruitView Read(BinaryReader reader)
    {
        var progress = new Dictionary<ulong, (float, float)>();
        for (int n = Count(reader); n > 0; n--) progress[reader.ReadUInt64()] = (reader.ReadSingle(), reader.ReadSingle());
        var jailers = new HashSet<ulong>();
        for (int n = Count(reader); n > 0; n--) jailers.Add(reader.ReadUInt64());
        var mode = (PrisonerMode)reader.ReadByte();
        var modes = new Dictionary<ulong, PrisonerMode>();
        for (int n = Count(reader); n > 0; n--) modes[reader.ReadUInt64()] = (PrisonerMode)reader.ReadByte();
        var rows = new List<(CharacterId, string, int, bool, bool, float, float, float, float)>();
        for (int n = Count(reader); n > 0; n--)
            rows.Add((Ids.Read(reader), reader.ReadString(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadSingle(),
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
        var skeletons = new HashSet<CharacterId>();
        for (int n = Count(reader); n > 0; n--) skeletons.Add(Ids.Read(reader));
        var hired = new Dictionary<ulong, HiredView>();
        for (int n = Count(reader); n > 0; n--)
            hired[reader.ReadUInt64()] = new HiredView(reader.ReadInt64(), reader.ReadSingle(), reader.ReadInt64(), reader.ReadDouble(),
                reader.ReadBoolean(), reader.ReadBoolean());
        var payday = Tuple.Create(reader.ReadDouble(), reader.ReadInt64());
        var (pay, asked) = ((PayMode)reader.ReadByte(), reader.ReadBoolean());
        var offers = new Dictionary<CharacterId, (long, long)>();
        for (int n = Count(reader); n > 0; n--) offers[Ids.Read(reader)] = (reader.ReadInt64(), reader.ReadInt64());
        return new RecruitView(progress, jailers, mode, modes, rows, skeletons, hired, payday, pay, asked, offers)
        {
            Settings = new RecruitSettings
            {
                MonthlyPay = reader.ReadInt32(),
                UpFront = reader.ReadInt32(),
                BasePrice = reader.ReadInt32(),
                PerMemberPercent = reader.ReadInt32(),
                FighterCurve = reader.ReadDouble(),
                Willpower = reader.ReadBoolean(),
                RecruitWithoutAsking = reader.ReadBoolean(),
            },
        };
    }

    static int Count(BinaryReader reader) =>
        reader.ReadInt32() is >= 0 and <= Most and var n ? n : throw new InvalidDataException("Recruit: a broken list from the server.");
}

sealed partial class RecruitSystem : ISnapshotSource
{
    const float OfferRange = 500;   // well past where anyone starts a talk

    static RecruitView? _applied;
    // What the people around the player's own would ask. A game only knows the skills of those its own player has selected, so someone who joined
    // can't work out a price, and neither can anyone for a prisoner they only right-click
    static volatile IReadOnlyDictionary<CharacterId, (long Fee, long Pay)> _offers = new Dictionary<CharacterId, (long, long)>();

    // Null until the server has sent it, a moment after walking up to someone
    public static (long Fee, long Pay)? Offer(CharacterSnapshot person, int factionHeads)
    {
        if (person.StoredSkills.Count == 0) return _offers.TryGetValue(person.Id, out var sent) ? sent : null;
        var skill = Rules.Stored(person.StoredSkills);
        return (Rules.Fee(skill, factionHeads), Rules.Monthly(skill));
    }

    static (long Fee, long Pay) Asks(CharacterCold person, int factionHeads)
    {
        float Skill(StatsEnumerated stat) => person.Stats?.Stored(stat) ?? 0;
        return (Rules.Fee(Skill, factionHeads), Rules.Monthly(Skill));
    }

    static void FindOffers(World world)
    {
        var table = world.Characters;
        var own = new List<Vector3>();
        for (int slot = 0; slot < table.HighWater; slot++)
            if (table.Cold(slot) is { IsPlayer: true, DiedTick: < 0 }) own.Add(table.Next[slot].Position);
        int heads = SquadManagement.FactionHeads(world);
        var found = new Dictionary<CharacterId, (long, long)>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: false, DiedTick: < 0 } cold || SquadRegistry.IsAnimal(cold)) continue;
            var at = table.Next[slot].Position;
            if (own.Exists(spot => Flat(spot, at) <= OfferRange)) found[table.IdOf(slot)] = Asks(cold, heads);
        }
        _offers = found;
    }

    // On the server and in a game of your own
    object? ISnapshotSource.Publish(World world) =>
        new RecruitView(Published, PublishedJailers, PublishedMode, PublishedModes, PublishedRows, PublishedSkeletons, PublishedHired, PublishedPayday, Pay,
            PublishedAsked, _offers);

    // On a player's side of a shared game: what the server sent takes the place of what the simulation would have filled in here
    internal static void Receive(WorldSnapshot snapshot)
    {
        if (snapshot.Extra<RecruitView>() is not { Settings: { } settings } view || ReferenceEquals(view, _applied)) return;
        _applied = view;
        RecruitMod.Now = settings;
        (Published, PublishedJailers, PublishedMode, PublishedModes) = (view.Progress, view.Jailers, view.Mode, view.Modes);
        (PublishedRows, PublishedSkeletons, PublishedHired, PublishedPayday) = (view.Rows, view.Skeletons, view.Hired, view.Payday);
        (Pay, PublishedAsked, _offers) = (view.Pay, view.Asked, view.Offers);
    }
}
