using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;

namespace RdpsMeter;

/// <summary>
/// The live in-combat damage meter. A self-owned CanvasLayer parented to the scene root (rather than the game's own UI
/// tree) so it draws on top of everything without inheriting the game's layout or theme. It shows one row per player in
/// the combat - every player from the start, at zero, so the window's width is fixed and its height depends only on the
/// party size - with the player's name, a bar tinted to their class colour, and their number. The panel is a bordered
/// window that starts near the top-right and can be dragged by its header; only the header's controls and the rows
/// (hover) take the mouse, so the rest never intercepts a click meant for the game underneath. Hovering a row pops an
/// instant styled breakdown of that player's damage - the same table-with-bars look. In a solo run there is nobody to
/// credit, so the row and its hover collapse into one: the panel shows the breakdown directly and carries the total in
/// its header.
///
/// The header carries two independent choices. The arrows either side of the title page between meters (see
/// <see cref="MeterMode"/>) - rDPS, which moves damage to whoever's buffs bought it; aDPS, the damage the player
/// themselves dealt; and Blocked, the damage their block stopped - and the button on the right picks which tally to read
/// it over: this combat, the run total, or one earlier fight. The meter is remembered between sessions; the tally resets
/// to the run total with each run. The title between them names the meter and carries its number - the player's own
/// alone, the party's summed in co-op - so the header states the answer and the body breaks it down.
///
/// Hard against the right edge, the minus collapses the window and becomes the plus that opens it again. Collapsed,
/// the window is that plus and nothing else: a square the height of the header it replaces, which is also still the
/// drag handle. Everything else goes - the body, the arrows, the tally picker, and the title too, since a title the
/// window is too narrow to finish is worse than none. The square opens centred on the mark that was clicked, so the
/// button stays under the pointer. That state is remembered between sessions, safely, because what is left on screen
/// is the button that brings it all back.
///
/// Nothing short of an empty run takes the window away - not ending a fight, not leaving the run for the main menu - so
/// the numbers stay readable after the match; see <see cref="ShouldShow"/>.
/// </summary>
internal static class RdpsOverlay
{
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

        // Install runs during mod init while the root is still building its children and rejects a direct AddChild;
        // defer to the next idle frame as the engine requires.
        tree.Root.CallDeferred(Node.MethodName.AddChild, new RdpsOverlayNode());
        _installed = true;
        GD.Print("[RdpsMeter] Overlay installed");
    }

    /// <summary>
    /// Whether the window should be on screen. Nothing about leaving a fight, a room or the run itself takes it away:
    /// once the loaded run has recorded anybody, the meter stays up so its numbers can still be read at the shop, on the
    /// map or back at the main menu. Only a run nothing has been recorded for yet - a fresh install, or a brand-new run
    /// before its first fight - draws no window, since there would be nothing in it. Deliberately asks the run rather
    /// than the picked view, so picking an empty fight cannot make the whole window vanish.
    ///
    /// The run history page is the one place an empty meter is worth drawing: a fight there whose numbers we do not
    /// have is answered with an empty window under that fight's name, which says "nothing recorded" where no window at
    /// all would just look broken.
    /// </summary>
    internal static bool ShouldShow(bool inCombat)
    {
        return inCombat || RunLedger.HasData || RunHistoryView.Fight != null;
    }
}

internal sealed partial class RdpsOverlayNode : CanvasLayer
{
    // One width for both windows, so nothing reflows as names or numbers change and the hover breakdown lines up with
    // the panel it came from. The width is the player's to choose - the corner grip drags it between these bounds - but
    // never the content's: anything too long for its column is cut short rather than allowed to widen the window, so
    // every label in a row must either reserve a column or clip. The minimum is what the header needs to keep its
    // arrows, a few characters of title, the picker, the gear and the minimize button apart.
    private const float DefaultWidth = 320f;
    private const float MinWidth = 280f;
    private const float MaxWidth = 640f;

    // Height is the content's by default and the player's once they drag the grip up: a cap on how many lines the body
    // shows, the rest folded into one "+N more" line. Counted in lines rather than pixels so it never cuts a row in
    // half; LineStep is roughly one row plus its spacing, which is how far the grip must move to add or drop one. Below
    // MinLines there is nothing left worth reading, so the cap stops there.
    private const int MinLines = 3;
    private const float LineStep = 24f;

    // The options popup's two sliders, in percent.
    private const float DefaultOpacity = 0.9f;
    private const int MinScalePercent = 75;
    private const int MaxScalePercent = 150;

    // Reserved columns for the two right-hand numbers. Generous enough that realistic tallies never reach the trim,
    // since the name beside them is the cheaper thing to shorten.
    private const float ValueColumn = 56f;
    private const float PercentColumn = 44f;

    // The header's zones, measured in from the right edge: the minimize button hard against the edge, the view picker
    // left of it, and left of that the meter title flanked by its arrows. Fixed sizes rather than a container, so
    // neither a long fight name nor a long title can push the other around - or the window wider (see the DefaultWidth
    // note above). The picker is what gave up the room the minimize button needed, rather than the title: a fight's name
    // already clips happily, while the title is the one thing here meant to be read at a glance.
    private const float MenuWidth = 96f;
    private const float ArrowWidth = 24f;
    private const float MinimizeWidth = 22f;
    private const float GearWidth = 20f;

    // Where the gear's slot ends, measured in from the right: the window's own margin, the minimize button, and a hair
    // of space. The gear sits immediately left of that.
    private const float GearInset = 6f + MinimizeWidth + 2f;

    // The right-hand edge the picker and everything left of it are measured in from: the minimize button, the gear, and
    // a gap so the gear does not sit hard against the picker's chip.
    private const float GearGap = 4f;
    private const float MenuInset = GearInset + GearWidth + GearGap;

    // The drawn arrowheads and caret, in pixels rather than in font sizes - these are polygons now, not characters.
    // Sized to sit alongside the minimize mark's 13px arm without either looking like the bigger control.
    private const float ArrowGlyphWidth = 11f;
    private const float ArrowGlyphHeight = 12f;

    // Wider than tall: a dropdown caret is a flat wedge, where a paging arrow is a sharp one.
    private const float CaretGlyphWidth = 9f;
    private const float CaretGlyphHeight = 5f;

    private const float HeaderHeight = 28f;

    // Collapsed, the whole window is this square and nothing else - as tall as the header it replaces, so collapsing
    // reads as the window shrinking to its own button rather than swapping in a differently-sized one.
    private const float MinimizedSide = HeaderHeight;

    // Warm blue, bright enough to read on the translucent header at the title's size.
    private static readonly Color TitleColor = new(0.541f, 0.706f, 0.973f);

    private sealed class Row
    {
        public required Control Container { get; init; }
        public required ProgressBar Bar { get; init; }
        public required Label Rdps { get; init; }
        public required Label Percent { get; init; }
        public required Color Color { get; init; }

        // The two looks the bar switches between as the player's total changes sign (see CostBarStyle).
        public required StyleBoxFlat Fill { get; init; }
        public required StyleBoxFlat Hollow { get; init; }
        public bool ShowingCost { get; set; }
    }

    // A cost - a negative tally on the Blocked meter, damage a player's gift to an enemy added - is drawn as an outline
    // in the owner's own colour, with its number in this red. Any single "cost colour" would sit beside some class's
    // own: red is the obvious one and it is already the Ironclad's. The outline keeps whose it is, and red text appears
    // nowhere else in the meter.
    private static readonly Color CostTextColor = new(1f, 0.541f, 0.502f);

    // A player's look, captured while they are on-screen so their row keeps its class colour, icon and name after
    // combat ends and the live combat state (the only place these come from) is gone.
    private readonly record struct PlayerVisual(Color Color, Texture2D? Icon, string Name);

    // What a row is tinted when nothing can say whose it is - no live player, no saved roster, no resolvable character.
    private static readonly Color UnknownPlayerColor = new(0.7f, 0.7f, 0.7f);

    // Which tally the meter is showing: the whole run's total, the active/most-recent combat, or one picked fight.
    private enum ViewKind
    {
        Total,
        Current,
        Combat,
    }

    private readonly Dictionary<ulong, Row> _rows = new();
    private readonly Dictionary<ulong, PlayerVisual> _visuals = new();
    private PanelContainer _panel = null!;
    private DragHandle _header = null!;
    private Label _title = null!;
    private Button _prev = null!;
    private Button _next = null!;
    private MenuButton _menu = null!;
    private Button _minimize = null!;
    private MinimizeGlyph _glyph = null!;
    private Button _gear = null!;
    private ResizeGrip _grip = null!;
    private StyleBoxFlat _panelStyle = null!;
    private StyleBoxFlat _tooltipStyle = null!;

    // The options popup lives on a layer of its own that is never scaled: dragging the scale slider would otherwise
    // resize the slider under the pointer mid-drag.
    private CanvasLayer _settingsLayer = null!;
    private PanelContainer _settings = null!;
    private HSlider _opacitySlider = null!;
    private HSlider _scaleSlider = null!;
    private Label _opacityLabel = null!;
    private Label _opacityValue = null!;
    private Label _scaleLabel = null!;
    private Label _scaleValue = null!;
    private Button _resetSize = null!;

    // Set when the popup opens, so it is placed under the gear then and stays put. Following the gear every frame
    // made the scale slider unusable: scaling moves the gear, which moved the popup, which moved the slider under the
    // pointer mid-drag. Nothing else can move the window while the popup is open - a click on the header closes it.
    // Counts frames rather than being a flag: the popup is placed on the frame it opens and on the next, after Godot has
    // laid it out once, in case its first measured size was not yet its real one.
    private int _placeSettings;

    // The player's chosen size, scale and background opacity, restored from the config.
    private float _width = Mathf.Clamp(OverlayLayout.LoadWidth(DefaultWidth), MinWidth, MaxWidth);
    private int? _maxLines = OverlayLayout.LoadMaxLines() is int lines ? Math.Max(MinLines, lines) : null;
    private float _scale = Mathf.Clamp(
        OverlayLayout.LoadScale(1f), MinScalePercent / 100f, MaxScalePercent / 100f);
    private float _opacity = Mathf.Clamp(OverlayLayout.LoadOpacity(DefaultOpacity), 0f, 1f);

    // How many lines the body would need with no cap at all - what a drag back down past the bottom compares against to
    // hand the height back to the content. Set wherever the body is laid out.
    private int _fullLines;

    // The line standing in for the party rows a cap hides (co-op only; the solo breakdown builds its own), and the text
    // it was last drawn with, so it is rebuilt only when that changes.
    private Control? _moreRow;
    private string? _moreSignature;

    // The tooltip's own cap: as many lines as fit on the screen, so a long breakdown folds instead of running off it.
    private int? _tooltipLines;

    // What the window looked like when the grip was grabbed; a drag is measured from there.
    private float _dragStartWidth;
    private int _dragStartLines;
    private TriangleGlyph _caret = null!;
    private MarginContainer _body = null!;
    private VBoxContainer _list = null!;
    private PanelContainer _tooltip = null!;
    private VBoxContainer _tooltipList = null!;
    private IReadOnlyDictionary<ulong, RdpsRow> _snapshot = new Dictionary<ulong, RdpsRow>();
    private ulong? _hovered;
    private string? _tooltipSignature;

    // The breakdown currently drawn in the panel body (solo only), so a steady tally costs nothing to redraw.
    private string? _bodySignature;
    private bool _clampPending;

    // Total or Live, whichever the player last picked by hand, restored from the config. It is what the picker opens
    // on, what a new run returns it to, and what a picked fight falls back to once it has left the run - so choosing
    // Live once sticks across fights, runs and restarts. Picking a single fight never changes it.
    private ViewKind _preferredView = OverlayLayout.LoadLiveView() ? ViewKind.Current : ViewKind.Total;

    // The picked view. When Combat, _viewKey is the chosen fight's combat key.
    private ViewKind _viewKind;
    private string? _viewKey;

    // Which meter the arrows have landed on. Restored from the config on the first frame, so the window comes back on
    // whichever one was last read rather than always on rDPS.
    private MeterMode _mode = OverlayLayout.LoadMode();

    // Whether the window is collapsed to its bare header, restored from the config the same way the meter is. Collapsed
    // it keeps only the title and the button that opens it again - so it is never lost, only got out of the way.
    private bool _minimized = OverlayLayout.LoadMinimized();

    // Whether the run being shown has nobody to credit, recomputed each frame. With no teammates, rDPS and aDPS are the
    // same number, so a solo run is offered one of them, drawn under the name they share, and the arrows page between
    // that and Blocked rather than through all three.
    private bool _solo;

    // The run generation the cached rows/visuals belong to; a change means a new run, so they must be rebuilt.
    private int _generation = -1;

    // The archived run the cached rows were drawn for, or null when they belong to the loaded run. Tracked separately
    // from the generation because paging the run history between old runs changes what is drawn without starting one.
    private string? _shownRun;

    // The translation revision the drawn text belongs to; a change means the player switched language, so every label
    // must be redrawn in the new one (and given that language's font).
    private int _locale = -1;

    // Menu item ids: the combat's index for each fight, and two out-of-range ids for the fixed views. These must be
    // non-negative: PopupMenu.AddItem reassigns any negative id to the item's own index, which would collide the fixed
    // views with the first fights (Total onto fight 0, Live onto fight 1) and send every pick to the wrong view.
    private const int IdTotal = int.MaxValue;

