// Developer-only self-test harness - compiled in only under -p:Harness=true (see RdpsMeter.csproj). It must never
// ship: NoOpChoiceContext below subclasses PlayerChoiceContext, whose abstract members differ between game versions,
// so a shipped copy would fail to load on any version it wasn't built against and take the whole mod down with it.
#if RDPS_HARNESS
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.ValueProps;

namespace RdpsMeter;

/// <summary>
/// A solo reproduction of the cross-player attribution paths so the mod can be validated without a second networked
/// player. The behaviour these scenarios target only appears when the creature that applied an effect has a different
/// NetId than the creature dealing the damage - impossible in real single-player, where you only ever benefit from
/// your own effects.
///
/// It mints two throwaway players (NetIds 2 and 3), then runs a series of scenarios that each apply a teammate effect
/// (Vulnerable, Flanking, Strength) and land a real powered attack, asserting the ledger credits the right player the
/// right amount. That drives the full funnel - Hook.ModifyDamage, the AfterModifyingDamageAmount promotion,
/// AfterDamageGiven, and the stack-ownership hooks - exactly as a real co-op hit would. It runs on F9 (see
/// <see cref="SelfTestNode"/>) or from the headless auto-harness, and returns whether every assertion passed.
/// </summary>
internal static partial class SelfTest
{
    private const decimal Tolerance = 0.01m;

    // The card key the ledger files a cardSource-less test hit under (see CardModel?.Id ?? "(none)").
    private const string NoCard = "(none)";

    private static bool _installed;

    public static void Install()
    {
        if (_installed)
        {
            return;
        }

        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            return;
        }

