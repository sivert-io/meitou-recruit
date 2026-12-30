using System.Collections;
using System.Reflection;
using Meitou.Simulation;
using Meitou.Simulation.Population;

// Towns made with the Fiefdom mod. The townspeople belong to your faction, but they have their own boxes, workplaces and shops, and Fiefdom runs
// those. All of it is empty without Fiefdom, or with a version that can't answer. The same file is in each mod that needs it
static class Town
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly Lazy<Type?> Api = new(() => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Fiefdom")?.GetType("Fiefdom.FiefdomApi"));

    // Squads that run themselves get their orders from whoever runs them
    public static bool Led(World world, CharacterCold cold) => world.Squads.Find(cold.SquadId) is not { Independent: true };

    // The boxes the townspeople eat and work from
    public static HashSet<string> Stock(World world) => Ask(world, "GetTownStock", box => box as string);

    // The machines, turrets and counters where a townsperson works
    public static HashSet<string> Posts(World world) => Ask(world, "GetTownResidents", who => Get(who, "PostSite") as string);

    // The shop counters a townsperson runs
    public static HashSet<string> Shops(World world) => Ask(world, "GetTownShops", shop => Get(shop, "HasOpenShop") is true ? Get(shop, "CounterSiteId") as string : null);

    // The cages of prisoners who are getting something else than a place with you: free, slavery or death
    public static HashSet<string> Sentenced(World world) =>
        Ask(world, "GetPrisoners", held => Get(held, "Sentence")?.ToString() is "Free" or "Enslave" or "Execute" ? Get(held, "CageSite") as string : null);

    // The boxes Fiefdom burns everything in. There is no official way to ask for these
    public static HashSet<string> Burning(World world)
    {
        try
        {
            object? system = Api.Value?.GetMethod("SystemOf", Any, [typeof(World)])?.Invoke(null, [world]);
            return system?.GetType().GetField("_disposalBoxes", Any)?.GetValue(system) is IEnumerable<string> boxes ? [.. boxes] : [];
        }
        catch (Exception e) when (Expected(e)) { return []; }
    }

    static HashSet<string> Ask(World world, string what, Func<object, string?> pick)
    {
        var found = new HashSet<string>();
        if (Api.Value is not { } api) return found;
        try
        {
            if (api.GetMethod("GetTowns", [typeof(World)]) is not { } towns || api.GetMethod(what, [typeof(World), typeof(string)]) is not { } ask) return found;
            foreach (object town in (IEnumerable)towns.Invoke(null, [world])!)
                foreach (object one in (IEnumerable)ask.Invoke(null, [world, Get(town, "Key")])!)
                    if (pick(one) is { Length: > 0 } id) found.Add(id);
        }
        catch (Exception e) when (Expected(e)) { found.Clear(); }
        return found;
    }

    static object? Get(object from, string name) => from.GetType().GetProperty(name)?.GetValue(from);

    static bool Expected(Exception e) => e is TargetException or TargetInvocationException or TargetParameterCountException or AmbiguousMatchException or InvalidCastException or NullReferenceException or ArgumentException;
}
