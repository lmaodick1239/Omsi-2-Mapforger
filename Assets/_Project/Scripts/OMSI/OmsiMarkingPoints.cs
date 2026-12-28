using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// A free marking point the user set on an arm of an object with markings (ADR 044): kept by its arm, how far out along
    /// the arm and how far right of its axis, so it moves with the arm when the object is made again. Marking lines and
    /// area corners name it by its key like any other anchor; lines from or to it run straight.
    /// </summary>
    public sealed class OmsiMarkingPoint
    {
        public const string KeyPrefix = "p";

        /// <summary><see cref="KeyPrefix"/> and a number, such as <c>p3</c>, once in its object.</summary>
        public string Key { get; set; }

        /// <summary>The arm it hangs on, as the anchors count arms.</summary>
        public int Arm { get; set; }

        /// <summary>
        /// Metres out along the arm from where it meets the object (on a star junction the arm's mouth); negative inside
        /// the object.
        /// </summary>
        public double Along { get; set; }

        /// <summary>Metres right of the arm's axis, as seen leaving the object.</summary>
        public double Across { get; set; }

        /// <summary>
        /// The place across the arm it snapped to, by kind, side and order (<see cref="OmsiMarkingPlace.KeyOf"/>, such as
        /// <c>edgeR0</c>), which it follows when the arm's profile changes (<see cref="OmsiMarkingPlace.LateralOf"/>); null
        /// for a point set freely, which keeps its metres.
        /// </summary>
        public string SnapPlace { get; set; }

        public OmsiMarkingPoint Copy()
        {
            return new OmsiMarkingPoint { Key = Key, Arm = Arm, Along = Along, Across = Across, SnapPlace = SnapPlace };
        }

        /// <summary>
        /// True for <see cref="KeyPrefix"/> followed by digits only, such as <c>p0</c> or <c>p12</c>, without leading zeros:
        /// each number has one key, so <c>p007</c> is no point key and an entry under it stays as it was.
        /// </summary>
        public static bool IsPointKey(string key)
        {
            if (key == null || key.Length <= KeyPrefix.Length || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
                return false;
            if (key[KeyPrefix.Length] == '0' && key.Length > KeyPrefix.Length + 1)
                return false;
            for (var index = KeyPrefix.Length; index < key.Length; index++)
                if (key[index] < '0' || key[index] > '9')
                    return false;
            return true;
        }

        /// <summary>The number of a point key, or -1 for another key or one too large to count.</summary>
        internal static long NumberOf(string key)
        {
            return IsPointKey(key) && long.TryParse(key.Substring(KeyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : -1;
        }
    }

    /// <summary>What taking a point or a line out of a set of markings took with it.</summary>
    public sealed class OmsiMarkingRemoval
    {
        /// <summary>The lines taken out, a removed line itself included.</summary>
        public int Lines;

        public int Areas;
        public int Arrows;
    }

    /// <summary>
    /// The words a .sco keeps markings under: one set for star junctions, another for road pieces, so neither reads the
    /// other's lines.
    /// </summary>
    public sealed class OmsiMarkingPrefixes
    {
        public static readonly OmsiMarkingPrefixes Junction = new OmsiMarkingPrefixes(OmsiJunctionMarkings.Prefix, OmsiJunctionMarkings.AreasPrefix,
            OmsiJunctionMarkings.ArrowsPrefix, "MapWorks marking points:");

        public static readonly OmsiMarkingPrefixes Piece = new OmsiMarkingPrefixes("MapWorks piece markings:", "MapWorks piece marking areas:",
            "MapWorks piece marking arrows:", "MapWorks piece marking points:");

        private OmsiMarkingPrefixes(string lines, string areas, string arrows, string points)
        {
            Lines = lines;
            Areas = areas;
            Arrows = arrows;
            Points = points;
        }

        public string Lines { get; }
        public string Areas { get; }
        public string Arrows { get; }
        public string Points { get; }
    }

    /// <summary>
    /// Where a free point set on the carriageway goes (<see cref="OmsiJunctionMarkings.Snap(IOmsiMarkingFrame, OmsiMarkingSet, double, double, bool, double)"/>): its arm, along and across
    /// as a <see cref="OmsiMarkingPoint"/> keeps them, and its place (x, y, height) in the object frame.
    /// </summary>
    public sealed class OmsiMarkingSnap
    {
        /// <summary>False where the frame has no arm or no surface for the point; then nothing else is set.</summary>
        public bool Valid;

        public int Arm;
        public double Along;
        public double Across;
        public double X;
        public double Y;
        public double Height;

        /// <summary>
        /// What the point snapped to: onto an anchor or another point "anchor"; across "edge", "lane", "median" or "line";
        /// only along "row"; onto a line of the markings "marking"; null when set freely or snapped to nothing.
        /// </summary>
        public string SnappedTo;

        /// <summary>
        /// The key of the place across the arm it lies on (<see cref="OmsiMarkingPlace.KeyOf"/>), which the point keeps
        /// (<see cref="OmsiMarkingPoint.SnapPlace"/>); also on an arm anchor or a point snapped to a place; null otherwise.
        /// </summary>
        public string SnapPlace;

        /// <summary>The key of the anchor or point it snapped onto (<see cref="OmsiMarkingAnchor.Key"/>); null otherwise.</summary>
        public string AnchorKey;
    }

    /// <summary>
    /// What a free point may snap to in a frame with a set's markings (<see cref="OmsiJunctionMarkings.SnapTargets"/>), worked
    /// out once, so dragging a point does not find the crossings of the lines and lay their paths at every movement. Its
    /// anchors, crossings and the places of the points are worked out when it is made, and it keeps copies of the set's
    /// lines from that moment, so the paths it lays on first use match its crossings even if a line is changed later. It
    /// does not follow the set: after the set or its lines change, make new targets. The rows of each arm depend only on
    /// the frame and also follow on first use. Not for use from several threads at once.
    /// </summary>
    public sealed class OmsiMarkingSnapTargets
    {
        private readonly List<OmsiMarkingLine> lines;
        private readonly Dictionary<string, string> pointPlaces = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<int, List<OmsiMarkingRow>> rows = new Dictionary<int, List<OmsiMarkingRow>>();
        private List<List<double[]>> linePaths;

        internal OmsiMarkingSnapTargets(IOmsiMarkingFrame frame, OmsiMarkingSet set, List<OmsiMarkingAnchor> anchors, List<OmsiMarkingAnchor> crossings)
        {
            Frame = frame;
            Set = set;
            AnchorList = anchors;
            Anchors = anchors.AsReadOnly();
            Crossings = crossings.AsReadOnly();
            // Copies, so a line changed in place later cannot give paths that no longer match the crossings found now; a null
            // line stays null and gets no path, as before.
            lines = set == null ? new List<OmsiMarkingLine>() : set.Lines.ConvertAll(line => line?.Copy());
            if (set == null)
                return;
            // The first point with the key, as the snapping before took it (set.Points.Find).
            foreach (var point in set.Points)
                if (point != null && point.Key != null && !pointPlaces.ContainsKey(point.Key))
                    pointPlaces.Add(point.Key, point.SnapPlace);
        }

        public IOmsiMarkingFrame Frame { get; }

        /// <summary>The markings a point may snap to; null for only the frame's arm anchors.</summary>
        public OmsiMarkingSet Set { get; }

        /// <summary>
        /// The anchors a point snaps onto: of the arms, the set's free points and the crossings of its lines, as
        /// <see cref="OmsiJunctionMarkings.AllAnchors(IOmsiMarkingFrame, OmsiMarkingSet)"/> gives them; only the arms' without a set.
        /// </summary>
        public IReadOnlyList<OmsiMarkingAnchor> Anchors { get; }

        /// <summary>
        /// The crossings of the set's lines, the end of <see cref="Anchors"/>; empty without a set. They do not depend on the
        /// points, so <see cref="OmsiJunctionMarkings.AllAnchors(IOmsiMarkingFrame, OmsiMarkingSet, IReadOnlyList{OmsiMarkingAnchor})"/>
        /// takes them for the set with a point moved.
        /// </summary>
        public IReadOnlyList<OmsiMarkingAnchor> Crossings { get; }

        /// <summary>The same list as <see cref="Anchors"/>, for the markings to read without a wrapper.</summary>
        internal List<OmsiMarkingAnchor> AnchorList { get; }

        /// <summary>The place a free point keeps (<see cref="OmsiMarkingPoint.SnapPlace"/>), by its key; null for none.</summary>
        internal string SnapPlaceOf(string key)
        {
            return key != null && pointPlaces.TryGetValue(key, out var place) ? place : null;
        }

        /// <summary>The rows of anchors of an arm (<see cref="OmsiJunctionMarkings.Rows"/>), worked out on first use.</summary>
        internal List<OmsiMarkingRow> Rows(int arm)
        {
            if (!rows.TryGetValue(arm, out var armRows))
            {
                armRows = OmsiJunctionMarkings.Rows(Frame, arm);
                rows.Add(arm, armRows);
            }
            return armRows;
        }

        /// <summary>The path of each of the set's lines in their order, null for a line without one; empty without lines.</summary>
        internal List<List<double[]>> LinePaths()
        {
            return linePaths ?? (linePaths = OmsiJunctionMarkings.LinePaths(Frame, AnchorList, lines));
        }
    }

    /// <summary>
    /// A row of anchors across an arm, each anchor as its (across, along), ordered by across once when the row is made, so that
    /// snapping a point being dragged onto it allocates nothing.
    /// </summary>
    internal sealed class OmsiMarkingRow
    {
        /// <summary>A row whose anchors differ by no more than this many metres along their arm runs straight across it.</summary>
        private const double SlantTolerance = 1e-6;

        private readonly double[][] points;
        private readonly double mean;
        private readonly bool slants;

        /// <param name="points">The anchors' (across, along), in any order; not kept.</param>
        /// <param name="followsSlant">Whether the row is taken as it slants; otherwise it lies at the mean of its anchors.</param>
        internal OmsiMarkingRow(List<double[]> points, bool followsSlant)
        {
            if (points == null)
                throw new ArgumentNullException(nameof(points));
            if (points.Count == 0)
                throw new ArgumentException("A row needs an anchor.", nameof(points));
            // Sorted by across, stable (insertion), so anchors at the same across keep the frame's order.
            var sorted = points.ToArray();
            for (var index = 1; index < sorted.Length; index++)
            {
                var point = sorted[index];
                var at = index;
                for (; at > 0 && sorted[at - 1][0] > point[0]; at--)
                    sorted[at] = sorted[at - 1];
                sorted[at] = point;
            }
            this.points = sorted;
            var least = double.MaxValue;
            var most = double.MinValue;
            var sum = 0.0;
            // In the frame's order, so the mean is the same to the last bit as before the rows were sorted.
            foreach (var point in points)
            {
                least = Math.Min(least, point[1]);
                most = Math.Max(most, point[1]);
                sum += point[1];
            }
            mean = sum / sorted.Length;
            slants = followsSlant && most - least > SlantTolerance;
        }

        /// <summary>Whether the row is taken as it slants (not at the mean of its anchors).</summary>
        internal bool Slants => slants;

        /// <summary>
        /// How far along the row lies at a place across its arm: the mean of its anchors, or for a row taken as it slants the line
        /// through its anchors, held at its ends beyond them.
        /// </summary>
        internal double AlongAt(double across)
        {
            if (!slants)
                return mean;
            if (across <= points[0][0])
                return points[0][1];
            for (var index = 1; index < points.Length; index++)
                if (across <= points[index][0])
                {
                    var width = points[index][0] - points[index - 1][0];
                    var share = width < 1e-12 ? 0.0 : (across - points[index - 1][0]) / width;
                    return points[index - 1][1] + (points[index][1] - points[index - 1][1]) * share;
                }
            return points[points.Length - 1][1];
        }
    }

    /// <summary>
    /// The markings of one object: lines, areas, arrows and free points, read from and written to its .sco. Point entries
    /// it cannot read stay as they were, word for word, so no point is lost unseen.
    /// </summary>
    public sealed class OmsiMarkingSet
    {
        public List<OmsiMarkingLine> Lines { get; } = new List<OmsiMarkingLine>();
        public List<OmsiMarkingArea> Areas { get; } = new List<OmsiMarkingArea>();
        public List<OmsiMarkingArrow> Arrows { get; } = new List<OmsiMarkingArrow>();
        public List<OmsiMarkingPoint> Points { get; } = new List<OmsiMarkingPoint>();

        /// <summary>Entries of the points line that could not be read, trimmed, written back after the points as they are.</summary>
        public List<string> UnreadPointEntries { get; } = new List<string>();

        public bool IsEmpty => Lines.Count == 0 && Areas.Count == 0 && Arrows.Count == 0 && Points.Count == 0 && UnreadPointEntries.Count == 0;

        public OmsiMarkingSet Copy()
        {
            var copy = new OmsiMarkingSet();
            copy.Lines.AddRange(Lines.ConvertAll(line => line.Copy()));
            copy.Areas.AddRange(Areas.ConvertAll(area => area.Copy()));
            copy.Arrows.AddRange(Arrows.ConvertAll(arrow => arrow.Copy()));
            copy.Points.AddRange(Points.ConvertAll(point => point.Copy()));
            copy.UnreadPointEntries.AddRange(UnreadPointEntries);
            return copy;
        }

        /// <summary>
        /// The key for a new point: one above the highest number of the points, of the unread entries that start with a
        /// point key and of the point keys the lines, areas and arrows name, so a new point never takes over a line left
        /// without its point; <c>p0</c> without any.
        /// </summary>
        public string NextPointKey()
        {
            var highest = -1L;
            void Include(string key) => highest = Math.Max(highest, OmsiMarkingPoint.NumberOf(key));
            foreach (var point in Points)
                Include(point.Key);
            foreach (var entry in UnreadPointEntries)
                Include(FirstWord(entry));
            foreach (var line in Lines)
            {
                Include(line.From);
                Include(line.To);
            }
            foreach (var area in Areas)
                area.Corners.ForEach(Include);
            foreach (var arrow in Arrows)
            {
                Include(arrow.From);
                Include(arrow.To);
            }
            return OmsiMarkingPoint.KeyPrefix + (highest + 1).ToString(CultureInfo.InvariantCulture);
        }

        private static string FirstWord(string entry)
        {
            var space = entry.IndexOf(' ');
            return space < 0 ? entry : entry.Substring(0, space);
        }

        /// <summary>
        /// Takes a point out with every line from or to it and every area with a corner at it; arrows lie between anchors of
        /// an arm, but one naming the point would go too, as would an unread entry under its key. Lines from points make no
        /// crossing anchors, so nothing else hangs on it.
        /// </summary>
        /// <exception cref="ArgumentException">The key is no point key, which would take the lines of an arm anchor.</exception>
        public OmsiMarkingRemoval RemovePoint(string key)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (!OmsiMarkingPoint.IsPointKey(key))
                throw new ArgumentException("Not a marking point key: " + key, nameof(key));
            Points.RemoveAll(point => string.Equals(point.Key, key, StringComparison.Ordinal));
            UnreadPointEntries.RemoveAll(entry => string.Equals(FirstWord(entry), key, StringComparison.Ordinal));
            return new OmsiMarkingRemoval
            {
                Lines = Lines.RemoveAll(line => string.Equals(line.From, key, StringComparison.Ordinal) || string.Equals(line.To, key, StringComparison.Ordinal)),
                Areas = Areas.RemoveAll(area => area.Corners.Contains(key)),
                Arrows = Arrows.RemoveAll(arrow => string.Equals(arrow.From, key, StringComparison.Ordinal) || string.Equals(arrow.To, key, StringComparison.Ordinal))
            };
        }

        /// <summary>
        /// Takes a line out with the lines and areas drawn from its crossings with other lines, which lose their anchor with
        /// it. Points stay.
        /// </summary>
        public OmsiMarkingRemoval RemoveLine(int index)
        {
            if (index < 0 || index >= Lines.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            var gone = Lines[index].Ends;
            Lines.RemoveAt(index);
            bool AtItsCrossing(string key) => IsCrossingOf(key, gone);
            var dependent = Lines.RemoveAll(line => AtItsCrossing(line.From) || AtItsCrossing(line.To));
            return new OmsiMarkingRemoval { Lines = 1 + dependent, Areas = Areas.RemoveAll(area => area.Corners.Exists(AtItsCrossing)) };
        }

        /// <summary>
        /// True for the key of a crossing of the line with these ends (<see cref="OmsiMarkingLine.Ends"/>): <c>x</c>, the
        /// ends of both lines and the crossing's number, each joined by <c>~</c>; compared end for end, not as a part of
        /// the key.
        /// </summary>
        public static bool IsCrossingOf(string key, string ends)
        {
            if (key == null || !key.StartsWith("x", StringComparison.Ordinal))
                return false;
            var parts = key.Substring(1).Split('~');
            if (parts.Length != 5)
                return false;
            return string.Equals(parts[0] + "~" + parts[1], ends, StringComparison.Ordinal) || string.Equals(parts[2] + "~" + parts[3], ends, StringComparison.Ordinal);
        }

        /// <summary>The markings in the text of a .sco under a set of prefixes; an empty set without any.</summary>
        public static OmsiMarkingSet Read(string scoText, OmsiMarkingPrefixes prefixes)
        {
            if (prefixes == null)
                throw new ArgumentNullException(nameof(prefixes));
            var set = new OmsiMarkingSet();
            set.Lines.AddRange(OmsiJunctionMarkings.Read(scoText, prefixes.Lines));
            set.Areas.AddRange(OmsiJunctionMarkings.ReadAreas(scoText, prefixes.Areas));
            set.Arrows.AddRange(OmsiJunctionMarkings.ReadArrows(scoText, prefixes.Arrows));
            set.ReadPoints(scoText, prefixes.Points);
            return set;
        }

        /// <summary>
        /// The lines of a .sco that keep the markings, without line ends, in the order lines, areas, arrows, points; only
        /// those with something to keep, so a set without points writes no points line.
        /// </summary>
        public List<string> WriteLines(OmsiMarkingPrefixes prefixes)
        {
            if (prefixes == null)
                throw new ArgumentNullException(nameof(prefixes));
            var written = new List<string>();
            if (Lines.Count > 0)
                written.Add(OmsiJunctionMarkings.Write(Lines, prefixes.Lines));
            if (Areas.Count > 0)
                written.Add(OmsiJunctionMarkings.WriteAreas(Areas, prefixes.Areas));
            if (Arrows.Count > 0)
                written.Add(OmsiJunctionMarkings.WriteArrows(Arrows, prefixes.Arrows));
            if (Points.Count > 0 || UnreadPointEntries.Count > 0)
                written.Add(WritePoints(prefixes.Points));
            return written;
        }

        /// <summary>
        /// The points line, such as <c>MapWorks marking points: p0 2 1.5 -1.75; p1 0 12 3.2 @edgeR0</c>: key, arm, metres
        /// along and across to the millimetre and <c>@</c> with the key of the place it snapped to; then the unread entries
        /// as they were.
        /// </summary>
        private string WritePoints(string prefix)
        {
            var text = new StringBuilder(prefix);
            var first = true;
            foreach (var point in Points)
            {
                text.Append(first ? " " : "; ").Append(point.Key).Append(' ').Append(OmsiNumberFormat.Format(point.Arm)).Append(' ')
                    .Append(Millimetres(point.Along)).Append(' ').Append(Millimetres(point.Across));
                if (point.SnapPlace != null)
                    text.Append(" @").Append(point.SnapPlace);
                first = false;
            }
            foreach (var entry in UnreadPointEntries)
            {
                text.Append(first ? " " : "; ").Append(entry);
                first = false;
            }
            return text.ToString();
        }

        private static string Millimetres(double metres)
        {
            return OmsiNumberFormat.Format(Math.Round(metres, 3, MidpointRounding.AwayFromZero));
        }

        /// <summary>
        /// Reads every points line under the prefix, in order, as one; entries it cannot read, and a point with a key taken
        /// on any of the lines, stay unread. They are written back as one line.
        /// </summary>
        private void ReadPoints(string scoText, string prefix)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in (scoText ?? string.Empty).Split('\n'))
            {
                var text = raw.Trim();
                if (!text.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                foreach (var part in text.Substring(prefix.Length).Split(';'))
                {
                    var entry = part.Trim();
                    if (entry.Length == 0)
                        continue;
                    var point = ParsePoint(entry);
                    if (point != null && keys.Add(point.Key))
                        Points.Add(point);
                    else
                        UnreadPointEntries.Add(entry);
                }
            }
        }

        /// <summary>
        /// A point from one entry of the points line, or null when it does not read as one; so is an entry with a place
        /// that is no place key (<see cref="OmsiMarkingPlace.IsKey"/>), such as the bare index <c>@3</c> of early
        /// development files.
        /// </summary>
        private static OmsiMarkingPoint ParsePoint(string entry)
        {
            var words = entry.Split(' ');
            if (words.Length != 4 && words.Length != 5 || !OmsiMarkingPoint.IsPointKey(words[0]))
                return null;
            if (!int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var arm) || !ReadNumber(words[2], out var along) ||
                !ReadNumber(words[3], out var across))
                return null;
            var point = new OmsiMarkingPoint { Key = words[0], Arm = arm, Along = along, Across = across };
            if (words.Length == 5)
            {
                if (words[4].Length < 2 || words[4][0] != '@' || !OmsiMarkingPlace.IsKey(words[4].Substring(1)))
                    return null;
                point.SnapPlace = words[4].Substring(1);
            }
            return point;
        }

        private static bool ReadNumber(string word, out double value)
        {
            return double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