    // The fights the picker was last opened on, so a pick names the fight it showed rather than re-reading a list that
    // may belong to a different run by then.
    private IReadOnlyList<CombatInfo> _menuFights = Array.Empty<CombatInfo>();
    private const int IdCurrent = int.MaxValue - 1;

    public override void _Ready()
    {
        Layer = 128;

        // Anchor to the top-right, dropped down past the build/version text and a little in off the edge. Dragging the
        // header detaches it to free positioning. The panel ignores the mouse so clicks fall through to the game.
        _panel = new PanelContainer
        {
            AnchorLeft = 1f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 0f,
            GrowHorizontal = Control.GrowDirection.Begin,
            GrowVertical = Control.GrowDirection.End,
            OffsetTop = 144f,
            OffsetRight = -40f,
            CustomMinimumSize = new Vector2(_width, 0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _panelStyle = WindowStyle();
        _panel.AddThemeStyleboxOverride("panel", _panelStyle);

        var root = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddThemeConstantOverride("separation", 0);

        _header = new DragHandle { CustomMinimumSize = new Vector2(0f, HeaderHeight) };
        _header.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, 0.06f),
            BorderColor = new Color(1f, 1f, 1f, 0.12f),
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
        });
        _header.Init(_panel, _ => OverlayLayout.SavePosition(OpenPosition), () => ViewSize);

        // Which meter is being read, between the two arrows that page through them: the header's headline, so it is the
        // one thing in the window drawn large and in colour. It sits in the space left of the view picker and clips
        // rather than growing, like everything else here.
        _title = new Label
        {
            Text = ModeName(),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ClipText = true,
            AnchorLeft = 0f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 1f,
            OffsetLeft = 6f + ArrowWidth,
            OffsetRight = -(MenuWidth + MenuInset + ArrowWidth),
        };
        _title.AddThemeFontSizeOverride("font_size", 19);
        _title.AddThemeColorOverride("font_color", TitleColor);
        _header.AddChild(_title);

        // The arrows page between meters. They take the mouse, so a click switches instead of starting a header drag.
        _prev = ArrowButton(GlyphDirection.Left, left: true);
        _next = ArrowButton(GlyphDirection.Right, left: false);
        _prev.Pressed += () => StepMode(-1);
        _next.Pressed += () => StepMode(1);
        _header.AddChild(_prev);
        _header.AddChild(_next);

        // View picker, pinned to the right of the header: Total, Live, then one entry per fight. It takes the mouse (so
        // a click opens the menu rather than starting a drag) while the rest of the header stays a drag surface. The
        // menu is rebuilt each time it opens, so it always lists the fights seen so far.
        _menu = new MenuButton
        {
            Text = Loc.T("view.total"),

            // Godot's MenuButton constructs itself flat, and a flat button draws no stylebox at all - which is why the
            // chip below was invisible however firmly it was styled. Turn that off before styling it.
            Flat = false,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ClipText = true,
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = -(MenuWidth + MenuInset),
            OffsetRight = -MenuInset,
            OffsetTop = -11f,
            OffsetBottom = 11f,
        };
        _menu.AddThemeFontSizeOverride("font_size", 12);
        _menu.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.9f));
        _menu.AddThemeColorOverride("font_hover_color", Colors.White);
        _menu.AddThemeStyleboxOverride("normal", ToggleStyle(0.18f));
        _menu.AddThemeStyleboxOverride("hover", ToggleStyle(0.26f));
        _menu.AddThemeStyleboxOverride("pressed", ToggleStyle(0.32f));

        PopupMenu popup = _menu.GetPopup();
        popup.AddThemeStyleboxOverride("panel", WindowStyle(contentMargin: true));
        popup.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.85f));
        popup.AddThemeColorOverride("font_hover_color", Colors.White);
        ApplyLocaleFonts();
        popup.AboutToPopup += RebuildMenu;
        popup.IdPressed += OnViewPicked;
        _header.AddChild(_menu);

        // The dropdown caret, drawn inside the button's right padding rather than appended to its caption: the caption
        // is the fight's name, which the self-test and the clipping both read, and neither wants a glyph glued to it.
        // Anchored to its own slot in that padding rather than right-aligned across the whole button: a drawn glyph
        // centres itself in the box it is given, so the box is what places it.
        _caret = new TriangleGlyph(
            GlyphDirection.Down, CaretGlyphWidth, CaretGlyphHeight, new Color(1f, 1f, 1f, 0.75f))
        {
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 1f,
            OffsetLeft = -(5f + CaretGlyphWidth),
            OffsetRight = -5f,
        };
        _menu.AddChild(_caret);

        // Collapse the window and open it again. It shows the inverse of whatever it just did - the minus that took
        // the window away becomes the plus that brings it back.
        //
        // The button carries no text: its mark is drawn as bars by MinimizeGlyph, centred on the button's own middle.
        // Set as a font glyph it was not centred and could not straightforwardly be made so - a font centres a line
        // box, not the ink inside it, and "+" and "-" sit differently within theirs, which is why the plus read as
        // high while the minus looked settled. Drawing it also sidesteps the question of whether the font has a real
        // minus sign at all.
        _minimize = new Button
        {
            Flat = true,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            AnchorTop = 0f,
            AnchorBottom = 1f,
        };
        _minimize.Pressed += ToggleMinimized;
        _glyph = new MinimizeGlyph { MouseFilter = Control.MouseFilterEnum.Ignore };
        _minimize.AddChild(_glyph);
        _glyph.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _minimize.MouseEntered += () => _glyph.Tint(Colors.White);
        _minimize.MouseExited += () => _glyph.Tint(TitleColor);
        _header.AddChild(_minimize);

        // The options gear, between the picker and the minimize button. Its mark is drawn like every other one here.
        _gear = new Button
        {
            Flat = true,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 1f,
            OffsetLeft = -(GearInset + GearWidth),
            OffsetRight = -GearInset,
        };
        var gearGlyph = new GearGlyph(TitleColor);
        _gear.AddChild(gearGlyph);
        gearGlyph.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _gear.MouseEntered += () => gearGlyph.Tint(Colors.White);
        _gear.MouseExited += () => gearGlyph.Tint(TitleColor);
        _gear.Pressed += () =>
        {
            _settings.Visible = !_settings.Visible;
            _placeSettings = _settings.Visible ? 2 : 0;
        };
        _header.AddChild(_gear);

        _body = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _body.AddThemeConstantOverride("margin_left", 10);
        _body.AddThemeConstantOverride("margin_right", 10);
        _body.AddThemeConstantOverride("margin_top", 6);
        _body.AddThemeConstantOverride("margin_bottom", 6);

        _list = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _list.AddThemeConstantOverride("separation", 4);
        _body.AddChild(_list);

        root.AddChild(_header);
        root.AddChild(_body);
        _panel.AddChild(root);
        AddChild(_panel);

        // The resize grip: a layer child rather than a panel child, because the panel is a container and would stretch
        // anything put in it over the whole window. Kept on the panel's bottom-right corner each frame.
        _grip = new ResizeGrip(OnGripStart, OnGripDrag, OnGripEnd, ResetSize);
        AddChild(_grip);
        ApplyMinimized();

        RestorePosition();
        ApplyScale(_scale, keepScreenSpot: false);

        // The hover breakdown: a matching floating window of the same table-with-bars rows, positioned by hand and
        // shown only while a row is hovered.
        _tooltip = new PanelContainer
        {
            CustomMinimumSize = new Vector2(_width, 0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        _tooltipStyle = WindowStyle(contentMargin: true);
        _tooltip.AddThemeStyleboxOverride("panel", _tooltipStyle);
        _tooltipList = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _tooltipList.AddThemeConstantOverride("separation", 4);
        _tooltip.AddChild(_tooltipList);
        AddChild(_tooltip);

        BuildSettings();
        ApplyOpacity();
    }

    public override void _Process(double delta)
    {
        ProcessFrame();
        PlaceChrome();
    }

    private void ProcessFrame()
    {
        // A new (or reloaded) run replaces the roster: drop the cached rows and player visuals so they rebuild for the
        // character being played now instead of lingering as the previous run's, and return the picker to the total.
        int generation = RunLedger.Generation;
        if (generation != _generation)
        {
            _generation = generation;
            _viewKind = _preferredView;
            _viewKey = null;
            _visuals.Clear();
            foreach (Node child in _list.GetChildren())
            {
                _list.RemoveChild(child);
                child.QueueFree();
            }

            _rows.Clear();
            _moreRow = null;
            _bodySignature = null;
        }

        // Paging the run history onto a different run is the same problem a generation bump solves, and does not bump
        // one: a row is built with its colour and icon baked in, so the rows cached for the run just looked at would
        // keep their tint over the next run's numbers. Same net id, different character.
        string? shownRun = ArchivedRunId();
        if (shownRun != _shownRun)
        {
            _shownRun = shownRun;
            foreach (Node child in _list.GetChildren())
            {
                _list.RemoveChild(child);
                child.QueueFree();
            }

            _rows.Clear();
            _moreRow = null;
            _bodySignature = null;
        }

        // A language switch leaves every drawn label in the old language - the cached signatures only track the
        // numbers, so nothing would otherwise redraw. Drop them and the rows so the next pass rebuilds the text, and
        // re-font the header, which is built once and lives across the change.
        int locale = Loc.Revision;
        if (locale != _locale)
        {
            _locale = locale;
            ApplyLocaleFonts();
            foreach (Row row in _rows.Values)
            {
                _list.RemoveChild(row.Container);
                row.Container.QueueFree();
            }

            _rows.Clear();
            DropMoreRow();
            _bodySignature = null;
            _tooltipSignature = null;
        }

        bool inCombat = CombatManager.Instance is { IsInProgress: true };

        // Capture every live player's class colour, icon and name while combat is running, so their rows keep the
        // right look after the fight ends and the combat state is gone.
        IReadOnlyList<Player> livePlayers = inCombat
            ? CombatManager.Instance?.DebugOnlyGetState()?.Players ?? Array.Empty<Player>()
            : Array.Empty<Player>();
        foreach (Player player in livePlayers)
        {
            // Only once per player per run. None of this can change while a run is going, and all three are dearer than
            // they look: IconTexture rebuilds its path string and goes to the texture cache, and PlayerIdentity.Name
            // calls into the platform layer. A new run clears the cache through the generation check above, which is
            // the only time these answers differ.
            if (!_visuals.ContainsKey(player.NetId))
            {
                _visuals[player.NetId] = new PlayerVisual(
                    player.Character.NameColor, player.Character.IconTexture, PlayerIdentity.Name(player));
            }
        }

        _snapshot = SelectedView().ToDictionary(r => r.NetId);

        bool visible = RdpsOverlay.ShouldShow(inCombat);
        _panel.Visible = visible;
        if (!visible)
        {
            _tooltip.Visible = false;
            return;
        }

        // A restored position could be off-screen if the resolution shrank since; pull it back into view once, after
        // the window has a measured size.
        if (_clampPending && _panel.Size.X > 0f)
        {
            // The size the window is about to be, which is its minimum - GetCombinedMinimumSize recomputes on demand,
            // so it is already the new value in both directions, while Size lags a frame behind in both.
            //
            // Not the larger of the two, which is what this was and was wrong: collapsing leaves Size at the open
            // window's 320px for a frame, so the clamp held the 28px square inside a 320px allowance and dragged it
            // left by the difference. That only bit near the right edge, and faded to nothing about a window-and-a-
            // shift's width in from it - which is the "only on the right, and worse the further right" shape of it.
            Vector2 extent = _panel.GetCombinedMinimumSize();
            Vector2 view = ViewSize;
            _panel.Position = new Vector2(
                Mathf.Clamp(_panel.Position.X, 0f, Mathf.Max(0f, view.X - extent.X)),
                Mathf.Clamp(_panel.Position.Y, 0f, Mathf.Max(0f, view.Y - extent.Y)));
            _clampPending = false;
        }

        // Godot grows a control to fit its minimum size but never shrinks it back when that minimum falls - and the
        // panel hangs off a CanvasLayer, so no container does it for us. Left alone, the window keeps the height of the
        // longest breakdown it has ever shown, and stays 320px wide after collapsing to a square. Assigning the size
        // every frame is what makes it track: Godot clamps the value back up to the minimum, so this can only ever
        // take away space nothing is asking for. It is not a second opinion on the width - the minimum is still the
        // panel's own CustomMinimumSize, which no content can reach - only the means of letting it fall.
        Vector2 wanted = _panel.GetCombinedMinimumSize();
        if (_panel.Size.X > wanted.X || _panel.Size.Y > wanted.Y)
        {
            _panel.Size = wanted;
        }

        // The hover breakdown has the same one-way growth, and now a width that can be dragged narrower.
        Vector2 tooltipWanted = _tooltip.GetCombinedMinimumSize();
        if (_tooltip.Size.X > tooltipWanted.X || _tooltip.Size.Y > tooltipWanted.Y)
        {
            _tooltip.Size = tooltipWanted;
        }

        // Show every player with a tally, plus any live player yet to deal damage, so the party appears at zero from
        // the start of a fight. Not while the run history page is driving the meter: that fight is over, and the party
        // in the room now is not the one that fought it - a past co-op fight looked at mid-combat would otherwise grow
        // an extra row at zero for whoever is playing today.
        var netIds = new HashSet<ulong>(_snapshot.Keys);
        if (RunHistoryView.Fight == null)
        {
            foreach (Player player in livePlayers)
            {
                netIds.Add(player.NetId);
            }
        }

        List<ulong> ordered = netIds
            .OrderByDescending(id => Value(_snapshot.GetValueOrDefault(id)))
            .ThenBy(id => id)
            .ToList();

        // A cost's bar is as long as it is big, so the scale is the biggest tally either way. The header's total takes
        // costs off; the shares are of what the party gained, since a percentage of a total that costs pulled down says
        // nothing about either.
        decimal max = 1m;
        decimal team = 0m;
        decimal gained = 0m;
        foreach (ulong id in ordered)
        {
            decimal value = Value(_snapshot.GetValueOrDefault(id));
            team += value;
            gained += Math.Max(0m, value);
            max = Math.Max(max, Math.Abs(value));
        }

        // Solo: there is nobody to credit, so a one-row table hiding the interesting part behind a hover is just in the
        // way. The panel becomes the breakdown itself, and the row that would have carried the number is gone - which
        // is why the header carries it. In a party it carries the same number for the whole party, so collapsing the
        // window to that header still leaves something being reported.
        _solo = ordered.Count <= 1 && ShownRunIsSolo();
        _title.Text = HeaderTitle(team);

        // Collapsed, the header is the whole window: no rows to lay out and nothing to hover.
        if (_minimized)
        {
            _hovered = null;
            _tooltip.Visible = false;
            _tooltipSignature = null;
            return;
        }

        if (_solo)
        {
            DropMoreRow();
            RenderBreakdownBody(ordered.Count > 0 ? ordered[0] : null);
            return;
        }

        // A cap the party does not fit under shows the top rows and folds the rest into one line, so the header's total
        // still adds up down the window. The folded line takes a slot of its own, so one fewer row is shown.
        _fullLines = ordered.Count;
        int shown = _maxLines is int cap && ordered.Count > cap ? cap - 1 : ordered.Count;

        var seen = new HashSet<ulong>();
        int index = 0;
        decimal folded = 0m;
        foreach (ulong id in ordered)
        {
            seen.Add(id);
            Row widget = Ensure(id);
            bool fits = index < shown;
            widget.Container.Visible = fits;
            if (!fits)
            {
                folded += Value(_snapshot.GetValueOrDefault(id));
                if (_hovered == id)
                {
                    _hovered = null;
                }
            }

            decimal value = Value(_snapshot.GetValueOrDefault(id));
            bool cost = value < 0m;
            if (widget.ShowingCost != cost)
            {
                widget.ShowingCost = cost;
                widget.Bar.AddThemeStyleboxOverride("fill", cost ? widget.Hollow : widget.Fill);
                widget.Rdps.AddThemeColorOverride("font_color", cost ? CostTextColor : Colors.White);
            }

            widget.Rdps.Text = Round(value).ToString();
            widget.Percent.Text = cost ? string.Empty : Percent(value, gained);
            widget.Bar.Value = (double)Math.Clamp(Math.Abs(value) / max, 0m, 1m);
            _list.MoveChild(widget.Container, index++);
        }

        foreach (ulong netId in _rows.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _rows[netId].Container.QueueFree();
            _rows.Remove(netId);
        }

        if (shown < ordered.Count)
        {
            int hidden = ordered.Count - shown;
            string signature = $"{hidden}|{Round(folded)}|{Percent(Math.Max(0m, folded), gained)}";
            if (signature != _moreSignature || _moreRow == null)
            {
                DropMoreRow();
                _moreRow = MoreRow(hidden, Round(folded).ToString(), Percent(Math.Max(0m, folded), gained));
                _list.AddChild(_moreRow);
                _moreSignature = signature;
            }

            _list.MoveChild(_moreRow, _list.GetChildCount() - 1);
        }
        else
        {
            DropMoreRow();
        }

        UpdateTooltip();
    }

    // Take the co-op "+N more" line away, if it is up.
    private void DropMoreRow()
    {
        if (_moreRow != null)
        {
            if (_moreRow.GetParent() == _list)
            {
                _list.RemoveChild(_moreRow);
            }

            _moreRow.QueueFree();
            _moreRow = null;
        }

        _moreSignature = null;
    }

    /// <summary>
    /// The size of the screen in the layer's own units. The layer is scaled by the player's chosen scale, so every
    /// position here - the panel's, the tooltip's, a drag's - is in pixels divided by it, and so must the screen be
    /// that they are clamped against.
    /// </summary>
    private Vector2 ViewSize => GetViewport().GetVisibleRect().Size / _scale;

    // The pieces that are not inside the panel, and so do not follow it on their own: the grip on its bottom-right
    // corner, and the options popup under the gear. Both go away with the body - collapsed, or no window at all.
    private void PlaceChrome()
    {
        bool open = _panel.Visible && !_minimized;
        _grip.Visible = open;
        if (open)
        {
            _grip.Position = _panel.Position + _panel.Size - _grip.Size - new Vector2(2f, 2f);
        }

        if (!open)
        {
            _settings.Visible = false;
        }

        if (!_settings.Visible || _placeSettings == 0)
        {
            return;
        }

        _placeSettings--;

        // The gear's box on screen, out of the scaled layer and into the popup's unscaled one. Right-aligned under the
        // gear, flipping above it if the window sits too low for the popup to fit below.
        Rect2 gear = _gear.GetGlobalRect();
        Vector2 gearTopLeft = gear.Position * _scale;
        Vector2 gearBottomRight = gear.End * _scale;
        Vector2 size = _settings.GetCombinedMinimumSize();
        Vector2 screen = GetViewport().GetVisibleRect().Size;
        float x = Mathf.Clamp(gearBottomRight.X - size.X, 0f, Mathf.Max(0f, screen.X - size.X));
        float y = gearBottomRight.Y + 4f;
        if (y + size.Y > screen.Y)
        {
            y = Mathf.Max(0f, gearTopLeft.Y - size.Y - 4f);
        }

        _settings.Position = new Vector2(x, y);
    }

    // A click anywhere but the popup or its gear closes the popup. Read here, before the GUI sees it, and never
    // consumed: the click still goes on to whatever it was aimed at.
    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } click || _settings == null || !_settings.Visible)
        {
            return;
        }

        Rect2 gear = _gear.GetGlobalRect();
        var gearOnScreen = new Rect2(gear.Position * _scale, gear.Size * _scale);
        if (!_settings.GetGlobalRect().HasPoint(click.Position) && !gearOnScreen.HasPoint(click.Position))
        {
            _settings.Visible = false;
        }
    }

    // The rows for the currently-picked view, updating the picker's caption to match. A picked fight that has since left
    // the run (a new run wiped it) silently falls back to the preferred Total/Live, the same view the picker starts on.
    private IReadOnlyList<RdpsRow> SelectedView()
    {
        // The run history page drives the meter while it is up: the fight being looked at wins over the picked view,
        // and one whose numbers are not in memory shows as an empty meter under its own name rather than as somebody
        // else's damage.
        if (RunHistoryView.Fight is HistoryFight fight)
        {
            // Paged onto a run, no map point focused yet: the whole of that run, captioned like the meter's own Total.
            if (fight.WholeRun)
            {
                _menu.Text = Loc.T("view.total");
                return fight.RunId == RunLedger.LoadedRunId
                    ? RunLedger.TotalSnapshot()
                    : ArchivedRun.TotalSnapshot(fight.RunId ?? string.Empty);
            }

            _menu.Text = fight.Caption;
            if (fight.Key is not string fightKey)
            {
                return Array.Empty<RdpsRow>();
            }

            // An archived run's rows come from its own file, never from the loaded run - the fight key is only unique
            // within a run, so reading a past run's key out of the live ledger would happily return this run's damage.
            return fight.RunId == RunLedger.LoadedRunId
                ? RunLedger.SnapshotOf(fightKey)
                : ArchivedRun.SnapshotOf(fight.RunId ?? string.Empty, fightKey);
        }

        if (_viewKind == ViewKind.Combat && (_viewKey is not string picked || !RunLedger.HasCombat(picked)))
        {
            _viewKind = _preferredView;
            _viewKey = null;
        }

        switch (_viewKind)
        {
            case ViewKind.Current:
                _menu.Text = Loc.T("view.live");
                return RunLedger.CurrentSnapshot();
            case ViewKind.Combat:
                _menu.Text = CaptionFor(_viewKey!);
                return RunLedger.SnapshotOf(_viewKey!);
            default:
                _menu.Text = Loc.T("view.total");
                return RunLedger.TotalSnapshot();
        }
    }