        tree.Root.CallDeferred(Node.MethodName.AddChild, new SelfTestNode());
        _installed = true;
        GD.Print("[RdpsMeter] Self-test armed - press F9 in combat to run the cross-player attribution scenarios");
    }

    /// <summary>
    /// Runs every scenario against the live combat. Returns true only if all of them passed. Safe to call from F9 or
    /// the headless harness; each scenario resets the ledger and heals the target first so they are independent.
    /// </summary>
    public static async Task<bool> RunAsync()
    {
        CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
        if (state == null || !CombatManager.Instance!.IsInProgress)
        {
            GD.Print("[RdpsMeter] Self-test: not in combat, ignoring");
            return false;
        }

        Creature? dealer = state.PlayerCreatures.FirstOrDefault();
        Creature? enemy = state.HittableEnemies.FirstOrDefault();
        if (dealer?.Player == null || enemy == null)
        {
            GD.Print("[RdpsMeter] Self-test: need a player and a hittable enemy");
            return false;
        }

        // Three detached fake players, never added to combat, exist only to be effect appliers with NetIds distinct
        // from the real dealer (NetId 1). Cross-player credit only happens when applier NetId != dealer NetId. Three of
        // them rather than two so a full four-player party can be assembled: the pro-rata splits are the only place the
        // party size is load-bearing, and a two-way split can be right for reasons a three-way one is not.
        var applier2 = new Creature(Player.CreateForNewRun(dealer.Player.Character, dealer.Player.UnlockState, 2uL), 1, 1);
        var applier3 = new Creature(Player.CreateForNewRun(dealer.Player.Character, dealer.Player.UnlockState, 3uL), 1, 1);
        var applier4 = new Creature(Player.CreateForNewRun(dealer.Player.Character, dealer.Player.UnlockState, 4uL), 1, 1);
        var context = new NoOpChoiceContext();

        // First, while the harness combat is still empty: this one hijacks the run ledger to play two runs against each
        // other, and puts the harness's own run back when it is done.
        bool all = DefaultViewScenario();
        all &= TwoRunsScenario();
        all &= MalformedSaveScenario();
        all &= PersistentOverlayScenario();
        all &= LastPlayedScenario();
        all &= RunHistoryScenario();
        all &= SnapshotCacheScenario();
        all &= RosterVisualsScenario(dealer);
        all &= ArchivedRunScenario(dealer);
        all &= RestartScenario(dealer, enemy);
        all &= RunHistoryBrowseScenario(dealer, enemy);
        all &= await MeterModeScenario();
        all &= await VulnerableScenario(context, dealer, enemy, applier2, applier3);
        all &= await DebilitateScenario(context, dealer, enemy, applier2, applier3);
        all &= await InfectionScenario(context, dealer, enemy);
        all &= await FlankingScenario(context, dealer, enemy, applier2);
        all &= await StrengthScenario(context, dealer, enemy, applier2);
        all &= await OwnPercentScenario(context, dealer, enemy, applier2);
        all &= await BlockScenario(context, dealer, enemy, applier2);
        all &= await OrbPassiveScenario(context, dealer, enemy);
        all &= await SpeedsterPotionScenario(context, dealer, enemy);
        all &= await SleightOfFleshScenario(context, dealer, enemy);
        all &= await UnpushedRelicScenario(context, dealer, enemy);
        all &= await ThunderScenario(context, dealer, enemy);
        all &= await BlackHoleScenario(context, dealer, enemy);
        all &= await BeaconOfHopeScenario(context, dealer, enemy);
        all &= await FrostScenario(context, dealer, enemy);
        all &= await BlockSpentScenario(context, dealer, enemy);
        all &= await BlockFromPowerScenario(context, dealer, enemy);
        all &= await BlockFromRelicScenario(context, dealer, enemy);
        all &= await BlockFromCardScenario(context, dealer, enemy, applier2);
        all &= await BlockOwnDexterityScenario(context, dealer, enemy, applier2);
        all &= await StaleEffectNameScenario(context, dealer, enemy);
        all &= await BlockDexterityScenario(context, dealer, enemy, applier2);
        all &= await BlockProRataScenario(context, dealer, enemy, applier2, applier3);
        all &= await BlockFourPlayerScenario(context, dealer, enemy, applier2, applier3, applier4);
        all &= await BlockReconcileScenario(context, dealer, enemy);
        // Before the Osty scenarios: these assert on the dealer's HP, and those leave a pet alive to soak the swing.
        all &= await StrengthDownScenario(context, dealer, enemy, applier2);
        all &= await StrengthDownExpiryScenario(context, dealer, enemy, applier2);
        all &= await StrengthDownInterleavedScenario(context, dealer, enemy, applier2);
        all &= await WeakAndStrengthDownScenario(context, dealer, enemy, applier2, applier3);
        all &= await MalaiseScenario(context, dealer, enemy, applier2);
        all &= await StrengthDownBeforeBlockScenario(context, dealer, enemy, applier2);
        all &= await FightMeScenario(context, dealer, enemy, applier2);
        all &= await GiftAndWeakScenario(context, dealer, enemy, applier2, applier3);
        all &= await PhilosophersStoneScenario(context, dealer, enemy, applier2);
        all &= await ModdedScenarios(context, dealer, enemy, applier2);
        await CaptureCostLook(context, dealer, enemy, applier2, applier3);
        all &= await OstyAbsorptionScenario(context, dealer, enemy);
        all &= await LegionOfBoneScenario(context, dealer, enemy, applier2, applier3);
        all &= await OstyReviveScenario(context, dealer, enemy, applier2);
        // The overlay checks below read geometry, so they run on the default size, scale and opacity whatever the
        // tester's own config says. In memory only: the tester's settings come back on the next launch.
        RdpsOverlayNode.HarnessInstance?.HarnessUseDefaultLayout();
        all &= await BlockedMeterScenario();
        all &= await EmptyTitleScenario();
        all &= await MinimizeScenario();
        all &= await DrawnGlyphScenario();
        all &= await OverkillScenario(context, dealer, enemy);
        all &= await OverlayWidthScenario(dealer, enemy);
        all &= await ResizeGripScenario(dealer, enemy);
        all &= await BrokenPositionScenario();
        all &= await CoordinateScenario(context, dealer, enemy, applier2);
        all &= await FlexPotionScenario(context, dealer, enemy, applier2);
        all &= await MixedStrengthScenario(context, dealer, enemy, applier2);
        all &= await PoisonScenario(context, dealer, enemy, applier2, applier3);
        all &= await PoisonAccelerantScenario(context, dealer, enemy, applier2);
        all &= await DemiseScenario(context, dealer, enemy, applier2);
        all &= await MagicBombScenario(context, dealer, enemy, applier2);
        all &= await StrangleScenario(context, dealer, enemy, applier2);
        all &= await HauntScenario(context, dealer, enemy);
        all &= await TungstenRodScenario(context, dealer, enemy);
        all &= await BufferScenario(context, dealer, enemy, applier2);
        all &= await IntangibleScenario(context, dealer, enemy);
#if STS2_0_113
        all &= await DingyDaggerScenario(context, dealer, enemy);
        // 0.113.0's Fool and its event content. Before Doom, whose kill ends the harness's one-enemy combat - after that
        // no hook runs and every scenario silently records nothing. Wuppy is killed by its own scenario, so it is not
        // left standing in front of the dealer for the ones that follow.
        all &= await ExplosiveArrowsScenario(context, dealer, enemy);
        all &= await ObsidianViceScenario(context, dealer, enemy);
        all &= await CoveringFireScenario(context, dealer, enemy);
        all &= await WuppyScenario(context, dealer, enemy);
        all &= await ViolentChordScenario(context, dealer, enemy);
        all &= await BottledSongScenario(context, dealer, enemy, applier2);
        all &= await SpillScenario(context, dealer, enemy, applier2);
#endif
        all &= await OutbreakScenario(context, dealer, enemy, applier2);
        all &= await TagTeamScenario(context, dealer, enemy, applier2);
        all &= await GiftedCardScenario(context, dealer, enemy, applier2);
        all &= await DoomScenario(context, dealer, enemy, applier2, applier3);
        all &= FightLabelScenario();
        all &= PersistenceRoundTrip();

        GD.Print($"[RdpsMeter] Self-test: {(all ? "ALL SCENARIOS PASSED" : "SOME SCENARIOS FAILED")}");
        return all;
    }

    /// <summary>
    /// Two appliers stack Vulnerable 2:1 onto the enemy, then the dealer lands a powered 6. The +3 bonus (6 -> 9)
    /// must split pro-rata by stacks: 2 to NetId 2, 1 to NetId 3.
    /// </summary>
    private static async Task<bool> VulnerableScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
        await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 1m, applier3, null);

        VulnerablePower? merged = enemy.GetPower<VulnerablePower>();
        LogShares("Vulnerable", merged);

        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Vulnerable pro-rata",
            Expect("aDPS", l.DealtWith(you, NoCard), 9m),
            Expect("recv <-2", l.ReceivedFrom(you, "Vulnerable", 2uL), 2m),
            Expect("recv <-3", l.ReceivedFrom(you, "Vulnerable", 3uL), 1m),
            Expect("given 2->you", l.GivenTo(2uL, "Vulnerable", you), 2m),
            Expect("given 3->you", l.GivenTo(3uL, "Vulnerable", you), 1m));
    }

    /// <summary>
    /// Vulnerable's multiplier is four models' work, and each has to land on the right row. One teammate applies
    /// Vulnerable, the dealer wears Paper Phrog and casts Cruelty on themselves, and a second teammate plays
    /// Debilitate; every phase swings a powered 12 so the damage total reads the multiplier directly.
    ///
    /// The five phases build the stack one model at a time, so a wrong number names its own cause:
    ///
    ///   1. Vulnerable alone          x1.5   -> 18   control: no Debilitate row exists yet
    ///   2. + Paper Phrog             x1.75  -> 21   the relic's +0.25
    ///   3. + Cruelty 25              x2.0   -> 24   +0.25 more, so Phrog and Cruelty are additive on the bonus
    ///   4. + Debilitate              x3.0   -> 36   Debilitate doubles the *accumulated* bonus (1.0 -> 2.0)
    ///   5. Vulnerable + Debilitate   x2.0   -> 24   with the relic and Cruelty gone again
    ///
    /// Phase 4 is the bug this was written for: Debilitate reaches damage only from inside VulnerablePower's own
    /// multiplier, never as a listener of its own, so the whole x3.0 used to be credited to whoever applied
    /// Vulnerable and the player who spent a card on Debilitate was credited nothing. Phases 1 and 5 bracket it as
    /// negative controls - before the card is played there is no Debilitate row, and after the relic and Cruelty come
    /// off the credit drops back to the unamplified split rather than staying high.
    ///
    /// Comparing phase 4's Debilitate credit (8) against phase 5's (4) is the synergy check: the same card doubling
    /// the same Vulnerable is worth twice as much when the dealer's own Phrog and Cruelty have already inflated the
    /// bonus it doubles. Cruelty is cast on oneself, so it stays in the dealer's own share and must never appear as a
    /// credited row - which is what makes phase 3's split (all 12 to the Vulnerable applier, none to the dealer's own
    /// Cruelty) the check that it is filtered rather than merely absent.
    /// </summary>
    private static async Task<bool> DebilitateScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        ulong you = dealer.Player!.NetId;
        var phrog = (PaperPhrog)ModelDb.Relic<PaperPhrog>().MutableClone();
        bool worn = false;

        try
        {
            // 1. Vulnerable alone: x1.5, all 6 of the bonus to the applier, and no Debilitate row anywhere.
            await Prep(dealer, enemy);
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
            await HarnessDamage(ctx, new[] { enemy }, 12m, DamageProps.card, dealer, null, null);
            CombatLedger l1 = CombatLedger.Current;
            bool ok = Report("Debilitate 1/5 (Vulnerable alone)",
                Expect("aDPS", l1.DealtWith(you, NoCard), 18m),
                Expect("recv Vulnerable <-2", l1.ReceivedFrom(you, "Vulnerable", 2uL), 6m),
                Expect("no Debilitate row", l1.ReceivedFrom(you, "Debilitate", 3uL), 0m));

            // 2. Paper Phrog on the dealer: x1.75. The relic belongs to the dealer, so nothing new is credited - it
            // enlarges what the teammate's Vulnerable was worth, from 6 to 9.
            await Prep(dealer, enemy);
            dealer.Player!.AddRelicInternal(phrog, -1, silent: true);
            worn = true;
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
            await HarnessDamage(ctx, new[] { enemy }, 12m, DamageProps.card, dealer, null, null);
            CombatLedger l2 = CombatLedger.Current;
            ok &= Report("Debilitate 2/5 (+ Paper Phrog)",
                Expect("aDPS", l2.DealtWith(you, NoCard), 21m),
                Expect("recv Vulnerable <-2", l2.ReceivedFrom(you, "Vulnerable", 2uL), 9m),
                Expect("no Debilitate row", l2.ReceivedFrom(you, "Debilitate", 3uL), 0m));

            // 3. Cruelty 25 on the dealer, cast on themselves: x2.0. +0.25 on top of Phrog's +0.25 rather than a
            // second multiplication, and credited to nobody but the dealer.
            await Prep(dealer, enemy);
            await PowerCmd.Apply<CrueltyPower>(ctx, dealer, 25m, dealer, null);
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
            await HarnessDamage(ctx, new[] { enemy }, 12m, DamageProps.card, dealer, null, null);
            CombatLedger l3 = CombatLedger.Current;
            ok &= Report("Debilitate 3/5 (+ Cruelty, additive)",
                Expect("aDPS", l3.DealtWith(you, NoCard), 24m),
                Expect("recv Vulnerable <-2", l3.ReceivedFrom(you, "Vulnerable", 2uL), 12m),
                Expect("own Cruelty not credited", l3.ReceivedFrom(you, "Cruelty", you), 0m),
                Expect("Cruelty not credited to 2", l3.ReceivedFrom(you, "Cruelty", 2uL), 0m));

            // 4. A second teammate plays Debilitate: x3.0. The doubling is worth 12 raw against Vulnerable's 24, and
            // the engine's conservation factor splits the 24 of external gain 16/8.
            await Prep(dealer, enemy);
            await PowerCmd.Apply<CrueltyPower>(ctx, dealer, 25m, dealer, null);
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
            await PowerCmd.Apply<DebilitatePower>(ctx, enemy, 2m, applier3, null);
            LogShares("Debilitate", enemy.GetPower<DebilitatePower>());
            await HarnessDamage(ctx, new[] { enemy }, 12m, DamageProps.card, dealer, null, null);
            CombatLedger l4 = CombatLedger.Current;
            ok &= Report("Debilitate 4/5 (credited, amplified)",
                Expect("aDPS", l4.DealtWith(you, NoCard), 36m),
                Expect("recv Vulnerable <-2", l4.ReceivedFrom(you, "Vulnerable", 2uL), 16m),
                Expect("recv Debilitate <-3", l4.ReceivedFrom(you, "Debilitate", 3uL), 8m),
                Expect("given 3->you", l4.GivenTo(3uL, "Debilitate", you), 8m),
                Expect("own Cruelty not credited", l4.ReceivedFrom(you, "Cruelty", you), 0m));

            // 5. Same two teammates, no relic and no Cruelty: x2.0. Debilitate is still credited, but half of what it
            // was worth in phase 4 - the amplification came off with the relic rather than sticking to the row.
            await Prep(dealer, enemy);
            dealer.Player!.RemoveRelicInternal(phrog, silent: true);
            worn = false;
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);
            await PowerCmd.Apply<DebilitatePower>(ctx, enemy, 2m, applier3, null);
            await HarnessDamage(ctx, new[] { enemy }, 12m, DamageProps.card, dealer, null, null);
            CombatLedger l5 = CombatLedger.Current;
            ok &= Report("Debilitate 5/5 (unamplified)",
                Expect("aDPS", l5.DealtWith(you, NoCard), 24m),
                Expect("recv Vulnerable <-2", l5.ReceivedFrom(you, "Vulnerable", 2uL), 8m),
                Expect("recv Debilitate <-3", l5.ReceivedFrom(you, "Debilitate", 3uL), 4m));

            return ok;
        }
        finally
        {
            // A scenario that fails partway must not leave the player permanently wearing a relic the harness made
            // up - F9 runs these against a real run.
            if (worn)
            {
                dealer.Player!.RemoveRelicInternal(phrog, silent: true);
            }
        }
    }

    /// <summary>
    /// A card like Infection deals damage to the player who holds it, not to the enemy team. Damage that lands on a
    /// player must never enter the meter, so a hit on the dealer's own creature credits no one.
    /// </summary>
    private static async Task<bool> InfectionScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Infection (player target excluded)",
            Expect("no self aDPS", l.DealtWith(you, NoCard), 0m),
            Expect("no rDPS row", l.Snapshot().Sum(r => r.ADps), 0m));
    }

    /// <summary>
    /// A teammate applies Flanking (x2) to the enemy. Flanking excludes the applier's own hits, so the dealer's
    /// powered 6 becomes 12 and the whole +6 bonus is credited to the flanker.
    /// </summary>
    private static async Task<bool> FlankingScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<FlankingPower>(ctx, enemy, 2m, applier2, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Flanking",
            Expect("aDPS", l.DealtWith(you, NoCard), 12m),
            Expect("recv <-2", l.ReceivedFrom(you, "Flanking", 2uL), 6m),
            Expect("given 2->you", l.GivenTo(2uL, "Flanking", you), 6m));
    }

    /// <summary>
    /// A teammate gifts the dealer +3 Strength. Strength only buffs its owner's own attacks, but the stacks were
    /// contributed by a teammate, so the +3 additive on the dealer's powered 6 (-> 9) is credited to the gifter.
    ///
    /// This is the shape Blaze takes (0.108.0's ally-targeted "give another player 5 Strength"): it applies a plain
    /// StrengthPower to the ally with itself as applier, so it needs no handling of its own.
    /// </summary>
    private static async Task<bool> StrengthScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<StrengthPower>(ctx, dealer, 3m, applier2, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Strength (teammate-gifted)",
            Expect("aDPS", l.DealtWith(you, NoCard), 9m),
            Expect("recv <-2", l.ReceivedFrom(you, "Strength", 2uL), 3m),
            Expect("given 2->you", l.GivenTo(2uL, "Strength", you), 3m));
    }

    /// <summary>
    /// The dealer's own percentage buffs get rows of their own in the dealer's breakdown: Double Damage on a 6 reads
    /// "card 6, Double Damage 6" rather than "card 12". Nothing changes hands - all of it is still the dealer's.
    ///
    /// Then the same with a teammate's Vulnerable on the target, which must be credited exactly what it was before the
    /// split existed: the 6 it added on top of the doubled 12. Measuring the dealer's buff in the same pass would have
    /// made the teammate pay for part of the overlap. Then a flat buff of the dealer's own, which stays on the card.
    /// Last, Lethality itself, the buff the request named.
    /// </summary>
    private static async Task<bool> OwnPercentScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CardModel card = Owned(dealer.Player!);
        string cardName = card.TitleLocString.GetFormattedText();

        await PowerCmd.Apply<DoubleDamagePower>(ctx, dealer, 1m, dealer, null);
        string doubled = dealer.GetPower<DoubleDamagePower>()!.Title.GetFormattedText();
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, card, null);

        CombatLedger l = CombatLedger.Current;
        bool alone = Report("Own percentage buff (Double Damage)",
            Expect("the card's own 6", l.DealtWith(you, cardName), 6m),
            Expect("the buff's 6 under its own name", l.DealtWith(you, doubled), 6m),
            Expect("all 12 still yours", l.Snapshot().First(r => r.NetId == you).ADps, 12m));

        await Prep(dealer, enemy);
        await PowerCmd.Apply<DoubleDamagePower>(ctx, dealer, 1m, dealer, null);
        await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 1m, applier2, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, card, null);

        bool withTeammate = Report("Own percentage buff beside a teammate's Vulnerable",
            Expect("the teammate's credit is unchanged", l.ReceivedFrom(you, "Vulnerable", 2uL), 6m),
            Expect("given 2->you", l.GivenTo(2uL, "Vulnerable", you), 6m),
            Expect("Double Damage takes half of your 12", l.DealtWith(you, doubled), 6m),
            Expect("the card keeps its 6 and the teammate's 6", l.DealtWith(you, cardName), 12m));

        await Prep(dealer, enemy);
        await PowerCmd.Apply<DoubleDamagePower>(ctx, dealer, 1m, dealer, null);
        await PowerCmd.Apply<StrengthPower>(ctx, dealer, 3m, dealer, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, card, null);

        bool flat = Report("Own flat buff stays on the card",
            Expect("the card has 6 + 3 Strength", l.DealtWith(you, cardName), 9m),
            Expect("Double Damage doubles all of it", l.DealtWith(you, doubled), 9m),
            Expect("no Strength row", l.DealtWith(you, "Strength"), 0m));

        await Prep(dealer, enemy);
        await PowerCmd.Apply<LethalityPower>(ctx, dealer, 50m, dealer, null);
        string lethality = dealer.GetPower<LethalityPower>()!.Title.GetFormattedText();
        await HarnessDamage(ctx, new[] { enemy }, 10m, DamageProps.card, dealer, card, null);
        GD.Print($"[RdpsMeter] Self-test: Lethality resolved to \"{lethality}\"");

        bool lethal = Report("Own percentage buff (Lethality)",
            Expect("the card's own 10", l.DealtWith(you, cardName), 10m),
            Expect("Lethality's 5", l.DealtWith(you, lethality), 5m));

        return alone && withTeammate && flat && lethal;
    }

    /// <summary>
    /// Damage a target's block absorbs still counts as damage dealt. First blocks a swing outright, so the enemy loses
    /// no HP at all: the meter must still book the whole hit and still credit the teammate's share of it, where before
    /// the hit was dropped entirely and a fight against a blocking enemy under-reported everyone. Then repeats against
    /// partial block, where the swing is split between block and HP, to check the two halves are summed rather than
    /// one of them standing in for the hit.
    /// </summary>
    private static async Task<bool> BlockScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        int hpBefore = enemy.CurrentHp;

        // 50 block against a 9-damage swing (6, plus 3 from a teammate's Strength): nothing reaches HP.
        await CreatureCmd.GainBlock(enemy, 50m, DamageProps.nonCardUnpowered, null);
        await PowerCmd.Apply<StrengthPower>(ctx, dealer, 3m, applier2, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        bool absorbed = Report("Block (fully absorbed)",
            Expect("aDPS", l.DealtWith(you, NoCard), 9m),
            Expect("recv <-2", l.ReceivedFrom(you, "Strength", 2uL), 3m),
            Expect("given 2->you", l.GivenTo(2uL, "Strength", you), 3m),
            Expect("enemy lost no HP", enemy.CurrentHp, hpBefore));

        // Leave exactly 4 block against the same 9-damage swing: 4 absorbed, 5 through to HP, and the ledger must add
        // the whole 9 again rather than only the blocked or only the unblocked half.
        await HarnessLoseBlock(ctx, enemy, enemy.Block - 4m, null);
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        bool split = Report("Block (partly absorbed)",
            Expect("aDPS", l.DealtWith(you, NoCard), 18m),
            Expect("recv <-2", l.ReceivedFrom(you, "Strength", 2uL), 6m),
            Expect("enemy lost the unblocked 5", enemy.CurrentHp, hpBefore - 5));

        return absorbed && split;
    }

    /// <summary>
    /// The Blocked meter counts block that stopped something, not block that was gained, and spends it oldest-first.
    ///
    /// Two 5-block gains from different sources, then a 4-damage hit: only the first source is credited, and only for
    /// the 4 that actually landed. The other 6 is overblock - block nobody swung at - and must never appear, which is
    /// the whole reason the meter waits for a hit before it moves at all.
    /// </summary>
    private static async Task<bool> BlockSpentScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await Shield(dealer, 5m, you, "Block Potion");
        await Shield(dealer, 5m, you, "Second Wind");

        CombatLedger l = CombatLedger.Current;
        bool untouched = Report("Block (nothing spent yet)",
            Expect("nothing booked for standing block", l.RBlockOf(you), 0m));

        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);

        bool spent = Report("Block spent oldest-first",
            Expect("the first gain covers it", l.BlockedWith(you, "Block Potion"), 4m),
            Expect("the later gain is untouched", l.BlockedWith(you, "Second Wind"), 0m),
            Expect("only what landed counts", l.RBlockOf(you), 4m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return untouched && spent;
    }

    /// <summary>
    /// Block from a power names itself. This is the one naming path nothing else reaches: a card arrives carrying its
    /// own CardModel and a potion is announced by the potion tracker, but a relic or power grants block from a hook the
    /// game keeps no record of, so the only thing that can say what granted it is the call stack at the synchronous
    /// entry to CreatureCmd.GainBlock. Plating is applied to the dealer and its own end-of-turn hook driven directly -
    /// which puts the same frame on the stack a real turn would, since a state machine's MoveNext is the caller either
    /// way. The expected name is read off the live power and matched against what the meter recovered from the model
    /// database, so this also pins the assumption that a model's prototype carries the same title as the run's copy.
    /// </summary>
    private static async Task<bool> BlockFromPowerScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<PlatingPower>(ctx, dealer, 6m, dealer, null);
        PlatingPower? plating = dealer.GetPower<PlatingPower>();
        if (plating == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Block from a power': FAIL (Plating did not apply)");
            return false;
        }

        string expected = plating.Title.GetFormattedText();
        await plating.BeforeSideTurnEndEarly(ctx, CombatSide.Player, new[] { dealer });
        await HarnessDamage(ctx, new[] { dealer }, 6m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Block from a power",
            Expect("named after the power", l.BlockedWith(you, expected), 6m),
            Expect("nothing left unnamed", l.BlockedWith(you, "(none)"), 0m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));
    }

    /// <summary>
    /// An orb's passive names itself when it fires the way it usually does: off the end of the turn, which is the one
    /// route into a passive the game pushes nothing for. Glass is the orb to check, since its passive is damage - it
    /// hits every enemy with the player as dealer and no card, so with nothing on the executing-model stack the whole
    /// hit lands under "(none)".
    ///
    /// A mutable Glass is given the dealer's player as owner and its own end-of-turn hook driven directly, which is
    /// the same call chain CombatManager walks: BeforeTurnEndOrbTrigger, then TriggerPassive on itself. The expected
    /// name is read off the orb, so this pins whatever the game calls it rather than a guess.
    /// </summary>
    private static async Task<bool> OrbPassiveScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var glass = (GlassOrb)ModelDb.Orb<GlassOrb>().MutableClone();
        glass.Owner = dealer.Player!;
        string expected = glass.Title.GetFormattedText();
        decimal passive = glass.PassiveVal;

        GD.Print($"[RdpsMeter] Self-test: glass orb title = \"{expected}\", passive = {passive}");
        await glass.BeforeTurnEndOrbTrigger(ctx);

        CombatLedger l = CombatLedger.Current;
        return Report("Orb passive at end of turn",
            Expect("the orb's passive is worth something", passive, 4m),
            Expect("named after the orb", l.DealtWith(you, expected), passive),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Damage a drawn card triggers belongs to the effect that dealt it, even when a potion caused the draw. Speedster
    /// hits every enemy on each card drawn, so a potion that draws (Cure All, Clarity, Swift Potion, Glowwater Potion,
    /// Bottled Potential, Snecko Oil) has its own naming window open while Speedster's hook runs inside it - two names
    /// available for one hit, and only the inner one dealt it.
    ///
    /// A relic that draws (Iron Club) never had this problem: no potion window is open, so the effect name was the only
    /// candidate. That is exactly why the potion case is the one worth a scenario - and why the assertion that matters
    /// is the negative one, that the potion took none of it.
    ///
    /// Driven through the real CardPileCmd.Draw rather than by calling Speedster's hook directly, because the push this
    /// depends on is the game's: Hook.AfterCardDrawn puts each listening model on the choice context around its own
    /// call. Imitating that push here would test the harness's idea of it instead of the game's.
    /// </summary>
    private static async Task<bool> SpeedsterPotionScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<SpeedsterPower>(ctx, dealer, 5m, dealer, null);
        SpeedsterPower? speedster = dealer.GetPower<SpeedsterPower>();
        if (speedster == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Speedster under a potion': FAIL (Speedster did not apply)");
            return false;
        }

        string effect = speedster.Title.GetFormattedText();
        string potion = ModelDb.Potion<CureAll>().Title.GetFormattedText();
        decimal hit = speedster.Amount;
        GD.Print($"[RdpsMeter] Self-test: \"{effect}\" for {hit} drawn under \"{potion}\"");

        try
        {
            // The window PotionModel.OnUseWrapper opens in real play, opened by hand around the draw the potion does.
            PotionSource.Begin(you, potion);
            try
            {
                await CardPileCmd.Draw(ctx, 1m, dealer.Player!);
            }
            finally
            {
                PotionSource.End(you);
            }
        }
        finally
        {
            // Removed even if the draw threw: Speedster left standing would deal a stray hit on any later card draw.
            await PowerCmd.Remove<SpeedsterPower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Speedster triggered by a potion's card draw",
            Expect("Speedster hits for what it says", hit, 5m),
            Expect("named after Speedster", l.DealtWith(you, effect), hit),
            Expect("not after the potion that drew", l.DealtWith(you, potion), 0m),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Sleight of Flesh names itself. It hits an enemy every time you land a debuff on them, out of
    /// AfterPowerAmountChanged - a hook whose dispatcher pushes nothing onto the game's model stack, so the hit arrived
    /// with a player dealer, no card, and nothing to name it, and the whole thing read "(none)".
    ///
    /// The debuff is applied by the dealer themselves, because that is the power's own condition (applier == owner). A
    /// real card would be on the model stack at that moment in play, which is exactly why this cannot be recovered from
    /// LastInvolvedModel: a CardModel is not one of the three kinds EffectSource reads, so the stack's top is useless
    /// here even when it is occupied.
    ///
    /// Removed afterwards without fail - left standing, it would add a stray hit to every later scenario that applies a
    /// debuff, which is most of them.
    /// </summary>
    private static async Task<bool> SleightOfFleshScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<SleightOfFleshPower>(ctx, dealer, 9m, dealer, null);
        SleightOfFleshPower? sleight = dealer.GetPower<SleightOfFleshPower>();
        if (sleight == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Sleight of Flesh': FAIL (it did not apply)");
            return false;
        }

        string expected = sleight.Title.GetFormattedText();
        decimal hit = sleight.Amount;
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} on landing a debuff");

        try
        {
            // A real debuff, applied by the dealer to the enemy: the power checks all three of those.
            await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, dealer, null);
        }
        finally
        {
            await PowerCmd.Remove<SleightOfFleshPower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Sleight of Flesh (damage on landing a debuff)",
            Expect("it hits for what it says", hit, 9m),
            Expect("named after the power", l.DealtWith(you, expected), hit),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// A relic in the same position names itself too, which the powers above do not prove: a relic's Owner is the Player
    /// where a power's is that player's Creature, so it needs a patch of its own and could be broken while every power
    /// works. Parrying Shield is the one of the three that the harness can actually trigger - Screaming Flagon wants an
    /// empty hand and Stone Calendar a particular turn number, neither of which a scenario can arrange cheaply.
    ///
    /// Block is granted first because that is the relic's condition (it fires only if you end the turn still holding
    /// enough), and the clone is never added to the player's relics, so it takes no further hooks.
    /// </summary>
    private static async Task<bool> UnpushedRelicScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var shield = (ParryingShield)ModelDb.Relic<ParryingShield>().MutableClone();
        shield.Owner = dealer.Player!;
        string expected = shield.Title.GetFormattedText();
        decimal hit = shield.DynamicVars.Damage.BaseValue;
        decimal needed = shield.DynamicVars.Block.BaseValue;

        await CreatureCmd.GainBlock(dealer, needed, DamageProps.nonCardUnpowered, null);
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} behind {needed} block (dealer has {dealer.Block})");
        await shield.AfterSideTurnEnd(ctx, CombatSide.Player, new[] { dealer });

        CombatLedger l = CombatLedger.Current;
        return Report("Parrying Shield (a relic on an unpushed hook)",
            Expect("the relic hits for what it says", hit, 6m),
            Expect("named after the relic", l.DealtWith(you, expected), hit),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Thunder names itself, not the orb that set it off. Worth its own scenario because the orb is the plausible wrong
    /// answer and the code invites it: OrbCmd.Evoke does push the evoked orb onto the model stack, so it reads as though
    /// an evoke-triggered hook runs inside that push. It does not - the pop is the line before the hook is dispatched -
    /// which is why Thunder was anonymous rather than misnamed, and why it belongs in the plain list of unpushed hooks.
    ///
    /// A Lightning orb is what the power checks for, so it gets one, owned by the dealer; the clone is never queued, so
    /// it is only ever the argument to this hook and evokes nothing of its own.
    /// </summary>
    private static async Task<bool> ThunderScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<ThunderPower>(ctx, dealer, 7m, dealer, null);
        ThunderPower? thunder = dealer.GetPower<ThunderPower>();
        if (thunder == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Thunder': FAIL (it did not apply)");
            return false;
        }

        var lightning = (LightningOrb)ModelDb.Orb<LightningOrb>().MutableClone();
        lightning.Owner = dealer.Player!;

        string expected = thunder.Title.GetFormattedText();
        string orbName = lightning.Title.GetFormattedText();
        decimal hit = thunder.Amount;
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} off an evoked \"{orbName}\"");

        try
        {
            await thunder.AfterOrbEvoked(ctx, lightning, new[] { enemy });
        }
        finally
        {
            await PowerCmd.Remove<ThunderPower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Thunder (damage when a Lightning orb is evoked)",
            Expect("it hits for what it says", hit, 7m),
            Expect("named after the power", l.DealtWith(you, expected), hit),
            Expect("not after the orb that set it off", l.DealtWith(you, orbName), 0m),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Black Hole names itself, and it is the one entry in the unpushed list that is not there for the usual reason.
    /// Every other member deals out of a hook whose Hook.cs dispatcher never calls PushModel. Black Hole's other route,
    /// AfterCardPlayed, *is* pushed - faithfully - and its damage still arrived anonymous, because the power hands
    /// CreatureCmd.Damage a brand-new BlockingPlayerChoiceContext rather than the one it was passed. A fresh context has
    /// an empty model stack, so what the game pushed onto the real one is unreachable.
    ///
    /// That is why the check below is not merely "it has a name": the interesting failure is a silent one, where a
    /// reader concludes the pushing hook must already be fine and drops the entry. If this scenario ever fails while
    /// the others pass, suspect the entry was removed as redundant.
    ///
    /// AfterStarsGained is the route driven here because it takes two plain arguments. AfterCardPlayed wants a CardPlay
    /// with stars spent and IsLastInSeries set, which a scenario cannot assemble cheaply - and it proves nothing extra,
    /// since both routes funnel into the same private helper and are named by the same prefix.
    /// </summary>
    private static async Task<bool> BlackHoleScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<BlackHolePower>(ctx, dealer, 4m, dealer, null);
        BlackHolePower? blackHole = dealer.GetPower<BlackHolePower>();
        if (blackHole == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Black Hole': FAIL (it did not apply)");
            return false;
        }

        string expected = blackHole.Title.GetFormattedText();
        decimal hit = blackHole.Amount;
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} on gaining a star");

        try
        {
            await blackHole.AfterStarsGained(1, dealer.Player!);
        }
        finally
        {
            await PowerCmd.Remove<BlackHolePower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Black Hole (damage through a freshly built choice context)",
            Expect("it hits for what it says", hit, 4m),
            Expect("named after the power", l.DealtWith(you, expected), hit),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

#if STS2_0_113
    /// <summary>
    /// Explosive Arrows names itself. It blasts every enemy when one of its owner's arrows lands, out of
    /// AfterArrowImpaled - a hook that pushes nothing - so on the harness's empty context the hit would read "(none)",
    /// and inside a real card play it would read as the card that shot the arrow. The arrow is a bare slot owned by the
    /// dealer on an Impaled instance that is never applied: the power only asks whose the first arrow is.
    /// </summary>
    private static async Task<bool> ExplosiveArrowsScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<ExplosiveArrowsPower>(ctx, dealer, 5m, dealer, null);
        ExplosiveArrowsPower? explosive = dealer.GetPower<ExplosiveArrowsPower>();
        if (explosive == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Explosive Arrows': FAIL (it did not apply)");
            return false;
        }

        var impaled = (ImpaledPower)ModelDb.Power<ImpaledPower>().ToMutable();
        var arrow = new MegaCrit.Sts2.Core.Entities.FoolArrows.ArrowSlot(dealer.Player!);
        impaled.AddArrow(arrow);

        string expected = explosive.Title.GetFormattedText();
        decimal hit = explosive.Amount;
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} on an arrow landing");

        try
        {
            await explosive.AfterArrowImpaled(impaled, arrow, ctx, null);
        }
        finally
        {
            await PowerCmd.Remove<ExplosiveArrowsPower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Explosive Arrows (damage when an arrow lands)",
            Expect("it hits for what it says", hit, 5m),
            Expect("named after the power", l.DealtWith(you, expected), hit),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Obsidian Vice names itself: a relic on BeforeSideTurnEnd, the same unpushed hook as Stone Calendar, hitting a
    /// random enemy (the harness has one) for its damage times the cards left in hand. Draws a couple first if the hand
    /// happens to be empty, since the relic does nothing then.
    /// </summary>
    private static async Task<bool> ObsidianViceScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        if (PileType.Hand.GetPile(dealer.Player!).Cards.Count == 0)
        {
            await CardPileCmd.Draw(ctx, 2m, dealer.Player!);
        }

        var vice = (ObsidianVice)ModelDb.Relic<ObsidianVice>().MutableClone();
        vice.Owner = dealer.Player!;
        string expected = vice.Title.GetFormattedText();
        int held = PileType.Hand.GetPile(dealer.Player!).Cards.Count;
        decimal hit = vice.DynamicVars.Damage.BaseValue * held;
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {hit} with {held} card(s) in hand");

        await vice.BeforeSideTurnEnd(ctx, CombatSide.Player, new[] { dealer });

        CombatLedger l = CombatLedger.Current;
        return Report("Obsidian Vice (a relic on an unpushed hook)",
            Expect("there was a hand to count", held > 0 ? 1m : 0m, 1m),
            Expect("named after the relic", l.DealtWith(you, expected), hit),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Covering Fire hands every teammate block each time its owner shoots, which is Beacon of Hope's shape exactly:
    /// card-less block given away, so the giver has to be carried by ForeignBlockGrant. That mechanism, followed through
    /// to a spend, is BeaconOfHopeScenario's; what this pins is that the real hook is patched and leaves the stack
    /// balanced. The harness combat has no teammate, so nothing is actually granted.
    /// </summary>
    private static async Task<bool> CoveringFireScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<CoveringFirePower>(ctx, dealer, 3m, dealer, null);
        CoveringFirePower? cover = dealer.GetPower<CoveringFirePower>();
        if (cover == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Covering Fire': FAIL (it did not apply)");
            return false;
        }

        MethodInfo hook = AccessTools.DeclaredMethod(typeof(CoveringFirePower), nameof(CoveringFirePower.AfterArrowShot));
        bool patched = Harmony.GetPatchInfo(hook)?.Prefixes.Any(p => p.owner == Mod.HarmonyId) == true;

        bool clearBefore = ForeignBlockGrant.Current == null;
        try
        {
            await cover.AfterArrowShot(dealer.Player!, null, ctx, CardOwnedBy<StrikeIronclad>(dealer));
        }
        finally
        {
            await PowerCmd.Remove<CoveringFirePower>(dealer);
        }

        bool clearAfter = ForeignBlockGrant.Current == null;

        return Report("Covering Fire (block given to teammates on a shot)",
            Expect("the hook carries the giver", patched ? 1m : 0m, 1m),
            Expect("the stack starts clean", clearBefore ? 1m : 0m, 1m),
            Expect("and the real hook leaves it clean", clearAfter ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Violent Chord names itself. It was reported reading "(none)" on 0.1.34, and the cause was not Violent Chord at all:
    /// AfterCardPlayed's dispatcher pushes the power faithfully, but 0.113.0 moved the core Damage overload and the patch
    /// that reads that push stopped binding. So this drives the real Hook.AfterCardPlayed - push and all - rather than
    /// the power's own method, which is the only way to prove the name comes from where it should. The play is entered
    /// in the combat history first, because the power fires on the first Wah card of the turn and asks the history.
    /// </summary>
    private static async Task<bool> ViolentChordScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        ICombatState combat = enemy.CombatState!;

        await PowerCmd.Apply<ViolentChordPower>(ctx, dealer, 9m, dealer, null);
        ViolentChordPower? chord = dealer.GetPower<ViolentChordPower>();
        if (chord == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Violent Chord': FAIL (it did not apply)");
            return false;
        }

        string expected = chord.Title.GetFormattedText();
        CardModel wah = CardOwnedBy<WahHammer>(dealer);
        CardPlay play = Play(wah, dealer.Player!, enemy);
        CombatManager.Instance.History.CardPlayStarted(combat, play);
        GD.Print($"[RdpsMeter] Self-test: \"{expected}\" for {chord.Amount} after a first Wah card");

        try
        {
            await Hook.AfterCardPlayed(combat, ctx, play);
        }
        finally
        {
            await PowerCmd.Remove<ViolentChordPower>(dealer);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Violent Chord (damage on a pushed hook)",
            Expect("named after the power", l.DealtWith(you, expected), 9m),
            Expect("not after the card that set it off", l.DealtWith(you, wah.TitleLocString.GetFormattedText()), 0m),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }

    /// <summary>
    /// Bottled Song, thrown at a teammate, puts three free melody cards in *their* hand - a card you were given, like
    /// Largesse's, except the giver is throwing a potion rather than playing a card. The generating hook names the
    /// thrower as creator, and the gift used to be dropped because the thrower was not mid-play. The potion window is
    /// opened by hand, as PotionSourcePatches opens it around OnUse. The control is the same generation with no potion
    /// and no play standing: a creator with nothing to name the gift after is still not credited.
    /// </summary>
    private static async Task<bool> BottledSongScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        ICombatState combat = enemy.CombatState!;
        string potion = ModelDb.Potion<BottledSong>().Title.GetFormattedText();

        CardModel gifted = CardOwnedBy<StrikeFool>(dealer);
        PotionSource.Begin(2uL, potion);
        try
        {
            await Hook.AfterCardGeneratedForCombat(combat, gifted, applier2.Player!);
        }
        finally
        {
            PotionSource.End(2uL);
        }

        CardModel unexplained = CardOwnedBy<StrikeFool>(dealer);
        await Hook.AfterCardGeneratedForCombat(combat, unexplained, applier2.Player!);

        await HarnessDamage(ctx, new[] { enemy }, 4m, DamageProps.card, dealer, gifted, Play(gifted, dealer.Player!, enemy));
        await HarnessDamage(
            ctx, new[] { enemy }, 4m, DamageProps.card, dealer, unexplained, Play(unexplained, dealer.Player!, enemy));

        CombatLedger l = CombatLedger.Current;
        return Report("Bottled Song (cards a thrown potion gave a teammate)",
            Expect("you aDPS", l.DealtWith(you, gifted.TitleLocString.GetFormattedText()), 8m),
            Expect("given 2->you", l.GivenTo(2uL, potion, you), 4m),
            Expect("recv <-2", l.ReceivedFrom(you, potion, 2uL), 4m));
    }

    /// <summary>
    /// A spill is divided the way the hit it copies was. Rain Shot and Omnislice hit every other enemy for their first
    /// hit's damage, with only the cap stage run - no modifiers, so nothing for the counterfactual to remove. The shipped
    /// attribution skipped such calls entirely, so the spill was missing from the meter, not merely misattributed.
    ///
    /// A teammate's Vulnerable makes a 4 into a 6 - a third of it theirs - and the spill copies that 6 onto the enemy
    /// (the harness has only the one) with the cap stage alone, where Vulnerable does not apply again. The spill must
    /// arrive at 6, not 9, and split 4 / 2. Then a spill from a play with no first hit on record: still the dealer's
    /// damage, and nobody else's.
    /// </summary>
    private static async Task<bool> SpillScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<VulnerablePower>(ctx, enemy, 2m, applier2, null);

        CardModel rain = CardOwnedBy<RainShot>(dealer);
        CardPlay play = Play(rain, dealer.Player!, enemy);
        await HarnessDamage(ctx, new[] { enemy }, 4m, DamageProps.card, dealer, rain, play);
        await CreatureCmd.Damage(ctx, new[] { enemy }, 6m, ValueProp.Move, dealer, rain, play, ModifyDamageHookType.Cap);

        CardModel lone = CardOwnedBy<Omnislice>(dealer);
        await CreatureCmd.Damage(
            ctx, new[] { enemy }, 3m, ValueProp.Move, dealer, lone, Play(lone, dealer.Player!, enemy), ModifyDamageHookType.Cap);

        string rainName = rain.TitleLocString.GetFormattedText();
        CombatLedger l = CombatLedger.Current;
        return Report("Rain Shot spill (inherits the first hit's split)",
            Expect("both hits on the meter", l.DealtWith(you, rainName), 12m),
            Expect("given 2->you, a third of each", l.GivenTo(2uL, "Vulnerable", you), 4m),
            Expect("recv <-2", l.ReceivedFrom(you, "Vulnerable", 2uL), 4m),
            Expect("an unpaired spill is still counted", l.DealtWith(you, lone.TitleLocString.GetFormattedText()), 3m));
    }

    /// <summary>
    /// Wuppy, the event relic's pet, takes attacks aimed at its owner *before* their block - 0.113.0's new pre-block
    /// redirect, one step ahead of where Osty stands - and that belongs on the Blocked meter for Osty's reasons.
    /// Summoned the way the relic does it. Four phases:
    ///
    ///  - an unpowered hit is not an attack, so it is not diverted and the meter does not move;
    ///  - an attack with block up: Wuppy takes it all and the block is left standing - which is the whole difference
    ///    from Osty, and why this needs a patch of its own;
    ///  - an attack bigger than Wuppy has left: only the HP it had counts, and the excess goes on into the block;
    ///  - with Wuppy dead, an attack reaches the player as if it had never been there.
    /// </summary>
    private static async Task<bool> WuppyScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CombatLedger l = CombatLedger.Current;

        // An Osty left alive by the scenarios before would catch whatever gets past block, and the HP checks below
        // assume nothing does. Straight to zero, as OstyReviveScenario does, so nothing is spent or booked.
        if (dealer.Player!.Osty is { IsAlive: true } osty)
        {
            DrainHp(osty);
        }

        MonsterModel monster = ModelDb.Monster<MegaCrit.Sts2.Core.Models.Monsters.Wuppy>().ToMutable();
        Creature wuppy = dealer.CombatState!.CreateCreature(monster, dealer.Side, null);
        await PowerCmd.Apply<WuppysLoyaltyPower>(ctx, wuppy, 1m, null, null);
        await CreatureCmd.SetMaxHp(wuppy, 10m);
        await CreatureCmd.SetCurrentHp(wuppy, 10m);
        await PlayerCmd.AddPet(wuppy, dealer.Player!);
        string expected = wuppy.Monster!.Title.GetFormattedText();
        GD.Print($"[RdpsMeter] Self-test: Wuppy row will be named '{expected}'");

        await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.nonCardUnpowered, enemy, null, null);
        decimal creditedForUnpowered = l.BlockedWith(you, expected);
        int wuppyAfterUnpowered = wuppy.CurrentHp;

        await CreatureCmd.GainBlock(dealer, 5m, DamageProps.nonCardUnpowered, null);
        int hpBefore = dealer.CurrentHp;
        await HarnessDamage(ctx, new[] { dealer }, 6m, DamageProps.card, enemy, null, null);
        decimal creditedForAbsorbed = l.BlockedWith(you, expected);
        int wuppyAfterAbsorbed = wuppy.CurrentHp;
        decimal blockAfterAbsorbed = dealer.Block;

        // 4 HP left on Wuppy, 5 block behind it: 4 to Wuppy, 5 into block, 1 to HP.
        await HarnessDamage(ctx, new[] { dealer }, 10m, DamageProps.card, enemy, null, null);
        decimal creditedAfterOverrun = l.BlockedWith(you, expected);
        int hpAfterOverrun = dealer.CurrentHp;

        await HarnessDamage(ctx, new[] { dealer }, 2m, DamageProps.card, enemy, null, null);
        decimal creditedAfterDeath = l.BlockedWith(you, expected);
        int hpAfterDeath = dealer.CurrentHp;

        return Report("Wuppy absorbing damage before block (Blocked meter)",
            Expect("an unpowered hit is not diverted", creditedForUnpowered, 0m),
            Expect("so Wuppy is untouched by it", wuppyAfterUnpowered, 10m),
            Expect("an attack is credited to Wuppy", creditedForAbsorbed, 6m),
            Expect("Wuppy is what lost the HP", wuppyAfterAbsorbed, 4m),
            Expect("ahead of the block, which still stands", blockAfterAbsorbed, 5m),
            Expect("only the HP Wuppy had counts", creditedAfterOverrun, 10m),
            Expect("the rest goes through block to HP", hpAfterOverrun, hpBefore - 1),
            Expect("a dead Wuppy diverts nothing", creditedAfterDeath, 10m),
            Expect("so the player takes it", hpAfterDeath, hpAfterOverrun - 2),
            Expect("and none of it lands as damage dealt", l.DealtWith(you, expected), 0m));
    }
