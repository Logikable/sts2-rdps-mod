# CLAUDE.md — rDPS Meter mod

Launch `claude` from this directory (`/home/sean/sts2-mod/RdpsMeter`) so the
right project-memory bucket and this file load. Deep context lives in memory
(`sts2_rdps_mod.md`, `wsl_dotnet.md`).

## Git

I manage the whole repo. **Commit AND push after each change** — no approval
needed for this repo (unlike the `ms` project). One logical change per commit,
step by step. Never force-push (the Claude Code classifier blocks it; the user
runs those via `! ...`).

**Never re-add `lib/sts2.dll`** — it's MegaCrit proprietary, gitignored, and
purged from history. `0Harmony.dll` / `GodotSharp.dll` stay tracked (MIT).

## Releasing a new version

Every release ships to **all three**: GitHub, Steam Workshop, and Nexus Mods.
Don't do only one — do all three, or say explicitly which is blocked and why.

1. Bump `version` in `RdpsMeter.json`; update the `changeNote` in
   `workshop/workshop.json`. **Only** `changeNote` — every other field there is
   `null` on purpose, which the Steam uploader reads as "leave unchanged". The
   store listing (title, description, tags) is maintained on the Steam page
   itself; filling one of those in here overwrites the web copy on next upload.
   Nexus's page text is likewise web-only — `nexus/publish.sh` uploads a file
   and bumps the version, and never touches the description.
2. Commit + push to origin.
3. **Nexus** (I can run this): `./nexus/publish.sh` (dry-run first with
   `--dry-run`). Fully automatable from WSL — uploader action + API key are
   already installed.
