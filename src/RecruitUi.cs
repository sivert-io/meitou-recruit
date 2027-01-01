using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Recruit;

// The interface side: the hire and invite replies in conversations, the loyalty line on a prisoner's character panel and the Feed row on a
// caged prisoner's right-click menu. Runs on the interface thread: reads snapshots only, changes the world by queueing commands
sealed class RecruitUi : IUiExtension
{
    // The snapshot on screen, kept each frame for the menu rows
    internal static WorldSnapshot? Snapshot;

    public string Id => "recruit";

    public void Register(UiRegistration registration)
    {
        registration.AddDialogueReplies(Replies);
        registration.AddCharacterPanelLines(PanelLines);
        registration.AddCharacterStatus(Badge);
        registration.AddMenuVerbs(MenuRows);
    }

    static IEnumerable<UiDialogueReply> Replies(UiDialogueContext context)
    {
        if (context.Npc is not { } npc || context.Player is not { } player || npc.IsPlayer || npc.Animal || npc.Body is { Dead: true }) return [];
        var snapshot = context.Snapshot;

        if (npc.Imprisoned)
        {
            if (!InPlayerCage(snapshot, npc)) return [];
            var (loyalty, despair) = State(npc);
            if (despair >= 100)
            {
                return [new UiDialogueReply("[Recruit] Swear yourself to me, and you'll eat.", () =>
                {
                    context.Enqueue(new InviteCommand(npc.Id, player.Id, Broken: true) { Tick = context.Tick });
                    context.Leave();
                })];
            }
            if (loyalty < 100 && IsSkeleton(npc))
            {
                var waiting = new UiDialogueReply($"[Recruit] Not ready to join yet. Loyalty {loyalty:0}%. Repairs win a skeleton over, waiting doesn't.", context.Leave);
                return RecruitSystem.Offer(npc, snapshot.FactionHeads) is { } wants ? [waiting, HireReply(context, snapshot, npc, player, wants)] : [waiting];
            }
            if (loyalty < 100)   // not ready: show how far along they are, so the talk doesn't look broken
                return [new UiDialogueReply($"[Recruit] Not ready to join yet. Loyalty {loyalty:0}%, despair {despair:0}% (either at 100%).", context.Leave)];
            return [new UiDialogueReply(IsSkeleton(npc) ? "[Recruit] You're as good as new. Join us." : "[Recruit] You've been treated well here. Join us.", () =>
            {
                context.Enqueue(new InviteCommand(npc.Id, player.Id) { Tick = context.Tick });
                context.Leave();
            })];
        }

        if (npc.HostileToPlayer || npc.Down) return [];

        return RecruitSystem.Offer(npc, snapshot.FactionHeads) is { } asks ? [HireReply(context, snapshot, npc, player, asks)] : [];
    }

    static UiDialogueReply HireReply(UiDialogueContext context, WorldSnapshot snapshot, CharacterSnapshot npc, CharacterSnapshot player,
        (long Fee, long Pay) asks)
    {
        var (price, pay) = asks;
        string offer = pay == 0 ? $"{price:N0} cats" : price == 0 ? $"{pay:N0} cats a month" : $"{price:N0} cats now and {pay:N0} a month";
        long money = snapshot.Viewer.Money;
        if (money < price) return new UiDialogueReply($"[Recruit] Join me for {offer}. (You only have {money:N0}.)", () => { });

        return new UiDialogueReply($"[Recruit] Join me. I'll pay you {offer}.", () =>
        {
            context.Enqueue(new HireCommand(npc.Id, player.Id, price) { Tick = context.Tick });
            context.Leave();
        });
    }

    static bool IsSkeleton(CharacterSnapshot character) => RecruitSystem.PublishedSkeletons.Contains(character.Id);

    static IEnumerable<UiCharacterLine> PanelLines(UiCharacterContext context)
    {
        var character = context.Character;
        if (character is { IsPlayer: true, Imprisoned: false, Animal: false } && !Coop.Theirs(character))
        {
            // The Meitou HUD shows this as plain text (a press does nothing there), so the right-click menu sets it too
            bool on = RecruitSystem.PublishedJailers.Contains(character.LastingId.Value);
            var who = character.Id;
            return [.. PayLines(character), new UiCharacterLine("Jailer", on ? "On" : "Off", null,
                on ? "Looks after the prisoners in your cages." : "Make them a jailer in the right-click menu, or click here.",
                () => context.Enqueue(new JailerCommand(who, !on) { Tick = context.Tick }))];
        }
        // Loyalty and Despair normally show in the badge; here only when the game needs that for a bounty or a crime
        if (character is null || !Held(context) || !BadgeTaken(character)) return [];
        var (loyalty, despair) = State(character);
        var lines = new List<UiCharacterLine> { new("Loyalty", $"{loyalty:0}%", Math.Clamp(loyalty / 100, 0, 1), ProgressTip(character, loyalty, despair)) };
        if (despair > 0) lines.Add(new UiCharacterLine("Despair", $"{despair:0}%", Math.Clamp(despair / 100, 0, 1), ProgressTip(character, loyalty, despair)));
        return lines;
    }

