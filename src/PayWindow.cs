using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Recruit;

// Asks once per game how hiring should work, and lets the player change it later. The game stands still while the question is up
sealed class PayWindow(ModContext context)
{
    const string Id = "hiring";
    const float Width = 500, Height = 588, BannerH = 95, CardH = 86, Gap = 14, Pad = 12;

    static readonly (PayMode Mode, string Name, string First, string Second)[] Choices =
    [
        (PayMode.Simple, "Simple", "Pay one price and they're yours for good.", "The price goes up as your faction grows."),
        (PayMode.Wages, "Wages", "A small fee to join, then monthly pay until they settle in.", "If you can't pay they complain, but they stay."),
        (PayMode.Realistic, "Realistic", "Like Wages, but people want more money.", "If you don't pay in time, they leave with their gear."),
    ];

    int _world = -1;
    int _clan = int.MinValue;
    double _shown;   // seconds of plain game on screen, without the character editor
    bool _asking, _answered, _broken;
    PayMode? _picked;    // marked in the window, but not saved yet
    string? _say;
    IDisposable? _pause;

    public void Register()
    {
        // The plain name since Meitou 0.47, the long one before that
        foreach (string name in new[] { Id, "mod:" + context.Id + ":" + Id })
            context.MeitouUi.AddPanel(name, new MeitouPanelOptions("Meitou Recruit", Width, Height), (_, canvas, rect) => DrawSafely(canvas, rect));
        ModMenu.Add(context, Id, 13, quick: false, (canvas, rect, _) =>
        {
            bool open = context.Interface.IsWindowOpen(Id);
            bool pressed = canvas.Button("hiring-pill", rect, "Hiring", selected: open, tooltip: "Choose if people you hire want monthly pay");
            if (!pressed) return false;
            if (open) context.Interface.CloseWindow(Id);
            else context.Interface.OpenWindow(Id);
            return true;
        });
        context.AddFrame(Frame);
    }

    void Frame(ModFrame frame)
    {
        if (_say is { } say)
        {
            _say = null;
            frame.Notify(say);
        }
        if (!context.Interface.IsWindowOpen(Id)) _picked = null;
        int clan = frame.Snapshot.Viewer.Faction;
        if (frame.WorldNumber != _world || clan != _clan)
        {
            // Another game was loaded, or they play for another clan now: its own answer counts, not the one from before
            if (_asking) context.Interface.CloseWindow(Id);
            (_world, _clan, _asking, _answered, _broken, _shown) = (frame.WorldNumber, clan, false, false, false, 0);
            Resume();
        }
        if (!_asking)
        {
            if (RecruitSystem.PublishedAsked || _answered) return;
            // A new game opens the character editor a few frames after its world is there, so the question waits for a second of plain game
            _shown = !frame.UiVisible || frame.IsOpen("editor") ? 0 : _shown + Math.Min(frame.Seconds, 0.1);
            if (_shown < 1 || !context.Interface.OpenWindow(Id)) return;
            _asking = true;
            Hold();
            return;
        }
        // On a server the character editor can come after the question, and it closes every window. That's no answer, so it's asked again
        if (!_answered && frame.IsOpen("editor"))
        {
            context.Interface.CloseWindow(Id);
            (_asking, _shown) = (false, 0);
            Resume();
            return;
        }
        // Someone else in the same clan answered first
        if (RecruitSystem.PublishedAsked && !_answered)
        {
            _answered = true;
            context.Interface.CloseWindow(Id);
        }
        if (context.Interface.IsWindowOpen(Id)) return;
        // Closed without an answer: it stays as it is, and the question doesn't come back
        if (!_answered) Choose(RecruitSystem.Pay);
        _asking = false;
        Resume();
    }

    void Choose(PayMode mode)
    {
        _answered = true;
        context.Enqueue(new PayModeCommand(mode) { Tick = context.Tick });
    }