4. **Steam**: `bash workshop/sync.sh` to re-stage, then tell the user to run
   `.\ModUploader.exe upload -w RdpsMeter` from Windows
   `C:\Users\Sean\sts2-workshop` (I can't run the Windows uploader).

## Text on screen

Every string the meter shows goes through `Loc.T` and lives in
`localization/<lang>.json` (compiled into the dll as embedded resources) — never
inline in the UI code. Chinese (`zhs`) is the language that matters most after
English. Run `tools/check-localization.sh` after touching a table. Any new
`Label` needs `Loc.ApplyFont(label, "font")`, or non-Latin text draws as boxes.

**Icons are drawn, never typed.** Every mark in the chrome — the arrowheads, the
picker's caret, the minimize plus and minus — is a polygon or a rect, because a
character is only as portable as the font behind it: those arrows were U+25C0 /
U+25B6 / U+25BE until a Linux install turned all three into hex-code boxes.
Don't reach for `Font.HasChar` to detect it: measured on Windows, where those
three characters drew as perfectly good arrowheads, it reports `False` for all
three — it answers for the font object you ask and not for the fallback chain
Godot draws through. A fallback conditioned on it would have fired on machines
that were fine. Drawing removes the dependency instead of detecting it, which is
the only reliable move. Keep `eng.json` pure ASCII for the same reason; non-Latin
text belongs in the other tables, where the game's substitute font does the work.

## Building

Set `DOTNET_ROOT=$HOME/.dotnet`, `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, and
put `~/.dotnet` on PATH (`deploy.sh` / `package.sh` bake these in). Ship builds
are plain `-c Release` (harness compiled out); `-p:Harness=true` enables the
dev harness. Cross-version: run `tools/binding-verifier/verify.sh` before
shipping — it compiles against and binds every captured `sts2.dll`.

## One build, several game versions

A release is compiled against `lib/sts2.dll` and runs on everything back to the
manifest's `min_game_version`, so **anything the source touches directly has to
exist on the oldest supported build** (0.111.1, the mainline; `lib/sts2.dll` is
a copy of 0.111.1). A member the reference has and the oldest build does not
compiles clean, ships, and throws `MissingMethodException` on the
player's machine. Differences between versions go through reflection or a
`Prepare` gate — that is what the convention is for, not a style preference.

0.1.28 is the case, and it is worth knowing what it looked like. `PlayInFlight`
read `CardPlay.Player`, a property added after 0.107.1, from a prefix on
`Hook.BeforeCardPlayed` — a hook every card goes through. On an older build the
prefix threw before the play began, so the card's energy was spent and the card
then hung on the stack doing nothing. **A prefix that throws does not degrade the
meter, it stops the game**, which is why this class of mistake is worth a gate of
its own rather than a code review.

The gate is the first pass of `tools/binding-verifier/verify.sh`, which now
compiles the mod against every captured assembly before binding anything. The
two passes see different things and neither subsumes the other: the compiler
reads patch bodies but knows nothing of Harmony's name-based binding, and the
verifier binds targets but never runs a body. Note what still gets past both — a
member reached by reflection, which is not the compiler's business and not a
patch target either.

The same thought applies to a release note. 0.1.28's said "still works on
v0.107.1 and later" when nothing had checked that; only claim a version the
compile pass covers.

## Overlay size

Both windows share one width (`_width` in `RdpsOverlay.cs`, 320 by default),
and it belongs to **the player, never the content**. The corner grip drags it
between `MinWidth` and `MaxWidth`. Text too long for its space is cut short;
never widen the window to fit it. Minimized, the panel's `CustomMinimumSize`
becomes a `MinimizedSide` square. That is a mode switch, like a drag, and has
nothing to do with what the rows hold.

Width comes **only** from the panel's `CustomMinimumSize`, which `SetWidth` and
`ApplyMinimized` alone assign. Row content cannot influence it: each row is a
plain `Control` whose children are anchored `FullRect`, and a plain `Control`'s
minimum size is just its `CustomMinimumSize`, so anchored children add nothing.
They also stretch with whatever width is chosen.

Height grows with the content until the grip is dragged up. From then on it is
capped in **lines, not pixels**, so a row is never cut in half. `Layout` spends
the cap across sections in turn, keeps every header, and folds each section's
tail into a "+N more" line that carries the combined number. Dragging back down
past the content clears the cap. The hover breakdown ignores the window's cap,
since in co-op that cap is at most four rows, and caps itself at what fits on
screen.

**Scale is the layer's `Scale`**, so every position under it is in screen
pixels divided by the scale. Clamp against `ViewSize`, never
`GetViewportRect()`. Anchors do **not** scale with the layer: a right-anchored
window is pushed off screen by any scale above 1, which is why `ApplyScale`
places the window by position at any other scale. The options popup sits on its
own unscaled `CanvasLayer`, because otherwise dragging the scale slider would
resize the slider under the pointer.

The harness sets the default layout in memory (`HarnessUseDefaultLayout`)
before the geometry scenarios, so they don't depend on the tester's config.

## Overlay drawing traps

Three that cost a round trip each, all silent — the code looks right and the
screen disagrees.

A **`MenuButton` constructs itself flat**, and a flat button draws no stylebox
at all. Style it however you like; nothing appears until `Flat = false`.

**Two translucent layers don't composite to the same shade as one.** The
breakdown's split bar draws its own segment over the fainter one behind it, so
the same colour drawn as a single solid bar comes out duller. Where two modes
must match, build the *same* bar and vary what is split off it — don't swap in
`EffectBackground` for `SplitBackground`.

**The panel's height only ever grows.** Godot enlarges an anchored control to
fit its minimum size but never shrinks it back, and the panel hangs off a
`CanvasLayer`, so no container does it either. Left alone the window keeps the
height of the tallest breakdown it has ever drawn. `_Process` therefore assigns
`_panel.Size` down to `GetCombinedMinimumSize()` every frame — safe, because
Godot clamps that back up, so it can only remove space nothing asked for.

Note the asymmetry with the width above: width is pinned *by construction*
(nothing can influence `CustomMinimumSize`), height is corrected *every frame*.
Don't debug a stuck height by hunting for what set it — `Size` and
`GetCombinedMinimumSize()` disagreeing is the whole bug, so print both.

**NaN is under the mouse everywhere.** Every comparison with NaN is false, so
`Mathf.Clamp` passes it through and Godot's hit test answers yes at every point: a
control placed there takes all clicks and shows its cursor across the whole screen.
A saved one outlives a reinstall, since the config is in `user://`. Check `IsFinite`
on anything read from the config or the mouse before it becomes a position or size.

## Overlay persistence

The window is not tied to combat. `RdpsOverlay.ShouldShow` asks the **run**
(`RunLedger.HasData`), never the picked view — so ending a fight, walking into a
shop, or picking a fight that happens to be empty must not make it vanish; only
a run with nothing recorded yet draws no window. At startup `LoadLastPlayed`
adopts the last run played, so the meter is readable from the main menu on.

Which run that is comes from `rdps_meter/last-run.txt`, not from file modified
times — those are second-resolution, so two runs saved in the same second would
order arbitrarily and any test over them would flake. The mtime scan is only the
fallback for a missing pointer.

On the Run History page the meter follows the map point being looked at
(`RunHistoryLink`). The two sides share **no key**: the ledger files a combat
under act/coord/room, while a saved `RunHistory` keeps only map point types,
rooms and monsters — no coordinates. What they share is **order**, so the nth
fight of act N on the page is the nth combat the ledger recorded for act N.
Count *combat rooms*, not map points (one point can hold several rooms), and
count per act so a missing early fight doesn't shift later acts.

Paging onto a run (`NRunHistory.DisplayRun`, which also fires for the run the
page opens on) shows that run's **total** until a map point is focused — the
meter follows the run on screen, not only the fight under the cursor. Closing
the page (`OnSubmenuHidden`) releases it back to the meter's own view, which is
the run last played. **Nothing else releases it** — while the page is up the
picker lists the *page's* run (Total and its fights, no Live) and picking
stays on that run, without touching the player's saved Total/Live preference.

**A lost fight never reaches `EndCombatInternal`.** The killing blow parks a
pending loss and `ProcessPendingLoss` ends the combat by itself, so the fight a
run died in was tallied in memory and never saved; after a restart, and on the
history page, it read zero. `CombatLossPatch` saves it there too.

**Solo or party is a property of the run shown, not the session.**
`RunContext.IsSingleplayer` is only set when a run is set up, so a fresh launch
reads it as false, and the history page shows runs other than the one being
played. The overlay asks the shown run's roster (`PartySize`) and only falls
back to the session flag for a run that never saved one. Without that a solo run
came back after a restart as a one-row table, its breakdown gone. For the same
reason the live party is not added as zero rows while the history page drives
the meter.

`RestartScenario` and `RunHistoryBrowseScenario` (`SelfTestHistory.cs`) cover
this at full size: several three-act runs saved through the real path, a launch
simulated, every map point walked through a real overlay frame and compared
row for row, with a per-map-point time budget. The older history scenarios each
checked one fight of one player by its total, and passed through all of it.

A run other than the loaded one is read back off disk by `ArchivedRun`, keyed by
`RunHistory.Seed`. This used to refuse — only the run in memory resolved — which
showed a meter of zeroes over every finished run while its breakdown sat unread
in the save folder. Two things keep that safe. **A combat key is unique only
within a run**, so the run id rides on `HistoryFight` and the reader picks the
ledger from it; a reader that assumed the loaded run would return today's damage
under an old fight's name and look perfectly healthy in a test where only one
run had data. And the run id *inside* the file is checked against the one asked
for, because two seeds can fold to the same filename. A run with no file at all
is still the empty meter it always was — that case is real (older than the mod,
or pruned), just no longer the common one. Pruning is sized for browsing (60
runs), not for the handful you have in progress: a pruned file is the zeroes bug
coming back.

## Snapshots are cached — every mutator must `Touch()`

The overlay asks for a snapshot every frame; the numbers only move when a hit
lands. So `CombatLedger` caches its rendered rows against a `_revision`, and
`RunLedger.TotalSnapshot` caches the whole-run fold against `(structure,
per-combat revisions)`. Total is the **default** view and used to re-merge every
combat in the run sixty times a second — a cost that grew with every fight won,
so the meter was slowest deep into a run.

**The rule: anything that writes to `_ledgers` or `_names` calls `Touch()`.**
There are six such places (`Reset`, `ApplyHit`, `ApplyBlock`, `ApplyDot`,
`RecordName`, and `AccumulateInto` — which touches its *target*, not itself).
Forgetting one does not crash; it makes a number quietly stop moving, which is
why `SnapshotCacheScenario` walks every write path and re-reads after each.

The structural counter is **not** redundant with the revisions, though it looks
it. Every combat loaded from a file starts at revision zero, so two different
runs that both have one combat present *identical* fingerprints — without the
counter, loading run B after run A returns run A's numbers. The revision list is
also compared element-wise rather than hashed: hashing would collide eventually,
and in a damage meter a collision means silently wrong numbers.

`Snapshot()` hands the same list to every caller. That is safe only because rows
are never written to after construction — keep it that way.

## What a saved run has to carry

Anything the meter draws that isn't a number has to be **in the file**, because
after a restart there is no live `Player` to read it off. Class colour and icon
were read off `Player.Character` and never written down, so a reopened game
restored the numbers and drew every row the neutral grey.

Persist the **`ModelId`**, never the resolved asset. `CharacterVisuals` recovers
`NameColor` and `IconTexture` from the prototype in `ModelDb` at load — a saved
colour would freeze whatever the class looked like the day the file was written,
and a saved texture path breaks the moment the game moves its art. Both
properties belong to the prototype, not to a run's copy, so the lookup answers
exactly as the live model would. Resolution is best-effort in both directions:
an id that no longer names anything falls back to grey rather than throwing
while drawing.

The roster is **run-level, recorded per combat**. Not once per run, because the
meter can be installed mid-run and a co-op player can join one already going, so
there is no single moment the whole party is known; recorded before
`BeginCombat`, because that is what writes the file.

Every run saved before the roster existed has numbers and no party, and those
are exactly the runs the history page is for — so `ArchivedRun.AdoptRoster`
fills the gaps from `RunHistory.Players`, which records each player's character
itself. Only *missing* entries; a file that saved its own roster keeps it. Ship
a persistence change without this and the old data comes back correct in grey,
which reads as the bug not being fixed.

The trap when a row can come from two runs: the local player keeps their net id
across runs while the character changes, so the live visual cache is *wrong* for
an archived run rather than merely unhelpful. `VisualFor` skips the cache
entirely when the history page is on another run, and `_shownRun` drops the
cached rows when the page moves between runs — a `Row` bakes its colour in at
construction, and paging between old runs doesn't bump `RunLedger.Generation`.

## Damage accounting

The game's `DamageResult` splits a swing into three **disjoint** parts:
`BlockedDamage`, `UnblockedDamage` (HP actually lost) and `OverkillDamage` (the
excess on a killing blow). All three together sum to the post-modifier pre-block
swing, which is also `HitAttribution.Total`.

The meter counts `Blocked + Unblocked` — damage into block is damage done;
overkill is not. That happens to match the game's own `DamageResult.TotalDamage`,
but keep computing it explicitly: the ledger's choice is a product decision, not
a wrapper around whatever that property happens to mean.

Because dealt then equals `Total` on every hit except a kill, the pre-block
attribution shares normally carry over unchanged, and on a killing blow they all
scale down in the same proportion as the wasted excess.

## Running the self-test in game

It does work, contrary to an earlier conclusion. Build `-p:Harness=true`, copy
the dll into the game's `mods/RdpsMeter/`, and drop an empty `autotest.marker`
beside it; the mod then starts a run, enters a combat, runs every scenario and
quits.

**Build it against the installed game, not the default reference.** The
scenarios call game methods directly, so the harness needs
`-p:Sts2Ref=lib/sts2-<installed ver>.dll`. Against a `0.113` capture the csproj
also defines `STS2_0_113`, which adds the no-op context's `GameActionType`
override and the scenarios for content that build added (The Fool, Wuppy,
spills). Ship builds are unaffected: they reach version differences through
Prepare-gates, not the compiler. Check which version is installed by comparing
`md5sum` of the game's `sts2.dll` against the captures in `lib/`. Launch the game **directly** — `cd "<game dir>" && ./SlayTheSpire2.exe`
from WSL — and read stdout for `HARNESS COMPLETE` / `HARNESS FAILED`.

Two traps. `--headless` never reaches the main menu (exits 5 after ~2s), so the
harness never fires. And the launch is flaky: roughly half of attempts exit at
~3s having logged only ~65 lines, ending at the `SteamStatsManager` line — that
is a failed launch, not a failed test, so just retry until the log runs long.
Afterwards remove the marker and redeploy a plain `-c Release` build, or normal
play keeps auto-running the harness. Do that only once the run has finished: a
launch with no marker loads the mod and goes straight to the main menu, and the
log then shows `Initialized` with no `Auto-harness armed` line — which reads
like a broken harness and is only a missing marker.

Two things a new scenario must respect. The fight has **one** enemy, and killing
it ends the combat — after which `CreatureCmd.Damage` stops running the hooks the
ledger listens on, so every later scenario silently records nothing. A scenario
needing a killing blow should hand a built `DamageResult` straight to
`ApplyHit` instead. And don't switch the harness to a multi-monster encounter to
get around that: the all-enemy effects (Outbreak) and the Doom kill are written
against a single enemy and both break.

## Block accounting

Block counts **only when something hits it**. Nothing is booked as it is gained
— `BlockPool` just remembers the gain, itemized by who paid for it — and the
meter moves in `Creature.DamageBlockInternal`, the one place block is spent.
That is what makes overblock free: block still standing when the turn ends is
dropped unbooked.

Which gain gets the credit is two passes, in this order: the **wearer's own**
block first, oldest gain first (alone, that is plain FIFO across the turn's
cards, so the *later* excess is what goes uncounted); then whatever they could
not cover themselves, split **pro-rata** among the teammates who topped them up.

The pool is reconciled against the creature's real `Block` before every read, so
every path that removes block without telling us — the turn's own expiry, Expose,
Burrowed — needs no patch of its own.

Naming a gain is the awkward part. A card names itself through `cardSource`. A
potion comes from `PotionSource.Sole()`, because a thrown Block Potion reaches
the funnel knowing only its *receiver*, and in co-op that is not the thrower. A
relic or power has neither, and its hook is one the game never pushes onto its
own executing-model stack — so `BlockSource` reads the **call stack** in the
prefix of `CreatureCmd.GainBlock`, the last moment the granting model's frame is
still standing (the rest of that method is async). Push and pop pair exactly
because both sides run only for card-less gains, and a card preview — which
always carries its card — never touches either.

The call stack gives a **name but no owner** — it matches the frame's type against
the model database, and a prototype belongs to nobody — so the credit falls back
to whoever is *wearing* the block. That is right for every source that grants to
its own owner (Plating, Rampart, Frost) and wrong for one that gives block away:
Beacon of Hope hands half of your block to each teammate, and the giver is who
the meter should show. `ForeignBlockGrant` carries the owner for the span of such
a hook and outranks both other routes, being the innermost. Run
`tools/find-attribution-gaps.py` after a game update — it lists every source that
grants block to something other than its owner, which is the set that needs this.

Dexterity is pooled the way Strength is: every source stacks into one
`DexterityPower`, so `PowerOwnershipPatches.GrantedBy` records what granted each
share and the meter can say "Dexterity Potion" instead of "Dexterity".

## The Blocked meter is mitigation, not only block

Osty feeds it too. Summon is the Necrobinder's Defend, so damage their pet eats
in their place is booked on the Blocked meter under the pet's name — and a
Necrobinder who summons instead of blocking would otherwise read as having
mitigated nothing. Nothing above applies to it: there is no pool and no
attribution, because the mechanic is a **redirect**, not a gain.

`OstyCmd.Summon` sets the pet's max HP and hangs `DieForYouPower` on it. That
power overrides `ModifyUnblockedDamageTarget`, so in the damage funnel — *after*
the owner's block has already been spent — the unblocked remainder is retargeted
from the owner onto the pet. Three things follow, all the game's rules:

- **Attacks only.** The redirect is gated on `props.IsPoweredAttack()`
  (`ValueProp.Move` and not `Unpowered`), so poison, burn and every other
  non-attack HP loss goes straight through to the owner.
- **Only what the pet actually had counts.** `LoseHpInternal` reports the HP it
  really lost as `UnblockedDamage` and the rest as `OverkillDamage`, which the
  funnel then deals to the owner for real. Same line the damage side draws, and
  for the same reason: mitigation the pet was never big enough to provide is not
  mitigation.
- **Only *redirected* damage counts.** A pet sits in `CombatState.Allies`, so an
  enemy sweep across the side hits it as a target in its own right — damage that
  was never headed for the owner's HP. Keying off the redirect excludes that by
  construction rather than by a list of exceptions, and excludes a pet the owner
  spends deliberately (Sacrifice) for free.

Two patches, because no single point knows both facts:
`ModifyUnblockedDamageTarget` knows a redirect happened but not what it will be
worth, `LoseHpInternal` knows what was absorbed but not who for. The row's name
comes from the game's own `MonsterModel.Title`, so it reads "Osty" without the
mod shipping the word and reads correctly in every other locale — the same route
card rows already take. A test cannot check that name by comparing against the
same expression, which is why the scenario prints what it resolved to.

**The pet may not be the owner's own work.** `Legion of Bone` summons onto every
living ally at once, and `Bone Brew` is a targeted potion that can be thrown at a
teammate — so the Osty in front of you can be made largely of somebody else's
cards, and crediting the owner would read as the Necrobinder having mitigated
nothing. Same shape as Beacon of Hope, and fixed the same way: credit who paid.

`OstyCmd.Summon(ctx, summoner, amount, source)` is the one choke point — all 17
summon sources funnel through it, and it carries both halves, `summoner` being
who receives and `source` what caused it. Take the amount from
`SummonResult.Amount`, not the argument: `Hook.ModifySummonAmount` runs inside
and can change it. And wrap the returned `Task` rather than using a plain
postfix — it is async, so a postfix runs before the pet exists (the same rule the
effect-stack patches follow).

`PetPool` splits each absorb **pro-rata by contributed max HP**, and deliberately
does *not* track which hit point was spent. That is the whole reason this stayed
small. Osty is long-lived with sinks the meter has no business modelling — heals,
revives, an enemy sweep hitting it as a target, Sacrifice — and a FIFO pool over
that would need a reconciliation pass per sink, each one a way to drift. Shares
over lifetime contributions have nothing to reconcile. Note this is the *opposite*
choice from `BlockPool`, and both are right: block is a turn-scoped pot spent to
zero and refilled, so "the wearer's own first, oldest first" is an ordering a
player can actually see, whereas nobody thinks of Osty's sixth hit point as older
than its seventh.

**A revive is the one sink that is not a sink — it is a reset.** `OstyCmd.Summon`
has two arms: a living pet is topped up with `GainMaxHp`, which *adds*, while a
dead or absent one goes through `SetMaxHp`, which *replaces*. So a revived Osty is
made wholly of the summon that brought it back, and the cards that paid for the
hit points it died with bought nothing still standing. The pool was additive
either way, so a teammate who spent one Legion of Bone early kept drawing a share
of every absorb by a pet that was, by then, entirely somebody else's. Everything
else in the paragraph above still holds — the pool has nothing to reconcile
*within* a life, and this is a new life.

Read the game's own condition (`summoner.IsOstyAlive`, in a **prefix** — by the
postfix the pet has been revived and healed, so it always answers "alive") rather
than reproducing the rule: the two arms are one `if` in `OstyCmd.Summon`, and a
copy here would keep agreeing with today's build long after the game stopped
agreeing with the copy. Gate the reset on a summon that actually happened;
`Hook.ModifySummonAmount` can zero one out, and that path returns before touching
max HP at all.

