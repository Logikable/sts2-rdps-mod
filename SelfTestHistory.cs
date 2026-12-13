// Developer-only, like the rest of SelfTest (see the note at the top of SelfTest.cs).
#if RDPS_HARNESS
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.ValueProps;

namespace RdpsMeter;

/// <summary>
/// Scenarios for reading back runs that are over: after a restart, and on the run history page.
///
/// The older history scenarios each check one fight of a three-fight run with one player and one card, which is why
/// they passed while a player browsing real runs saw breakdowns vanish and the wrong layout drawn. These build runs the
/// size a real one is - three acts, a few dozen fights, a party, a dozen cards each, buffs and block crossing between
/// players - save them the way a real run saves itself, and then read every fight back the way a player would, through
/// a real overlay frame, comparing each one in full rather than by its total.
/// </summary>
internal static partial class SelfTest
{
    /// <summary>
    /// Closing the game and opening it again must bring back every fight exactly as it was: not only the totals but
    /// every row of every breakdown, and the fight the run ended on as well as the ones it won. And a solo run must
    /// still be drawn as a solo breakdown at the main menu, where no run has been set up yet to say it was solo.
    /// </summary>
    private static bool RestartScenario(Creature dealer, Creature enemy)
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'A restart keeps every breakdown': FAIL (no overlay in the scene tree)");
            return false;
        }

        const string soloId = "selftest-restart-solo";
        const string partyId = "selftest-restart-party";
        string harnessLabel = RunLedger.Active.Label;
        string character = dealer.Player!.Character.Id.ToString();
        RunState? session = RunContext.State;
        bool sessionSolo = RunContext.IsSingleplayer;

        // A co-op run, then the solo run played after it, so the solo one is what a launch restores.
        var party = new ulong[] { 21uL, 22uL };
        PlayRun(partyId, party, character, enemy, new[] { 3, 2 }, lostLast: false);
        PlayRun(soloId, new[] { 1uL }, character, enemy, new[] { 4, 3, 2 }, lostLast: true);
        Dictionary<string, string> before = Fingerprints(RunLedger.Fights().Select(f => f.Key), RunLedger.SnapshotOf);
        decimal totalBefore = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // What the loss patch is there for: the fight a run ends on never reaches EndCombatInternal. Check the patch is
        // really on the game's method, not merely compiled - a prefix that is never applied saves nothing.
        MethodBase lossTarget = AccessTools.Method(typeof(CombatManager), "ProcessPendingLoss");
        bool lossPatched = Harmony.GetPatchInfo(lossTarget)?.Prefixes.Any(p => p.owner == Mod.HarmonyId) ?? false;

        // A fresh launch: nothing in memory, no run set up, and the session flag at its default.
        RunLedger.LoadDto(null);
        ArchivedRun.Forget();
        RunContext.State = null;
        RunContext.IsSingleplayer = false;
        RunLedger.LoadLastPlayed();

        bool restoredSolo = RunLedger.LoadedRunId == soloId;
        Dictionary<string, string> after = Fingerprints(RunLedger.Fights().Select(f => f.Key), RunLedger.SnapshotOf);
        int sameFights = before.Count(kv => after.GetValueOrDefault(kv.Key) == kv.Value);
        decimal totalAfter = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        string? lostKey = before.Keys.LastOrDefault();
        bool lostFightKept = lostKey != null && after.GetValueOrDefault(lostKey) == before[lostKey]
            && RunLedger.SnapshotOf(lostKey).Count > 0;

        // The main menu's meter on one of the restored fights: alone, the window is the breakdown itself, so the
        // card names are what it shows - not one row carrying the player's total.
        string? firstKey = before.Keys.FirstOrDefault();
        RunHistoryView.Show(new HistoryFight("Restored", soloId, firstKey));
        overlay.HarnessFrame();
        bool soloDrawn = overlay.HarnessSolo;
        bool cardsDrawn = overlay.HarnessBodyLines().Any(l => l.Name.StartsWith("Card ") || l.Name == "Strike");

        // The co-op run, restored the same way, is still a table.
        RunLedger.ResumeRun(partyId);
        RunHistoryView.Show(new HistoryFight("Restored", partyId, RunLedger.Fights().FirstOrDefault().Key));
        overlay.HarnessFrame();
        bool partyIsTable = !overlay.HarnessSolo;

        RunHistoryView.Release();
        RunContext.State = session;
        RunContext.IsSingleplayer = sessionSolo;
        RunLedgerStore.Delete(soloId);
        RunLedgerStore.Delete(partyId);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);
        overlay.HarnessFrame();

        return Report("A restart keeps every breakdown",
            Expect("the last run played is the one restored", restoredSolo ? 1m : 0m, 1m),
            Expect("every fight comes back", after.Count, before.Count),
            Expect("every breakdown comes back whole", sameFights, before.Count),
            Expect("the run total comes back", totalAfter, totalBefore),
            Expect("the loss patch is applied", lossPatched ? 1m : 0m, 1m),
            Expect("the fight the run was lost in comes back", lostFightKept ? 1m : 0m, 1m),
            Expect("a solo run is still drawn solo", soloDrawn ? 1m : 0m, 1m),
            Expect("its breakdown is on screen", cardsDrawn ? 1m : 0m, 1m),
            Expect("a party run is still a table", partyIsTable ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Walks every map point of several full-size runs on the run history page, the way a player browses it: a co-op
    /// run, a solo one, back to the first, another party, and finally the run being played. Every fight must show its
    /// own numbers under its own name with exactly its own party, laid out for that run's party and not the session's,
    /// and a map point must not cost a noticeable frame to switch to.
    /// </summary>
    private static bool RunHistoryBrowseScenario(Creature dealer, Creature enemy)
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Browsing run history': FAIL (no overlay in the scene tree)");
            return false;
        }

        // No line cap from the tester's own config, so a party's rows are all on screen to be counted.
        overlay.HarnessUseDefaultLayout();
        string harnessLabel = RunLedger.Active.Label;
        string live = dealer.Player!.Character.Id.ToString();
        string other = ModelDb.AllCharacters.Select(c => c.Id.ToString()).FirstOrDefault(id => id != live) ?? live;

        // Saved oldest first, as they would have been played. The last one stays loaded: it is the run in progress.
        var runs = new List<BrowsedRun>
        {
            PlayRun("selftest-browse-quad", new[] { 31uL, 32uL, 33uL, 34uL }, other, enemy, new[] { 14, 12, 10 }, lostLast: false),
            PlayRun("selftest-browse-solo", new[] { 1uL }, other, enemy, new[] { 13, 11, 9 }, lostLast: true),
            PlayRun("selftest-browse-duo", new[] { 41uL, 1uL }, other, enemy, new[] { 12, 10 }, lostLast: false),
            PlayRun("selftest-browse-current", new[] { 1uL, 51uL, 52uL }, live, enemy, new[] { 6 }, lostLast: false),
        };
        ArchivedRun.Forget();

        // The order a player pages through them, revisiting the first so a cached run is read twice.
        BrowsedRun[] visits = { runs[0], runs[1], runs[0], runs[2], runs[3] };
        var failures = new List<string>();
        var cold = new List<double>();
        var warm = new List<double>();
        int fightsChecked = 0;

        foreach (BrowsedRun run in visits)
        {
            // The arrows land on a run: before any map point is focused, the meter shows that run's whole total.
            RunHistoryView.Show(RunHistoryLink.WholeRun(run.Page));
            overlay.HarnessFrame();
            decimal runTotal = overlay.HarnessSelectedView().Sum(r => r.ADps);
            // Summed fight by fight from the same source the map points read, so the fold is checked against them.
            decimal runExpected = run.Expected.Values.Sum(e =>
                (run.Id == RunLedger.LoadedRunId ? RunLedger.SnapshotOf(e.Key) : ArchivedRun.SnapshotOf(run.Id, e.Key))
                    .Sum(r => r.ADps));
            if (runTotal != runExpected)
            {
                failures.Add($"{run.Id}: paged onto, shows {runTotal} dealt for the run, expected {runExpected}");
            }
            else if (overlay.HarnessPickerCaption != Loc.T("view.total"))
            {
                failures.Add($"{run.Id}: paged onto, captioned '{overlay.HarnessPickerCaption}', expected the total");
            }

            // The picker lists this run - its total and its fights, no Live - and picking stays on it.
            IReadOnlyList<CombatInfo> runFights = run.Id == RunLedger.LoadedRunId
                ? RunLedger.Fights()
                : ArchivedRun.Fights(run.Id);
            IReadOnlyList<string> items = overlay.HarnessMenuItems();
            var wanted = new List<string> { Loc.T("view.total") };
            wanted.AddRange(runFights.Select(f => string.IsNullOrEmpty(f.Label) ? Loc.T("combat") : f.Label));
            if (!items.SequenceEqual(wanted))
            {
                failures.Add($"{run.Id}: picker lists {items.Count} items ({string.Join(", ", items.Take(3))}...), "
                    + $"expected the run's {runFights.Count} fights after Total");
            }
            else if (runFights.Count > 0)
            {
                int middle = runFights.Count / 2;
                overlay.HarnessPickMenuItem(1 + middle);
                overlay.HarnessFrame();
                IReadOnlyList<RdpsRow> want = run.Id == RunLedger.LoadedRunId
                    ? RunLedger.SnapshotOf(runFights[middle].Key)
                    : ArchivedRun.SnapshotOf(run.Id, runFights[middle].Key);
                if (RunHistoryView.RunId != run.Id || Fingerprint(overlay.HarnessSelectedView()) != Fingerprint(want))
                {
                    failures.Add($"{run.Id}: picking {runFights[middle].Key} from the picker left run "
                        + $"{RunHistoryView.RunId} showing {overlay.HarnessSelectedView().Sum(r => r.ADps)}");
                }

                overlay.HarnessPickMenuItem(0);
                overlay.HarnessFrame();
                if (RunHistoryView.RunId != run.Id || overlay.HarnessSelectedView().Sum(r => r.ADps) != runExpected)
                {
                    failures.Add($"{run.Id}: picking Total from the picker did not show the run's total");
                }
            }

            bool first = true;
            foreach (MapPointHistoryEntry point in run.Page.MapPointHistory.SelectMany(act => act))
            {
                long start = Stopwatch.GetTimestamp();
                HistoryFight? fight = RunHistoryLink.Locate(run.Page, point);
                if (fight is HistoryFight found)
                {
                    RunHistoryView.Show(found);
                }

                overlay.HarnessFrame();
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                (first ? cold : warm).Add(ms);
                first = false;

                if (!run.Expected.TryGetValue(point, out Expectation expected))
                {
                    if (fight != null)
                    {
                        failures.Add($"{run.Id}: a map point with no fight resolved to {fight.Value.Key}");
                    }

                    continue;
                }

                fightsChecked++;
                IReadOnlyList<RdpsRow> rows = overlay.HarnessSelectedView();
                string shown = Fingerprint(rows);
                if (fight?.Key != expected.Key || fight?.RunId != run.Id)
                {
                    failures.Add($"{run.Id}: map point for {expected.Key} resolved to {fight?.RunId}/{fight?.Key}");
                }
                else if (shown != expected.Fingerprint)
                {
                    failures.Add($"{run.Id} {expected.Key}: shows {rows.Sum(r => r.ADps)} dealt, expected {expected.Dealt}");
                }
                else if (overlay.HarnessPickerCaption != expected.Label)
                {
                    failures.Add($"{run.Id} {expected.Key}: captioned '{overlay.HarnessPickerCaption}', expected '{expected.Label}'");
                }
                else if (overlay.HarnessSolo != (run.Party.Length == 1))
                {
                    failures.Add($"{run.Id} {expected.Key}: drawn {(overlay.HarnessSolo ? "solo" : "as a table")} for a party of {run.Party.Length}");
                }
                else if (!overlay.HarnessSolo && overlay.HarnessBodyLines().Count != run.Party.Length)
                {
                    failures.Add($"{run.Id} {expected.Key}: {overlay.HarnessBodyLines().Count} rows for a party of {run.Party.Length}");
                }
            }
        }

        // Closing the page hands the meter back to the run last played - the one still loaded.
        RunHistoryView.Show(RunHistoryLink.WholeRun(runs[0].Page));
        overlay.HarnessFrame();
        RunHistoryView.Release();
        overlay.HarnessFrame();
        decimal afterClose = overlay.HarnessSelectedView().Sum(r => r.ADps);
        IReadOnlyList<string> closedItems = overlay.HarnessMenuItems();
        if (closedItems.Count != 2 + RunLedger.Fights().Count || !closedItems.Contains(Loc.T("view.live")))
        {
            failures.Add($"closing the page left the picker listing {closedItems.Count} items, expected the run being played's");
        }

        decimal loadedTotal = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        if (overlay.HarnessPickerCaption != overlay.HarnessPreferredCaption
            || (overlay.HarnessPreferredCaption == Loc.T("view.total") && afterClose != loadedTotal))
        {
            failures.Add($"closing the page left '{overlay.HarnessPickerCaption}' showing {afterClose}, "
                + $"expected the last run played ({loadedTotal})");
        }

        foreach (string failure in failures.Take(12))
        {
            GD.Print($"[RdpsMeter]     {failure}");
        }

        double warmMax = warm.Count > 0 ? warm.Max() : 0d;
        double warmMean = warm.Count > 0 ? warm.Average() : 0d;
        double coldMax = cold.Count > 0 ? cold.Max() : 0d;
        GD.Print($"[RdpsMeter]     browse timing: {warm.Count + cold.Count} map points, warm mean {warmMean:F2}ms, "
            + $"warm max {warmMax:F2}ms, first point of a run max {coldMax:F2}ms");

        RunHistoryView.Release();
        ArchivedRun.Forget();
        foreach (BrowsedRun run in runs)
        {
            RunLedgerStore.Delete(run.Id);
        }

        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);
        overlay.HarnessFrame();

        int expectedFights = visits.Sum(r => r.Expected.Count);
        return Report("Browsing run history",
            Expect("every fight checked", fightsChecked, expectedFights),
            Expect("every fight shows its own breakdown, name and party", failures.Count, 0m),
            Expect("a map point switches inside a frame (ms, warm max)", warmMax < 16d ? 1m : 0m, 1m),
            Expect("a run's first map point too (ms, max)", coldMax < 33d ? 1m : 0m, 1m));
    }

    private readonly record struct Expectation(string Key, string Label, string Fingerprint, decimal Dealt);

    private sealed record BrowsedRun(
        string Id, ulong[] Party, RunHistory Page, Dictionary<MapPointHistoryEntry, Expectation> Expected);

    /// <summary>
    /// Plays a whole run into the ledger the way the game drives it - roster, then BeginCombat, the hits, EndCombat -
    /// so it is saved by the real persistence path, and builds the run history page that run would have. Between
    /// fights the page has the rooms that are not fights, and now and then an event that turns into one, which is the
    /// case that makes the page count rooms rather than map points.
    ///
    /// With <paramref name="lostLast"/> the last fight is closed out the way a loss is - through the loss patch rather
    /// than EndCombat - which is the path that used to leave it unsaved.
    /// </summary>
    private static BrowsedRun PlayRun(string runId, ulong[] party, string character, Creature enemy, int[] fightsPerAct, bool lostLast)
    {
        RunLedger.StartNewRun(runId);
        foreach (ulong netId in party)
        {
            RunLedger.RecordRoster(netId, $"P{netId}", character);
        }

        var page = new RunHistory
        {
            Seed = runId,
            Players = party.Select(id => new RunHistoryPlayer { Id = id, Character = ModelId.Deserialize(character) }).ToList(),
            MapPointHistory = new List<List<MapPointHistoryEntry>>(),
        };
        var expected = new Dictionary<MapPointHistoryEntry, Expectation>();
        int total = fightsPerAct.Sum();
        int fight = 0;

        for (int act = 0; act < fightsPerAct.Length; act++)
        {
            var points = new List<MapPointHistoryEntry>();
            page.MapPointHistory.Add(points);
            for (int n = 0; n < fightsPerAct[act]; n++, fight++)
            {
                // Something that is not a fight before most of them: a shop, a rest site, a treasure room.
                if (fight % 3 != 0)
                {
                    points.Add(Point(fight % 2 == 0 ? RoomType.Shop : RoomType.RestSite));
                }

                string key = $"{act}:{n % 7}:{n}:0";
                string label = $"{runId} fight {fight}";
                RunLedger.BeginCombat(key, label);
                decimal dealt = PlayFight(party, enemy, fight);

                bool last = fight == total - 1;
                if (last && lostLast)
                {
                    LoseCombat();
                }
                else
                {
                    RunLedger.EndCombat();
                }

                // Every fifth fight sits behind an event, on the same map point.
                MapPointHistoryEntry point = fight % 5 == 4
                    ? Point(RoomType.Event, fight % 2 == 0 ? RoomType.Monster : RoomType.Elite)
                    : Point(fight % 4 == 3 ? RoomType.Elite : RoomType.Monster);
                points.Add(point);
                expected[point] = new Expectation(key, label, Fingerprint(RunLedger.SnapshotOf(key)), dealt);
            }
        }

        return new BrowsedRun(runId, party, page, expected);
    }

    // Ends the fight the way a loss does, through the game's own ProcessPendingLoss, so what runs is whatever is really
    // patched onto it. Handed the live turn state, whose PendingLoss is null while the harness fight goes on: the game's
    // body then returns at once and ends nothing, and only the meter's prefix has anything to do. Calling the prefix
    // directly would pass whether or not it was ever applied, which is the very thing being tested.
    private static void LoseCombat()
    {
        object? turnState = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(CombatManager.Instance);
        AccessTools.Method(typeof(CombatManager), "ProcessPendingLoss").Invoke(CombatManager.Instance, new[] { turnState });
    }

    // One fight's worth of a party's damage, buffs and block, with amounts that differ from fight to fight so that
    // reading the wrong fight can never happen to match. Returns the damage dealt, for the failure message.
    private static decimal PlayFight(ulong[] party, Creature enemy, int fight)
    {
        decimal dealt = 0m;
        for (int p = 0; p < party.Length; p++)
        {
            ulong netId = party[p];
            ulong teammate = party[(p + 1) % party.Length];
            for (int card = 0; card < 12; card++)
            {
                int amount = 1 + (fight * 7 + card * 3 + p) % 17;
                RunLedger.Active.ApplyDot($"Card {card}", new Dictionary<ulong, decimal> { { netId, 1m } }, amount);
                dealt += amount;
            }

            // A hit a teammate's buff paid part of, and block a teammate paid part of - the halves that only exist in
            // co-op and are the bulk of what a co-op breakdown shows.
            var externals = teammate == netId
                ? Array.Empty<ExternalContribution>()
                : new[] { new ExternalContribution(teammate, "Vulnerable", 3m + fight % 4) };
            decimal total = 10m + fight % 6;
            RunLedger.Active.ApplyHit(
                new HitAttribution
                {
                    Target = enemy,
                    Total = total,
                    DealerNetId = netId,
                    DealerCard = "Strike",
                    DealerPreBlock = total - externals.Sum(e => e.PreBlock),
                    Externals = externals,
                },
                new DamageResult(enemy, DamageProps.card) { UnblockedDamage = (int)total });
            dealt += total;

            RunLedger.Active.ApplyBlock(netId, new List<BlockStrand>
            {
                new(netId, "Defend", 5m + fight % 3),
                new(teammate, "Shield of Light", 2m + p),
            });
        }

        return dealt;
    }

    private static Dictionary<string, string> Fingerprints(IEnumerable<string> keys, Func<string, IReadOnlyList<RdpsRow>> read)
    {
        return keys.ToDictionary(k => k, k => Fingerprint(read(k)));
    }

    // Everything a fight's breakdown draws, in a fixed order, so two reads of one fight compare equal exactly when they
    // would draw the same thing.
    private static string Fingerprint(IReadOnlyList<RdpsRow> rows)
    {
        var text = new StringBuilder();
        foreach (RdpsRow row in rows.OrderBy(r => r.NetId))
        {
            text.Append('[').Append(row.NetId).Append(' ').Append(row.Name);
            foreach (var d in row.Dealt.OrderBy(d => d.Card, StringComparer.Ordinal))
            {
                text.Append("|d").Append(d.Card).Append('=').Append(d.Amount).Append('/').Append(d.Buff);
            }

            Sources(text, "g", row.GivenBy);
            Sources(text, "r", row.ReceivedBy);
            foreach (var b in row.Blocked.OrderBy(b => b.Source, StringComparer.Ordinal))
            {
                text.Append("|b").Append(b.Source).Append('=').Append(b.Amount).Append('/').Append(b.Buff);
            }

            Sources(text, "bg", row.BlockGivenBy);
            Sources(text, "br", row.BlockReceivedBy);
            text.Append(']');
        }

        return text.ToString();
    }

    private static void Sources(StringBuilder text, string tag, IReadOnlyList<(string Effect, ulong Other, decimal Amount)> list)
    {
        foreach (var s in list.OrderBy(s => s.Effect, StringComparer.Ordinal).ThenBy(s => s.Other))
        {
            text.Append('|').Append(tag).Append(s.Effect).Append('>').Append(s.Other).Append('=').Append(s.Amount);
        }
    }
}
#endif
