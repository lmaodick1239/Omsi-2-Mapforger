using System;
using System.Collections.Generic;
using System.Globalization;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The menu of the markings tool (ADR 044), laid out like the road menu (ADR 029) and built from OptionControls (ADR 098, M4): on the
    /// left the junction with "Auto markings" and the settings of the selected line, area or arrow, or of the next one; on the right a
    /// library of all markings in tabs, each drawn as it is laid, with favourites kept per user. One marking is chosen at a
    /// time and says what clicks on the junction make. The shell picks the anchors, draws the markings and makes the
    /// junction again; the menu only holds the settings.
    /// </summary>
    internal sealed class MarkingToolOptions : VisualElement
    {
        private const string FavoritesKey = "Mapforge.MarkingFavorites";
        private const string GiveWayKey = "Mapforge.MarkingGiveWay";

        private enum Kind
        {
            Line,
            Area,
            Arrow,
            Point
        }

        private enum Tab
        {
            Lines,
            Areas,
            Arrows,
            Favorites
        }

        /// <summary>One entry of the library: a line style, a fill or an arrow kind.</summary>
        private struct Item : IEquatable<Item>
        {
            public Kind Kind;
            public OmsiMarkingStyle Style;
            public OmsiMarkingFill Fill;
            public OmsiMarkingArrowKind Arrow;

            public string Name =>
                Kind == Kind.Line ? MarkingTexts.StyleName(Style) : Kind == Kind.Area ? MarkingTexts.FillName(Fill)
                : Loc.T("markings.arrow.title", ("arrow", MarkingTexts.ArrowName(Arrow)));

            /// <summary>A name short enough for a tile; the full one heads the library and shows as the tile's tooltip.</summary>
            public string TileName
            {
                get
                {
                    if (Kind == Kind.Area)
                    {
                        var fillInfo = OmsiMarkingFillInfo.Of(Fill);
                        return Loc.T(fillInfo.Solid ? "markings.tile.red_area" : fillInfo.Yellow ? "markings.tile.yellow_area" : "markings.tile.restricted_area"); // i18n:keys
                    }
                    if (Kind == Kind.Line)
                        return MarkingTexts.StyleName(Style);
                    var info = OmsiMarkingArrowInfo.Of(Arrow);
                    return Loc.T(info.Straight && info.Left && info.Right ? "markings.tile.all" // i18n:keys
                        : info.Straight && info.Left ? "markings.tile.straight_left"
                        : info.Straight && info.Right ? "markings.tile.straight_right"
                        : info.Left && info.Right ? "markings.tile.left_right"
                        : info.Left ? "markings.tile.left" : info.Right ? "markings.tile.right" : "markings.tile.straight");
                }
            }

            public string Description =>
                Kind == Kind.Line ? MarkingTexts.StyleDescription(Style)
                : Kind == Kind.Area ? MarkingTexts.FillDescription(Fill)
                : Loc.T("markings.arrow.description", ("arrow", MarkingTexts.ArrowInlineName(Arrow)));

            /// <summary>How the favourites keep it; line styles by their bare key, as before areas and arrows came.</summary>
            public string Key =>
                Kind == Kind.Line ? OmsiMarkingStyleInfo.Of(Style).Key : Kind == Kind.Area ? "area:" + OmsiMarkingFillInfo.Of(Fill).Key : "arrow:" + OmsiMarkingArrowInfo.Of(Arrow).Key;

            public bool Equals(Item other)
            {
                return Kind == other.Kind && (Kind == Kind.Line ? Style == other.Style : Kind == Kind.Area ? Fill == other.Fill : Arrow == other.Arrow);
            }
        }

        private readonly List<Item> items = new List<Item>();
        private readonly HashSet<string> favorites = new HashSet<string>();

        private readonly Label junctionRowLabel;
        private readonly Button autoButton;
        private readonly VisualElement autoRow;
        private readonly Dictionary<OmsiGiveWayMarking, Button> giveWayButtons = new Dictionary<OmsiGiveWayMarking, Button>();
        private readonly Toggle redSwitch;
        private readonly Toggle cutSwitch;
        private bool cutSwitchTouched;
        private OmsiGiveWayMarking giveWay = OmsiGiveWayMarking.Line;
        private bool curvatureApplies = true;
        private readonly Label contextTitle;
        private readonly VisualElement scopeRow;
        private readonly Button wholeLineButton;
        private readonly Button pieceButton;
        private readonly Toggle hideSwitch;
        private readonly VisualElement curvatureRow;
        private readonly TextField curvatureField;
        private readonly VisualElement angleRow;
        private readonly TextField angleField;
        private readonly VisualElement distanceRow;
        private readonly TextField distanceField;
        private readonly VisualElement pointRow;
        private readonly Label pointLabel;
        private OmsiMarkingPoint shownPoint;
        private readonly VisualElement deleteRow;
        private readonly Button deleteButton;

        private readonly ToolCatalog catalog;
        private readonly Dictionary<Button, Tab> tabButtons = new Dictionary<Button, Tab>();
        private readonly ScrollView tiles;
        private readonly Label emptyLabel;

        private Item choice = new Item { Kind = Kind.Line, Style = OmsiMarkingStyle.LaneLine };
        private Tab tab = Tab.Lines;

        // What is selected on the junction: nothing, a line (and a piece of it), an area or an arrow.
        private Kind? selected;
        private bool pieceSelected;

        // What the junction row says about the junction and the last plan; the status hint shows the junction's line while there is no plan.
        private string junctionText = string.Empty;
        private string planText = string.Empty;
        private bool planProblem;

        public MarkingToolOptions()
        {
            AddToClassList("picker-tool");
            // The row is as tall as its tallest panel and the shorter ones stand at its bottom: the empty part above them must not catch clicks meant for the map.
            pickingMode = PickingMode.Ignore;
            foreach (var info in OmsiMarkingStyleInfo.All)
                items.Add(new Item { Kind = Kind.Line, Style = info.Style });
            foreach (var info in OmsiMarkingFillInfo.All)
                items.Add(new Item { Kind = Kind.Area, Fill = info.Fill });
            foreach (var info in OmsiMarkingArrowInfo.All)
                items.Add(new Item { Kind = Kind.Arrow, Arrow = info.Kind });
            LoadFavorites();

            // The options on the left, as rows of OptionControls (ADR 098, M4). What the column used to say as text goes to the hint of the
            // status bar (the plan, and the junction's line while there is none) and to tooltips.
            var options = ToolCatalog.Options(scrolling: true, icons: true);
            var junctionRow = OptionControls.Row(options, "markings.row.junction");
            junctionRowLabel = junctionRow.Q<Label>();
            autoButton = OptionControls.Choice(OptionControls.Group(junctionRow), "wand-sparkles", "markings.auto", "markings.auto.tooltip", () => AutoRequested?.Invoke());

            // What Auto does at a road piece: how the side road gives way, red cycle crossings and the main road's own edge line. Shown for a
            // piece only; the shell presets the switches from what the piece holds (ShowPieceAuto).
            autoRow = OptionControls.Row(options, "markings.row.auto_options", false, true);
            var giveWayGroup = OptionControls.Group(autoRow);
            giveWayButtons[OmsiGiveWayMarking.Line] = OptionControls.TextChoice(giveWayGroup, "markings.giveway.line", "markings.giveway.line.tooltip", () => SetGiveWay(OmsiGiveWayMarking.Line));
            giveWayButtons[OmsiGiveWayMarking.Teeth] = OptionControls.TextChoice(giveWayGroup, "markings.giveway.teeth", "markings.giveway.teeth.tooltip", () => SetGiveWay(OmsiGiveWayMarking.Teeth));
            giveWayButtons[OmsiGiveWayMarking.Both] = OptionControls.TextChoice(giveWayGroup, "markings.giveway.both", "markings.giveway.both.tooltip", () => SetGiveWay(OmsiGiveWayMarking.Both));
            redSwitch = OptionControls.Switch(autoRow, "paintbrush", "markings.auto.red", "markings.auto.red.tooltip", false);
            cutSwitch = OptionControls.Switch(autoRow, "scissors", "markings.auto.cut", "markings.auto.cut.tooltip", false);
            // Only a click changes the value with a notification; presets and the command line do not.
            cutSwitch.RegisterValueChangedCallback(_ => cutSwitchTouched = true);
            autoRow.style.display = DisplayStyle.None;
            giveWay = LoadGiveWay();
            ShowGiveWay();

            contextTitle = new Label();
            contextTitle.AddToClassList("option-heading");
            // The keys that work on the marking are the tooltip of the heading.
            LocBindings.Tooltip(contextTitle, "markings.keys");
            options.Add(contextTitle);

            scopeRow = OptionControls.Row(options, "markings.apply_to");
            var scope = OptionControls.Group(scopeRow);
            wholeLineButton = OptionControls.Choice(scope, "minus", "markings.whole_line", "markings.whole_line.tooltip", () => SetPieceScope(false));
            pieceButton = OptionControls.Choice(scope, "scissors", "markings.this_piece", "markings.this_piece.tooltip", () => SetPieceScope(true));
            // The state is the piece's: the shell flips it and shows the line again, which sets the switch.
            hideSwitch = OptionControls.Switch(scopeRow, "eye-off", "markings.piece.hide", "markings.piece.tooltip", false);
            hideSwitch.RegisterValueChangedCallback(evt =>
            {
                hideSwitch.SetValueWithoutNotify(evt.previousValue);
                PieceVisibilityToggled?.Invoke();
            });

            curvatureRow = OptionControls.Row(options, "markings.curvature");
            curvatureField = Field(OptionControls.Value(curvatureRow, "spline", string.Empty, "%", "markings.curvature", "markings.curvature.tooltip"), () => CurvatureCommitted?.Invoke());
            angleRow = OptionControls.Row(options, "markings.angle");
            angleField = Field(OptionControls.Value(angleRow, "triangle-right", OmsiMarkingArea.DefaultAngle.ToString(CultureInfo.InvariantCulture), "°", "markings.angle", "markings.angle.tooltip"),
                () => AngleCommitted?.Invoke());
            distanceRow = OptionControls.Row(options, "markings.distance");
            distanceField = Field(OptionControls.Value(distanceRow, "ruler", OmsiMarkingArrow.DefaultDistance.ToString(CultureInfo.InvariantCulture), "m", "markings.distance", "markings.distance.tooltip"),
                () => DistanceCommitted?.Invoke());

            // A selected free point: where it lies, in words; it has nothing to set, only to delete.
            pointRow = OptionControls.Row(options, "markings.row.point", false, true);
            pointLabel = new Label();
            pointLabel.AddToClassList("option-row-text");
            pointLabel.style.whiteSpace = WhiteSpace.Normal;
            pointRow.Add(pointLabel);

            deleteRow = OptionControls.Row(options, "markings.delete");
            deleteButton = OptionControls.Choice(OptionControls.Group(deleteRow), "trash-2", "markings.delete.line", "markings.delete.tooltip", () => DeleteRequested?.Invoke());
            deleteButton.AddToClassList("option-icon-danger");
            // Its name says what goes (line, area or arrow), so ShowContext binds the tooltip.
            Add(options);

            // The library beside them.
            catalog = new ToolCatalog("markings.close.tooltip", () => CloseRequested?.Invoke());
            AddTab(Tab.Lines, "equal", "markings.tab.lines", "markings.tab.lines.tooltip");
            AddTab(Tab.Areas, "square-dashed", "markings.tab.areas", "markings.tab.areas.tooltip");
            AddTab(Tab.Arrows, "arrow-up", "markings.tab.arrows", "markings.tab.arrows.tooltip");
            AddTab(Tab.Favorites, "star", "markings.tab.favorites", "markings.tab.favorites.tooltip");
            tiles = catalog.Tiles;
            emptyLabel = catalog.Empty;
            LocBindings.Text(emptyLabel, "markings.favorites_empty");
            Add(catalog.Panel);

            SetPieceScope(false);
            ShowChoice(choice);
        }

        /// <summary>A style was chosen; the shell changes a selected line or piece to it.</summary>
        public event Action<OmsiMarkingStyle> StyleChosen;

        /// <summary>A fill was chosen; the shell changes a selected area to it.</summary>
        public event Action<OmsiMarkingFill> FillChosen;

        /// <summary>An arrow kind was chosen; the shell changes a selected arrow to it.</summary>
        public event Action<OmsiMarkingArrowKind> ArrowChosen;

        /// <summary>Enter was pressed in the curvature field or it lost focus; the shell changes a selected line.</summary>
        public event Action CurvatureCommitted;

        /// <summary>Enter was pressed in the angle field or it lost focus; the shell changes a selected area.</summary>
        public event Action AngleCommitted;

        /// <summary>Enter was pressed in the distance field or it lost focus; the shell moves a selected arrow.</summary>
        public event Action DistanceCommitted;

        public event Action DeleteRequested;
        public event Action AutoRequested;
        public event Action PieceVisibilityToggled;

        /// <summary>The menu wants to close the markings tool.</summary>
        public event Action CloseRequested;

        /// <summary>What the next click does with the chosen marking; the shell shows it in the status bar.</summary>
        public event Action<string, bool> HintChanged
        {
            add => catalog.HintChanged += value;
            remove => catalog.HintChanged -= value;
        }

        /// <summary>
        /// The choices of Auto at a road piece, as the panel shows them: always with an edge line choice (the switch), never left open.
        /// </summary>
        public OmsiPieceMarkingOptions PieceAutoOptions =>
            new OmsiPieceMarkingOptions { GiveWay = giveWay, RedCycleCrossing = redSwitch.value, CutEdgeLine = cutSwitch.value };

        /// <summary>
        /// The edge line choice a hand edit builds with: the switch's value once the user has touched it at this piece, else null, which leaves
        /// what the piece stores (a choice never made stays unmade, so drawing a line does not fix the switch's starting value).
        /// </summary>
        /// <summary>The "Cut edge line" switch itself, for tests that change it the way a click does.</summary>
        internal Toggle CutEdgeLineSwitch => cutSwitch;

        public bool? CutEdgeLineChosen => cutSwitchTouched && cutSwitch.enabledSelf ? cutSwitch.value : (bool?)null;

        /// <summary>The style of the next line, or the last one chosen while an area or arrow is.</summary>
        public OmsiMarkingStyle Style { get; private set; } = OmsiMarkingStyle.LaneLine;

        /// <summary>The fill of the next area while one is chosen, so clicks outline an area; null otherwise.</summary>
        public OmsiMarkingFill? AreaFill => choice.Kind == Kind.Area ? choice.Fill : (OmsiMarkingFill?)null;

        /// <summary>The kind of the next arrow while one is chosen, so clicks on lanes lay arrows; null otherwise.</summary>
        public OmsiMarkingArrowKind? ArrowKind => choice.Kind == Kind.Arrow ? choice.Arrow : (OmsiMarkingArrowKind?)null;

        /// <summary>The name of what is chosen, such as "Lane line".</summary>
        public string ChoiceName => choice.Name;

        /// <summary>True when a style changes only the selected piece rather than its whole line.</summary>
        public bool PieceScope { get; private set; }

        /// <summary>The curvature typed, as a share of the line's chord, or null for a circle-like curve.</summary>
        public double? Curvature
        {
            get
            {
                var text = curvatureField.value?.Trim().Replace(',', '.') ?? string.Empty;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) || double.IsInfinity(percent))
                    return null;
                return Math.Max(0.0, Math.Min(OmsiJunctionMarkings.MaximumCurvature, percent / 100.0));
            }
        }

        /// <summary>The angle of the stripes typed, in degrees from the area's longest side; 45 when nothing sensible is typed.</summary>
        public double Angle
        {
            get
            {
                var text = angleField.value?.Trim().Replace(',', '.') ?? string.Empty;
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees) && !double.IsInfinity(degrees) && !double.IsNaN(degrees)
                    ? degrees % 360.0
                    : OmsiMarkingArea.DefaultAngle;
            }
        }

        /// <summary>
        /// The distance typed for the selected arrow in metres, from 0 up to the end of the longest approach a left-turn lane
        /// makes; the default when nothing sensible is typed.
        /// </summary>
        public double Distance
        {
            get
            {
                var text = distanceField.value?.Trim().Replace(',', '.') ?? string.Empty;
                var farthest = 2.0 * OmsiTurnLane.LongestMeters + OmsiJunctionMarkings.ArrowReachMeters;
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var metres) && !double.IsInfinity(metres) && !double.IsNaN(metres)
                    ? Math.Max(0.0, Math.Min(farthest, metres))
                    : OmsiMarkingArrow.DefaultDistance;
            }
        }

        /// <summary>Chooses a style as a click on its tile does.</summary>
        public void ChooseStyle(OmsiMarkingStyle style)
        {
            Choose(new Item { Kind = Kind.Line, Style = style });
        }

        /// <summary>Chooses a fill for the next area, or of the selected one, as a click on its tile does.</summary>
        public void ChooseFill(OmsiMarkingFill fill)
        {
            Choose(new Item { Kind = Kind.Area, Fill = fill });
        }

        /// <summary>Chooses an arrow kind for the next arrow, or of the selected one, as a click on its tile does.</summary>
        public void ChooseArrow(OmsiMarkingArrowKind kind)
        {
            Choose(new Item { Kind = Kind.Arrow, Arrow = kind });
        }

        /// <summary>Chooses the marking after the chosen one among those of its kind, favourites first, as Y does.</summary>
        public void ChooseNext()
        {
            var order = new List<Item>();
            foreach (var favorite in new[] { true, false })
                foreach (var item in items)
                    if (item.Kind == choice.Kind && favorites.Contains(item.Key) == favorite)
                        order.Add(item);
            Choose(order[(order.IndexOf(choice) + 1) % order.Count]);
        }

        /// <summary>
        /// Shows or hides what Auto markings offers at a road piece and presets it: the switches take what the piece holds now, the give-way
        /// marking stays as the user chose it; the edge line switch is off and cannot be turned on where the main profile has no edge line to cut.
        /// With a null <paramref name="preset"/> the switches keep their values (only whether the edge line switch can be used is set anew).
        /// </summary>
        public void ShowPieceAuto(bool roadPiece, OmsiPieceMarkingOptions preset, bool edgeLineAvailable)
        {
            autoRow.style.display = roadPiece ? DisplayStyle.Flex : DisplayStyle.None;
            LocBindings.TitledTooltip(autoButton, "markings.auto", roadPiece ? "markings.auto.piece.tooltip" : "markings.auto.tooltip"); // i18n:keys
            LocBindings.Text(junctionRowLabel, roadPiece ? "markings.row.piece" : "markings.row.junction"); // i18n:keys
            if (!roadPiece)
                return;
            cutSwitch.SetEnabled(edgeLineAvailable);
            // Without a preset the switches stay as the user left them (a rebuild of the same piece after a hand edit).
            if (preset == null)
                return;
            redSwitch.SetValueWithoutNotify(preset.RedCycleCrossing);
            cutSwitch.SetValueWithoutNotify(edgeLineAvailable && preset.CutEdgeLine == true);
            cutSwitchTouched = false;
        }

        /// <summary>
        /// Shows a selected line's style and curvature, or with null the settings for the next marking; with a piece, that
        /// piece's style in piece scope and whether it is hidden. <paramref name="curvatureApplies"/> false hides the curvature of a
        /// selected line that runs along the main road of a road piece, which it does not bend.
        /// </summary>
        public void ShowLine(OmsiMarkingLine line, OmsiMarkingPiece piece, bool curvatureApplies = true)
        {
            this.curvatureApplies = curvatureApplies;
            selected = line != null ? Kind.Line : (Kind?)null;
            pieceSelected = piece != null;
            hideSwitch.SetEnabled(piece != null);
            hideSwitch.SetValueWithoutNotify(piece != null && piece.Hidden);
            pieceButton.SetEnabled(piece != null);
            if (line != null)
            {
                curvatureField.SetValueWithoutNotify(line.Curvature.HasValue ? (line.Curvature.Value * 100.0).ToString("0.#", CultureInfo.InvariantCulture) : string.Empty);
                ShowChoice(new Item { Kind = Kind.Line, Style = piece != null && PieceScope ? piece.Style : line.Style });
            }
            else
                ShowContext();
        }

        /// <summary>Shows a selected area's fill and the angle of its stripes.</summary>
        public void ShowArea(OmsiMarkingArea area)
        {
            selected = Kind.Area;
            pieceSelected = false;
            angleField.SetValueWithoutNotify(area.Angle.ToString("0.#", CultureInfo.InvariantCulture));
            ShowChoice(new Item { Kind = Kind.Area, Fill = area.Fill });
        }

        /// <summary>Shows a selected arrow's kind and distance.</summary>
        public void ShowArrow(OmsiMarkingArrow arrow)
        {
            selected = Kind.Arrow;
            pieceSelected = false;
            distanceField.SetValueWithoutNotify(arrow.Distance.ToString("0.##", CultureInfo.InvariantCulture));
            ShowChoice(new Item { Kind = Kind.Arrow, Arrow = arrow.Kind });
        }

        /// <summary>Shows a selected free point: its arm, how far along and across it lies, and whether it snapped to a place.</summary>
        public void ShowPoint(OmsiMarkingPoint point)
        {
            selected = Kind.Point;
            pieceSelected = false;
            shownPoint = point;
            WritePointDetails();
            ShowContext();
        }

        private void WritePointDetails()
        {
            if (shownPoint != null)
                pointLabel.text = Loc.T("markings.point.details", ("arm", shownPoint.Arm + 1), ("along", shownPoint.Along), ("across", shownPoint.Across),
                    ("snapped", shownPoint.SnapPlace != null ? "yes" : "no"));
        }

        /// <summary>The language changed: what the options wrote from the language files is written again.</summary>
        public void RefreshTexts()
        {
            ShowChoice(choice);
            WritePointDetails();
        }

        /// <summary>The junction's line is the tooltip of the junction row, and the status hint while there is no plan.</summary>
        public void ShowJunction(string text)
        {
            junctionText = text ?? string.Empty;
            junctionRowLabel.tooltip = junctionText;
            ShowHint();
        }

        /// <summary>Shows what the next click does in the hint of the status bar.</summary>
        public void ShowPlan(string text, bool problem)
        {
            planText = text ?? string.Empty;
            planProblem = problem;
            ShowHint();
        }

        /// <summary>What the next click does, as shown in the status hint; for the command-line checks.</summary>
        public string PlanText => planText;

        private void ShowHint()
        {
            catalog.ShowHint(planText.Length > 0 ? planText : junctionText, planText.Length > 0 && planProblem);
        }

        private void Choose(Item item)
        {
            ShowChoice(item);
            if (item.Kind == Kind.Line)
                StyleChosen?.Invoke(item.Style);
            else if (item.Kind == Kind.Area)
                FillChosen?.Invoke(item.Fill);
            else
                ArrowChosen?.Invoke(item.Arrow);
        }

        /// <summary>Makes a marking the chosen one: its tile lights up in its tab, and the options show its settings.</summary>
        private void ShowChoice(Item item)
        {
            choice = item;
            if (item.Kind == Kind.Line)
                Style = item.Style;
            // The tab of its kind opens, unless it stands among the favourites shown.
            var own = item.Kind == Kind.Line ? Tab.Lines : item.Kind == Kind.Area ? Tab.Areas : Tab.Arrows;
            if (tab != own && !(tab == Tab.Favorites && favorites.Contains(item.Key)))
                tab = own;
            Refresh();
            ShowContext();
        }

        /// <summary>Shows the settings that belong to the selected marking, or to the next one of the chosen kind.</summary>
        private void ShowContext()
        {
            DisplayStyle Shown(bool shown) => shown ? DisplayStyle.Flex : DisplayStyle.None;
            pointRow.style.display = Shown(selected == Kind.Point);
            if (selected == Kind.Point)
            {
                contextTitle.text = Loc.T("markings.context.selected.point");
                scopeRow.style.display = DisplayStyle.None;
                curvatureRow.style.display = DisplayStyle.None;
                angleRow.style.display = DisplayStyle.None;
                distanceRow.style.display = DisplayStyle.None;
                deleteRow.style.display = DisplayStyle.Flex;
                LocBindings.TitledTooltip(deleteButton, "markings.delete.point", "markings.delete.point.tooltip");
                return;
            }
            var kind = selected ?? choice.Kind;
            var pieceNoun = kind == Kind.Line && pieceSelected && PieceScope;
            if (selected.HasValue)
                contextTitle.text = Loc.T(pieceNoun ? "markings.context.selected.piece" : kind == Kind.Line ? "markings.context.selected.line" // i18n:keys
                    : kind == Kind.Area ? "markings.context.selected.area" : "markings.context.selected.arrow"); // i18n:keys
            else
                contextTitle.text = Loc.T(pieceNoun ? "markings.context.next.piece" : kind == Kind.Line ? "markings.context.next.line" // i18n:keys
                    : kind == Kind.Area ? "markings.context.next.area" : "markings.context.next.arrow"); // i18n:keys
            scopeRow.style.display = Shown(selected == Kind.Line);
            curvatureRow.style.display = Shown(kind == Kind.Line && (selected != Kind.Line || curvatureApplies));
            // A solid area has no stripes, so no angle.
            angleRow.style.display = Shown(kind == Kind.Area && !(choice.Kind == Kind.Area && OmsiMarkingFillInfo.Of(choice.Fill).Solid));
            // A new arrow lies where its lane is clicked; only a selected one has a distance to change.
            distanceRow.style.display = Shown(selected == Kind.Arrow);
            deleteRow.style.display = Shown(selected.HasValue);
            LocBindings.TitledTooltip(deleteButton, kind == Kind.Line ? "markings.delete.line" : kind == Kind.Area ? "markings.delete.area" : "markings.delete.arrow", // i18n:keys
                "markings.delete.tooltip");
        }

        private void SetGiveWay(OmsiGiveWayMarking value, bool persist = true)
        {
            giveWay = value;
            // A choice made by the command line is for that run; the one the user kept stays.
            if (persist)
            {
                PlayerPrefs.SetString(GiveWayKey, value.ToString());
                PlayerPrefs.Save();
            }
            ShowGiveWay();
        }

        private void ShowGiveWay()
        {
            foreach (var pair in giveWayButtons)
                pair.Value.EnableInClassList("panel-tab-active", pair.Key == giveWay);
        }

        /// <summary>The give-way marking kept for this user; a line when none was chosen yet.</summary>
        private static OmsiGiveWayMarking LoadGiveWay()
        {
            return Enum.TryParse(PlayerPrefs.GetString(GiveWayKey, string.Empty), out OmsiGiveWayMarking saved) && Enum.IsDefined(typeof(OmsiGiveWayMarking), saved)
                ? saved
                : OmsiGiveWayMarking.Line;
        }

        /// <summary>The give-way marking a word names (<c>line</c>, <c>teeth</c> or <c>both</c>, any case); null for anything else, a number too.</summary>
        public static OmsiGiveWayMarking? ParseGiveWay(string word)
        {
            return !string.IsNullOrWhiteSpace(word) && Enum.TryParse(word.Trim(), true, out OmsiGiveWayMarking parsed) && Enum.IsDefined(typeof(OmsiGiveWayMarking), parsed) &&
                   !char.IsDigit(word.Trim()[0])
                ? parsed
                : (OmsiGiveWayMarking?)null;
        }

        /// <summary>
        /// Chooses the give-way marking as a click on its button does; for the command-line checks, which leave the user's kept choice alone
        /// (<paramref name="persist"/> false), and for tests of the kept choice.
        /// </summary>
        public void ChooseGiveWay(OmsiGiveWayMarking value, bool persist = false)
        {
            SetGiveWay(value, persist);
        }

        /// <summary>Sets the switches of Auto at a road piece as a click would; for the command-line checks.</summary>
        public void SetPieceAutoSwitches(bool? red, bool? cut)
        {
            if (red.HasValue)
                redSwitch.SetValueWithoutNotify(red.Value);
            if (cut.HasValue && cutSwitch.enabledSelf)
            {
                cutSwitch.SetValueWithoutNotify(cut.Value);
                cutSwitchTouched = true;
            }
        }

        private void SetPieceScope(bool piece)
        {
            PieceScope = piece;
            wholeLineButton.EnableInClassList("panel-tab-active", !piece);
            pieceButton.EnableInClassList("panel-tab-active", piece);
            if (deleteButton != null)
                ShowContext();
        }

        private void AddTab(Tab kind, string icon, string textKey, string tooltipKey)
        {
            var button = catalog.AddTab(icon, textKey, tooltipKey, () =>
            {
                tab = kind;
                Refresh();
            });
            tabButtons.Add(button, kind);
        }

        /// <summary>Builds the tiles of the open tab, favourites first in each.</summary>
        private void Refresh()
        {
            foreach (var pair in tabButtons)
                pair.Key.EnableInClassList("panel-tab-active", pair.Value == tab);
            tiles.Clear();
            var shown = 0;
            foreach (var favorite in new[] { true, false })
                foreach (var item in items)
                {
                    var inTab = tab == Tab.Favorites ? favorites.Contains(item.Key)
                        : (tab == Tab.Lines ? Kind.Line : tab == Tab.Areas ? Kind.Area : Kind.Arrow) == item.Kind && favorites.Contains(item.Key) == favorite;
                    if (!inTab || tab == Tab.Favorites && !favorite)
                        continue;
                    tiles.Add(MakeTile(item));
                    shown++;
                }
            emptyLabel.style.display = shown > 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private VisualElement MakeTile(Item item)
        {
            var tile = new VisualElement { tooltip = LocBindings.CardTooltip(item.Name, item.Description) };
            tile.AddToClassList("picker-tile");
            tile.EnableInClassList("picker-tile-selected", item.Equals(choice));
            var preview = new MarkingPreview(item);
            preview.AddToClassList("picker-tile-preview");
            tile.Add(preview);
            var name = new Label(item.TileName);
            name.AddToClassList("picker-tile-name");
            tile.Add(name);
            var star = new Button { tooltip = Loc.T(favorites.Contains(item.Key) ? "markings.favorite.remove" : "markings.favorite.add") }; // i18n:keys
            star.AddToClassList("panel-icon-button");
            star.AddToClassList("favorite-button");
            star.AddToClassList("picker-tile-star");
            star.EnableInClassList("favorite-on", favorites.Contains(item.Key));
            star.Add(new IconElement("star"));
            star.clicked += () =>
            {
                if (!favorites.Remove(item.Key))
                    favorites.Add(item.Key);
                SaveFavorites();
                Refresh();
            };
            tile.Add(star);
            tile.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.target is VisualElement target && (target == star || star.Contains(target)))
                    return;
                Choose(item);
            });
            return tile;
        }

        /// <summary>Makes a number field report Enter and leaving it.</summary>
        private static TextField Field(TextField field, Action committed)
        {
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                    committed();
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(_ => committed());
            return field;
        }

        private void LoadFavorites()
        {
            favorites.Clear();
            foreach (var key in PlayerPrefs.GetString(FavoritesKey, string.Empty).Split('\n'))
                if (items.Exists(item => item.Key == key.Trim()))
                    favorites.Add(key.Trim());
        }

        private void SaveFavorites()
        {
            PlayerPrefs.SetString(FavoritesKey, string.Join("\n", favorites));
            PlayerPrefs.Save();
        }

        /// <summary>
        /// A marking drawn as the editor lays it, white or yellow on the dark field: a line as a stretch of its strokes, an
        /// area as a hatched patch with its border, an arrow squeezed along its length as a driver sees it.
        /// </summary>
        private sealed class MarkingPreview : VisualElement
        {
            private static readonly Color White = new Color(0.94f, 0.94f, 0.92f);
            private static readonly Color Yellow = new Color(0.96f, 0.75f, 0.12f);

            // The red of a cycle crossing (RGB 170/60/50, as the texture of the surface).
            private static readonly Color Red = new Color(0.667f, 0.235f, 0.196f);

            private readonly Item item;

            public MarkingPreview(Item item)
            {
                this.item = item;
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext context)
            {
                var size = contentRect.size;
                if (size.x <= 0f || size.y <= 0f)
                    return;
                var painter = context.painter2D;
                if (item.Kind == Kind.Line)
                    DrawLine(painter, size, OmsiMarkingStyleInfo.Of(item.Style));
                else if (item.Kind == Kind.Area)
                    DrawArea(painter, size, OmsiMarkingFillInfo.Of(item.Fill));
                else
                    DrawArrow(painter, size, item.Arrow);
            }

            private static void DrawLine(Painter2D painter, Vector2 size, OmsiMarkingStyleInfo info)
            {
                painter.fillColor = info.Yellow ? Yellow : White;
                var middle = size.y / 2f;
                if (info.Teeth)
                {
                    DrawTeeth(painter, size, info);
                    return;
                }
                // Wider lines show wider; a crossing shows its bars across the line.
                var thickness = info.Beside ? size.y - 14f : 2f + (float)info.Width * 8f;
                var period = (float)(info.Stroke + info.Gap);
                var scale = period > 0f ? Mathf.Clamp((size.x - 12f) / (2.5f * period), 4f, 24f) : 1f;
                var offsets = info.TwoLines ? new[] { -3f, 3f } : new[] { 0f };
                foreach (var offset in offsets)
                {
                    var top = middle + offset - thickness / 2f;
                    var bottom = middle + offset + thickness / 2f;
                    if (period <= 0f)
                    {
                        Box(painter, 6f, top, size.x - 6f, bottom);
                        continue;
                    }
                    for (var start = 6f; start < size.x - 6f; start += period * scale)
                        Box(painter, start, top, Mathf.Min(start + (float)info.Stroke * scale, size.x - 6f), bottom);
                }
            }

            /// <summary>Triangles standing on the line with their tips up: Stroke is each base, Gap the space between, Width the height.</summary>
            private static void DrawTeeth(Painter2D painter, Vector2 size, OmsiMarkingStyleInfo info)
            {
                var period = (float)(info.Stroke + info.Gap);
                var scale = Mathf.Clamp((size.x - 12f) / (2.5f * period), 4f, 24f);
                var height = Mathf.Min((float)info.Width * scale, size.y - 14f);
                var baseLine = size.y / 2f + height / 2f;
                painter.fillColor = White;
                for (var start = 6f; start + (float)info.Stroke * scale <= size.x - 6f + 0.5f; start += period * scale)
                {
                    var width = (float)info.Stroke * scale;
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(start, baseLine));
                    painter.LineTo(new Vector2(start + width, baseLine));
                    painter.LineTo(new Vector2(start + width / 2f, baseLine - height));
                    painter.ClosePath();
                    painter.Fill();
                }
            }

            private static void DrawArea(Painter2D painter, Vector2 size, OmsiMarkingFillInfo info)
            {
                if (info.Solid)
                {
                    painter.fillColor = Red;
                    Box(painter, 8f, 6f, size.x - 8f, size.y - 6f);
                    return;
                }
                var colour = info.Yellow ? Yellow : White;
                var left = 8f;
                var right = size.x - 8f;
                var top = 6f;
                var bottom = size.y - 6f;
                painter.strokeColor = colour;
                painter.lineWidth = 1.5f;
                painter.BeginPath();
                painter.MoveTo(new Vector2(left, top));
                painter.LineTo(new Vector2(right, top));
                painter.LineTo(new Vector2(right, bottom));
                painter.LineTo(new Vector2(left, bottom));
                painter.ClosePath();
                painter.Stroke();
                // Stripes at 45°, cut at the border: each runs from where it enters the patch to where it leaves it.
                painter.lineWidth = 4f;
                painter.lineCap = LineCap.Butt;
                var height = bottom - top;
                for (var start = left - height + 4f; start < right; start += 11f)
                {
                    var fromX = Mathf.Max(start, left);
                    var toX = Mathf.Min(start + height, right);
                    if (toX - fromX < 1f)
                        continue;
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(fromX, bottom - (fromX - start)));
                    painter.LineTo(new Vector2(toX, bottom - (toX - start)));
                    painter.Stroke();
                }
            }

            private static void DrawArrow(Painter2D painter, Vector2 size, OmsiMarkingArrowKind kind)
            {
                // 3 m across and the arrow's length fill a box as high as the preview.
                var box = size.y - 6f;
                var across = box / 3f;
                var along = box / (float)OmsiJunctionMarkings.ArrowLength;
                Vector2 Map(double[] point) => new Vector2(size.x / 2f + (float)point[0] * across, size.y - 3f - (float)point[1] * along);
                painter.fillColor = White;
                foreach (var part in OmsiJunctionMarkings.ArrowShape(kind))
                {
                    painter.BeginPath();
                    painter.MoveTo(Map(part[0]));
                    for (var index = 1; index < part.Count; index++)
                        painter.LineTo(Map(part[index]));
                    painter.ClosePath();
                    painter.Fill();
                }
            }

            private static void Box(Painter2D painter, float left, float top, float right, float bottom)
            {
                if (right - left < 0.5f)
                    return;
                painter.BeginPath();
                painter.MoveTo(new Vector2(left, top));
                painter.LineTo(new Vector2(right, top));
                painter.LineTo(new Vector2(right, bottom));
                painter.LineTo(new Vector2(left, bottom));
                painter.ClosePath();
                painter.Fill();
            }
        }
    }
}