Every scenario written before this summoned onto a *living* pet, so the replacing
arm went untested while looking thoroughly covered — and a Necrobinder's Osty
dying is the ordinary case, not an edge one. The harness now kills it outright
(`LoseHpInternal`, straight to zero) rather than swinging at it: damage aimed at a
pet spends its **owner's** block on the way past, since the funnel resolves
`PetOwner` before blocking, so a killing swing would book block too and the phase
would be asserting against two effects at once.

A potion resolves its owner directly here (`PotionModel.Owner` is the thrower),
unlike in the block funnel where `BlockSource` has to go through `PotionSource` —
there the potion is out of scope by the time block lands, here the game hands us
the model. Don't copy the `PotionSource` dance into a path that was given the
source.

## Relics and powers that shave HP loss

Tungsten Rod (1 a hit), Buffer (the whole hit), Beating Remnant (a per-turn
cap), and Hades Ancients' Hot Pot, Defensive Posture and Forge Armor act in
`Hook.ModifyHpLost`, after block, so nothing else on the Blocked meter sees
them. `HpLossReliefPatches` postfixes every method **named** `ModifyHpLost*`
with the hook's signature on any relic or power, the game's and other mods', and
books `trunc(in) - trunc(out)` when the HP is the wearer's own — a relic to its
owner, a power to whoever applied it (`NamedShares`), else the wearer. A shape,
not a list: it reads the arithmetic back rather than copying it. Self-harm and
a teammate's hit are left out. Applied with the late modded scan.