#endif

    /// <summary>
    /// Tungsten Rod takes 1 off every HP loss of its owner's, after block, and that point is mitigation the way block is.
    /// Booked under the relic's own name, only for HP the rod really saved: a fully blocked hit leaves it nothing to
    /// take, and a player's own self-harm is not damage that was coming for them.
    /// </summary>
    private static async Task<bool> TungstenRodScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CombatLedger l = CombatLedger.Current;

        // A living Osty would take what gets past block, and the rod does not act on the pet.
        if (dealer.Player!.Osty is { IsAlive: true } osty)
        {
            DrainHp(osty);
        }

        var rod = (TungstenRod)ModelDb.Relic<TungstenRod>().MutableClone();
        dealer.Player!.AddRelicInternal(rod, -1, silent: true);
        try
        {
            string name = rod.Title.GetFormattedText();
            GD.Print($"[RdpsMeter] Self-test: Tungsten Rod row will be named '{name}'");

            int hp0 = dealer.CurrentHp;
            await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.monsterMove, enemy, null, null);
            int hp1 = dealer.CurrentHp;
            decimal afterHit = l.BlockedWith(you, name);

            await CreatureCmd.GainBlock(dealer, 5m, DamageProps.nonCardUnpowered, null);
            await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.monsterMove, enemy, null, null);
            decimal afterBlocked = l.BlockedWith(you, name);

            await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.nonCardUnpowered, dealer, null, null);
            decimal afterSelf = l.BlockedWith(you, name);

            // A preview runs the same HP-loss hooks with no hit behind it. 0.115.0's Poison preview is the dangerous
            // shape: the poisoned player as target and no dealer, which passes every filter the relief postfix has.
            decimal afterPreview = afterSelf;
#if STS2_0_114
            CreatureCmd.GetDamageResultsPreview(dealer.Player!.RunState, dealer.CombatState, dealer, 5m,
                ValueProp.Unblockable | ValueProp.Unpowered, null, null
#if STS2_0_115
                , DamagePreviewTiming.Poison
#endif
            );
            afterPreview = l.BlockedWith(you, name);
#endif

            // Another mod forecasting the enemy's turn asks the HP-loss hook directly, with no hit behind it - and asks
            // again whenever a card is played. Booking those is how the rod's row grew while hitting monsters.
            for (int i = 0; i < 3; i++)
            {
                Hook.ModifyHpLost(dealer.Player!.RunState, dealer.CombatState, dealer, 5m, DamageProps.monsterMove, enemy, null,
#if STS2_0_115
                    DamagePreviewTiming.Immediate,
#endif
                    HpLossHookPhase.All, out _);
            }

            decimal afterForecast = l.BlockedWith(you, name);

            return Report("Tungsten Rod (Blocked meter)",
                Expect("the rod took 1 off the hit", hp0 - hp1, 4),
                Expect("and that 1 is booked", afterHit, 1m),
                Expect("a fully blocked hit saves nothing more", afterBlocked, 1m),
                Expect("self-harm is not counted", afterSelf, 1m),
                Expect("a damage preview books nothing", afterPreview, 1m),
                Expect("nor does another mod's forecast", afterForecast, 1m),
                Expect("none of it is damage dealt", l.DealtWith(you, name), 0m));
        }
        finally
        {
            dealer.Player!.RemoveRelicInternal(rod, silent: true);
        }
    }

    /// <summary>
    /// A teammate's Buffer on the dealer swallows an enemy hit whole, in the HP-loss stage after block. It is the
    /// teammate's mitigation: on the dealer's Blocked meter, given by the teammate, and off the dealer's own bar.
    /// </summary>
    private static async Task<bool> BufferScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        if (dealer.Player!.Osty is { IsAlive: true } osty)
        {
            DrainHp(osty);
        }

        await PowerCmd.Apply<BufferPower>(ctx, dealer, 1m, applier2, null);
        try
        {
            string name = AttributionEngine.EffectName(dealer.GetPower<BufferPower>()!);
            int hpBefore = dealer.CurrentHp;
            await HarnessDamage(ctx, new[] { dealer }, 6m, DamageProps.monsterMove, enemy, null, null);

            CombatLedger l = CombatLedger.Current;
            GD.Print($"[RdpsMeter] Self-test: Buffer row key '{name}', booked {l.BlockedWith(you, name)}");
            return Report("Buffer (teammate's, Blocked meter)",
                Expect("the hit cost no HP", dealer.CurrentHp, hpBefore),
                Expect("on the dealer's Blocked meter", l.BlockedWith(you, name), 6m),
                Expect("given by the teammate", l.BlockGivenTo(2uL, name, you), 6m),
                Expect("the teammate's bar", l.RBlockOf(2uL), 6m),
                Expect("not the dealer's", l.RBlockOf(you), 0m));
        }
        finally
        {
            if (dealer.GetPower<BufferPower>() != null)
            {
                await PowerCmd.Remove<BufferPower>(dealer);
            }
        }
    }

    /// <summary>
    /// Intangible caps a hit at 1 in the damage pipeline's Cap stage, before block - a modifier, so the debuff replay
    /// credits it. Its HP-loss arm then sees 1 and changes nothing, so the 9 is booked exactly once.
    /// </summary>
    private static async Task<bool> IntangibleScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        if (dealer.Player!.Osty is { IsAlive: true } osty)
        {
            DrainHp(osty);
        }

        await PowerCmd.Apply<IntangiblePower>(ctx, dealer, 1m, dealer, null);
        try
        {
            string name = AttributionEngine.EffectName(dealer.GetPower<IntangiblePower>()!);
            int hpBefore = dealer.CurrentHp;
            await HarnessDamage(ctx, new[] { dealer }, 10m, DamageProps.monsterMove, enemy, null, null);

            CombatLedger l = CombatLedger.Current;
            GD.Print($"[RdpsMeter] Self-test: Intangible row key '{name}', booked {l.BlockedWith(you, name)}");
            return Report("Intangible (Blocked meter)",
                Expect("the hit cost 1 HP", hpBefore - dealer.CurrentHp, 1),
                Expect("the other 9 are booked", l.BlockedWith(you, name), 9m),
                Expect("and only once", l.RBlockOf(you), 9m));
        }
        finally
        {
            if (dealer.GetPower<IntangiblePower>() != null)
            {
                await PowerCmd.Remove<IntangiblePower>(dealer);
            }
        }
    }

#if STS2_0_113
    /// <summary>
    /// Dingy Dagger has no plain DINGY_DAGGER.title key in any language - its Title picks .title.dingy/.fine/.pristine
    /// by upgrade tier - and reading the missing key threw from the damage prefix, so the card's play hung (and in co-op
    /// desynced). Played through its real OnPlay, upgraded into the "fine" tier, it must deal its damage and book it
    /// under the tier's name as the game's own table spells it.
    /// </summary>
    private static async Task<bool> DingyDaggerScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var card = (DingyDagger)ModelDb.Card<DingyDagger>().ToMutable();
        card.Owner = dealer.Player!;
        for (int i = 0; i < DingyDagger.fineUpgradeLevel + 1; i++)
        {
            card.UpgradeInternal();
            card.FinalizeUpgradeInternal();
        }

        string expected = new MegaCrit.Sts2.Core.Localization.LocString("cards", "DINGY_DAGGER.title.fine").GetFormattedText();
        decimal damage = Math.Truncate(card.DynamicVars.Damage.BaseValue);
        GD.Print($"[RdpsMeter] Self-test: Dingy Dagger at +{card.CurrentUpgradeLevel} titled '{card.Title}', row '{CardNames.Of(card)}', {damage} damage");

        var cardPlay = new CardPlay
        {
            Card = card,
            Player = dealer.Player!,
            Target = enemy,
            ResultPile = PileType.Discard,
            Resources = default,
            IsAutoPlay = false,
            PlayIndex = 0,
            PlayCount = 1,
        };
        int hpBefore = enemy.CurrentHp;
        await (Task)AccessTools.Method(typeof(DingyDagger), "OnPlay").Invoke(card, new object[] { ctx, cardPlay })!;

        CombatLedger l = CombatLedger.Current;
        return Report("Dingy Dagger (title without a plain .title key)",
            Expect("the dagger hit", hpBefore - enemy.CurrentHp, (int)damage),
            Expect("booked under the tier's name", l.DealtWith(you, expected), damage),
            Expect("nothing left unnamed", l.DealtWith(you, NoCard), 0m));
    }
