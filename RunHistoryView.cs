namespace RdpsMeter;

/// <summary>
/// One fight picked out on the run history page: what to caption the meter with, and where its numbers live.
///
/// <see cref="RunId"/> says which run the fight belongs to and so which ledger answers for it - the live
/// <see cref="RunLedger"/> when it is the run being played, <see cref="ArchivedRun"/> when it is an older one read back
/// off disk. Carrying the run id rather than assuming the loaded run is what lets a finished run show its damage at
/// all; without it, every run but the current one resolved to nothing.
///
/// <see cref="Key"/> is null when the fight has no tally anywhere - a run from before the meter was installed, or one
/// whose file has been pruned - which still shows as an empty meter under its own name rather than someone else's
/// damage.
///
/// <see cref="WholeRun"/> marks the run as a whole rather than one fight in it: what the page shows when it pages onto a
/// run and before any map point on it has been focused. The caption is then the meter's own "Total", read at draw time
/// so a language switch reaches it.
/// </summary>
internal readonly record struct HistoryFight(string Caption, string? RunId, string? Key, bool WholeRun = false);

/// <summary>
/// The fight the run history page is looking at, if any. The page sets this as the player moves across the map points
/// (see <see cref="Patches.RunHistoryPatches"/>) and the overlay renders it in place of its own picked view, so the
/// meter reads as a caption on whatever the page is showing.
///
/// Deliberately plain data with no game types in it: the mapping from a hovered map point to a combat lives in
/// <see cref="RunHistoryLink"/>, which leaves this readable from the overlay and the self-test without a live screen.
/// Everything here runs on the main thread - Godot UI callbacks and the overlay's _Process - so no locking.
/// </summary>
internal static class RunHistoryView
{
    /// <summary>
    /// The fight being looked at - or the whole run, before a map point on it has been focused - or null when the page
    /// is closed.
    /// </summary>
    public static HistoryFight? Fight { get; private set; }

    /// <summary>
    /// The run the page is on, or null when the page is closed. While it is set, the meter's picker lists this run's
    /// fights rather than the loaded run's, and picking one stays on this run.
    /// </summary>
    public static string? RunId => Fight?.RunId;

    /// <summary>The fights of the run the page is on, read from memory or disk as that run requires.</summary>
    public static IReadOnlyList<CombatInfo> Fights()
    {
        return RunId switch
        {
            null => Array.Empty<CombatInfo>(),
            string runId when runId == RunLedger.LoadedRunId => RunLedger.Fights(),
            string runId => ArchivedRun.Fights(runId),
        };
    }

    /// <summary>The page moved onto a fight. Replaces whatever was showing before.</summary>
    public static void Show(HistoryFight fight)
    {
        Fight = fight;
    }

    /// <summary>
    /// Hand the meter back to its own view, which is the run last played: the page closed. Nothing else releases it -
    /// not the picker, which while the page is up picks within the run on the page, and not the player merely moving
    /// off a map point - walking the mouse over to read the numbers would otherwise take them
    /// away again.
    /// </summary>
    public static void Release()
    {
        Fight = null;
    }
}