#if RDPS_HARNESS
    /// <summary>Hovers a party row as the mouse would, so the self-test can capture its breakdown.</summary>
    internal void HarnessHover(ulong? netId)
    {
        _hovered = netId;
    }

    /// <summary>
    /// The caption the view picker is currently showing, so the self-test can assert which view the meter opens on.
    /// Harness-only: a shipped build has no reason to expose the picker's internals.
    /// </summary>
    internal string HarnessPickerCaption => _menu.Text;

    /// <summary>Opens the picker's list as a click would and returns what it shows, top to bottom.</summary>
    internal IReadOnlyList<string> HarnessMenuItems()
    {
        RebuildMenu();
        PopupMenu popup = _menu.GetPopup();
        return Enumerable.Range(0, popup.ItemCount).Select(i => popup.GetItemText(i)).ToList();
    }

    /// <summary>Picks the picker's nth item (as <see cref="HarnessMenuItems"/> listed it), as a click would.</summary>
    internal void HarnessPickMenuItem(int index)
    {
        OnViewPicked(_menu.GetPopup().GetItemId(index));
    }

    /// <summary>The caption of whichever of Total/Live the player last picked, which is what the meter opens on.</summary>
    internal string HarnessPreferredCaption => Loc.T(_preferredView == ViewKind.Current ? "view.live" : "view.total");

    /// <summary>The panel's laid-out width, so the self-test can check that content never reflows it.</summary>
    internal float HarnessPanelWidth => _panel.Size.X;

    /// <summary>The panel's laid-out height, which is the one dimension collapsing the window is allowed to change.</summary>
    internal float HarnessPanelHeight => _panel.Size.Y;

    /// <summary>The meter being read, the headline it draws, and the arrows that page between them.</summary>
    internal MeterMode HarnessMode => _mode;

    /// <summary>Whether the view picker is drawing its chip. Flat is Godot's default for a MenuButton and draws none.</summary>
    internal bool HarnessPickerDrawsChip => !_menu.Flat;

    internal string HarnessTitle => _title.Text;

    /// <summary>What the meter calls itself for a party run and for a solo one, without waiting for a frame to draw.</summary>
    internal string HarnessModeName(bool solo)
    {
        return ModeName(solo);
    }

    /// <summary>Drives the arrows against a run of the given shape, the way _Process would have decided it.</summary>
    internal void HarnessStepMode(int step, bool solo = false)
    {
        _solo = solo;
        StepMode(step);
    }

    /// <summary>The headline the window would draw for this player - or, for a null row, for nobody at all.</summary>
    internal string HarnessHeaderTitle(RdpsRow? row)
    {
        return HeaderTitle(Value(row));
    }

    /// <summary>Whether the window is collapsed to its header, and the button that collapses it.</summary>
    internal bool HarnessMinimized => _minimized;

    internal bool HarnessGlyphIsPlus => _glyph.IsPlus;

    /// <summary>Where the mark is on screen, which a toggle must not move.</summary>
    internal Vector2 HarnessMarkCentre => _minimize.GlobalPosition + _minimize.Size / 2f;

    internal Vector2 HarnessPanelPosition => _panel.Position;

    /// <summary>The mark's drawn size, which must not depend on which state is showing.</summary>
    internal Vector2 HarnessMarkSize => _glyph.MarkSize;

    internal Vector2 HarnessViewport => ViewSize;

    /// <summary>
    /// The default width, height, scale and opacity, in memory only, so the geometry checks do not depend on how the
    /// tester left their own window. Nothing is written to the config.
    /// </summary>
    internal void HarnessUseDefaultLayout()
    {
        SetWidth(DefaultWidth);
        SetMaxLines(null);
        ApplyScale(1f, keepScreenSpot: false);
        _opacity = DefaultOpacity;
        ApplyOpacity();
    }

    /// <summary>Drags the grip by this much from where it is now, without saving the result.</summary>
    internal void HarnessDragGrip(Vector2 moved)
    {
        OnGripStart();
        OnGripDrag(moved);
    }

    internal int? HarnessMaxLines => _maxLines;

    internal float HarnessTooltipWidth => _tooltip.CustomMinimumSize.X;

    internal bool HarnessGearVisible => _gear.Visible;

    internal bool HarnessGripVisible => _grip.Visible;

    /// <summary>Restores the saved position the way launching the game does.</summary>
    internal void HarnessRestorePosition() => RestorePosition();

    /// <summary>Whether a mouse at this spot of the screen would be over the grip, asked the way Godot asks.</summary>
    internal bool HarnessGripHoveredAt(Vector2 screen)
    {
        using var motion = new InputEventMouseMotion { Position = screen, GlobalPosition = screen };
        GetViewport().PushInput(motion, inLocalCoords: true);
        return GetViewport().GuiGetHoveredControl() == _grip;
    }

    /// <summary>The body's shown lines, top to bottom, as each one's name and number.</summary>
    internal IReadOnlyList<(string Name, string Value)> HarnessBodyLines()
    {
        var lines = new List<(string, string)>();
        foreach (Control line in _list.GetChildren().OfType<Control>().Where(c => c.Visible && !c.IsQueuedForDeletion()))
        {
            List<Label> labels = line.FindChildren("*", nameof(Label), recursive: true, owned: false).OfType<Label>().ToList();
            lines.Add((labels.ElementAtOrDefault(0)?.Text ?? string.Empty, labels.ElementAtOrDefault(1)?.Text ?? string.Empty));
        }

        return lines;
    }

    /// <summary>Puts the window somewhere known, so a position-sensitive check is not at the mercy of the real config.</summary>
    internal void HarnessPlace(Vector2 position)
    {
        FreePosition(_panel, position);
        _header.Detach();
    }

    /// <summary>How far the drawn mark sits from the middle of the button it is drawn on - which must be nowhere.</summary>
    internal Vector2 HarnessGlyphOffCentre =>
        (_glyph.GlobalPosition + _glyph.Middle) - (_minimize.GlobalPosition + _minimize.Size / 2f);

    internal void HarnessToggleMinimized()
    {
        ToggleMinimized();
    }

    /// <summary>The header's own height, which is all a collapsed window is allowed to be (bar the window's border).</summary>
    internal float HarnessHeaderHeight => _header.Size.Y;

    /// <summary>What a collapsed window has to have given up: the body, and the header's two choices.</summary>
    internal (bool Body, bool Arrows, bool Picker, bool Title) HarnessVisibleParts =>
        (_body.Visible, _prev.Visible && _next.Visible, _menu.Visible, _title.Visible);

    /// <summary>
    /// The text on the three controls whose marks are drawn - all of which must be carrying none. A character here is a
    /// character whose glyph some machine's font may not have, which is the whole failure this replaced.
    /// </summary>
    internal string HarnessGlyphChromeText => _prev.Text + _next.Text + _minimize.Text;

    /// <summary>Which way each drawn mark points, since there is no text to read it off.</summary>
    internal (GlyphDirection Prev, GlyphDirection Next, GlyphDirection Caret) HarnessGlyphDirections =>
        (Arrowhead(_prev).Direction, Arrowhead(_next).Direction, _caret.Direction);

    /// <summary>How far each arrowhead sits from the middle of its own button - which must be nowhere.</summary>
    internal (Vector2 Prev, Vector2 Next) HarnessArrowOffCentre =>
        (OffCentre(_prev, Arrowhead(_prev)), OffCentre(_next, Arrowhead(_next)));

    /// <summary>The caret's box, to check it lands inside the picker rather than over its caption or past its edge.</summary>
    internal (Rect2 Caret, Rect2 Picker) HarnessCaretPlacement =>
        (new Rect2(_caret.GlobalPosition, _caret.Size), new Rect2(_menu.GlobalPosition, _menu.Size));

    private static TriangleGlyph Arrowhead(Button button)
    {
        return button.GetChildren().OfType<TriangleGlyph>().First();
    }

    private static Vector2 OffCentre(Control button, TriangleGlyph glyph)
    {
        return (glyph.GlobalPosition + glyph.Middle) - (button.GlobalPosition + button.Size / 2f);
    }

    /// <summary>
    /// Whether the font behind the old arrow characters reports having them - and a standing demonstration that the
    /// answer cannot be trusted. Measured on Windows, where those characters visibly drew as correct arrowheads, this
    /// prints U+25C0=False U+25B6=False U+25BE=False: HasChar answers for the font object asked and not for the
    /// fallback chain Godot actually draws through, so it is a false alarm here, and asking the title label's font or
    /// the engine fallback gives the same wrong answer.
    ///
    /// That is why the fix is polygons rather than a HasChar-driven swap to ASCII: a conditional fallback built on this
    /// would have fired on machines that were rendering perfectly well. Kept as a diagnostic, asserted nowhere - the
    /// marks are drawn now, so the answer changes nothing on screen.
    /// </summary>
    internal string HarnessFontCoverage()
    {
        // U+2212 is the minus the minimize mark would have used, kept in the list as the control: it reports True, so
        // the False answers above are not simply this font reporting False for everything.
        int[] codepoints = { 0x25C0, 0x25B6, 0x25BE, 0x2212 };
        Font? font = _prev.GetThemeFont("font") ?? ThemeDB.FallbackFont;
        if (font == null)
        {
            return "no font to ask";
        }

        return string.Join(", ", codepoints.Select(c => $"U+{c:X4}={font.HasChar(c)}"));
    }

    /// <summary>What one player's bar is worth on the meter currently being read.</summary>
    internal decimal HarnessValue(RdpsRow row)
    {
        return Value(row);
    }

    /// <summary>
    /// The breakdown this meter would draw for one player: the sections it lists, and whether its damage bars carry the
    /// fainter teammate-buff segment. Built through the real rebuild into a throwaway list, so the self-test reads what
    /// a hover would actually show rather than a description of it.
    /// </summary>
    internal (IReadOnlyList<string> Sections, bool SplitBars) HarnessBreakdown(RdpsRow row)
    {
        var list = new VBoxContainer();
        RebuildBreakdown(list, row, Colors.White, damageHeader: true, cap: null);

        var sections = new List<string>();
        bool split = false;
        foreach (Node child in list.GetChildren())
        {
            if (child is Panel strip)
            {
                sections.AddRange(strip.GetChildren().OfType<Label>().Select(l => l.Text));
            }
            else if (child is Control bar && bar.GetChildCount() > 0 && bar.GetChild(0) is Control holder)
            {
                // A row's background is its first child. A split damage bar is a holder of two ProgressBars, the one
                // behind reaching further than the one in front; that overhang is the faded part the eye picks up.
                List<ProgressBar> bars = holder.GetChildren().OfType<ProgressBar>().ToList();
                split |= bars.Count == 2 && bars[0].Value > bars[1].Value;
            }
        }

        list.Free();
        return (sections, split);
    }

    /// <summary>
    /// The rows the meter would draw right now, picking the view the same way a frame does (and captioning the picker
    /// with it), so the self-test can check what is driving the meter rather than only what the ledger holds.
    /// </summary>
    internal IReadOnlyList<RdpsRow> HarnessSelectedView()
    {
        return SelectedView();
    }

    /// <summary>
    /// Runs one whole overlay frame now - view, layout, rows, breakdown - rather than waiting for _Process, so the
    /// self-test can check what a frame drew and time what it cost.
    /// </summary>
    internal void HarnessFrame()
    {
        ProcessFrame();
    }

    /// <summary>Whether the last frame drew the solo breakdown rather than a party table.</summary>
    internal bool HarnessSolo => _solo;

    /// <summary>
    /// The colour and icon a player's row would be drawn with, resolved through the same fallback chain a real row uses.
    /// Reading the chain rather than a built Row is deliberate: the chain is where the bug lived, and it can be asked
    /// about a player who has no row yet - which is exactly the restored-breakdown case.
    /// </summary>
    internal (Color Color, bool HasIcon) HarnessVisual(ulong netId)
    {
        PlayerVisual visual = VisualFor(netId);
        return (visual.Color, visual.Icon != null);
    }

    /// <summary>The overlay living in the scene tree, or null if it has not been installed yet.</summary>
    internal static RdpsOverlayNode? HarnessInstance =>
        Engine.GetMainLoop() is SceneTree { Root: not null } tree
            ? tree.Root.GetChildren().OfType<RdpsOverlayNode>().FirstOrDefault()
            : null;
