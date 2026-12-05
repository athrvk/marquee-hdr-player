namespace Marquee.Core.Launch;

/// <summary>The single-instance key: one per build kind, so a Store copy and a GitHub copy (and their Debug builds) never redirect into each other.</summary>
public static class InstanceKeys
{
    public static string For(bool debug, bool packaged) => (packaged, debug) switch
    {
        (false, false) => "Marquee",
        (false, true) => "Marquee-Dev",
        (true, false) => "Marquee-Store",
        (true, true) => "Marquee-Store-Dev",
    };
}
