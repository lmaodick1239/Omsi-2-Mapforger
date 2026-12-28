using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// The parts of a road cross-section a junction needs: the carriageway between its kerbs, the pavements beyond them and
    /// the kerb faces, with heights, widths and the textures and texture coordinates the profile uses for them.
    /// </summary>
    public sealed class OmsiProfileSections
    {
        public double RoadHeight { get; private set; }

        /// <summary>
        /// The carriageway reaches this far left and right of the spline, in metres; positive on its own side, negative when
        /// the carriageway lies wholly on the other side, as on one carriageway of a dual road drawn from its median.
        /// </summary>
        public double RoadLeft { get; private set; }

        public double RoadRight { get; private set; }

        /// <summary>The profile ends this far left and right; equal to the carriageway where there is no pavement.</summary>
        public double OuterLeft { get; private set; }

        public double OuterRight { get; private set; }

        public double PavementHeight { get; private set; }

        public int RoadTexture { get; private set; } = -1;

        /// <summary>How the carriageway texture is laid: metres across per unit of u, and v per metre along.</summary>
        public double RoadMetersPerU { get; private set; } = 8.0;

        public double RoadVPerMeter { get; private set; } = 1.0 / 15.0;

        /// <summary>The u of the carriageway texture at <see cref="RoadUAtX"/> metres right of the spline.</summary>
        public double RoadU { get; private set; }

        public double RoadUAtX { get; private set; }
        public int PavementTexture { get; private set; } = -1;
        public double PavementU0 { get; private set; }
        public double PavementU1 { get; private set; }
        public double PavementVPerMeter { get; private set; }
        public int KerbTexture { get; private set; } = -1;
        public double KerbU0 { get; private set; }
        public double KerbU1 { get; private set; }
        public double KerbVPerMeter { get; private set; }

        /// <summary>A rise of more than this is a kerb; less, such as a gutter or the camber of a road, stays carriageway.</summary>
        private const double KerbRise = 0.03;

        /// <summary>
        /// The median between the carriageways of a dual road, its left and right edge in metres right of the spline, at
        /// the kerbs; NaN without one.
        /// </summary>
        public double MedianLeft { get; private set; } = double.NaN;

        public double MedianRight { get; private set; } = double.NaN;

        public bool HasMedian => !double.IsNaN(MedianLeft);

        /// <summary>
        /// The carriageway on one side of the median only, up to its kerb, with no pavement on that side, for a junction
        /// that leaves the median and the far carriageway running through.
        /// </summary>
        internal OmsiProfileSections NearHalf(bool right)
        {
            var half = (OmsiProfileSections)MemberwiseClone();
            if (right)
            {
                half.RoadLeft = -MedianRight;
                half.OuterLeft = half.RoadLeft;
            }
            else
            {
                half.RoadRight = MedianLeft;
                half.OuterRight = half.RoadRight;
            }
            half.MedianLeft = double.NaN;
            half.MedianRight = double.NaN;
            return half;
        }

        public bool HasPavements => PavementTexture >= 0 && (OuterLeft > RoadLeft + 0.05 || OuterRight > RoadRight + 0.05);

        /// <summary>
        /// Reads the sections of a profile. The carriageway reaches over every lane for vehicles, from the outermost on the
        /// left to the outermost on the right, and on over level strips at its height beside them such as gutters; a median
        /// between lanes becomes carriageway, as it does in a junction. Its surface is the strip under the lane nearest the
        /// spline. A kerb is an upright strip, a pavement the raised level strip next to the carriageway. A profile without
        /// lanes for vehicles takes the level run of strips through the spline as carriageway.
        /// </summary>
        public static OmsiProfileSections Of(OmsiSplineProfile profile)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));
            var sections = new OmsiProfileSections();
            var level = new List<KeyValuePair<OmsiProfilePoint, OmsiProfilePoint>>();
            var levelTextures = new List<int>();
            foreach (var strip in profile.Strips)
                for (var index = 0; index + 1 < strip.Points.Count; index++)
                {
                    var a = strip.Points[index];
                    var b = strip.Points[index + 1];
                    if (Math.Abs(b.X - a.X) >= OmsiSplineSurface.MinimumWidth)
                    {
                        level.Add(a.X <= b.X ? new KeyValuePair<OmsiProfilePoint, OmsiProfilePoint>(a, b) : new KeyValuePair<OmsiProfilePoint, OmsiProfilePoint>(b, a));
                        levelTextures.Add(strip.TextureIndex);
                    }
                    else if (Math.Abs(b.Height - a.Height) >= OmsiSplineSurface.MinimumWidth && sections.KerbTexture < 0)
                    {
                        sections.KerbTexture = strip.TextureIndex;
                        sections.KerbU0 = a.U;
                        sections.KerbU1 = b.U;
                        sections.KerbVPerMeter = a.VPerMeter;
                    }
                }

            if (level.Count == 0)
                return sections;
            // The surface under the vehicle lane nearest the spline, or the level strip through the spline without lanes.
            double left, right;
            var middle = 0.0;
            var vehicleLanes = profile.Lanes.FindAll(lane => lane.Kind == 0 && lane.Width > 0.0);
            if (vehicleLanes.Count > 0)
            {
                left = double.MaxValue;
                right = double.MinValue;
                middle = vehicleLanes[0].X;
                foreach (var lane in vehicleLanes)
                {
                    left = Math.Min(left, lane.X - lane.Width / 2.0);
                    right = Math.Max(right, lane.X + lane.Width / 2.0);
                    if (Math.Abs(lane.X) < Math.Abs(middle))
                        middle = lane.X;
                }
            }
            else
            {
                left = 0.0;
                right = 0.0;
            }
            var centre = -1;
            var nearest = double.MaxValue;
            for (var index = 0; index < level.Count; index++)
            {
                var gap = Math.Max(0.0, Math.Max(level[index].Key.X - middle, middle - level[index].Value.X));
                if (gap < nearest)
                {
                    nearest = gap;
                    centre = index;
                }
            }
            var height = (level[centre].Key.Height + level[centre].Value.Height) / 2.0;
            left = Math.Min(left, level[centre].Key.X);
            right = Math.Max(right, level[centre].Value.X);
            // Grown outwards over level strips at its height that touch it, such as gutters, up to a kerb or a rise.
            for (var grown = true; grown;)
            {
                grown = false;
                foreach (var pair in level)
                {
                    if (Math.Abs(pair.Key.Height - height) > KerbRise || Math.Abs(pair.Value.Height - height) > KerbRise)
                        continue;
                    if (pair.Value.X >= left - 0.01 && pair.Key.X < left - 0.01)
                    {
                        left = pair.Key.X;
                        grown = true;
                    }
                    if (pair.Key.X <= right + 0.01 && pair.Value.X > right + 0.01)
                    {
                        right = pair.Value.X;
                        grown = true;
                    }
                }
            }
            sections.RoadHeight = height;
            sections.RoadLeft = -left;
            sections.RoadRight = right;

            // A median: the widest gap of at least 0.5 m between neighbouring vehicle lanes running opposite ways, out to the
            // kerbs over gutters at road height; a gap of road surface only, such as a hatched area, is none.
            var sorted = new List<OmsiSplineLane>(vehicleLanes);
            sorted.Sort((a, b) => a.X.CompareTo(b.X));
            double medianLeft = double.NaN, medianRight = double.NaN, widest = 0.5;
            for (var index = 1; index < sorted.Count; index++)
            {
                var a = sorted[index - 1];
                var b = sorted[index];
                var from = a.X + a.Width / 2.0;
                var to = b.X - b.Width / 2.0;
                if (to - from >= widest && a.Direction != b.Direction && a.Direction != 2 && b.Direction != 2)
                {
                    widest = to - from;
                    medianLeft = from;
                    medianRight = to;
                }
            }
            // Road surface at road height across the middle of the gap, such as a hatched area, makes it no median.
            if (!double.IsNaN(medianLeft))
            {
                var middleOfGap = (medianLeft + medianRight) / 2.0;
                if (level.Exists(pair => pair.Key.X <= middleOfGap && pair.Value.X >= middleOfGap && Math.Abs(pair.Key.Height - height) <= KerbRise &&
                                         Math.Abs(pair.Value.Height - height) <= KerbRise))
                    medianLeft = double.NaN;
            }
            if (!double.IsNaN(medianLeft))
            {
                for (var grown = true; grown;)
                {
                    grown = false;
                    foreach (var pair in level)
                    {
                        if (Math.Abs(pair.Key.Height - height) > KerbRise || Math.Abs(pair.Value.Height - height) > KerbRise)
                            continue;
                        if (pair.Key.X <= medianLeft + 0.01 && pair.Value.X > medianLeft + 0.01 && pair.Value.X <= medianRight)
                        {
                            medianLeft = pair.Value.X;
                            grown = true;
                        }
                        if (pair.Value.X >= medianRight - 0.01 && pair.Key.X < medianRight - 0.01 && pair.Key.X >= medianLeft)
                        {
                            medianRight = pair.Key.X;
                            grown = true;
                        }
                    }
                }
                if (medianRight - medianLeft >= 0.3)
                {
                    sections.MedianLeft = medianLeft;
                    sections.MedianRight = medianRight;
                }
            }
            sections.RoadTexture = levelTextures[centre];
            var span = Math.Abs(level[centre].Value.U - level[centre].Key.U);
            if (span > 1e-6)
                sections.RoadMetersPerU = (level[centre].Value.X - level[centre].Key.X) / (level[centre].Value.U - level[centre].Key.U);
            sections.RoadU = level[centre].Key.U;
            sections.RoadUAtX = level[centre].Key.X;
            if (level[centre].Key.VPerMeter > 1e-6)
                sections.RoadVPerMeter = level[centre].Key.VPerMeter;
            sections.OuterLeft = Math.Max(sections.RoadLeft, -profile.LeftEdge);
            sections.OuterRight = Math.Max(sections.RoadRight, profile.RightEdge);

            // A pavement: the raised level strip next to the carriageway, on either side, the nearest one.
            var pavement = -1;
            var pavementGap = 1.0;
            for (var index = 0; index < level.Count; index++)
            {
                var pair = level[index];
                if (Math.Min(pair.Key.Height, pair.Value.Height) <= height + KerbRise)
                    continue;
                var gap = pair.Key.X >= right - 0.05 ? pair.Key.X - right : pair.Value.X <= left + 0.05 ? left - pair.Value.X : double.MaxValue;
                if (gap < pavementGap)
                {
                    pavementGap = gap;
                    pavement = index;
                }
            }
            if (pavement >= 0)
            {
                var pair = level[pavement];
                sections.PavementTexture = levelTextures[pavement];
                sections.PavementHeight = pair.Key.Height;
                var inner = pair.Key.X >= right - 0.05 ? pair.Key : pair.Value;
                var outer = pair.Key.X >= right - 0.05 ? pair.Value : pair.Key;
                sections.PavementU0 = inner.U;
                sections.PavementU1 = outer.U;
                sections.PavementVPerMeter = inner.VPerMeter;
            }
            if (sections.PavementTexture < 0)
            {
                sections.OuterLeft = sections.RoadLeft;
                sections.OuterRight = sections.RoadRight;
                sections.PavementHeight = height;
            }
            return sections;
        }
    }

    /// <summary>An arm of a junction: the heading it leaves with in the object frame and the profile of its road.</summary>
    public sealed class OmsiJunctionArm
    {
        public double HeadingDegrees { get; set; }
        public string ProfilePath { get; set; }
        public OmsiSplineProfile Profile { get; set; }

        /// <summary>
        /// True for the arms of the road going straight through: its surface runs across the junction, and arms of other
        /// roads keep theirs from its kerb outwards. Without one, an arm with an arm opposite counts.
        /// </summary>
        public bool Main { get; set; }

        /// <summary>
        /// True when the road runs towards the junction on this arm, against the arm's heading: its profile is then turned
        /// over as seen from the arm, which matters for profiles that differ left and right.
        /// </summary>
        public bool Mirrored { get; set; }

        /// <summary>Distance from the centre to the connection point, set by the layout.</summary>
        public double Length { get; internal set; }

        /// <summary>
        /// Distance from the centre to the arm's mouth, where its kerbs turn off and stop lines lie, set by the layout; an
        /// arm with a left-turn lane reaches on beyond it by the lane's storage and taper.
        /// </summary>
        public double Mouth { get; internal set; }

        /// <summary>A left-turn lane taken out of the arm's median (ADR 051, stage 2), or null for none.</summary>
        public OmsiTurnLane TurnLane { get; set; }

        /// <summary>A pedestrian crossing over the arm, or null for none; the arm reaches out far enough for it.</summary>
        public OmsiCrossing Crossing { get; set; }

        /// <summary>
        /// Distance from the centre where the stop line of an arm with a crossing lies, before the crossing; 0 for an arm
        /// without one, whose stop line lies at the mouth. Set by the layout.
        /// </summary>
        public double StopLineAlong { get; internal set; }
    }

    /// <summary>
    /// A left-turn lane out of the median of a junction's arm (ADR 051, stage 2): from the mouth the lane runs straight
    /// for its storage, beside a narrow island left of the median, and the median's kerb leads back to its full width
    /// over the taper beyond.
    /// </summary>
    public sealed class OmsiTurnLane
    {
        internal const string Prefix = "MapWorks turn lanes:";

        /// <summary>The lengths a new turn lane gets, as in towns.</summary>
        public const double DefaultTaperMeters = 20.0;

        public const double DefaultStorageMeters = 30.0;

        /// <summary>Lengths are kept within these bounds.</summary>
        public const double ShortestMeters = 5.0;

        public const double LongestMeters = 150.0;

        /// <summary>The lane is at most this wide, and at least the narrower width; the island beside it at least its width.</summary>
        public const double WidestLane = 3.25;

        public const double NarrowestLane = 2.5;

        public const double NarrowestIsland = 0.5;

        public double TaperMeters { get; set; } = DefaultTaperMeters;

        public double StorageMeters { get; set; } = DefaultStorageMeters;

        /// <summary>The line of a .sco that keeps the turn lanes by arm, such as <c>MapWorks turn lanes: 0 20 30; 2 15 40</c>.</summary>
        public static string Write(IList<OmsiJunctionArm> arms)
        {
            var text = new StringBuilder(Prefix);
            var first = true;
            for (var index = 0; index < arms.Count; index++)
            {
                var lane = arms[index].TurnLane;
                if (lane == null)
                    continue;
                text.Append(first ? " " : "; ").Append(index.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(OmsiXWriter.Number(lane.TaperMeters)).Append(' ').Append(OmsiXWriter.Number(lane.StorageMeters));
                first = false;
            }
            return first ? null : text.ToString();
        }

        /// <summary>The turn lanes in the text of a .sco, by arm; empty without the line.</summary>
        public static Dictionary<int, OmsiTurnLane> Read(string scoText)
        {
            var lanes = new Dictionary<int, OmsiTurnLane>();
            foreach (var raw in (scoText ?? string.Empty).Split('\n'))
            {
                var text = raw.Trim();
                if (!text.StartsWith(Prefix, StringComparison.Ordinal))
                    continue;
                foreach (var part in text.Substring(Prefix.Length).Split(';'))
                {
                    var words = part.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length == 3 && int.TryParse(words[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var arm) &&
                        double.TryParse(words[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var taper) &&
                        double.TryParse(words[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var storage))
                        lanes[arm] = new OmsiTurnLane { TaperMeters = Clamp(taper), StorageMeters = Clamp(storage) };
                }
            }
            return lanes;
        }

        public static double Clamp(double meters)
        {
            return Math.Max(ShortestMeters, Math.Min(LongestMeters, meters));
        }

        public OmsiTurnLane Copy()
        {
            return new OmsiTurnLane { TaperMeters = TaperMeters, StorageMeters = StorageMeters };
        }
    }

    /// <summary>A lane or footpath through a junction, as a [path] of the .sco: one arc or straight, in the object frame.</summary>
    public sealed class OmsiJunctionPath
    {
        public double X;
        public double Y;
        public double Height;
        public double HeadingDegrees;
        public double RadiusMeters;
        public double LengthMeters;
        public int Kind;
        public double Width;
        public int Direction;

        /// <summary>0 none, 2 left, 3 right, as OMSI's own junctions mark turning lanes.</summary>
        public int Blinker;

        /// <summary>Rise per metre at the start and the end ([path] fields 7 and 8, see <see cref="OmsiObjectPath.GradientStart"/>); 0 for flat paths.</summary>
        public double GradientStart;

        public double GradientEnd;

        /// <summary>The way through (<see cref="OmsiLaneConnections.Key"/>) this arc is part of, or null for other paths.</summary>
        public string WayThrough;

        /// <summary>True for the first arc of its way through: where its vehicles stop at a light (ADR 085).</summary>
        public bool StartsWay;

        /// <summary>
        /// For the straight lead-in of a lane on an arm with a crossing, the lane as <c>arm.lane</c>; else null. Vehicles of
        /// all the lane's ways stop at its start, before the crossing, so one light binds it (ADR 086, step 3).
        /// </summary>
        public string LeadInLane;
    }

    /// <summary>
    /// The shape of a junction from its arms: a carriageway joining the arms with rounded kerbs between neighbours,
    /// pavements around each corner, kerb faces, a connection point at the end of each arm and lanes for every way through.
    /// Pure geometry in the object frame: x right, y forward (the model's z), heights up; headings clockwise from forward.
    /// </summary>
    public sealed class OmsiJunctionLayout
    {
        /// <summary>The kerb between two neighbouring arms is rounded with this radius.</summary>
        public const double CornerRadius = 6.0;

        /// <summary>Each arm reaches this far past where its corners end, so its cross-section is the road's at the point.</summary>
        public const double ArmExtension = 2.0;

        /// <summary>Vehicles stop this far before the bars of a crossing.</summary>
        public const double StopLineGap = 1.5;

        /// <summary>The kerb at a crossing stays this high above the carriageway, as the lowered kerbs of towns do for the blind.</summary>
        public const double KerbLipMeters = 0.03;

        /// <summary>The lowered kerb at a crossing rises back to its full height over this length before and after the crossing.</summary>
        public const double KerbRampMeters = 1.5;

        /// <summary>The nose of a median island is rounded with half its width, or at most this radius at its two corners.</summary>
        public const double NoseRadius = 2.0;

        private const int ArcSegments = 8;

        private OmsiJunctionLayout()
        {
        }

        public List<OmsiJunctionArm> Arms { get; } = new List<OmsiJunctionArm>();

        /// <summary>Carriageway, pavement and kerb surfaces, with the profile texture each uses (index into the arm's textures).</summary>
        public List<OmsiGeneratedMesh> Meshes { get; } = new List<OmsiGeneratedMesh>();

        public List<OmsiJunctionPath> Paths { get; } = new List<OmsiJunctionPath>();

        /// <summary>Texture files the meshes use, relative to the installation, keyed by the file name the meshes name.</summary>
        public Dictionary<string, string> Textures { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, OmsiGeneratedMesh> parts = new Dictionary<string, OmsiGeneratedMesh>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The ways through to build as lanes, such as <c>0.1>2.2</c>; null for every way through (ADR 048).</summary>
        private ICollection<string> connections;

        /// <summary>True for two arms facing away from each other: a transition between cross-sections, without ways to choose.</summary>
        public bool IsTransition { get; private set; }

        /// <summary>
        /// The carriageway's outline in plan as laid out, points (x, y) round it: each arm's carriageway across its end and the kerbs
        /// round the corners between the arms. Empty for a transition. For free marking points (ADR 106).
        /// </summary>
        public IReadOnlyList<double[]> CarriagewayOutline { get; private set; } = new List<double[]>();

        /// <summary>The kerbs round the corners between neighbouring arms as laid out, each as points (x, y); empty for a transition.</summary>
        public IReadOnlyList<IReadOnlyList<double[]>> CornerKerbs { get; private set; } = new List<IReadOnlyList<double[]>>();

        /// <summary>
        /// How far out along each arm its lanes start or end their turns: at the nose of its median island (ADR 051), else
        /// at the arm's end.
        /// </summary>
        private double[] turnsAt;

        /// <summary>Where each arm's part inside the junction ends, before an approach with a left-turn lane, metres out along it.</summary>
        private double[] bases;

        /// <summary>The left-turn lane each arm has as laid out, or null.</summary>
        private TurnLanePlan[] turnLanes;

        /// <summary>The nose of the median island of each arm, metres out along it; NaN for an arm without one.</summary>
        public double[] IslandNoses { get; private set; } = new double[0];

        /// <summary>Why each arm's left-turn lane cannot be laid out, or null where it is laid out or none is asked for.</summary>
        public string[] TurnLaneProblems { get; private set; } = new string[0];

        /// <summary>Why each arm's crossing cannot be laid out, or null where it is laid out or none is asked for.</summary>
        public string[] CrossingProblems { get; private set; } = new string[0];

        /// <summary>Where the crossing of an arm lies and how wide it is, or null for an arm without one.</summary>
        private sealed class CrossingPlan
        {
            public double Centre;
            public double Width;
        }

        private CrossingPlan[] crossingPlans = new CrossingPlan[0];

        /// <summary>The keys the footpaths of crossings are bound to lights by (<see cref="OmsiCrossing.WayKey"/>); not ways through.</summary>
        public HashSet<string> CrossingWays { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The ways through built as lanes, by <see cref="OmsiLaneConnections.Key"/>.</summary>
        public HashSet<string> WaysThrough { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <param name="roadTexture">
        /// A plain asphalt texture relative to the installation, or null. It replaces the carriageway texture of the first
        /// arm only where that is asphalt, whose lane markings would otherwise run across the junction; cobbles and other
        /// surfaces keep their own texture.
        /// </param>
        /// <param name="connections">
        /// The ways through to build as lanes, by <see cref="OmsiLaneConnections.Key"/>; null builds every way through, as
        /// junctions without chosen connections have them.
        /// </param>
        public static OmsiJunctionLayout Build(IEnumerable<OmsiJunctionArm> arms, string roadTexture, ICollection<string> connections = null)
        {
            if (arms == null)
                throw new ArgumentNullException(nameof(arms));
            var layout = new OmsiJunctionLayout { connections = connections };
            // Arms whose road runs towards the junction see their profile turned over.
            foreach (var arm in arms)
                layout.Arms.Add(new OmsiJunctionArm
                {
                    HeadingDegrees = arm.HeadingDegrees, ProfilePath = arm.ProfilePath, Main = arm.Main, Mirrored = arm.Mirrored,
                    Profile = arm.Mirrored && arm.Profile != null ? arm.Profile.Mirrored() : arm.Profile, TurnLane = arm.TurnLane?.Copy(),
                    Crossing = arm.Crossing?.Copy()
                });
            if (layout.Arms.Count < 2)
                throw new ArgumentException("A junction needs at least two arms.", nameof(arms));
            layout.Arms.Sort((a, b) => Normalize360(a.HeadingDegrees).CompareTo(Normalize360(b.HeadingDegrees)));
            var sections = new List<OmsiProfileSections>();
            foreach (var arm in layout.Arms)
            {
                if (arm.Profile == null)
                    throw new ArgumentException("Every arm needs a profile.", nameof(arms));
                var section = OmsiProfileSections.Of(arm.Profile);
                if (section.RoadTexture < 0)
                    throw new ArgumentException("The profile " + arm.ProfilePath + " has no carriageway to build a junction from.", nameof(arms));
                sections.Add(section);
            }

            // Two arms facing away from each other make a transition between their cross-sections.
            if (layout.Arms.Count == 2 && layout.Opposite(0, 1))
            {
                layout.IsTransition = true;
                layout.BuildTransition(sections, roadTexture);
                return layout;
            }
            var through = layout.TakeNearHalf(sections);

            var count = layout.Arms.Count;
            var corners = new Corner[count];
            for (var index = 0; index < count; index++)
                corners[index] = Corner.Between(layout.Arms[index], sections[index], layout.Arms[(index + 1) % count], sections[(index + 1) % count]);

            // Each arm ends past the farthest point either of its corners reaches along it.
            for (var index = 0; index < count; index++)
            {
                var before = corners[(index - 1 + count) % count];
                var after = corners[index];
                layout.Arms[index].Length = Math.Max(1.0, Math.Max(before.ReachOnSecond, after.ReachOnFirst)) + ArmExtension;
                layout.Arms[index].Mouth = layout.Arms[index].Length - ArmExtension;
            }
            foreach (var corner in corners)
                corner.Finish();

            layout.BuildCarriageway(sections, corners, roadTexture);
            layout.BuildPavements(sections, corners);
            layout.BuildApproaches(sections, roadTexture);
            layout.BuildIslands(sections);
            layout.BuildLanes(sections);
            layout.BuildRails(sections);
            layout.BuildFootpaths(sections, corners);
            if (through != null)
                layout.BuildThrough(through);
            return layout;
        }

        /// <summary>The part of the main road a junction leaves running through: its profile from one bound to the other, along an arm.</summary>
        private sealed class ThroughPart
        {
            public int Ahead;
            public int Back;
            public double From;
            public double To;
        }

        /// <summary>
        /// On a main road with a median, a junction whose other arms all lie on one side takes only the carriageway on that
        /// side, up to the median, and leaves the median and the far carriageway running through, as junctions on dual
        /// roads are built (left turns would cross the median). Narrows the main arms' sections to that side and returns
        /// what runs through, or null for a junction across the whole road.
        /// </summary>
        private ThroughPart TakeNearHalf(List<OmsiProfileSections> sections)
        {
            var mains = new List<int>();
            var others = new List<int>();
            for (var index = 0; index < Arms.Count; index++)
                (Arms[index].Main ? mains : others).Add(index);
            if (mains.Count != 2 || others.Count == 0 || !Opposite(mains[0], mains[1]))
                return null;
            // The arm the main road runs out along, whose profile is as drawn.
            var ahead = Arms[mains[0]].Mirrored && !Arms[mains[1]].Mirrored ? mains[1] : mains[0];
            var back = ahead == mains[0] ? mains[1] : mains[0];
            var drawn = sections[ahead];
            if (!drawn.HasMedian)
                return null;
            var right = true;
            for (var index = 0; index < others.Count; index++)
            {
                var side = OmsiRoadPlanner.Normalize(Arms[others[index]].HeadingDegrees - Arms[ahead].HeadingDegrees) > 0.0;
                if (index > 0 && side != right)
                    return null;
                right = side;
            }
            foreach (var main in mains)
            {
                var onRight = OmsiRoadPlanner.Normalize(Arms[others[0]].HeadingDegrees - Arms[main].HeadingDegrees) > 0.0;
                if (!sections[main].HasMedian)
                    return null;
                sections[main] = sections[main].NearHalf(onRight);
            }
            var profile = Arms[ahead].Profile;
            return right
                ? new ThroughPart { Ahead = ahead, Back = back, From = profile.LeftEdge, To = drawn.MedianRight }
                : new ThroughPart { Ahead = ahead, Back = back, From = drawn.MedianLeft, To = profile.RightEdge };
        }

        /// <summary>The median and the far carriageway as the road's profile runs, straight through the junction, with their lanes.</summary>
        private void BuildThrough(ThroughPart part)
        {
            var ahead = Arms[part.Ahead];
            var back = Arms[part.Back];
            var clipped = ahead.Profile.Clipped(part.From, part.To);
            var length = ahead.Length + back.Length;
            var start = Point.Along(ahead, -back.Length, 0.0);
            var spline = new OmsiSplineRecord { LocalX = start.X, LocalY = start.Y, HeadingDegrees = ahead.HeadingDegrees, LengthMeters = length };
            foreach (var surface in OmsiSplineSurface.Build(spline, clipped, true))
            {
                var mesh = MeshFor(clipped.Textures[surface.TextureIndex].Path, "through", clipped.Textures[surface.TextureIndex].UsesAlpha);
                var offset = mesh.Positions.Count / 3;
                mesh.Positions.AddRange(surface.Positions);
                mesh.Uvs.AddRange(surface.Uvs);
                foreach (var index in surface.Triangles)
                    mesh.Triangles.Add(offset + index);
            }
            foreach (var lane in clipped.Lanes)
            {
                var against = lane.Direction == 1;
                var from = Point.Along(ahead, against ? ahead.Length : -back.Length, lane.X);
                Paths.Add(new OmsiJunctionPath
                {
                    X = from.X, Y = from.Y, Height = lane.Height, HeadingDegrees = Normalize360(ahead.HeadingDegrees + (against ? 180.0 : 0.0)),
                    RadiusMeters = 0.0, LengthMeters = length, Kind = lane.Kind, Width = lane.Width, Direction = lane.Direction == 2 ? 2 : 0
                });
            }
        }

        /// <summary>
        /// The length of a transition between two cross-sections: four times the largest change of an edge, at least 8 m
        /// and at most 40 m.
        /// </summary>
        public static double TransitionLength(OmsiProfileSections first, OmsiProfileSections second)
        {
            return Math.Max(8.0, Math.Min(40.0, 4.0 * EdgeChange(first, second)));
        }

        /// <summary>
        /// How far the carriageway or pavement edges of two arms facing away from each other lie apart, at most: zero when
        /// one road goes on into the other without a step.
        /// </summary>
        public static double EdgeChange(OmsiProfileSections first, OmsiProfileSections second)
        {
            // Seen along the first arm, the second arm's left and right swap.
            return Math.Max(Math.Max(Math.Abs(first.RoadLeft - second.RoadRight), Math.Abs(first.RoadRight - second.RoadLeft)),
                Math.Max(Math.Abs(first.OuterLeft - second.OuterRight), Math.Abs(first.OuterRight - second.OuterLeft)));
        }

        /// <summary>
        /// A straight piece from the second arm's cross-section to the first's: carriageway, kerbs and pavements narrow or
        /// widen in an S without a kink at either end, each half of the carriageway in its road's surface; lanes and
        /// footpaths lead to the nearest ones on the other side, so a lane that ends merges into its neighbour.
        /// </summary>
        private void BuildTransition(List<OmsiProfileSections> sections, string roadTexture)
        {
            var first = sections[0];
            var second = sections[1];
            var length = TransitionLength(first, second);
            // A crossing piece (ADR 086, step 5): a plain stretch of road with a crossing in its middle, on the arm that asks for it.
            CrossingProblems = new string[Arms.Count];
            crossingPlans = new CrossingPlan[Arms.Count];
            OmsiCrossing asked = null;
            for (var index = 0; index < Arms.Count; index++)
                if (Arms[index].Crossing != null)
                {
                    asked = asked ?? Arms[index].Crossing;
                    if (index != 0)
                        Arms[index].Crossing = null;
                }
            if (asked != null)
            {
                Arms[0].Crossing = asked;
                string problem = null;
                if (EdgeChange(first, second) > 0.01)
                    problem = "A crossing goes only over a plain stretch of road, not over a change of cross-section.";
                else if (PavementLane(0, sections, true) == null || PavementLane(0, sections, false) == null)
                    problem = "The road needs a pavement on both sides for a crossing.";
                else if (Arms[0].Profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane))
                    problem = "A crossing cannot be laid over rails yet.";
                if (problem != null)
                {
                    CrossingProblems[0] = problem;
                    Arms[0].Crossing = null;
                    asked = null;
                }
                else
                {
                    var width = OmsiCrossing.ClampWidth(asked.WidthMeters);
                    crossingPlans[0] = new CrossingPlan { Centre = 0.0, Width = width };
                    length = Math.Max(length, width + 2.0 * ArmExtension + 4.0);
                }
            }
            Arms[0].Length = length / 2.0;
            Arms[1].Length = length / 2.0;
            Arms[0].Mouth = Math.Max(0.0, Arms[0].Length - ArmExtension);
            Arms[1].Mouth = Math.Max(0.0, Arms[1].Length - ArmExtension);
            // Along the first arm, from the second arm's end (share 0) to the first's (share 1); right is the first arm's right. A
            // crossing needs finer steps for the ramps of its lowered kerb.
            var steps = crossingPlans[0] != null ? 2 * (int)Math.Ceiling(length / 0.5) : 16;
            var roadLeft = new List<Point>();
            var roadRight = new List<Point>();
            var outerLeft = new List<Point>();
            var outerRight = new List<Point>();
            var roadHeights = new List<double>();
            var pavementHeights = new List<double>();
            // The height of the pavement at the kerb: lowered at a crossing, so the pavement slopes up from the kerb to its outer edge.
            var kerbHeights = new List<double>();
            for (var step = 0; step <= steps; step++)
            {
                var share = (double)step / steps;
                var ease = share * share * (3.0 - 2.0 * share);
                var along = -length / 2.0 + length * share;
                roadLeft.Add(Point.Along(Arms[0], along, -Lerp(second.RoadRight, first.RoadLeft, ease)));
                roadRight.Add(Point.Along(Arms[0], along, Lerp(second.RoadLeft, first.RoadRight, ease)));
                outerLeft.Add(Point.Along(Arms[0], along, -Lerp(second.OuterRight, first.OuterLeft, ease)));
                outerRight.Add(Point.Along(Arms[0], along, Lerp(second.OuterLeft, first.OuterRight, ease)));
                roadHeights.Add(Lerp(second.RoadHeight, first.RoadHeight, ease));
                pavementHeights.Add(Lerp(second.PavementHeight, first.PavementHeight, ease));
                kerbHeights.Add(crossingPlans[0] == null
                    ? pavementHeights[step]
                    : Lerp(pavementHeights[step], roadHeights[step] + KerbLipMeters, LoweredKerb(Math.Abs(along), crossingPlans[0].Width / 2.0)));
            }

            // The carriageway: each half in its own road's surface, or one piece when both are alike.
            if (SameSurface(first, Arms[0], second, Arms[1]))
                Surface(Outline(roadLeft, roadRight, 0, steps), 0, first, roadTexture);
            else
            {
                Surface(Outline(roadLeft, roadRight, 0, steps / 2), 1, second, roadTexture);
                Surface(Outline(roadLeft, roadRight, steps / 2, steps), 0, first, roadTexture);
            }

            // Pavements and kerbs on both sides, in the textures of the arm that has pavements.
            var section = first.HasPavements ? first : second;
            var profile = (first.HasPavements ? Arms[0] : Arms[1]).Profile;
            if (section.HasPavements)
            {
                var pavement = MeshFor(profile.Textures[section.PavementTexture].Path, "pavement");
                var kerb = section.KerbTexture >= 0 ? MeshFor(profile.Textures[section.KerbTexture].Path, "kerb") : null;
                Strip(pavement, kerb, section, roadLeft, outerLeft, roadHeights, pavementHeights, kerbHeights);
                Strip(pavement, kerb, section, roadRight, outerRight, roadHeights, pavementHeights, kerbHeights);
            }

            // Lanes and footpaths both ways, each to the nearest on the other side, and every one on the other side reached. With
            // a crossing each lane is a way through of its own, so the signals tool can bind it to a light: vehicles then stop at
            // its start, the end of the piece, before the crossing.
            Connect(0, 1, 0, crossingPlans[0] != null);
            Connect(1, 0, 0, crossingPlans[0] != null);
            if (crossingPlans[0] == null)
            {
                Connect(0, 1, 1, false);
                return;
            }
            // With a crossing the footpaths run straight on, cut in the middle where the crossing's path joins them.
            var plan = crossingPlans[0];
            foreach (var lane in Arms[0].Profile.Lanes.FindAll(each => each.Kind == 1 && Within(each, first, true)))
            {
                AddStraight(Arms[0], length / 2.0, 0.0, lane, 2);
                AddStraight(Arms[0], 0.0, -length / 2.0, lane, 2);
            }
            var right = PavementLane(0, sections, true);
            var left = PavementLane(0, sections, false);
            var start = Point.Along(Arms[0], 0.0, right.X);
            var end = Point.Along(Arms[0], 0.0, left.X);
            var across = end.Minus(start);
            Paths.Add(new OmsiJunctionPath
            {
                X = start.X, Y = start.Y, Height = first.RoadHeight + KerbLipMeters, HeadingDegrees = Normalize360(Math.Atan2(across.X, across.Y) * 180.0 / Math.PI),
                RadiusMeters = 0.0, LengthMeters = start.DistanceTo(end), Kind = 1, Width = plan.Width, Direction = 2,
                WayThrough = OmsiCrossing.WayKey(0), StartsWay = true
            });
            CrossingWays.Add(OmsiCrossing.WayKey(0));
            AddCrosswalkBars(Arms[0], first, 0.0, plan.Width);
        }

        private static List<Point> Outline(List<Point> left, List<Point> right, int from, int to)
        {
            var ring = new List<Point>();
            for (var index = from; index <= to; index++)
                ring.Add(left[index]);
            for (var index = to; index >= from; index--)
                ring.Add(right[index]);
            return ring;
        }

        /// <summary>
        /// How far a kerb is lowered at a distance from the middle of a crossing: wholly (1) over the crossing's half width, then
        /// back to its full height (0) over <see cref="KerbRampMeters"/>, smoothly.
        /// </summary>
        private static double LoweredKerb(double distanceFromMiddle, double halfWidth)
        {
            if (distanceFromMiddle <= halfWidth)
                return 1.0;
            if (distanceFromMiddle >= halfWidth + KerbRampMeters)
                return 0.0;
            var share = (distanceFromMiddle - halfWidth) / KerbRampMeters;
            return 1.0 - share * share * (3.0 - 2.0 * share);
        }

        /// <summary>
        /// A pavement band between a kerb line and an outer edge, with its kerb face, along a transition. The edge at the kerb
        /// may lie lower than the outer edge (a lowered kerb): <paramref name="kerbHeights"/>, else the pavement's height.
        /// </summary>
        private static void Strip(OmsiGeneratedMesh pavement, OmsiGeneratedMesh kerb, OmsiProfileSections section, List<Point> inner, List<Point> outer,
            List<double> roadHeights, List<double> pavementHeights, List<double> kerbHeights = null)
        {
            kerbHeights = kerbHeights ?? pavementHeights;
            var along = 0.0;
            for (var point = 0; point < inner.Count; point++)
            {
                if (point > 0)
                    along += inner[point].DistanceTo(inner[point - 1]);
                // Where a side has no pavement the band has no width; such triangles are left out when added.
                var start = pavement.Positions.Count / 3;
                Add(pavement, outer[point], pavementHeights[point], section.PavementU1, along * section.PavementVPerMeter);
                Add(pavement, inner[point], kerbHeights[point], section.PavementU0, along * section.PavementVPerMeter);
                if (point > 0)
                {
                    AddUpward(pavement, start - 2, start - 1, start);
                    AddUpward(pavement, start - 1, start + 1, start);
                }
                if (kerb != null)
                {
                    var kerbStart = kerb.Positions.Count / 3;
                    Add(kerb, inner[point], kerbHeights[point], section.KerbU0, along * section.KerbVPerMeter);
                    Add(kerb, inner[point], roadHeights[point], section.KerbU1, along * section.KerbVPerMeter);
                    if (point > 0)
                    {
                        var towards = inner[point].Minus(outer[point]);
                        AddFacing(kerb, kerbStart - 2, kerbStart - 1, kerbStart, towards);
                        AddFacing(kerb, kerbStart - 1, kerbStart + 1, kerbStart, towards);
                    }
                }
            }
        }

        /// <summary>
        /// Paths of one kind from the arm <paramref name="from"/> through to <paramref name="to"/>: vehicle lanes (kind 0)
        /// one way, from each lane in to the nearest lane out and into every lane out from the nearest lane in; footpaths
        /// (kind 1) once, walked both ways.
        /// </summary>
        /// <param name="asWays">
        /// True to make each connection a way through (<see cref="WaysThrough"/>, its first arc starting the way), as the
        /// lanes of a crossing piece are; the paths themselves stay the same.
        /// </param>
        private void Connect(int fromArm, int toArm, int kind, bool asWays)
        {
            var from = Arms[fromArm];
            var to = Arms[toArm];
            // Lanes in on the first arm and out on the second, side by side across the second arm.
            var incoming = from.Profile.Lanes.FindAll(lane => lane.Kind == kind && (kind == 1 || lane.Direction != 0));
            var outgoing = to.Profile.Lanes.FindAll(lane => lane.Kind == kind && (kind == 1 || lane.Direction != 1));
            if (incoming.Count == 0 || outgoing.Count == 0)
                return;
            var pairs = new List<KeyValuePair<OmsiSplineLane, OmsiSplineLane>>();
            foreach (var lane in incoming)
                pairs.Add(new KeyValuePair<OmsiSplineLane, OmsiSplineLane>(lane, Nearest(outgoing, -lane.X)));
            foreach (var lane in outgoing)
                if (!pairs.Exists(pair => pair.Value == lane))
                    pairs.Add(new KeyValuePair<OmsiSplineLane, OmsiSplineLane>(Nearest(incoming, -lane.X), lane));
            foreach (var pair in pairs)
            {
                var first = Paths.Count;
                AddArcs(Point.Along(from, from.Length, pair.Key.X), from.HeadingDegrees + 180.0, Point.Along(to, to.Length, pair.Value.X), to.HeadingDegrees,
                    pair.Key.Height, kind, pair.Key.Width, kind == 1 ? 2 : 0, 0);
                if (!asWays || Paths.Count == first)
                    continue;
                var key = OmsiLaneConnections.Key(fromArm, from.Profile.Lanes.IndexOf(pair.Key), toArm, to.Profile.Lanes.IndexOf(pair.Value));
                for (var index = first; index < Paths.Count; index++)
                    Paths[index].WayThrough = key;
                Paths[first].StartsWay = true;
                WaysThrough.Add(key);
            }
        }

        private static OmsiSplineLane Nearest(List<OmsiSplineLane> lanes, double x)
        {
            var best = lanes[0];
            foreach (var lane in lanes)
                if (Math.Abs(lane.X - x) < Math.Abs(best.X - x))
                    best = lane;
            return best;
        }

        private static double Lerp(double from, double to, double share)
        {
            return from + (to - from) * share;
        }

        private void BuildCarriageway(List<OmsiProfileSections> sections, Corner[] corners, string roadTexture)
        {
            var ring = new List<Point>();
            for (var index = 0; index < Arms.Count; index++)
            {
                var arm = Arms[index];
                ring.Add(Point.Along(arm, arm.Length, -sections[index].RoadLeft));
                ring.Add(Point.Along(arm, arm.Length, sections[index].RoadRight));
                foreach (var point in corners[index].Kerb)
                    ring.Add(point);
            }
            CarriagewayOutline = ring.ConvertAll(point => new[] { point.X, point.Y });
            var kerbs = new List<IReadOnlyList<double[]>>();
            foreach (var corner in corners)
                kerbs.Add(corner.Kerb.ConvertAll(point => new[] { point.X, point.Y }));
            CornerKerbs = kerbs;
            // The main road's surface runs across; an arm of another surface keeps its own beyond the main road's kerb on its side.
            var main = MainArm();
            var across = Point.Along(Arms[main], 0.0, 1.0);
            var rest = ring;
            var regions = new List<KeyValuePair<int, List<Point>>>();
            for (var index = 0; index < Arms.Count; index++)
            {
                if (index == main || Opposite(index, main) || SameSurface(sections[index], Arms[index], sections[main], Arms[main]))
                    continue;
                var outward = Point.Along(Arms[index], 1.0, 0.0);
                var side = Math.Sign(outward.X * across.X + outward.Y * across.Y);
                if (side == 0)
                    continue;
                var kerb = side > 0 ? sections[main].RoadRight : sections[main].RoadLeft;
                Func<Point, double> beyond = point => side * (point.X * across.X + point.Y * across.Y) - kerb;
                var own = Clip(rest, beyond);
                rest = Clip(rest, point => -beyond(point));
                if (own.Count >= 3)
                    regions.Add(new KeyValuePair<int, List<Point>>(index, own));
            }
            regions.Insert(0, new KeyValuePair<int, List<Point>>(main, rest));
            foreach (var region in regions)
                Surface(region.Value, region.Key, sections[region.Key], roadTexture);
        }

        /// <summary>The arm whose road goes straight through: one marked main, else one with an arm opposite, else the first.</summary>
        private int MainArm()
        {
            var marked = Arms.FindIndex(arm => arm.Main);
            if (marked >= 0)
                return marked;
            for (var index = 0; index < Arms.Count; index++)
                if (Arms.Exists(other => Opposite(Arms.IndexOf(other), index)))
                    return index;
            return 0;
        }

        private bool Opposite(int first, int second)
        {
            return first != second && Math.Abs(OmsiRoadPlanner.Normalize(Arms[first].HeadingDegrees - Arms[second].HeadingDegrees - 180.0)) < 15.0;
        }

        private static bool SameSurface(OmsiProfileSections first, OmsiJunctionArm firstArm, OmsiProfileSections second, OmsiJunctionArm secondArm)
        {
            return string.Equals(firstArm.Profile.Textures[first.RoadTexture].Path, secondArm.Profile.Textures[second.RoadTexture].Path, StringComparison.OrdinalIgnoreCase) &&
                   Math.Abs(first.RoadMetersPerU - second.RoadMetersPerU) < 1e-6 && Math.Abs(first.RoadHeight - second.RoadHeight) < 1e-6;
        }

        /// <summary>
        /// Lays a part of the carriageway with an arm's surface: its texture, or plain asphalt in place of an asphalt with
        /// markings, at its road height, across and along that arm as its profile lays it, so features such as gutters
        /// meet its kerbs.
        /// </summary>
        private void Surface(List<Point> ring, int arm, OmsiProfileSections section, string roadTexture)
        {
            var own = Arms[arm].Profile.Textures[section.RoadTexture].Path;
            var plain = roadTexture != null && System.IO.Path.GetFileName(own).IndexOf("asph", StringComparison.OrdinalIgnoreCase) >= 0;
            var file = plain ? roadTexture : own;
            // Plain asphalt repeats 8 m across and 15 m along, as road profiles lay it; the profile's own texture as it does.
            var metersPerU = plain ? 8.0 : section.RoadMetersPerU;
            var vPerMeter = plain ? 1.0 / 15.0 : section.RoadVPerMeter;
            var uOffset = plain ? 0.0 : section.RoadU - section.RoadUAtX / metersPerU;
            var across = Point.Along(Arms[arm], 0.0, 1.0);
            var mesh = MeshFor(file, "road");
            var offset = mesh.Positions.Count / 3;
            foreach (var point in ring)
            {
                mesh.Positions.Add(point.X);
                mesh.Positions.Add(section.RoadHeight);
                mesh.Positions.Add(point.Y);
                // Across and along that arm: its right and its heading.
                var right = point.X * across.X + point.Y * across.Y;
                var ahead = point.Y * across.X - point.X * across.Y;
                mesh.Uvs.Add(uOffset + right / metersPerU);
                mesh.Uvs.Add(ahead * vPerMeter);
            }
            foreach (var triangle in Triangulate(ring))
                AddUpward(mesh, offset + triangle[0], offset + triangle[1], offset + triangle[2]);
        }

        /// <summary>The part of a polygon where <paramref name="inside"/> is zero or more (Sutherland-Hodgman against one line).</summary>
        private static List<Point> Clip(List<Point> ring, Func<Point, double> inside)
        {
            var result = new List<Point>();
            for (var index = 0; index < ring.Count; index++)
            {
                var current = ring[index];
                var next = ring[(index + 1) % ring.Count];
                var a = inside(current);
                var b = inside(next);
                if (a >= 0)
                    result.Add(current);
                if (a >= 0 != b >= 0)
                {
                    var t = a / (a - b);
                    result.Add(new Point(current.X + (next.X - current.X) * t, current.Y + (next.Y - current.Y) * t));
                }
            }
            return result;
        }

        /// <summary>
        /// Pavements round each corner, with a kerb face onto the carriageway. Along the straight part of each arm the
        /// pavement is its road's, so whatever its texture shows, such as a cycle path, runs on straight up to the corner;
        /// the rounded part takes the pavement of the side road, a plain one where a main road meets it, else the first
        /// arm's with a pavement. Heights run from one arm's to the other's, so each end meets its road.
        /// </summary>
        private void BuildPavements(List<OmsiProfileSections> sections, Corner[] corners)
        {
            for (var index = 0; index < corners.Length; index++)
            {
                var corner = corners[index];
                var next = (index + 1) % corners.Length;
                var first = sections[index];
                var second = sections[next];
                if (!first.HasPavements && !second.HasPavements || corner.Outer.Count != corner.Kerb.Count)
                    continue;
                // No pavement on either side, as along a median that runs through: no band and no kerb.
                if (first.OuterRight - first.RoadRight < 0.05 && second.OuterLeft - second.RoadLeft < 0.05)
                    continue;
                var round = Arms[index].Main != Arms[next].Main
                    ? (Arms[index].Main ? next : index)
                    : (first.HasPavements ? index : next);
                if (!sections[round].HasPavements)
                    round = round == index ? next : index;

                var full = new List<Point>();
                var outer = new List<Point>();
                full.Add(Point.Along(Arms[index], Arms[index].Length, first.RoadRight));
                full.AddRange(corner.Kerb);
                full.Add(Point.Along(Arms[next], Arms[next].Length, -second.RoadLeft));
                outer.Add(Point.Along(Arms[index], Arms[index].Length, first.OuterRight));
                outer.AddRange(corner.Outer);
                outer.Add(Point.Along(Arms[next], Arms[next].Length, -second.OuterLeft));

                var distances = new double[full.Count];
                for (var point = 1; point < full.Count; point++)
                    distances[point] = distances[point - 1] + full[point].DistanceTo(full[point - 1]);
                var total = distances[full.Count - 1];
                for (var segment = 0; segment + 1 < full.Count; segment++)
                {
                    // The straight part next to each arm is that arm's; the rest is the rounded part's.
                    var owner = segment == 0 ? index : segment == full.Count - 2 ? next : round;
                    if (!sections[owner].HasPavements)
                        owner = round;
                    var section = sections[owner];
                    var profile = Arms[owner].Profile;
                    var pavement = MeshFor(profile.Textures[section.PavementTexture].Path, "pavement");
                    var kerb = section.KerbTexture >= 0 ? MeshFor(profile.Textures[section.KerbTexture].Path, "kerb") : null;
                    var start = pavement.Positions.Count / 3;
                    var kerbStart = kerb != null ? kerb.Positions.Count / 3 : 0;
                    foreach (var point in new[] { segment, segment + 1 })
                    {
                        var share = total > 1e-9 ? distances[point] / total : 0.0;
                        var pavementHeight = first.PavementHeight + (second.PavementHeight - first.PavementHeight) * share;
                        var roadHeight = first.RoadHeight + (second.RoadHeight - first.RoadHeight) * share;
                        Add(pavement, outer[point], pavementHeight, section.PavementU1, distances[point] * section.PavementVPerMeter);
                        Add(pavement, full[point], pavementHeight, section.PavementU0, distances[point] * section.PavementVPerMeter);
                        if (kerb != null)
                        {
                            Add(kerb, full[point], pavementHeight, section.KerbU0, distances[point] * section.KerbVPerMeter);
                            Add(kerb, full[point], roadHeight, section.KerbU1, distances[point] * section.KerbVPerMeter);
                        }
                    }
                    AddUpward(pavement, start, start + 1, start + 2);
                    AddUpward(pavement, start + 1, start + 3, start + 2);
                    if (kerb != null)
                    {
                        // The kerb face looks onto the carriageway, away from the pavement.
                        var towards = full[segment].Minus(outer[segment]);
                        AddFacing(kerb, kerbStart, kerbStart + 1, kerbStart + 2, towards);
                        AddFacing(kerb, kerbStart + 1, kerbStart + 3, kerbStart + 2, towards);
                    }
                }
            }
        }

        /// <summary>A left-turn lane as laid out on an arm: where it lies across and along the arm, and the lane it leaves.</summary>
        private sealed class TurnLanePlan
        {
            /// <summary>True when the lane lies on the left of the median, seen out along the arm.</summary>
            public bool OnLeft;

            public double Width;

            /// <summary>The middle of the lane, metres right of the arm.</summary>
            public double X;

            public double Mouth;
            public double Storage;
            public double Taper;

            /// <summary>Where traffic starts over into the lane, metres out along the arm: the outer end of the taper.</summary>
            public double Branch => Mouth + Storage + Taper;

            /// <summary>The lane leading in next to the median, which traffic leaves for the turn lane.</summary>
            public OmsiSplineLane Inner;

            /// <summary>The turn lane as a lane leading in, by the place after the profile's own lanes.</summary>
            public OmsiSplineLane Lane;

            public int LaneIndex;
        }

        /// <summary>Marking strips of the approach's carriageways this near the median edge make way for the turn lane's line.</summary>
        private const double ApproachLineMeters = 0.6;

        /// <summary>The taper's kerb is sampled this many times along it.</summary>
        private const int TaperSteps = 16;

        /// <summary>
        /// Plans the left-turn lane asked for on an arm, or gives the reason it cannot be laid out: it needs a raised median
        /// at least <see cref="OmsiTurnLane.NarrowestLane"/> plus <see cref="OmsiTurnLane.NarrowestIsland"/> wide, not
        /// running through, with lanes leading in on one side of it and no track.
        /// </summary>
        private TurnLanePlan PlanTurnLane(int index, OmsiProfileSections section, out string problem)
        {
            problem = null;
            var arm = Arms[index];
            var asked = arm.TurnLane;
            if (asked == null)
                return null;
            if (!section.HasMedian)
            {
                problem = "Arm " + (index + 1) + " has no median here to take a left-turn lane out of.";
                return null;
            }
            if (arm.Profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane))
            {
                problem = "Arm " + (index + 1) + " has tracks; left-turn lanes beside them are not made yet.";
                return null;
            }
            var width = section.MedianRight - section.MedianLeft;
            var laneWidth = Math.Min(OmsiTurnLane.WidestLane, width - OmsiTurnLane.NarrowestIsland);
            if (laneWidth < OmsiTurnLane.NarrowestLane - 1e-6)
            {
                problem = "The median of arm " + (index + 1) + " is " + width.ToString("0.0#", CultureInfo.InvariantCulture) + " m wide; a left-turn lane needs " +
                          (OmsiTurnLane.NarrowestLane + OmsiTurnLane.NarrowestIsland).ToString("0.0#", CultureInfo.InvariantCulture) + " m.";
                return null;
            }
            var inbound = arm.Profile.Lanes.FindAll(lane => LeadsIn(lane, section));
            var left = inbound.FindAll(lane => lane.X < section.MedianLeft);
            var right = inbound.FindAll(lane => lane.X > section.MedianRight);
            if (left.Count > 0 == right.Count > 0)
            {
                problem = "Arm " + (index + 1) + " has no lanes leading in on one side of its median only.";
                return null;
            }
            var onLeft = left.Count > 0;
            OmsiSplineLane inner = null;
            foreach (var lane in onLeft ? left : right)
                if (inner == null || (onLeft ? lane.X > inner.X : lane.X < inner.X))
                    inner = lane;
            var x = onLeft ? section.MedianLeft + laneWidth / 2.0 : section.MedianRight - laneWidth / 2.0;
            return new TurnLanePlan
            {
                OnLeft = onLeft, Width = laneWidth, X = x, Mouth = arm.Mouth, Storage = OmsiTurnLane.Clamp(asked.StorageMeters),
                Taper = OmsiTurnLane.Clamp(asked.TaperMeters), Inner = inner, LaneIndex = arm.Profile.Lanes.Count,
                Lane = new OmsiSplineLane { Kind = 0, X = x, Height = inner.Height, Width = laneWidth, Direction = inner.Direction }
            };
        }

        /// <summary>
        /// Arms with a left-turn lane (ADR 051, stage 2) reach on beyond their mouth by its storage and taper. On that
        /// approach both carriageways run on as the road lays them, pavements, kerbs and markings included, but for the
        /// markings at the median's edge on the side of the turn lane, where its own line goes; the median between them is
        /// carriageway under the island <see cref="BuildIslands"/> lays, and the turn lane gets its line and arrows.
        /// </summary>
        private void BuildApproaches(List<OmsiProfileSections> sections, string roadTexture)
        {
            bases = new double[Arms.Count];
            turnLanes = new TurnLanePlan[Arms.Count];
            TurnLaneProblems = new string[Arms.Count];
            CrossingProblems = new string[Arms.Count];
            crossingPlans = new CrossingPlan[Arms.Count];
            for (var index = 0; index < Arms.Count; index++)
            {
                var arm = Arms[index];
                var section = sections[index];
                bases[index] = arm.Length;
                var plan = PlanTurnLane(index, section, out var problem);
                TurnLaneProblems[index] = problem;
                if (plan == null)
                {
                    // Only turn lanes laid out are kept with the junction.
                    arm.TurnLane = null;
                    PlanCrossing(index, sections);
                    continue;
                }
                if (arm.Crossing != null)
                {
                    CrossingProblems[index] = "Arm " + (index + 1) + " has a left-turn lane, which a crossing cannot be combined with yet.";
                    arm.Crossing = null;
                }
                turnLanes[index] = plan;
                var from = arm.Length;
                arm.Length = plan.Branch + ArmExtension;
                var profile = arm.Profile;
                // Each carriageway up to the median, without its kerb; on the turn lane's side its edge markings end where the taper does.
                var near = profile.Clipped(plan.OnLeft ? profile.LeftEdge : section.MedianRight + 0.005, plan.OnLeft ? section.MedianLeft - 0.005 : profile.RightEdge);
                var far = profile.Clipped(plan.OnLeft ? section.MedianRight + 0.005 : profile.LeftEdge, plan.OnLeft ? profile.RightEdge : section.MedianLeft - 0.005);
                var edge = plan.OnLeft ? section.MedianLeft : section.MedianRight;
                var cleared = new OmsiSplineProfile();
                cleared.Textures.AddRange(near.Textures);
                foreach (var strip in near.Strips)
                {
                    var marking = System.IO.Path.GetFileName(near.Textures[strip.TextureIndex].Path).StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase);
                    if (!marking || strip.Points.TrueForAll(point => Math.Abs(point.X - edge) > ApproachLineMeters))
                        cleared.Strips.Add(strip);
                }
                AddStraightProfile(arm, cleared, from, plan.Branch, "approach");
                AddStraightProfile(arm, near, plan.Branch, arm.Length, "approach");
                AddStraightProfile(arm, far, from, arm.Length, "approach");
                var ring = new List<Point>
                {
                    Point.Along(arm, from, section.MedianLeft - 0.005), Point.Along(arm, arm.Length, section.MedianLeft - 0.005),
                    Point.Along(arm, arm.Length, section.MedianRight + 0.005), Point.Along(arm, from, section.MedianRight + 0.005)
                };
                Surface(ring, index, section, roadTexture);
                AddTurnLaneMarkings(arm, section, plan);
            }
        }

        /// <summary>
        /// Lays out the crossing an arm asks for, or drops it with a problem: the arm reaches out past the corner by the
        /// crossing's distance and half its width (and the usual extension), carrying its own cross-section there, and the
        /// vehicle lanes run straight on to where the corner starts. It needs pavements on both sides of the arm that join
        /// the footpaths round both of its corners, and no median island.
        /// </summary>
        private void PlanCrossing(int index, List<OmsiProfileSections> sections)
        {
            var arm = Arms[index];
            var asked = arm.Crossing;
            if (asked == null)
                return;
            string problem = null;
            if (arm.Profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane))
                problem = "Arm " + (index + 1) + " carries rails, which a crossing cannot be laid over yet.";
            else if (IslandOf(arm, sections[index]) != null)
                problem = "Arm " + (index + 1) + " has a median island, which a crossing cannot be laid over yet.";
            else if (!HasFootpathCorner(index, sections) || !HasFootpathCorner((index - 1 + Arms.Count) % Arms.Count, sections))
                problem = "Arm " + (index + 1) + " needs a pavement on both sides, joined round both corners, for a crossing.";
            if (problem != null)
            {
                CrossingProblems[index] = problem;
                arm.Crossing = null;
                return;
            }
            var from = arm.Length;
            var centre = from + OmsiCrossing.ClampDistance(asked.DistanceMeters);
            var width = OmsiCrossing.ClampWidth(asked.WidthMeters);
            crossingPlans[index] = new CrossingPlan { Centre = centre, Width = width };
            arm.Length = centre + width / 2.0 + ArmExtension;
            arm.StopLineAlong = centre + width / 2.0 + StopLineGap;
            AddStraightProfile(arm, arm.Profile, from, arm.Length, "approach");
            AddCrosswalkBars(arm, sections[index], centre, width);
        }

        /// <summary>
        /// The bars of a zebra crossing (sign 293) over the carriageway of an arm: bars 0.5 m wide and 0.5 m apart, running
        /// along the arm for the crossing's width, from edge to edge of the carriageway and centred on it.
        /// </summary>
        private void AddCrosswalkBars(OmsiJunctionArm arm, OmsiProfileSections section, double centre, double width)
        {
            const double barWidth = 0.5;
            const double barGap = 0.5;
            var mesh = new OmsiGeneratedMesh { Texture = OmsiJunctionMarkings.WhiteTexture, IsMarking = true };
            var height = section.RoadHeight + OmsiJunctionMarkings.Lift;
            var span = section.RoadLeft + section.RoadRight;
            var count = (int)Math.Floor((span + barGap) / (barWidth + barGap));
            if (count < 1)
                return;
            var first = -section.RoadLeft + (span - (count * barWidth + (count - 1) * barGap)) / 2.0;
            for (var bar = 0; bar < count; bar++)
            {
                var left = first + bar * (barWidth + barGap);
                var at = mesh.Positions.Count / 3;
                Add(mesh, Point.Along(arm, centre - width / 2.0, left), height, 0.0, 0.0);
                Add(mesh, Point.Along(arm, centre - width / 2.0, left + barWidth), height, 1.0, 0.0);
                Add(mesh, Point.Along(arm, centre + width / 2.0, left), height, 0.0, 0.0);
                Add(mesh, Point.Along(arm, centre + width / 2.0, left + barWidth), height, 1.0, 0.0);
                AddUpward(mesh, at, at + 1, at + 2);
                AddUpward(mesh, at + 1, at + 3, at + 2);
            }
            Meshes.Add(mesh);
        }

        /// <summary>A profile laid straight along an arm from one distance out to another, upright strips included, as a part of the junction.</summary>
        private void AddStraightProfile(OmsiJunctionArm arm, OmsiSplineProfile profile, double from, double to, string part)
        {
            if (to - from < 0.01)
                return;
            var origin = Point.Along(arm, from, 0.0);
            var spline = new OmsiSplineRecord { LocalX = origin.X, LocalY = origin.Y, HeadingDegrees = arm.HeadingDegrees, LengthMeters = to - from };
            foreach (var surface in OmsiSplineSurface.Build(spline, profile, true))
            {
                var mesh = MeshFor(profile.Textures[surface.TextureIndex].Path, part, profile.Textures[surface.TextureIndex].UsesAlpha);
                var offset = mesh.Positions.Count / 3;
                mesh.Positions.AddRange(surface.Positions);
                mesh.Uvs.AddRange(surface.Uvs);
                foreach (var vertex in surface.Triangles)
                    mesh.Triangles.Add(offset + vertex);
            }
        }

        /// <summary>
        /// The line between the lane next to the median and the turn lane, a lane boundary beside the storage and a broken
        /// broad line along the taper, as German turn lanes are marked, and left arrows in the turn lane: one behind its
        /// stop line, another further back on a long storage.
        /// </summary>
        private void AddTurnLaneMarkings(OmsiJunctionArm arm, OmsiProfileSections section, TurnLanePlan plan)
        {
            const double boundaryWidth = 0.12;
            const double broadWidth = 0.25;
            const double broadStroke = 3.0;
            const double broadGap = 1.5;
            var mesh = new OmsiGeneratedMesh { Texture = OmsiJunctionMarkings.WhiteTexture, IsMarking = true };
            var height = section.RoadHeight + OmsiJunctionMarkings.Lift;
            // Beside the turn lane, so the line lies on the carriageway the lane leaves.
            var line = plan.OnLeft ? section.MedianLeft : section.MedianRight;
            void Dash(double from, double to, double width)
            {
                var first = mesh.Positions.Count / 3;
                Add(mesh, Point.Along(arm, from, line - width / 2.0), height, 0.0, 0.0);
                Add(mesh, Point.Along(arm, from, line + width / 2.0), height, 1.0, 0.0);
                Add(mesh, Point.Along(arm, to, line - width / 2.0), height, 0.0, 0.0);
                Add(mesh, Point.Along(arm, to, line + width / 2.0), height, 1.0, 0.0);
                AddUpward(mesh, first, first + 1, first + 2);
                AddUpward(mesh, first + 1, first + 3, first + 2);
            }
            var storageEnd = plan.Mouth + plan.Storage;
            Dash(plan.Mouth, storageEnd, boundaryWidth);
            for (var start = storageEnd + broadGap; start < plan.Branch - 0.5; start += broadStroke + broadGap)
                Dash(start, Math.Min(start + broadStroke, plan.Branch), broadWidth);
            // Arrows pointing into the junction, their tails out along the arm.
            var inward = Point.Along(arm, -1.0, 0.0);
            var direction = new[] { inward.X, inward.Y };
            var ends = new List<double> { plan.Mouth + 1.0 };
            if (plan.Storage >= OmsiJunctionMarkings.ArrowLength * 4.0)
                ends.Add(storageEnd - OmsiJunctionMarkings.ArrowLength - 1.0);
            foreach (var near in ends)
            {
                var tail = Point.Along(arm, near + OmsiJunctionMarkings.ArrowLength, plan.X);
                OmsiJunctionMarkings.AddArrow(mesh, new[] { tail.X, tail.Y }, direction, height, OmsiMarkingArrowKind.Left);
            }
            Meshes.Add(mesh);
        }

        /// <summary>What a raised median is made of, for an island: its part of the profile, its top, its kerb and where its surfaces change.</summary>
        private sealed class IslandSurface
        {
            public OmsiSplineProfile Median;
            public OmsiProfileStrip MiddleTop;
            public double Left;
            public double Right;

            /// <summary>Distances in from either kerb where the median's surfaces change, from 0 to half its width, sorted.</summary>
            public List<double> Insets;

            public OmsiGeneratedMesh Kerb;
            public double KerbTop;
            public double KerbBottom;
            public double KerbVPerMeter;
            public double EdgeHeight;
            public double RoadHeight;
        }

        /// <summary>The median of an arm as an island is built from it; null without a raised median, or with a track in it.</summary>
        private IslandSurface IslandOf(OmsiJunctionArm arm, OmsiProfileSections section)
        {
            if (!section.HasMedian || arm.Profile.Lanes.Exists(lane => lane.Kind == OmsiSplineCategories.RailLane &&
                                                                       lane.X > section.MedianLeft && lane.X < section.MedianRight))
                return null;
            var island = new IslandSurface
            {
                Median = arm.Profile.Clipped(section.MedianLeft, section.MedianRight), Left = section.MedianLeft, Right = section.MedianRight,
                RoadHeight = section.RoadHeight
            };
            var middle = (island.Left + island.Right) / 2.0;
            island.MiddleTop = TopAcross(island.Median, middle);
            if (island.MiddleTop == null || TopAt(island.MiddleTop, middle).Height <= section.RoadHeight + 0.03)
                return null;
            island.Insets = new List<double> { 0.0, (island.Right - island.Left) / 2.0 };
            foreach (var strip in island.Median.Strips)
                foreach (var point in strip.Points)
                    foreach (var inset in new[] { point.X - island.Left, island.Right - point.X })
                        if (inset > 0.005 && inset < (island.Right - island.Left) / 2.0 - 0.005)
                            island.Insets.Add(inset);
            island.Insets.Sort();
            island.EdgeHeight = TopAt(TopAcross(island.Median, island.Left + 0.005) ?? island.MiddleTop, island.Left).Height;
            // Its kerb, in the median's kerb texture, else the road's.
            var kerbStrip = island.Median.Strips.Find(strip => Math.Abs(strip.Points[1].X - strip.Points[0].X) < OmsiSplineSurface.MinimumWidth &&
                                                               Math.Abs(strip.Points[1].Height - strip.Points[0].Height) >= OmsiSplineSurface.MinimumWidth);
            if (kerbStrip != null)
            {
                var upper = kerbStrip.Points[0].Height >= kerbStrip.Points[1].Height ? kerbStrip.Points[0] : kerbStrip.Points[1];
                var lower = kerbStrip.Points[0].Height >= kerbStrip.Points[1].Height ? kerbStrip.Points[1] : kerbStrip.Points[0];
                island.Kerb = MeshFor(island.Median.Textures[kerbStrip.TextureIndex].Path, "island kerb");
                island.KerbTop = upper.U;
                island.KerbBottom = lower.U;
                island.KerbVPerMeter = upper.VPerMeter;
            }
            else if (section.KerbTexture >= 0)
            {
                island.Kerb = MeshFor(arm.Profile.Textures[section.KerbTexture].Path, "island kerb");
                island.KerbTop = section.KerbU0;
                island.KerbBottom = section.KerbU1;
                island.KerbVPerMeter = section.KerbVPerMeter;
            }
            return island;
        }

        /// <summary>
        /// The median of an arm ends as a raised island with a rounded nose at the mouth, where the kerbs turn off and stop
        /// lines lie, instead of becoming carriageway (ADR 051): from the arm's end the median runs on as its profile lays
        /// it, kerbs included, and the nose takes the surface of its middle with a kerb round it. Beside a left-turn lane
        /// the island is narrower up to the taper, where its kerb leads back to the median's full width. A median with a
        /// track in it stays carriageway, so trams run on through.
        /// </summary>
        private void BuildIslands(List<OmsiProfileSections> sections)
        {
            turnsAt = new double[Arms.Count];
            IslandNoses = new double[Arms.Count];
            for (var index = 0; index < Arms.Count; index++)
            {
                var arm = Arms[index];
                var section = sections[index];
                // An arm with a crossing runs on straight to where its corner starts.
                turnsAt[index] = crossingPlans[index] != null ? bases[index] : arm.Length;
                IslandNoses[index] = double.NaN;
                var island = IslandOf(arm, section);
                if (island == null)
                    continue;
                var plan = turnLanes[index];
                var left = island.Left + (plan != null && plan.OnLeft ? plan.Width : 0.0);
                var right = island.Right - (plan != null && !plan.OnLeft ? plan.Width : 0.0);
                var nose = arm.Mouth;
                var radius = Math.Min((right - left) / 2.0, NoseRadius);
                var start = nose + radius;
                turnsAt[index] = nose;
                IslandNoses[index] = nose;
                if (plan == null)
                    AddStraightProfile(arm, island.Median, start, arm.Length, "island");
                else
                    AddIslandBody(arm, island, plan, start);
                AddNose(arm, island, left, right, start, radius);
            }
        }

        /// <summary>
        /// The island beside a left-turn lane, from its nose's start to the arm's end: narrow beside the storage, widening
        /// over the taper to the median's full width, its top in rings in from each kerb as the median's surfaces lie from
        /// its kerbs, and kerbs along both sides.
        /// </summary>
        private void AddIslandBody(OmsiJunctionArm arm, IslandSurface island, TurnLanePlan plan, double start)
        {
            var taperFrom = plan.Mouth + plan.Storage;
            double Ease(double along)
            {
                var share = Math.Max(0.0, Math.Min(1.0, (along - taperFrom) / plan.Taper));
                return share * share * (3.0 - 2.0 * share);
            }
            double LeftAt(double along) => island.Left + (plan.OnLeft ? plan.Width * (1.0 - Ease(along)) : 0.0);
            double RightAt(double along) => island.Right - (plan.OnLeft ? 0.0 : plan.Width * (1.0 - Ease(along)));
            var alongs = new List<double> { start };
            if (taperFrom > start + 0.01)
                alongs.Add(taperFrom);
            for (var step = 1; step <= TaperSteps; step++)
            {
                var along = taperFrom + plan.Taper * step / TaperSteps;
                if (along > alongs[alongs.Count - 1] + 0.01)
                    alongs.Add(along);
            }
            if (arm.Length > alongs[alongs.Count - 1] + 0.01)
                alongs.Add(arm.Length);

            var median = island.Median;
            var full = (island.Right - island.Left) / 2.0;
            for (var band = 0; band + 1 < island.Insets.Count; band++)
            {
                var outer = island.Insets[band];
                var inner = island.Insets[band + 1];
                if (inner - outer < 0.005)
                    continue;
                foreach (var onRight in new[] { false, true })
                {
                    var strip = TopAcross(median, onRight ? island.Right - (outer + inner) / 2.0 : island.Left + (outer + inner) / 2.0);
                    if (strip == null)
                        continue;
                    var mesh = MeshFor(median.Textures[strip.TextureIndex].Path, "island", median.Textures[strip.TextureIndex].UsesAlpha);
                    for (var step = 0; step + 1 < alongs.Count; step++)
                    {
                        var first = mesh.Positions.Count / 3;
                        foreach (var inset in new[] { outer, inner })
                            foreach (var along in new[] { alongs[step], alongs[step + 1] })
                            {
                                var halfWidth = (RightAt(along) - LeftAt(along)) / 2.0;
                                var within = Math.Min(inset, Math.Min(halfWidth, full));
                                var x = onRight ? RightAt(along) - within : LeftAt(along) + within;
                                var top = TopAt(strip, onRight ? island.Right - within : island.Left + within);
                                Add(mesh, Point.Along(arm, along, x), top.Height, top.U, (along - start) * top.VPerMeter);
                            }
                        AddUpward(mesh, first, first + 1, first + 2);
                        AddUpward(mesh, first + 1, first + 3, first + 2);
                    }
                }
            }
            if (island.Kerb == null)
                return;
            foreach (var onRight in new[] { false, true })
            {
                var towards = Point.Along(arm, 0.0, onRight ? 1.0 : -1.0);
                for (var step = 0; step < alongs.Count; step++)
                {
                    var along = alongs[step];
                    var at = Point.Along(arm, along, onRight ? RightAt(along) : LeftAt(along));
                    var kerbStart = island.Kerb.Positions.Count / 3;
                    Add(island.Kerb, at, island.EdgeHeight, island.KerbTop, (along - start) * island.KerbVPerMeter);
                    Add(island.Kerb, at, island.RoadHeight, island.KerbBottom, (along - start) * island.KerbVPerMeter);
                    if (step > 0)
                    {
                        AddFacing(island.Kerb, kerbStart - 2, kerbStart - 1, kerbStart, towards);
                        AddFacing(island.Kerb, kerbStart - 1, kerbStart + 1, kerbStart, towards);
                    }
                }
            }
        }

        /// <summary>
        /// The rounded nose of an island between two edges, metres right of the arm: in rings from its edge inwards, each
        /// with the surface the median has as far in from its kerb, its left half the left side's and its right half the
        /// right side's, so what runs along the edges, such as kerb stones, runs round the nose; a kerb round it.
        /// </summary>
        private void AddNose(OmsiJunctionArm arm, IslandSurface island, double left, double right, double start, double radius)
        {
            var median = island.Median;
            var insets = new List<double> { 0.0, radius };
            foreach (var inset in island.Insets)
                if (inset > 0.005 && inset < radius - 0.005)
                    insets.Add(inset);
            insets.Sort();
            // Along the nose the texture follows its edge, from each side's start, so stones go on round it without a seam
            // where it meets the straight part; rings inside take the v of the edge beside them.
            var edgeOutline = NoseOutline(left, right, start, radius, 0.0);
            var edgeDistances = new double[edgeOutline.Count];
            for (var point = 1; point < edgeOutline.Count; point++)
                edgeDistances[point] = edgeDistances[point - 1] + Math.Sqrt(Math.Pow(edgeOutline[point][0] - edgeOutline[point - 1][0], 2) +
                                                                            Math.Pow(edgeOutline[point][1] - edgeOutline[point - 1][1], 2));
            var edgeLength = edgeDistances[edgeOutline.Count - 1];
            for (var band = 0; band + 1 < insets.Count; band++)
            {
                var outer = insets[band];
                var inner = insets[band + 1];
                if (inner - outer < 0.005)
                    continue;
                var leftStrip = TopAcross(median, island.Left + (outer + inner) / 2.0);
                var rightStrip = TopAcross(median, island.Right - (outer + inner) / 2.0);
                if (leftStrip == null || rightStrip == null)
                    continue;
                var outerRing = NoseOutline(left, right, start, radius, outer);
                var innerRing = NoseOutline(left, right, start, radius, inner);
                for (var point = 0; point + 1 < outerRing.Count; point++)
                {
                    // Points of the left half and the flat end take the left side's surface, the right half the right's.
                    var onRight = point >= ArcSegments + 1;
                    var strip = onRight ? rightStrip : leftStrip;
                    var mesh = MeshFor(median.Textures[strip.TextureIndex].Path, "island", median.Textures[strip.TextureIndex].UsesAlpha);
                    var first = mesh.Positions.Count / 3;
                    var corners = new[] { outerRing[point], outerRing[point + 1], innerRing[point], innerRing[point + 1] };
                    for (var corner = 0; corner < corners.Length; corner++)
                    {
                        var inset = corner < 2 ? outer : inner;
                        var edgePoint = point + corner % 2;
                        var top = TopAt(strip, onRight ? island.Right - inset : island.Left + inset);
                        var fromStart = onRight ? edgeLength - edgeDistances[edgePoint] : edgeDistances[edgePoint];
                        Add(mesh, Point.Along(arm, corners[corner][0], corners[corner][1]), top.Height, top.U, -fromStart * top.VPerMeter);
                    }
                    AddUpward(mesh, first, first + 1, first + 2);
                    AddUpward(mesh, first + 1, first + 3, first + 2);
                }
            }
            if (island.Kerb == null)
                return;
            // The kerb's texture runs from both sides' starts to the middle of the nose, so it meets both straight kerbs.
            var ring = edgeOutline.ConvertAll(point => Point.Along(arm, point[0], point[1]));
            var centre = Point.Along(arm, start, (left + right) / 2.0);
            for (var point = 0; point < ring.Count; point++)
            {
                var v = -Math.Min(edgeDistances[point], edgeLength - edgeDistances[point]) * island.KerbVPerMeter;
                var kerbStart = island.Kerb.Positions.Count / 3;
                Add(island.Kerb, ring[point], island.EdgeHeight, island.KerbTop, v);
                Add(island.Kerb, ring[point], island.RoadHeight, island.KerbBottom, v);
                if (point > 0)
                {
                    var towards = ring[point].Minus(centre);
                    AddFacing(island.Kerb, kerbStart - 2, kerbStart - 1, kerbStart, towards);
                    AddFacing(island.Kerb, kerbStart - 1, kerbStart + 1, kerbStart, towards);
                }
            }
        }

        /// <summary>
        /// The edge of an island's nose between two edges, moved in by <paramref name="inset"/>, metres out along the arm and
        /// right of it: from the left side at the nose's start round its left corner, across its end and round its right
        /// corner, with <see cref="ArcSegments"/> + 1 points on each corner. Moved in as far as the corners' radius, a corner
        /// is a point.
        /// </summary>
        private static List<double[]> NoseOutline(double left, double right, double start, double radius, double inset)
        {
            var round = Math.Max(0.0, radius - inset);
            var outline = new List<double[]>();
            for (var step = 0; step <= ArcSegments; step++)
            {
                var angle = Math.PI / 2.0 * step / ArcSegments;
                outline.Add(new[] { start - round * Math.Sin(angle), left + radius - round * Math.Cos(angle) });
            }
            for (var step = ArcSegments; step >= 0; step--)
            {
                var angle = Math.PI / 2.0 * step / ArcSegments;
                outline.Add(new[] { start - round * Math.Sin(angle), right - radius + round * Math.Cos(angle) });
            }
            return outline;
        }

        /// <summary>The highest level strip of a profile across a point, metres right of the spline; null where it has none.</summary>
        private static OmsiProfileStrip TopAcross(OmsiSplineProfile profile, double x)
        {
            OmsiProfileStrip best = null;
            foreach (var strip in profile.Strips)
            {
                var a = strip.Points[0];
                var b = strip.Points[strip.Points.Count - 1];
                if (Math.Abs(b.X - a.X) < OmsiSplineSurface.MinimumWidth || Math.Min(a.X, b.X) > x || Math.Max(a.X, b.X) < x)
                    continue;
                if (best == null || TopAt(strip, x).Height > TopAt(best, x).Height)
                    best = strip;
            }
            return best;
        }

        /// <summary>A level strip's height and texture coordinates at a point across it, in proportion between its ends.</summary>
        private static OmsiProfilePoint TopAt(OmsiProfileStrip strip, double x)
        {
            var a = strip.Points[0];
            var b = strip.Points[strip.Points.Count - 1];
            var share = Math.Abs(b.X - a.X) > 1e-9 ? (x - a.X) / (b.X - a.X) : 0.0;
            return new OmsiProfilePoint
            {
                X = x, Height = a.Height + (b.Height - a.Height) * share, U = a.U + (b.U - a.U) * share, VPerMeter = a.VPerMeter + (b.VPerMeter - a.VPerMeter) * share
            };
        }

        /// <summary>
        /// A lane for every way through, or for the chosen ones: from each lane into the junction to each lane out of it on
        /// another arm, as one or two arcs meeting without a kink, with the blinker for the turn. Beside a median island
        /// each lane in use runs straight between the arm's end and the island's nose, once, so its turns start there.
        /// With a left-turn lane, traffic turning left leaves the lane next to the median at the taper's outer end for
        /// the turn lane; without chosen ways, left turns go from the turn lane only and the other lanes go on or right.
        /// </summary>
        private void BuildLanes(List<OmsiProfileSections> sections)
        {
            var leadIns = new HashSet<KeyValuePair<int, OmsiSplineLane>>();
            var leadOuts = new HashSet<KeyValuePair<int, OmsiSplineLane>>();
            BuildTurns(sections, leadIns, leadOuts);
            foreach (var lane in leadIns)
            {
                var plan = turnLanes[lane.Key];
                if (plan != null && (lane.Value == plan.Inner || lane.Value == plan.Lane))
                    continue;
                var before = Paths.Count;
                AddStraight(Arms[lane.Key], Arms[lane.Key].Length, turnsAt[lane.Key], lane.Value);
                // On an arm with a crossing the lead-in starts before it, so a light holds vehicles there.
                if (Paths.Count > before && crossingPlans[lane.Key] != null)
                    Paths[before].LeadInLane = lane.Key.ToString(CultureInfo.InvariantCulture) + "." +
                                               Arms[lane.Key].Profile.Lanes.IndexOf(lane.Value).ToString(CultureInfo.InvariantCulture);
            }
            for (var arm = 0; arm < Arms.Count; arm++)
            {
                var plan = turnLanes[arm];
                if (plan == null)
                    continue;
                var inner = leadIns.Contains(new KeyValuePair<int, OmsiSplineLane>(arm, plan.Inner));
                var turning = leadIns.Contains(new KeyValuePair<int, OmsiSplineLane>(arm, plan.Lane));
                if (inner || turning)
                    AddStraight(Arms[arm], Arms[arm].Length, plan.Branch, plan.Inner);
                if (inner)
                    AddStraight(Arms[arm], plan.Branch, turnsAt[arm], plan.Inner);
                if (!turning)
                    continue;
                var heading = Arms[arm].HeadingDegrees + 180.0;
                AddArcs(Point.Along(Arms[arm], plan.Branch, plan.Inner.X), heading, Point.Along(Arms[arm], plan.Mouth + plan.Storage, plan.X), heading,
                    plan.Lane.Height, 0, plan.Width, 0, 2);
                AddStraight(Arms[arm], plan.Mouth + plan.Storage, turnsAt[arm], plan.Lane, 0, 2);
            }
            foreach (var lane in leadOuts)
                AddStraight(Arms[lane.Key], turnsAt[lane.Key], Arms[lane.Key].Length, lane.Value);
        }

        private void BuildTurns(List<OmsiProfileSections> sections, HashSet<KeyValuePair<int, OmsiSplineLane>> leadIns, HashSet<KeyValuePair<int, OmsiSplineLane>> leadOuts)
        {
            for (var from = 0; from < Arms.Count; from++)
            {
                var inbounds = new List<KeyValuePair<int, OmsiSplineLane>>();
                for (var index = 0; index < Arms[from].Profile.Lanes.Count; index++)
                    if (LeadsIn(Arms[from].Profile.Lanes[index], sections[from]))
                        inbounds.Add(new KeyValuePair<int, OmsiSplineLane>(index, Arms[from].Profile.Lanes[index]));
                var plan = turnLanes[from];
                if (plan != null)
                    inbounds.Add(new KeyValuePair<int, OmsiSplineLane>(plan.LaneIndex, plan.Lane));
                for (var to = 0; to < Arms.Count; to++)
                {
                    if (from == to)
                        continue;
                    var startHeading = Arms[from].HeadingDegrees + 180.0;
                    var turn = OmsiRoadPlanner.Normalize(Arms[to].HeadingDegrees - startHeading);
                    var blinker = Math.Abs(turn) < 30.0 ? 0 : turn > 0 ? 3 : 2;
                    foreach (var pair in inbounds)
                    {
                        var inbound = pair.Value;
                        for (var outboundIndex = 0; outboundIndex < Arms[to].Profile.Lanes.Count; outboundIndex++)
                        {
                            var outbound = Arms[to].Profile.Lanes[outboundIndex];
                            if (!LeadsOut(outbound, sections[to]))
                                continue;
                            var key = OmsiLaneConnections.Key(from, pair.Key, to, outboundIndex);
                            if (connections != null ? !connections.Contains(key) : plan != null && (inbound == plan.Lane) != (blinker == 2))
                                continue;
                            var start = Point.Along(Arms[from], turnsAt[from], inbound.X);
                            var end = Point.Along(Arms[to], turnsAt[to], outbound.X);
                            var first = Paths.Count;
                            AddArcs(start, startHeading, end, Arms[to].HeadingDegrees, inbound.Height, inbound.Kind, inbound.Width, 0, blinker);
                            for (var arc = first; arc < Paths.Count; arc++)
                            {
                                Paths[arc].WayThrough = key;
                                Paths[arc].StartsWay = arc == first;
                            }
                            WaysThrough.Add(key);
                            leadIns.Add(new KeyValuePair<int, OmsiSplineLane>(from, inbound));
                            leadOuts.Add(new KeyValuePair<int, OmsiSplineLane>(to, outbound));
                        }
                    }
                }
            }
        }

        /// <summary>Tracks of two arms facing each other meet when their middles lie this close, seen along one arm.</summary>
        public const double RailMatchMeters = 0.3;

        /// <summary>
        /// Tram tracks straight through (ADR 049, stage 4): a track on an arm's carriageway goes on to the track of the arm
        /// opposite that lies where it would run on, as a [path] for rails in the direction the tracks are used. Tracks
        /// made by the road builder are drawn across as grooved rails; turning tracks are not made.
        /// </summary>
        private void BuildRails(List<OmsiProfileSections> sections)
        {
            for (var first = 0; first < Arms.Count; first++)
                for (var second = first + 1; second < Arms.Count; second++)
                {
                    if (!Opposite(first, second))
                        continue;
                    foreach (var rail in Arms[first].Profile.Lanes)
                    {
                        if (rail.Kind != OmsiSplineCategories.RailLane || !Within(rail, sections[first], false))
                            continue;
                        // Seen along the arm opposite, left and right swap.
                        var partner = Arms[second].Profile.Lanes.Find(lane => lane.Kind == OmsiSplineCategories.RailLane &&
                                                                               Math.Abs(lane.X + rail.X) <= RailMatchMeters && Within(lane, sections[second], false));
                        if (partner == null)
                            continue;
                        // A track used towards the junction on the first arm leads from it; one used away from it leads to it.
                        var fromFirst = rail.Direction != 0;
                        var from = fromFirst ? first : second;
                        var to = fromFirst ? second : first;
                        var start = Point.Along(Arms[from], Arms[from].Length, fromFirst ? rail.X : partner.X);
                        var end = Point.Along(Arms[to], Arms[to].Length, fromFirst ? partner.X : rail.X);
                        var startHeading = Arms[from].HeadingDegrees + 180.0;
                        AddArcs(start, startHeading, end, Arms[to].HeadingDegrees, rail.Height, rail.Kind, rail.Width, rail.Direction == 2 ? 2 : 0, 0);
                        var groove = Arms[first].Profile.Textures.Find(texture =>
                            string.Equals(System.IO.Path.GetFileName(texture.Path), OmsiRoadTypeWriter.GrooveTexture, StringComparison.OrdinalIgnoreCase));
                        if (groove != null)
                            AddRails(OmsiRoadPlanner.Biarc(start.X, start.Y, startHeading, end.X, end.Y, Arms[to].HeadingDegrees), rail.Height + OmsiRoadTypeWriter.RailLift,
                                groove.Path);
                    }
                }
        }

        /// <summary>The two grooved rails of a track along its pieces, sampled every metre, the grooves on the inside.</summary>
        private void AddRails(List<OmsiSplinePiece> pieces, double height, string groovePath)
        {
            var points = new List<Point>();
            foreach (var piece in pieces)
            {
                var steps = Math.Max(1, (int)Math.Ceiling(piece.LengthMeters));
                for (var step = points.Count == 0 ? 0 : 1; step <= steps; step++)
                {
                    piece.PointAt(piece.LengthMeters * step / steps, out var x, out var y, out _);
                    points.Add(new Point(x, y));
                }
            }
            if (points.Count < 2)
                return;
            var mesh = MeshFor(groovePath, "rails");
            var inner = OmsiRoadTypeWriter.Gauge / 2.0;
            foreach (var side in new[] { -1.0, 1.0 })
            {
                // The head outside, the groove inside; u 0 at the head as in the road type's strips.
                var outerOffset = side * (inner + OmsiRoadTypeWriter.RailHeadWidth);
                var grooveOffset = side * (inner - OmsiRoadTypeWriter.RailGrooveWidth);
                var first = mesh.Positions.Count / 3;
                var along = 0.0;
                for (var index = 0; index < points.Count; index++)
                {
                    if (index > 0)
                        along += points[index].DistanceTo(points[index - 1]);
                    var a = points[Math.Max(0, index - 1)];
                    var b = points[Math.Min(points.Count - 1, index + 1)];
                    var length = a.DistanceTo(b);
                    var rightX = (b.Y - a.Y) / length;
                    var rightY = -(b.X - a.X) / length;
                    var v = along * 0.2;
                    Add(mesh, new Point(points[index].X + rightX * outerOffset, points[index].Y + rightY * outerOffset), height, 0.0, v);
                    Add(mesh, new Point(points[index].X + rightX * grooveOffset, points[index].Y + rightY * grooveOffset), height, 1.0, v);
                }
                for (var index = 0; index + 1 < points.Count; index++)
                {
                    var at = first + index * 2;
                    AddUpward(mesh, at, at + 1, at + 2);
                    AddUpward(mesh, at + 1, at + 3, at + 2);
                }
            }
        }

        /// <summary>
        /// Footpaths around each corner, from the pavement path of one arm to the one of the next, walked both ways; along
        /// an arm's approach with a left-turn lane they run straight to the corner first.
        /// </summary>
        private void BuildFootpaths(List<OmsiProfileSections> sections, Corner[] corners)
        {
            var approaches = new HashSet<KeyValuePair<int, OmsiSplineLane>>();
            var rightLanes = new OmsiSplineLane[Arms.Count];
            var leftLanes = new OmsiSplineLane[Arms.Count];
            for (var index = 0; index < Arms.Count; index++)
            {
                var next = (index + 1) % Arms.Count;
                var first = Arms[index];
                var second = Arms[next];
                var right = PavementLane(index, sections, true);
                var left = PavementLane(next, sections, false);
                if (right == null || left == null)
                    continue;
                AddArcs(Point.Along(first, bases[index], right.X), first.HeadingDegrees + 180.0, Point.Along(second, bases[next], left.X), second.HeadingDegrees,
                    right.Height, 1, right.Width, 2, 0);
                approaches.Add(new KeyValuePair<int, OmsiSplineLane>(index, right));
                approaches.Add(new KeyValuePair<int, OmsiSplineLane>(next, left));
                rightLanes[index] = right;
                leftLanes[next] = left;
            }
            foreach (var footpath in approaches)
            {
                var plan = crossingPlans[footpath.Key];
                if (plan == null)
                {
                    AddStraight(Arms[footpath.Key], Arms[footpath.Key].Length, bases[footpath.Key], footpath.Value, 2);
                    continue;
                }
                // The pavement path of an arm with a crossing is cut at the crossing's centre, where the crossing's path joins it.
                AddStraight(Arms[footpath.Key], Arms[footpath.Key].Length, plan.Centre, footpath.Value, 2);
                AddStraight(Arms[footpath.Key], plan.Centre, bases[footpath.Key], footpath.Value, 2);
            }
            for (var index = 0; index < Arms.Count; index++)
            {
                var plan = crossingPlans[index];
                if (plan == null || rightLanes[index] == null || leftLanes[index] == null)
                    continue;
                var start = Point.Along(Arms[index], plan.Centre, rightLanes[index].X);
                var end = Point.Along(Arms[index], plan.Centre, leftLanes[index].X);
                var across = end.Minus(start);
                Paths.Add(new OmsiJunctionPath
                {
                    X = start.X, Y = start.Y, Height = rightLanes[index].Height, HeadingDegrees = Normalize360(Math.Atan2(across.X, across.Y) * 180.0 / Math.PI),
                    RadiusMeters = 0.0, LengthMeters = start.DistanceTo(end), Kind = 1, Width = plan.Width, Direction = 2,
                    WayThrough = OmsiCrossing.WayKey(index), StartsWay = true
                });
                CrossingWays.Add(OmsiCrossing.WayKey(index));
            }
        }

        /// <summary>
        /// The pavement path an arm offers a footpath round a corner: the outermost footpath lane on its right (for the
        /// corner to the next arm) or its left (for the corner from the previous arm), within its profile; null for none.
        /// </summary>
        private OmsiSplineLane PavementLane(int index, List<OmsiProfileSections> sections, bool right)
        {
            OmsiSplineLane found = null;
            foreach (var lane in Arms[index].Profile.Lanes)
                if (lane.Kind == 1 && (right ? lane.X > 0.0 : lane.X < 0.0) && Within(lane, sections[index], true) &&
                    (found == null || (right ? lane.X > found.X : lane.X < found.X)))
                    found = lane;
            return found;
        }

        /// <summary>Whether a footpath leads round the corner between an arm and the next, from the one's right pavement to the other's left.</summary>
        private bool HasFootpathCorner(int index, List<OmsiProfileSections> sections)
        {
            return PavementLane(index, sections, true) != null && PavementLane((index + 1) % Arms.Count, sections, false) != null;
        }

        /// <summary>A road lane on the arm's carriageway that leads into the junction; one used both ways leads in and out. On a dual road the far one runs through.</summary>
        private static bool LeadsIn(OmsiSplineLane lane, OmsiProfileSections section)
        {
            return Within(lane, section, false) && lane.Kind == 0 && lane.Direction != 0;
        }

        private static bool LeadsOut(OmsiSplineLane lane, OmsiProfileSections section)
        {
            return Within(lane, section, false) && lane.Kind == 0 && lane.Direction != 1;
        }

        /// <summary>
        /// Where the lanes of the arms meet the junction, where they start or end their turns: those leading in, where its
        /// lanes start, and those leading out, where they end (ADR 048); a left-turn lane after the profile's own lanes. A
        /// transition has none to choose.
        /// </summary>
        public List<OmsiLaneEnd> LaneEnds()
        {
            var ends = new List<OmsiLaneEnd>();
            if (IsTransition)
                return ends;
            for (var arm = 0; arm < Arms.Count; arm++)
            {
                var section = OmsiProfileSections.Of(Arms[arm].Profile);
                var lanes = new List<OmsiSplineLane>(Arms[arm].Profile.Lanes);
                var plan = turnLanes[arm];
                if (plan != null)
                    lanes.Add(plan.Lane);
                for (var lane = 0; lane < lanes.Count; lane++)
                {
                    var profileLane = lanes[lane];
                    var point = Point.Along(Arms[arm], turnsAt[arm], profileLane.X);
                    foreach (var inbound in new[] { true, false })
                        if (inbound ? LeadsIn(profileLane, section) : LeadsOut(profileLane, section) && lane < Arms[arm].Profile.Lanes.Count)
                            ends.Add(new OmsiLaneEnd
                            {
                                Arm = arm, Lane = lane, Inbound = inbound, X = point.X, Y = point.Y, Height = profileLane.Height,
                                HeadingDegrees = inbound ? Arms[arm].HeadingDegrees + 180.0 : Arms[arm].HeadingDegrees
                            });
                }
            }
            return ends;
        }

        /// <summary>True when a lane lies on the arm's carriageway, or for footpaths within its outer edges.</summary>
        private static bool Within(OmsiSplineLane lane, OmsiProfileSections section, bool outer)
        {
            var left = outer ? section.OuterLeft : section.RoadLeft;
            var right = outer ? section.OuterRight : section.RoadRight;
            return lane.X >= -left - 0.01 && lane.X <= right + 0.01;
        }

        /// <summary>A lane straight along an arm from one distance out to another, as one path; none when they are the same.</summary>
        private void AddStraight(OmsiJunctionArm arm, double from, double to, OmsiSplineLane lane, int direction = 0, int blinker = 0)
        {
            if (Math.Abs(to - from) < 0.01)
                return;
            var start = Point.Along(arm, from, lane.X);
            Paths.Add(new OmsiJunctionPath
            {
                X = start.X, Y = start.Y, Height = lane.Height, HeadingDegrees = Normalize360(arm.HeadingDegrees + (to < from ? 180.0 : 0.0)), RadiusMeters = 0.0,
                LengthMeters = Math.Abs(to - from), Kind = lane.Kind, Width = lane.Width, Direction = direction, Blinker = blinker
            });
        }

        private void AddArcs(Point start, double startHeading, Point end, double endHeading, double height, int kind, double width, int direction, int blinker)
        {
            foreach (var arc in OmsiRoadPlanner.Biarc(start.X, start.Y, startHeading, end.X, end.Y, endHeading))
                Paths.Add(new OmsiJunctionPath
                {
                    X = arc.StartX, Y = arc.StartY, Height = height, HeadingDegrees = Normalize360(arc.HeadingDegrees), RadiusMeters = arc.RadiusMeters,
                    LengthMeters = arc.LengthMeters, Kind = kind, Width = width, Direction = direction, Blinker = blinker
                });
        }

        /// <summary>
        /// The mesh for a part of the junction, such as the pavements or the kerbs, with its texture. Parts keep their own
        /// meshes even when they share a texture, since each is built as a strip of its own.
        /// </summary>
        private OmsiGeneratedMesh MeshFor(string texturePath, string part, bool usesAlpha = false)
        {
            var name = System.IO.Path.GetFileName(texturePath);
            Textures[name] = texturePath;
            var key = part + "|" + name;
            if (parts.TryGetValue(key, out var mesh))
                return mesh;
            var created = new OmsiGeneratedMesh { Texture = name, UsesAlpha = usesAlpha };
            Meshes.Add(created);
            parts.Add(key, created);
            return created;
        }

        private static void Add(OmsiGeneratedMesh mesh, Point point, double height, double u, double v)
        {
            mesh.Positions.Add(point.X);
            mesh.Positions.Add(height);
            mesh.Positions.Add(point.Y);
            mesh.Uvs.Add(u);
            mesh.Uvs.Add(v);
        }

        /// <summary>Adds a triangle facing up, turning it over when its corners run the other way.</summary>
        internal static void AddUpward(OmsiGeneratedMesh mesh, int a, int b, int c)
        {
            double X(int vertex) => mesh.Positions[vertex * 3];
            double Z(int vertex) => mesh.Positions[vertex * 3 + 2];
            var up = (Z(b) - Z(a)) * (X(c) - X(a)) - (X(b) - X(a)) * (Z(c) - Z(a));
            if (Math.Abs(up) < 1e-9)
                return;
            mesh.Triangles.AddRange(up > 0 ? new[] { a, b, c } : new[] { a, c, b });
        }

        /// <summary>Adds an upright triangle facing the given direction in plan.</summary>
        private static void AddFacing(OmsiGeneratedMesh mesh, int a, int b, int c, Point towards)
        {
            double[] P(int vertex) => new[] { mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 1], mesh.Positions[vertex * 3 + 2] };
            var pa = P(a);
            var pb = P(b);
            var pc = P(c);
            double ux = pb[0] - pa[0], uy = pb[1] - pa[1], uz = pb[2] - pa[2];
            double vx = pc[0] - pa[0], vy = pc[1] - pa[1], vz = pc[2] - pa[2];
            var nx = uy * vz - uz * vy;
            var nz = ux * vy - uy * vx;
            var facing = nx * towards.X + nz * towards.Y;
            if (Math.Abs(facing) < 1e-9 && Math.Abs(nx) + Math.Abs(nz) < 1e-9)
                return;
            mesh.Triangles.AddRange(facing >= 0 ? new[] { a, b, c } : new[] { a, c, b });
        }

        /// <summary>Ear clipping of a simple polygon of plan points (x, y); returns index triples into the ring.</summary>
        internal static List<int[]> Triangulate(IReadOnlyList<double[]> ring)
        {
            var points = new List<Point>();
            foreach (var point in ring)
                points.Add(new Point(point[0], point[1]));
            return Triangulate(points);
        }

        /// <summary>Ear clipping of a simple polygon; returns index triples into the ring.</summary>
        private static List<int[]> Triangulate(List<Point> ring)
        {
            var result = new List<int[]>();
            var indices = new List<int>();
            for (var index = 0; index < ring.Count; index++)
                if (index == 0 || ring[index].DistanceTo(ring[index - 1]) > 1e-6)
                    indices.Add(index);
            if (indices.Count > 3 && ring[indices[indices.Count - 1]].DistanceTo(ring[indices[0]]) < 1e-6)
                indices.RemoveAt(indices.Count - 1);
            // Counter-clockwise in the x-y plane, so a convex corner turns left.
            var area = 0.0;
            for (var index = 0; index < indices.Count; index++)
            {
                var a = ring[indices[index]];
                var b = ring[indices[(index + 1) % indices.Count]];
                area += a.X * b.Y - b.X * a.Y;
            }
            if (area < 0)
                indices.Reverse();
            var guard = 0;
            while (indices.Count > 3 && guard++ < 10000)
            {
                var clipped = false;
                for (var index = 0; index < indices.Count; index++)
                {
                    var previous = indices[(index - 1 + indices.Count) % indices.Count];
                    var current = indices[index];
                    var next = indices[(index + 1) % indices.Count];
                    var a = ring[previous];
                    var b = ring[current];
                    var c = ring[next];
                    var cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    if (cross <= 1e-9)
                        continue;
                    var inside = false;
                    foreach (var other in indices)
                    {
                        if (other == previous || other == current || other == next)
                            continue;
                        if (InTriangle(ring[other], a, b, c))
                        {
                            inside = true;
                            break;
                        }
                    }
                    if (inside)
                        continue;
                    result.Add(new[] { previous, current, next });
                    indices.RemoveAt(index);
                    clipped = true;
                    break;
                }
                if (!clipped)
                    break;
            }
            if (indices.Count == 3)
                result.Add(new[] { indices[0], indices[1], indices[2] });
            return result;
        }

        private static bool InTriangle(Point p, Point a, Point b, Point c)
        {
            double Side(Point u, Point v, Point w) => (v.X - u.X) * (w.Y - u.Y) - (v.Y - u.Y) * (w.X - u.X);
            var d1 = Side(a, b, p);
            var d2 = Side(b, c, p);
            var d3 = Side(c, a, p);
            return d1 >= -1e-9 && d2 >= -1e-9 && d3 >= -1e-9;
        }

        private static double Normalize360(double degrees)
        {
            return (degrees % 360.0 + 360.0) % 360.0;
        }

        private struct Point
        {
            public double X;
            public double Y;

            public Point(double x, double y)
            {
                X = x;
                Y = y;
            }

            /// <summary>A point <paramref name="along"/> metres out along an arm and <paramref name="right"/> metres to its right.</summary>
            public static Point Along(OmsiJunctionArm arm, double along, double right)
            {
                var radians = arm.HeadingDegrees * Math.PI / 180.0;
                return new Point(Math.Sin(radians) * along + Math.Cos(radians) * right, Math.Cos(radians) * along - Math.Sin(radians) * right);
            }

            public double DistanceTo(Point other)
            {
                return Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
            }

            public Point Minus(Point other)
            {
                return new Point(X - other.X, Y - other.Y);
            }
        }

        /// <summary>
        /// The corner between an arm and the next one clockwise: the first arm's right kerb and the second's left kerb,
        /// rounded where they meet, and the outer edges of the pavements likewise.
        /// </summary>
        private sealed class Corner
        {
            private OmsiJunctionArm first;
            private Line kerbFirst, kerbSecond, outerFirst, outerSecond;
            private double angle;

            /// <summary>How far along each arm the corner reaches.</summary>
            public double ReachOnFirst;

            public double ReachOnSecond;

            /// <summary>The kerb from the first arm to the second, without the points at the arm ends.</summary>
            public List<Point> Kerb { get; } = new List<Point>();

            public List<Point> Outer { get; } = new List<Point>();

            public static Corner Between(OmsiJunctionArm first, OmsiProfileSections firstSection, OmsiJunctionArm second, OmsiProfileSections secondSection)
            {
                var corner = new Corner { first = first };
                corner.angle = Normalize360(second.HeadingDegrees - first.HeadingDegrees);
                corner.kerbFirst = new Line(first, firstSection.RoadRight);
                corner.kerbSecond = new Line(second, -secondSection.RoadLeft);
                corner.outerFirst = new Line(first, firstSection.OuterRight);
                corner.outerSecond = new Line(second, -secondSection.OuterLeft);
                var widthFirst = firstSection.OuterRight - firstSection.RoadRight;
                var widthSecond = secondSection.OuterLeft - secondSection.RoadLeft;
                corner.Fillet(corner.kerbFirst, corner.kerbSecond, CornerRadius, out var kerbA, out var kerbB);
                corner.Fillet(corner.outerFirst, corner.outerSecond, Math.Max(0.5, CornerRadius - Math.Min(widthFirst, widthSecond)), out var outerA, out var outerB);
                corner.ReachOnFirst = Math.Max(kerbA, outerA);
                corner.ReachOnSecond = Math.Max(kerbB, outerB);
                return corner;
            }

            /// <summary>Fills in the kerb and outer edge once the arms have their lengths.</summary>
            public void Finish()
            {
                Trace(kerbFirst, kerbSecond, CornerRadius, Kerb);
                var widthFirst = outerFirst.Offset - kerbFirst.Offset;
                var widthSecond = -(outerSecond.Offset - kerbSecond.Offset);
                Trace(outerFirst, outerSecond, Math.Max(0.5, CornerRadius - Math.Min(widthFirst, widthSecond)), Outer);
            }

            /// <summary>
            /// Where a fillet of the radius touches each line, as distances along their arms; for arms nearly opposite or
            /// turning away the lines meet at their intersection, or run straight across at the arm base.
            /// </summary>
            private void Fillet(Line a, Line b, double radius, out double alongA, out double alongB)
            {
                if (angle >= 175.0 && angle <= 185.0)
                {
                    alongA = 0.0;
                    alongB = 0.0;
                    return;
                }
                if (!a.Intersect(b, out var tA, out var tB))
                {
                    alongA = 0.0;
                    alongB = 0.0;
                    return;
                }
                if (angle > 185.0)
                {
                    alongA = Math.Max(0.0, tA);
                    alongB = Math.Max(0.0, tB);
                    return;
                }
                var tangent = radius / Math.Tan(angle * Math.PI / 180.0 / 2.0);
                alongA = tA + tangent;
                alongB = tB + tangent;
            }

            private void Trace(Line a, Line b, double radius, List<Point> points)
            {
                if (angle >= 175.0 && angle <= 185.0 || !a.Intersect(b, out var tA, out var tB))
                {
                    points.Add(a.At(0.0));
                    points.Add(b.At(0.0));
                    return;
                }
                if (angle > 185.0)
                {
                    points.Add(a.At(tA));
                    return;
                }
                var tangent = radius / Math.Tan(angle * Math.PI / 180.0 / 2.0);
                var start = a.At(tA + tangent);
                var end = b.At(tB + tangent);
                // The arc's centre lies off the first line by the radius, on the side away from the carriageway.
                var centre = Offset(start, first, radius);
                var from = Math.Atan2(start.X - centre.X, start.Y - centre.Y);
                var to = Math.Atan2(end.X - centre.X, end.Y - centre.Y);
                var sweep = to - from;
                while (sweep > Math.PI)
                    sweep -= 2.0 * Math.PI;
                while (sweep < -Math.PI)
                    sweep += 2.0 * Math.PI;
                for (var step = 0; step <= ArcSegments; step++)
                {
                    var angleNow = from + sweep * step / ArcSegments;
                    points.Add(new Point(centre.X + Math.Sin(angleNow) * radius, centre.Y + Math.Cos(angleNow) * radius));
                }
            }

            /// <summary>A point moved to the right of an arm by a distance.</summary>
            private static Point Offset(Point point, OmsiJunctionArm arm, double right)
            {
                var radians = arm.HeadingDegrees * Math.PI / 180.0;
                return new Point(point.X + Math.Cos(radians) * right, point.Y - Math.Sin(radians) * right);
            }
        }

        /// <summary>A line parallel to an arm at an offset to its right: points are offset × right + t × outward.</summary>
        private struct Line
        {
            private readonly double ox, oy, dx, dy;

            public Line(OmsiJunctionArm arm, double offset)
            {
                var radians = arm.HeadingDegrees * Math.PI / 180.0;
                dx = Math.Sin(radians);
                dy = Math.Cos(radians);
                ox = Math.Cos(radians) * offset;
                oy = -Math.Sin(radians) * offset;
                Offset = offset;
            }

            public double Offset { get; }

            public Point At(double t)
            {
                return new Point(ox + dx * t, oy + dy * t);
            }

            public bool Intersect(Line other, out double t, out double s)
            {
                var denominator = dx * other.dy - dy * other.dx;
                t = 0.0;
                s = 0.0;
                if (Math.Abs(denominator) < 1e-9)
                    return false;
                var ex = other.ox - ox;
                var ey = other.oy - oy;
                t = (ex * other.dy - ey * other.dx) / denominator;
                s = (ex * dy - ey * dx) / denominator;
                return true;
            }
        }
    }
}
