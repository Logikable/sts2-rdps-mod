using Godot;

namespace RdpsMeter;

/// <summary>
/// A finished run's breakdown, read back off disk so the run history page can show numbers for a run that is not the
/// one loaded in <see cref="RunLedger"/>.
///
/// The page browses every run the game remembers, but the meter only ever holds one run in memory - the one being
/// played. Everything else is on disk, one file per seed, and until this existed the page simply refused to resolve
/// those fights and drew an empty meter under their names. Nothing here writes: an archived run is finished, so it is
/// loaded, read and never persisted back.
///
/// One run cached at a time rather than all of them, because that is exactly how the page is used - the arrows move to
/// a run and the player then walks its map points, so every hit after the first lands on the same run. Moving to
/// another run evicts the previous one, which keeps a long browsing session from holding every run it passed.
///
/// A run with no file is a normal outcome, not a failure: it may predate the mod, or have been pruned. That caches as a
/// miss so a page full of old runs does not re-read the disk on every map point, and shows as the same empty meter it
/// always did.
/// </summary>
internal static class ArchivedRun
{
    private static readonly object Lock = new();

    // The run currently cached and its rebuilt tallies. _set stays null for a run whose file is missing while _runId
    // holds its id - that pairing is the cached miss, and it is why the two are not one nullable field.
    private static string? _runId;
    private static CombatSet? _set;

    // The cached run's whole-run fold. An archived run's tallies never change once read, so it lives exactly as long as
    // _set does; the overlay asks for it every frame while the history page sits on a run.
    private static IReadOnlyList<RdpsRow>? _total;

    /// <summary>
    /// The nth combat recorded in one act of an archived run, or null when that run or fight is not on disk. Mirrors
    /// <see cref="RunLedger.FightInAct"/>, and for the same reason - the history page has no key in common with the
    /// ledger, only the order fights were entered in.
    /// </summary>
    public static CombatInfo? FightInAct(string runId, int act, int ordinal)
    {
        lock (Lock)
        {
            return Ensure(runId) ? _set!.FightInAct(act, ordinal) : null;
        }
    }

    /// <summary>An archived run's combats in entry order, or none when the run is not on disk.</summary>
    public static IReadOnlyList<CombatInfo> Fights(string runId)
    {
        lock (Lock)
        {
            return Ensure(runId) ? _set!.Fights() : Array.Empty<CombatInfo>();
        }
    }

    /// <summary>One archived combat's rows, or empty when the run or the fight is not on disk.</summary>
    public static IReadOnlyList<RdpsRow> SnapshotOf(string runId, string key)
    {
        lock (Lock)
        {
            return Ensure(runId) ? _set!.SnapshotOf(key) : Array.Empty<RdpsRow>();
        }
    }

    /// <summary>An archived run's whole-run rows, or empty when the run is not on disk.</summary>
    public static IReadOnlyList<RdpsRow> TotalSnapshot(string runId)
    {
        lock (Lock)
        {
            if (!Ensure(runId))
            {
                return Array.Empty<RdpsRow>();
            }

            if (_total == null)
            {
                var aggregate = new CombatLedger();
                foreach (CombatLedger combat in _set!.Combats.Values)
                {
                    combat.AccumulateInto(aggregate);
                }

                _total = aggregate.Snapshot();
            }

            return _total;
        }
    }

    /// <summary>The character an archived run's player was running, so their row keeps its class colour.</summary>
    public static string? CharacterOf(string runId, ulong netId)
    {
        lock (Lock)
        {
            return Ensure(runId) ? _set!.CharacterOf(netId) : null;
        }
    }

    /// <summary>How many players an archived run had, or zero when that is not known (see <see cref="CombatSet.PartySize"/>).</summary>
    public static int PartySize(string runId)
    {
        lock (Lock)
        {
            return Ensure(runId) ? _set!.PartySize : 0;
        }
    }

    /// <summary>
    /// Fills in roster entries the saved file does not have, from whoever else knows - in practice the run history page,
    /// which records each player's character itself.
    ///
    /// Every run saved before the meter started writing a roster has numbers but no party, and those are exactly the
    /// runs the history page is for; without this, fixing the zeroes would have left every one of them showing correct
    /// numbers in grey. Only *missing* entries are filled, so a run that saved its own roster keeps it - that one was
    /// written by the meter and knows about players the page may not.
    /// </summary>
    public static void AdoptRoster(string runId, IReadOnlyList<(ulong NetId, string Character)> players)
    {
        lock (Lock)
        {
            if (!Ensure(runId))
            {
                return;
            }

            foreach ((ulong netId, string character) in players)
            {
                if (string.IsNullOrEmpty(character) || _set!.Party.ContainsKey(netId))
                {
                    continue;
                }

                _set.Party[netId] = new RosterEntryDto { NetId = netId, Character = character };
            }
        }
    }

    /// <summary>Drops the cached run. For the self-test, and for a save that has just rewritten a run's file.</summary>
    public static void Forget()
    {
        lock (Lock)
        {
            _runId = null;
            _set = null;
            _total = null;
        }
    }

    // Brings the named run into the cache, returning whether it has anything to read. Callers hold Lock.
    private static bool Ensure(string runId)
    {
        if (string.IsNullOrEmpty(runId))
        {
            return false;
        }

        if (_runId == runId)
        {
            return _set != null;
        }

        _runId = runId;
        _set = null;
        _total = null;

        try
        {
            RunLedgerDto? saved = RunLedgerStore.Load(runId);

            // The run id inside the file is what decides it, not the file's name: two seeds can fold to the same
            // filename (see RunLedgerStore.PathFor), and showing one run's damage under another's fights is the one
            // outcome worse than showing none.
            if (saved == null || saved.RunId != runId)
            {
                return false;
            }

            _set = CombatSet.From(saved);
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[RdpsMeter] Could not read the archived run '{runId}': {ex}");
            return false;
        }
    }
}