Matching the **name**, not the override, is the point: Hades Ancients runs its
own `IModifyHpLost…Final` hooks from a postfix on `Hook.ModifyHpLost`, a
dispatcher the meter never sees, and an override-only scan missed both of its
models. Its methods follow the game's naming, so the name is what survives.

**A relief is booked only for a real hit.** Mods that forecast the enemy's turn call
these hooks with no hit behind them, on every card played. On 0.114.0+ a relief
counts only inside `GetDamageResults` and is booked by `ApplyDamageResults`; before
that it is filed under the list `Hook.ModifyHpLost` returns and booked when the game
hands that list to `AfterModifyingHpLost…`, which it does only for a real hit.

**Intangible is two mechanisms.** It caps the hit at 1 in `ModifyDamage`'s Cap
stage, before block, and that is where its value is — so `DebuffMitigation`
also credits player-applied powers on the **target**, not only debuffs on the
attacker, and the existing replay removes Intangible like Weak. Its HP-loss arm
then sees 1 and changes nothing, so the two never overlap.

## Debuffs on the attacker

Weak and Strength loss on an enemy are mitigation, so they go on the Blocked
meter: `DebuffMitigation` re-runs each enemy hit on the party without them, and
what it would have cost extra is credited to whoever applied them. Booked as
ordinary `BlockStrand`s on the wearer, so a teammate's Piercing Wail reads as
given/received exactly like their Beacon of Hope.