    // On someone you pay, when the badge is taken by something else
    static IEnumerable<UiCharacterLine> PayLines(CharacterSnapshot character)
    {
        if (Deal(character) is not { } deal || PayBadge(character) is not null) yield break;
        yield return deal.Owed > 0 ? new UiCharacterLine("Owed", $"{deal.Owed:N0} cats", null, PayTip(deal)) : new UiCharacterLine("Pay", $"{deal.Pay:N0} a month", null, PayTip(deal));
        yield return new UiCharacterLine("Settled in", $"{deal.Settled:0}%", Math.Clamp(deal.Settled / 100, 0, 1), PayTip(deal));
    }

    // What someone you hired gets, and how close they are to being one of you
    static UiCharacterStatus? PayBadge(CharacterSnapshot character)
    {
        if (character is not { IsPlayer: true, Imprisoned: false, Status: null, Slave: null } || BadgeTaken(character) || Deal(character) is not { } deal) return null;
        return deal.Owed > 0
            ? new UiCharacterStatus($"You owe {deal.Owed:N0} cats", RecruitSystem.Pay == PayMode.Realistic ? $"Leaves in {RecruitSystem.DaysLeft(deal.LeavesIn)}" : "Not settling in", PayTip(deal))
            : new UiCharacterStatus($"Settled in {deal.Settled:0}%", $"{deal.Pay:N0} cats a month", PayTip(deal));
    }

    static string PayTip(HiredView deal)
    {
        if (deal.Owed > 0 && RecruitSystem.Pay == PayMode.Wages) return "They get their money as soon as you have enough. They stay, but they won't settle in until then.";
        if (deal.Owed > 0) return "They get their money as soon as you have enough. Right-click them to ask for more time.";
        var (payday, cost) = PublishedPayday();
        return $"Next payday is in {RecruitSystem.DaysLeft(payday)}, {cost:N0} cats for everyone. Their pay drops as they settle in. At 100% they're one of you and work for free. Right-click them to talk about pay.";
    }

    static (double In, long Cost) PublishedPayday() => (RecruitSystem.PublishedPayday.Item1, RecruitSystem.PublishedPayday.Item2);

    static HiredView? Deal(CharacterSnapshot character) => RecruitSystem.Pay != PayMode.Simple && character.LastingId.Value != 0
        && RecruitSystem.PublishedHired.TryGetValue(character.LastingId.Value, out var deal) ? deal : null;

    static IEnumerable<UiMenuVerb> PayRows(UiMenuTargetContext context, CharacterSnapshot person)
    {
        if (Deal(person) is not { } deal || person.Body is { Dead: true } || person.Down) yield break;
        var asker = context.Selected.FirstOrDefault(id => id != person.Id);
        UiMenuVerb Row(string caption, PayAsk ask, bool can) =>
            new(caption, () => context.Enqueue(new PayTalkCommand(person.Id, asker, ask) { Tick = context.Tick })) { Unavailable = !can };
        if (deal.Owed > 0)
        {
            if (RecruitSystem.Pay == PayMode.Realistic) yield return Row("Ask them to wait", PayAsk.Wait, !deal.AgreedToWait);
        }
        else
        {
            yield return Row("Ask for lower pay", PayAsk.Less, deal.CanTalk);
            yield return Row("Ask to work for free", PayAsk.Free, deal.CanTalk);
        }
    }

    // The badge above the character panel, where the game shows "Kidnapped" or a bounty. A status of the game's own without a value ("Slave",
    // "Leader") keeps its name and gets the numbers beside it
    static UiCharacterStatus? Badge(UiCharacterContext context)
    {
        if (context.Character is { IsPlayer: true } own) return PayBadge(own);
        if (context.Character is not { } character || !Held(context) || BadgeTaken(character)) return null;
        var (loyalty, despair) = State(character);
        string first = $"Loyalty {loyalty:0}%";
        string? second = despair > 0 ? $"Despair {despair:0}%" : null;
        return character.Status is not null || character.Slave is not null
            ? UiCharacterStatus.Beside(second is null ? first : $"{first}, {second}")
            : new UiCharacterStatus(first, second, ProgressTip(character, loyalty, despair));
    }

    // The game's own value (a bounty, a crime's timer) fills the badge
    static bool BadgeTaken(CharacterSnapshot character) => character.Status is { } status
        ? status.Kind == StatusKind.Crime
        : character.Slave is null && (character.Bounties.Count > 0 || character.KidnapVictim);

    static bool Held(UiCharacterContext context) =>
        context.Character is { Imprisoned: true, IsPlayer: false, Animal: false } character && InPlayerCage(context.Snapshot, character);

