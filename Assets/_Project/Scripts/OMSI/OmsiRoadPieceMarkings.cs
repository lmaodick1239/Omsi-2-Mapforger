using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>How "Auto markings" marks the side road's duty to give way at a road piece's mouth (ADR 106, markings at road pieces, F4).</summary>
    public enum OmsiGiveWayMarking
    {
        /// <summary>A give-way line (Wartelinie, sign 341) across the lanes coming in; the default.</summary>
        Line,

        /// <summary>Shark teeth (Haifischzähne, sign 342) alone.</summary>
        Teeth,

        /// <summary>The give-way line with shark teeth behind it.</summary>
        Both
    }

    /// <summary>The choices of "Auto markings" at a road piece.</summary>
    public sealed class OmsiPieceMarkingOptions
    {
        public OmsiGiveWayMarking GiveWay { get; set; } = OmsiGiveWayMarking.Line;

        /// <summary>Fills each cycle crossing red between its two lines (F5); white lines alone by default.</summary>
        public bool RedCycleCrossing { get; set; }

        /// <summary>
        /// Whether the main road's own edge line is cut at the mouth (F6, <see cref="OmsiRoadPieceMouth.CutsEdgeLine"/>): null cuts it
        /// wherever the main road's profile draws one, false keeps it running across the mouth, without a broken edge line on it. Over a
        /// sidewalk crossing only true cuts it, and no broken edge line is laid either way.
        /// </summary>
        public bool? CutEdgeLine { get; set; }
    }

    /// <summary>What "Auto markings" suggests for a road piece: the markings to build it with and what changed.</summary>
    public sealed class OmsiPieceMarkingSuggestion
    {
        /// <summary>The piece's markings from now on: the suggested lines, the areas kept and added, the arrows and points as they were.</summary>
        public OmsiMarkingSet Markings { get; internal set; }

        /// <summary>The edge line choice to build with (<see cref="OmsiRoadPieceEditing.PlanMarkings"/>, <c>cutEdgeLine</c>).</summary>
        public bool CutEdgeLine { get; internal set; }

        /// <summary>How many lines the piece had before; all of them are replaced.</summary>
        public int ReplacedLines { get; internal set; }

        /// <summary>
        /// How many areas went: those whose corners are gone with the lines replaced, and red cycle crossings when they are no longer chosen.
        /// </summary>
        public int RemovedAreas { get; internal set; }

        /// <summary>Things the user should know, in English as other findings of the OMSI module, such as an edge line painted into a texture.</summary>
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// "Auto markings" for a road piece's mouth (ADR 106, markings at road pieces, stage E7). The main road has the right of way, as the
    /// piece's paths give it: the side road gets a give-way line, shark teeth or both across its lanes coming in (arm 2, row 1, which keeps
    /// clear of the main carriageway and of a cycle crossing); a broken edge line (unterbrochener Breitstrich) runs across the mouth from
    /// corner to corner along the main road's curve, on the profile's own edge line where it has one, which the piece then cuts between
    /// the corners (<see cref="OmsiRoadPieceMouth.CutsEdgeLine"/>), else on the carriageway's edge; each cycle path crossing the mouth at
    /// carriageway height gets the two lines of a cycle crossing (Radfurt) on its edges, red between them if chosen. A sidewalk crossing
    /// (Gehwegüberfahrt) is a way in to a property: it gets no lines at all, and the main road's edge line runs on across it unless the
    /// user cuts it. Arrows are left to the user.
    /// </summary>
    public static class OmsiRoadPieceMarkings
    {
        /// <summary>A line strip of the main profile this near the carriageway's edge on the mouth's side, or nearer, is its edge line.</summary>
        public const double EdgeLineReach = 0.6;

        /// <summary>An anchor this near the lateral looked for is the one at it.</summary>
        private const double SamePlace = 0.05;

        /// <summary>The warning when the main road's edge line is painted into its texture and so runs on across the mouth.</summary>
        public const string TextureEdgeLineWarning = "The main road's texture carries its edge line; it runs across the mouth.";

        /// <summary>The warning when neither arm 0 nor arm 1 has an anchor for the broken edge line; the profile's edge line is kept then.</summary>
        public const string NoEdgeAnchorWarning = "The main road has no anchor at its edge on the mouth's side; no broken edge line is suggested.";

        /// <summary>
        /// The warning when the edge line is cut (stored or chosen) over a sidewalk crossing, where Auto lays no broken edge line, so the
        /// main road's edge has a gap there (review of 5dc205a).
        /// </summary>
        public const string CutAtSidewalkCrossingWarning = "The edge line is cut across the sidewalk crossing and no broken line is laid there.";

        /// <summary>The warning when the side road has no lane coming into the main road, so no give-way line is suggested.</summary>
        public const string NoGiveWayLaneWarning = "The side road has no lane coming into the main road; no give-way line is suggested.";

        /// <summary>The warning when the cycle path's corners on arm 0 and arm 1 do not pair up, so no cycle crossing is suggested.</summary>
        public const string UnmatchedCycleCrossingWarning =
            "The cycle path's edges across the mouth could not be matched on both sides; no cycle crossing is suggested.";

        /// <summary>
        /// The markings "Auto markings" suggests for a piece as built (<see cref="OmsiRoadPieceEditing.MarkingModel"/>): every line of
        /// <paramref name="current"/> is replaced; areas stay where all their corners still are (red cycle crossings follow
        /// <see cref="OmsiPieceMarkingOptions.RedCycleCrossing"/>); arrows, free points and unread point entries stay as they are. Lines at
        /// free points go with the lines replaced, the points stay.
        /// </summary>
        /// <param name="model">The piece as built; it must have a marking frame (<see cref="OmsiRoadPieceMarkingFrame.Of"/>).</param>
        /// <param name="current">The piece's markings now; null for none. Not changed.</param>
        /// <param name="options">The user's choices; null for the defaults.</param>
        /// <exception cref="ArgumentException">The piece was not built.</exception>
        public static OmsiPieceMarkingSuggestion Suggest(OmsiRoadPieceModel model, OmsiMarkingSet current, OmsiPieceMarkingOptions options = null)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            var frame = OmsiRoadPieceMarkingFrame.Shared(model);
            if (frame == null)
                throw new ArgumentException("The piece was not built, so it has no anchors to suggest markings at.", nameof(model));
            options = options ?? new OmsiPieceMarkingOptions();
            var result = new OmsiPieceMarkingSuggestion();
            var set = current == null ? new OmsiMarkingSet() : current.Copy();
            result.ReplacedLines = set.Lines.Count;
            set.Lines.Clear();
            var sigma = model.Mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var anchors = new List<OmsiMarkingAnchor>(frame.ArmAnchors);

            List<OmsiMarkingAnchor[]> crossings;
            if (model.Layout.Crossing != null)
            {
                // A sidewalk crossing is a way in to a property (Grundstückszufahrt, § 10 StVO): the main road's edge line runs on, with
                // neither a give-way line nor a broken edge line; only a cut the user chose stays cut.
                result.CutEdgeLine = options.CutEdgeLine == true;
                if (result.CutEdgeLine && HasProfileEdgeLine(model))
                    result.Warnings.Add(CutAtSidewalkCrossingWarning);
                crossings = new List<OmsiMarkingAnchor[]>();
            }
            else
            {
                AddGiveWay(model, anchors, options.GiveWay, set.Lines, result.Warnings);
                result.CutEdgeLine = AddBrokenEdgeLine(model, anchors, sigma, options.CutEdgeLine, set.Lines, result.Warnings);
                crossings = CycleCrossings(anchors, sigma, result.Warnings);
            }
            foreach (var band in crossings)
            {
                set.Lines.Add(new OmsiMarkingLine { From = band[0].Key, To = band[2].Key, Style = OmsiMarkingStyle.CycleCrossing });
                set.Lines.Add(new OmsiMarkingLine { From = band[1].Key, To = band[3].Key, Style = OmsiMarkingStyle.CycleCrossing });
            }

            // Areas stay where their corners still are; those at crossings of lines that went, go too.
            var all = OmsiJunctionMarkings.AllAnchors(frame, set);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var anchor in all)
                keys.Add(anchor.Key);
            result.RemovedAreas += set.Areas.RemoveAll(area => area.Corners.Exists(corner => !keys.Contains(corner)));
            foreach (var band in crossings)
            {
                var corners = new[] { band[0].Key, band[1].Key, band[3].Key, band[2].Key };
                var red = set.Areas.FindIndex(area => area.Fill == OmsiMarkingFill.Red && SameCorners(area.Corners, corners));
                if (options.RedCycleCrossing && red < 0)
                {
                    var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
                    area.Corners.AddRange(corners);
                    set.Areas.Add(area);
                }
                else if (!options.RedCycleCrossing && red >= 0)
                {
                    set.Areas.RemoveAt(red);
                    result.RemovedAreas++;
                }
            }
            result.Markings = set;
            return result;
        }

        /// <summary>
        /// The choices "Auto markings" starts with for a piece as it is built and marked now (the editor's panel shows them and passes them
        /// back): the give-way marking as given; red cycle crossings on when the piece has a red area on the corners of a cycle crossing
        /// (so Auto does not take a red crossing set by hand away); the edge line cut as the piece stores it
        /// (<see cref="OmsiRoadPieceMouth.CutsEdgeLine"/>), or, for a piece whose choice was never made (no token), wherever the main profile draws an edge line of
        /// its own, except over a sidewalk crossing, where it starts kept. The edge line choice is never null, so a panel's switch is what the build uses.
        /// </summary>
        /// <param name="model">The piece as built; it must have a marking frame (<see cref="OmsiRoadPieceMarkingFrame.Of"/>).</param>
        /// <param name="current">The piece's markings now; null for none. Not changed.</param>
        /// <param name="giveWay">The give-way marking to start with.</param>
        /// <exception cref="ArgumentException">The piece was not built.</exception>
        public static OmsiPieceMarkingOptions DefaultOptions(OmsiRoadPieceModel model, OmsiMarkingSet current, OmsiGiveWayMarking giveWay = OmsiGiveWayMarking.Line)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            var frame = OmsiRoadPieceMarkingFrame.Shared(model);
            if (frame == null)
                throw new ArgumentException("The piece was not built, so it has no anchors to suggest markings at.", nameof(model));
            var options = new OmsiPieceMarkingOptions { GiveWay = giveWay };
            // What the piece stores wins (cut or keep); a choice never made starts as cut wherever the profile draws an edge line to cut,
            // but kept over a sidewalk crossing, where the edge line runs on.
            options.CutEdgeLine = model.Mouth.CutsEdgeLine ?? (model.Layout.Crossing == null && HasProfileEdgeLine(model));
            if (current != null && current.Areas.Count > 0 && model.Layout.Crossing == null)
            {
                var sigma = model.Mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
                foreach (var band in CycleCrossings(new List<OmsiMarkingAnchor>(frame.ArmAnchors), sigma, new List<string>()))
                {
                    var corners = new[] { band[0].Key, band[1].Key, band[3].Key, band[2].Key };
                    if (current.Areas.Exists(area => area.Fill == OmsiMarkingFill.Red && SameCorners(area.Corners, corners)))
                        options.RedCycleCrossing = true;
                }
            }
            return options;
        }

        /// <summary>True when the main profile draws an edge line of its own on the mouth's side, which a piece can cut (<see cref="OmsiRoadPieceMouth.CutsEdgeLine"/>).</summary>
        public static bool HasProfileEdgeLine(OmsiRoadPieceModel model)
        {
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            return model.MainShown != null && model.Mouth != null && EdgeLineStrips(model.MainShown, model.MainLayers, model.Mouth.Side).Count > 0;
        }

        /// <summary>The give-way line, the shark teeth or both across the side road's lanes coming in, on its give-way row.</summary>
        private static void AddGiveWay(OmsiRoadPieceModel model, List<OmsiMarkingAnchor> anchors, OmsiGiveWayMarking giveWay, List<OmsiMarkingLine> lines,
            List<string> warnings)
        {
            var row = anchors.FindAll(anchor => anchor.Arm == 2 && anchor.Row == 1);
            var across = OmsiJunctionMarkings.Inbound(model.SideShown, row);
            if (across == null)
            {
                warnings.Add(NoGiveWayLaneWarning);
                return;
            }
            if (giveWay != OmsiGiveWayMarking.Teeth)
                lines.Add(new OmsiMarkingLine { From = across[0].Key, To = across[1].Key, Style = OmsiMarkingStyle.GiveWayLine, Curvature = 0.0 });
            if (giveWay != OmsiGiveWayMarking.Line)
                lines.Add(new OmsiMarkingLine { From = across[0].Key, To = across[1].Key, Style = OmsiMarkingStyle.SharkTeeth, Curvature = 0.0 });
        }

        /// <summary>
        /// The broken edge line across the mouth from arm 0 to arm 1 at their row 1, on the profile's own edge line (then the choice is
        /// to cut it) or on the carriageway's edge. Gives whether the piece cuts its edge line.
        /// </summary>
        private static bool AddBrokenEdgeLine(OmsiRoadPieceModel model, List<OmsiMarkingAnchor> anchors, double sigma, bool? cutEdgeLine, List<OmsiMarkingLine> lines,
            List<string> warnings)
        {
            var edge = MouthEdge(model.MainShown, model.MainLayers, sigma);
            var strips = EdgeLineStrips(model.MainShown, model.MainLayers, model.Mouth.Side);
            double? onLine = null;
            if (strips.Count > 0)
            {
                // Kept, the profile's line runs across the mouth; a broken line on it would not show.
                if (!(cutEdgeLine ?? true))
                    return false;
                var t = double.NaN;
                foreach (var strip in strips)
                {
                    var middle = Middle(model.MainShown.Strips[strip]);
                    if (double.IsNaN(t) || sigma * middle > sigma * t)
                        t = middle;
                }
                onLine = t;
            }
            else if (TextureCarriesEdgeLine(model, edge, sigma))
                warnings.Add(TextureEdgeLineWarning);
            return LayBrokenEdgeLine(anchors, onLine, sigma * edge, lines, warnings);
        }

        /// <summary>
        /// Lays the broken edge line from arm 0 to arm 1 at their row 1: at t = <paramref name="onLine"/>, the profile's own edge line,
        /// where both arms have an anchor there, else at t = <paramref name="onEdge"/>, the carriageway's edge. Gives whether the piece
        /// cuts its edge line: true when the line was laid and the profile has an edge line of its own; false without one, and false
        /// when neither place has anchors on both arms, so the profile's line stays rather than leave a gap over the mouth (then with
        /// <see cref="NoEdgeAnchorWarning"/>).
        /// </summary>
        internal static bool LayBrokenEdgeLine(List<OmsiMarkingAnchor> anchors, double? onLine, double onEdge, List<OmsiMarkingLine> lines,
            List<string> warnings)
        {
            foreach (var t in onLine.HasValue ? new[] { onLine.Value, onEdge } : new[] { onEdge })
            {
                // Arm 0 leaves the piece against s, so its lateral is -t; arm 1 leaves with s.
                var from = RowAnchor(anchors, 0, 1, -t);
                var to = RowAnchor(anchors, 1, 1, t);
                if (from == null || to == null)
                    continue;
                lines.Add(new OmsiMarkingLine { From = from.Key, To = to.Key, Style = OmsiMarkingStyle.BrokenEdgeLine });
                return onLine.HasValue;
            }
            warnings.Add(NoEdgeAnchorWarning);
            return false;
        }

        /// <summary>
        /// Each cycle crossing as its four corners: on arm 0 its edge nearer the main road, then the farther one, and the same on arm 1.
        /// The corners are the frame's row 2, two per band on each arm, which lie on the band as laid out (with a setback, shifted). They
        /// pair up by their order away from the main road only when both arms have the same, even number of them; else none is given,
        /// with <see cref="UnmatchedCycleCrossingWarning"/>.
        /// </summary>
        internal static List<OmsiMarkingAnchor[]> CycleCrossings(List<OmsiMarkingAnchor> anchors, double sigma, List<string> warnings)
        {
            // Away from the main road on the mouth's side: t times sigma, which is -lateral on arm 0 and lateral on arm 1.
            double Out(OmsiMarkingAnchor anchor) => sigma * (anchor.Arm == 0 ? -anchor.Lateral : anchor.Lateral);
            var up = anchors.FindAll(anchor => anchor.Arm == 0 && anchor.Row == 2);
            var down = anchors.FindAll(anchor => anchor.Arm == 1 && anchor.Row == 2);
            var bands = new List<OmsiMarkingAnchor[]>();
            if (up.Count == 0 && down.Count == 0)
                return bands;
            if (up.Count != down.Count || up.Count % 2 != 0)
            {
                warnings.Add(UnmatchedCycleCrossingWarning);
                return bands;
            }
            up.Sort((first, second) => Out(first).CompareTo(Out(second)));
            down.Sort((first, second) => Out(first).CompareTo(Out(second)));
            for (var index = 0; index + 1 < up.Count; index += 2)
                bands.Add(new[] { up[index], up[index + 1], down[index], down[index + 1] });
            return bands;
        }

        private static bool SameCorners(List<string> corners, string[] wanted)
        {
            if (corners.Count != wanted.Length)
                return false;
            foreach (var corner in wanted)
                if (!corners.Contains(corner))
                    return false;
            return true;
        }

        /// <summary>The anchor of an arm's row nearest a lateral, within <see cref="SamePlace"/>; null without one.</summary>
        private static OmsiMarkingAnchor RowAnchor(List<OmsiMarkingAnchor> anchors, int arm, int row, double lateral)
        {
            OmsiMarkingAnchor best = null;
            foreach (var anchor in anchors)
                if (anchor.Arm == arm && anchor.Row == row && Math.Abs(anchor.Lateral - lateral) <= SamePlace &&
                    (best == null || Math.Abs(anchor.Lateral - lateral) < Math.Abs(best.Lateral - lateral)))
                    best = anchor;
            return best;
        }

        /// <summary>
        /// How far the main carriageway reaches on the mouth's side, in t times <paramref name="sigma"/>: where the piece's mouth starts,
        /// as <see cref="OmsiRoadPieceMarkingFrame"/> takes it.
        /// </summary>
        internal static double MouthEdge(OmsiSplineProfile mainShown, OmsiCrossSectionLayers mainLayers, double sigma)
        {
            var sections = OmsiProfileSections.Of(mainShown);
            return OmsiRoadPieceMarkingFrame.CarriagewayEdge(mainLayers, sigma) ?? (sigma > 0.0 ? sections.RoadRight : sections.RoadLeft);
        }

        /// <summary>
        /// The strips of the main profile (as its spline shows it) that draw its own edge line on the mouth's side: strips in a
        /// <c>MapWorks_marking*</c> texture, as the road builder draws its lines, at most <see cref="EdgeLineReach"/> wide, whose middle
        /// lies on the carriageway within <see cref="EdgeLineReach"/> of its edge. Indexes in the profile's strips, ascending.
        /// </summary>
        public static List<int> EdgeLineStrips(OmsiSplineProfile mainShown, OmsiCrossSectionLayers mainLayers, OmsiRoadPieceSide side)
        {
            if (mainShown == null)
                throw new ArgumentNullException(nameof(mainShown));
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var edge = MouthEdge(mainShown, mainLayers, sigma);
            var found = new List<int>();
            for (var index = 0; index < mainShown.Strips.Count; index++)
            {
                var strip = mainShown.Strips[index];
                if (strip.Points.Count < 2 || strip.TextureIndex < 0 || strip.TextureIndex >= mainShown.Textures.Count)
                    continue;
                var name = Path.GetFileName(mainShown.Textures[strip.TextureIndex].Path ?? string.Empty);
                if (!name.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase))
                    continue;
                double low = double.MaxValue, high = double.MinValue;
                foreach (var point in strip.Points)
                {
                    low = Math.Min(low, point.X);
                    high = Math.Max(high, point.X);
                }
                var outward = sigma * (low + high) / 2.0;
                if (high - low <= EdgeLineReach && outward <= edge + 0.01 && outward >= edge - EdgeLineReach)
                    found.Add(index);
            }
            return found;
        }

        /// <summary>
        /// How far out, in t as seen on the mouth's side, the edge line across the mouth reaches: the broken edge line as Auto lays it
        /// (<see cref="AddBrokenEdgeLine"/>), on the profile's outermost edge line or else on the carriageway's edge, and the profile's own
        /// edge line strips (<see cref="EdgeLineStrips"/>), which run across the mouth where they are kept; the farthest of them. The
        /// give-way row of a road piece lies just beyond it (<see cref="OmsiRoadPieceMarkingFrame"/>).
        /// </summary>
        /// <param name="places">
        /// The main road's places across in its t, as the frame's anchors of row 1 lie (after <see cref="OmsiRoadPieceMarkingFrame.EdgeOnAsphalt"/>);
        /// null to take the broken edge line where it is looked for. With them it is taken where <see cref="LayBrokenEdgeLine"/> lays it:
        /// on the place nearest the profile's line within <see cref="SamePlace"/> (an edge up to 5 cm beyond the line's middle, when the
        /// frame merged the line into it), else on the place at the carriageway's edge (review of 0b621c1).
        /// </param>
        internal static double EdgeMarkingOuter(OmsiSplineProfile mainShown, OmsiCrossSectionLayers mainLayers, double sigma,
            IReadOnlyList<KeyValuePair<double, string>> places = null)
        {
            if (mainShown == null)
                throw new ArgumentNullException(nameof(mainShown));
            var half = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.BrokenEdgeLine).Width / 2.0;
            var edge = MouthEdge(mainShown, mainLayers, sigma);
            var strips = EdgeLineStrips(mainShown, mainLayers, sigma > 0.0 ? OmsiRoadPieceSide.Right : OmsiRoadPieceSide.Left);
            if (strips.Count == 0)
                return (LaidAt(places, sigma, edge) ?? edge) + half;
            var outer = double.MinValue;
            var line = double.MinValue;
            foreach (var index in strips)
            {
                var strip = mainShown.Strips[index];
                foreach (var point in strip.Points)
                    outer = Math.Max(outer, sigma * point.X);
                line = Math.Max(line, sigma * Middle(strip));
            }
            var broken = places == null ? line : LaidAt(places, sigma, line) ?? LaidAt(places, sigma, edge) ?? line;
            return Math.Max(outer, broken + half);
        }

        /// <summary>
        /// Where on the mouth's side, in t times <paramref name="sigma"/>, the place nearest <paramref name="wanted"/> (also in t times
        /// sigma) lies, within <see cref="SamePlace"/>, as <see cref="RowAnchor"/> picks its anchor; null without places or without one there.
        /// </summary>
        private static double? LaidAt(IReadOnlyList<KeyValuePair<double, string>> places, double sigma, double wanted)
        {
            if (places == null)
                return null;
            double? best = null;
            foreach (var place in places)
            {
                var at = sigma * place.Key;
                if (Math.Abs(at - wanted) <= SamePlace && (best == null || Math.Abs(at - wanted) < Math.Abs(best.Value - wanted)))
                    best = at;
            }
            return best;
        }

        private static double Middle(OmsiProfileStrip strip)
        {
            double low = double.MaxValue, high = double.MinValue;
            foreach (var point in strip.Points)
            {
                low = Math.Min(low, point.X);
                high = Math.Max(high, point.X);
            }
            return (low + high) / 2.0;
        }

        /// <summary>
        /// True when the carriageway's texture, as the mouth read it, has a marking within <see cref="EdgeLineReach"/> of the edge on the
        /// mouth's side, where the strips lay it; false when it has none there or was not read.
        /// </summary>
        private static bool TextureCarriesEdgeLine(OmsiRoadPieceModel model, double edge, double sigma)
        {
            var marks = model.CarriagewayMarks;
            if (marks == null || marks.Length == 0 || model.CarriagewayTexture < 0)
                return false;
            const double step = 0.02;
            foreach (var strip in model.MainShown.Strips)
            {
                if (strip.TextureIndex != model.CarriagewayTexture)
                    continue;
                for (var index = 1; index < strip.Points.Count; index++)
                {
                    var a = strip.Points[index - 1];
                    var b = strip.Points[index];
                    if (Math.Abs(b.X - a.X) < 1e-6)
                        continue;
                    // Inside the edge by a step, so the kerb's face beyond it does not count.
                    for (var inside = step; inside <= EdgeLineReach + 1e-9; inside += step)
                    {
                        var t = sigma * (edge - inside);
                        if (t < Math.Min(a.X, b.X) || t > Math.Max(a.X, b.X))
                            continue;
                        var u = a.U + (b.U - a.U) * (t - a.X) / (b.X - a.X);
                        var column = (int)Math.Floor(u * marks.Length);
                        column = (column % marks.Length + marks.Length) % marks.Length;
                        if (marks[column])
                            return true;
                    }
                }
            }
            return false;
        }
    }
}