Strength a player *gives* an enemy (Fight Me!, Philosopher's Stone, Brimstone)
is the same thing with the sign flipped: a **negative** strand, booked by the
same rules, so a teammate's Fight Me! lands on the wearer's breakdown as a cost,
is received back, and leaves the cost on whoever played it. This is the only
negative anything in the meter, and the user chose it deliberately over leaving
gifts out.

**Counted before block** — the user's call, and the game's order: `ModifyDamage`,
then `DamageBlockInternal`, then HP. So total mitigation of a hit is what it
would have cost minus the HP it did cost, however block and debuffs split it.
The block a debuff saved stays standing as overblock and is never booked. The
alternative (debuffs only count HP they saved) would read a debuff player as
zero whenever a teammate overblocked, which is exactly backwards.

The total is taken in **whole points**, `trunc(without) - trunc(actual)`,
because the game truncates the damage it deals; the decimal shares are scaled to
that. 12 → 4.5 is 8 prevented, not 7.5.

**Gifts are measured first, debuffs from what is left.** The cost is the
real hit minus the hit without the gifts, debuffs in place — the damage the
gift actually added, so Weak makes it cheaper. The debuffs are then measured
from that gift-less hit. The order is not cosmetic: measuring each against the
other's world (gift with Weak in place, Weak with the gift in place) counts the
Weak × Strength overlap twice — 12 with +1 and Weak would net 2.5 instead of the
true 12 − 9.75 = 2.25. One side has to absorb the overlap, and this way it is
the debuffs, so the cost always matches what the gift really did.

**Strength loss is not a modifier.** Every source stacks into one
`StrengthPower`, the enemy's own Ritual included, so excluding it from the list
would also remove the enemy's own Strength — and when the two cancel to zero
it is not in the list at all. So the counterfactual *adds back* what players
took (`restoredStrength` in `AttributionEngine.Recompute`, at the start of the
additive stage, gated by the caller on `IsPoweredAttack`). `StrengthLoss`
supplies the amount, two ways:

- **Temporary** losses are `TemporaryStrengthPower` debuffs standing on the
  enemy, read live — amount, `PowerOwnership` shares, and the name from its
  `Title`, which is its origin card/potion/relic. Expiry needs no bookkeeping.
- **Permanent** losses (Malaise, Resonance, Shared Fate) are negative Strength
  applied directly, recorded in `PowerOwnershipPatches`.

The trap is that a temporary debuff *also* applies a direct negative Strength,
which must not be recorded as permanent. They are paired by applier, and the
order flips: a fresh debuff applies its Strength from `BeforeApplied` (Strength
first), a merge from its `AfterPowerAmountChanged` (debuff first). Only a
*fresh* one may claim the Strength change before it, or a merge would claim a
Malaise the same player cast in between (`StrengthDownInterleavedScenario`).
Pairing ignores the amount on purpose: a hook that changes how much Strength
lands would make them differ, and a missed pair double-counts for the rest of
the fight.

Weak is named by its **granting card** like Strength and Dexterity
(`GrantedBy`), so a card doing both reads as one row — Malaise is one
"Malaise" row, not "Malaise" plus "Weak". Debuffs from several sources on one
hit share it by the usual scaled counterfactual, which is what splits the
interaction: Weak multiplies after Strength is added, so each makes the other
worth less.

Which hits count: an enemy dealer, and a target that is a player or a player's
pet (a pet's hit spends its owner's block first).

`EnemyStrength` is keyed **weakly by the enemy and never reset with the
combat**. That is load-bearing, not tidiness: Philosopher's Stone gives its
Strength from `AfterRoomEntered`, which runs *before* `StartCombatInternal` —
where `ClearPending` resets everything else — so a combat-start reset would
erase every gift it had just made. The harness reuses one enemy across
scenarios, so `Prep` clears it by hand.

The two relics apply with a **null applier**, so the owner is carried for the
span of their hooks by `RelicStrengthPatches` (Beacon of Hope's pattern, Task
wrapped). Fight Me! names its player as applier and needs nothing.

**Drawing a cost.** A negative tally is a hollow bar — the owner's class colour
as a 2px border over a faint wash — with its number in red (`CostTextColor`).
Not a shared "cost colour": any one would sit beside some class's own, and red
is the Ironclad's. Bars scale by magnitude; the percent column is blank on a
cost, and the shares are of what the party *gained*; the header total includes
costs. In a Received section a cost reads `+N` in white, because it comes back
off the Blocked section above. The harness's `CaptureCostLook` screenshots this
into the game's user folder (`rdps-cost-*.png`) for a person to check.

## When a row says "(none)"

Damage with a real dealer but no card is named from the game's executing-model
stack (`PlayerChoiceContext.LastInvolvedModel`). The trap is that the game
pushes onto that stack on **some routes and not others**, so the same effect can
be named or anonymous depending on how it fired. Orbs are the clearest case:
`OrbCmd` pushes when an orb is evoked and when a card triggers its passive, but
the orb's own end-of-turn trigger pushes nothing, so Glass and Lightning were
named only when evoked.

So when a source reads "(none)", don't ask whether the *effect* is handled — ask
whether **that route** pushes. The fix is always the same shape: push the model
onto `ExecutingEffect` (the supplemental stack `EffectSource` falls back to) in a
prefix, and pop it by wrapping the returned `Task`, never in a plain postfix —
an async method returns its Task long before the damage lands.

But "does that route push?" is the *second* question, not the first. **The stack
is read off whichever `PlayerChoiceContext` the damage call was handed**, so a
source that builds its own — `CreatureCmd.Damage(new BlockingPlayerChoiceContext(),
…)` instead of passing the one it was given — starts from an empty stack and is
anonymous no matter what the game pushed. Black Hole is the case: its
`AfterCardPlayed` dispatcher pushes it faithfully and its damage still read
"(none)", because the push landed on a context the damage never travelled on.
A pushing hook is therefore not evidence a source is fine, and that combination
is worth checking first — it is invisible to the reasoning that catches the
ordinary case, and reads as redundant to anyone tidying the patch list.

`tools/find-attribution-gaps.py` derives the whole list from a decompile, and it
has now been wrong twice in the same direction — by looking too narrowly, never
by over-reporting. It read only the override's own body (Black Hole deals through
a private helper the two hooks share), and it classified hooks only from
top-level `Hook.cs` methods, so the 18 `…Late`/`…Early` hooks dispatched inline
from a sibling's body matched nothing and were skipped rather than flagged. Both
are fixed, and unclassifiable hooks now print as `UNKNOWN` instead of vanishing.
When it reports nothing, check what it *declined* to look at before concluding
there is no gap.

Block is immune to all of this: `BlockSource` reads the real call stack instead,
which does not care what anybody pushed.

`EffectSource.Current` is a **hit's** name, and it stays behind after that hit
until the player's next card-less hit replaces it. Never use it to name anything
else. `GrantedBy` once did, so Hades Ancients' Meat Grinder (it swings after every
2-energy card) labelled the next relic-granted Dexterity or Weak on the Blocked
meter. Name a non-damage effect with `EffectSource.Resolve` on the context its
own hook was handed.

