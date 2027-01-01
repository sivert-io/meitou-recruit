using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Network;

namespace Recruit;

// What the player can bring up with someone they hired. The numbers cross between machines, so they never change
public enum PayAsk : byte { Less = 0, Free = 1, Wait = 2 }

// How hiring works in this game. Saved, so the numbers never change
public enum PayMode : byte { Simple = 0, Wages = 1, Realistic = 2 }

// Marked so it goes through while the game is paused, since the question pauses it
public sealed record PayModeCommand(PayMode Mode) : SimCommand, IPausedCommand;

sealed class PayModeCodec : ICommandCodec<PayModeCommand>
{
    public void Write(BinaryWriter writer, PayModeCommand command) => writer.Write((byte)command.Mode);

    public PayModeCommand Read(BinaryReader reader, long tick)
    {
        var mode = (PayMode)reader.ReadByte();
        if (!Enum.IsDefined(mode)) throw new InvalidDataException("Unknown way to hire.");
        return new PayModeCommand(mode) { Tick = tick };
    }
}

public sealed record PayTalkCommand(CharacterId Who, CharacterId Asker, PayAsk Ask) : SimCommand;

sealed class PayTalkCodec : ICommandCodec<PayTalkCommand>
{
    public void Write(BinaryWriter writer, PayTalkCommand command)
    {
        Ids.Write(writer, command.Who);
        Ids.Write(writer, command.Asker);
        writer.Write((byte)command.Ask);
    }

    public PayTalkCommand Read(BinaryReader reader, long tick)
    {
        var who = Ids.Read(reader);
        var asker = Ids.Read(reader);
        var ask = (PayAsk)reader.ReadByte();
        if (!Enum.IsDefined(ask)) throw new InvalidDataException("Unknown pay question.");
        return new PayTalkCommand(who, asker, ask) { Tick = tick };
    }
}

// Someone hired for a wage. Times are game hours
sealed class Hired
{
    public long Pay;              // cats for 30 days while they're new
    public float Settled;         // 0..100; full means they're one of you and work for free
    public double PaidUntil;      // their work up to here is paid for or owed
    public long Owed;             // left unpaid on a payday
    public double LateSince = double.NaN;   // when the unpaid payday was
    public double ExtraPatience;  // hours they agreed to wait on top
    public double LastTalk = double.NegativeInfinity;
    public bool AgreedToWait, Warned;

    public bool Late => Owed > 0;
}

// Hired people, for the interface: what they get for 30 days now, how settled in they are, what they're owed and the hours until they leave
readonly record struct HiredView(long Pay, float Settled, long Owed, double LeavesIn, bool CanTalk, bool AgreedToWait);

// Monthly wages for hired people. Everyone is paid on the same day, for the days since their last pay. People from a cage never ask for pay
sealed partial class RecruitSystem
{
    static readonly int WagesEveryTicks = WageTest is null ? 60 : 5;
    const int MonthDays = 30;
    const double TalkEveryDays = 10;

    readonly Dictionary<ulong, Hired> _hired = [];
    readonly List<(long Tick, CharacterId Who, string Line)> _answers = [];   // what they say back a moment later; not saved
    double _payday = double.NaN;     // the next one
    bool _reminded;
    double _lastWages = double.NaN;

    internal static volatile IReadOnlyDictionary<ulong, HiredView> PublishedHired = new Dictionary<ulong, HiredView>();
    // Hours until payday and what it will cost
    internal static volatile Tuple<double, long> PublishedPayday = Tuple.Create(0.0, 0L);

    PayMode _pay = PayMode.Simple;   // until the player picks something else
    bool _asked;                     // they've answered, or closed the question

    // For the interface and the prices. Asked is true until a game says otherwise, so nothing pops up in the main menu
    internal static volatile PayMode Pay = PayMode.Simple;
    internal static volatile bool PublishedAsked = true;

    void PublishPayMode() => (Pay, PublishedAsked) = (_pay, _asked);