#endif

    /// <summary>
    /// Beacon of Hope's block belongs to the player who gave it away, not the one wearing it. It sits on one player and
    /// hands half of every block they gain to each teammate, arriving at the block funnel with no card - so the name came
    /// off the call stack, which yields a prototype and therefore no owner, and the credit fell to the wearer. Every other
    /// card-less source grants to its own owner or is a potion whose thrower is known, which is why that fallback held up
    /// until this card.
    ///
    /// Two halves, because the fix is in two places. The first drives a foreign grant the way
    /// <see cref="Patches.ForeignBlockPatches"/> does and follows it all the way through to a spend, which is where block
    /// is actually booked: the 8 must land on the teammate who gave it and none of it on the wearer. Only a real spend
    /// proves it, since block gained is never booked on its own.
    ///
    /// The second calls the real hook on a real Beacon, which is what verifies the patch rather than the mechanism: it
    /// grants to nobody here (the harness combat has one player, and its fake teammates were never added to it), but the
    /// prefix and the Task-wrapping pop still run, and leaving that stack unbalanced would put a giver's name on the next
    /// player's block. Balance is the assertion a solo harness can make about it honestly.
    /// </summary>
    private static async Task<bool> BeaconOfHopeScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<BeaconOfHopePower>(ctx, dealer, 1m, dealer, null);
        BeaconOfHopePower? beacon = dealer.GetPower<BeaconOfHopePower>();
        if (beacon == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Beacon of Hope': FAIL (it did not apply)");
            return false;
        }

        string expected = beacon.Title.GetFormattedText();

        // A teammate's Beacon putting 8 block on you, as the patch records it: their name, their NetId, your block.
        ForeignBlockGrant.Push(expected, 2uL);
        try
        {
            await CreatureCmd.GainBlock(dealer, 8m, DamageProps.nonCardUnpowered, null);
        }
        finally
        {
            ForeignBlockGrant.Pop();
        }

        decimal worn = dealer.Block;
        await HarnessDamage(ctx, new[] { dealer }, worn, DamageProps.card, enemy, null, null);

        // Now the real hook, patch and all. Balanced afterwards is the point; it has no teammate to give to.
        bool clearBefore = ForeignBlockGrant.Current == null;
        await beacon.AfterBlockGained(dealer, 8m, DamageProps.nonCardUnpowered, null);
        bool clearAfter = ForeignBlockGrant.Current == null;
        await PowerCmd.Remove<BeaconOfHopePower>(dealer);

        // Which player the block belongs to is RBlockOf - the Blocked meter's own bar. BlockedWith is the *wearer's*
        // breakdown of what stopped the hit, so it naming Beacon is correct in either world and says nothing about
        // ownership; getting those two the wrong way round is what made the first version of this scenario fail.
        CombatLedger l = CombatLedger.Current;
        return Report("Beacon of Hope (block given to a teammate)",
            Expect("the teammate's grant is what got worn", worn, 8m),
            Expect("the giver's meter is what moves", l.RBlockOf(2uL), 8m),
            Expect("and the wearer's does not", l.RBlockOf(you), 0m),
            Expect("recorded as given 2->you", l.BlockGivenTo(2uL, expected, you), 8m),
            Expect("the wearer's breakdown still names it", l.BlockedWith(you, expected), 8m),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("the stack starts clean", clearBefore ? 1m : 0m, 1m),
            Expect("and the real hook leaves it clean", clearAfter ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Frost's block belongs to the orb's owner, and with Hibernate up that includes the copy it puts on every teammate.
    /// The gift is the same mechanism as Beacon of Hope's, which <see cref="BeaconOfHopeScenario"/> follows through to a
    /// spend; what this pins is that <see cref="Patches.FrostPassivePatch"/> and <see cref="Patches.FrostEvokePatch"/>
    /// fire on a real orb, keep the owner's own block named after the orb and credited to the owner, and leave the stack
    /// balanced. The harness has no teammate in the combat, so the copy itself is not granted here.
    /// </summary>
    private static async Task<bool> FrostScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var frost = (FrostOrb)ModelDb.Orb<FrostOrb>().MutableClone();
        frost.Owner = dealer.Player!;
        string expected = frost.Title.GetFormattedText();
        decimal passive = frost.PassiveVal;
        decimal evoke = frost.EvokeVal;

        bool clearBefore = ForeignBlockGrant.Current == null;
        await frost.BeforeTurnEndOrbTrigger(ctx);
        bool clearAfterPassive = ForeignBlockGrant.Current == null;
        await frost.Evoke(ctx);
        bool clearAfterEvoke = ForeignBlockGrant.Current == null;

        decimal worn = dealer.Block;
        await HarnessDamage(ctx, new[] { dealer }, worn, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Frost (passive and evoke, Hibernate's gift)",
            Expect("passive and evoke both landed", worn, passive + evoke),
            Expect("the owner's meter moves", l.RBlockOf(you), worn),
            Expect("named after the orb", l.BlockedWith(you, expected), worn),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("the stack starts clean", clearBefore ? 1m : 0m, 1m),
            Expect("the passive leaves it clean", clearAfterPassive ? 1m : 0m, 1m),
            Expect("and so does the evoke", clearAfterEvoke ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Block from a relic names itself. It reaches the meter down the same call-stack path a power's block does, but
    /// out the other arm of the model lookup - a RelicModel's title is a different property from a PowerModel's - so a
    /// green power scenario says nothing about a relic. Anchor is cloned mutable and handed the dealer's player as its
    /// owner, then its own before-combat hook is driven directly; the clone is never added to their relics, so it
    /// receives no further hooks and cannot shield a later scenario.
    /// </summary>
    private static async Task<bool> BlockFromRelicScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var anchor = (Anchor)ModelDb.Relic<Anchor>().MutableClone();
        anchor.Owner = dealer.Player!;
        string expected = anchor.Title.GetFormattedText();

        await anchor.BeforeCombatStart();
        decimal granted = dealer.Block;
        await HarnessDamage(ctx, new[] { dealer }, granted, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Block from a relic",
            Expect("the relic granted its block", granted, 10m),
            Expect("named after the relic", l.BlockedWith(you, expected), granted),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));
    }

    /// <summary>
    /// A card names its own block, and in co-op it says whose block it is. Block arrives at Hook.ModifyBlock carrying
    /// the CardModel that granted it, which is both the row's name and - through the card's owner - the player to
    /// credit, so a teammate's Defend on you is theirs on the meter even though you are the one wearing it.
    ///
    /// The teammate half also pins the priority rule against a card rather than a Dexterity share: your own block is
    /// spent first, and only the 3 it could not cover reaches what they played.
    /// </summary>
    private static async Task<bool> BlockFromCardScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        CardModel mine = Owned(dealer.Player!);
        string myCard = mine.TitleLocString.GetFormattedText();
        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(mine, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool solo = Report("Block from your own card",
            Expect("named after the card", l.BlockedWith(you, myCard), 5m),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("all of it yours", l.RBlockOf(you), 5m));

        // Their card on you: 4 of your own underneath it, and a 7-damage hit that has to go through both.
        await Prep(dealer, enemy);
        CardModel theirs = Owned(applier2.Player!);
        string theirCard = theirs.TitleLocString.GetFormattedText();
        await Shield(dealer, 4m, you, "Block Potion");
        await CreatureCmd.GainBlock(dealer, 6m, BlockProps.card, Play(theirs, applier2.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 7m, DamageProps.card, enemy, null, null);

        bool party = Report("Block from a teammate's card",
            Expect("your own 4 goes first", l.BlockedWith(you, "Block Potion"), 4m),
            Expect("then 3 of theirs", l.BlockedWith(you, theirCard), 3m),
            Expect("given 2->you", l.BlockGivenTo(2uL, theirCard, you), 3m),
            Expect("you stopped 4", l.RBlockOf(you), 4m),
            Expect("they stopped 3", l.RBlockOf(2uL), 3m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return solo && party;
    }

    /// <summary>
    /// Your own Dexterity is itemized too, not folded into the card that spent it - which is the whole point of the
    /// breakdown in a solo run, where every row is yours and "Defend 5, Speed Potion 3" is the only reading that says
    /// anything. Nothing here crosses players, so it is the one block path a single-player game exercises in full.
    ///
    /// Then the other side of it: Dexterity can be negative, and a modifier that cost block rather than gave it has no
    /// positive contribution to hand out. Crediting it with negative block would read as nonsense, so the whole
    /// (already reduced) gain stays on the card that granted it.
    /// </summary>
    private static async Task<bool> BlockOwnDexterityScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CardModel card = Owned(dealer.Player!);
        string cardName = card.TitleLocString.GetFormattedText();

        PotionSource.Begin(you, "Speed Potion");
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, dealer, null);
        PotionSource.End(you);

        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(card, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool split = Report("Block from your own Dexterity",
            Expect("the card's own 5", l.BlockedWith(you, cardName), 5m),
            Expect("your Dexterity, under its potion", l.BlockedWith(you, "Speed Potion"), 3m),
            Expect("never as a bare Dexterity row", l.BlockedWith(you, "Dexterity"), 0m),
            Expect("all 8 yours", l.RBlockOf(you), 8m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        // A teammate's -2 Dexterity against the same 5-block card: 3 lands, and all 3 belongs to the card.
        await Prep(dealer, enemy);
        PotionSource.Begin(2uL, "Sour Potion");
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, -2m, applier2, null);
        PotionSource.End(2uL);

        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(card, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.card, enemy, null, null);

        bool negative = Report("Block under negative Dexterity",
            Expect("the reduced block stays on the card", l.BlockedWith(you, cardName), 3m),
            Expect("nothing is credited to the debuff", l.BlockedWith(you, "Sour Potion"), 0m),
            Expect("and none of it is theirs", l.RBlockOf(2uL), 0m));

        return split && negative;
    }

    /// <summary>
    /// A card-less grant is named from what is running when it is granted, never from the last card-less hit. The
    /// damage side keeps that hit's name until the player's next card-less hit replaces it, and Hades Ancients' Meat
    /// Grinder swings after every 2-energy card - so it was nearly always the name left standing, and the next
    /// Dexterity a relic or power gave read "Meat Grinder" on the Blocked meter.
    ///
    /// The leftover is planted directly, since the mod is not something the harness can count on. Then the same grant
    /// with a relic on the context's stack, to show the live name is still found when there is one.
    /// </summary>
    private static async Task<bool> StaleEffectNameScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CardModel card = Owned(dealer.Player!);
        string cardName = card.TitleLocString.GetFormattedText();
        const string leftover = "Meat Grinder";

        EffectSource.Set(you, leftover);
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, dealer, null);
        EffectSource.Set(you, null);

        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(card, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool stale = Report("Card-less Dexterity ignores the last hit's name",
            Expect("the card's own 5", l.BlockedWith(you, cardName), 5m),
            Expect("nothing under the leftover", l.BlockedWith(you, leftover), 0m),
            Expect("the power's own name instead", l.BlockedWith(you, "Dexterity"), 3m));

        await Prep(dealer, enemy);
        var relic = (ParryingShield)ModelDb.Relic<ParryingShield>().MutableClone();
        relic.Owner = dealer.Player!;
        string relicName = relic.Title.GetFormattedText();

        EffectSource.Set(you, leftover);
        ctx.PushModel(relic);
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, dealer, null);
        ctx.PopModel(relic);
        EffectSource.Set(you, null);

        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(card, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);

        bool live = Report("Card-less Dexterity named by what is running",
            Expect("named after the relic on the stack", l.BlockedWith(you, relicName), 3m),
            Expect("nothing under the leftover", l.BlockedWith(you, leftover), 0m));

        return stale && live;
    }

    /// <summary>
    /// Block a teammate paid for is credited to them, and named after what granted it rather than after the pooled
    /// power it stacked into: a teammate's Dexterity Potion adds 3 to the dealer's 5-block card, and that 3 is theirs
    /// under the potion's own name, not under "Dexterity".
    ///
    /// Then the co-op priority rule: the wearer's own block goes first, so a hit small enough to be covered by it never
    /// reaches - and never spends - what a teammate put on top.
    /// </summary>
    private static async Task<bool> BlockDexterityScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        // The teammate is mid-potion as they apply the Dexterity, which is how the stacks come to be named after it.
        PotionSource.Begin(2uL, "Dexterity Potion");
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, applier2, null);
        PotionSource.End(2uL);

        await Shield(dealer, 5m, you, "Block Potion");
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool split = Report("Block from a teammate's Dexterity",
            Expect("own block", l.BlockedWith(you, "Block Potion"), 5m),
            Expect("the teammate's Dexterity, by its potion", l.BlockedWith(you, "Dexterity Potion"), 3m),
            Expect("given 2->you", l.BlockGivenTo(2uL, "Dexterity Potion", you), 3m),
            Expect("you stopped your own 5", l.RBlockOf(you), 5m),
            Expect("they stopped 3", l.RBlockOf(2uL), 3m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        // Same 8 block standing, but only 4 damage: your own 5 covers it outright.
        await Prep(dealer, enemy);
        PotionSource.Begin(2uL, "Dexterity Potion");
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, applier2, null);
        PotionSource.End(2uL);

        await Shield(dealer, 5m, you, "Block Potion");
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);

        bool priority = Report("Block (the wearer's own goes first)",
            Expect("own block covers it", l.BlockedWith(you, "Block Potion"), 4m),
            Expect("the teammate's is untouched", l.BlockedWith(you, "Dexterity Potion"), 0m));

        return split && priority;
    }

    /// <summary>
    /// Two teammates stack Dexterity 2:1 onto the dealer, who brings no block of their own. Nothing of the wearer's is
    /// there to go first, so the whole 3 the hit spends is split between them in proportion to what each put in.
    /// </summary>
    private static async Task<bool> BlockProRataScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 2m, applier2, null);
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 1m, applier3, null);
        LogShares("Dexterity", dealer.GetPower<DexterityPower>());

        // A zero-block gain: everything standing is the teammates' Dexterity and none of it is the dealer's.
        await CreatureCmd.GainBlock(dealer, 0m, BlockProps.card, null);
        await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Block pro-rata between teammates",
            Expect("all of it is Dexterity", l.BlockedWith(you, "Dexterity"), 3m),
            Expect("given 2->you", l.BlockGivenTo(2uL, "Dexterity", you), 2m),
            Expect("given 3->you", l.BlockGivenTo(3uL, "Dexterity", you), 1m),
            Expect("you stopped none of it", l.RBlockOf(you), 0m),
            Expect("they stopped 2 and 1", l.RBlockOf(2uL) + l.RBlockOf(3uL), 3m));
    }

    /// <summary>
    /// A full four-player party against one gain, which is where the two rules have to hold at once and where a
    /// two-way split can look right for reasons a three-way one does not. The dealer's own 3-block potion is topped up
    /// by Dexterity from all three teammates, 3:2:1, for 9 block standing.
    ///
    /// A 6-damage hit takes the dealer's own 3 first and leaves 3 for the teammates - half of the 6 they put in - so
    /// each gives up half of their own stake rather than the split running down some order. The second hit then finds
    /// only their block left and spends it out, so across the pair each teammate has stopped exactly what they added.
    /// </summary>
    private static async Task<bool> BlockFourPlayerScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3, Creature applier4)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 3m, applier2, null);
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 2m, applier3, null);
        await PowerCmd.Apply<DexterityPower>(ctx, dealer, 1m, applier4, null);
        LogShares("Dexterity", dealer.GetPower<DexterityPower>());

        await Shield(dealer, 3m, you, "Block Potion");
        decimal standing = dealer.Block;
        await HarnessDamage(ctx, new[] { dealer }, 6m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool partial = Report("Block across four players",
            Expect("three teammates topped up 3 to 9", standing, 9m),
            Expect("your own 3 goes first", l.BlockedWith(you, "Block Potion"), 3m),
            Expect("2 gives up half of 3", l.BlockGivenTo(2uL, "Dexterity", you), 1.5m),
            Expect("3 gives up half of 2", l.BlockGivenTo(3uL, "Dexterity", you), 1m),
            Expect("4 gives up half of 1", l.BlockGivenTo(4uL, "Dexterity", you), 0.5m),
            Expect("you stopped your own 3", l.RBlockOf(you), 3m),
            Expect("they stopped 3 between them", l.RBlockOf(2uL) + l.RBlockOf(3uL) + l.RBlockOf(4uL), 3m));

        await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.card, enemy, null, null);

        bool spentOut = Report("Block across four players (spent out)",
            Expect("2 stopped all 3 they added", l.BlockGivenTo(2uL, "Dexterity", you), 3m),
            Expect("3 stopped all 2 they added", l.BlockGivenTo(3uL, "Dexterity", you), 2m),
            Expect("4 stopped all 1 they added", l.BlockGivenTo(4uL, "Dexterity", you), 1m),
            Expect("your own is not spent twice", l.RBlockOf(you), 3m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return partial && spentOut;
    }

    /// <summary>
    /// The pool is squared against the creature's real Block before every read, which is what spares the meter a patch
    /// for every path that moves block behind its back. Both directions are real and neither goes through the block
    /// funnel: block the game simply takes away - the turn's own expiry, an enemy stripping it - and block that lands
    /// without ever being granted.
    ///
    /// Losing it must come off the oldest gains, in the order they would have been spent: 10 block from two sources,
    /// 6 of it taken away, and the 4 that is left is all the newer gain's. Gaining it unseen must not vanish from the
    /// total either, so it is filed as the wearer's own under no name rather than dropped.
    /// </summary>
    private static async Task<bool> BlockReconcileScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await Shield(dealer, 5m, you, "Block Potion");
        await Shield(dealer, 5m, you, "Second Wind");
        await HarnessLoseBlock(ctx, dealer, 6m, null);
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        bool trimmed = Report("Block taken away unseen",
            Expect("the oldest gain went with it", l.BlockedWith(you, "Block Potion"), 0m),
            Expect("what survived is the newer gain", l.BlockedWith(you, "Second Wind"), 4m),
            Expect("only the surviving 4 counts", l.RBlockOf(you), 4m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        // Block that never passed through the funnel: nothing named it, and nothing may swallow it either.
        await Prep(dealer, enemy);
        dealer.GainBlockInternal(5m);
        await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.card, enemy, null, null);

        bool padded = Report("Block gained unseen",
            Expect("it still counts", l.RBlockOf(you), 5m),
            Expect("filed under no name", l.BlockedWith(you, NoCard), 5m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return trimmed && padded;
    }

    /// <summary>
    /// Osty soaking a hit reads on the Blocked meter, under the game's own name for it.
    ///
    /// Summon is the Necrobinder's Defend, so the damage their pet eats in their place belongs on the same meter the
    /// rest of the party's block does. It arrives by a different road, though - a redirect in the damage funnel rather
    /// than a block pool - so none of the block scenarios above say anything about it.
    ///
    /// Three phases, in an order that lets one summon prove all three:
    ///
    ///  - The negative control comes first, while Osty is at full health: an unpowered hit is not an attack, so the
    ///    game does not divert it. It must reach the player and leave both Osty and the meter untouched. Without this,
    ///    a patch that credited Osty with every hit the player took would pass the rest of the scenario.
    ///  - Then a real attack, which Osty takes instead of the player.
    ///  - Then one bigger than Osty is left, which is where the interesting arithmetic is: only the HP Osty actually
    ///    had counts as mitigation, and the excess goes through to the player exactly as if Osty had not been there.
    /// </summary>
    private static async Task<bool> OstyAbsorptionScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        CombatLedger l = CombatLedger.Current;

        await OstyCmd.Summon(ctx, dealer.Player!, 6m, null);
        Creature osty = dealer.Player!.Osty!;
        string expected = osty.Monster!.Title.GetFormattedText();
        int summoned = osty.CurrentHp;

        // Logged because the assertions below cannot see it: they compare the meter against this same expression, so a
        // lookup that returned the raw loc key - or the id fallback - would agree with itself and pass. The row's name
        // is the half of this feature a player actually reads, so print what it resolved to.
        GD.Print($"[RdpsMeter] Self-test: Osty row will be named '{expected}'");

        // Not an attack: no Move flag, so IsPoweredAttack is false and the funnel never consults Osty.
        await HarnessDamage(ctx, new[] { dealer }, 3m, DamageProps.nonCardUnpowered, enemy, null, null);
        decimal creditedForUnpowered = l.BlockedWith(you, expected);
        int ostyAfterUnpowered = osty.CurrentHp;
        int hpAfterUnpowered = dealer.CurrentHp;

        // An attack, and smaller than Osty: all of it is diverted.
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);
        decimal creditedForAbsorbed = l.BlockedWith(you, expected);
        int ostyAfterAbsorbed = osty.CurrentHp;
        int hpAfterAbsorbed = dealer.CurrentHp;

        // An attack bigger than the 2 HP Osty has left: 2 is mitigation, the other 7 lands on the player.
        await HarnessDamage(ctx, new[] { dealer }, 9m, DamageProps.card, enemy, null, null);
        decimal creditedAfterOverrun = l.BlockedWith(you, expected);
        int hpAfterOverrun = dealer.CurrentHp;

        return Report("Osty absorbing damage (Blocked meter)",
            Expect("Summon 6 puts 6 HP on Osty", summoned, 6m),
            Expect("an unpowered hit is not diverted", creditedForUnpowered, 0m),
            Expect("so Osty is untouched by it", ostyAfterUnpowered, 6m),
            Expect("and the player takes it", hpAfterUnpowered, dealer.MaxHp - 3),
            Expect("an attack is credited to Osty", creditedForAbsorbed, 4m),
            Expect("Osty is what lost the HP", ostyAfterAbsorbed, 2m),
            Expect("so the player takes none of it", hpAfterAbsorbed, hpAfterUnpowered),
            Expect("only the HP Osty had counts", creditedAfterOverrun, 6m),
            Expect("and the overkill reaches the player", hpAfterOverrun, hpAfterAbsorbed - 7),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("and none of it lands as damage dealt", l.DealtWith(you, expected), 0m));
    }

    /// <summary>
    /// An Osty can be built out of somebody else's cards, and the mitigation belongs to whoever paid for it.
    ///
    /// Legion of Bone summons onto every living ally, so a Necrobinder can spend a card putting 6 HP in front of a
    /// teammate; Bone Brew does the same one ally at a time, from a potion. Before this, every point that Osty then
    /// soaked was credited to the player standing behind it, and the Necrobinder who bought the pet read as having
    /// mitigated nothing.
    ///
    /// The real card cannot be played here - it iterates CombatState.PlayerCreatures, and the harness has one real
    /// player - so each phase makes the same call Legion of Bone makes for a teammate: summon onto the dealer, from a
    /// card owned by a detached fake player. That is the whole cross-player path; the loop around it is the game's.
    ///
    /// Every phase swings 8 or less into an Osty with more HP than that, so the hit is always fully absorbed and the
    /// split is the only thing under test - the absorb arithmetic itself is OstyAbsorptionScenario's job. Prep clears
    /// the pool between phases, so each one's shares are its own summons and nothing else.
    ///
    ///   1. dealer 8                      -> all 4 to the dealer      control: no teammate row exists
    ///   2. teammate 8                    -> all 4 to the teammate    the reported case, at its extreme
    ///   3. dealer 6 + teammate 6         -> 4 / 4                    an even split
    ///   4. dealer 6 + t2 6 + t3 12       -> 2 / 2 / 4                uneven, three ways, not just "halve it"
    ///   5. teammate's potion 8           -> all 4 to the teammate     Bone Brew, the other member of the class
    ///
    /// Phase 4 is what separates pro-rata from anything simpler: a 1:1:2 funding split has to come back 1:1:2, which
    /// neither "the last summoner takes it" nor an even three-way split would produce. Phase 1 is the negative
    /// control - with only the dealer's own summons in the pool, a teammate row must not appear at all.
    /// </summary>
    private static async Task<bool> LegionOfBoneScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        ulong you = dealer.Player!.NetId;

        // 1. Only the dealer's own summons in the pool.
        await Prep(dealer, enemy);
        await OstyCmd.Summon(ctx, dealer.Player!, 8m, CardOwnedBy(dealer));
        Creature osty = dealer.Player!.Osty!;
        string osty1 = osty.Monster!.Title.GetFormattedText();
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);
        CombatLedger l1 = CombatLedger.Current;
        bool ok = Report("Legion of Bone 1/5 (dealer-funded control)",
            Expect("mitigated 4", l1.BlockedWith(you, osty1), 4m),
            Expect("all of it the dealer's", l1.RBlockOf(you), 4m),
            Expect("no teammate row", l1.RBlockOf(2uL), 0m),
            Expect("nothing given by 2", l1.BlockGivenTo(2uL, osty1, you), 0m));

        // 2. The reported case: the pet is entirely a teammate's Legion of Bone.
        await Prep(dealer, enemy);
        await OstyCmd.Summon(ctx, dealer.Player!, 8m, CardOwnedBy(applier2));
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);
        CombatLedger l2 = CombatLedger.Current;
        ok &= Report("Legion of Bone 2/5 (teammate-funded)",
            Expect("still mitigated 4", l2.BlockedWith(you, osty1), 4m),
            Expect("credited to the summoner", l2.RBlockOf(2uL), 4m),
            Expect("given 2->you", l2.BlockGivenTo(2uL, osty1, you), 4m),
            Expect("and none to the dealer", l2.RBlockOf(you), 0m));

        // 3. Half each.
        await Prep(dealer, enemy);
        await OstyCmd.Summon(ctx, dealer.Player!, 6m, CardOwnedBy(dealer));
        await OstyCmd.Summon(ctx, dealer.Player!, 6m, CardOwnedBy(applier2));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);
        CombatLedger l3 = CombatLedger.Current;
        ok &= Report("Legion of Bone 3/5 (even split)",
            Expect("mitigated 8", l3.BlockedWith(you, osty1), 8m),
            Expect("dealer half", l3.RBlockOf(you), 4m),
            Expect("teammate half", l3.RBlockOf(2uL), 4m));

        // 4. 6:6:12 in, so 1:1:2 out.
        await Prep(dealer, enemy);
        await OstyCmd.Summon(ctx, dealer.Player!, 6m, CardOwnedBy(dealer));
        await OstyCmd.Summon(ctx, dealer.Player!, 6m, CardOwnedBy(applier2));
        await OstyCmd.Summon(ctx, dealer.Player!, 12m, CardOwnedBy(applier3));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);
        CombatLedger l4 = CombatLedger.Current;
        ok &= Report("Legion of Bone 4/5 (pro-rata, three ways)",
            Expect("mitigated 8", l4.BlockedWith(you, osty1), 8m),
            Expect("dealer quarter", l4.RBlockOf(you), 2m),
            Expect("2 quarter", l4.RBlockOf(2uL), 2m),
            Expect("3 half", l4.RBlockOf(3uL), 4m),
            Expect("given 3->you", l4.BlockGivenTo(3uL, osty1, you), 4m));

        // 5. Bone Brew thrown at the dealer. PotionModel.Owner is the thrower, so unlike the block funnel there is
        // nothing to reconstruct - but it is a different branch of the resolver and a different member of the class.
        await Prep(dealer, enemy);
        var brew = (BoneBrew)ModelDb.Potion<BoneBrew>().MutableClone();
        brew.Owner = applier2.Player!;
        await OstyCmd.Summon(ctx, dealer.Player!, 8m, brew);
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);
        CombatLedger l5 = CombatLedger.Current;
        ok &= Report("Legion of Bone 5/5 (Bone Brew thrown at an ally)",
            Expect("mitigated 4", l5.BlockedWith(you, osty1), 4m),
            Expect("credited to the thrower", l5.RBlockOf(2uL), 4m),
            Expect("and none to the drinker", l5.RBlockOf(you), 0m));

        return ok;
    }

    /// <summary>
    /// A fresh Legion of Bone belonging to the given creature's player. A new clone each time because CardModel.Owner
    /// refuses to be reassigned once set, and the point of the scenario is that different players own the summons.
    /// </summary>
    private static CardModel CardOwnedBy(Creature owner)
    {
        return CardOwnedBy<LegionOfBone>(owner);
    }

    /// <summary>A fresh card of the given model belonging to the creature's player, for the same reason.</summary>
    private static T CardOwnedBy<T>(Creature owner) where T : CardModel
    {
        var card = (T)ModelDb.Card<T>().MutableClone();
        card.Owner = owner.Player!;
        return card;
    }

    private static readonly MethodInfo SetRunningAction =
        AccessTools.PropertySetter(typeof(ActionExecutor), nameof(ActionExecutor.CurrentlyRunningAction));

    /// <summary>
    /// Runs <paramref name="body"/> with an action of <paramref name="card"/>'s owner as the one the game is executing,
    /// which is what the executor reports while a real play resolves. The harness calls hooks directly, outside any
    /// action, so without this nothing would be executing at all. Only the owner is read, and a PlayCardAction would
    /// need the card registered in combat, so a bare hook action stands in.
    /// </summary>
    private static async Task WhileExecuting(CardModel card, Func<Task> body)
    {
        ActionExecutor executor = RunManager.Instance.ActionExecutor;
        GameAction? before = executor.CurrentlyRunningAction;
        SetRunningAction.Invoke(executor, new object?[] { new GenericHookGameAction(0, card.Owner.NetId, GameActionType.Combat) });
        try
        {
            await body();
        }
        finally
        {
            SetRunningAction.Invoke(executor, new object?[] { before });
        }
    }

    /// <summary>
    /// A revived Osty is made only of the summon that brought it back, and its funding has to be forgotten with it.
    ///
    /// OstyCmd.Summon has two arms. A living pet is topped up through GainMaxHp, which adds to its max HP; a dead or
    /// absent one goes through SetMaxHp, which replaces it outright. The pool was additive either way, so the hit
    /// points a pet died with kept earning their buyer a share of everything the replacement soaked - a teammate who
    /// spent one Legion of Bone early in a fight went on taking credit for a pet that was, by then, entirely somebody
    /// else's. It matters because a Necrobinder's Osty dying is the ordinary case rather than an edge one, and every
    /// existing scenario summons onto a living pet, so the whole replacing arm went untested.
    ///
    /// The pet is put to zero HP with LoseHpInternal rather than by swinging at it. Damage aimed at a pet spends its
    /// *owner's* block on the way past (the funnel resolves PetOwner before blocking), so a swing big enough to kill
    /// would book block on the meter and the phase would then be asserting against two effects at once.
    ///
    ///   1. teammate 10 -> killed -> dealer 8   the reported shape: the revive is the dealer's alone
    ///   2. teammate 10 -> dealer 10, alive     the control: a top-up still accumulates, 50/50
    ///
    /// Phase 2 is what keeps the fix honest. Forgetting the pool on *every* summon would pass phase 1 just as well and
    /// break teammate credit everywhere else, so the two phases together pin the reset to the replacing arm alone.
    /// </summary>
    private static async Task<bool> OstyReviveScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        ulong you = dealer.Player!.NetId;

        // 1. The teammate's pet dies and the dealer buys the next one.
        await Prep(dealer, enemy);
        KillOsty(dealer);
        await OstyCmd.Summon(ctx, dealer.Player!, 10m, CardOwnedBy(applier2));
        Creature osty = dealer.Player!.Osty!;
        string name = osty.Monster!.Title.GetFormattedText();

        // Exactly the pet's hit points, so all 10 are mitigation and nothing spills through to the dealer.
        await HarnessDamage(ctx, new[] { dealer }, 10m, DamageProps.card, enemy, null, null);
        decimal teammateFirst = CombatLedger.Current.RBlockOf(2uL);
        bool wentDown = dealer.Player!.IsOstyMissing;

        await OstyCmd.Summon(ctx, dealer.Player!, 8m, CardOwnedBy(dealer));
        await HarnessDamage(ctx, new[] { dealer }, 4m, DamageProps.card, enemy, null, null);
        CombatLedger l1 = CombatLedger.Current;
        bool ok = Report("Osty revive 1/2 (a revived pet is only its new funding)",
            Expect("the teammate's 10 all absorbed", teammateFirst, 10m),
            Expect("and the pet went down with it", wentDown ? 1m : 0m, 1m),
            Expect("14 mitigated over the phase", l1.BlockedWith(you, name), 14m),
            Expect("the revive is the dealer's alone", l1.RBlockOf(you), 4m),
            Expect("teammate keeps only what they bought", l1.RBlockOf(2uL), 10m));

        // 2. Control: the pet is alive for the second summon, so that one adds and the split stands.
        await Prep(dealer, enemy);
        KillOsty(dealer);
        await OstyCmd.Summon(ctx, dealer.Player!, 10m, CardOwnedBy(applier2));
        await OstyCmd.Summon(ctx, dealer.Player!, 10m, CardOwnedBy(dealer));
        await HarnessDamage(ctx, new[] { dealer }, 8m, DamageProps.card, enemy, null, null);
        CombatLedger l2 = CombatLedger.Current;
        ok &= Report("Osty revive 2/2 (a top-up still adds, control)",
            Expect("mitigated 8", l2.BlockedWith(you, name), 8m),
            Expect("dealer half", l2.RBlockOf(you), 4m),
            Expect("teammate half", l2.RBlockOf(2uL), 4m));

        return ok;
    }

    /// <summary>
    /// Puts the pet at zero HP so the next summon takes the revive arm. Straight to LoseHpInternal, which is the one
    /// place HP is actually removed: it leaves the pet in combat and on its owner exactly as a real death does - the
    /// game keeps a dead Osty in both, since DieForYouPower declines to have it removed - without spending the owner's
    /// block or booking anything on the meter on the way.
    /// </summary>
    /// <summary>
    /// A teammate's Piercing Wail takes 6 Strength off the enemy, which then swings 12 at the dealer. The 6 it never
    /// dealt is the teammate's mitigation, named after the card - read off the debuff's own title, so the check holds
    /// in any language. Applied as 3 and then 3 more, so the second application is a merge rather than a fresh one: the
    /// two paths deliver the debuff and its hidden negative Strength in opposite orders, and a pairing that only knew
    /// one order would book the merge's Strength a second time, as if it were permanent.
    /// </summary>
    private static async Task<bool> StrengthDownScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 3m, applier2, null);
        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 3m, applier2, null);
        string wail = enemy.GetPower<PiercingWailPower>()!.Title.GetFormattedText();
        GD.Print($"[RdpsMeter] Self-test: Strength-down row named '{wail}'");

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Strength down (teammate's Piercing Wail)",
            Expect("the enemy is down 6 Strength", enemy.GetPower<StrengthPower>()?.Amount ?? 0, -6m),
            Expect("on the dealer's Blocked meter", l.BlockedWith(you, wail), 6m),
            Expect("given by the teammate", l.BlockGivenTo(2uL, wail, you), 6m),
            Expect("the teammate's bar", l.RBlockOf(2uL), 6m),
            Expect("the dealer took the other 6", dealer.CurrentHp, dealer.MaxHp - 6));
    }

    /// <summary>
    /// A temporary Strength loss is worth nothing once it has worn off. The debuff's own end-of-turn hook is driven,
    /// which removes it and gives the Strength back; a swing after that must book nothing - so this would catch the
    /// debuff's hidden Strength having been kept as a permanent loss.
    /// </summary>
    private static async Task<bool> StrengthDownExpiryScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 6m, applier2, null);
        await enemy.GetPower<PiercingWailPower>()!.AfterSideTurnEnd(ctx, CombatSide.Enemy, new[] { enemy });
        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Strength down (worn off)",
            Expect("Strength given back", enemy.GetPower<StrengthPower>()?.Amount ?? 0, 0m),
            Expect("nothing booked", l.RBlockOf(2uL), 0m),
            Expect("the whole 12 landed", dealer.CurrentHp, dealer.MaxHp - 12));
    }

    /// <summary>
    /// A permanent loss between two temporary ones from the same player: Piercing Wail 3, Malaise's 2 Strength, then
    /// Piercing Wail 3 more. The second Wail merges, so its debuff stacks arrive before its hidden Strength, and the
    /// nearest Strength change before them is Malaise's. Pairing them would drop Malaise and keep the Wail's Strength
    /// as permanent, so the enemy would read as down 6 + 3 + 3. Down 8 and a 12 swing dealt as 4: Wail 6, Malaise 2.
    /// </summary>
    private static async Task<bool> StrengthDownInterleavedScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        Malaise malaise = CardOwnedBy<Malaise>(applier2);
        string name = malaise.TitleLocString.GetFormattedText();
        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 3m, applier2, null);
        await PowerCmd.Apply<StrengthPower>(ctx, enemy, -2m, applier2, malaise);
        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 3m, applier2, null);
        string wail = enemy.GetPower<PiercingWailPower>()!.Title.GetFormattedText();

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Strength down, permanent between temporary",
            Expect("the enemy is down 8 Strength", enemy.GetPower<StrengthPower>()?.Amount ?? 0, -8m),
            Expect("the Wail's share", l.BlockGivenTo(2uL, wail, you), 6m),
            Expect("Malaise's share", l.BlockGivenTo(2uL, name, you), 2m),
            Expect("the dealer took 4", dealer.CurrentHp, dealer.MaxHp - 4));
    }

    /// <summary>
    /// Weak and Strength down from two teammates on one 12-damage swing. Strength is added before Weak multiplies, so
    /// each makes the other worth less: the hit is (12 - 6) x 0.75 = 4.5, which the game deals as 4.
    ///
    ///   Wail alone would have left 9, so it is worth 4.5;   Weak alone would have left 6, so it is worth 1.5.
    ///
    /// Together they prevented 8 whole points (12 - 4), and the 4.5 : 1.5 split is scaled up to that: Wail 6, Weak 2.
    /// Weak was applied with no card, potion or relic behind it, so it falls back to the power's own name.
    /// </summary>
    private static async Task<bool> WeakAndStrengthDownScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 6m, applier2, null);
        await PowerCmd.Apply<WeakPower>(ctx, enemy, 2m, applier3, null);
        string wail = enemy.GetPower<PiercingWailPower>()!.Title.GetFormattedText();

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Weak and Strength down share a hit",
            Expect("Wail's share", l.BlockGivenTo(2uL, wail, you), 6m),
            Expect("Weak's share", l.BlockGivenTo(3uL, "Weak", you), 2m),
            Expect("all of it on the dealer's meter", l.BlockedWith(you, wail) + l.BlockedWith(you, "Weak"), 8m),
            Expect("the dealer took 4", dealer.CurrentHp, dealer.MaxHp - 4));
    }

    /// <summary>
    /// A card that applies both Weak and a permanent Strength loss reads as one row under its own name. Malaise's two
    /// halves are applied the way the card applies them, with the card as their source: 3 Strength and Weak, so a
    /// 12-damage swing is (12 - 3) x 0.75 = 6.75, dealt as 6, and the 6 prevented all belong to "Malaise".
    /// </summary>
    private static async Task<bool> MalaiseScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        Malaise malaise = CardOwnedBy<Malaise>(applier2);
        string name = malaise.TitleLocString.GetFormattedText();
        await PowerCmd.Apply<StrengthPower>(ctx, enemy, -3m, applier2, malaise);
        await PowerCmd.Apply<WeakPower>(ctx, enemy, 3m, applier2, malaise);

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Weak and Strength down under one card",
            Expect("one row for both halves", l.BlockGivenTo(2uL, name, you), 6m),
            Expect("nothing under Weak", l.BlockGivenTo(2uL, "Weak", you), 0m),
            Expect("nothing under Strength", l.BlockGivenTo(2uL, "Strength", you), 0m),
            Expect("the dealer took 6", dealer.CurrentHp, dealer.MaxHp - 6));
    }

    /// <summary>
    /// Debuffs are counted before block. The dealer stands behind 20 block when a 12 swing comes in, Wail-ed down to 6:
    /// block is credited the 6 it actually stopped, the Wail the 6 that never arrived, and the 14 block left standing
    /// is overblock like any other. Counting the Wail only when it saved HP would have booked it nothing here.
    /// </summary>
    private static async Task<bool> StrengthDownBeforeBlockScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await Shield(dealer, 20m, you, "Block Potion");
        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 6m, applier2, null);
        string wail = enemy.GetPower<PiercingWailPower>()!.Title.GetFormattedText();

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Strength down counts before block",
            Expect("block stopped what reached it", l.BlockedWith(you, "Block Potion"), 6m),
            Expect("the Wail stopped the rest", l.BlockGivenTo(2uL, wail, you), 6m),
            Expect("the unspent block still stands", dealer.Block, 14m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));
    }

    /// <summary>
    /// Strength a player gives an enemy is a cost on their Blocked meter. A teammate's Fight Me! puts 1 Strength on the
    /// enemy, whose 12 swing at the dealer then lands as 13. The extra 1 lands on the dealer's own breakdown as a cost
    /// and is received back, so the dealer's total is untouched and the teammate's goes to -1.
    /// </summary>
    private static async Task<bool> FightMeScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        FightMe fightMe = CardOwnedBy<FightMe>(applier2);
        string name = fightMe.TitleLocString.GetFormattedText();
        await PowerCmd.Apply<StrengthPower>(ctx, enemy, 1m, applier2, fightMe);

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Fight Me! costs its player",
            Expect("a cost on the dealer's breakdown", l.BlockedWith(you, name), -1m),
            Expect("given by the teammate", l.BlockGivenTo(2uL, name, you), -1m),
            Expect("the teammate's total", l.RBlockOf(2uL), -1m),
            Expect("the dealer's total untouched", l.RBlockOf(you), 0m),
            Expect("the dealer took 13", dealer.CurrentHp, dealer.MaxHp - 13));
    }

    /// <summary>
    /// A gift and a debuff on the same hit sum to the whole. A teammate gives the enemy 2 Strength and another makes it
    /// Weak; the 12 swing lands as (12 + 2) x 0.75 = 10.5, dealt as 10. The gift's cost is measured with Weak in place -
    /// the damage it actually added, 10 against the 9 the hit would have been without it - and Weak is measured from
    /// that 9 to the 12 an untouched enemy would have dealt. Weak 3, gift -1: net 2, which is 12 - 10.
    /// </summary>
    private static async Task<bool> GiftAndWeakScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        FightMe fightMe = CardOwnedBy<FightMe>(applier2);
        string name = fightMe.TitleLocString.GetFormattedText();
        await PowerCmd.Apply<StrengthPower>(ctx, enemy, 2m, applier2, fightMe);
        await PowerCmd.Apply<WeakPower>(ctx, enemy, 2m, applier3, null);

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("A gift and Weak on one hit",
            Expect("the gift's cost", l.BlockGivenTo(2uL, name, you), -1m),
            Expect("Weak's credit", l.BlockGivenTo(3uL, "Weak", you), 3m),
            Expect("net on the dealer", l.BlockedWith(you, name) + l.BlockedWith(you, "Weak"), 2m),
            Expect("the dealer took 10", dealer.CurrentHp, dealer.MaxHp - 10));
    }

    /// <summary>
    /// A relic's gift is its owner's cost. Philosopher's Stone applies its Strength with no applier and no card, so the
    /// owner is known only for the span of the relic's own hook. A teammate's Stone is driven through the hook it uses
    /// for an enemy joining mid-fight, which gives that enemy 1 Strength; a 12 swing then lands as 13 and the 1 is the
    /// teammate's, under the relic's name.
    /// </summary>
    private static async Task<bool> PhilosophersStoneScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        var stone = (PhilosophersStone)ModelDb.Relic<PhilosophersStone>().MutableClone();
        stone.Owner = applier2.Player!;
        string name = stone.Title.GetFormattedText();
        await stone.AfterCreatureAddedToCombat(enemy);

        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Philosopher's Stone costs its owner",
            Expect("the enemy gained 1 Strength", enemy.GetPower<StrengthPower>()?.Amount ?? 0, 1m),
            Expect("given by the relic's owner", l.BlockGivenTo(2uL, name, you), -1m),
            Expect("nothing left unnamed", l.BlockedWith(you, NoCard), 0m),
            Expect("the dealer took 13", dealer.CurrentHp, dealer.MaxHp - 13));
    }

    /// <summary>
    /// Not a check: screenshots the Blocked meter with a cost on it, for a person to look at. A teammate's Fight Me!
    /// (+3) and another's Piercing Wail (-6) on one 12 swing into 5 block leaves the party at Wail 6, the dealer 5 and
    /// Fight Me!'s player -3 - one hollow row - and the two hovered breakdowns show a cost given and a cost received.
    /// </summary>
    private static async Task CaptureCostLook(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        // A headless game never draws a frame, so FramePostDraw below would wait forever and hang the whole harness.
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null || Engine.GetMainLoop() is not SceneTree tree || DisplayServer.GetName() == "headless")
        {
            return;
        }

        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        await Shield(dealer, 5m, you, "Block Potion");
        await PowerCmd.Apply<StrengthPower>(ctx, enemy, 3m, applier2, CardOwnedBy<FightMe>(applier2));
        await PowerCmd.Apply<PiercingWailPower>(ctx, enemy, 6m, applier3, null);
        await HarnessDamage(ctx, new[] { dealer }, 12m, DamageProps.monsterMove, enemy, null, null);

        MeterMode entered = overlay.HarnessMode;
        for (int guard = 0; overlay.HarnessMode != MeterMode.Blocked && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        foreach ((ulong? hovered, string file) in new[] { ((ulong?)2uL, "cost-given"), (you, "cost-received") })
        {
            overlay.HarnessHover(hovered);
            await Settle();
            await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            string path = ProjectSettings.GlobalizePath($"user://rdps-{file}.png");
            tree.Root.GetTexture().GetImage().SavePng(path);
            GD.Print($"[RdpsMeter] Self-test: captured {path}");
        }

        overlay.HarnessHover(null);
        for (int guard = 0; overlay.HarnessMode != entered && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        OverlayLayout.SaveMode(entered);
    }

    private static void KillOsty(Creature owner)
    {
        if (owner.Player!.Osty is { IsAlive: true } osty)
        {
            DrainHp(osty);
        }
    }

    /// <summary>
    /// A solo window with nothing to report still reports. Its headline carries the meter's own total, and carries it
    /// at zero as well - "Damage: 0", not a bare "Damage" - so a fight nobody has swung in yet, or a shop between
    /// fights, reads as an answer rather than as a window that has not finished loading.
    ///
    /// Checked on both meters the arrows reach, and against a player who is there but has done nothing: an empty run
    /// and an idle player mean the same thing, so they must say the same thing.
    /// </summary>
    private static async Task<bool> EmptyTitleScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Empty solo title': FAIL (no overlay in the scene tree)");
            return false;
        }

        var idle = new RdpsRow
        {
            NetId = 1uL,
            Name = "Tester",
            ADps = 0m,
            Given = 0m,
            Received = 0m,
            Dealt = Array.Empty<(string, decimal, decimal)>(),
            GivenBy = Array.Empty<(string, ulong, decimal)>(),
            ReceivedBy = Array.Empty<(string, ulong, decimal)>(),
        };

        MeterMode entered = OverlayLayout.LoadMode();
        var titles = new Dictionary<MeterMode, (string Empty, string Idle, string Name)>();
        foreach (MeterMode mode in new[] { MeterMode.Rdps, MeterMode.Blocked })
        {
            for (int guard = 0; overlay.HarnessMode != mode && guard < 4; guard++)
            {
                overlay.HarnessStepMode(1, solo: true);
            }

            titles[mode] = (overlay.HarnessHeaderTitle(null), overlay.HarnessHeaderTitle(idle), overlay.HarnessModeName(solo: true));
        }

        OverlayLayout.SaveMode(entered);
        for (int guard = 0; overlay.HarnessMode != entered && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        OverlayLayout.SaveMode(entered);
        await Settle();

        (string emptyDamage, string idleDamage, string damageName) = titles[MeterMode.Rdps];
        (string emptyBlock, string idleBlock, string blockName) = titles[MeterMode.Blocked];

        // Printed rather than asserted: the words themselves come from whichever language the game is set to, so the
        // checks below are about the shape of the headline, and the log is where you read what it actually says.
        GD.Print($"[RdpsMeter] Self-test: empty solo headlines = \"{emptyDamage}\", \"{emptyBlock}\"");

        return Report("Empty solo title",
            Expect("damage says zero, not just its name", emptyDamage != damageName ? 1m : 0m, 1m),
            Expect("and ends in a zero", emptyDamage.EndsWith('0') ? 1m : 0m, 1m),
            Expect("an idle player reads the same", emptyDamage == idleDamage ? 1m : 0m, 1m),
            Expect("blocked says zero, not just its name", emptyBlock != blockName ? 1m : 0m, 1m),
            Expect("and ends in a zero", emptyBlock.EndsWith('0') ? 1m : 0m, 1m),
            Expect("an idle player reads the same", emptyBlock == idleBlock ? 1m : 0m, 1m),
            Expect("the two meters are told apart", emptyDamage != emptyBlock ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Collapsing the window to its square and opening it again. Collapsed, everything goes - the body, the meter
    /// arrows, the fight picker and the title - leaving a square big enough to find, which is checked as a square
    /// rather than merely as something smaller: it has to be as wide as it is tall, and half again the header it
    /// replaced. The mark flips to the inverse of what the button just did and is drawn on the button's own centre,
    /// which is the part a font got wrong. The choice is written to the config so it survives a restart, and opening
    /// restores the window's full width and height exactly.
    ///
    /// Every check is made against the real header: the scenario presses the button rather than describing what it
    /// would do, and reads back the controls' own visibility and geometry.
    /// </summary>
    private static async Task<bool> MinimizeScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Minimize': FAIL (no overlay in the scene tree)");
            return false;
        }

        // Start open, whatever this machine's config was last left on.
        if (overlay.HarnessMinimized)
        {
            overlay.HarnessToggleMinimized();
        }

        // Somewhere with room on every side, so the checks below read the geometry rather than the screen edge the
        // real window might happen to be parked against. Put back, config and all, before returning.
        Vector2 origin = overlay.HarnessPanelPosition;
        Vector2? storedPosition = OverlayLayout.LoadPosition();
        overlay.HarnessPlace(new Vector2(240f, 200f));

        await Settle();
        (bool body, bool arrows, bool picker, bool title) open = overlay.HarnessVisibleParts;
        bool openIsPlus = overlay.HarnessGlyphIsPlus;
        decimal openOffCentre = (decimal)overlay.HarnessGlyphOffCentre.Length();
        decimal openWidth = (decimal)overlay.HarnessPanelWidth;
        decimal openHeight = (decimal)overlay.HarnessPanelHeight;
        decimal headerHeight = (decimal)overlay.HarnessHeaderHeight;
        Vector2 markOpen = overlay.HarnessMarkCentre;
        Vector2 positionOpen = overlay.HarnessPanelPosition;
        Vector2 markSizeOpen = overlay.HarnessMarkSize;

        overlay.HarnessToggleMinimized();
        await Settle();
        (bool body, bool arrows, bool picker, bool title) shut = overlay.HarnessVisibleParts;
        bool shutIsPlus = overlay.HarnessGlyphIsPlus;
        decimal shutOffCentre = (decimal)overlay.HarnessGlyphOffCentre.Length();
        decimal shutWidth = (decimal)overlay.HarnessPanelWidth;
        decimal shutHeight = (decimal)overlay.HarnessPanelHeight;
        bool remembered = OverlayLayout.LoadMinimized();
        Vector2 markShut = overlay.HarnessMarkCentre;
        Vector2 positionShut = overlay.HarnessPanelPosition;
        Vector2 markSizeShut = overlay.HarnessMarkSize;

        overlay.HarnessToggleMinimized();
        await Settle();
        (bool body, bool arrows, bool picker, bool title) reopened = overlay.HarnessVisibleParts;
        decimal reopenedHeight = (decimal)overlay.HarnessPanelHeight;
        decimal reopenedWidth = (decimal)overlay.HarnessPanelWidth;
        bool forgotten = !OverlayLayout.LoadMinimized();
        Vector2 markReopened = overlay.HarnessMarkCentre;
        Vector2 positionReopened = overlay.HarnessPanelPosition;

        // Again with the window pushed against the right edge of the screen, which is its own case: the collapsed
        // square is clamped into the viewport, and a clamp measured against the size the window still has rather than
        // the size it is becoming pulls the square left - the further right, the harder. Nothing about the arithmetic
        // above notices, because it runs where there is room on every side.
        Vector2 viewport = overlay.HarnessViewport;
        overlay.HarnessPlace(new Vector2(viewport.X - 324f, 200f));
        await Settle();
        Vector2 markOpenEdge = overlay.HarnessMarkCentre;

        overlay.HarnessToggleMinimized();
        await Settle();
        Vector2 markShutEdge = overlay.HarnessMarkCentre;

        overlay.HarnessToggleMinimized();
        await Settle();
        Vector2 markReopenedEdge = overlay.HarnessMarkCentre;

        overlay.HarnessPlace(origin);
        if (storedPosition is Vector2 stored)
        {
            OverlayLayout.SavePosition(stored);
        }

        await Settle();

        GD.Print($"[RdpsMeter] Self-test: collapsed {openWidth}x{openHeight} -> {shutWidth}x{shutHeight} "
            + $"(header {headerHeight}px), mark off-centre by {shutOffCentre}px");
        GD.Print($"[RdpsMeter] Self-test: mark {markOpen} -> {markShut}, window {positionOpen} -> {positionShut}");
        GD.Print($"[RdpsMeter] Self-test: at the right edge, mark {markOpenEdge} -> {markShutEdge} (viewport {viewport})");

        return Report("Minimize",
            Expect("opens with a body", open.body ? 1m : 0m, 1m),
            Expect("opens with its arrows", open.arrows ? 1m : 0m, 1m),
            Expect("opens with its fight picker", open.picker ? 1m : 0m, 1m),
            Expect("opens with its title", open.title ? 1m : 0m, 1m),
            Expect("open, the button offers to collapse", openIsPlus ? 1m : 0m, 0m),
            Expect("open, the mark sits on the button's centre", openOffCentre <= 1m ? 1m : 0m, 1m),
            Expect("collapsed, the body is gone", shut.body ? 1m : 0m, 0m),
            Expect("collapsed, the arrows are gone", shut.arrows ? 1m : 0m, 0m),
            Expect("collapsed, the fight picker is gone", shut.picker ? 1m : 0m, 0m),
            Expect("collapsed, the title is gone too", shut.title ? 1m : 0m, 0m),
            Expect("collapsed, the button offers to open", shutIsPlus ? 1m : 0m, 1m),
            Expect("collapsed, the mark still sits on the button's centre", shutOffCentre <= 1m ? 1m : 0m, 1m),
            // Smaller by area, not shorter: the square is a fixed size, so against a nearly-empty open window it is
            // legitimately the taller of the two. Width is where collapsing always wins, and by a lot.
            Expect("the window got smaller", shutWidth * shutHeight < openWidth * openHeight ? 1m : 0m, 1m),
            Expect("much narrower", shutWidth < openWidth ? 1m : 0m, 1m),
            Expect("down to a square", shutWidth, shutHeight),
            Expect("as tall as the header it replaced", shutHeight, headerHeight),
            Expect("the plus is drawn the same size as the minus",
                (decimal)(markSizeShut - markSizeOpen).Length(), 0m),
            Expect("the plus opens exactly where the minus was",
                (decimal)(markShut - markOpen).Length() <= 1m ? 1m : 0m, 1m),
            Expect("which took moving the window, not leaving it be",
                (decimal)(positionShut - positionOpen).Length() > 1m ? 1m : 0m, 1m),
            Expect("collapsing is remembered", remembered ? 1m : 0m, 1m),
            Expect("reopening brings the body back", reopened.body ? 1m : 0m, 1m),
            Expect("and the arrows", reopened.arrows ? 1m : 0m, 1m),
            Expect("and the fight picker", reopened.picker ? 1m : 0m, 1m),
            Expect("and the title", reopened.title ? 1m : 0m, 1m),
            Expect("and the height", reopenedHeight, openHeight),
            Expect("and the width", reopenedWidth, openWidth),
            Expect("the minus comes back to where it was",
                (decimal)(markReopened - markOpen).Length() <= 1m ? 1m : 0m, 1m),
            Expect("and the window to where it started",
                (decimal)(positionReopened - positionOpen).Length() <= 1m ? 1m : 0m, 1m),
            Expect("reopening is remembered too", forgotten ? 1m : 0m, 1m),
            Expect("against the right edge of the screen, the plus still opens on the minus",
                (decimal)(markShutEdge - markOpenEdge).Length() <= 1m ? 1m : 0m, 1m),
            Expect("and the minus still comes back to it",
                (decimal)(markReopenedEdge - markOpenEdge).Length() <= 1m ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Every mark in the header is drawn, not typed. The paging arrows and the picker's caret were the characters
    /// U+25C0, U+25B6 and U+25BE, which draw as a hex-code box on a machine whose font lacks them - reported on Linux,
    /// invisible on Windows, and nothing about the source says which machine you are on. Polygons have no such
    /// dependency, so the guard worth keeping is that none of these controls has gone back to carrying text.
    ///
    /// The directions are checked because a drawn mark cannot be eyeballed in a log the way "left arrow says U+25C0"
    /// could, and the centring because a triangle is placed by the box it is given rather than by a font's line box -
    /// the same thing that made the minimize mark sit high when it was a character.
    ///
    /// Also prints whether this machine's font actually has those codepoints: the check that would have caught the bug,
    /// kept as a diagnostic rather than an assertion since the answer no longer changes what is drawn.
    /// </summary>
    private static async Task<bool> DrawnGlyphScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Marks are drawn, not typed': FAIL (no overlay in the scene tree)");
            return false;
        }

        // Open, or the arrows and picker it measures are hidden and sized to nothing.
        if (overlay.HarnessMinimized)
        {
            overlay.HarnessToggleMinimized();
        }

        await Settle();
        GD.Print($"[RdpsMeter] Self-test: font coverage of the old glyphs = {overlay.HarnessFontCoverage()}");

        string text = overlay.HarnessGlyphChromeText;
        (GlyphDirection prev, GlyphDirection next, GlyphDirection caret) = overlay.HarnessGlyphDirections;
        (Vector2 prevOff, Vector2 nextOff) = overlay.HarnessArrowOffCentre;
        (Rect2 caretBox, Rect2 picker) = overlay.HarnessCaretPlacement;

        return Report("Marks are drawn, not typed",
            Expect("no text left on the marks to need a font", text.Length, 0m),
            Expect("the left arrow points left", prev == GlyphDirection.Left ? 1m : 0m, 1m),
            Expect("the right arrow points right", next == GlyphDirection.Right ? 1m : 0m, 1m),
            Expect("the caret points down", caret == GlyphDirection.Down ? 1m : 0m, 1m),
            Expect("the left arrowhead is centred on its button",
                (decimal)prevOff.Length() <= 1m ? 1m : 0m, 1m),
            Expect("the right arrowhead is centred on its button",
                (decimal)nextOff.Length() <= 1m ? 1m : 0m, 1m),
            Expect("the caret is drawn inside the picker",
                picker.Encloses(caretBox) ? 1m : 0m, 1m));
    }

    /// <summary>
    /// The Blocked tab: its bar is the block a player provided that stopped something, its breakdown is the block
    /// tally rather than the damage one, and it is one of the meters the arrows reach - in a solo run as well as a
    /// party one, where it is the second of two rather than the third of three.
    /// </summary>
    private static async Task<bool> BlockedMeterScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Blocked tab': FAIL (no overlay in the scene tree)");
            return false;
        }

        MeterMode entered = OverlayLayout.LoadMode();
        var row = new RdpsRow
        {
            NetId = 1uL,
            Name = "Tester",
            ADps = 100m,
            Given = 30m,
            Received = 10m,
            Dealt = new List<(string, decimal, decimal)> { ("Strike", 100m, 25m) },
            GivenBy = new List<(string, ulong, decimal)> { ("VulnerablePower", 2uL, 30m) },
            ReceivedBy = new List<(string, ulong, decimal)> { ("FlankingPower", 3uL, 10m) },
            ABlock = 40m,
            BlockGiven = 12m,
            BlockReceived = 5m,
            Blocked = new List<(string, decimal, decimal)> { ("Defend", 40m, 5m) },
            BlockGivenBy = new List<(string, ulong, decimal)> { ("Dexterity Potion", 2uL, 12m) },
            BlockReceivedBy = new List<(string, ulong, decimal)> { ("Footwork", 3uL, 5m) },
        };

        // Walk round to Blocked from wherever the config left the meter; three steps reaches it from any of the three.
        for (int guard = 0; overlay.HarnessMode != MeterMode.Blocked && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        await Settle();
        decimal value = overlay.HarnessValue(row);
        (IReadOnlyList<string> Sections, bool SplitBars) blocked = overlay.HarnessBreakdown(row);
        string title = overlay.HarnessModeName(solo: false);
        string soloTitle = overlay.HarnessModeName(solo: true);
        MeterMode remembered = OverlayLayout.LoadMode();

        // Solo offers two meters, so one step lands on Blocked and one more comes back; a party run has three.
        overlay.HarnessStepMode(1, solo: true);
        MeterMode soloNext = overlay.HarnessMode;
        overlay.HarnessStepMode(1, solo: true);
        MeterMode soloBack = overlay.HarnessMode;
        overlay.HarnessStepMode(1);
        MeterMode partyNext = overlay.HarnessMode;

        OverlayLayout.SaveMode(entered);
        for (int guard = 0; overlay.HarnessMode != entered && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        OverlayLayout.SaveMode(entered);
        await Settle();

        return Report("Blocked tab",
            Expect("the bar is the block you provided", value, 47m),
            Expect("it itemizes block", blocked.Sections.Contains(Loc.T("section.block")) ? 1m : 0m, 1m),
            Expect("not damage", blocked.Sections.Contains(Loc.T("section.damage")) ? 0m : 1m, 1m),
            Expect("it lists block given", blocked.Sections.Contains(Loc.T("section.block.given")) ? 1m : 0m, 1m),
            Expect("it lists block received", blocked.Sections.Contains(Loc.T("section.block.received")) ? 1m : 0m, 1m),
            Expect("its bars carry the teammate segment", blocked.SplitBars ? 1m : 0m, 1m),
            Expect("titled", title == Loc.T("mode.block") ? 1m : 0m, 1m),
            Expect("titled the same alone", soloTitle == Loc.T("mode.block") ? 1m : 0m, 1m),
            Expect("the meter is remembered", remembered == MeterMode.Blocked ? 1m : 0m, 1m),
            Expect("solo pages off it", soloNext == MeterMode.Rdps ? 1m : 0m, 1m),
            Expect("and back to it", soloBack == MeterMode.Blocked ? 1m : 0m, 1m),
            Expect("a party wraps to rDPS", partyNext == MeterMode.Rdps ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Gains the dealer block under a named source. Nothing about a harness call stack says where block came from, so
    /// the name is supplied the way a potion supplies it in a real run - which is also the path a thrown Block Potion
    /// takes, and the only one that can name a gain no card explains.
    /// </summary>
    private static async Task Shield(Creature dealer, decimal amount, ulong netId, string source)
    {
        PotionSource.Begin(netId, source);
        await CreatureCmd.GainBlock(dealer, amount, BlockProps.card, null);
        PotionSource.End(netId);
    }

    /// <summary>
    /// A card of this player's, stamped as theirs. A detached fake player's deck cards start unowned, and ownership is
    /// what the block attribution reads to decide whose the block is, so it is set before the card is ever played.
    /// </summary>
    private static CardModel Owned(Player player)
    {
        CardModel card = player.Deck.Cards.First();
        if (card.Owner != player)
        {
            card.Owner = player;
        }

        return card;
    }

    /// <summary>
    /// A card being played, which is all a block gain needs to name itself and say whose it is. The index and count
    /// say where in a series of plays this one falls, which is the only thing that distinguishes a play a teammate's
    /// Tag Team bought from the card owner's own.
    /// </summary>
    private static CardPlay Play(CardModel card, Player player, Creature target, int index = 0, int count = 1)
    {
        return new CardPlay
        {
            Card = card,
            Player = player,
            Target = target,
            ResultPile = PileType.Discard,
            Resources = default,
            IsAutoPlay = false,
            PlayIndex = index,
            PlayCount = count,
        };
    }

    /// <summary>
    /// Overkill - the part of a killing blow the target was not alive to take - is not damage done, so it must not be
    /// counted, while damage block absorbed is and must be.
    ///
    /// Unlike the other scenarios this hands the settled result to the ledger directly instead of landing a real hit,
    /// because a real one would have to kill: the harness fight has a single enemy, killing it ends the combat, and
    /// CreatureCmd.Damage only runs the hooks the ledger listens on while a combat is in progress - so every scenario
    /// after the kill would silently record nothing. The funnel that produces a DamageResult is already covered by
    /// every other scenario; what needs pinning here is only how ApplyHit adds the three parts up.
    /// </summary>
    private static async Task<bool> OverkillScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        // 20 swung at a target with 4 HP: 4 lands, 16 is wasted.
        CombatLedger.Current.ApplyHit(
            Swing(enemy, you, 20m),
            new DamageResult(enemy, DamageProps.card) { UnblockedDamage = 4, OverkillDamage = 16 });

        bool wasted = Report("Overkill (excess past the kill is not counted)",
            Expect("aDPS", CombatLedger.Current.DealtWith(you, NoCard), 4m));

        // The same killing blow into 5 block: the 5 counts, the 16 still does not.
        CombatLedger.Current.Reset();
        CombatLedger.Current.ApplyHit(
            Swing(enemy, you, 25m),
            new DamageResult(enemy, DamageProps.card) { UnblockedDamage = 4, OverkillDamage = 16, BlockedDamage = 5 });

        bool withBlock = Report("Overkill through block (block counts, overkill does not)",
            Expect("aDPS", CombatLedger.Current.DealtWith(you, NoCard), 9m));

        return wasted && withBlock;
    }

    /// <summary>An unbuffed swing by <paramref name="you"/> for <paramref name="total"/>, with no teammate share.</summary>
    private static HitAttribution Swing(Creature enemy, ulong you, decimal total, string card = NoCard)
    {
        return new HitAttribution
        {
            Target = enemy,
            Total = total,
            DealerNetId = you,
            DealerCard = card,
            DealerPreBlock = total,
            Externals = Array.Empty<ExternalContribution>(),
        };
    }

    /// <summary>
    /// The window holds one width whatever it is showing - the default one here, since the harness puts the layout back
    /// to its defaults first; the grip moving it is ResizeGripScenario's business. The expected width is written out
    /// here rather than read back from the overlay's own constant, so that changing the constant fails this instead of
    /// moving both together.
    ///
    /// Note what this can and cannot see: the harness plays solo, so it exercises the breakdown layout only. The
    /// party-table layout the other players get is not reachable from here.
    /// </summary>
    private static async Task<bool> OverlayWidthScenario(Creature dealer, Creature enemy)
    {
        const decimal expected = 320m;

        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Overlay width is fixed': FAIL (no overlay in the scene tree)");
            return false;
        }

        await Prep(dealer, enemy);
        await Settle();
        decimal empty = (decimal)overlay.HarnessPanelWidth;

        CombatLedger.Current.ApplyHit(
            Swing(enemy, dealer.Player!.NetId, 999999m, "A card name far longer than the row could ever show"),
            new DamageResult(enemy, DamageProps.card) { UnblockedDamage = 999999 });
        await Settle();
        decimal stretched = (decimal)overlay.HarnessPanelWidth;

        return Report("Overlay width is fixed",
            Expect("empty width", empty, expected),
            Expect("width with oversized content", stretched, expected));
    }

    /// <summary>
    /// The corner grip: sideways sets the width, which no content moves afterwards; up caps the lines, folding the rest
    /// into "+N more" carrying their combined number; dragging back down past the content hands the height back to it.
    /// Solo, so it is the breakdown body being capped - the party table folds its rows the same way but is not reachable
    /// from a one-player harness.
    /// </summary>
    private static async Task<bool> ResizeGripScenario(Creature dealer, Creature enemy)
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Resize grip': FAIL (no overlay in the scene tree)");
            return false;
        }

        if (overlay.HarnessMinimized)
        {
            overlay.HarnessToggleMinimized();
        }

        // On a damage meter, since the hits below are damage. Stepping saves the meter, so it is stepped back after.
        MeterMode startMode = overlay.HarnessMode;
        while (overlay.HarnessMode == MeterMode.Blocked)
        {
            overlay.HarnessStepMode(1, solo: true);
        }

        overlay.HarnessPlace(new Vector2(200f, 150f));
        await Prep(dealer, enemy);
        string[] cards = { "Grip One", "Grip Two", "Grip Three", "Grip Four", "Grip Five", "Grip Six" };
        for (int i = 0; i < cards.Length; i++)
        {
            int amount = 60 - 10 * i;
            CombatLedger.Current.ApplyHit(
                Swing(enemy, dealer.Player!.NetId, amount, cards[i]),
                new DamageResult(enemy, DamageProps.card) { UnblockedDamage = amount });
        }

        await Settle();
        int openLines = overlay.HarnessBodyLines().Count;
        bool gripShown = overlay.HarnessGripVisible;
        bool gearShown = overlay.HarnessGearVisible;

        // 80px wider, and three lines' worth up from six: three lines, the last of them the fold.
        overlay.HarnessDragGrip(new Vector2(80f, -3f * 24f));
        await Settle();
        decimal width = (decimal)overlay.HarnessPanelWidth;
        decimal tooltipWidth = (decimal)overlay.HarnessTooltipWidth;
        IReadOnlyList<(string Name, string Value)> capped = overlay.HarnessBodyLines();
        (string Name, string Value) fold = capped.LastOrDefault();

        // A huge hit while capped and widened: neither the width nor the line count may move.
        CombatLedger.Current.ApplyHit(
            Swing(enemy, dealer.Player!.NetId, 999999m, "A card name far longer than the row could ever show"),
            new DamageResult(enemy, DamageProps.card) { UnblockedDamage = 999999 });
        await Settle();
        decimal widthAfterHit = (decimal)overlay.HarnessPanelWidth;
        int cappedAfterHit = overlay.HarnessBodyLines().Count;

        // Back down past everything there is: the cap goes and the body shows all seven sources again.
        overlay.HarnessDragGrip(new Vector2(0f, 10f * 24f));
        await Settle();
        int? capAfterRelease = overlay.HarnessMaxLines;
        int releasedLines = overlay.HarnessBodyLines().Count;

        // Collapsed, the grip and gear go with the body.
        overlay.HarnessToggleMinimized();
        await Settle();
        bool gripShut = overlay.HarnessGripVisible;
        bool gearShut = overlay.HarnessGearVisible;
        overlay.HarnessToggleMinimized();

        overlay.HarnessUseDefaultLayout();
        await Settle();
        decimal resetWidth = (decimal)overlay.HarnessPanelWidth;
        while (overlay.HarnessMode != startMode)
        {
            overlay.HarnessStepMode(1, solo: true);
        }

        GD.Print($"[RdpsMeter] Self-test: capped body reads {string.Join(" / ", capped.Select(l => $"{l.Name} {l.Value}"))}");

        return Report("Resize grip",
            Expect("uncapped, every source has a line", openLines, 6m),
            Expect("the grip is up", gripShown ? 1m : 0m, 1m),
            Expect("the gear is up", gearShown ? 1m : 0m, 1m),
            Expect("dragged 80px wider", width, 400m),
            Expect("the breakdown popup follows", tooltipWidth, 400m),
            Expect("capped at three lines", capped.Count, 3m),
            Expect("the last is the fold", fold.Name == Loc.T("more", 4) ? 1m : 0m, 1m),
            Expect("carrying the four it hides", decimal.TryParse(fold.Value, out decimal folded) ? folded : -1m, 100m),
            Expect("content does not widen it", widthAfterHit, 400m),
            Expect("nor lengthen it", cappedAfterHit, 3m),
            Expect("dragging past the content uncaps it", capAfterRelease.HasValue ? 1m : 0m, 0m),
            Expect("and every source is back", releasedLines, 7m),
            Expect("collapsed, no grip", gripShut ? 1m : 0m, 0m),
            Expect("collapsed, no gear", gearShut ? 1m : 0m, 0m),
            Expect("reset to the default width", resetWidth, 320m));
    }

    /// <summary>
    /// A saved position that is not a number. Godot answers "is the mouse over this?" with yes everywhere for a control
    /// placed at NaN, so the resize grip took the whole screen - every click, and its resize cursor - from launch, and
    /// because the config outlives the mod, reinstalling did not help.
    /// </summary>
    private static async Task<bool> BrokenPositionScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Broken saved position': FAIL (no overlay in the scene tree)");
            return false;
        }

        overlay.HarnessPlace(new Vector2(200f, 150f));
        await Settle();
        bool healthyGrip = overlay.HarnessGripHoveredAt(new Vector2(900f, 700f));

        OverlayLayout.HarnessWriteRawPosition(new Vector2(float.NaN, float.NaN));
        overlay.HarnessRestorePosition();
        await Settle();
        bool finite = overlay.HarnessPanelPosition.IsFinite();
        bool brokenGrip = overlay.HarnessGripHoveredAt(new Vector2(900f, 700f));

        // Nor may one be written: what was saved before stays.
        OverlayLayout.SavePosition(new Vector2(200f, 150f));
        OverlayLayout.SavePosition(new Vector2(float.NaN, 150f));
        Vector2? kept = OverlayLayout.LoadPosition();

        // A drag that hands over a mouse position that is not a number leaves the window alone.
        overlay.HarnessPlace(new Vector2(200f, 150f));
        float widthBefore = overlay.HarnessPanelWidth;
        overlay.HarnessDragGrip(new Vector2(float.NaN, float.NaN));
        await Settle();
        bool widthKept = overlay.HarnessPanelWidth == widthBefore;
        overlay.HarnessUseDefaultLayout();
        overlay.HarnessPlace(new Vector2(200f, 150f));
        await Settle();

        return Report("Broken saved position",
            Expect("a healthy grip is only in its corner", healthyGrip ? 1m : 0m, 0m),
            Expect("the window lands somewhere real", finite ? 1m : 0m, 1m),
            Expect("the grip does not cover the screen", brokenGrip ? 1m : 0m, 0m),
            Expect("a broken position is never saved", kept == new Vector2(200f, 150f) ? 1m : 0m, 1m),
            Expect("a broken drag changes nothing", widthKept ? 1m : 0m, 1m));
    }

    /// <summary>Waits for the overlay to redraw and its containers to re-sort, which Godot defers by a frame.</summary>
    private static async Task Settle()
    {
        if (Engine.GetMainLoop() is SceneTree tree)
        {
            for (int i = 0; i < 3; i++)
            {
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
    }

    /// <summary>
    /// A teammate plays Coordinate on the dealer - the ally-targeted card that grants Strength. Coordinate's own
    /// power modifies no damage: like every TemporaryStrengthPower it re-applies a real StrengthPower internally,
    /// passing the applier through, and that inner power is what the damage funnel sees. This pins the two-step path,
    /// which the direct StrengthScenario above does not cover: the credit must still land on the player who played
    /// the card, not on the dealer who is merely holding the buff.
    /// </summary>
    private static async Task<bool> CoordinateScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        // The card is passed as the source exactly as Coordinate's own OnPlay does, since that is what lets the
        // credit be named after the card rather than the Strength pool it stacks into.
        CardModel coordinate = ModelDb.Card<Coordinate>();
        await PowerCmd.Apply<CoordinatePower>(ctx, dealer, 3m, applier2, coordinate);
        LogShares("Strength (granted by Coordinate)", dealer.GetPower<StrengthPower>());
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        string name = coordinate.TitleLocString.GetFormattedText();
        CombatLedger l = CombatLedger.Current;
        return Report("Coordinate (teammate's ally-targeted Strength card)",
            Expect("aDPS", l.DealtWith(you, NoCard), 9m),
            Expect("recv <-2", l.ReceivedFrom(you, name, 2uL), 3m),
            Expect("given 2->you", l.GivenTo(2uL, name, you), 3m));
    }

    /// <summary>
    /// A teammate throws a Flex Potion onto the dealer. A thrown buff potion reaches the same two-step path as
    /// Coordinate (FlexPotionPower is a TemporaryStrengthPower), but by a different route - the potion applies it
    /// with the drinker as applier - so the damage the buff adds must be credited to whoever threw it.
    /// </summary>
    private static async Task<bool> FlexPotionScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        // A potion carries no card source, so its name reaches the ledger through the potion-being-resolved window
        // that PotionModel.OnUseWrapper opens in real play; the harness opens the same window by hand.
        string name = ModelDb.Potion<FlexPotion>().Title.GetFormattedText();
        PotionSource.Begin(2uL, name);
        try
        {
            await PowerCmd.Apply<FlexPotionPower>(ctx, dealer, 5m, applier2, null);
        }
        finally
        {
            PotionSource.End(2uL);
        }

        LogShares("Strength (granted by Flex Potion)", dealer.GetPower<StrengthPower>());
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        CombatLedger l = CombatLedger.Current;
        return Report("Flex Potion (thrown by a teammate)",
            Expect("aDPS", l.DealtWith(you, NoCard), 11m),
            Expect("recv <-2", l.ReceivedFrom(you, name, 2uL), 5m),
            Expect("given 2->you", l.GivenTo(2uL, name, you), 5m));
    }

    /// <summary>
    /// The dealer's own Strength and a teammate's Coordinate stack on one power instance. Only the teammate's share
    /// may move on the meter - the dealer's own stacks are their own damage - so this pins the split that a shared
    /// instance makes possible: 2 of the 5 additive belong to the teammate, 3 stay with the dealer.
    /// </summary>
    private static async Task<bool> MixedStrengthScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        CardModel coordinate = ModelDb.Card<Coordinate>();
        await PowerCmd.Apply<StrengthPower>(ctx, dealer, 3m, dealer, null);
        await PowerCmd.Apply<CoordinatePower>(ctx, dealer, 2m, applier2, coordinate);
        LogShares("Strength (own 3 + teammate 2)", dealer.GetPower<StrengthPower>());
        await HarnessDamage(ctx, new[] { enemy }, 6m, DamageProps.card, dealer, null, null);

        // The two shares of one Strength instance are credited separately: the teammate's under the card that granted
        // it, the dealer's own not at all - it never leaves them.
        string name = coordinate.TitleLocString.GetFormattedText();
        CombatLedger l = CombatLedger.Current;
        return Report("Strength split between the dealer and a teammate",
            Expect("aDPS", l.DealtWith(you, NoCard), 11m),
            Expect("recv <-2", l.ReceivedFrom(you, name, 2uL), 2m),
            Expect("given 2->you", l.GivenTo(2uL, name, you), 2m),
            Expect("no self-credit", l.ReceivedFrom(you, "Strength", you), 0m));
    }

    /// <summary>
    /// Two appliers stack Poison 3:2 onto the enemy, then the enemy's poison ticks. Poison has no dealer, so the
    /// whole effective tick (5) is the appliers' own damage, split pro-rata by stacks: 3 to NetId 2, 2 to NetId 3.
    /// </summary>
    private static async Task<bool> PoisonScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<PoisonPower>(ctx, enemy, 3m, applier2, null);
        await PowerCmd.Apply<PoisonPower>(ctx, enemy, 2m, applier3, null);

        PoisonPower? poison = enemy.GetPower<PoisonPower>();
        LogShares("Poison", poison);
        if (poison != null)
        {
            await poison.AfterSideTurnStart(enemy.Side, new[] { enemy }, enemy.CombatState!);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Poison pro-rata",
            Expect("2 aDPS Poison", l.DealtWith(2uL, "Poison"), 3m),
            Expect("3 aDPS Poison", l.DealtWith(3uL, "Poison"), 2m));
    }

    /// <summary>
    /// A teammate poisons the enemy for 4 while the dealer holds Accelerant 1, so poison ticks twice: the natural
    /// tick (4) belongs to the poison applier, the Accelerant-forced extra tick (3, after the decrement) belongs to
    /// the Accelerant holder.
    /// </summary>
    private static async Task<bool> PoisonAccelerantScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<PoisonPower>(ctx, enemy, 4m, applier2, null);
        await PowerCmd.Apply<AccelerantPower>(ctx, dealer, 1m, dealer, null);

        PoisonPower? poison = enemy.GetPower<PoisonPower>();
        if (poison != null)
        {
            await poison.AfterSideTurnStart(enemy.Side, new[] { enemy }, enemy.CombatState!);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Poison + Accelerant",
            Expect("2 aDPS (base tick)", l.DealtWith(2uL, "Poison"), 4m),
            Expect("you aDPS (accel tick)", l.DealtWith(you, "Poison"), 3m));
    }

    /// <summary>
    /// A teammate throws Powdered Demise at the enemy for 9. Demise deals dealer-less unblockable damage at side-turn
    /// end, which the game cannot attribute; the removed HP must be booked as the applier's own aDPS.
    /// </summary>
    private static async Task<bool> DemiseScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<DemisePower>(ctx, enemy, 9m, applier2, null);

        DemisePower? demise = enemy.GetPower<DemisePower>();
        LogShares("Demise", demise);
        if (demise != null)
        {
            await demise.AfterSideTurnEnd(ctx, enemy.Side, new[] { enemy });
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Demise",
            Expect("2 aDPS Demise", l.DealtWith(2uL, "Demise"), 9m));
    }

    /// <summary>
    /// A teammate puts Magic Bomb 8 on the enemy. Magic Bomb damages the enemy it sits on at that enemy's side-turn
    /// end, dealt with the enemy as dealer - so the counterfactual engine drops it; the removed HP must be booked as
    /// the applier's own aDPS, named by the power.
    /// </summary>
    private static async Task<bool> MagicBombScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<MagicBombPower>(ctx, enemy, 8m, applier2, null);

        MagicBombPower? bomb = enemy.GetPower<MagicBombPower>();
        LogShares("MagicBomb", bomb);
        if (bomb != null)
        {
            await bomb.AfterSideTurnEnd(ctx, enemy.Side, new[] { enemy });
        }

        CombatLedger l = CombatLedger.Current;
        string name = bomb?.Title.GetFormattedText() ?? "Magic Bomb";
        return Report("Magic Bomb",
            Expect("2 aDPS Magic Bomb", l.DealtWith(2uL, name), 8m));
    }

    /// <summary>
    /// A teammate strangles the enemy for 7, then plays one of their own cards. Strangle deals dealer-less
    /// unblockable damage to the enemy after that card resolves, which must be booked as the applier's own aDPS.
    /// Driven by invoking the power's card-played hooks with a card owned by the applier, exactly as a real play does.
    /// </summary>
    private static async Task<bool> StrangleScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<StranglePower>(ctx, enemy, 7m, applier2, null);

        StranglePower? strangle = enemy.GetPower<StranglePower>();
        LogShares("Strangle", strangle);
        if (strangle != null)
        {
            // A detached fake player's deck cards start unowned; Strangle only fires on a card owned by its applier,
            // so stamp ownership first.
            CardModel card = applier2.Player!.Deck.Cards.First();
            if (card.Owner != applier2.Player)
            {
                card.Owner = applier2.Player;
            }

            var cardPlay = new CardPlay
            {
                Card = card,
                Player = applier2.Player!,
                Target = enemy,
                ResultPile = PileType.Discard,
                Resources = default,
                IsAutoPlay = false,
                PlayIndex = 0,
                PlayCount = 1,
            };
            await strangle.BeforeCardPlayed(cardPlay);
            await strangle.AfterCardPlayed(ctx, cardPlay);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Strangle",
            Expect("2 aDPS Strangle", l.DealtWith(2uL, "Strangle"), 7m));
    }

    /// <summary>
    /// The dealer holds Haunt 6 and plays a Soul, which deals dealer-less unblockable damage to a random enemy. It is
    /// the dealer's own damage, so it must be booked as their aDPS regardless of which enemy the roll picks.
    /// </summary>
    private static async Task<bool> HauntScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<HauntPower>(ctx, dealer, 6m, dealer, null);

        HauntPower? haunt = dealer.GetPower<HauntPower>();
        LogShares("Haunt", haunt);
        if (haunt != null)
        {
            CardModel soul = enemy.CombatState!.CreateCard(ModelDb.Card<Soul>(), dealer.Player!);
            var cardPlay = new CardPlay
            {
                Card = soul,
                Player = dealer.Player!,
                Target = enemy,
                ResultPile = PileType.Discard,
                Resources = default,
                IsAutoPlay = false,
                PlayIndex = 0,
                PlayCount = 1,
            };
            await haunt.AfterCardPlayed(ctx, cardPlay);
        }

        CombatLedger l = CombatLedger.Current;
        return Report("Haunt",
            Expect("you aDPS Haunt", l.DealtWith(you, "Haunt"), 6m));
    }

    /// <summary>
    /// Tag Team: a teammate marks the enemy, and the dealer's next attack at it plays twice. The extra play is a
    /// whole further hit rather than a bigger one, so it carries no modifier the counterfactual engine can credit -
    /// Tag Team changes a play count, and the modifier list Hook.ModifyDamageInternal builds never mentions it. The
    /// credit therefore has to be moved by play index instead, which is what this asserts.
    ///
    /// Both plays of a 6-damage attack are swung. The first is the dealer's own and stays theirs; the second is the
    /// one the mark bought, so all 6 of it is credited to the teammate who played Tag Team. The first play is the
    /// negative control: crediting the card rather than the play would hand the teammate both, and the two are
    /// indistinguishable in a scenario that swings only once.
    ///
    /// Then the same again for the block half, which travels an entirely separate funnel: block is credited from
    /// BlockAttributionEngine's base strand rather than from a modifier list, so the damage half passing says nothing
    /// about it. Both plays grant 5 and a 10-damage hit spends the lot, which is what puts the block on the meter at
    /// all - a gain that is never hit is worth nothing and is never booked.
    /// </summary>
    private static async Task<bool> TagTeamScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<TagTeamPower>(ctx, enemy, 1m, applier2, null);

        // A card out of the dealer's own deck rather than a named class: the starting decks are per-character, and
        // any of their attacks is what Tag Team doubles.
        CardModel? attack = dealer.Player!.Deck.Cards
            .FirstOrDefault(c => c.Type == CardType.Attack && c.TargetType == TargetType.AnyEnemy);
        if (attack == null)
        {
            return Report("Tag Team", Expect("an attack in the deck", 0m, 1m));
        }

        if (attack.Owner != dealer.Player)
        {
            attack.Owner = dealer.Player!;
        }

        // The real entry point the game calls once per play loop, so the mod sees the grant exactly as it does in a
        // fight - including the prefix that clears any previous one.
        int playCount = Hook.ModifyCardPlayCount(enemy.CombatState!, attack, 1, enemy, out List<AbstractModel> _);

        for (int i = 0; i < playCount; i++)
        {
            await HarnessDamage(
                ctx, new[] { enemy }, 6m, DamageProps.card, dealer, attack, Play(attack, dealer.Player!, enemy, i, playCount));
        }

        // Printed rather than compared against the same expression: the row takes its name from the game's own card
        // title, and a test that recomputed it would agree with itself whatever the game said.
        string tagTeam = ModelDb.Card<TagTeam>().TitleLocString.GetFormattedText();
        string attackName = attack.TitleLocString.GetFormattedText();
        GD.Print($"[RdpsMeter] Tag Team: {playCount} play(s) of '{attackName}', credited as '{tagTeam}'");

        CombatLedger l = CombatLedger.Current;
        bool dealt = Report("Tag Team (damage)",
            Expect("play count", playCount, 2m),
            Expect("you aDPS", l.DealtWith(you, attackName), 12m),
            Expect("given 2->you", l.GivenTo(2uL, tagTeam, you), 6m),
            Expect("recv <-2", l.ReceivedFrom(you, tagTeam, 2uL), 6m));

        // The same mark against an attack that also grants block. Both plays grant 5, and a 10-damage hit spends all
        // of it - block only reaches the meter when something hits it. Your own 5 goes first, so the 5 that stops the
        // rest of the hit is the one the mark bought.
        await Prep(dealer, enemy);
        await PowerCmd.Apply<TagTeamPower>(ctx, enemy, 1m, applier2, null);
        int blockPlays = Hook.ModifyCardPlayCount(enemy.CombatState!, attack, 1, enemy, out List<AbstractModel> _);

        for (int i = 0; i < blockPlays; i++)
        {
            await CreatureCmd.GainBlock(
                dealer, 5m, BlockProps.card, Play(attack, dealer.Player!, dealer, i, blockPlays));
        }

        await HarnessDamage(ctx, new[] { dealer }, 10m, DamageProps.card, enemy, null, null);

        bool blocked = Report("Tag Team (block)",
            Expect("play count", blockPlays, 2m),
            Expect("your own 5 goes first", l.BlockedWith(you, attackName), 5m),
            Expect("then the 5 they bought", l.BlockedWith(you, tagTeam), 5m),
            Expect("given 2->you", l.BlockGivenTo(2uL, tagTeam, you), 5m),
            Expect("you stopped 5", l.RBlockOf(you), 5m),
            Expect("they stopped 5", l.RBlockOf(2uL), 5m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return dealt && blocked;
    }

    /// <summary>
    /// A card you make for a teammate is yours: what it deals, and the block it grants, are credited to you rather
    /// than to the player holding it.
    ///
    /// Blade Symphony puts two Shivs in every ally's hand; Largesse hands one ally a colourless card. Neither is a
    /// modifier - the card simply exists where it did not - so the counterfactual engine has nothing in the modifier
    /// list to remove, the same blind spot Tag Team has. What the gift is worth is the whole play, less whatever
    /// other teammates' buffs took of it.
    ///
    /// The two cards reach the giver by different routes and both are driven here. Largesse passes itself as the
    /// generating hook's creator, so the giver is read straight off it. Blade Symphony passes none, and
    /// Shiv.CreateInHand then defaults it to the *receiving* player, so the hook reports the person being handed the
    /// Shiv as the person who made it; the giver has to come from who else is mid-play. Covering one route says
    /// nothing about the other.
    ///
    /// Three negative controls on the damage half. A Shiv the giver made for themselves stays their own work - Blade
    /// Symphony hands them to every ally including the player who plays it, so this is the common case, not an edge
    /// one. The gifted Shiv is thrown after the giving play has finished, because the credit rides the card and not a
    /// window of time: a Shiv held for three turns is still the giver's when it is finally thrown. And a teammate's play
    /// left open on a choice is no gift: Burning Pact waits on its exhaust pick while the game runs the dealer's own
    /// Blade Dance, whose Shivs reach the hook looking exactly like Blade Symphony's. Only the action the game is
    /// executing tells them apart, so the scenario sets it as the executor would.
    /// </summary>
    private static async Task<bool> GiftedCardScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;
        ICombatState combat = enemy.CombatState!;

        // The real hooks that bracket a card play, so the mod learns who is generating cards exactly as it does in a
        // fight.
        CardModel symphony = CardOwnedBy<BladeSymphony>(applier2);
        CardPlay giving = Play(symphony, applier2.Player!, dealer);
        await Hook.BeforeCardPlayed(combat, giving);

        CardModel gifted = CardOwnedBy<Shiv>(dealer);
        CardModel theirOwn = CardOwnedBy<Shiv>(applier2);
        await WhileExecuting(symphony, async () =>
        {
            await Hook.AfterCardGeneratedForCombat(combat, gifted, dealer.Player!);
            await Hook.AfterCardGeneratedForCombat(combat, theirOwn, applier2.Player!);
        });
        await Hook.AfterCardPlayed(combat, ctx, giving);

        CardModel pact = CardOwnedBy<BurningPact>(applier2);
        CardPlay pondering = Play(pact, applier2.Player!, applier2);
        await Hook.BeforeCardPlayed(combat, pondering);
        CardModel dance = CardOwnedBy<BladeDance>(dealer);
        CardPlay dancing = Play(dance, dealer.Player!, dealer);
        await Hook.BeforeCardPlayed(combat, dancing);
        CardModel yourOwn = CardOwnedBy<Shiv>(dealer);
        await WhileExecuting(dance, () => Hook.AfterCardGeneratedForCombat(combat, yourOwn, dealer.Player!));
        await Hook.AfterCardPlayed(combat, ctx, dancing);
        await Hook.AfterCardPlayed(combat, ctx, pondering);

        await HarnessDamage(
            ctx, new[] { enemy }, 4m, DamageProps.card, dealer, gifted, Play(gifted, dealer.Player!, enemy));
        await HarnessDamage(
            ctx, new[] { enemy }, 4m, DamageProps.card, applier2, theirOwn, Play(theirOwn, applier2.Player!, enemy));
        await HarnessDamage(
            ctx, new[] { enemy }, 4m, DamageProps.card, dealer, yourOwn, Play(yourOwn, dealer.Player!, enemy));

        // Printed rather than compared against the same expression: the rows take their names from the game's own
        // card titles, and a test that recomputed them would agree with itself whatever the game said.
        string bladeSymphony = symphony.TitleLocString.GetFormattedText();
        string burningPact = pact.TitleLocString.GetFormattedText();
        string shiv = gifted.TitleLocString.GetFormattedText();
        GD.Print($"[RdpsMeter] Gifted card: '{shiv}' credited as '{bladeSymphony}'");

        CombatLedger l = CombatLedger.Current;
        bool dealt = Report("Blade Symphony (damage)",
            Expect("you aDPS", l.DealtWith(you, shiv), 8m),
            Expect("given 2->you", l.GivenTo(2uL, bladeSymphony, you), 4m),
            Expect("recv <-2", l.ReceivedFrom(you, bladeSymphony, 2uL), 4m),
            Expect("their own shiv is theirs", l.DealtWith(2uL, shiv), 4m),
            Expect("and is given to nobody", l.GivenTo(2uL, bladeSymphony, 2uL), 0m),
            Expect("an open Burning Pact gave nothing", l.ReceivedFrom(you, burningPact, 2uL), 0m));

        // The block half travels an entirely separate funnel - block is credited from BlockAttributionEngine's base
        // strand rather than from a modifier list - so the damage half passing says nothing about it. Largesse hands
        // over Finesse, the dealer gains its 5, and a 5-damage hit spends the lot: a gain that is never hit is worth
        // nothing and is never booked.
        await Prep(dealer, enemy);
        CardModel largesse = CardOwnedBy<Largesse>(applier2);
        CardPlay handing = Play(largesse, applier2.Player!, dealer);
        await Hook.BeforeCardPlayed(combat, handing);

        CardModel handed = CardOwnedBy<Finesse>(dealer);
        await Hook.AfterCardGeneratedForCombat(combat, handed, applier2.Player!);
        await Hook.AfterCardPlayed(combat, ctx, handing);

        await CreatureCmd.GainBlock(dealer, 5m, BlockProps.card, Play(handed, dealer.Player!, dealer));
        await HarnessDamage(ctx, new[] { dealer }, 5m, DamageProps.card, enemy, null, null);

        string largesseName = largesse.TitleLocString.GetFormattedText();
        bool blocked = Report("Largesse (block)",
            Expect("the strand is the giver's", l.BlockedWith(you, largesseName), 5m),
            Expect("given 2->you", l.BlockGivenTo(2uL, largesseName, you), 5m),
            Expect("they stopped 5", l.RBlockOf(2uL), 5m),
            Expect("you stopped none", l.RBlockOf(you), 0m),
            Expect("no HP lost", dealer.CurrentHp, dealer.MaxHp));

        return dealt && blocked;
    }

    /// <summary>
    /// Doom is not damage - it instakills - so the HP it removes is credited to whoever owns the stacks, split by
    /// stack count. Two appliers stack it directly, 20 and 10, and the dealer's own Underworld converts a teammate's
    /// 10-damage swing into 10 more: 40 Doom owned 20:10:10, so an enemy set to 20 HP splits 10 : 5 : 5.
    ///
    /// The Underworld arm is why there is a third contributor rather than the two the split needs. Underworld turns a
    /// *teammate's* damage into stacks of its own owner's, so its stacks must be credited to the player who played
    /// the card and never to the player whose hit generated them - and it reaches PowerCmd.Apply from inside the
    /// damage funnel's own AfterDamageGiven, a route no other Doom source takes. It is folded into this scenario
    /// rather than given one of its own because only one scenario can kill the enemy: the kill ends the combat, after
    /// which nothing later records anything.
    ///
    /// Run last, because it kills the target.
    /// </summary>
    private static async Task<bool> DoomScenario(
        NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2, Creature applier3)
    {
        await Prep(dealer, enemy);
        ulong you = dealer.Player!.NetId;

        await PowerCmd.Apply<DoomPower>(ctx, enemy, 20m, applier2, null);
        await PowerCmd.Apply<DoomPower>(ctx, enemy, 10m, applier3, null);

        await PowerCmd.Apply<UnderworldPower>(ctx, dealer, 1m, dealer, null);
        UnderworldPower? underworld = dealer.GetPower<UnderworldPower>();
        if (underworld != null)
        {
            await underworld.AfterDamageGiven(
                ctx,
                applier2,
                new DamageResult(enemy, DamageProps.card) { UnblockedDamage = 10 },
                DamageProps.card,
                enemy,
                null);
        }

        await CreatureCmd.SetCurrentHp(enemy, 20m);

        DoomPower? doom = enemy.GetPower<DoomPower>();
        LogShares("Doom", doom);
        await DoomPower.DoomKill(new[] { enemy });

        CombatLedger l = CombatLedger.Current;
        return Report("Doom",
            Expect("Underworld applied", underworld == null ? 0m : 1m, 1m),
            Expect("2 aDPS Doom", l.DealtWith(2uL, "Doom"), 10m),
            Expect("3 aDPS Doom", l.DealtWith(3uL, "Doom"), 5m),
            Expect("you aDPS Doom (via Underworld)", l.DealtWith(you, "Doom"), 5m));
    }

    /// <summary>
    /// The reworked Outbreak, which 0.110.0 turned from a power into a skill. It applies Poison to every enemy and
    /// then calls PoisonPower.Trigger() on each of them immediately, rather than waiting for a turn to start.
    ///
    /// That direct call is the whole point of the scenario. Poison damage is dealer-less and unblockable, so it is
    /// attributed only from the context the mod opens when a tick sequence begins; through 0.109.1 that context was
    /// bracketed onto AfterSideTurnStart, which this route never touches. Without a bracket on Trigger itself the
    /// card's entire payload lands as nobody's damage - not merely mislabelled, but absent from the meter.
    ///
    /// The poison is applied by a teammate so the credit has somewhere to go other than the dealer, which is what
    /// makes the failure visible: an unattributed tick would leave applier2's total at zero.
    /// </summary>
    private static async Task<bool> OutbreakScenario(NoOpChoiceContext ctx, Creature dealer, Creature enemy, Creature applier2)
    {
        await Prep(dealer, enemy);

        await PowerCmd.Apply<PoisonPower>(ctx, enemy, 9m, applier2, null);
        PoisonPower? poison = enemy.GetPower<PoisonPower>();
        if (poison == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Outbreak': FAIL (poison did not apply)");
            return false;
        }

        LogShares("Poison", poison);
        GD.Print("[RdpsMeter] Self-test: Outbreak triggers poison directly, off any turn boundary");

        // What the card does: trigger the poison there and then, with no turn starting.
        await poison.Trigger();

        CombatLedger l = CombatLedger.Current;
        return Report("Outbreak (poison triggered off a turn boundary)",
            Expect("credited to whoever applied the poison", l.DealtWith(2uL, "Poison"), 9m),
            Expect("nothing left unnamed", l.DealtWith(dealer.Player!.NetId, NoCard), 0m));
    }

    /// <summary>
    /// The fight-picker labels: a single enemy keeps its full name (pluralized when there are several), while a mix is
    /// shortened toughest-first to about the length of one name so the dropdown stays readable.
    /// </summary>
    /// <summary>
    /// The meter must open on whichever of Total/Live the player last picked (Total if never), not on a fight or a
    /// hard-coded default. Reads the caption off the live overlay once the harness is in a fight, so it covers the view
    /// the picker is built with and the one a new run resets it to - the two places a default could regress
    /// independently. Compared against the saved preference so the scenario passes whichever the tester left it on.
    /// </summary>
    private static bool DefaultViewScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Opens on the saved view': FAIL (no overlay in the scene tree)");
            return false;
        }

        string expected = overlay.HarnessPreferredCaption;
        string actual = overlay.HarnessPickerCaption;
        bool ok = actual == expected;
        GD.Print($"[RdpsMeter] Scenario 'Opens on the saved view': {(ok ? "PASS" : "FAIL")}");
        if (!ok)
        {
            GD.Print($"[RdpsMeter]     picker caption: got '{actual}', expected '{expected}'");
        }

        return ok;
    }

    private static bool FightLabelScenario()
    {
        var cases = new (string[] Enemies, string Expected)[]
        {
            (new[] { "Nibbit" }, "Nibbit"),
            (new[] { "Cubex Construct" }, "Cubex Construct"),
            (new[] { "Acid Slime", "Acid Slime", "Acid Slime" }, "Acid Slimes"),
            (new[] { "Shrinker Beetle", "Fungi Beast" }, "Beetle & Beast"),
            (new[] { "Cubex Construct", "Red Louse", "Fungi Beast" }, "Construct +2"),
            (Array.Empty<string>(), "Combat"),
        };

        bool ok = true;
        foreach ((string[] enemies, string expected) in cases)
        {
            string actual = FightLabel.From(enemies);
            if (actual != expected)
            {
                ok = false;
                GD.Print($"[RdpsMeter]     FightLabel [{string.Join(", ", enemies)}]: got '{actual}', expected '{expected}'");
            }
        }

        GD.Print($"[RdpsMeter] Scenario 'Fight labels': {(ok ? "PASS" : "FAIL")}");
        return ok;
    }

    /// <summary>
    /// The run's saved breakdown must survive a JSON round-trip byte-for-byte: serializing the live ledger, parsing it
    /// back, and re-serializing must reproduce the same combats and totals. Runs last, over whatever the scenarios left
    /// in the active combat, so it exercises real card/effect/name entries rather than a hand-built stub.
    /// </summary>
    private static bool PersistenceRoundTrip()
    {
        RunLedgerDto dto = RunLedger.ToDto();
        string json = RunLedgerStore.Serialize(dto);
        RunLedgerDto? back = RunLedgerStore.Deserialize(json);

        return Report("Persistence round-trip",
            Expect("combats preserved", back?.Combats.Count ?? -1, dto.Combats.Count),
            Expect("total dealt preserved", back != null ? TotalDealt(back) : -1m, TotalDealt(dto)),
            Expect("reserialize is stable", back != null && RunLedgerStore.Serialize(back) == json ? 1m : 0m, 1m));
    }

    /// <summary>
    /// A saved breakdown carrying nulls where lists and names should be must load as an empty one, not throw.
    ///
    /// The mod never writes such a file, but it reads files it did not write: hand-edited, half-written by a crash, or
    /// left by an older or newer shape of the DTO. A property initializer does not survive deserialization - an
    /// explicit null in the document wins - so before <c>Normalize</c> every one of the loops that walk this thing
    /// would have thrown on the first null, and a null name would have thrown as a dictionary key.
    ///
    /// Worth a scenario rather than a code comment because of where that throw would land: <c>Load</c> runs inside the
    /// meter's prefix on <c>RunManager.SetUpSavedMultiplayer</c>, whose caller turns any exception into "kicked to the
    /// main menu with an internal error". A player would report that as the mod refusing to load their run.
    /// </summary>
    private static bool MalformedSaveScenario()
    {
        string harnessLabel = RunLedger.Active.Label;

        // Every list and every string the restore path walks, present in the document and explicitly null.
        const string json =
            "{\"RunId\":\"selftest-malformed\",\"Combats\":[" +
            "{\"Key\":null,\"Label\":null,\"Players\":[{\"NetId\":1,\"Name\":null," +
            "\"Dealt\":[{\"Card\":null,\"Amount\":5,\"Buff\":0}],\"Given\":null,\"Received\":null," +
            "\"Blocked\":null,\"BlockGiven\":null," +
            "\"BlockReceived\":[{\"Effect\":null,\"Other\":2,\"Amount\":3}]}]}," +
            "{\"Key\":\"1:1:1:0\",\"Label\":\"No players\",\"Players\":null}]," +
            "\"Roster\":null}";

        bool loaded;
        int fights;
        try
        {
            RunLedger.LoadDto(RunLedgerStore.Deserialize(json));
            fights = RunLedger.Fights().Count;
            loaded = true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[RdpsMeter] Scenario 'Malformed save': threw instead of loading: {ex}");
            loaded = false;
            fights = -1;
        }

        // A document that is not JSON at all is the other half of the same promise: simply "no saved breakdown".
        bool garbageHandled;
        try
        {
            garbageHandled = RunLedgerStore.Deserialize("{not json") == null;
        }
        catch (Exception)
        {
            // Deserialize is allowed to throw for this one - Read is the layer that swallows it - so this is a pass.
            garbageHandled = true;
        }

        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Malformed save loads instead of throwing",
            Expect("loaded without throwing", loaded ? 1m : 0m, 1m),
            Expect("both combats kept", fights, 2m),
            Expect("unparseable file is simply no save", garbageHandled ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Two runs paused in parallel - the game allows a solo run and a co-op run at once - must keep separate saved
    /// breakdowns. Plays a fight in run A, then one in run B (which is what used to overwrite A), then resumes each and
    /// checks it comes back with its own damage and its own fight name. Leaves the harness's run in place afterwards.
    /// </summary>
    private static bool TwoRunsScenario()
    {
        const string runA = "selftest-run-a";
        const string runB = "selftest-run-b";
        var share = new Dictionary<ulong, decimal> { { 1uL, 1m } };

        // The harness's own combat is handed back at the end wearing the name it started with.
        string harnessLabel = RunLedger.Active.Label;

        RunLedger.StartNewRun(runA);
        RunLedger.BeginCombat("9:0:0:-", "Alpha");
        RunLedger.Active.ApplyDot("Poison", share, 10);
        RunLedger.EndCombat();

        RunLedger.StartNewRun(runB);
        RunLedger.BeginCombat("9:1:1:-", "Beta");
        RunLedger.Active.ApplyDot("Poison", share, 20);
        RunLedger.EndCombat();

        RunLedger.ResumeRun(runA);
        decimal aDamage = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        IReadOnlyList<CombatInfo> aFights = RunLedger.Fights();

        RunLedger.ResumeRun(runB);
        decimal bDamage = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        IReadOnlyList<CombatInfo> bFights = RunLedger.Fights();

        RunLedgerStore.Delete(runA);
        RunLedgerStore.Delete(runB);

        // Hand the ledger back to the combat the harness is actually in.
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Two runs stored separately",
            Expect("run A damage", aDamage, 10m),
            Expect("run A fights", aFights.Count, 1m),
            Expect("run A fight name", aFights.Count == 1 && aFights[0].Label == "Alpha" ? 1m : 0m, 1m),
            Expect("run B damage", bDamage, 20m),
            Expect("run B fights", bFights.Count, 1m),
            Expect("run B fight name", bFights.Count == 1 && bFights[0].Label == "Beta" ? 1m : 0m, 1m));
    }

    /// <summary>
    /// Nothing but an empty run may take the window away. Walks the states a player passes through around a fight -
    /// before it, in it, after it, standing in a room with a fresh empty combat picked, and back again after quitting to
    /// the menu and continuing - and checks the meter stays up for all of them once the run has recorded anybody.
    /// Leaves the harness's own run in place afterwards.
    /// </summary>
    private static bool PersistentOverlayScenario()
    {
        const string runId = "selftest-persistent-overlay";
        var share = new Dictionary<ulong, decimal> { { 1uL, 1m } };
        string harnessLabel = RunLedger.Active.Label;

        // A run with nothing recorded yet: there is genuinely nothing to draw out of combat, and the fight itself puts
        // the window up. This is the only state that may hide it, and it is what makes the checks below non-vacuous.
        RunLedger.StartNewRun(runId);
        bool emptyOutOfCombat = RdpsOverlay.ShouldShow(inCombat: false);
        bool emptyInCombat = RdpsOverlay.ShouldShow(inCombat: true);

        RunLedger.BeginCombat("9:5:5:-", "Persistent");
        RunLedger.Active.ApplyDot("Poison", share, 12);
        RunLedger.EndCombat();
        bool afterFight = RdpsOverlay.ShouldShow(inCombat: false);

        // Walking into the next room begins nothing, but entering it does: the live view is empty again while the run
        // total is not. The window must follow the run, not the picked view.
        RunLedger.BeginCombat("9:6:6:-", "Next");
        bool liveViewEmpty = RunLedger.CurrentSnapshot().Count == 0;
        bool nextRoom = RdpsOverlay.ShouldShow(inCombat: false);

        // Quit to the menu and continue: the resumed run comes back with its damage, so the window comes back with it.
        RunLedger.ResumeRun(runId);
        bool afterReload = RdpsOverlay.ShouldShow(inCombat: false);
        decimal reloaded = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        RunLedgerStore.Delete(runId);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Overlay outlives the fight",
            Expect("hidden when the run is empty", emptyOutOfCombat ? 1m : 0m, 0m),
            Expect("shown in combat regardless", emptyInCombat ? 1m : 0m, 1m),
            Expect("shown after the fight ends", afterFight ? 1m : 0m, 1m),
            Expect("live view really is empty", liveViewEmpty ? 1m : 0m, 1m),
            Expect("shown in the next room", nextRoom ? 1m : 0m, 1m),
            Expect("shown after quit and continue", afterReload ? 1m : 0m, 1m),
            Expect("damage survived the reload", reloaded, 12m));
    }

    /// <summary>
    /// Launching the game must bring back the run that was being played, so the meter has something to show from the
    /// main menu on. Saves two runs in order, wipes the in-memory ledger the way a fresh launch starts, and checks the
    /// restore picks the one saved last - not the other one, and not nothing.
    /// </summary>
    private static bool LastPlayedScenario()
    {
        const string older = "selftest-older-run";
        const string newer = "selftest-newer-run";
        var share = new Dictionary<ulong, decimal> { { 1uL, 1m } };
        string harnessLabel = RunLedger.Active.Label;

        RunLedger.StartNewRun(older);
        RunLedger.BeginCombat("9:7:7:-", "Older");
        RunLedger.Active.ApplyDot("Poison", share, 7);
        RunLedger.EndCombat();

        RunLedger.StartNewRun(newer);
        RunLedger.BeginCombat("9:8:8:-", "Newer");
        RunLedger.Active.ApplyDot("Poison", share, 33);
        RunLedger.EndCombat();

        // A fresh launch: nothing in memory, everything on disk.
        RunLedger.LoadDto(null);
        bool blankBeforeLoad = !RdpsOverlay.ShouldShow(inCombat: false);

        RunLedger.LoadLastPlayed();
        decimal restored = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        IReadOnlyList<CombatInfo> fights = RunLedger.Fights();
        bool shown = RdpsOverlay.ShouldShow(inCombat: false);

        RunLedgerStore.Delete(older);
        RunLedgerStore.Delete(newer);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Last played run restored at launch",
            Expect("blank before the restore", blankBeforeLoad ? 1m : 0m, 1m),
            Expect("damage restored", restored, 33m),
            Expect("its own fight", fights.Count, 1m),
            Expect("its own fight name", fights.Count == 1 && fights[0].Label == "Newer" ? 1m : 0m, 1m),
            Expect("window comes up with it", shown ? 1m : 0m, 1m));
    }

    /// <summary>
    /// The run history page drives the meter. Builds a run of three fights across two acts and a page whose map points
    /// match it, then checks that a map point resolves to the combat the ledger filed for it - skipping the shop, and
    /// starting its count over in the second act - and that the overlay actually switches to it. A page showing a run
    /// with no saved breakdown at all resolves to no combat: the meter goes empty under the fight's own name rather
    /// than showing the loaded run's damage, and stays on screen to say so. (A run that *does* have one is
    /// <see cref="ArchivedRunScenario"/>.)
    /// </summary>
    private static bool RunHistoryScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Run history drives the meter': FAIL (no overlay in the scene tree)");
            return false;
        }

        const string runId = "selftest-run-history";
        string harnessLabel = RunLedger.Active.Label;

        RunLedger.StartNewRun(runId);
        Fought("0:1:2:0", "Alpha", 11);
        Fought("0:3:4:0", "Beta", 22);
        Fought("1:0:1:0", "Gamma", 33);

        // The page's map points, in the order they were walked: a fight, a shop that is not one, an elite, then the
        // next act starting over.
        var act0 = new List<MapPointHistoryEntry>
        {
            Point(RoomType.Monster), Point(RoomType.Shop), Point(RoomType.Elite),
        };
        var act1 = new List<MapPointHistoryEntry> { Point(RoomType.Monster) };
        var history = new RunHistory
        {
            Seed = runId,
            MapPointHistory = new List<List<MapPointHistoryEntry>> { act0, act1 },
        };

        HistoryFight? first = RunHistoryLink.Locate(history, act0[0]);
        HistoryFight? shop = RunHistoryLink.Locate(history, act0[1]);
        HistoryFight? elite = RunHistoryLink.Locate(history, act0[2]);
        HistoryFight? nextAct = RunHistoryLink.Locate(history, act1[0]);

        // The overlay follows whatever the page picked out.
        RunHistoryView.Show(elite ?? default);
        decimal shownDamage = overlay.HarnessSelectedView().Sum(r => r.ADps);
        string shownCaption = overlay.HarnessPickerCaption;

        // A different run: same shape of page, nothing of it in memory.
        var other = new RunHistory
        {
            Seed = "selftest-some-other-run",
            MapPointHistory = new List<List<MapPointHistoryEntry>> { act0, act1 },
        };
        HistoryFight? foreign = RunHistoryLink.Locate(other, act0[0]);
        RunHistoryView.Show(foreign ?? default);
        int foreignRows = overlay.HarnessSelectedView().Count;
        bool foreignStillShown = RdpsOverlay.ShouldShow(inCombat: false);

        // ... and still shown with nothing loaded at all, which is the only case an empty window is worth drawing.
        RunLedger.LoadDto(null);
        bool shownOnEmptyLedger = RdpsOverlay.ShouldShow(inCombat: false);

        // Closing the page hands the meter back to its own view.
        RunHistoryView.Release();
        overlay.HarnessSelectedView();
        string releasedCaption = overlay.HarnessPickerCaption;

        RunLedgerStore.Delete(runId);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Run history drives the meter",
            Expect("first fight of the act", first?.Key == "0:1:2:0" ? 1m : 0m, 1m),
            Expect("the shop is not a fight", shop == null ? 1m : 0m, 1m),
            Expect("the elite is the act's second fight", elite?.Key == "0:3:4:0" ? 1m : 0m, 1m),
            Expect("the next act counts from zero", nextAct?.Key == "1:0:1:0" ? 1m : 0m, 1m),
            Expect("overlay shows that fight", shownDamage, 22m),
            Expect("captioned with its name", shownCaption == "Beta" ? 1m : 0m, 1m),
            Expect("another run resolves to no combat", foreign is { Key: null } ? 1m : 0m, 1m),
            Expect("and shows nothing", foreignRows, 0m),
            Expect("but stays on screen", foreignStillShown ? 1m : 0m, 1m),
            Expect("even with nothing loaded", shownOnEmptyLedger ? 1m : 0m, 1m),
            Expect("released back to the saved view", releasedCaption == overlay.HarnessPreferredCaption ? 1m : 0m, 1m));

    }

    /// <summary>
    /// The arrows page between meters, and each meter draws its own thing. Against one player who dealt 100, was given
    /// 30 by teammates and gave away 10: rDPS reads 120 and itemizes both, while aDPS reads the 100 they actually dealt
    /// and drops the two teammate sections along with the faded segment on the damage bars - all three describe an
    /// adjustment that meter does not make. Also checks the arrows land back where they started, and that the meter is
    /// written down so the next session opens on it.
    /// </summary>
    private static async Task<bool> MeterModeScenario()
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Arrows page between meters': FAIL (no overlay in the scene tree)");
            return false;
        }

        MeterMode entered = OverlayLayout.LoadMode();
        var row = new RdpsRow
        {
            NetId = 1uL,
            Name = "Tester",
            ADps = 100m,
            Given = 30m,
            Received = 10m,
            Dealt = new List<(string, decimal, decimal)> { ("Strike", 100m, 25m) },
            GivenBy = new List<(string, ulong, decimal)> { ("VulnerablePower", 2uL, 30m) },
            ReceivedBy = new List<(string, ulong, decimal)> { ("FlankingPower", 3uL, 10m) },
        };

        // Start from rDPS however the config left the meter, so the paging below is measured from a known place.
        for (int guard = 0; overlay.HarnessMode != MeterMode.Rdps && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        await Settle();
        decimal rdpsValue = overlay.HarnessValue(row);
        (IReadOnlyList<string> Sections, bool SplitBars) rdps = overlay.HarnessBreakdown(row);
        string rdpsTitle = overlay.HarnessModeName(solo: false);

        overlay.HarnessStepMode(1);
        await Settle();
        decimal adpsValue = overlay.HarnessValue(row);
        (IReadOnlyList<string> Sections, bool SplitBars) adps = overlay.HarnessBreakdown(row);
        string adpsTitle = overlay.HarnessModeName(solo: false);
        MeterMode remembered = OverlayLayout.LoadMode();

        // Two meters, so either arrow reaches the other one and the pair comes back around.
        overlay.HarnessStepMode(-1);
        MeterMode back = overlay.HarnessMode;

        // Alone, the two damage meters are the same number and are offered as the one name they share, so the arrows
        // page from it straight to Blocked rather than through an aDPS that would read identically.
        string soloTitle = overlay.HarnessModeName(solo: true);
        overlay.HarnessStepMode(1, solo: true);
        MeterMode soloNext = overlay.HarnessMode;

        OverlayLayout.SaveMode(entered);
        for (int guard = 0; overlay.HarnessMode != entered && guard < 4; guard++)
        {
            overlay.HarnessStepMode(1);
        }

        OverlayLayout.SaveMode(entered);
        await Settle();

        return Report("Arrows page between meters",
            Expect("rDPS credits teammates", rdpsValue, 120m),
            Expect("rDPS lists given", rdps.Sections.Contains(Loc.T("section.given")) ? 1m : 0m, 1m),
            Expect("rDPS lists received", rdps.Sections.Contains(Loc.T("section.received")) ? 1m : 0m, 1m),
            Expect("rDPS bars carry the buff segment", rdps.SplitBars ? 1m : 0m, 1m),
            Expect("rDPS titled", rdpsTitle.StartsWith(Loc.T("mode.rdps")) ? 1m : 0m, 1m),
            Expect("aDPS is the damage dealt", adpsValue, 100m),
            Expect("aDPS drops given", adps.Sections.Contains(Loc.T("section.given")) ? 0m : 1m, 1m),
            Expect("aDPS drops received", adps.Sections.Contains(Loc.T("section.received")) ? 0m : 1m, 1m),
            Expect("aDPS keeps the damage itemized", adps.Sections.Contains(Loc.T("section.damage")) ? 1m : 0m, 1m),
            Expect("aDPS bars are solid", adps.SplitBars ? 0m : 1m, 1m),
            Expect("aDPS titled", adpsTitle.StartsWith(Loc.T("mode.adps")) ? 1m : 0m, 1m),
            Expect("the meter is remembered", remembered == MeterMode.ADps ? 1m : 0m, 1m),
            Expect("the other arrow comes back", back == MeterMode.Rdps ? 1m : 0m, 1m),
            Expect("solo says DPS", soloTitle == Loc.T("mode.dps") ? 1m : 0m, 1m),
            Expect("solo skips aDPS", soloNext == MeterMode.Blocked ? 1m : 0m, 1m),
            Expect("the picker draws its chip", overlay.HarnessPickerDrawsChip ? 1m : 0m, 1m));
    }

    /// <summary>
    /// A restored breakdown keeps the party's class colours. The bug: the colour and icon were read off the live
    /// Player and never written down, so reopening the game restored the numbers and drew every row the neutral grey.
    ///
    /// Goes through the full disk shape - serialize, deserialize, load - rather than calling LoadDto on the object in
    /// hand, because "does it survive JSON" is precisely the question. Then it asks the overlay what it would draw, so
    /// the fallback chain is what is measured and not just the dictionary behind it.
    /// </summary>
    private static bool RosterVisualsScenario(Creature dealer)
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Class colours survive a restart': FAIL (no overlay in the scene tree)");
            return false;
        }

        const string runId = "selftest-roster";
        var grey = new Color(0.7f, 0.7f, 0.7f);

        // Net ids nobody is playing. The live dealer is net id 1 and the overlay caches its colour off the real Player
        // every frame, which would answer every question here before the roster was ever consulted - the scenario would
        // pass on a completely broken restore. 7 and 9 are in the tally and in no combat.
        const ulong saved = 7uL;
        const ulong ghost = 9uL;
        var share = new Dictionary<ulong, decimal> { { saved, 1m } };
        string harnessLabel = RunLedger.Active.Label;

        // The real character the harness is being played with, so the expected colour is the game's own rather than
        // anything this test made up.
        CharacterModel character = dealer.Player!.Character;
        string characterId = character.Id.ToString();

        RunLedger.StartNewRun(runId);
        RunLedger.RecordRoster(saved, "Tester", characterId);
        RunLedger.BeginCombat("0:1:2:0", "Alpha");
        RunLedger.Active.ApplyDot("Poison", share, 11);
        RunLedger.EndCombat();

        // What a fresh launch does: nothing in memory, then read the file back.
        string json = RunLedgerStore.Serialize(RunLedger.ToDto());
        RunLedger.LoadDto(null);
        bool greyWhenUnknown = overlay.HarnessVisual(saved).Color == grey;

        RunLedger.LoadDto(RunLedgerStore.Deserialize(json));
        CharacterVisuals.ClearCache();
        (Color Color, bool HasIcon) restored = overlay.HarnessVisual(saved);

        // Read before the cleanup below wipes the ledger. Putting these straight into the Report call is how the first
        // version of this scenario failed: the arguments are evaluated after the cleanup runs, so it was asking a run
        // that had just been thrown away.
        bool characterRoundTripped = RunLedger.CharacterOf(saved) == characterId;
        decimal restoredDamage = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // A model id that names nothing must degrade to grey, not throw: that is what a run recorded under a mod the
        // player has since removed looks like.
        RunLedger.RecordRoster(ghost, "Ghost", "CHARACTER.NOT_A_REAL_MODEL");
        (Color Color, bool HasIcon) bogus = overlay.HarnessVisual(ghost);

        RunLedgerStore.Delete(runId);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Class colours survive a restart",
            Expect("grey with nothing loaded", greyWhenUnknown ? 1m : 0m, 1m),
            Expect("the character round-trips", characterRoundTripped ? 1m : 0m, 1m),
            Expect("and the numbers came with it", restoredDamage, 11m),
            Expect("the row is the class colour", restored.Color == character.NameColor ? 1m : 0m, 1m),
            Expect("which is not the grey fallback", restored.Color == grey ? 0m : 1m, 1m),
            Expect("the class icon comes back too", restored.HasIcon ? 1m : 0m, 1m),
            Expect("an unknown character falls back to grey", bogus.Color == grey ? 1m : 0m, 1m),
            Expect("and draws no icon", bogus.HasIcon ? 0m : 1m, 1m));
    }

    /// <summary>
    /// The run history page shows a *finished* run's numbers. The bug: only the run held in memory could resolve, so
    /// every older run on the page drew a meter of zeroes even though its breakdown was sitting in the save folder.
    ///
    /// The sharp check is that the archived run and the loaded run both have a fight under the same key with different
    /// damage. A combat key is only unique within a run, so a reader that forgot which run it was looking at would
    /// return the loaded run's number and look perfectly healthy against a test where only one of them had data.
    /// </summary>
    private static bool ArchivedRunScenario(Creature dealer)
    {
        RdpsOverlayNode? overlay = RdpsOverlayNode.HarnessInstance;
        if (overlay == null)
        {
            GD.Print("[RdpsMeter] Scenario 'Run history shows a finished run': FAIL (no overlay in the scene tree)");
            return false;
        }

        const string archivedId = "selftest-archived";
        const string legacyId = "selftest-legacy";
        const string currentId = "selftest-current";
        string harnessLabel = RunLedger.Active.Label;
        CharacterModel live = dealer.Player!.Character;

        // A different character than the one being played, so "coloured from the archived roster" is a real question.
        // Net id 1 is the live dealer and the overlay caches its colour every frame; with both runs on the same class
        // the check would pass off that cache, which is the exact bug it is meant to catch - the local player keeps
        // their net id across runs while their character changes.
        CharacterModel past = ModelDb.AllCharacters.FirstOrDefault(c => c.NameColor != live.NameColor) ?? live;

        // The run that is over. Saved to disk by BeginCombat/EndCombat, exactly as a real run saves itself.
        RunLedger.StartNewRun(archivedId);
        RunLedger.RecordRoster(1uL, "Past", past.Id.ToString());
        Fought("0:1:2:0", "Old Alpha", 11);
        Fought("0:3:4:0", "Old Beta", 22);
        Fought("1:0:1:0", "Old Gamma", 33);

        // The run being played now, sharing a combat key with the archived one but not its damage.
        RunLedger.StartNewRun(currentId);
        Fought("0:3:4:0", "New Beta", 99);

        // A cold cache, so the read really does come off disk.
        ArchivedRun.Forget();

        var act0 = new List<MapPointHistoryEntry>
        {
            Point(RoomType.Monster), Point(RoomType.Shop), Point(RoomType.Elite),
        };
        var act1 = new List<MapPointHistoryEntry> { Point(RoomType.Monster) };
        var page = new RunHistory
        {
            Seed = archivedId,
            MapPointHistory = new List<List<MapPointHistoryEntry>> { act0, act1 },
        };

        HistoryFight? elite = RunHistoryLink.Locate(page, act0[2]);
        RunHistoryView.Show(elite ?? default);
        decimal shownDamage = overlay.HarnessSelectedView().Sum(r => r.ADps);
        string shownCaption = overlay.HarnessPickerCaption;
        (Color Color, bool HasIcon) shownVisual = overlay.HarnessVisual(1uL);

        // The second act still counts from zero, off the archived run's own ordering.
        HistoryFight? nextAct = RunHistoryLink.Locate(page, act1[0]);
        RunHistoryView.Show(nextAct ?? default);
        decimal nextActDamage = overlay.HarnessSelectedView().Sum(r => r.ADps);

        // A run saved before the meter recorded rosters: numbers on disk, no party. The page knows who played, so the
        // row is still coloured - otherwise every run that already exists would come back grey.
        RunLedger.StartNewRun(legacyId);
        Fought("0:1:2:0", "Legacy Alpha", 44);
        RunLedger.StartNewRun(currentId);
        ArchivedRun.Forget();

        var legacyPage = new RunHistory
        {
            Seed = legacyId,
            Players = new List<RunHistoryPlayer> { new() { Id = 1uL, Character = past.Id } },
            MapPointHistory = new List<List<MapPointHistoryEntry>> { act0, act1 },
        };
        HistoryFight? legacyFight = RunHistoryLink.Locate(legacyPage, act0[0]);
        RunHistoryView.Show(legacyFight ?? default);
        decimal legacyDamage = overlay.HarnessSelectedView().Sum(r => r.ADps);
        (Color Color, bool HasIcon) legacyVisual = overlay.HarnessVisual(1uL);

        // A run with no file at all is still the empty meter it always was.
        var missing = new RunHistory
        {
            Seed = "selftest-never-saved",
            MapPointHistory = new List<List<MapPointHistoryEntry>> { act0, act1 },
        };
        HistoryFight? unsaved = RunHistoryLink.Locate(missing, act0[0]);
        RunHistoryView.Show(unsaved ?? default);
        int unsavedRows = overlay.HarnessSelectedView().Count;

        RunHistoryView.Release();
        ArchivedRun.Forget();
        RunLedgerStore.Delete(archivedId);
        RunLedgerStore.Delete(legacyId);
        RunLedgerStore.Delete(currentId);
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Run history shows a finished run",
            Expect("the archived fight resolves", elite?.Key == "0:3:4:0" ? 1m : 0m, 1m),
            Expect("tagged with its own run", elite?.RunId == archivedId ? 1m : 0m, 1m),
            Expect("its damage, not the loaded run's", shownDamage, 22m),
            Expect("captioned from the archived ledger", shownCaption == "Old Beta" ? 1m : 0m, 1m),
            Expect("coloured from the archived roster", shownVisual.Color == past.NameColor ? 1m : 0m, 1m),
            Expect("not from the live player's class", shownVisual.Color == live.NameColor ? 0m : 1m, 1m),
            Expect("the next act counts from zero", nextActDamage, 33m),
            Expect("a run saved with no roster still has its damage", legacyDamage, 44m),
            Expect("and is coloured from the page's own roster", legacyVisual.Color == past.NameColor ? 1m : 0m, 1m),
            Expect("a run never saved resolves to nothing", unsaved is { Key: null } ? 1m : 0m, 1m),
            Expect("and shows nothing", unsavedRows, 0m),
            Expect("the loaded run is untouched", RunLedger.LoadedRunId == RunContext.RunId ? 1m : 0m, 1m));

    }

    /// <summary>
    /// Snapshots are cached, so the thing to prove is that they stop being cached the instant anything changes. Every
    /// path that writes to a tally is walked here and the total re-read after each one; a mutator that forgot to mark
    /// the tally dirty shows up as a number that stops moving, which is the failure mode this whole cache risks and the
    /// reason it is worth a scenario of its own.
    ///
    /// Also checks the cheap direction: reading twice with nothing in between hands back the very same list, which is
    /// what "not rebuilt every frame" actually means.
    /// </summary>
    private static bool SnapshotCacheScenario()
    {
        const string runId = "selftest-cache";
        var share = new Dictionary<ulong, decimal> { { 1uL, 1m } };
        string harnessLabel = RunLedger.Active.Label;

        RunLedger.StartNewRun(runId);
        RunLedger.BeginCombat("0:1:2:0", "Alpha");
        RunLedger.Active.ApplyDot("Poison", share, 10);

        IReadOnlyList<RdpsRow> first = RunLedger.TotalSnapshot();
        bool reusedWhenIdle = ReferenceEquals(first, RunLedger.TotalSnapshot());
        decimal afterDot = first.Sum(r => r.ADps);

        // Each write in turn, re-reading the total after every one.
        RunLedger.Active.ApplyDot("Poison", share, 5);
        decimal afterSecondDot = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        RunLedger.Active.RecordName(1uL, "Renamed");
        string afterRename = RunLedger.TotalSnapshot().FirstOrDefault()?.Name ?? "";

        // A second fight: the run grew, so the total must grow with it.
        RunLedger.BeginCombat("0:3:4:0", "Beta");
        RunLedger.Active.ApplyDot("Poison", share, 7);
        decimal afterSecondFight = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // Re-entering a fight replaces its tally, which must take the old numbers back out of the total.
        RunLedger.BeginCombat("0:3:4:0", "Beta");
        RunLedger.Active.ApplyDot("Poison", share, 1);
        decimal afterReplay = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // Reset empties a tally in place - no structural change at all, so only the revision can catch it.
        RunLedger.Active.Reset();
        decimal afterReset = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // And a per-combat snapshot caches on the same counter.
        IReadOnlyList<RdpsRow> combat = RunLedger.SnapshotOf("0:1:2:0");
        bool combatReused = ReferenceEquals(combat, RunLedger.SnapshotOf("0:1:2:0"));
        RunLedger.Active.ApplyDot("Poison", share, 3);
        decimal combatAfterWrite = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        // Two different runs of the same shape. Every combat loaded from a file starts at revision zero, so one combat
        // at revision zero is what *both* of these look like to the revision list - the fingerprints are identical and
        // the numbers are not. Only the structural counter tells them apart, which is why it is not redundant with the
        // revisions despite looking like it.
        RunLedger.StartNewRun("selftest-cache-a");
        RunLedger.BeginCombat("0:1:2:0", "Alpha");
        RunLedger.Active.ApplyDot("Poison", share, 10);
        RunLedgerDto dtoA = RunLedger.ToDto();

        RunLedger.StartNewRun("selftest-cache-b");
        RunLedger.BeginCombat("0:1:2:0", "Alpha");
        RunLedger.Active.ApplyDot("Poison", share, 99);
        RunLedgerDto dtoB = RunLedger.ToDto();

        RunLedger.LoadDto(dtoA);
        decimal loadedA = RunLedger.TotalSnapshot().Sum(r => r.ADps);
        RunLedger.LoadDto(dtoB);
        decimal loadedB = RunLedger.TotalSnapshot().Sum(r => r.ADps);

        RunLedgerStore.Delete(runId);
        RunLedgerStore.Delete("selftest-cache-a");
        RunLedgerStore.Delete("selftest-cache-b");
        RunLedger.StartNewRun(RunContext.RunId);
        RunLedger.BeginCombat(RunContext.CombatKey, harnessLabel);

        return Report("Cached snapshots go stale when they must",
            Expect("the first read is right", afterDot, 10m),
            Expect("an idle re-read is the same list", reusedWhenIdle ? 1m : 0m, 1m),
            Expect("a second hit lands", afterSecondDot, 15m),
            Expect("a rename lands", afterRename == "Renamed" ? 1m : 0m, 1m),
            Expect("a new fight adds to the total", afterSecondFight, 22m),
            Expect("replaying a fight replaces it", afterReplay, 16m),
            Expect("resetting a tally empties it", afterReset, 15m),
            Expect("a combat re-read is the same list", combatReused ? 1m : 0m, 1m),
            Expect("and a later write still lands", combatAfterWrite, 18m),
            Expect("a loaded run reads back", loadedA, 10m),
            Expect("and another of the same shape is not it", loadedB, 99m));
    }

    // One finished fight in the loaded run, filed under its own key. Shared by the scenarios that need a run with a
    // shape to it rather than a particular kind of damage in it.
    private static void Fought(string key, string label, int damage)
    {
        RunLedger.BeginCombat(key, label);
        RunLedger.Active.ApplyDot("Poison", new Dictionary<ulong, decimal> { { 1uL, 1m } }, damage);
        RunLedger.EndCombat();
    }

    private static MapPointHistoryEntry Point(params RoomType[] rooms)
    {
        var point = new MapPointHistoryEntry();
        foreach (RoomType room in rooms)
        {
            point.Rooms.Add(new MapPointRoomHistoryEntry { RoomType = room });
        }

        return point;
    }

    private static decimal TotalDealt(RunLedgerDto dto)
    {
        return dto.Combats.SelectMany(c => c.Players).SelectMany(p => p.Dealt).Sum(d => d.Amount);
    }

    /// <summary>
    /// Resets the ledger and returns the enemy to a clean, full-health state: strips Artifact (which would eat the
    /// first debuff) and any effect a prior scenario left behind, then heals to full so the hit lands unblocked and
    /// pre-block shares scale onto settled damage 1:1.
    /// </summary>
    // The two game commands the scenarios lean on, kept as one call site each so a future signature change is one edit.
    private static Task<IEnumerable<DamageResult>> HarnessDamage(
        PlayerChoiceContext ctx, IEnumerable<Creature> targets, decimal amount, ValueProp props, Creature? dealer,
        CardModel? cardSource, CardPlay? cardPlay)
    {
        return CreatureCmd.Damage(ctx, targets, amount, props, dealer, cardSource, cardPlay);
    }

    private static Task HarnessLoseBlock(PlayerChoiceContext ctx, Creature creature, decimal amount, Creature? remover)
    {
        return CreatureCmd.LoseBlock(ctx, creature, amount, remover);
    }

    private static async Task Prep(Creature dealer, Creature enemy)
    {
        CombatLedger.Current.Reset();
        Patches.AttributionPatches.ClearPending();

        for (int guard = 0; enemy.GetPower<ArtifactPower>() != null && guard < 10; guard++)
        {
            await PowerCmd.Remove<ArtifactPower>(enemy);
        }

        if (enemy.GetPower<VulnerablePower>() != null)
        {
            await PowerCmd.Remove<VulnerablePower>(enemy);
        }

        if (enemy.GetPower<FlankingPower>() != null)
        {
            await PowerCmd.Remove<FlankingPower>(enemy);
        }

        // Both boost Vulnerable's multiplier from outside it, so either one left standing silently inflates every
        // later scenario that applies Vulnerable - and inflates it by an amount that still adds up, which is the kind
        // of leak that reads as a real attribution bug in whichever scenario runs next.
        if (enemy.GetPower<DebilitatePower>() != null)
        {
            await PowerCmd.Remove<DebilitatePower>(enemy);
        }

        if (dealer.GetPower<CrueltyPower>() != null)
        {
            await PowerCmd.Remove<CrueltyPower>(dealer);
        }

        // The temporary-strength powers are cleared too, not just the StrengthPower they grant: one left on the dealer
        // would make the next scenario's application a merge onto it rather than a fresh apply, so that scenario would
        // no longer be testing the path it names.
        if (dealer.GetPower<CoordinatePower>() != null)
        {
            await PowerCmd.Remove<CoordinatePower>(dealer);
        }

        if (dealer.GetPower<FlexPotionPower>() != null)
        {
            await PowerCmd.Remove<FlexPotionPower>(dealer);
        }

        if (dealer.GetPower<StrengthPower>() != null)
        {
            await PowerCmd.Remove<StrengthPower>(dealer);
        }

        if (enemy.GetPower<PoisonPower>() != null)
        {
            await PowerCmd.Remove<PoisonPower>(enemy);
        }

        if (dealer.GetPower<AccelerantPower>() != null)
        {
            await PowerCmd.Remove<AccelerantPower>(dealer);
        }

        if (dealer.GetPower<HauntPower>() != null)
        {
            await PowerCmd.Remove<HauntPower>(dealer);
        }

        if (enemy.GetPower<DoomPower>() != null)
        {
            await PowerCmd.Remove<DoomPower>(enemy);
        }

        // Underworld would otherwise sit on the dealer converting every later scenario's teammate damage into Doom.
        if (dealer.GetPower<UnderworldPower>() != null)
        {
            await PowerCmd.Remove<UnderworldPower>(dealer);
        }

        if (enemy.GetPower<DemisePower>() != null)
        {
            await PowerCmd.Remove<DemisePower>(enemy);
        }

        if (enemy.GetPower<StranglePower>() != null)
        {
            await PowerCmd.Remove<StranglePower>(enemy);
        }

        // The game removes a Tag Team mark as soon as it has doubled a play; a scenario that drives the play-count
        // hook directly never reaches that, so one left standing would double a later scenario's swing.
        if (enemy.GetPower<TagTeamPower>() != null)
        {
            await PowerCmd.Remove<TagTeamPower>(enemy);
        }

        if (dealer.GetPower<DexterityPower>() != null)
        {
            await PowerCmd.Remove<DexterityPower>(dealer);
        }

        // The enemy's Weak and Strength, and the temporary debuff behind the Strength: either left on it would shrink
        // every later swing at the dealer and book that on the Blocked meter.
        if (enemy.GetPower<WeakPower>() != null)
        {
            await PowerCmd.Remove<WeakPower>(enemy);
        }

        if (enemy.GetPower<PiercingWailPower>() != null)
        {
            await PowerCmd.Remove<PiercingWailPower>(enemy);
        }

        if (enemy.GetPower<StrengthPower>() != null)
        {
            await PowerCmd.Remove<StrengthPower>(enemy);
        }

        // The dealer's own percentage buffs: either left standing would double or raise every later swing and split
        // it into a row the scenario never asked about.
        if (dealer.GetPower<DoubleDamagePower>() != null)
        {
            await PowerCmd.Remove<DoubleDamagePower>(dealer);
        }

        if (dealer.GetPower<LethalityPower>() != null)
        {
            await PowerCmd.Remove<LethalityPower>(dealer);
        }

        // Plating grants block off its own hooks, so one left standing would quietly shield a later scenario.
        if (dealer.GetPower<PlatingPower>() != null)
        {
            await PowerCmd.Remove<PlatingPower>(dealer);
        }

        // Block left standing would silently soak the next scenario's swing and make it assert against the wrong
        // number, so it is cleared alongside the HP reset. Only the block scenarios ever leave any - and theirs must go
        // before the pool is reset below, or the pool would find block it cannot account for and file it as unknown.
        if (enemy.Block > 0)
        {
            await HarnessLoseBlock(new NoOpChoiceContext(), enemy, enemy.Block, null);
        }

        if (dealer.Block > 0)
        {
            await HarnessLoseBlock(new NoOpChoiceContext(), dealer, dealer.Block, null);
        }

        // Cleared last: the removals above run block and power hooks, which can book more of both. The enemy's Strength
        // ledger lives as long as the enemy does, which here is every scenario, so it is wiped by hand.
        CombatLedger.Current.Reset();
        Patches.AttributionPatches.ClearPending();
        EnemyStrength.Clear();

        // The block scenarios swing at the dealer, so their health is restored alongside the enemy's - a scenario that
        // fails must not go on to kill the player and end the combat every later scenario needs.
        await CreatureCmd.SetCurrentHp(dealer, dealer.MaxHp);
        await CreatureCmd.SetCurrentHp(enemy, enemy.MaxHp);
    }

    private static void LogShares(string effect, PowerModel? power)
    {
        if (power == null)
        {
            return;
        }

        IReadOnlyDictionary<ulong, decimal>? shares = PowerOwnership.Instance.Shares(power);
        string rendered = shares == null ? "none" : string.Join(", ", shares.Select(kv => $"{kv.Key}:{kv.Value:0.00}"));
        GD.Print($"[RdpsMeter] Self-test: {effect} ownership = {rendered} (amount={power.Amount})");
    }

    /// <summary>
    /// Puts a creature straight to zero HP, spending nothing and booking nothing. 0.114.0 dropped LoseHpInternal's
    /// ValueProp parameter, so the call differs by build.
    /// </summary>
    private static void DrainHp(Creature creature)
    {
#if STS2_0_114
        creature.LoseHpInternal(creature.CurrentHp);
#else
        creature.LoseHpInternal(creature.CurrentHp, DamageProps.card);
#endif
    }

    private static (string Label, decimal Actual, decimal Expected, bool Ok) Expect(string label, decimal actual, decimal expected)
    {
        return (label, actual, expected, Math.Abs(actual - expected) <= Tolerance);
    }

    private static bool Report(string scenario, params (string Label, decimal Actual, decimal Expected, bool Ok)[] checks)
    {
        bool ok = checks.All(c => c.Ok);
        GD.Print($"[RdpsMeter] Scenario '{scenario}': {(ok ? "PASS" : "FAIL")}");
        foreach ((string label, decimal actual, decimal expected, bool passed) in checks)
        {
            if (!passed)
            {
                GD.Print($"[RdpsMeter]     {label}: got {actual}, expected {expected}");
            }
        }

        return ok;
    }
}

internal sealed partial class SelfTestNode : Node
{
    private bool _keyWasDown;

    public override void _Process(double delta)
    {
        bool keyIsDown = Input.IsPhysicalKeyPressed(Key.F9);
        if (keyIsDown && !_keyWasDown)
        {
            _ = TaskHelper.RunSafely(SelfTest.RunAsync());
        }

        _keyWasDown = keyIsDown;
    }
}

/// <summary>
/// Minimal choice context for driving commands that raise no player choices. Applying an effect and dealing damage
/// never prompt a choice, so both signals are no-ops.
/// </summary>
internal sealed class NoOpChoiceContext : PlayerChoiceContext
{
    // No player owns these synthetic harness actions, and none of them read the owner back.
    public override ulong? OwnerId => null;

    public override Task SignalPlayerChoiceBegun(Player chooser, PlayerChoiceOptions options)
    {
        return Task.CompletedTask;
    }

    public override Task SignalPlayerChoiceEnded()
    {
        return Task.CompletedTask;
    }

#if STS2_0_113
    // 0.113.0 made every context say which kind of action it belongs to; the game's own Blocking context says none.
    public override MegaCrit.Sts2.Core.Entities.Multiplayer.GameActionType? GameActionType => null;
#endif
}
#endif