    void Hold()
    {
        try { HoldPause(); }
        catch (Exception e) when (e is MissingMemberException or TypeLoadException) { context.LogError("Can't pause the game in this Meitou version."); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void HoldPause() => _pause ??= context.Interface.HoldPause();

    void Resume()
    {
        _pause?.Dispose();
        _pause = null;
    }

    // Older Meitou versions can't draw pictures for mods, so it's looked up here. Without it the name and the text are still there
    static readonly MethodInfo? Image = typeof(IMeitouCanvas).GetMethod("Image");
    static readonly ParameterInfo[] Wants = Image?.GetParameters() ?? [];
    bool _noBanner = Image is null || Wants.Length < 2 || Wants[0].ParameterType != typeof(string) || Wants[1].ParameterType != typeof(UiRect);

    static readonly MethodInfo? Paint = typeof(IMeitouCanvas).GetMethod("Fill");
    static readonly ParameterInfo[] PaintWants = Paint?.GetParameters() ?? [];
    bool _noPaint = Paint is null || PaintWants.Length < 3 || PaintWants[0].ParameterType != typeof(UiRect) || PaintWants[1].ParameterType != typeof(Vector4)
        || PaintWants[2].ParameterType != typeof(float);

    // A plain rounded box, also only in newer versions. Without it the button alone shows what's picked
    void Fill(IMeitouCanvas c, UiRect at, Vector4 colour, float radius)
    {
        if (_noPaint) return;
        try { Paint!.Invoke(c, [.. PaintWants.Select((p, i) => i switch { 0 => at, 1 => colour, 2 => (object)radius, _ => p.HasDefaultValue ? p.DefaultValue : null })]); }
        catch (Exception e)
        {
            _noPaint = true;
            context.LogError("Can't mark the picked card: " + (e.InnerException ?? e).Message);
        }
    }

    bool Banner(IMeitouCanvas c, UiRect at)
    {
        if (_noBanner) return false;
        try
        {
            Image!.Invoke(c, [.. Wants.Select((p, i) => i switch { 0 => "banner.png", 1 => (object)at, _ => p.HasDefaultValue ? p.DefaultValue : null })]);
            return true;
        }
        catch (Exception e)
        {
            _noBanner = true;
            context.LogError("Can't draw the banner: " + (e.InnerException ?? e).Message);
            return false;
        }
    }

    // The game keeps a window shut for good once drawing it fails, so a failure stays in here
    void DrawSafely(IMeitouCanvas c, UiRect r)
    {
        if (!_broken)
        {
            try
            {
                Draw(c, r);
                return;
            }
            catch (Exception e)
            {
                _broken = true;
                context.LogError("The hiring window failed: " + e);
            }
        }
        c.Text("Something went wrong. Hiring stays the way it was.", r.X + Pad * c.Scale, r.Y + 30 * c.Scale, 12, c.Tokens.BadBright);
    }

    void Draw(IMeitouCanvas c, UiRect r)
    {
        float s = c.Scale, x = r.X + Pad * s, y = r.Y + Pad * s, w = r.Width - 2 * Pad * s;
        var t = c.Tokens;
        var now = RecruitSystem.Pay;
        bool asked = RecruitSystem.PublishedAsked;
        int paying = RecruitSystem.PublishedHired.Count;

        // Whose window this is: it opens by itself, so it has to say so
        if (Banner(c, new UiRect(x, y, w, BannerH * s))) y += (BannerH + 10) * s;
        c.Text("How should hiring work in this game?", x, y, 15, t.PaperLight);
        c.Text("The Recruit mod lets you hire people you talk to. Pick what they want for it.", x, y + 22 * s, 12, t.GreyedBright);
        y += 50 * s;

        foreach (var (mode, name, first, second) in Choices)
        {
            bool current = asked && mode == now, picked = _picked == mode, lit = picked || current && _picked is null;
            var card = new UiRect(x, y, w, CardH * s);
            string? tip = current ? null
                : mode == PayMode.Simple && paying > 0 ? "Everyone you pay now stays and works for free"
                : mode != PayMode.Simple && paying > 0 ? "People you pay now keep the pay they agreed to" : null;
            // The whole card can be clicked, not only its button. A stroke in the game's own yellow goes round the picked one
            float edge = 2 * s;
            if (lit) Fill(c, new UiRect(card.X - edge, card.Y - edge, card.Width + 2 * edge, card.Height + 2 * edge), t.BrassLight, 6);
            bool chosen = c.Button("card" + (int)mode, card, "", tooltip: tip);
            if (lit) Fill(c, card, new Vector4(0.13f, 0.105f, 0.075f, 1), 4);
            float tx = card.X + 12 * s;
            float wide = c.Text(name, tx, card.Y + 10 * s, 15, t.BrassLight);
            if (mode == PayMode.Wages)
            {
                Fill(c, new UiRect(tx + wide + 10 * s, card.Y + 11 * s, 88 * s, 18 * s), new Vector4(0.33f, 0.26f, 0.14f, 1), 3);
                c.Text("Recommended", tx + wide + 17 * s, card.Y + 13 * s, 11, t.BrassLight);
            }
            c.Text(first, tx, card.Y + 35 * s, 12, t.PaperLight);
            c.Text(second, tx, card.Y + 55 * s, 12, t.PaperLight);

            var button = new UiRect(card.X + card.Width - 92 * s, card.Y + (CardH - 30) / 2 * s, 80 * s, 30 * s);
            if (c.Button("pay" + (int)mode, button, picked ? "Selected" : current ? "In use" : "Choose", selected: lit, tooltip: tip)) chosen = true;
            if (chosen) _picked = current ? null : mode;
            y += (CardH + Gap) * s;
        }
        c.Text("People you already have, and people from your cages, never ask for pay.", x, y + 2 * s, 12, t.GreyedBright);

        y += 30 * s;
        c.Rule(x, y, w, soft: true);
        c.Text("You can change this later with the Hiring button.", x, y + 18 * s, 12, t.GreyedBright);
        // Nothing changes before Save, so a wrong click on Simple doesn't end everyone's pay
        if (c.PaperButton("save", new UiRect(x + w - 110 * s, y + 11 * s, 110 * s, 32 * s), "Save", disabled: _picked is null, tooltip: _picked is null ? "Choose one first" : null) && _picked is { } mine)
        {
            Choose(mine);
            _say = $"Recruit: hiring is set to {Choices.First(choice => choice.Mode == mine).Name}.";
            context.Interface.CloseWindow(Id);
        }
    }
}