The mirror-image bug is a row named after the **wrong** thing rather than
nothing, and it happens where two naming windows are open at once. A potion that
draws a card runs the drawn card's triggers *inside* `OnUse`, so a Speedster hit
arrives with both a potion name and an effect name available. **The inner one
wins** — `EffectSource` before `PotionSource` in `AttributionEngine` — because
the inner effect is what dealt the hit; the outer merely caused it. A relic doing
the same draw was never wrong, so a working relic proves nothing about the potion
path. That precedence is only safe because `EffectSource` is set *or cleared* in
the prefix of the hit it names, so it can never be a leftover: a potion's own
damage runs with the potion on top of the stack, which is not a power/relic/orb
(and is skipped by the any-other-model fallback below), and the entry clears.

`BlockSource` deliberately goes the other way — a potion outranks the call stack
there — and that is not the same call: block from a thrown potion must be
credited to the *thrower*, and only `PotionSource` knows who that was. No
draw-triggered effect grants block or Strength today, so the two orderings do not
currently collide; a game update that adds one would need this thought through
again.

## Other mods' models

A character mod's turrets, runes and powers deal damage through the same
`CreatureCmd.Damage` as the game's, so **who** gets credit was never the
problem - the dealer is the player. What breaks is the **name**, and for
dealer-less damage the **credit**, because every fix above is a hand-kept list
of the game's own types. Three generic paths cover mods instead, none of which
knows any mod by name:

- **`ModdedSourcePatches`** pushes every non-card model from another mod's
  assembly onto `ExecutingEffect` around each of its `Task`-returning methods
  (151 across the Engineer, Runesmith and BaseLib, ~160 ms at startup). That
  covers a modded orb's unpushed end-of-turn passive (the Engineer's turrets), a
  model kind a mod invented (Runesmith's runes derive from `AbstractModel`
  directly), and a mod's own helper called from a card (Turret Push firing every
  turret). The name and owner are read by convention - a `Title` LocString, an
  `Owner` that is a Player or Creature - in `ModdedModels`, and only when a hit
  asks.
- **It is applied late**, from a deferred call after mod loading, not with the
  other patches. The meter's initializer runs before the mods loaded after it,
  so a scan at init - which is what `OrbPassiveSourcePatches` does - sees
  none of their types. That is exactly why turrets read "(none)" before this.
- **`EffectSource`'s fallback order** is: a power/relic/orb on the game's stack,
  then `ExecutingEffect`, then whatever other model the game pushed (a card, a
  rune). The card is last on purpose: a turret fired by Turret Push has the
  card on the game's stack and the turret on ours, and the turret dealt it. A
  potion is skipped there so `PotionSource` keeps naming potions as before.
- **A dealer-less hit while a modded power is on the game's stack** (the
  Engineer's Oil, which burns like Poison) is booked through `SourceAttribution`
  to the players who applied that power, or to the wearer if nobody did (Train
  Ramp). Game powers are excluded - Poison, Demise and Doom have their own
  paths, and a second registration would double-book them.
- **The same hit on a context the power built itself** (ARAM: Mayhem's Burn
  ticks on a fresh `ThrowingPlayerChoiceContext`) has an empty game stack -
  the Black Hole trap, in a mod - and `ExecutingEffect` can't help, being keyed
  by player while Burn is worn by an enemy. `RunningModdedPower` holds every
  modded power mid-method whoever wears it, and the damage prefix falls back to
  the innermost one **worn by the hit's target** - only when the game's stack
  has no power on top, so Poison still owns its own tick.

The trap this uncovered is general, not modded: **a hit can land on a target
inside another hit on that same target.** Oil burns from `BeforeDamageReceived`,
which runs after the outer attack's attribution is already pending and before it
settles. The per-target pending entries were a FIFO queue, so the burn settled
with the attack's attribution and the attack with the burn's - and the attack,
now dealer-less, was dropped. They are a stack now: the inner hit always settles
first. The Oil scenario fails without it.

What stays "(none)": a mod that deals damage from a method that is not on any
model (a static helper called from a non-model loop), or from a `Task<T>`
method (only plain `Task` is wrapped). Credit is still right in both cases. The
harness's `SelfTestModded.cs` drives the real Turret, Flamma rune and Oil by type
name and passes as skipped when a mod is not installed - so run it with the
Engineer and Runesmith subscribed when touching any of this.

## One modifier can be several models' work

The counterfactual engine credits a buff by removing it from the modifier list
and re-running the pipeline, so it can only credit what the list *mentions*. The
list is built by `Hook.ModifyDamageInternal` from the models whose own
`ModifyDamage*` returned a non-identity value — which means a model that changes
damage without being a listener is invisible to attribution, and its work is
silently folded into whichever listener consulted it.

Vulnerable is the case. `VulnerablePower.ModifyDamageMultiplicative` starts from
its own `DamageIncrease` (1.5) and then hands the running value to three models
that are not listeners, in this order: the dealer's **Paper Phrog** relic
(`+0.25`), the dealer's **Cruelty** (`+Amount/100`), and the target's
**Debilitate**, which doubles whatever bonus has accumulated (`amount +
(amount - 1)`). All four arrive as one number under `VulnerablePower`, so the
whole stack used to be credited to whoever applied Vulnerable and a teammate who
spent a card on Debilitate was credited nothing.

Note the order: Phrog and Cruelty are additive *on the bonus* (0.5 → 0.75 → 1.0),
and Debilitate doubles the total after them (→ 2.0). So Debilitate is worth more
on a dealer wearing Phrog, and the counterfactual measures that by construction
rather than by a synergy rule written anywhere.

`VulnerableBoosts` puts Debilitate and Cruelty back into the list so they become
ordinary credit candidates. **The exclusion is a Harmony prefix on their
`ModifyVulnerableMultiplier`, not a reimplementation of Vulnerable's formula**,
and that is the whole design. A mirror of the arithmetic would reproduce today's
numbers and then go quietly wrong the first time the game adds a fourth booster
or reorders the three — wrong in the direction that still looks right, since
every row would keep summing to the correct total. Letting the game's own method
run with one participant switched off cannot drift: a booster we don't know
about stays folded into Vulnerable's share, which is the behaviour that already
shipped, not a confident lie.

Paper Phrog is deliberately *not* a candidate. It is a `RelicModel` read off
`dealer.Player`, so it is always the dealer's own and there is nobody else to
credit — same reason a self-cast Cruelty is filtered out by the existing
"shares that are all the dealer's" test. Both still participate in every
counterfactual, which is what makes the teammate's Vulnerable credit *larger*
when the dealer is amplifying it. That is the engine's rule everywhere (a buff
is worth the damage it actually enabled), not a Vulnerable special case.