#endif

    // Rebuilt each time the menu opens so it lists whatever fights the run has reached: Total, Live, then each fight by
    // name, in the order they were fought. While the run history page is up the run is the one on the page, and Live is
    // left out - a finished run has no fight in progress, and the one being played is not what the page is showing.
    // The list is kept so a pick resolves against the same fights the menu showed.
    private void RebuildMenu()
    {
        PopupMenu popup = _menu.GetPopup();
        popup.Clear();
        popup.AddItem(Loc.T("view.total"), IdTotal);

        bool history = RunHistoryView.RunId != null;
        if (!history)
        {
            popup.AddItem(Loc.T("view.live"), IdCurrent);
        }

        _menuFights = history ? RunHistoryView.Fights() : RunLedger.Fights();
        for (int i = 0; i < _menuFights.Count; i++)
        {
            popup.AddItem(FightName(_menuFights[i]), i);
        }
    }

    /// <summary>
    /// Collapse the window to its header, or open it again, and remember which. Restoring re-clamps a window that was
    /// dragged against the bottom of the screen while collapsed, since the body it grows back would otherwise hang off
    /// the edge - but only one that was dragged there, since a window still on its default anchors grows downward from
    /// a fixed corner and writing a position would only fight those anchors.
    /// </summary>
    private void ToggleMinimized()
    {
        // Free positioning first, so the move below is one subtraction in one coordinate system. Anchored, the panel's
        // Position is derived from its size - collapsing pins the right edge and slides the left one 272px across - so
        // reading a position, changing the size and writing the position back would be three different meanings of the
        // same number.
        _header.Detach();

        Vector2 before = MarkOffset(_minimized);
        _minimized = !_minimized;
        OverlayLayout.SaveMinimized(_minimized);
        ApplyMinimized();

        // Move the window by exactly as much as the mark moved within it, so the mark itself does not move at all: the
        // plus opens where the minus was, under the pointer that just clicked it, rather than the window keeping a
        // corner and the button jumping most of the window's width away.
        _panel.Position += before - MarkOffset(_minimized);
        _clampPending = true;
        OverlayLayout.SavePosition(OpenPosition);
    }

    /// <summary>
    /// Where the mark sits inside the panel, measured from the panel's top-left. Collapsed the button is the whole
    /// square; open it is a slot at the right end of the header. The window border's thickness is read from the
    /// stylebox rather than assumed, since it is the difference between the two states landing on each other and
    /// landing a pixel apart.
    /// </summary>
    private Vector2 MarkOffset(bool minimized)
    {
        StyleBox border = _panel.GetThemeStylebox("panel");
        float left = border.GetMargin(Side.Left);
        float right = border.GetMargin(Side.Right);
        float top = border.GetMargin(Side.Top);
        float bottom = border.GetMargin(Side.Bottom);

        return minimized
            ? new Vector2((left + MinimizedSide - right) / 2f, (top + MinimizedSide - bottom) / 2f)
            : new Vector2(_width - right - 6f - MinimizeWidth / 2f, top + HeaderHeight / 2f);
    }

    /// <summary>How far a window in this state sits from where the same window would sit open.</summary>
    private Vector2 ShiftFrom(bool minimized)
    {
        return minimized ? MarkOffset(false) - MarkOffset(true) : Vector2.Zero;
    }

    /// <summary>
    /// Where the open window would be right now. This, not the panel's own position, is what gets remembered: the two
    /// states stand in different places, so storing whichever one happened to be showing would move the window a few
    /// hundred pixels every time the game was quit collapsed and reopened.
    /// </summary>
    private Vector2 OpenPosition => _panel.Position - ShiftFrom(_minimized);

    // Collapsed, the window is a square holding one plus and nothing else - not the body, not the two header choices
    // that mean nothing without a body, and not the title either. Everything a 320px-wide strip would still have been
    // is given up, because a collapsed meter's whole job is to be small and findable, and a title it is too narrow to
    // finish reading is neither. The square is the drag handle as well, so it can still be moved where it suits.
    private void ApplyMinimized()
    {
        _body.Visible = !_minimized;
        _prev.Visible = !_minimized;
        _next.Visible = !_minimized;
        _menu.Visible = !_minimized;
        _title.Visible = !_minimized;
        _gear.Visible = !_minimized;

        // Both the panel and the header are pinned, so the square holds whichever of the two the layout settles from,
        // and neither is allowed to decide the shape alone. The header's share is the square less the window border,
        // read from the stylebox so the square is exactly MinimizedSide however thick that border is.
        StyleBox border = _panel.GetThemeStylebox("panel");
        _panel.CustomMinimumSize = _minimized ? new Vector2(MinimizedSide, MinimizedSide) : new Vector2(_width, 0f);
        _header.CustomMinimumSize = new Vector2(
            0f,
            _minimized ? MinimizedSide - border.GetMargin(Side.Top) - border.GetMargin(Side.Bottom) : HeaderHeight);

        // Open, the button is a slot at the right end of the header; collapsed, it is the whole square.
        _minimize.AnchorLeft = _minimized ? 0f : 1f;
        _minimize.AnchorRight = 1f;
        _minimize.OffsetLeft = _minimized ? 0f : -(MinimizeWidth + 6f);
        _minimize.OffsetRight = _minimized ? 0f : -6f;

        _glyph.SetPlus(_minimized);
    }

    // Restore the last-used spot if there is one; otherwise the default top-right anchoring stands.
    private void RestorePosition()
    {
        if (OverlayLayout.LoadPosition() is Vector2 saved)
        {
            FreePosition(_panel, saved + ShiftFrom(_minimized));
            _header.MarkDetached();
            _clampPending = true;
        }
    }

    // The grip was grabbed. The window leaves its anchors first: anchored to the right edge it would grow leftwards,
    // away from the grip, instead of following it.
    private void OnGripStart()
    {
        _header.Detach();
        _dragStartWidth = _width;
        _dragStartLines = Math.Min(_maxLines ?? int.MaxValue, _fullLines);
    }

    // Sideways is width, clamped to the bounds and to the screen's right edge. Up and down is lines, a whole one per
    // LineStep. Dragging down to or past everything there is to show hands the height back to the content, so the
    // window goes on growing as sources are added - the default it started with.
    private void OnGripDrag(Vector2 moved)
    {
        // Guarded for the same reason as DragHandle's move.
        if (!moved.IsFinite())
        {
            return;
        }

        float room = Math.Max(MinWidth, Math.Min(MaxWidth, ViewSize.X - _panel.Position.X));
        SetWidth(Mathf.Clamp(Mathf.Round(_dragStartWidth + moved.X), MinWidth, room));

        int lines = _dragStartLines + (int)Mathf.Round(moved.Y / LineStep);
        SetMaxLines(lines >= _fullLines ? null : Math.Max(MinLines, lines));
    }

    private void OnGripEnd()
    {
        OverlayLayout.SaveSize(_width, _maxLines);
        OverlayLayout.SavePosition(OpenPosition);
    }

    // Back to the default width, growing with its content. Double-clicking the grip does this, as does the options
    // popup's button; neither touches scale, which has its own slider.
    private void ResetSize()
    {
        SetWidth(DefaultWidth);
        SetMaxLines(null);
        OverlayLayout.SaveSize(_width, _maxLines);
        _clampPending = true;
    }

    private void SetWidth(float width)
    {
        _width = width;
        _tooltip.CustomMinimumSize = new Vector2(_width, 0f);
        if (!_minimized)
        {
            _panel.CustomMinimumSize = new Vector2(_width, 0f);
        }
    }

    // A new cap redraws the body: the cached breakdown was laid out under the old one.
    private void SetMaxLines(int? lines)
    {
        if (lines == _maxLines)
        {
            return;
        }

        _maxLines = lines;
        _bodySignature = null;
    }

    /// <summary>
    /// Scales the whole meter - panel, grip and hover breakdown - by scaling the layer they are drawn on, so the layout
    /// inside keeps every one of its proportions and the mouse still lands where it is drawn.
    ///
    /// A layer's anchors do not scale with it: an anchored control is placed against the unscaled screen and then
    /// scaled, so a window anchored to the right edge would be pushed off it by any scale above one. So at any scale but
    /// one the window is placed by position instead, starting where the anchors would have put it. A window that
    /// already has a position keeps its top-left corner on the same spot of the screen through the change.
    /// </summary>
    private void ApplyScale(float scale, bool keepScreenSpot)
    {
        float before = Scale.X;
        _scale = scale;
        Scale = new Vector2(scale, scale);

        if (_header.IsDetached)
        {
            if (keepScreenSpot && before > 0f)
            {
                _panel.Position *= before / scale;
            }
        }
        else if (!Mathf.IsEqualApprox(scale, 1f))
        {
            float side = _minimized ? MinimizedSide : _width;
            FreePosition(_panel, new Vector2(ViewSize.X - 40f - side, 144f));
            _header.MarkDetached();
        }

        _clampPending = true;
    }

    // Only the windows' backgrounds fade: text and bars stay solid, so a nearly see-through meter is still readable.
    private void ApplyOpacity()
    {
        _panelStyle.BgColor = new Color(_panelStyle.BgColor, _opacity);
        _tooltipStyle.BgColor = new Color(_tooltipStyle.BgColor, _opacity);
    }

    /// <summary>
    /// The options popup the gear opens: background opacity and scale, each a slider with its value beside its name,
    /// and a button that puts the window's size back. Built on its own unscaled layer above the meter's (see
    /// _settingsLayer), and in the window's own style.
    /// </summary>
    private void BuildSettings()
    {
        _settingsLayer = new CanvasLayer { Layer = Layer + 1 };
        AddChild(_settingsLayer);

        _settings = new PanelContainer
        {
            CustomMinimumSize = new Vector2(220f, 0f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        StyleBoxFlat style = WindowStyle(contentMargin: true);
        style.ContentMarginLeft = 12f;
        style.ContentMarginRight = 12f;
        style.ContentMarginTop = 10f;
        style.ContentMarginBottom = 10f;
        _settings.AddThemeStyleboxOverride("panel", style);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 6);

        (_opacityLabel, _opacityValue, _opacitySlider) = SliderRow(column, 0, 100, Mathf.RoundToInt(_opacity * 100f));
        (_scaleLabel, _scaleValue, _scaleSlider) =
            SliderRow(column, MinScalePercent, MaxScalePercent, Mathf.RoundToInt(_scale * 100f));

        _resetSize = new Button
        {
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            Flat = false,
            ClipText = true,
        };
        _resetSize.AddThemeFontSizeOverride("font_size", 13);
        _resetSize.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.9f));
        _resetSize.AddThemeColorOverride("font_hover_color", Colors.White);
        _resetSize.AddThemeColorOverride("font_pressed_color", Colors.White);
        _resetSize.AddThemeStyleboxOverride("normal", ButtonStyle(0.12f));
        _resetSize.AddThemeStyleboxOverride("hover", ButtonStyle(0.22f));
        _resetSize.AddThemeStyleboxOverride("pressed", ButtonStyle(0.30f));
        _resetSize.Pressed += ResetSize;
        column.AddChild(_resetSize);

        _settings.AddChild(column);
        _settingsLayer.AddChild(_settings);

        // Hooked up only now, so setting each slider's starting value above did not write it straight back to the file.
        _opacitySlider.ValueChanged += value =>
        {
            _opacity = (float)value / 100f;
            ApplyOpacity();
            OverlayLayout.SaveOpacity(_opacity);
            LabelSettings();
        };
        _scaleSlider.ValueChanged += value =>
        {
            ApplyScale((float)value / 100f, keepScreenSpot: true);
            OverlayLayout.SaveScale(_scale);
            OverlayLayout.SavePosition(OpenPosition);
            LabelSettings();
        };

        LabelSettings();
    }

    // The popup's text, in the player's language. Called on building it, on each slider move and on a language switch.
    private void LabelSettings()
    {
        _opacityLabel.Text = Loc.T("settings.opacity");
        _scaleLabel.Text = Loc.T("settings.scale");
        _resetSize.Text = Loc.T("settings.reset_size");
        _opacityValue.Text = $"{Mathf.RoundToInt((float)_opacitySlider.Value)}%";
        _scaleValue.Text = $"{Mathf.RoundToInt((float)_scaleSlider.Value)}%";
        Loc.ApplyFont(_opacityLabel, "font");
        Loc.ApplyFont(_scaleLabel, "font");
        Loc.ApplyFont(_resetSize, "font");
    }

    // A name on the left, its value on the right, and the slider under both.
    private static (Label Name, Label Value, HSlider Slider) SliderRow(VBoxContainer column, int min, int max, int value)
    {
        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        Label name = OverlayLabel(string.Empty);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        name.ClipText = true;
        name.AddThemeFontSizeOverride("font_size", 14);
        Label shown = OverlayLabel(string.Empty);
        shown.AddThemeFontSizeOverride("font_size", 14);
        shown.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.7f));
        line.AddChild(name);
        line.AddChild(shown);
        column.AddChild(line);

        var slider = new HSlider
        {
            MinValue = min,
            MaxValue = max,
            Step = 5,
            Value = Math.Clamp(value, min, max),
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(0f, 18f),
        };
        StyleSlider(slider);
        column.AddChild(slider);
        return (name, shown, slider);
    }

    // Drawn entirely from the meter's own styles rather than the game's theme, which was never meant for this window:
    // a faint track, the filled part in the title's blue, and a round grabber.
    private static void StyleSlider(HSlider slider)
    {
        var track = new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, 0.15f),
            ContentMarginTop = 2f,
            ContentMarginBottom = 2f,
        };
        track.SetCornerRadiusAll(2);
        var filled = new StyleBoxFlat
        {
            BgColor = new Color(TitleColor, 0.8f),
            ContentMarginTop = 2f,
            ContentMarginBottom = 2f,
        };
        filled.SetCornerRadiusAll(2);
        var filledHover = (StyleBoxFlat)filled.Duplicate();
        filledHover.BgColor = TitleColor;

        slider.AddThemeStyleboxOverride("slider", track);
        slider.AddThemeStyleboxOverride("grabber_area", filled);
        slider.AddThemeStyleboxOverride("grabber_area_highlight", filledHover);
        slider.AddThemeIconOverride("grabber", Dot(12, new Color(0.85f, 0.9f, 1f)));
        slider.AddThemeIconOverride("grabber_highlight", Dot(12, Colors.White));
    }

    // A filled circle as a texture, for the slider's grabber: the one place Godot wants an icon rather than a style, so
    // the circle is painted into an image instead of typed or loaded.
    private static ImageTexture Dot(int size, Color color)
    {
        Image image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float radius = size / 2f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float distance = new Vector2(x + 0.5f - radius, y + 0.5f - radius).Length();
                float alpha = Mathf.Clamp(radius - distance, 0f, 1f);
                image.SetPixel(x, y, new Color(color, color.A * alpha));
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    private static StyleBoxFlat ButtonStyle(float alpha)
    {
        StyleBoxFlat style = ToggleStyle(alpha);
        style.ContentMarginRight = 6;
        style.ContentMarginTop = 3;
        style.ContentMarginBottom = 3;
        return style;
    }

    // Page to the next meter and remember it, wrapping at either end so both arrows always reach everything.
    private void StepMode(int step)
    {
        MeterMode[] modes = Modes(_solo);
        int index = Math.Max(0, Array.IndexOf(modes, _mode));
        _mode = modes[((index + step) % modes.Length + modes.Length) % modes.Length];
        OverlayLayout.SaveMode(_mode);

        // The rows and both breakdowns are drawn from the meter that was showing, so none of them survives the switch.
        _bodySignature = null;
        _tooltipSignature = null;
    }

    // The meters the arrows page through. Alone, rDPS and aDPS are the same number - there are no teammates to move
    // damage between - so only one of them is offered, and the pair that would otherwise sit side by side collapses
    // into the single meter they both describe.
    private static MeterMode[] Modes(bool solo)
    {
        return solo
            ? new[] { MeterMode.Rdps, MeterMode.Blocked }
            : new[] { MeterMode.Rdps, MeterMode.ADps, MeterMode.Blocked };
    }

    /// <summary>What one player's bar is worth on the meter being read.</summary>
    private decimal Value(RdpsRow? row)
    {
        if (row == null)
        {
            return 0m;
        }

        return _mode switch
        {
            MeterMode.ADps => row.ADps,
            MeterMode.Blocked => row.RBlock,
            _ => row.Rdps,
        };
    }

    private string ModeName()
    {
        return ModeName(_solo);
    }

    // What the meter on screen is called. rDPS and aDPS are only worth telling apart when there are teammates to move
    // damage between; alone, both are simply the damage you did, so the run says DPS and means it.
    private string ModeName(bool solo)
    {
        return _mode switch
        {
            MeterMode.Blocked => Loc.T("mode.block"),
            MeterMode.ADps when !solo => Loc.T("mode.adps"),
            _ => Loc.T(solo ? "mode.dps" : "mode.rdps"),
        };
    }

    private void OnViewPicked(long id)
    {
        // While the run history page is up the picker picks within the run on the page: its total or one of its fights.
        // It never hands the meter back to the run being played - only closing the page does that - and it leaves the
        // player's own Total/Live preference alone.
        if (RunHistoryView.RunId is string historyRun)
        {
            if (id == IdTotal)
            {
                RunHistoryView.Show(new HistoryFight(string.Empty, historyRun, null, WholeRun: true));
            }
            else if (id >= 0 && id < _menuFights.Count)
            {
                CombatInfo picked = _menuFights[(int)id];
                RunHistoryView.Show(new HistoryFight(FightName(picked), historyRun, picked.Key));
            }

            return;
        }

        if (id == IdTotal || id == IdCurrent)
        {
            _viewKind = _preferredView = id == IdCurrent ? ViewKind.Current : ViewKind.Total;
            _viewKey = null;
            OverlayLayout.SaveLiveView(id == IdCurrent);
        }
        else if (id >= 0 && id < _menuFights.Count)
        {
            _viewKind = ViewKind.Combat;
            _viewKey = _menuFights[(int)id].Key;
        }
    }

    // A fight goes by its own name, in both the menu and the chip - the name is what anyone recognizes a fight by, so
    // numbering it as well would only be noise. A fight with no name at all (a tally saved before the meter named
    // them) falls back to a generic one.
    private static string FightName(CombatInfo fight)
    {
        return string.IsNullOrEmpty(fight.Label) ? Loc.T("combat") : fight.Label;
    }

    // The chip caption for the picked fight.
    private static string CaptionFor(string key)
    {
        IReadOnlyList<CombatInfo> fights = RunLedger.Fights();
        for (int i = 0; i < fights.Count; i++)
        {
            if (fights[i].Key == key)
            {
                return FightName(fights[i]);
            }
        }

        return Loc.T("view.total");
    }

    // The solo body: the lone player's breakdown drawn straight into the panel, with no "Damage Breakdown" strip, since
    // the window's own title - which by then is already carrying their number - says it.
    private void RenderBreakdownBody(ulong? netId)
    {
        _hovered = null;
        _tooltip.Visible = false;
        _tooltipSignature = null;

        // Coming from a party table, the body still holds its rows; forget them and let the rebuild free the children.
        if (_rows.Count > 0)
        {
            _rows.Clear();
            _bodySignature = null;
        }

        RdpsRow? row = netId is ulong id ? _snapshot.GetValueOrDefault(id) : null;
        string signature = netId is ulong key ? Signature(key, row) : "empty";
        if (signature == _bodySignature)
        {
            return;
        }

        _bodySignature = signature;

        // The same chain a table row resolves through, rather than the live cache alone - solo is the one layout where
        // this colour is the whole window, and a restored run has no live player to read it off.
        Color color = netId is ulong owner ? VisualFor(owner).Color : UnknownPlayerColor;
        _fullLines = RebuildBreakdown(_list, row, color, damageHeader: false, _maxLines);
    }

    /// <summary>
    /// The header, which names the meter being read and carries its number: the lone player's alone, the whole party's
    /// summed in co-op, where it is the one place the team's own total is stated rather than split across the rows.
    ///
    /// It carries it at zero too, rather than falling back to the bare meter name: a window reading "Damage: 0" is
    /// telling you there has been no damage, while one reading "Damage" looks like it has not finished loading. The
    /// zero is the answer, so it is shown - which is what a fight nobody has swung in yet, or a shop between fights,
    /// looks like. It is also what makes the window worth collapsing to: the header alone still reports.
    /// </summary>
    private string HeaderTitle(decimal value)
    {
        return Loc.T("title.value", ModeName(), Round(value));
    }

    private void UpdateTooltip()
    {
        if (_hovered is not { } netId || !_rows.TryGetValue(netId, out Row? widget))
        {
            _tooltip.Visible = false;
            _tooltipSignature = null;
            return;
        }

        RdpsRow? row = _snapshot.GetValueOrDefault(netId);
        Vector2 viewport = ViewSize;

        // The breakdown is capped at what fits on the screen, not at the window's own cap: in a party the window holds
        // at most four rows, and a cap the player set to trim those would leave a breakdown with nothing in it.
        int fit = Math.Max(MinLines, (int)((viewport.Y - 24f) / LineStep));
        if (fit != _tooltipLines)
        {
            _tooltipLines = fit;
            _tooltipSignature = null;
        }

        // Rebuild the breakdown rows only when the content actually changes, so a still hover costs nothing.
        string signature = Signature(netId, row);
        if (signature != _tooltipSignature)
        {
            RebuildBreakdown(_tooltipList, row, widget.Color, damageHeader: true, _tooltipLines);
            _tooltipSignature = signature;
        }

        _tooltip.Visible = true;

        // Sit to the right of the main window, level with the hovered row, flipping to the left if there is no room.
        float x = _panel.GlobalPosition.X + _panel.Size.X + 6f;
        if (x + _tooltip.Size.X > viewport.X)
        {
            x = _panel.GlobalPosition.X - _tooltip.Size.X - 6f;
        }

        float y = Mathf.Clamp(widget.Container.GlobalPosition.Y, 0f, Mathf.Max(0f, viewport.Y - _tooltip.Size.Y));
        _tooltip.Position = new Vector2(Mathf.Max(0f, x), y);
    }

    // The hover breakdown, FFXIV-style but as a table of bars: this player's raw damage by card, then the buffs they
    // gave other players, then the buffs other players gave them. Each section's bars are scaled to that section's own
    // biggest entry, and tinted to the player's class colour. Name and value are omitted - the hovered row shows them.
    //
    // On the aDPS meter the last two sections are gone and the damage bars are solid: teammate buffs neither add to nor
    // subtract from that meter, so a section itemizing them, or the fainter segment marking the part of a card's damage
    // they paid for, would be describing an adjustment the number on screen never had.
    //
    // The Blocked meter is the same table over the other tally: where the block that stopped something came from, then
    // the block this player put on teammates and the block teammates put on them. It credits like rDPS - a Defend you
    // played for somebody else is yours - so it keeps both sections and the split bars, which alone simply come out
    // empty and unsplit, there being nobody else involved.
    //
    // Returns how many lines the breakdown would take with no cap, and draws at most `cap` of them (see Layout).
    private int RebuildBreakdown(VBoxContainer list, RdpsRow? row, Color color, bool damageHeader, int? cap)
    {
        while (list.GetChildCount() > 0)
        {
            Node child = list.GetChild(0);
            list.RemoveChild(child);
            child.QueueFree();
        }

        bool block = _mode == MeterMode.Blocked;
        if (row == null)
        {
            list.AddChild(SectionHeader(Loc.T(block ? "empty.block" : "empty")));
            return 1;
        }

        var sections = new List<Section>();
        if (block)
        {
            AddSection(sections, ItemSection(Items(row.Blocked), color, damageHeader ? Loc.T("section.block") : null, split: true));
            AddSection(sections, EffectSection(Loc.T("section.block.given"), Combine(row.BlockGivenBy), "+", color));
            AddSection(sections, EffectSection(Loc.T("section.block.received"), Combine(row.BlockReceivedBy), "-", color));
            return Layout(list, sections, cap);
        }

        bool credited = _mode == MeterMode.Rdps;
        AddSection(sections, ItemSection(Items(row.Dealt), color, damageHeader ? Loc.T("section.damage") : null, credited));
        if (credited)
        {
            AddSection(sections, EffectSection(Loc.T("section.given"), Combine(row.GivenBy), "+", color));
            AddSection(sections, EffectSection(Loc.T("section.received"), Combine(row.ReceivedBy), "-", color));
        }

        return Layout(list, sections, cap);
    }

    /// <summary>
    /// One titled list in a breakdown, described rather than built, so the layout can decide how much of it to draw
    /// before anything is made: how many entries it has, how to build entry i, and how to build the "+N more" line that
    /// stands in for every entry from i on.
    /// </summary>
    private sealed record Section(string? Header, int Count, Func<int, Control> Item, Func<int, Control> More);

    private static void AddSection(List<Section> sections, Section? section)
    {
        if (section != null)
        {
            sections.Add(section);
        }
    }

    /// <summary>
    /// Draws the sections into the list, at most `cap` lines of them, and returns how many lines they would take
    /// uncapped. Headers always stay - a number under no heading cannot be read - so the cap is spent on entries, handed
    /// out one at a time across the sections in turn so each keeps its biggest few rather than the first section taking
    /// everything. A section that does not get all of its entries spends its last line on "+N more", which carries the
    /// rest's combined number so the section still adds up; it never folds a single entry, which would cost the line
    /// it saves. Every section keeps at least that one line, even where that runs over the cap.
    /// </summary>
    private static int Layout(VBoxContainer list, List<Section> sections, int? cap)
    {
        int headers = sections.Count(s => s.Header != null);
        int full = headers + sections.Sum(s => s.Count);
        int[] limits = sections.Select(s => s.Count).ToArray();
        if (cap is int max && full > max)
        {
            int budget = Math.Max(sections.Count, max - headers);
            Array.Clear(limits);
            bool gave = true;
            while (budget > 0 && gave)
            {
                gave = false;
                for (int i = 0; i < sections.Count && budget > 0; i++)
                {
                    if (limits[i] < sections[i].Count)
                    {
                        limits[i]++;
                        budget--;
                        gave = true;
                    }
                }
            }
        }

        for (int i = 0; i < sections.Count; i++)
        {
            Section section = sections[i];
            if (section.Header != null)
            {
                list.AddChild(SectionHeader(section.Header));
            }

            int shown = limits[i] < section.Count ? limits[i] - 1 : section.Count;
            for (int j = 0; j < shown; j++)
            {
                list.AddChild(section.Item(j));
            }

            if (shown < section.Count)
            {
                list.AddChild(section.More(shown));
            }
        }

        return full;
    }

    // Drop the entries that round to nothing, so a sliver of a share never takes a row to say "0".
    private static List<(string Name, decimal Amount, decimal Buff)> Items(
        IReadOnlyList<(string Name, decimal Amount, decimal Buff)> items)
    {
        return items.Where(i => Round(i.Amount) != 0m).ToList();
    }

    private static Section? ItemSection(
        List<(string Name, decimal Amount, decimal Buff)> items, Color color, string? header, bool split)
    {
        if (items.Count == 0)
        {
            return null;
        }

        decimal max = Math.Max(1m, items.Max(i => Math.Abs(i.Amount)));
        decimal total = items.Sum(i => Math.Max(0m, i.Amount));

        Control Item(int index)
        {
            (string name, decimal amount, decimal buff) = items[index];
            if (amount < 0m)
            {
                // A cost: no own-versus-teammate split, since the received section below already says whose it was.
                return BarRow(
                    SourceName(name), Round(amount).ToString(), string.Empty, CostBackground(-amount, max, color), CostTextColor);
            }

            // Always the split bar, with nothing split off it on the aDPS meter. Drawing that one solid instead would
            // tint it differently: the split bar's own segment sits over the fainter one behind it, and two translucent
            // layers of a colour do not composite to the same shade as one.
            Control bar = SplitBackground(split ? amount - buff : amount, amount, max, color);
            return BarRow(SourceName(name), Round(amount).ToString(), Percent(amount, total), bar);
        }

        Control More(int from)
        {
            decimal rest = items.Skip(from).Sum(i => i.Amount);
            return MoreRow(items.Count - from, Round(rest).ToString(), Percent(Math.Max(0m, rest), total));
        }

        return new Section(header, items.Count, Item, More);
    }

    // A row's label. Most sources arrive already localized from the game (a card, potion or relic title); a power the
    // ledger stored under its own name is translated here, and the placeholder for a source nothing identified reads as
    // "(none)" in the player's language.
    private static string SourceName(string source)
    {
        return Loc.SourceName(Loc.PowerName(source));
    }

    // Sum an effect list across the players it went to / came from, so the breakdown shows one bar per effect rather
    // than one per teammate.
    private static List<(string Effect, decimal Amount)> Combine(IReadOnlyList<(string Effect, ulong Other, decimal Amount)> source)
    {
        return source
            .GroupBy(e => e.Effect)
            .Select(g => (g.Key, g.Sum(e => e.Amount)))
            .Where(e => Round(e.Item2) != 0m)
            .OrderByDescending(e => e.Item2)
            .ToList();
    }

    private static Section? EffectSection(
        string title, List<(string Effect, decimal Amount)> items, string sign, Color color)
    {
        if (items.Count == 0)
        {
            return null;
        }

        decimal max = Math.Max(1m, items.Max(i => Math.Abs(i.Amount)));
        decimal total = items.Sum(i => Math.Max(0m, i.Amount));

        Control Item(int index)
        {
            (string effect, decimal amount) = items[index];
            if (amount >= 0m)
            {
                return BarRow(SourceName(effect), sign + Round(amount), Percent(amount, total), EffectBackground(amount, max, color));
            }

            // A cost keeps its outline wherever it appears. Its number is what it does to this player's total: a cost
            // given away takes it down and reads red, while a teammate's cost received comes back off the Blocked
            // section above, so it reads "+" in plain white.
            bool takesAway = sign == "+";
            return BarRow(
                SourceName(effect),
                (takesAway ? "-" : "+") + Round(-amount),
                string.Empty,
                CostBackground(-amount, max, color),
                takesAway ? CostTextColor : null);
        }

        // The folded rest reads with the section's own sign, the way each entry it replaces did.
        Control More(int from)
        {
            decimal rest = items.Skip(from).Sum(i => i.Amount);
            string value = rest >= 0m ? sign + Round(rest) : Round(rest).ToString();
            return MoreRow(items.Count - from, value, Percent(Math.Max(0m, rest), total));
        }

        return new Section(title, items.Count, Item, More);
    }

    // The line standing in for entries a cap folded away: how many, and their combined number, dimmed so it does not read
    // as one more source. No bar - its length would compare a sum against single entries.
    private static Control MoreRow(int count, string valueText, string percentText)
    {
        Control row = BarRow(Loc.T("more", count), valueText, percentText, new Control { MouseFilter = Control.MouseFilterEnum.Ignore });
        row.Modulate = new Color(1f, 1f, 1f, 0.65f);
        return row;
    }

    private static string Percent(decimal amount, decimal total)
    {
        return total > 0m ? $"{Round(amount / total * 100m)}%" : "0%";
    }

    private string Signature(ulong netId, RdpsRow? row)
    {
        if (row == null)
        {
            return $"{_mode}:{netId}:none";
        }

        var text = new System.Text.StringBuilder();
        text.Append(_mode).Append(':').Append(netId);

        // Only the meter on screen is described: the breakdown is rebuilt whenever the arrows move, and folding the
        // other tally in would redraw this one every time a number it isn't showing changed.
        bool block = _mode == MeterMode.Blocked;
        foreach ((string name, decimal amount, decimal buff) in block ? row.Blocked : row.Dealt)
        {
            text.Append('|').Append(name).Append(Round(amount)).Append('b').Append(Round(buff));
        }

        foreach ((string effect, decimal amount) in Combine(block ? row.BlockGivenBy : row.GivenBy))
        {
            text.Append("|g").Append(effect).Append(Round(amount));
        }

        foreach ((string effect, decimal amount) in Combine(block ? row.BlockReceivedBy : row.ReceivedBy))
        {
            text.Append("|r").Append(effect).Append(Round(amount));
        }

        return text.ToString();
    }

    /// <summary>
    /// How a player's row should look, in order of how much the source knows.
    ///
    /// The live player wins: it is the run as it is actually being played. Next is the saved roster, which is what
    /// carries a restored breakdown - after a restart there is no live player at all, and this is the whole reason a
    /// reopened game used to draw every row grey. Last is the neutral tint, for a player in the tally that neither
    /// source can place: a breakdown saved before the roster existed, or a character whose model is no longer installed.
    ///
    /// The one exception is a row belonging to a *different* run than the one being played, which is what the run
    /// history page shows: there the live look is not merely unhelpful but wrong, because the local player keeps their
    /// net id across runs while the character changes. So an archived run skips the live cache entirely and is drawn
    /// only from its own saved roster.
    /// </summary>
    private PlayerVisual VisualFor(ulong netId)
    {
        string name = _snapshot.GetValueOrDefault(netId)?.Name ?? netId.ToString();
        string? archived = ArchivedRunId();
        if (archived == null && _visuals.TryGetValue(netId, out PlayerVisual live))
        {
            return live;
        }

        string? characterId = archived == null
            ? RunLedger.CharacterOf(netId)
            : ArchivedRun.CharacterOf(archived, netId);

        (Color Color, Texture2D? Icon)? look = CharacterVisuals.For(characterId);
        return look.HasValue
            ? new PlayerVisual(look.Value.Color, look.Value.Icon, name)
            : new PlayerVisual(UnknownPlayerColor, null, name);
    }

    // Whether the run on screen was played alone, which is what makes the window the breakdown rather than a table.
    //
    // Asked of the shown run's own roster, not of the session. RunContext.IsSingleplayer is set only when a run is set
    // up, so a freshly launched game - which restores the last run at the main menu - reads it as false, and a solo run
    // came back after a restart as a one-row table with its breakdown gone. It is equally wrong on the run history
    // page, which shows other runs than the one being played. A run that never recorded a roster (saved before there
    // was one) falls back to the session flag while that run is the one being played, and to solo otherwise - the caller
    // has already required that there be at most one row.
    private static bool ShownRunIsSolo()
    {
        int party = ArchivedRunId() is string archived ? ArchivedRun.PartySize(archived) : RunLedger.PartySize;
        if (party > 0)
        {
            return party == 1;
        }

        return RunContext.State == null || RunContext.IsSingleplayer;
    }

    // The run the meter is showing when that is not the run in memory, i.e. the history page sitting on an older run;
    // null whenever the rows belong to the loaded run, which is every case outside that page.
    private static string? ArchivedRunId()
    {
        return RunHistoryView.Fight is HistoryFight fight && fight.RunId is string runId
            && runId != RunLedger.LoadedRunId
                ? runId
                : null;
    }

    /// <summary>
    /// The texture if it is still alive, and null if it is not.
    ///
    /// A class icon is a live Godot resource whose life is the game's, not ours: it comes from a preload cache that is
    /// torn down and rebuilt as the game moves between the menu and a run. Assigning a freed one throws
    /// ObjectDisposedException, and that throw lands halfway through building a row - before the row is filed in
    /// _rows - so the next frame tries to build it again, and the frame after that, for as long as the meter is open.
    /// One dead texture therefore costs a stack trace per frame rather than an icon.
    ///
    /// <see cref="CharacterVisuals"/> no longer hands out stale textures, which is the actual fix; this is the guard
    /// that keeps any future route to a dead one costing an icon instead of the overlay.
    /// </summary>
    private static Texture2D? Drawable(Texture2D? texture)
    {
        return texture != null && GodotObject.IsInstanceValid(texture) ? texture : null;
    }

    private Row Ensure(ulong netId)
    {
        if (_rows.TryGetValue(netId, out Row? existing))
        {
            return existing;
        }

        PlayerVisual visual = VisualFor(netId);
        Color color = visual.Color;

        // The row takes the mouse so hovering it drives the breakdown; its children ignore it so the whole row is one
        // hover target.
        var container = new Control
        {
            CustomMinimumSize = new Vector2(0f, 22f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };

        // Background: a full-width bar behind the text, tinted to the class colour but translucent so text stays legible.
        var bar = new ProgressBar
        {
            MinValue = 0d,
            MaxValue = 1d,
            ShowPercentage = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        StyleBoxFlat fill = RowBarStyle(new Color(color.R, color.G, color.B, 0.55f));
        bar.AddThemeStyleboxOverride("fill", fill);
        bar.AddThemeStyleboxOverride("background", RowBarStyle(new Color(1f, 1f, 1f, 0.05f)));
        container.AddChild(bar);
        bar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        // Foreground: class icon + name on the left, rDPS + team share on the right, over the bar.
        var icon = new TextureRect
        {
            Texture = Drawable(visual.Icon),
            CustomMinimumSize = new Vector2(18f, 18f),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        Label name = OverlayLabel(visual.Name);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        // The numbers clip too. Their reserved column is wide enough that they realistically never do, but without it
        // a long tally would set the row's minimum width and drag the whole window wider as the fight went on.
        Label rdps = OverlayLabel(string.Empty);
        rdps.CustomMinimumSize = new Vector2(ValueColumn, 0f);
        rdps.HorizontalAlignment = HorizontalAlignment.Right;
        rdps.ClipText = true;

        Label percent = OverlayLabel(string.Empty);
        percent.CustomMinimumSize = new Vector2(PercentColumn, 0f);
        percent.HorizontalAlignment = HorizontalAlignment.Right;
        percent.ClipText = true;
        percent.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.7f));

        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", 6);
        line.AddChild(icon);
        line.AddChild(name);
        line.AddChild(rdps);
        line.AddChild(percent);

        var overlay = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        overlay.AddThemeConstantOverride("margin_left", 6);
        overlay.AddThemeConstantOverride("margin_right", 6);
        overlay.AddChild(line);
        container.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        container.MouseEntered += () => _hovered = netId;
        container.MouseExited += () =>
        {
            if (_hovered == netId)
            {
                _hovered = null;
            }
        };
        _list.AddChild(container);

        var widget = new Row
        {
            Container = container,
            Bar = bar,
            Rdps = rdps,
            Percent = percent,
            Color = color,
            Fill = fill,
            Hollow = CostBarStyle(color),
        };
        _rows[netId] = widget;
        return widget;
    }

    private static Label OverlayLabel(string text)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeColorOverride("font_color", Colors.White);
        label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.85f));
        label.AddThemeConstantOverride("outline_size", 4);
        Loc.ApplyFont(label, "font");
        return label;
    }

    // The header's own controls, which are built once in _Ready and outlive a language change - unlike the rows and
    // breakdown, which are rebuilt from scratch and pick their font up as they are made.
    // The arrows and the caret are not here because there is nothing to apply a font to: their marks are drawn
    // polygons. Nor would a font help - a language's font is picked for its script, not for arrowheads. This used to
    // say the default font carried them everywhere, which turned out to be false on some Linux installs, where all
    // three drew as missing-glyph boxes; that is what made them polygons.
    private void ApplyLocaleFonts()
    {
        Loc.ApplyFont(_title, "font");
        Loc.ApplyFont(_menu, "font");
        Loc.ApplyFont(_menu.GetPopup(), "font");
        if (_resetSize != null)
        {
            LabelSettings();
        }
    }

    // The header's Total/Live button: a rounded chip that brightens on hover and press. Filled and outlined firmly
    // enough to read as a control rather than as a second label, since what it carries - a fight's name - is text.
    // The right margin leaves room for the caret drawn over it, so a long name clips before reaching the glyph.
    private static StyleBoxFlat ToggleStyle(float alpha)
    {
        return new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, alpha),
            BorderColor = new Color(1f, 1f, 1f, 0.35f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
            ContentMarginLeft = 6,
            ContentMarginRight = 16,
            ContentMarginTop = 1,
            ContentMarginBottom = 1,
        };
    }

    // One of the two glyphs flanking the title. Flat - no chip of its own, so the header keeps one control in it - and
    // pinned to its end of the title's space: the left one to the window's edge, the right one to the picker's.
    /// <summary>
    /// One paging arrow. It carries no text: the arrowhead is a drawn triangle, so it cannot come out as a
    /// missing-glyph box on a machine whose font lacks U+25C0/U+25B6 (see <see cref="TriangleGlyph"/>). The hover and
    /// press brightening that theme colours used to do for free is wired by hand for the same reason - there is no
    /// glyph left for a font colour to apply to.
    /// </summary>
    private Button ArrowButton(GlyphDirection direction, bool left)
    {
        var button = new Button
        {
            Flat = true,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            AnchorLeft = left ? 0f : 1f,
            AnchorRight = left ? 0f : 1f,
            AnchorTop = 0f,
            AnchorBottom = 1f,
            OffsetLeft = left ? 6f : -(MenuWidth + MenuInset + ArrowWidth),
            OffsetRight = left ? 6f + ArrowWidth : -(MenuWidth + MenuInset),
        };

        var glyph = new TriangleGlyph(direction, ArrowGlyphWidth, ArrowGlyphHeight, TitleColor);
        button.AddChild(glyph);
        glyph.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        // Held rather than hovered still counts as hovered, so pressing does not need its own pair.
        button.MouseEntered += () => glyph.Tint(Colors.White);
        button.MouseExited += () => glyph.Tint(TitleColor);
        return button;
    }

    // The outline a cost is drawn as: the owner's colour as a border over the faintest wash of it, so the row still
    // reads as theirs. A plain style, like the fill it stands in for.
    private static StyleBoxFlat CostBarStyle(Color color)
    {
        StyleBoxFlat style = RowBarStyle(new Color(color.R, color.G, color.B, 0.10f));
        style.BorderColor = new Color(color.R, color.G, color.B, 0.85f);
        style.SetBorderWidthAll(2);
        return style;
    }

    private static StyleBoxFlat RowBarStyle(Color color)
    {
        return new StyleBoxFlat
        {
            BgColor = color,
            CornerRadiusTopLeft = 3,
            CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3,
            CornerRadiusBottomRight = 3,
        };
    }

    private static void FreePosition(Control panel, Vector2 position)
    {
        panel.AnchorLeft = 0f;
        panel.AnchorTop = 0f;
        panel.AnchorRight = 0f;
        panel.AnchorBottom = 0f;
        panel.GrowHorizontal = Control.GrowDirection.End;
        panel.GrowVertical = Control.GrowDirection.End;
        panel.Position = position;
    }

    // A breakdown row in the same layered style as the main overlay: the given background bar spans the row with the
    // label (left), value (right) and its share of the section (right) drawn over it.
    private static Control BarRow(string label, string valueText, string percentText, Control background, Color? valueColor = null)
    {
        var container = new Control { CustomMinimumSize = new Vector2(0f, 20f), MouseFilter = Control.MouseFilterEnum.Ignore };
        container.AddChild(background);
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        Label text = OverlayLabel(label);
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        text.ClipText = true;
        text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        Label value = OverlayLabel(valueText);
        if (valueColor is { } tint)
        {
            value.AddThemeColorOverride("font_color", tint);
        }

        value.CustomMinimumSize = new Vector2(ValueColumn, 0f);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.ClipText = true;

        Label percent = OverlayLabel(percentText);
        percent.CustomMinimumSize = new Vector2(PercentColumn, 0f);
        percent.HorizontalAlignment = HorizontalAlignment.Right;
        percent.ClipText = true;
        percent.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.7f));

        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", 6);
        line.AddChild(text);
        line.AddChild(value);
        line.AddChild(percent);

        var overlay = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        overlay.AddThemeConstantOverride("margin_left", 6);
        overlay.AddThemeConstantOverride("margin_right", 6);
        overlay.AddChild(line);
        container.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return container;
    }

    private static ProgressBar EffectBackground(decimal amount, decimal max, Color color)
    {
        var bar = new ProgressBar { MinValue = 0d, MaxValue = 1d, ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("fill", RowBarStyle(new Color(color.R, color.G, color.B, 0.55f)));
        bar.AddThemeStyleboxOverride("background", RowBarStyle(new Color(1f, 1f, 1f, 0.05f)));
        bar.Value = (double)Math.Clamp(amount / max, 0m, 1m);
        return bar;
    }

    // A cost's bar: the hollow style, as long as the cost is big.
    private static ProgressBar CostBackground(decimal size, decimal max, Color color)
    {
        var bar = new ProgressBar { MinValue = 0d, MaxValue = 1d, ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("fill", CostBarStyle(color));
        bar.AddThemeStyleboxOverride("background", RowBarStyle(new Color(1f, 1f, 1f, 0.05f)));
        bar.Value = (double)Math.Clamp(size / max, 0m, 1m);
        return bar;
    }

    // The Damage Breakdown bar, split: a solid segment for the card's own damage and a fainter same-colour segment for
    // the part teammates' buffs added, together spanning the card's total (scaled to the section's biggest card).
    private static Control SplitBackground(decimal own, decimal total, decimal max, Color color)
    {
        var holder = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };

        var back = new ProgressBar { MinValue = 0d, MaxValue = 1d, ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        back.AddThemeStyleboxOverride("fill", RowBarStyle(new Color(color.R, color.G, color.B, 0.28f)));
        back.AddThemeStyleboxOverride("background", RowBarStyle(new Color(1f, 1f, 1f, 0.05f)));
        back.Value = (double)Math.Clamp(total / max, 0m, 1m);
        holder.AddChild(back);
        back.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var front = new ProgressBar { MinValue = 0d, MaxValue = 1d, ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        front.AddThemeStyleboxOverride("fill", RowBarStyle(new Color(color.R, color.G, color.B, 0.55f)));
        front.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0f) });
        front.Value = (double)Math.Clamp(own / max, 0m, 1m);
        holder.AddChild(front);
        front.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        return holder;
    }

    // A section title styled like the window header: a tinted strip with a centered, larger label.
    private static Control SectionHeader(string title)
    {
        var strip = new Panel { CustomMinimumSize = new Vector2(0f, 22f), MouseFilter = Control.MouseFilterEnum.Ignore };
        strip.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, 0.08f),
            BorderColor = new Color(1f, 1f, 1f, 0.14f),
            BorderWidthBottom = 1,
        });

        var label = new Label
        {
            Text = title,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", 16);
        label.AddThemeColorOverride("font_color", new Color(1f, 1f, 1f, 0.85f));
        Loc.ApplyFont(label, "font");
        strip.AddChild(label);
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return strip;
    }

    private static StyleBoxFlat WindowStyle(bool contentMargin = false)
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.05f, 0.06f, 0.9f),
            BorderColor = new Color(1f, 1f, 1f, 0.22f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
        };

        if (contentMargin)
        {
            style.ContentMarginLeft = 8f;
            style.ContentMarginRight = 8f;
            style.ContentMarginTop = 6f;
            style.ContentMarginBottom = 6f;
        }

        return style;
    }

    private static decimal Round(decimal value)
    {
        return Math.Round(value, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// The minimize button's mark, drawn rather than typed: a horizontal bar for the minus, plus a vertical one for the
/// plus, both centred on the control's own middle.
///
/// Drawn because a font would not centre it. Text is placed by its line box - ascent above the baseline, descent
/// below - and the ink of "+" and "-" sits differently within that box, so centring the box leaves the mark itself
/// off-centre by an amount that depends on the glyph and the font, which is exactly what showed up as a high plus over
/// a settled-looking minus. Two rects measured from <see cref="Control.Size"/> have no such gap between what is
/// centred and what is seen, and they carry no risk of the font lacking a true minus sign and drawing a box instead.
/// </summary>
/// <summary>Which way a <see cref="TriangleGlyph"/> points.</summary>
internal enum GlyphDirection
{
    Left,
    Right,
    Down,
}

/// <summary>
/// The paging arrowheads and the picker's caret, drawn rather than typed. These were the characters U+25C0, U+25B6 and
/// U+25BE set as button text, which is fine only for as long as the font behind them has those codepoints - and on some
/// Linux installs it does not, so all three came out as the hex-code box that a missing glyph draws. Nothing about that
/// is detectable from the strings themselves; it depends on the machine.
///
/// Swapping in ASCII "&lt;", "&gt;" and "v" would render everywhere, but a lowercase v reads as a letter next to real
/// letters and the angle brackets sit on the text baseline rather than centred. Three triangles are a few lines of
/// polygon, so the glyphs stop depending on a font at all - the same reasoning that made the minimize mark a pair of
/// drawn bars (see <see cref="MinimizeGlyph"/>), and they now match it in weight.
/// </summary>
internal sealed partial class TriangleGlyph : Control
{
    private readonly GlyphDirection _direction;
    private readonly float _width;
    private readonly float _height;

    private Color _color;

    public TriangleGlyph(GlyphDirection direction, float width, float height, Color color)
    {
        _direction = direction;
        _width = width;
        _height = height;
        _color = color;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Tint(Color color)
    {
        _color = color;
        QueueRedraw();
    }

    /// <summary>Which way it points, for the self-test - the button carries no text to read back.</summary>
    public GlyphDirection Direction => _direction;

    /// <summary>The point it is drawn around, so the self-test can check it against its button's own centre.</summary>
    public Vector2 Middle => (Size / 2f).Round();

    public override void _Draw()
    {
        // Rounded to whole pixels for the same reason the minimize bars are: at this size a half-pixel edge is a
        // visible smudge rather than an edge.
        Vector2 middle = (Size / 2f).Round();
        float halfW = Mathf.Round(_width / 2f);
        float halfH = Mathf.Round(_height / 2f);

        // Two corners on the flat side, one on the point. Wound consistently; DrawColoredPolygon fills either winding,
        // so the order only has to describe the shape.
        Vector2[] points = _direction switch
        {
            GlyphDirection.Left => new[]
            {
                new Vector2(middle.X + halfW, middle.Y - halfH),
                new Vector2(middle.X + halfW, middle.Y + halfH),
                new Vector2(middle.X - halfW, middle.Y),
            },
            GlyphDirection.Right => new[]
            {
                new Vector2(middle.X - halfW, middle.Y - halfH),
                new Vector2(middle.X - halfW, middle.Y + halfH),
                new Vector2(middle.X + halfW, middle.Y),
            },
            _ => new[]
            {
                new Vector2(middle.X - halfW, middle.Y - halfH),
                new Vector2(middle.X + halfW, middle.Y - halfH),
                new Vector2(middle.X, middle.Y + halfH),
            },
        };

        DrawColoredPolygon(points, _color);
    }
}

internal sealed partial class MinimizeGlyph : Control
{
    // One size for both marks: the plus is the minus with a second bar through it, not a larger stamp for the larger
    // state, so collapsing and opening do not change how big the mark looks.
    private const float Arm = 13f;
    private const float Thickness = 2f;

    private bool _plus;
    private Color _color = new(0.541f, 0.706f, 0.973f);

    public void SetPlus(bool plus)
    {
        _plus = plus;
        QueueRedraw();
    }

    public Vector2 MarkSize => new(Arm, Thickness);

    public void Tint(Color color)
    {
        _color = color;
        QueueRedraw();
    }

    /// <summary>Which mark is drawn, for the self-test - the button itself carries no text to read back.</summary>
    public bool IsPlus => _plus;

    /// <summary>The point the mark is drawn around, so the self-test can check it against the button's own centre.</summary>
    public Vector2 Middle => (Size / 2f).Round();

    public override void _Draw()
    {
        // Every edge rounded to a whole pixel: a bar landing on a half-pixel is drawn blurred across two, which on a
        // 2px-thick mark is the difference between a crisp line and a grey smudge. The arm is odd, so rounding the
        // centre alone would not have been enough - the corners are what have to land on the grid.
        Vector2 middle = (Size / 2f).Round();

        DrawRect(new Rect2(
            Mathf.Round(middle.X - Arm / 2f), Mathf.Round(middle.Y - Thickness / 2f), Arm, Thickness), _color);
        if (_plus)
        {
            DrawRect(new Rect2(
                Mathf.Round(middle.X - Thickness / 2f), Mathf.Round(middle.Y - Arm / 2f), Thickness, Arm), _color);
        }
    }
}

/// <summary>
/// The options gear, drawn like the header's other marks rather than typed: a ring, with teeth as short bars standing
/// out from it. Drawn as strokes rather than one filled outline because a filled gear needs a hole in the middle, and
/// a polygon fill cannot leave one.
/// </summary>
internal sealed partial class GearGlyph : Control
{
    private const int Teeth = 8;
    private const float Ring = 4.5f;
    private const float RingWidth = 2.5f;
    private const float ToothReach = 7.5f;
    private const float ToothWidth = 3f;

    private Color _color;

    public GearGlyph(Color color)
    {
        _color = color;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Tint(Color color)
    {
        _color = color;
        QueueRedraw();
    }

    public override void _Draw()
    {
        Vector2 middle = (Size / 2f).Round();
        DrawArc(middle, Ring, 0f, Mathf.Tau, 32, _color, RingWidth, antialiased: true);

        // Each tooth is a rect drawn upright from the ring outwards, turned into place about the middle.
        for (int i = 0; i < Teeth; i++)
        {
            DrawSetTransform(middle, Mathf.Tau * i / Teeth, Vector2.One);
            DrawRect(new Rect2(-ToothWidth / 2f, -ToothReach, ToothWidth, ToothReach - Ring), _color);
        }

        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
    }
}

/// <summary>
/// The window's resize grip, on its bottom-right corner: three short diagonal strokes, the usual mark for "drag this
/// corner". It reports how far it has been dragged from where it was grabbed, in the layer's own units, and leaves
/// what that means to the window. A double-click asks for the default size back.
/// </summary>
internal sealed partial class ResizeGrip : Control
{
    private const float Side = 14f;
    private static readonly Color Idle = new(1f, 1f, 1f, 0.35f);

    private readonly Action _onStart;
    private readonly Action<Vector2> _onDrag;
    private readonly Action _onEnd;
    private readonly Action _onReset;
    private bool _dragging;
    private bool _hot;
    private Vector2 _grabbedAt;

    public ResizeGrip(Action onStart, Action<Vector2> onDrag, Action onEnd, Action onReset)
    {
        _onStart = onStart;
        _onDrag = onDrag;
        _onEnd = onEnd;
        _onReset = onReset;
        Size = new Vector2(Side, Side);
        CustomMinimumSize = Size;
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.Fdiagsize;
        MouseEntered += () => SetHot(true);
        MouseExited += () => SetHot(_dragging);
    }

    private void SetHot(bool hot)
    {
        _hot = hot;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed && button.DoubleClick)
            {
                _dragging = false;
                _onReset();
            }
            else if (button.Pressed)
            {
                _grabbedAt = GetGlobalMousePosition();
                _dragging = true;
                _onStart();
            }
            else if (_dragging)
            {
                _dragging = false;
                SetHot(GetGlobalRect().HasPoint(GetGlobalMousePosition()));
                _onEnd();
            }

            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion && _dragging)
        {
            _onDrag(GetGlobalMousePosition() - _grabbedAt);
            AcceptEvent();
        }
    }

    public override void _Draw()
    {
        // Three strokes parallel to the corner's diagonal, the longest nearest the corner, each ending on the edges.
        Color color = _hot ? Colors.White : Idle;
        for (int i = 1; i <= 3; i++)
        {
            float reach = Side * i / 3f - 1f;
            DrawLine(new Vector2(Side - reach, Side - 1f), new Vector2(Side - 1f, Side - reach), color, 1.5f, antialiased: true);
        }
    }
}

/// <summary>
/// The overlay's title bar: an empty strip that grabs the mouse and drags the whole window while the left button is
/// held, clamped so it can't be dragged off-screen. Kept separate from the panel so it is the one and only part of the
/// overlay that intercepts input.
/// </summary>
internal sealed partial class DragHandle : Panel
{
    private Control _target = null!;
    private Action<Vector2>? _onDragEnd;
    private Func<Vector2> _viewSize = () => Vector2.Zero;
    private bool _dragging;
    private bool _detached;
    private Vector2 _grabOffset;

    /// <summary>
    /// <paramref name="viewSize"/> is the screen in the units the window is positioned in, which the layer's scale makes
    /// different from the viewport's own pixels.
    /// </summary>
    public void Init(Control target, Action<Vector2> onDragEnd, Func<Vector2> viewSize)
    {
        _target = target;
        _onDragEnd = onDragEnd;
        _viewSize = viewSize;
        MouseFilter = MouseFilterEnum.Stop;
    }

    // Treat the window as already free-positioned (e.g. restored to a saved spot) so the next drag doesn't re-anchor it.
    public void MarkDetached()
    {
        _detached = true;
    }

    /// <summary>
    /// Whether the window has left its anchors for a position of its own. Until it has, its spot is the anchors' to
    /// decide and writing a Position would only fight them.
    /// </summary>
    public bool IsDetached => _detached;

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed)
            {
                Detach();
                _grabOffset = GetGlobalMousePosition() - _target.Position;
                _dragging = true;
            }
            else if (_dragging)
            {
                _dragging = false;
                _onDragEnd?.Invoke(_target.Position);
            }

            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion && _dragging)
        {
            Vector2 position = GetGlobalMousePosition() - _grabOffset;

            // A window put at NaN takes the mouse everywhere on screen, and the clamp below would let NaN through. How
            // one arises has not been seen; the mouse, read back through an inverted transform, is the one value here
            // the meter does not compute itself.
            if (!position.IsFinite())
            {
                AcceptEvent();
                return;
            }

            Vector2 viewport = _viewSize();
            position.X = Mathf.Clamp(position.X, 0f, Mathf.Max(0f, viewport.X - _target.Size.X));
            position.Y = Mathf.Clamp(position.Y, 0f, Mathf.Max(0f, viewport.Y - _target.Size.Y));
            _target.Position = position;
            AcceptEvent();
        }
    }

    // Freeze the window's current anchored spot and switch to free positioning, so moving it means writing Position
    // instead of fighting the anchors. Called on the first drag, and by the minimize button, which also moves it.
    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        Vector2 position = _target.GlobalPosition;
        _target.AnchorLeft = 0f;
        _target.AnchorTop = 0f;
        _target.AnchorRight = 0f;
        _target.AnchorBottom = 0f;
        _target.GrowHorizontal = GrowDirection.End;
        _target.GrowVertical = GrowDirection.End;
        _target.Position = position;
        _detached = true;
    }
}