    void SetPayMode(World world, PayMode mode)
    {
        _asked = true;
        if (mode != _pay)
        {
            _pay = mode;
            if (mode == PayMode.Simple)
            {
                int free = _hired.Count;
                _hired.Clear();
                (_payday, _reminded) = (double.NaN, false);
                if (free > 0) Tell(world, $"{People(free)} you were paying now {(free == 1 ? "works" : "work")} for free.");
            }
            // Pay that has been late for months in Wages mode gets the full patience from here, or they'd all walk out at once
            foreach (var deal in _hired.Values.Where(d => d.Late))
                (deal.LateSince, deal.ExtraPatience, deal.AgreedToWait, deal.Warned) = (world.GameHours, 0, false, false);
        }
        PublishPayMode();
        FindOffers(world);
        PublishWages(world.GameHours);
    }

    // The test switch runs a game day in seconds, since the headless checker only covers a few hours
    static readonly string? WageTest = Environment.GetEnvironmentVariable("MEITOU_RECRUIT_WAGES")?.Split('-')[0];   // "rich" or "broke"
    static readonly string? WageTestMode = Environment.GetEnvironmentVariable("MEITOU_RECRUIT_WAGES")?.Split('-').ElementAtOrDefault(1);   // -wages, -simple or -switch
    static readonly double Day = WageTest is null ? 24 : 0.005;
    bool _wagesSeeded;

    void StepWages(World world)
    {
        for (int i = _answers.Count - 1; i >= 0; i--)
        {
            if (world.Tick < _answers[i].Tick) continue;
            Say(world, _answers[i].Who, _answers[i].Line, onlyWhenFree: false);
            _answers.RemoveAt(i);
        }
        if (WageTest is not null) SeedWages(world);
        if (world.Tick % WagesEveryTicks != 0) return;

        double now = world.GameHours;
        double hours = double.IsNaN(_lastWages) ? 0 : Math.Max(0, now - _lastWages);
        _lastWages = now;
        if (_hired.Count == 0)
        {
            _payday = double.NaN;
            if (PublishedHired.Count > 0) PublishWages(now);
            return;
        }

        // While all of a clan's players are offline its people wait too: nobody gets paid, loses patience or settles in
        if (Coop.Server(world) && Present(world) is null)
        {
            foreach (var deal in _hired.Values)
            {
                deal.PaidUntil += hours;
                if (deal.Late) deal.LateSince += hours;
            }
            _payday += hours;
            PublishWages(now);
            return;
        }

        var s = RecruitMod.Settings;
        var people = new List<(ulong Id, CharacterId Who, CharacterCold Cold, Hired Deal)>();
        var seen = new HashSet<ulong>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (Clan.Ours(world, slot) is not { IsPlayer: true, DiedTick: < 0 } cold || !_hired.TryGetValue(cold.LastingId.Value, out var deal)) continue;
            if (seen.Add(cold.LastingId.Value)) people.Add((cold.LastingId.Value, world.Characters.IdOf(slot), cold, deal));
        }
        foreach (ulong gone in _hired.Keys.Where(id => !seen.Contains(id)).ToList()) _hired.Remove(gone);   // died, or you sent them away
        people.Sort((a, b) => a.Id.CompareTo(b.Id));

        double period = s.PaydayEvery * Day;
        if (double.IsNaN(_payday)) (_payday, _reminded) = (now + period, false);
        if (_payday > now + period) _payday = now + period;     // the setting was turned down

        foreach (var p in people)
        {
            // Someone else holds them: they aren't working for you, and they don't blame you for the pay either
            if (p.Cold.IsImprisoned)
            {
                p.Deal.PaidUntil += hours;
                if (p.Deal.Late) p.Deal.LateSince += hours;
            }
            else if (!p.Deal.Late) p.Deal.Settled = Math.Min(100, p.Deal.Settled + (float)(100 * hours / (s.SettleDays * Day)));
        }

        foreach (var p in people.Where(p => p.Deal.Settled >= 100).ToList())
        {
            // The last days are still paid for, if there's money for it
            long last = Math.Min(DueNow(p.Deal, now), Math.Max(0, Clan.Me.Money));
            Clan.Me.Money -= last;
            _hired.Remove(p.Id);
            people.Remove(p);
            Say(world, p.Who, "Keep your money. This is my home now.");
            Tell(world, $"{p.Cold.Name} is one of you now and works for free.");
        }

