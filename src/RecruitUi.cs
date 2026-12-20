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
            if (loyalty < 100)   // not ready: show how far along they are, so the talk doesn't look broken
                return [new UiDialogueReply($"[Recruit] Not ready to join yet. Loyalty {loyalty:0}%, despair {despair:0}% (either at 100%).", context.Leave)];
            return [new UiDialogueReply("[Recruit] You've been treated well here. Join us.", () =>
            {
                context.Enqueue(new InviteCommand(npc.Id, player.Id) { Tick = context.Tick });
                context.Leave();
            })];
        }

        if (npc.HostileToPlayer || npc.Down) return [];

        long price = Rules.Price(Rules.CombatLevel(npc.StoredSkills), snapshot.FactionHeads);
        long money = snapshot.Viewer.Money;
        if (money < price)
        {
            return [new UiDialogueReply($"[Recruit] Join me for {price:N0} cats. (You only have {money:N0}.)", () => { })];
        }

        return [new UiDialogueReply($"[Recruit] Join me. I'll pay you {price:N0} cats.", () =>
        {
            context.Enqueue(new HireCommand(npc.Id, player.Id, price) { Tick = context.Tick });
            context.Leave();
        })];
    }

    static IEnumerable<UiCharacterLine> PanelLines(UiCharacterContext context)
    {
        var character = context.Character;
        if (character is { IsPlayer: true, Imprisoned: false, Animal: false } && character.LastingId.Value != 0)
        {
            bool on = RecruitSystem.PublishedJailers.Contains(character.LastingId.Value);
            var who = character.Id;
            return [new UiCharacterLine("Jailer", on ? "On" : "Off", null,
                on ? "Feeds and treats the prisoners in your cages by themselves. Click to turn off."
                   : "Click to make them feed and treat the prisoners in your cages by themselves. Food and first aid kits come from storage.",
                () => context.Enqueue(new JailerCommand(who, !on) { Tick = context.Tick }))];
        }
        if (character is null || !character.Imprisoned || character.IsPlayer || character.Animal) return [];
        if (!InPlayerCage(context.Snapshot, character)) return [];

        var (loyalty, despair) = State(character);
        string tooltip = loyalty >= 100
            ? "Ready to join: talk to them."
            : "Grows each hour while they're fed and unhurt. Feed them (right-click) and treat their wounds to speed it up.";
        var lines = new List<UiCharacterLine> { new("Loyalty", $"{loyalty:0}%", Math.Clamp(loyalty / 100, 0, 1), tooltip) };
        if (despair > 0)
        {
            string broken = despair >= 100
                ? "Broken: talk to them and they'll swear themselves to you."
                : "Rises while they're starving, faster if badly hurt. Feeding them undoes it. Careful: starvation can kill.";
            lines.Add(new UiCharacterLine("Despair", $"{despair:0}%", Math.Clamp(despair / 100, 0, 1), broken));
        }
        return lines;
    }

    static IEnumerable<UiMenuVerb> MenuRows(UiMenuTargetContext context)
    {
        if (context.Target.Kind != UiMenuTargetKind.Character || context.Target.Character is not { } prisoner) return [];
        if (!prisoner.Imprisoned || prisoner.IsPlayer || prisoner.Animal || prisoner.Body is { Dead: true }) return [];
        if (Snapshot is not { } snapshot || !InPlayerCage(snapshot, prisoner)) return [];

        var feeder = context.Selected.FirstOrDefault(id => id != prisoner.Id);
        if (feeder.IsNone) return [];
        var verbs = new List<UiMenuVerb> { new("Feed", () => context.Enqueue(new FeedCommand(feeder, prisoner.Id) { Tick = context.Tick })) };

        // Jailers feed every hungry prisoner unless told to leave this one to starve (the Despair path)
        bool starved = prisoner.LastingId.Value != 0 && RecruitSystem.PublishedStarved.Contains(prisoner.LastingId.Value);
        verbs.Add(new(starved ? "Jailers: feed again" : "Jailers: don't feed",
            () => context.Enqueue(new StarveCommand(prisoner.Id, !starved) { Tick = context.Tick })));

        // Recruit without waiting for the game to open a conversation: ready once loyalty or despair reaches 100, otherwise the row shows how far
        var (loyalty, despair) = State(prisoner);
        if (despair >= 100 || loyalty >= 100)
            verbs.Add(new("Recruit", () => context.Enqueue(new InviteCommand(prisoner.Id, feeder, Broken: despair >= 100) { Tick = context.Tick })));
        else
            verbs.Add(new($"Loyalty {loyalty:0}% / Despair {despair:0}%", () => { }));
        return verbs;
    }

    static bool InPlayerCage(WorldSnapshot snapshot, CharacterSnapshot character) =>
        snapshot.Cages.FirstOrDefault(cage => cage.Occupant == character.Id) is { } cage && cage.Owner == snapshot.Viewer.Faction;

    static (float Loyalty, float Despair) State(CharacterSnapshot character) =>
        character.LastingId.Value != 0 && RecruitSystem.Published.TryGetValue(character.LastingId.Value, out var state) ? state : (0, 0);
}
