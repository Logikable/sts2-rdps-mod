using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;

namespace RdpsMeter.Patches;

/// <summary>
/// Resets the ledger at the start of each combat and prints the attribution summary at the end. Both target methods
/// are async; a Harmony prefix runs at their synchronous entry, which is exactly when we want to clear (combat about
/// to begin) and report (combat ending, tallies complete).
///
/// Neither is bound by name alone, because 0.110.0 rewrote CombatManager to keep its per-combat fields in a
/// CombatTurnState object and gave both methods a private overload taking one. See <see cref="LifecycleTarget"/> for
/// why picking the wrong overload is a silent failure rather than a loud one.
/// </summary>
internal static class LifecycleTarget
{
    /// <summary>
    /// The overload of <paramref name="name"/> that every path to it funnels through.
    ///
    /// Through 0.109.1 there was exactly one: a public, no-argument StartCombatInternal / EndCombatInternal. 0.110.0
    /// moved the body into a private overload taking the combat's CombatTurnState and left the old signature behind as
    /// a wrapper - but only as *one* of the callers. The ordinary end of a fight runs
    /// CheckWinCondition -> EndCombatInternal(turnState) and never touches the wrapper, so a patch left on the
    /// no-argument version would stop seeing combats end while still binding perfectly.
    ///
    /// That is the failure worth naming: the binding verifier cannot catch it. `nameof(EndCombatInternal)` still
    /// resolves on 0.110.0, so the bind reports ok and the meter simply stops closing out fights. So bind the
    /// one-argument overload, and only that one: every supported build has it, and a build that dropped it should
    /// fail the bind loudly rather than quietly fall back to a wrapper nobody calls.
    /// </summary>
    internal static MethodBase Resolve(string name)
    {
        return AccessTools.GetDeclaredMethods(typeof(CombatManager))
            .Single(m => m.Name == name && m.GetParameters().Length == 1);
    }
}

[HarmonyPatch]
internal static class CombatLifecyclePatches
{
    private static MethodBase TargetMethod()
    {
        return LifecycleTarget.Resolve("StartCombatInternal");
    }

    [HarmonyPrefix]
    private static void StartCombatInternalPrefix()
    {
        AttributionPatches.ClearPending();

        // Before BeginCombat, not after: BeginCombat is what writes the run's file, so recording the party first means
        // a run that is quit after one fight still has its roster saved.
        RecordRoster();

        // Open (or, on a mid-combat save reload, reopen and wipe) this combat's tally, keyed by where the run is and
        // named after the enemies it starts with (toughest first, so a mix reads by its most notable enemy).
        RunLedger.BeginCombat(RunContext.CombatKey, StartingFightLabel());

#if RDPS_HARNESS
        // The F9 self-test drives live combat with fake players; only arm it for developer builds, never for players.
        if (DevMode.Enabled)
        {
            SelfTest.Install();
        }
#endif
    }

    // Who is in this fight, filed against the run so their rows keep their class colour and icon after the combat state
    // is gone - including in a later session, where there is no live player to read the colour off at all. Only the
    // character's model id is kept; the colour and the icon are recovered from it (see CharacterVisuals).
    private static void RecordRoster()
    {
        try
        {
            CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
            foreach (Player player in state?.Players ?? (IReadOnlyList<Player>)Array.Empty<Player>())
            {
                RunLedger.RecordRoster(player.NetId, PlayerIdentity.Name(player), player.Character.Id.ToString());
            }
        }
        catch (Exception ex)
        {
            // A row's colour is never worth breaking combat start over; the rows just draw in the neutral tint.
            GD.PrintErr($"[RdpsMeter] Could not record the party roster: {ex}");
        }
    }

    // The fight's name. The game names its own encounters ("Group of Slimes", "Knight Gang", "The Kin") and those read
    // far better than anything assembled from the roster, so they win; the roster is only used when a combat has no
    // encounter behind it (the debug/harness path). The state and its creatures already exist at this point
    // (StartCombatInternal iterates them right after), so the starting roster is intact; ordering by max HP puts the
    // toughest enemy first so FightLabel names a mixed fight after it.
    private static string StartingFightLabel()
    {
        try
        {
            CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
            string? title = EncounterTitle(state);
            if (!string.IsNullOrWhiteSpace(title))
            {
                Trace($"[RdpsMeter] Fight named '{title}' from the encounter");
                return title;
            }

            List<string> enemies = state?.HittableEnemies
                .OrderByDescending(c => c.MaxHp)
                .Select(c => c.Name)
                .ToList() ?? new List<string>();
            string label = FightLabel.From(enemies);
            Trace($"[RdpsMeter] Fight named '{label}' from the roster [{string.Join(", ", enemies)}] - no encounter title");
            return label;
        }
        catch (Exception ex)
        {
            // A fight name is never worth breaking combat start over; fall back to a generic label.
            GD.PrintErr($"[RdpsMeter] Could not name the fight: {ex}");
            return Loc.T("combat");
        }
    }

    // Which of the two naming sources a fight got its name from - worth seeing while developing, silent in play.
    private static void Trace(string message)
    {
        if (DevMode.Enabled)
        {
            GD.Print(message);
        }
    }

    // Kept apart so a missing or unlocalized encounter title falls back to the roster rather than losing the name.
    private static string? EncounterTitle(CombatState? state)
    {
        try
        {
            return state?.Encounter?.Title.GetFormattedText();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Closes out the combat's tally. A separate class only because Harmony resolves one target method per patch class,
/// and this one is chosen the same careful way - see <see cref="LifecycleTarget.Resolve"/>.
/// </summary>
[HarmonyPatch]
internal static class CombatEndPatch
{
    private static MethodBase TargetMethod()
    {
        return LifecycleTarget.Resolve("EndCombatInternal");
    }

    [HarmonyPrefix]
    private static void EndCombatInternalPrefix()
    {
        RunLedger.EndCombat();
    }
}

/// <summary>
/// Closes out a combat the party lost. A loss never reaches EndCombatInternal: the killing blow calls
/// <c>CombatManager.LoseCombat</c>, which only parks a pending loss, and <c>CheckWinCondition</c> then hands it to
/// <c>ProcessPendingLoss</c>, which ends the combat on its own and returns. So the fight a run ended on was tallied in
/// memory and never saved - the file kept the empty copy <see cref="RunLedger.BeginCombat"/> wrote - and it came back
/// as zeroes after a restart and on the run history page, which is the one place a run that is over gets looked at.
///
/// Every supported build calls ProcessPendingLoss from that one place and only with a loss pending, so the prefix
/// needs no condition of its own. The parameter's type is internal to the game, which is why it is not read here.
/// </summary>
[HarmonyPatch]
internal static class CombatLossPatch
{
    private static MethodBase TargetMethod()
    {
        return LifecycleTarget.Resolve("ProcessPendingLoss");
    }

    [HarmonyPrefix]
    private static void ProcessPendingLossPrefix()
    {
        RunLedger.EndCombat();
    }
}