Weak has the identical shape — `WeakPower` folds in **Paper Krane** and
Debilitate's `ModifyWeakMultiplier` — and on the damage side needs nothing,
twice over: Krane is read off `target.Player`, and the damage meter never books
damage aimed at a player, while Debilitate's Weak arm needs the power on the
*dealer*, which only happens to an enemy. The Blocked meter does book enemy hits
on players now (see "Debuffs on the attacker"), and there both fold into Weak's
credit: Krane's share goes to whoever applied Weak rather than the player
wearing Krane, and a teammate's Debilitate goes to the Weak applier too. Moving
them out is the `VulnerableBoosts` pattern, unbuilt so far. `CoveredPower` reads other models elsewhere in its file but its
damage hook is self-contained. Those three are the whole class as of 0.110.1;
`grep -rn "public decimal Modify.*Multiplier"` over a decompile re-derives it.

## The dealer's own percentage buffs get their own rows

Credit for a buff the dealer gave themselves never moves (FFXIV convention), but
a **multiplicative** one is split out of the card's row in their breakdown:
Strike with Lethality reads "Strike 10, Lethality 5", not "Strike 15". Flat buffs
(Strength, Vigor) stay on the card. It's the user's call: "all own % buffs", no
list kept by name, so Double Damage, Pen Nib and modded relics come along.
Totals don't move; only `DealtByCard` gains keys, so no save format changes.

Two choices worth knowing. **The split is measured after teammates' credit and
inside the dealer's share**, in the world without teammates' buffs
(`OwnPercentages`). Folding the dealer's buffs into the teammates' normalization
pass would make a teammate's Vulnerable pay for half its overlap with Lethality,
which breaks the rule that a teammate's buff is worth what it actually enabled.
**A buff qualifies by its multiplier on this hit being above 1**, not by its class
overriding `ModifyDamageMultiplicative`: Hades Ancients' Pressure Points and its
siblings implement the mod's own `IModifyDamageMultiplicativeCompatibility`,
which a postfix on the *base* method applies. That same postfix is why the replay
reproduces them, since `Invoke` calls the listener virtually through the patched
base. Rows are named by the model's `Title` (localized), not by class name.

## An extra play is not a modifier

The counterfactual engine can only credit a model the game's modifier list
mentions, and that list holds the models whose `ModifyDamage*` returned something
other than the identity. Tag Team returns nothing of the sort: it raises a *play
count*, so an ally's attack on the marked enemy happens twice and the second time
arrives as an ordinary hit of the ally's with nothing on it to credit. The engine
is blind to it by construction, not by an omission anyone could find by auditing
the modifier list.

The credit is the whole extra play, less whatever other teammates' buffs took of
it — that is, the share that would otherwise have been the dealer's own. Without
the mark that play does not happen, which is the same rule Vulnerable is credited
under; a teammate's Vulnerable on the same hit is still worth exactly what it was
worth, and the two credits cannot overlap because one is taken from what the
other leaves.

Which of the plays are the granted ones is decided by index — the loop runs the
base plays first, so the granted ones are the last of them. When something else
raised the count too (Echo Form doubling the same card) the split between
grantors is arbitrary and harmlessly so, since an echo is the dealer's own work
and stays with the dealer either way. Only the count matters, never which index.

**Drop the grant on the way in, not on the way out.** A play loop can end without
playing every play it planned — `CombatManager.IsOverOrEnding`, the owner dying —
so consuming the grant on the last play leaves one standing after every loop that
ends early, and the card's *next* play would spend it. The prefix on
`Hook.ModifyCardPlayCount` clears it instead: that hook runs once per play loop,
for every card, before any of that loop's plays exist, and `TagTeamPower`'s own
postfix records into the cleared slot from inside the same call.

Echo Form needs none of this, and that is why the gap survived so long: it is the
same mechanic granted to yourself, so the extra play is already the dealer's own
damage and already lands on the right row. A working Echo Form proves nothing
about Tag Team.

**The Blocked meter follows the same rule, down a different funnel.** An attack
that also grants block, played twice off a mark, gives the second lot of block to
the buyer too — for the same reason the damage goes there, since without the mark
that block is never gained. The insertion point is not the modifier list, though:
block credit starts from `BlockAttributionEngine`'s *base strand*, the part left
once every player-owned modifier has taken its share, so that is the part
`BaseStrands` splits out. A teammate's Dexterity on the same gain keeps its own
strand either way. The two halves therefore share nothing but `BuyersOf`, and the
damage half passing says nothing about the block half — each needs its own
scenario.

Two smaller asymmetries, both deliberate. A block strand carries one name for
both the wearer's own breakdown and the given/received rows, so a bought play's
block reads "Tag Team" in the wearer's list rather than the card's name — where
the damage side keeps the card on the dealt row and says "Tag Team" only on the
given/received line. And the block side does not filter out a buyer who is the
card's own owner, where the damage side does: Tag Team cannot double its
applier's own card, so it cannot arise, and a strand owned by the wearer is block
the pool already treats as their own.

## A spill copies its first hit

Rain Shot and Omnislice hit the other enemies for the first hit's damage, through
`Hook.ModifyDamage` with `ModifyDamageHookType.Cap` alone — no modifiers, so the
counterfactual engine has nothing to remove and would hand the whole spill to the
dealer. `SpillAttribution` gives it the play's latest real hit's split instead,
scaled to its size. A non-`All` call used to be skipped outright, which on
0.113.0 meant the spill was not on the meter at all; any future partial-pipeline
caller lands here too, so check what it copies before assuming the rule fits.

## A card you were given is not your own

Blade Symphony and Largesse are the same blind spot one step further on. Tag
Team buys an ally an extra play of a card they own; these two create the card
itself — two Shivs in every ally's hand, a colourless card into one ally's —
and the receiver then plays an ordinary card of theirs. Nothing modified the
hit, so the modifier list holds nothing to remove and the counterfactual engine
credits the giver nothing. `BoughtPlay` treats both mechanics as one thing,
since the answer has the same shape: whoever paid, and the fractions to pay
them. Tag Team is asked first, so a gifted card doubled by a mark splits
arbitrarily between the two — the same harmless call the Echo Form case makes.

**The giver is not on the hook that reports the card.**
`Hook.AfterCardGeneratedForCombat` carries a `creator`, and for Largesse it is
right. `Shiv.CreateInHand` defaults `creator` to the *receiving* player, and
Blade Symphony passes none, so the hook names the person being handed the Shiv
as the person who made it. Nothing else on the hook recovers the giver, and the
card's `OnPlay` is an async method whose state machine is not a patch target
worth having. `PlayInFlight` tracks who is mid-play from `Hook.BeforeCardPlayed`
and `Hook.AfterCardPlayed` instead, and the giver is whoever else is playing
something. It answers only when exactly one other player is: two at once cannot
be told apart this way, and crediting neither is the honest result.

That tracker's entries can go stale — `OnPlayWrapper` returns without reaching
`Hook.AfterCardPlayed` when the owner dies or the combat ends — and that is
survivable rather than lucky. An entry is overwritten by that player's next
play, dropped at combat end, and only ever read to explain a card generated
*for somebody else*, which nothing but a card play does.

