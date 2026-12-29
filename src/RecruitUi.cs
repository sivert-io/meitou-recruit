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
                return [new UiDialogueReply($"[Recruit] Not ready to join yet. Loyalty {loyalty:0}%. Repairs win a skeleton over, waiting doesn't.", context.Leave), HireReply(context, snapshot, npc, player)];
            if (loyalty < 100)   // not ready: show how far along they are, so the talk doesn't look broken
                return [new UiDialogueReply($"[Recruit] Not ready to join yet. Loyalty {loyalty:0}%, despair {despair:0}% (either at 100%).", context.Leave)];
            return [new UiDialogueReply(IsSkeleton(npc) ? "[Recruit] You're as good as new. Join us." : "[Recruit] You've been treated well here. Join us.", () =>
            {
                context.Enqueue(new InviteCommand(npc.Id, player.Id) { Tick = context.Tick });
                context.Leave();
            })];
        }

        if (npc.HostileToPlayer || npc.Down) return [];

        return [HireReply(context, snapshot, npc, player)];
    }

    static UiDialogueReply HireReply(UiDialogueContext context, WorldSnapshot snapshot, CharacterSnapshot npc, CharacterSnapshot player)
    {
        long price = Rules.Price(Rules.CombatLevel(npc.StoredSkills), snapshot.FactionHeads);
        long money = snapshot.Viewer.Money;
        if (money < price) return new UiDialogueReply($"[Recruit] Join me for {price:N0} cats. (You only have {money:N0}.)", () => { });

        return new UiDialogueReply($"[Recruit] Join me. I'll pay you {price:N0} cats.", () =>
        {
            context.Enqueue(new HireCommand(npc.Id, player.Id, price) { Tick = context.Tick });
            context.Leave();
        });
    }

    static bool IsSkeleton(CharacterSnapshot character) => RecruitSystem.PublishedSkeletons.Contains(character.Id);

    static IEnumerable<UiCharacterLine> PanelLines(UiCharacterContext context)
    {
        var character = context.Character;
        if (character is { IsPlayer: true, Imprisoned: false, Animal: false })
        {
            // The Meitou HUD shows this as plain text (a press does nothing there), so the right-click menu sets it too
            bool on = RecruitSystem.PublishedJailers.Contains(character.LastingId.Value);
            var who = character.Id;
            return [new UiCharacterLine("Jailer", on ? "On" : "Off", null,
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

    // The badge above the character panel, where the game shows "Kidnapped" or a bounty. A status of the game's own without a value ("Slave",
    // "Leader") keeps its name and gets the numbers beside it
    static UiCharacterStatus? Badge(UiCharacterContext context)
    {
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
        if (context.Target.Kind != UiMenuTargetKind.Character || context.Target.Character is not { } prisoner) return [];
        if (prisoner is { IsPlayer: true, Imprisoned: false, Animal: false }) return JailerRows(context, prisoner);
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
            if (!RecruitMod.Settings.RecruitWithoutAsking)
            {
                bool approved = RecruitSystem.PublishedRows.Any(row => row.Who == prisoner.Id && row.Approved);
                verbs.Add(new(approved ? "Ask me before they join" : "Recruit when ready",
                    () => context.Enqueue(new ApproveCommand(prisoner.Id, !approved) { Tick = context.Tick })));
            }
            if (skeleton && Rules.Price(Rules.CombatLevel(prisoner.StoredSkills), snapshot.FactionHeads) is var price && snapshot.Viewer.Money >= price)
                verbs.Add(new($"Pay {price:N0} cats to join", () => context.Enqueue(new HireCommand(prisoner.Id, feeder, price) { Tick = context.Tick })));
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