    static string ProgressTip(CharacterSnapshot character, float loyalty, float despair) =>
        loyalty >= 100 || despair >= 100 ? "Ready to join: right-click them and pick Recruit, or talk to them."
        : IsSkeleton(character) ? "They join at 100%. Skeletons don't eat and don't mind waiting, so only repairs win them over. You need a skeleton repair kit."
        : "They join when either reaches 100%. Loyalty grows while they're fed and unhurt. Despair grows while they starve."
            + Rules.Describe(character.LastingId.Value)
            + (RecruitSystem.ModeOf(character.LastingId.Value) switch
            {
                PrisonerMode.Break => " Jailers are breaking them: just enough food to stay awake.",
                PrisonerMode.WinOver => " Jailers are winning them over, and feed them when they get hungry.",
                _ => " Jailers leave them alone, so they can starve.",
            });

    static IEnumerable<UiMenuVerb> MenuRows(UiMenuTargetContext context)
    {
        if (context.Target.Kind != UiMenuTargetKind.Character || context.Target.Character is not { } prisoner || Coop.Theirs(prisoner)) return [];
        if (prisoner is { IsPlayer: true, Imprisoned: false, Animal: false }) return PayRows(context, prisoner).Concat(JailerRows(context, prisoner));
        if (!prisoner.Imprisoned || prisoner.IsPlayer || prisoner.Animal || prisoner.Body is { Dead: true }) return [];
        if (Snapshot is not { } snapshot || !InPlayerCage(snapshot, prisoner)) return [];

        var feeder = context.Selected.FirstOrDefault(id => id != prisoner.Id);
        if (feeder.IsNone) return [];
        bool skeleton = IsSkeleton(prisoner);
        var verbs = new List<UiMenuVerb>();
        if (!skeleton) verbs.Add(new("Feed", () => context.Enqueue(new FeedCommand(feeder, prisoner.Id) { Tick = context.Tick })));

        // How jailers handle this one: a switch to the other way, for this prisoner only
        var mode = RecruitSystem.ModeOf(prisoner.LastingId.Value);
        if (!skeleton && mode != PrisonerMode.WinOver) verbs.Add(ModeRow("Jailers: win over", PrisonerMode.WinOver));
        if (!skeleton && mode != PrisonerMode.Break) verbs.Add(ModeRow("Jailers: break", PrisonerMode.Break));
        UiMenuVerb ModeRow(string caption, PrisonerMode to) =>
            new(caption, () => context.Enqueue(new PrisonerModeCommand(prisoner.Id, to) { Tick = context.Tick }));

        // Recruit without waiting for the game to open a conversation: ready once loyalty or despair reaches 100, otherwise the row shows how far
        var (loyalty, despair) = State(prisoner);
        if (despair >= 100 || loyalty >= 100)
            verbs.Add(new("Recruit", () => context.Enqueue(new InviteCommand(prisoner.Id, feeder, Broken: despair >= 100) { Tick = context.Tick })));
        else
        {
            if (!RecruitMod.Now.RecruitWithoutAsking)
            {
                bool approved = RecruitSystem.PublishedRows.Any(row => row.Who == prisoner.Id && row.Approved);
                verbs.Add(new(approved ? "Ask me before they join" : "Recruit when ready",
                    () => context.Enqueue(new ApproveCommand(prisoner.Id, !approved) { Tick = context.Tick })));
            }
            if (skeleton && RecruitSystem.Offer(prisoner, snapshot.FactionHeads) is var (price, pay) && snapshot.Viewer.Money >= price)
                verbs.Add(new(pay > 0 ? $"Pay {price:N0} cats and {pay:N0} a month to join" : $"Pay {price:N0} cats to join", () => context.Enqueue(new HireCommand(prisoner.Id, feeder, price) { Tick = context.Tick })));
            verbs.Add(new(skeleton ? $"Loyalty {loyalty:0}%, repairs raise it" : $"Loyalty {loyalty:0}% / Despair {despair:0}%", () => { }));
        }
        return verbs;
    }

    // On your own people, once you have someone in a cage. Someone from before the mod may have no lasting id yet; the command gives them one
    static IEnumerable<UiMenuVerb> JailerRows(UiMenuTargetContext context, CharacterSnapshot person)
    {
        if (person.Body is { Dead: true } || Snapshot is not { } snapshot) return [];
        if (!snapshot.Cages.Any(cage => !cage.Occupant.IsNone && cage.Owner == snapshot.Viewer.Faction)) return [];
        bool on = RecruitSystem.PublishedJailers.Contains(person.LastingId.Value);
        return [new UiMenuVerb(on ? "Stop being jailer" : "Make jailer",
            () => context.Enqueue(new JailerCommand(person.Id, !on) { Tick = context.Tick }))];
    }

    static bool InPlayerCage(WorldSnapshot snapshot, CharacterSnapshot character) =>
        snapshot.Cages.FirstOrDefault(cage => cage.Occupant == character.Id) is { } cage && cage.Owner == snapshot.Viewer.Faction;

    static (float Loyalty, float Despair) State(CharacterSnapshot character) =>
        character.LastingId.Value != 0 && RecruitSystem.Published.TryGetValue(character.LastingId.Value, out var state) ? state : (0, 0);
}