**The line is a card that did not exist.** Plot draws an ally cards and Tutor
moves one of theirs into hand; those cards were already the ally's, the
counterfactual is unknowable — which card? — and neither is credited. A created
card has an exact one: this Shiv, four damage. Without that line the same
argument reaches Energy Surge and every tempo card in the game.

The receiver's own Strength and Fan of Knives inflate a gifted Shiv, and all of
that inflation moves to the giver. It follows from the rule the engine uses
everywhere (a play is worth the damage it actually did), and it is the part most
likely to be questioned on screen: a Silent with stacked Strength makes somebody
else's Blade Symphony row large. That is the rule working, not a bug to fix.

## A card's name is not always `<ID>.title`

Rows read a card's bare name from `TitleLocString`, and the game does not hold
itself to that key: Dingy Dagger (0.113.0) picks `.title.dingy/.fine/.pristine`
by upgrade tier and has no plain `.title` in any language. A missing key
**throws** (`LocException`) rather than coming back empty, and the name is read
in the prefix of every hit — so the card's play hung, and in co-op the throwing
peer desynced. Every card name goes through `CardNames.Of`, which checks the key
exists and falls back to the game's own `Title` minus its `+N`. Never read
`TitleLocString` directly outside the harness.

Non-English tables fall back to English, so only a key English lacks can throw.
After a game update, sweep every model's title key against the English table
(extract `localization/` from the `.pck`); on 0.113.1 Dingy Dagger was the only
gap. Watch the classes that compute `Title` — the Temporary* powers name their
origin model, monsters use `.name`.

## Checking a new game version

When the game updates, `tools/capture-sts2.sh` grabs the new `sts2.dll`. Three
checks answer "does the mod still work": rebuild against it (catches changed
signatures the mod calls directly), run the binding verifier (catches renamed
Harmony targets), and diff full decompiles of the old and new assemblies —

```
ilspycmd -p -o out-<ver> -r lib lib/sts2-<ver>.dll   # ~40s for a 9 MB assembly
tools/decompile-diff.sh out-<old> out-<new>          # which files differ
tools/decompile-diff.sh out-<old> out-<new> <file>   # what actually changed in one
```

— which is the only one that catches *behavioural* changes, like the new
multiplayer card 0.108.0 added. A patch release often touches only the `.pck`,
leaving the managed assembly identical apart from the commit hash in
`AssemblyInfo.cs`; that diff says so in seconds and no rebuild is needed.

Use the script rather than a plain `diff` on a single file. **ilspy renumbers
every compiler-generated name after the point of a change** — async state
machines and lambda display classes are `_003C…__DisplayClass21_0` and become
`22_0` when anything earlier shifts — and it emits `//IL_` offset comments that
move with them. One new field therefore produces hundreds of diff lines with no
behaviour in them, which is exactly the condition under which a real change in
the next file gets skimmed past. 0.110.1 is the case: `AutoSlayer.cs` read as a
rewrite and was a single added `bool`. The filter is blunt on purpose and drops
whole lines mentioning generated names, so it narrows the question rather than
answering it — when a file matters, read it.

Read `Only in` lines as carefully as `Files … differ`. A deleted model is a
compile error you will find anyway, but a **renamed or reworked** one is not:
0.110.0 deleted `OutbreakPower` and rebuilt Outbreak as a skill that applies
Poison and triggers it, so the mod compiled fine against everything it still
referenced while the card's whole payload stopped being attributed. Diff the
`Models.Cards`/`Powers`/`Relics` folders for `CreatureCmd.Damage`, `GainBlock`
and `PowerCmd.Apply` lines specifically — those three are what the meter reads.

**The three checks do not cover the fourth failure: a method that still binds
but is no longer the one that runs.** 0.110.0 moved CombatManager's per-combat
fields into a `CombatTurnState` and gave `StartCombatInternal` /
`EndCombatInternal` private overloads taking one. `EndCombatInternal` kept its
old public no-argument signature as a *wrapper*, so `nameof` still resolved and
the verifier still said ok — but the ordinary end of a fight runs
`CheckWinCondition -> EndCombatInternal(turnState)` and never touches the
wrapper. The meter would have stopped closing out combats with every check
green. When a diff shows a method gaining an overload, ask which one the
*callers* use, and bind to the one they funnel through
(`LifecycleTarget.Resolve`). A rebuild cannot see this and neither can the
binding verifier; only reading the call sites can.

0.113.0 did it again, to the damage funnel itself: the core `CreatureCmd.Damage`
moved onto a new overload taking `IEnumerable<DamageTargetData>` (per-target hit
VFX), the `IEnumerable<Creature>` one became a non-async wrapper, and
`AttackCommand` calls the new one directly — so every card attack would have
skipped a patch still bound to the wrapper. That one at least failed loudly
(`EffectSourcePatches` matched no overload); the next may not. Run the verifier
binary with `VERIFY_TARGETS=1` to print the exact signature each patch bound,
which is the quickest way to read "is this still the overload the callers use".

0.114.0 broke the funnel a third way: **the same method now runs twice per
hit**. `CreatureCmd.GetDamageResults` works the whole hit out first, calling
`DamageBlockInternal` / `LoseHpInternal` with `dryRun: true`, and
`ApplyDamageResults` then calls them again for real. Card damage previews run the
same dry pass with no hit behind it. Everything bound fine, and the Blocked meter
silently doubled. Any patch that *books* on a funnel internal has to skip the dry
call (`DryRun.Of(__args)`). The harness's block scenarios catch it, and 18 of
them fail without the check. When a diff shows a method gaining a `dryRun` or
`preview` flag, grep the patches for it.

0.115.0 did both at once to `HpLossReliefPatches`, and the verifier saw neither,
because that patch is a **scan**, not a declared `[HarmonyPatch]`. Every
`ModifyHpLost*` gained a trailing `DamagePreviewTiming`, so an exact signature
match watched zero methods (the log line `Watching 0 HP-loss reductions` is the
tell). And `CreatureCmd.Damage` now calls `GetDamageResults` twice per hit
(before and after `BeforeDamageReceived`), while Poison's preview calls it with
the poisoned player as target and no dealer. Reliefs are therefore collected
during `GetDamageResults` and booked on entry to `ApplyDamageResults`. Measured:
old code books nothing, the signature fix alone books every relief twice. Any
other patch that books from inside `GetDamageResults` needs the same treatment.

The verifier resolves the game assembly's own dependencies out of `lib/` by
name, so when the game picks up a new one (0.110.0 added Sentry) the fix is to
drop that dll in beside `sts2.dll` — it is gitignored like the rest. Without it
every patch reports as failed at once, which looks like catastrophe and is
actually a missing file.