        CollectLate(world, people, now);
        long cost = people.Sum(p => DueAt(p.Deal, _payday, now));
        if (!_reminded && now < _payday && _payday - now <= s.RemindDays * Day && cost > 0)
        {
            _reminded = true;
            string missing = Clan.Me.Money < cost ? $" You only have {Clan.Me.Money:N0}." : "";
            Tell(world, $"Payday is in {Days(_payday - now)}. {People(people.Count)} will cost {cost:N0} cats.{missing}");
        }
        if (now >= _payday) PayEveryone(world, people, now);
        LoseUnpaid(world, people, now);
        PublishWages(now);
    }

    // What the days since the last pay come to, at what they get now
    static long DueNow(Hired deal, double now) =>
        (long)Math.Round(Rules.PayNow(deal.Pay, deal.Settled) * Math.Max(0, now - deal.PaidUntil) / (MonthDays * Day));

    // The same for a day ahead, when they'll be a little more settled in
    static long DueAt(Hired deal, double at, double now)
    {
        double settled = Math.Min(100, deal.Settled + 100 * Math.Max(0, at - now) / (RecruitMod.Settings.SettleDays * Day));
        return (long)Math.Round(Rules.PayNow(deal.Pay, settled) * Math.Max(0, at - deal.PaidUntil) / (MonthDays * Day));
    }

    void PayEveryone(World world, List<(ulong Id, CharacterId Who, CharacterCold Cold, Hired Deal)> people, double now)
    {
        long spent = 0;
        int paid = 0;
        var unpaid = new List<(CharacterId Who, string Name)>();
        // The cheapest first, so as many as possible get their money
        foreach (var p in people.OrderBy(p => DueNow(p.Deal, now)).ThenBy(p => p.Id))
        {
            long due = DueNow(p.Deal, now);
            p.Deal.PaidUntil = Math.Max(p.Deal.PaidUntil, now);
            if (due <= 0) continue;
            if (!p.Deal.Late && Clan.Me.Money >= due)
            {
                Clan.Me.Money -= due;
                spent += due;
                paid++;
                continue;
            }
            if (!p.Deal.Late) (p.Deal.LateSince, p.Deal.ExtraPatience, p.Deal.AgreedToWait, p.Deal.Warned) = (now, 0, false, false);
            p.Deal.Owed += due;
            unpaid.Add((p.Who, p.Cold.Name));
        }
        (_payday, _reminded) = (now + RecruitMod.Settings.PaydayEvery * Day, false);

        if (paid > 0) Tell(world, $"Payday. You paid {People(paid)} {spent:N0} cats.");
        if (unpaid.Count == 0) return;
        long owed = people.Sum(p => p.Deal.Owed);
        string then = _pay == PayMode.Realistic ? "and they won't wait forever" : "and they won't settle in until you pay";
        Tell(world, unpaid.Count == 1
            ? $"You couldn't pay {unpaid[0].Name}. You owe them {owed:N0} cats, {then}."
            : $"You couldn't pay {People(unpaid.Count)}. You owe {owed:N0} cats, {then}.");
        Say(world, unpaid[0].Who, "So, where is my money?", onlyWhenFree: false);
    }

    // Late pay goes out by itself as soon as there's money: the one closest to leaving first
    void CollectLate(World world, List<(ulong Id, CharacterId Who, CharacterCold Cold, Hired Deal)> people, double now)
    {
        foreach (var p in people.Where(p => p.Deal.Late).OrderBy(p => LeavesIn(p.Deal, now)).ThenBy(p => p.Id))
        {
            if (Clan.Me.Money < p.Deal.Owed) continue;
            Clan.Me.Money -= p.Deal.Owed;
            Tell(world, $"You paid {p.Cold.Name} the {p.Deal.Owed:N0} cats you owed them.");
            Say(world, p.Who, "About time.");
            (p.Deal.Owed, p.Deal.LateSince, p.Deal.ExtraPatience, p.Deal.AgreedToWait, p.Deal.Warned) = (0, double.NaN, 0, false, false);
        }
    }

    // The more settled in, the longer they put up with it: up to twice the days in the settings
    static double LeavesIn(Hired deal, double now) =>
        deal.LateSince + RecruitMod.Settings.Patience * Day * (1 + deal.Settled / 100) + deal.ExtraPatience - now;

    void LoseUnpaid(World world, List<(ulong Id, CharacterId Who, CharacterCold Cold, Hired Deal)> people, double now)
    {
        if (_pay != PayMode.Realistic) return;   // they only grumble
        int own = Own(world);
        foreach (var p in people.Where(p => p.Deal.Late))
        {
            double left = LeavesIn(p.Deal, now);
            if (left <= Day && !p.Deal.Warned)
            {
                p.Deal.Warned = true;
                Tell(world, $"{p.Cold.Name} leaves within a day and takes their gear, unless you get the {p.Deal.Owed:N0} cats you owe them.");
                Say(world, p.Who, "Pay me, or I'm leaving.", onlyWhenFree: false);
                continue;
            }
            // Nobody walks out while they're knocked out, held by someone or carried. The game also keeps your last person
            if (left > 0 || p.Cold.IsImprisoned || p.Cold.Medical is { Unconscious: true } || own <= 1) continue;
            // The order has to come from someone in the clan
            if (Present(world) is not { } seat) continue;
            own--;
            _hired.Remove(p.Id);
            _jailers.Remove(p.Id);
            Say(world, p.Who, "That's it. I'm done working for nothing.", onlyWhenFree: false);
            Tell(world, $"{p.Cold.Name} left because you didn't pay them.");
            world.Commands.Enqueue(new DismissCommand(p.Who) { Tick = world.Tick + 1, Seat = seat.Id });
        }
    }

    // Someone of the clan who's playing now. On a server the first seat is the server's own, and nobody sits there
    static PlayerSeat? Present(World world) =>
        world.Players.Seats.FirstOrDefault(seat => seat.Faction == Clan.Me && (seat.Id == 0 ? !Coop.Server(world) : !seat.Away));

    static int Own(World world)
    {
        int own = 0;
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (Clan.Ours(world, slot) is { IsPlayer: true, DiedTick: < 0 } cold && !SquadRegistry.IsAnimal(cold)) own++;
        return own;
    }

    void StartWage(World world, ulong id, long pay)
    {
        if (_pay == PayMode.Simple || pay <= 0 || id == 0) return;
        _hired[id] = new Hired { Pay = pay, PaidUntil = world.GameHours };
        PublishWages(world.GameHours);
    }

    // The player asks for lower pay, no pay or more time. The answer comes from how settled in they are, so it's never a gamble
    void TalkPay(World world, PayTalkCommand command)
    {
        if (_pay == PayMode.Simple || Ours(world, command.Who) is not { IsPlayer: true, DiedTick: < 0, IsImprisoned: false, Medical: not { Unconscious: true } } cold) return;
        if (!_hired.TryGetValue(cold.LastingId.Value, out var deal)) return;
        double now = world.GameHours;
        bool asker = command.Asker != command.Who && Ours(world, command.Asker) is { IsPlayer: true, DiedTick: < 0 };

        string question, answer;
        if (command.Ask == PayAsk.Wait)
        {
            if (!deal.Late || deal.AgreedToWait || _pay != PayMode.Realistic) return;
            question = "I need a few more days to get your money.";
            if (deal.Settled >= Rules.WaitFrom)
            {
                (deal.AgreedToWait, deal.Warned) = (true, false);
                deal.ExtraPatience += Rules.ExtraDays * Day;
                answer = "Fine. A few days, no more.";
                Tell(world, $"{cold.Name} will wait {Days(Rules.ExtraDays * Day)} longer for their money.");
            }
            else answer = "Hell no. I barely know you. Pay me.";
        }
        else if (deal.Late)
        {
            question = "Can we talk about your pay?";
            answer = "Pay me what you owe me first.";
        }
        else if (now - deal.LastTalk < TalkEveryDays * Day)
        {
            question = "Can we talk about your pay?";
            answer = "We just talked about this.";
        }
        else if (command.Ask == PayAsk.Less)
        {
            question = "Would you work for a bit less?";
            deal.LastTalk = now;
            if (deal.Settled >= Rules.LessFrom)
            {
                deal.Pay = Math.Max(1, (long)Math.Round(deal.Pay * (1 - Rules.LessBy)));
                answer = "Sure. I like it here.";
                Tell(world, $"{cold.Name} now works for {Rules.PayNow(deal.Pay, deal.Settled):N0} cats a month.");
            }
            else answer = deal.Settled < 10 ? "Hell no. I just got here." : "No. Maybe when I've been here longer.";
        }
        else
        {
            question = "Would you stay without pay?";
            deal.LastTalk = now;
            if (deal.Settled >= Rules.FreeFrom)
            {
                _hired.Remove(cold.LastingId.Value);
                answer = "Yeah. You're my people now.";
                Tell(world, $"{cold.Name} is one of you now and works for free.");
            }
            else answer = deal.Settled < Rules.LessFrom ? "Hell no." : "Not yet. I've got my own plans for that money.";
        }

        if (asker) Say(world, command.Asker, question, onlyWhenFree: false);
        _answers.Add((world.Tick + (asker ? 60 : 1), command.Who, answer));
        PublishWages(now);
    }

    static string Days(double hours)
    {
        int days = Math.Max(1, (int)Math.Round(hours / Day));
        return days == 1 ? "1 day" : $"{days} days";
    }

    internal static string DaysLeft(double hours) => Days(hours);
    static string People(int count) => count == 1 ? "1 person" : $"{count} people";

    void Tell(World world, string message)
    {
        Clan.Post(world, message);
        Trace($"told: {message}");
        if (WageTest is not null) File.AppendAllText(Path.Combine(context.Folder, "wages-test.txt"), $"{world.GameHours / Day:0.0} days, {Clan.Me.Money} cats: {message}{Environment.NewLine}");
    }

    void PublishWages(double now)
    {
        PublishedHired = _hired.ToDictionary(pair => pair.Key, pair => new HiredView((long)Math.Round(Rules.PayNow(pair.Value.Pay, pair.Value.Settled)),
            pair.Value.Settled, pair.Value.Owed, pair.Value.Late ? LeavesIn(pair.Value, now) : 0,
            !pair.Value.Late && now - pair.Value.LastTalk >= TalkEveryDays * Day, pair.Value.AgreedToWait));
        PublishedPayday = double.IsNaN(_payday) ? Tuple.Create(0.0, 0L)
            : Tuple.Create(Math.Max(0, _payday - now), _hired.Values.Sum(deal => DueAt(deal, _payday, now)));
    }

    void WriteWages(BinaryWriter writer)
    {
        writer.Write((byte)_pay);
        writer.Write(_asked);
        writer.Write(_payday);
        writer.Write(_reminded);
        writer.Write(_hired.Count);
        foreach (var (id, deal) in _hired.OrderBy(pair => pair.Key))
        {
            writer.Write(id);
            writer.Write(deal.Pay);
            writer.Write(deal.Settled);
            writer.Write(deal.PaidUntil);
            writer.Write(deal.Owed);
            writer.Write(deal.LateSince);
            writer.Write(deal.ExtraPatience);
            writer.Write(deal.LastTalk);
            writer.Write(deal.AgreedToWait);
            writer.Write(deal.Warned);
        }
    }

    void ReadWages(BinaryReader reader)
    {
        _payday = reader.ReadDouble();
        _reminded = reader.ReadBoolean();
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            _hired[reader.ReadUInt64()] = new Hired
            {
                Pay = Math.Max(0, reader.ReadInt64()),
                Settled = Math.Clamp(reader.ReadSingle(), 0, 100),
                PaidUntil = reader.ReadDouble(),
                Owed = Math.Max(0, reader.ReadInt64()),
                LateSince = reader.ReadDouble(),
                ExtraPatience = reader.ReadDouble(),
                LastTalk = reader.ReadDouble(),
                AgreedToWait = reader.ReadBoolean(),
                Warned = reader.ReadBoolean(),
            };
        }
    }

    // Headless test: hires someone for real when anyone is around, and puts three of the player's people on a wage, from brand new to nearly home.
    // Then it asks each of them everything there is to ask
    void SeedWages(World world)
    {
        if (!_wagesSeeded && world.Tick >= 60 && Here(world))
        {
            _wagesSeeded = true;
            Tell(world, $"test: loaded as {_pay}, asked {_asked}");
            if (!_asked) SetPayMode(world, WageTestMode switch { "wages" => PayMode.Wages, "simple" => PayMode.Simple, _ => PayMode.Realistic });
            if (_hired.Count > 0) { Tell(world, $"test: loaded {_hired.Count} on a wage"); return; }
            Clan.Me.Money = WageTest == "rich" ? 500_000 : 100_000;
            var own = new List<(CharacterId Id, CharacterCold Cold)>();
            var others = new List<(CharacterId Id, CharacterCold Cold)>();
            for (int slot = 0; slot < world.Characters.HighWater; slot++)
            {
                if (world.Characters.Cold(slot) is not { DiedTick: < 0, IsImprisoned: false } cold || SquadRegistry.IsAnimal(cold)) continue;
                if (Clan.Mine(cold) || !cold.IsPlayer) (cold.IsPlayer ? own : others).Add((world.Characters.IdOf(slot), cold));
            }
            Tell(world, $"test: {own.Count} own, {others.Count} others, room: {(own.Count > 0 && Room(world, own[0].Cold, own[0].Id))}");
            if (own.Count < 4) return;
            foreach (var (id, someone) in others.Take(5))
            {
                long fee = Rules.Fee(stat => someone.Stats?.Stored(stat) ?? 0, own.Count), had = Clan.Me.Money;
                Hire(world, new HireCommand(id, own[0].Id, fee) { Tick = world.Tick });
                Tell(world, $"test: hire {someone.Name} for {fee}: joined {someone.IsPlayer}, spent {had - Clan.Me.Money}, pay {(_hired.TryGetValue(someone.LastingId.Value, out var got) ? got.Pay : 0)}, own {Own(world)}");
                if (_hired.Count > 0) break;
            }
            float settled = 0;
            foreach (var (id, cold) in own.Skip(1).Take(3))
            {
                long pay = Rules.Monthly(stat => cold.Stats?.Stored(stat) ?? 0);
                StartWage(world, world.LastingIds.GetOrGive(id).Value, pay);
                _hired[cold.LastingId.Value].Settled = settled;
                Tell(world, $"test: {cold.Name} gets {pay} a month, settled in {settled}");
                settled += 40;
            }
            if (WageTest == "broke") Clan.Me.Money = 1500;
        }
        // Realistic, then Wages, back to Realistic and last Simple
        if (WageTestMode == "switch" && world.Tick is 700 or 1400 or 1900)
        {
            SetPayMode(world, world.Tick switch { 700 => PayMode.Wages, 1400 => PayMode.Realistic, _ => PayMode.Simple });
            Tell(world, $"test: now {_pay}, own {Own(world)}, on a wage {_hired.Count}, owed {_hired.Values.Sum(d => d.Owed)}");
        }
        if (!_wagesSeeded || world.Tick % 160 != 0) return;
        if (world.Tick % 480 == 0) Tell(world, $"test: own {Own(world)}, on a wage {_hired.Count}");
        foreach (var (id, deal) in _hired.ToList())
        {
            for (int slot = 0; slot < world.Characters.HighWater; slot++)
            {
                if (world.Characters.Cold(slot) is not { } cold || cold.LastingId.Value != id) continue;
                var ask = deal.Late ? PayAsk.Wait : deal.Settled > 85 ? PayAsk.Free : PayAsk.Less;
                int said = _answers.Count;
                TalkPay(world, new PayTalkCommand(world.Characters.IdOf(slot), CharacterId.None, ask) { Tick = world.Tick });
                string answer = _answers.Count > said ? _answers[^1].Line : "";
                if (answer is not ("" or "We just talked about this.")) Tell(world, $"test: {cold.Name} at {deal.Settled:0}%, asked {ask}: {answer}");
                break;
            }
        }
        // The broke test comes into money late, so one who waited gets paid
        if (WageTest == "broke" && _hired.Values.Any(d => d is { Late: true, AgreedToWait: true }) && Clan.Me.Money < 5000) Clan.Me.Money += 700;
    }
}
