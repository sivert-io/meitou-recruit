using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Modding;

// One "Mods" button above the Command Dock that opens upward, shared by these mods. The same file is in each of them. They're separate mods that
// can't see each other's classes, so they meet in a list the whole game can reach, made only of the game's own types. A mod on its own keeps its
// own button, and so does anything that has to be one click away
static class ModMenu
{
    const string Shared = "sivert.meitou.menu.1";       // a new number if what's in the list ever changes
    const int Away = 700;                               // the menu closes when the pointer has been away from it this many milliseconds
    const float ItemW = 150, ItemH = 28, Pad = 5, Gap = 3;

    static readonly SortedDictionary<int, (bool Quick, Func<IMeitouCanvas, UiRect, bool, bool> Draw)> Buttons = Get<SortedDictionary<int, (bool, Func<IMeitouCanvas, UiRect, bool, bool>)>>("");
    static readonly bool[] Open = Get(".open", () => new bool[1]);

    static Vector2 _pointer;
    static long _near;

    static T Get<T>(string part, Func<T>? make = null) where T : class
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppDomain.CurrentDomain.GetData(Shared + part) is T there) return there;
            var made = make?.Invoke() ?? Activator.CreateInstance<T>();
            AppDomain.CurrentDomain.SetData(Shared + part, made);
            return made;
        }
    }

    // draw gets the canvas, where to draw, and if that's inside the menu. It returns true when it was pressed. quick: never goes inside the menu
    public static void Add(ModContext context, string id, int order, bool quick, Func<IMeitouCanvas, UiRect, bool, bool> draw)
    {
        Buttons[order] = (quick, draw);
        context.AddFrame(frame => _pointer = frame.Pointer);
        context.MeitouUi.AddUtilityPill(id, order, (_, canvas, rect) => Slot(order, canvas, rect));
    }

    // The game gives each mod one place in the row. The first ones are used and the rest stay empty, so there are no holes between the buttons
    static void Slot(int order, IMeitouCanvas canvas, UiRect rect)
    {
        int place = Buttons.Keys.TakeWhile(o => o != order).Count();
        var inside = Buttons.Values.Where(b => !b.Quick).ToList();
        if (inside.Count < 2)
        {
            Open[0] = false;
            Buttons.Values.ElementAt(place).Draw(canvas, rect, false);
            return;
        }

        if (place == 0) Menu(canvas, rect, inside);
        else if (Buttons.Values.Where(b => b.Quick).ElementAtOrDefault(place - 1) is { Draw: { } draw }) draw(canvas, rect, false);
    }

    static void Menu(IMeitouCanvas canvas, UiRect button, List<(bool Quick, Func<IMeitouCanvas, UiRect, bool, bool> Draw)> items)
    {
        if (canvas.Button("mods-menu", button, "Mods", selected: Open[0], tooltip: Open[0] ? null : "Open one of your mods"))
        {
            Open[0] = !Open[0];
            _near = Environment.TickCount64;
        }
        if (!Open[0]) return;

        float s = canvas.Scale, h = (2 * Pad + items.Count * ItemH + (items.Count - 1) * Gap) * s;
        var plate = new UiRect(button.X, button.Y - 4 * s - h, (ItemW + 2 * Pad) * s, h);
        float edge = 30 * s;
        if (_pointer.X > plate.X - edge && _pointer.X < plate.X + plate.Width + edge && _pointer.Y > plate.Y - edge && _pointer.Y < button.Y + button.Height + edge)
            _near = Environment.TickCount64;
        else if (Environment.TickCount64 - _near > Away)
        {
            Open[0] = false;
            return;
        }

        canvas.BeginScrollWell("mods-list", plate, h);      // takes the clicks between the buttons too, so they don't move your people
        try
        {
            canvas.Plate(plate);
            for (int i = 0; i < items.Count; i++)
                if (items[i].Draw(canvas, new UiRect(plate.X + Pad * s, plate.Y + (Pad + i * (ItemH + Gap)) * s, ItemW * s, ItemH * s), true)) Open[0] = false;
        }
        finally { canvas.EndScrollWell(); }
    }
}
