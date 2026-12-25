using Godot;

namespace RdpsMeter;

/// <summary>
/// Which meter the window is showing: rDPS, which credits teammates for the damage their buffs bought; aDPS, the raw
/// damage the player dealt; or Blocked, the damage their block stopped, credited the same way rDPS credits damage.
/// </summary>
internal enum MeterMode
{
    Rdps,
    ADps,
    Blocked,
}

/// <summary>
/// Remembers how the player left the rDPS window - where they put it, which meter they were reading, whether they had
/// it on Total or Live, and whether they had it collapsed - so it comes back the same way next session. Stored in the
/// game's user data (not beside the read-only mod dll) as a tiny config file; a missing or unreadable file just means
/// "no saved spot, use the default corner", the default meter on the run total, and open.
/// </summary>
internal static class OverlayLayout
{
    private const string Path = "user://rdps_meter.cfg";
    private const string Section = "overlay";

    /// <summary>
    /// Both settings live in one file, so each save has to carry the other through rather than drop it. A position that
    /// is not a number is not saved: see <see cref="LoadPosition"/>.
    /// </summary>
    public static void SavePosition(Vector2 position)
    {
        if (!position.IsFinite())
        {
            return;
        }

        var config = Read();
        config.SetValue(Section, "x", position.X);
        config.SetValue(Section, "y", position.Y);
        config.Save(Path);
    }

    public static void SaveMode(MeterMode mode)
    {
        var config = Read();
        config.SetValue(Section, "mode", Name(mode));
        config.Save(Path);
    }

    /// <summary>
    /// The meter last read, defaulting to rDPS - the one the mod exists for. Written by name rather than by the enum's
    /// number, so adding a meter never re-points an existing config at a different one.
    /// </summary>
    public static MeterMode LoadMode()
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || !config.HasSectionKey(Section, "mode"))
        {
            return MeterMode.Rdps;
        }

        return config.GetValue(Section, "mode").AsString() switch
        {
            "adps" => MeterMode.ADps,
            "blocked" => MeterMode.Blocked,
            _ => MeterMode.Rdps,
        };
    }

    public static void SaveMinimized(bool minimized)
    {
        var config = Read();
        config.SetValue(Section, "minimized", minimized);
        config.Save(Path);
    }

    /// <summary>
    /// Whether the window was left collapsed to its header, defaulting to open. Coming back collapsed is not a way to
    /// lose the meter: the header is still on screen with the button that opens it.
    /// </summary>
    public static bool LoadMinimized()
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || !config.HasSectionKey(Section, "minimized"))
        {
            return false;
        }

        return config.GetValue(Section, "minimized").AsBool();
    }

    public static void SaveLiveView(bool live)
    {
        var config = Read();
        config.SetValue(Section, "view", live ? "live" : "total");
        config.Save(Path);
    }

    /// <summary>
    /// Whether the player last chose Live over Total, defaulting to Total. Only those two are remembered: a picked
    /// fight belongs to one run, so it means nothing to the next one, and picking one leaves this setting alone.
    /// </summary>
    public static bool LoadLiveView()
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || !config.HasSectionKey(Section, "view"))
        {
            return false;
        }

        return config.GetValue(Section, "view").AsString() == "live";
    }

    /// <summary>
    /// The size the player dragged the window to: its width, and how many lines the body may show before the rest fold
    /// into a "+N more" line. A null line cap means the window grows with what it is showing, which is the default.
    /// </summary>
    public static void SaveSize(float width, int? maxLines)
    {
        var config = Read();
        config.SetValue(Section, "width", width);
        config.SetValue(Section, "max_lines", maxLines ?? 0);
        config.Save(Path);
    }

    public static float LoadWidth(float fallback)
    {
        return LoadFloat("width", fallback);
    }

    public static int? LoadMaxLines()
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || !config.HasSectionKey(Section, "max_lines"))
        {
            return null;
        }

        int lines = config.GetValue(Section, "max_lines").AsInt32();
        return lines > 0 ? lines : null;
    }

    public static void SaveScale(float scale)
    {
        SaveFloat("scale", scale);
    }

    public static float LoadScale(float fallback)
    {
        return LoadFloat("scale", fallback);
    }

    /// <summary>The window background's opacity, 0 to 1. Only the background: text and bars always draw solid.</summary>
    public static void SaveOpacity(float opacity)
    {
        SaveFloat("opacity", opacity);
    }

    public static float LoadOpacity(float fallback)
    {
        return LoadFloat("opacity", fallback);
    }

    private static void SaveFloat(string key, float value)
    {
        var config = Read();
        config.SetValue(Section, key, value);
        config.Save(Path);
    }

    private static float LoadFloat(string key, float fallback)
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok || !config.HasSectionKey(Section, key))
        {
            return fallback;
        }

        float value = config.GetValue(Section, key).AsSingle();
        return float.IsFinite(value) ? value : fallback;
    }

    private static string Name(MeterMode mode)
    {
        return mode switch
        {
            MeterMode.ADps => "adps",
            MeterMode.Blocked => "blocked",
            _ => "rdps",
        };
    }

#if RDPS_HARNESS
    /// <summary>Writes a position with none of <see cref="SavePosition"/>'s checks, as a damaged file would hold it.</summary>
    internal static void HarnessWriteRawPosition(Vector2 position)
    {
        var config = Read();
        config.SetValue(Section, "x", position.X);
        config.SetValue(Section, "y", position.Y);
        config.Save(Path);
    }
#endif

    private static ConfigFile Read()
    {
        var config = new ConfigFile();
        config.Load(Path);
        return config;
    }

    /// <summary>
    /// Where the window was left, or null for the default corner. NaN counts as nothing saved, and has to be caught here
    /// because clamping does not catch it: every comparison with NaN is false, so it passes through a clamp unchanged,
    /// and Godot then finds the mouse inside a control placed there wherever it is. The resize grip covered the whole
    /// screen that way, and since this file outlives the mod, reinstalling it brought the same position back.
    /// </summary>
    public static Vector2? LoadPosition()
    {
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok
            || !config.HasSectionKey(Section, "x")
            || !config.HasSectionKey(Section, "y"))
        {
            return null;
        }

        var position = new Vector2(config.GetValue(Section, "x").AsSingle(), config.GetValue(Section, "y").AsSingle());
        return position.IsFinite() ? position : null;
    }
}
