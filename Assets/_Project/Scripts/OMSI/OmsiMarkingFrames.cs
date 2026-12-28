using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// What road markings need from the object they are built into: the anchors of its arms, the way a line takes between
    /// two anchors, the surface the markings lie on and the lanes of its arms. <see cref="OmsiJunctionMarkings"/> works
    /// through it, so one marking system serves every object that gives one (ADR 044).
    /// </summary>
    public interface IOmsiMarkingFrame
    {
        int ArmCount { get; }

        /// <summary>The anchors of the arms, in the order of the arms, without crossings of lines.</summary>
        IReadOnlyList<OmsiMarkingAnchor> ArmAnchors { get; }

        /// <summary>
        /// Where a free marking point lies in the object frame (<see cref="OmsiMarkingPoint"/>): <paramref name="along"/>
        /// metres out along an arm from where the arm meets the object, negative inside it, and <paramref name="across"/>
        /// metres right of the arm's axis as seen leaving the object; with the direction into the object there, as
        /// <see cref="OmsiMarkingAnchor.InwardDegrees"/>. False for an arm the frame does not have or cannot place on.
        /// </summary>
        bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees);

        /// <summary>
        /// The places across an arm a free point snaps to, left to right: its carriageway edges, lane boundaries, median
        /// edges and, where the frame knows them, the middles of the profile's lines. <see cref="OmsiMarkingPlace.Index"/> is
        /// the place's index in the arm's rows of anchors; a point keeps its place by kind, side and order instead
        /// (<see cref="OmsiMarkingPlace.KeyOf"/>, <see cref="OmsiMarkingPoint.SnapPlace"/>). Empty for an arm the frame does
        /// not have.
        /// </summary>
        IReadOnlyList<OmsiMarkingPlace> Places(int arm);

        /// <summary>
        /// The arm a point of the object frame lies on and where on it, as <see cref="Place"/> takes it; the inverse of
        /// <see cref="Place"/>. False where the frame has no arm to put the point on.
        /// </summary>
        bool Locate(double x, double y, out int arm, out double along, out double across);

        /// <summary>
        /// Where a point of the object frame lies in the frame of one given arm, as <see cref="Place"/> takes it, wherever
        /// the point is. False for an arm the frame does not have or cannot place on.
        /// </summary>
        bool LocateOn(int arm, double x, double y, out double along, out double across);

        /// <summary>
        /// The centre line of a marking between two anchors as points (x, y, height) in the object frame, or null for the
        /// usual way: a curve between two arms, straight on one arm or from a crossing.
        /// </summary>
        /// <remarks>
        /// A route has at least two points, its first at <paramref name="from"/> and its last at <paramref name="to"/>
        /// (x and y within 1e-6 m); the markings throw an <see cref="InvalidOperationException"/> otherwise. They copy the
        /// list and its points before they set heights on them, so a frame may hand out the same cached route every time.
        /// </remarks>
        List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to);

        /// <summary>
        /// The height of the carriageway surface the markings lie on at a point of the object frame, without kerbs and
        /// pavements; or null to keep the heights of the anchors.
        /// </summary>
        /// <remarks>
        /// The markings also ask a little beyond the carriageway's edge, at the outer edges of strips along it (about half
        /// a strip's width). There a frame continues the carriageway surface instead of giving the kerb or the pavement,
        /// or edge lines would tilt up onto the kerb.
        /// </remarks>
        double? SurfaceHeight(double x, double y);

        /// <summary>
        /// True when the lane between two neighbouring anchors of an arm runs into the object, as its profile says; true too
        /// where it says nothing.
        /// </summary>
        bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to);

        /// <summary>How far beyond an arm's mouth direction arrows may lie, in metres.</summary>
        double ArrowReach(int arm);

        /// <summary>
        /// True where a free marking point may lie at a point of the object frame: on the object's carriageway, including the asphalt
        /// round its corners, or no further than <paramref name="reach"/> beyond it. The editor asks it at the place a point would be
        /// set, wherever the arm it is located on reaches.
        /// </summary>
        bool OnCarriageway(double x, double y, double reach);

        /// <summary>
        /// The nearest point within <paramref name="reach"/> on an edge of the carriageway that is no place across an arm, such as
        /// the kerb round a corner or the asphalt's edge where a verge at carriageway height lies beyond it, with the edge's
        /// direction there as a unit vector. A free point snaps to it but keeps metres, not a place; false where none lies in reach.
        /// </summary>
        bool NearestEdge(double x, double y, double reach, out double edgeX, out double edgeY, out double directionX, out double directionY);
    }

    /// <summary>Plan geometry the marking frames share: outlines and polylines in the object frame, as points (x, y).</summary>
    internal static class OmsiMarkingOutline
    {
        /// <summary>True for a point inside a ring (even-odd rule) or no further than <paramref name="reach"/> from its edge.</summary>
        public static bool InOrNear(IReadOnlyList<double[]> ring, double x, double y, double reach)
        {
            if (ring == null || ring.Count < 3)
                return false;
            var inside = false;
            var nearest = double.MaxValue;
            for (int index = 0, previous = ring.Count - 1; index < ring.Count; previous = index++)
            {
                var a = ring[previous];
                var b = ring[index];
                if ((b[1] > y) != (a[1] > y) && x < (a[0] - b[0]) * (y - b[1]) / (a[1] - b[1]) + b[0])
                    inside = !inside;
                nearest = Math.Min(nearest, Foot(a, b, x, y, out _, out _));
            }
            return inside || nearest <= reach;
        }

        /// <summary>
        /// The nearest point of a polyline to (x, y), its distance and the polyline's direction there; false where it lies further
        /// than <paramref name="reach"/> or the polyline has no segment.
        /// </summary>
        public static bool Nearest(IReadOnlyList<double[]> line, double x, double y, double reach, out double distance, out double footX, out double footY,
            out double directionX, out double directionY)
        {
            distance = double.MaxValue;
            footX = footY = directionX = directionY = 0.0;
            if (line == null)
                return false;
            for (var index = 1; index < line.Count; index++)
            {
                var a = line[index - 1];
                var b = line[index];
                var length = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]));
                if (length < 1e-9)
                    continue;
                var candidate = Foot(a, b, x, y, out var candidateX, out var candidateY);
                if (candidate >= distance)
                    continue;
                distance = candidate;
                footX = candidateX;
                footY = candidateY;
                directionX = (b[0] - a[0]) / length;
                directionY = (b[1] - a[1]) / length;
            }
            return distance <= reach;
        }

        /// <summary>The distance from (x, y) to the segment a-b and the segment's point nearest it.</summary>
        private static double Foot(double[] a, double[] b, double x, double y, out double footX, out double footY)
        {
            var dx = b[0] - a[0];
            var dy = b[1] - a[1];
            var square = dx * dx + dy * dy;
            var share = square < 1e-18 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / square));
            footX = a[0] + dx * share;
            footY = a[1] + dy * share;
            return Math.Sqrt((x - footX) * (x - footX) + (y - footY) * (y - footY));
        }
    }

    /// <summary>A place across an arm a free marking point can snap to (<see cref="IOmsiMarkingFrame.Places"/>).</summary>
    public sealed class OmsiMarkingPlace
    {
        /// <summary>Metres right of the arm's axis, as seen leaving the object.</summary>
        public double Lateral;

        /// <summary>"edge", "lane", "median" or "line".</summary>
        public string Kind;

        /// <summary>Its index in the arm's rows of anchors.</summary>
        public int Index;

        private static readonly string[] SnapKinds = { "edge", "lane", "median", "line" };

        /// <summary>A place no further than this from the arm's axis lies on it (side <c>C</c>), in metres.</summary>
        public const double OnAxis = 0.001;

        /// <summary>
        /// The key a point keeps the place at <paramref name="index"/> of an arm's places under
        /// (<see cref="OmsiMarkingPoint.SnapPlace"/>): its kind, <c>L</c> or <c>R</c> for its side of the arm's axis (right
        /// as seen leaving the object) or <c>C</c> for a place on the axis (within <see cref="OnAxis"/>), and its order among
        /// the places of that kind on that side, counted from the outer carriageway edge inwards from 0, such as
        /// <c>edgeR0</c>, <c>laneL1</c> or <c>laneC0</c>; on the axis from left to right. So a point on the right edge stays
        /// on it when lanes come or go, and one on the centre line stays on the centre line. Null for an index outside the
        /// list or a place of another kind.
        /// </summary>
        public static string KeyOf(IReadOnlyList<OmsiMarkingPlace> places, int index)
        {
            if (places == null || index < 0 || index >= places.Count || places[index] == null || Array.IndexOf(SnapKinds, places[index].Kind) < 0)
                return null;
            var place = places[index];
            return place.Kind + SideOf(place.Lateral) + OrderOf(places, place).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// True for a key as <see cref="KeyOf"/> makes it: one of the kinds "edge", "lane", "median", "line", then <c>L</c>,
        /// <c>R</c> or <c>C</c>, then the order in digits without leading zeros.
        /// </summary>
        public static bool IsKey(string key)
        {
            return Parse(key, out _, out _, out _);
        }

        /// <summary>
        /// Where across an arm a point kept under a place key lies: on the place of that kind, side and order; where the arm
        /// has no such place any more, on the place of that kind and side nearest <paramref name="across"/>; where it has
        /// none of that kind on that side, or the key does not read, at <paramref name="across"/>.
        /// </summary>
        public static double LateralOf(IReadOnlyList<OmsiMarkingPlace> places, string key, double across)
        {
            if (places == null || !Parse(key, out var kind, out var side, out var order))
                return across;
            OmsiMarkingPlace nearest = null;
            foreach (var place in places)
            {
                if (place == null || place.Kind != kind || SideOf(place.Lateral) != side)
                    continue;
                if (OrderOf(places, place) == order)
                    return place.Lateral;
                if (nearest == null || Math.Abs(place.Lateral - across) < Math.Abs(nearest.Lateral - across))
                    nearest = place;
            }
            return nearest?.Lateral ?? across;
        }

        private static char SideOf(double lateral)
        {
            return Math.Abs(lateral) <= OnAxis ? 'C' : lateral > 0.0 ? 'R' : 'L';
        }

        /// <summary>
        /// How many places of the same kind lie on the same side further out than a place; on the axis, how many of the same
        /// kind lie on it further left.
        /// </summary>
        private static int OrderOf(IReadOnlyList<OmsiMarkingPlace> places, OmsiMarkingPlace place)
        {
            var side = SideOf(place.Lateral);
            var order = 0;
            foreach (var other in places)
                if (other != null && !ReferenceEquals(other, place) && other.Kind == place.Kind && SideOf(other.Lateral) == side &&
                    (side == 'R' ? other.Lateral > place.Lateral : other.Lateral < place.Lateral))
                    order++;
            return order;
        }

        private static bool Parse(string key, out string kind, out char side, out int order)
        {
            kind = null;
            side = '\0';
            order = 0;
            if (key == null)
                return false;
            foreach (var candidate in SnapKinds)
            {
                if (!key.StartsWith(candidate, StringComparison.Ordinal) || key.Length < candidate.Length + 2)
                    continue;
                var letter = key[candidate.Length];
                var digits = key.Substring(candidate.Length + 1);
                if (letter != 'L' && letter != 'R' && letter != 'C' || digits.Length > 1 && digits[0] == '0' ||
                    !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out order))
                    return false;
                kind = candidate;
                side = letter;
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The marking frame of a junction the editor makes: anchors on the straight arms of its layout, curves between arms,
    /// all of it flat at the carriageway heights of the arms' profiles.
    /// </summary>
    /// <remarks>
    /// The frame takes the anchors and the number of arms from its layout once, at the first time either is asked for, and
    /// keeps them. A changed layout needs a new frame; the generator makes one for each build.
    /// </remarks>
    public sealed class OmsiJunctionMarkingFrame : IOmsiMarkingFrame
    {
        private IReadOnlyList<OmsiMarkingAnchor> armAnchors;
        private List<KeyValuePair<double, string>>[] armPlaces;
        private int armCount;

        public OmsiJunctionMarkingFrame(OmsiJunctionLayout layout)
        {
            Layout = layout ?? throw new ArgumentNullException(nameof(layout));
        }

        public OmsiJunctionLayout Layout { get; }

        public int ArmCount
        {
            get
            {
                TakeAnchors();
                return armCount;
            }
        }

        public IReadOnlyList<OmsiMarkingAnchor> ArmAnchors
        {
            get
            {
                TakeAnchors();
                return armAnchors;
            }
        }

        /// <summary>Takes the anchors, the places across the arms and the number of arms from the layout together, once.</summary>
        private void TakeAnchors()
        {
            if (armAnchors != null)
                return;
            armCount = Layout.Arms.Count;
            armPlaces = new List<KeyValuePair<double, string>>[armCount];
            for (var arm = 0; arm < armCount; arm++)
            {
                var profile = Layout.Arms[arm].Profile;
                if (profile != null)
                    armPlaces[arm] = OmsiJunctionMarkings.Across(profile, OmsiProfileSections.Of(profile));
            }
            armAnchors = AnchorsOf(Layout).AsReadOnly();
        }

        /// <summary>
        /// The places of the arm's anchors across it (carriageway edges, lane boundaries, median edges), with their index in
        /// a row. A junction knows no lines of its profiles, so it gives no "line" places.
        /// </summary>
        public IReadOnlyList<OmsiMarkingPlace> Places(int arm)
        {
            TakeAnchors();
            var places = new List<OmsiMarkingPlace>();
            if (arm < 0 || arm >= armCount || armPlaces[arm] == null)
                return places;
            for (var index = 0; index < armPlaces[arm].Count; index++)
                places.Add(new OmsiMarkingPlace { Lateral = armPlaces[arm][index].Key, Kind = armPlaces[arm][index].Value, Index = index });
            return places;
        }

        /// <summary>
        /// On an arm whose carriageway band the point lies in: across within the arm's outermost places and
        /// <see cref="OmsiJunctionMarkings.LargestSnapMeters"/> beyond, along no further in than the junction's centre. Of
        /// several such arms the one the point lies least beyond the carriageway of, then the one whose axis points nearest
        /// the direction from the centre to the point; in no band at all, the arm whose axis points nearest that direction.
        /// So a click on the edge of a wide arm near its mouth stays on that arm even where a narrower neighbour's axis
        /// points nearer. At the centre itself every band holds the point and the direction counts as 0°, so it goes to the
        /// arm pointing nearest north. Arms without a profile have no carriageway and take no point.
        /// </summary>
        public bool Locate(double x, double y, out int arm, out double along, out double across)
        {
            arm = -1;
            along = across = 0.0;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            TakeAnchors();
            var bearing = Math.Atan2(x, y) * 180.0 / Math.PI;
            var bestTurn = double.MaxValue;
            var bandArm = -1;
            var bandBeyond = double.MaxValue;
            var bandTurn = double.MaxValue;
            for (var candidate = 0; candidate < Layout.Arms.Count; candidate++)
            {
                if (Layout.Arms[candidate].Profile == null)
                    continue;
                var turn = Math.Abs(Math.IEEERemainder(bearing - Layout.Arms[candidate].HeadingDegrees, 360.0));
                if (turn < bestTurn)
                {
                    bestTurn = turn;
                    arm = candidate;
                }
                var beyond = BeyondBand(candidate, x, y);
                if (beyond < 0.0)
                    continue;
                if (beyond < bandBeyond - 1e-9 || Math.Abs(beyond - bandBeyond) <= 1e-9 && turn < bandTurn)
                {
                    bandArm = candidate;
                    bandBeyond = beyond;
                    bandTurn = turn;
                }
            }
            if (bandArm >= 0)
                arm = bandArm;
            return arm >= 0 && LocateOn(arm, x, y, out along, out across);
        }

        /// <summary>
        /// How far a point lies across beyond the outermost places of an arm, 0 within them; -1 where it lies outside the
        /// arm's band: further across than <see cref="OmsiJunctionMarkings.LargestSnapMeters"/> beyond them, further in
        /// than the junction's centre, or on an arm without places.
        /// </summary>
        private double BeyondBand(int arm, double x, double y)
        {
            var places = armPlaces[arm];
            if (places == null || places.Count == 0 || !LocateOn(arm, x, y, out var along, out var across) || along < -Layout.Arms[arm].Mouth)
                return -1.0;
            var beyond = Math.Max(0.0, Math.Max(places[0].Key - across, across - places[places.Count - 1].Key));
            return beyond <= OmsiJunctionMarkings.LargestSnapMeters ? beyond : -1.0;
        }

        /// <summary>On the straight axis of the arm, measured from its mouth; the inverse of <see cref="Place"/>.</summary>
        public bool LocateOn(int arm, double x, double y, out double along, out double across)
        {
            along = across = 0.0;
            if (arm < 0 || arm >= Layout.Arms.Count || Layout.Arms[arm].Profile == null || double.IsNaN(x) || double.IsInfinity(x) ||
                double.IsNaN(y) || double.IsInfinity(y))
                return false;
            var junctionArm = Layout.Arms[arm];
            var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
            along = Math.Sin(heading) * x + Math.Cos(heading) * y - junctionArm.Mouth;
            across = Math.Cos(heading) * x - Math.Sin(heading) * y;
            return true;
        }

        /// <summary>
        /// On the straight axis of the arm, measured from its mouth (<see cref="OmsiJunctionArm.Mouth"/>), as the anchors of
        /// the arm lie. False for an arm the layout does not have or one without a profile, which has no carriageway.
        /// </summary>
        public bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees)
        {
            x = y = inwardDegrees = 0.0;
            if (arm < 0 || arm >= Layout.Arms.Count || Layout.Arms[arm].Profile == null || double.IsNaN(along) || double.IsInfinity(along) ||
                double.IsNaN(across) || double.IsInfinity(across))
                return false;
            var junctionArm = Layout.Arms[arm];
            var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
            var distance = junctionArm.Mouth + along;
            x = Math.Sin(heading) * distance + Math.Cos(heading) * across;
            y = Math.Cos(heading) * distance - Math.Sin(heading) * across;
            inwardDegrees = junctionArm.HeadingDegrees + 180.0;
            return true;
        }

        /// <summary>Always null: lines between the arms of a junction take the usual way.</summary>
        public List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            return null;
        }

        /// <summary>Always null: a junction is flat, its anchors carry the height of the carriageway.</summary>
        public double? SurfaceHeight(double x, double y)
        {
            return null;
        }

        /// <summary>In the arm's frame lanes against the profile's direction run in.</summary>
        public bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            if (from == null || to == null || from.Arm < 0 || from.Arm >= Layout.Arms.Count || Layout.Arms[from.Arm].Profile == null)
                return true;
            var middle = (from.Lateral + to.Lateral) / 2.0;
            OmsiSplineLane nearest = null;
            foreach (var lane in Layout.Arms[from.Arm].Profile.Lanes)
                if (lane.Kind == 0 && Math.Abs(lane.X - middle) <= OmsiJunctionMarkings.HalfWidth(lane) &&
                    (nearest == null || Math.Abs(lane.X - middle) < Math.Abs(nearest.X - middle)))
                    nearest = lane;
            return nearest == null || nearest.Direction != 0;
        }

        /// <summary><see cref="OmsiJunctionMarkings.ArrowReachMeters"/> beyond the arm's end of the junction.</summary>
        public double ArrowReach(int arm)
        {
            var junctionArm = Layout.Arms[arm];
            return OmsiJunctionMarkings.ArrowReachMeters + Math.Max(0.0, junctionArm.Length - junctionArm.Mouth - OmsiJunctionLayout.ArmExtension);
        }

        /// <summary>
        /// In the band of the arm the point is located on (across within its outermost places and <paramref name="reach"/> beyond,
        /// along from the junction's centre to the end of the arrows' reach), or in the junction's carriageway as laid out
        /// (<see cref="OmsiJunctionLayout.CarriagewayOutline"/>, the asphalt round its corners included) or within reach of it.
        /// </summary>
        public bool OnCarriageway(double x, double y, double reach)
        {
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            reach = double.IsNaN(reach) || reach < 0.0 ? 0.0 : reach;
            TakeAnchors();
            if (Locate(x, y, out var arm, out var along, out var across) && armPlaces[arm] != null && armPlaces[arm].Count > 0)
            {
                var places = armPlaces[arm];
                if (across >= places[0].Key - reach && across <= places[places.Count - 1].Key + reach && along >= -Layout.Arms[arm].Mouth &&
                    along <= ArrowReach(arm))
                    return true;
            }
            return OmsiMarkingOutline.InOrNear(Layout.CarriagewayOutline, x, y, reach);
        }

        /// <summary>The nearest point on a kerb round a corner of the junction (<see cref="OmsiJunctionLayout.CornerKerbs"/>).</summary>
        public bool NearestEdge(double x, double y, double reach, out double edgeX, out double edgeY, out double directionX, out double directionY)
        {
            edgeX = edgeY = directionX = directionY = 0.0;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y) || double.IsNaN(reach) || reach < 0.0)
                return false;
            var best = double.MaxValue;
            foreach (var kerb in Layout.CornerKerbs)
                if (OmsiMarkingOutline.Nearest(kerb, x, y, reach, out var distance, out var footX, out var footY, out var alongX, out var alongY) && distance < best)
                {
                    best = distance;
                    edgeX = footX;
                    edgeY = footY;
                    directionX = alongX;
                    directionY = alongY;
                }
            return best <= reach;
        }

        /// <summary>
        /// The anchors of a junction's arms, in the order of its connection points: on each arm its carriageway edges, the
        /// boundaries between neighbouring lanes and the edges of a median, at the arm's end and at its mouth.
        /// </summary>
        internal static List<OmsiMarkingAnchor> AnchorsOf(OmsiJunctionLayout layout)
        {
            var anchors = new List<OmsiMarkingAnchor>();
            for (var arm = 0; arm < layout.Arms.Count; arm++)
            {
                var junctionArm = layout.Arms[arm];
                if (junctionArm.Profile == null)
                    continue;
                var section = OmsiProfileSections.Of(junctionArm.Profile);
                var across = OmsiJunctionMarkings.Across(junctionArm.Profile, section);
                var heading = junctionArm.HeadingDegrees * Math.PI / 180.0;
                for (var row = 0; row < 2; row++)
                {
                    // The stop line of an arm with a crossing lies before the crossing, not at the mouth.
                    var along = row == 0 ? junctionArm.Mouth + OmsiJunctionLayout.ArmExtension : junctionArm.StopLineAlong > 0.0 ? junctionArm.StopLineAlong : junctionArm.Mouth;
                    for (var index = 0; index < across.Count; index++)
                        anchors.Add(new OmsiMarkingAnchor
                        {
                            Arm = arm, Row = row, Index = index, Lateral = across[index].Key,
                            X = Math.Sin(heading) * along + Math.Cos(heading) * across[index].Key,
                            Y = Math.Cos(heading) * along - Math.Sin(heading) * across[index].Key,
                            Height = section.RoadHeight, InwardDegrees = junctionArm.HeadingDegrees + 180.0, Kind = across[index].Value
                        });
                }
            }
            return anchors;
        }
    }

    /// <summary>
    /// The marking frame of a road piece with one mouth (ADR 106, markings at road pieces): arm 0 is the main road at the piece's
    /// start, arm 1 the main road at its end, arm 2 the side road of the mouth. The main arms run along the main road's curve in its
    /// curve coordinates (s, t), measured from the mouth's station; the side arm runs straight along the arm's axis from the mouth
    /// point. Lines between the main arms keep their distance from the edge round a bend; every point lies on the carriageway the
    /// piece was built with, sloped, canted, over the mouth and on a sidewalk crossing (Gehwegüberfahrt).
    /// </summary>
    /// <remarks>
    /// Rows of anchors: on the main arms row 0 at the piece's end, row 1 where the corner leaves the main carriageway and row 2 the
    /// corners of a cycle path crossing the mouth at carriageway height (where its edges meet the corners); on the side arm row 0 at
    /// the port and row 1 where a give-way line keeps clear of the main carriageway or the cycle crossing. Across the main arms lie the
    /// carriageway's edges, lane boundaries, median edges and the middles of the profile's own marking strips ("line"). The frame takes
    /// everything from the model once; a changed piece needs a new frame.
    /// </remarks>
    public sealed class OmsiRoadPieceMarkingFrame : IOmsiMarkingFrame
    {
        /// <summary>Lines along the main road are sampled this finely in s and t.</summary>
        private const double RouteStep = 0.25;

        /// <summary>A give-way line keeps this far behind the outer edge of a cycle crossing.</summary>
        public const double CycleCrossingClearance = 0.25;

        /// <summary>A marking strip of the profile closer than this to another place across is that place.</summary>
        private const double SamePlace = 0.05;

        private readonly OmsiRoadPieceLayout layout;
        private readonly OmsiRoadPieceFrame frame;
        private readonly OmsiCrossSectionLayers mainLayers;
        private readonly double sigma;
        private readonly double roadEdge;
        private readonly double sideHalfWidth;
        private readonly double upStation, downStation;
        private readonly double fallbackHeight;
        private readonly List<KeyValuePair<double, string>> mainPlaces;
        private readonly List<KeyValuePair<double, string>> sidePlaces;
        private readonly OmsiSplineProfile mainShown, sideShown;
        private readonly List<OmsiMarkingAnchor> anchors = new List<OmsiMarkingAnchor>();
        private readonly OmsiBuiltSurface built;
        private double stopAlong;

        // The main road's outermost places in t and the side arm's in its across, for where free points may lie.
        private readonly double mainLeast, mainMost, sideLeast, sideMost;

        // The corners' kerb lines and the mouth's outline, points (x, y) in plan; empty where the piece has not both corners.
        private readonly List<List<double[]>> cornerCurves = new List<List<double[]>>();
        private readonly List<double[]> mouthOutline = new List<double[]>();

        /// <summary>The frame of a road piece as it was built, made anew at each call; null when the model was not built.</summary>
        public static OmsiRoadPieceMarkingFrame Of(OmsiRoadPieceModel model)
        {
            return model != null && model.IsBuilt && model.Layout != null && model.Layout.IsBuilt && model.MainShown != null && model.SideShown != null &&
                   model.Mouth != null
                ? new OmsiRoadPieceMarkingFrame(model)
                : null;
        }

        /// <summary>
        /// The frame of a road piece as it was built, made once and kept with the model, for the callers that work on one piece in turn (the
        /// editor lays out its anchors, presets Auto and suggests from the same frame); a model whose meshes are changed afterwards needs
        /// <see cref="Of"/>. Null when the model was not built.
        /// </summary>
        public static OmsiRoadPieceMarkingFrame Shared(OmsiRoadPieceModel model)
        {
            if (model?.MarkingFrame == null)
            {
                var frame = Of(model);
                if (frame == null)
                    return null;
                model.MarkingFrame = frame;
            }
            return model.MarkingFrame;
        }

        /// <summary>For the generator, which builds the markings into the piece before the piece's files are written.</summary>
        internal OmsiRoadPieceMarkingFrame(OmsiRoadPieceModel model)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            layout = model.Layout ?? throw new ArgumentException("The piece has no layout.", nameof(model));
            if (!layout.IsBuilt || model.MainShown == null || model.SideShown == null || model.Mouth == null)
                throw new ArgumentException("The piece was not laid out.", nameof(model));
            frame = layout.Frame;
            mainLayers = model.MainLayers;
            mainShown = model.MainShown;
            sideShown = model.SideShown;
            sigma = model.Mouth.Side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var mainSections = OmsiProfileSections.Of(mainShown);
            var sideSections = OmsiProfileSections.Of(sideShown);
            roadEdge = CarriagewayEdge(mainLayers, sigma) ?? (sigma > 0.0 ? mainSections.RoadRight : mainSections.RoadLeft);
            sideHalfWidth = Math.Max(sideSections.RoadLeft, sideSections.RoadRight);
            fallbackHeight = layout.MainRoadHeight;
            built = new OmsiBuiltSurface(model.Meshes);
            mainPlaces = PlacesOf(mainShown, mainSections);
            sidePlaces = PlacesOf(sideShown, sideSections);
            upStation = frame.MouthStation;
            downStation = frame.MouthStation;
            foreach (var corner in layout.Corners)
                if (corner.Upstream)
                    upStation = Clamp(corner.MainStation);
                else
                    downStation = Clamp(corner.MainStation);
            mainLeast = mainPlaces.Count > 0 ? mainPlaces[0].Key : -mainSections.RoadLeft;
            mainMost = mainPlaces.Count > 0 ? mainPlaces[mainPlaces.Count - 1].Key : mainSections.RoadRight;
            sideLeast = sidePlaces.Count > 0 ? sidePlaces[0].Key : -sideSections.RoadLeft;
            sideMost = sidePlaces.Count > 0 ? sidePlaces[sidePlaces.Count - 1].Key : sideSections.RoadRight;
            EdgeOnAsphalt(mainPlaces, sigma, roadEdge, mainLayers);
            MakeMouthOutline();
            MakeAnchors();
        }

        public OmsiRoadPieceModel Model { get; }

        public int ArmCount => 3;

        public IReadOnlyList<OmsiMarkingAnchor> ArmAnchors => anchors.AsReadOnly();

        /// <summary>The outline of the mouth's carriageway round the corners (<see cref="MakeMouthOutline"/>); empty without both corners.</summary>
        internal IReadOnlyList<double[]> MouthOutline => mouthOutline.AsReadOnly();

        /// <summary>
        /// How far the main carriageway reaches on the mouth's side, in t as seen on that side: the outer edge of the profile's centre
        /// layers, where the piece's mouth starts (verges, cycle paths and parking beside it are not the carriageway); null without any.
        /// </summary>
        internal static double? CarriagewayEdge(OmsiCrossSectionLayers layers, double sigma)
        {
            double? edge = null;
            if (layers != null)
                foreach (var layer in layers.Layers)
                    if (layer.Side == OmsiLayerSide.Centre)
                        edge = Math.Max(edge ?? double.MinValue, sigma > 0.0 ? layer.Right : -layer.Left);
            return edge;
        }

        private double Clamp(double station)
        {
            return Math.Max(0.0, Math.Min(frame.Length, station));
        }

        /// <summary>
        /// The places across a profile in its t, left to right: edges, lane boundaries and median edges as at a star junction, and the
        /// middles of the strips the road builder draws its lines with, on the carriageway and apart from the other places.
        /// </summary>
        private static List<KeyValuePair<double, string>> PlacesOf(OmsiSplineProfile profile, OmsiProfileSections sections)
        {
            var places = OmsiJunctionMarkings.Across(profile, sections);
            var lines = new List<double>();
            foreach (var strip in profile.Strips)
            {
                if (strip.Points.Count < 2 || strip.TextureIndex < 0 || strip.TextureIndex >= profile.Textures.Count)
                    continue;
                var name = System.IO.Path.GetFileName(profile.Textures[strip.TextureIndex].Path ?? string.Empty);
                if (!name.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase))
                    continue;
                double low = double.MaxValue, high = double.MinValue;
                foreach (var point in strip.Points)
                {
                    low = Math.Min(low, point.X);
                    high = Math.Max(high, point.X);
                }
                var middle = (low + high) / 2.0;
                if (middle < -sections.RoadLeft - 0.01 || middle > sections.RoadRight + 0.01)
                    continue;
                if (places.Exists(place => Math.Abs(place.Key - middle) < SamePlace) || lines.Exists(line => Math.Abs(line - middle) < SamePlace))
                    continue;
                lines.Add(middle);
            }
            foreach (var line in lines)
                places.Add(new KeyValuePair<double, string>(line, "line"));
            places.Sort((first, second) => first.Key.CompareTo(second.Key));
            return places;
        }

        /// <summary>
        /// Moves the main road's edge on the mouth's side (its outermost place, an "edge") in to the asphalt's edge
        /// <paramref name="roadEdge"/> where only a verge or shoulder at carriageway height lies beyond it, which the profile's sections
        /// count as road: the broken edge line and lines drawn to that edge belong on the asphalt's edge. Not where a parking lane, a cycle
        /// lane or anything else of <paramref name="layers"/> lies between the asphalt's edge and the outer edge (review of 5dc205a: such a
        /// strip at carriageway height is part of the road the edge line closes off), nor without layers. Only where no other place lies at
        /// or beyond the asphalt's edge, so the places keep their number and order and the anchors their keys; otherwise the places stay as
        /// they are. The free points' reach (<c>mainLeast</c>, <c>mainMost</c>) is not changed.
        /// </summary>
        internal static void EdgeOnAsphalt(List<KeyValuePair<double, string>> places, double sigma, double roadEdge, OmsiCrossSectionLayers layers)
        {
            if (places.Count < 2)
                return;
            var outer = sigma > 0.0 ? places.Count - 1 : 0;
            var inner = sigma > 0.0 ? outer - 1 : 1;
            if (places[outer].Value != "edge" || sigma * places[outer].Key <= roadEdge + SamePlace || sigma * places[inner].Key >= roadEdge - SamePlace)
                return;
            if (!OnlyVergesBetween(layers, sigma, roadEdge, sigma * places[outer].Key))
                return;
            places[outer] = new KeyValuePair<double, string>(sigma * roadEdge, "edge");
        }

        /// <summary>
        /// Whether every layer reaching into the band from <paramref name="near"/> to <paramref name="far"/> (in t as seen on the side
        /// <paramref name="sigma"/>) is a verge or shoulder, and at least one does; false without layers.
        /// </summary>
        internal static bool OnlyVergesBetween(OmsiCrossSectionLayers layers, double sigma, double near, double far)
        {
            if (layers == null)
                return false;
            var any = false;
            foreach (var layer in layers.Layers)
            {
                var low = sigma > 0.0 ? layer.Left : -layer.Right;
                var high = sigma > 0.0 ? layer.Right : -layer.Left;
                if (high <= near + SamePlace || low >= far - SamePlace)
                    continue;
                if (layer.Kind != OmsiLayerKind.Verge && layer.Kind != OmsiLayerKind.Shoulder)
                    return false;
                any = true;
            }
            return any;
        }

        /// <summary>The places of an arm in its own lateral, left to right: the main road's turned round for arm 0.</summary>
        private List<KeyValuePair<double, string>> LateralPlaces(int arm)
        {
            var places = new List<KeyValuePair<double, string>>();
            if (arm == 0)
                for (var index = mainPlaces.Count - 1; index >= 0; index--)
                    places.Add(new KeyValuePair<double, string>(-mainPlaces[index].Key, mainPlaces[index].Value));
            else if (arm == 1)
                places.AddRange(mainPlaces);
            else if (arm == 2)
                places.AddRange(sidePlaces);
            return places;
        }

        public IReadOnlyList<OmsiMarkingPlace> Places(int arm)
        {
            var places = new List<OmsiMarkingPlace>();
            var lateral = LateralPlaces(arm);
            for (var index = 0; index < lateral.Count; index++)
                places.Add(new OmsiMarkingPlace { Lateral = lateral[index].Key, Kind = lateral[index].Value, Index = index });
            return places;
        }

        // ---- Anchors ----

        /// <summary>The side arm's row of give-way anchors along the main carriageway's edge (<see cref="MakeAnchors"/>).</summary>
        internal const int GiveWayArm = 2, GiveWayRow = 1;

        /// <summary>
        /// Whether snapping takes a row of a frame as it slants (<see cref="OmsiMarkingRow"/>): only the give-way row of a road piece's
        /// side arm, which lies along the main carriageway's edge; every other row, the corners of a cycle crossing too, lies at the mean
        /// of its anchors as before (ADR 106, review of 5cd619e).
        /// </summary>
        internal static bool FollowsSlant(IOmsiMarkingFrame frame, int arm, int row)
        {
            return frame is OmsiRoadPieceMarkingFrame && arm == GiveWayArm && row == GiveWayRow;
        }

        private void MakeAnchors()
        {
            var clear = layout.Crossing == null ? GiveWayClearLine() : ClearLine();
            stopAlong = StopAlong(clear);
            // A give-way line lies along the main carriageway's edge, right behind its edge line (Wartelinie behind the Breitstrich,
            // RMS): each anchor of the side arm's row 1 where its place across meets the line it keeps clear of (GiveWayClearLine). Over a
            // sidewalk crossing (Gehwegüberfahrt) the row stays straight across the arm at the farthest of them where they meet the
            // carriageway's edge, as before (ADR 106, hand test E7/E8 and review of 5cd619e).
            var alongEdge = layout.Crossing == null;
            for (var arm = 0; arm < 3; arm++)
            {
                var places = LateralPlaces(arm);
                for (var row = 0; row < 2; row++)
                {
                    var along = arm == 0 ? frame.MouthStation - (row == 0 ? 0.0 : upStation)
                        : arm == 1 ? (row == 0 ? frame.Length : downStation) - frame.MouthStation
                        : row == 0 ? layout.Arm.Length : stopAlong;
                    for (var index = 0; index < places.Count; index++)
                    {
                        var at = along;
                        if (arm == 2 && row == 1 && alongEdge)
                            at = MeetsClearLine(places[index].Key, clear) ?? stopAlong;
                        AddAnchor(arm, row, index, at, places[index].Key, places[index].Value);
                    }
                }
                if (arm < 2)
                    AddCycleCrossingCorners(arm);
            }
        }

        private void AddAnchor(int arm, int row, int index, double along, double lateral, string kind)
        {
            Place(arm, along, lateral, out var x, out var y, out var inward);
            anchors.Add(new OmsiMarkingAnchor
            {
                Arm = arm, Row = row, Index = index, Lateral = lateral, X = x, Y = y, Height = SurfaceHeight(x, y) ?? fallbackHeight, InwardDegrees = inward,
                Kind = kind
            });
        }

        /// <summary>
        /// Row 2 of a main arm: for each cycle path crossing the mouth at carriageway height, the points where its inner and its outer
        /// edge meet the corner on that arm's side (the upstream corner for arm 0, the downstream one for arm 1), left to right.
        /// </summary>
        private void AddCycleCrossingCorners(int arm)
        {
            var found = new List<double[]>();
            foreach (var shape in CycleCrossings())
            {
                var layer = mainLayers?.ByIndex(shape.LayerIndex);
                if (layer == null)
                    continue;
                foreach (var level in new[] { Math.Min(sigma * layer.Left, sigma * layer.Right), Math.Max(sigma * layer.Left, sigma * layer.Right) })
                {
                    OmsiPiecePoint? best = null;
                    foreach (var point in shape.Points)
                    {
                        var shift = sigma * (shape.Shift?.Invoke(point.S) ?? 0.0);
                        if (Math.Abs(sigma * point.T - (level + shift)) > 0.02)
                            continue;
                        if (best == null || (arm == 0 ? point.S < best.Value.S : point.S > best.Value.S))
                            best = point;
                    }
                    if (best.HasValue)
                        found.Add(new[] { best.Value.S, best.Value.T });
                }
            }
            var row = new List<KeyValuePair<double, double>>();
            foreach (var corner in found)
            {
                var along = arm == 0 ? frame.MouthStation - corner[0] : corner[0] - frame.MouthStation;
                var lateral = arm == 0 ? -corner[1] : corner[1];
                if (!row.Exists(other => Math.Abs(other.Value - lateral) < SamePlace))
                    row.Add(new KeyValuePair<double, double>(along, lateral));
            }
            row.Sort((first, second) => first.Value.CompareTo(second.Value));
            for (var index = 0; index < row.Count; index++)
                AddAnchor(arm, 2, index, row[index].Key, row[index].Value, "edge");
        }

        /// <summary>The parts of main layers that cross the mouth at carriageway height: cycle crossings.</summary>
        private IEnumerable<OmsiRoadPieceShape> CycleCrossings()
        {
            foreach (var shape in layout.Shapes)
                if (shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised && !shape.IsLine)
                    yield return shape;
        }

        /// <summary>
        /// The line a give-way line keeps clear of, in t as seen on the mouth's side: the main carriageway's edge or, with a cycle
        /// crossing, its outer edge and <see cref="CycleCrossingClearance"/> beyond. It follows the main road round a bend.
        /// </summary>
        private double ClearLine()
        {
            var clear = roadEdge;
            foreach (var shape in CycleCrossings())
                foreach (var point in shape.Points)
                    clear = Math.Max(clear, sigma * point.T + CycleCrossingClearance);
            return clear;
        }

        /// <summary>
        /// The line the give-way row lies on at a mouth without a sidewalk crossing, in t as seen on the mouth's side: half a give-way
        /// line beyond the outer edge of the edge line across the mouth (<see cref="OmsiRoadPieceMarkings.EdgeMarkingOuter"/>), so the
        /// give-way line starts right behind the broken edge line or the profile's own edge line and does not lie on it (Wartelinie
        /// directly behind the Breitstrich, RMS). It holds without an edge line too, as the row cannot know which lines the user lays:
        /// then the give-way line starts an eighth of a metre behind the carriageway's edge. On a bend it lies further out by as much as
        /// the straight chord of the row would dip in towards the main road (<see cref="ChordDip"/>). With a cycle crossing, the
        /// farther of that and <see cref="ClearLine"/>, its outer edge and <see cref="CycleCrossingClearance"/> beyond, as before.
        /// </summary>
        private double GiveWayClearLine()
        {
            var behindEdgeLine = OmsiRoadPieceMarkings.EdgeMarkingOuter(mainShown, mainLayers, sigma, mainPlaces) +
                                 OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.GiveWayLine).Width / 2.0;
            behindEdgeLine += ChordDip(behindEdgeLine);
            return Math.Max(behindEdgeLine, ClearLine());
        }

        /// <summary>
        /// How far the straight chord between the side arm's outermost places, where they meet the line at <paramref name="clear"/>,
        /// dips in towards the main road at its middle: on a bend on its outer side, about its sagitta. A give-way line between any two
        /// anchors of the row dips less. 0 where it bows away from the main road, or where a place does not meet that line.
        /// </summary>
        private double ChordDip(double clear)
        {
            if (sidePlaces.Count < 2)
                return 0.0;
            var first = sidePlaces[0].Key;
            var last = sidePlaces[sidePlaces.Count - 1].Key;
            var firstAlong = MeetsClearLine(first, clear);
            var lastAlong = MeetsClearLine(last, clear);
            if (!firstAlong.HasValue || !lastAlong.HasValue)
                return 0.0;
            Place(2, firstAlong.Value, first, out var firstX, out var firstY, out _);
            Place(2, lastAlong.Value, last, out var lastX, out var lastY, out _);
            frame.ToCurve((firstX + lastX) / 2.0, (firstY + lastY) / 2.0, out _, out var t);
            return Math.Max(0.0, clear - sigma * t);
        }

        /// <summary>
        /// How far along the side arm a place across it meets the line a give-way line keeps clear of; never beyond the port. Null
        /// where it does not meet it within the arm's length either way.
        /// </summary>
        private double? MeetsClearLine(double lateral, double clear)
        {
            double Beyond(double along)
            {
                Place(2, along, lateral, out var x, out var y, out _);
                frame.ToCurve(x, y, out _, out var t);
                return sigma * t - clear;
            }
            var length = layout.Arm.Length;
            double low = -length, high = length;
            if (Beyond(high) < 0.0 || Beyond(low) >= 0.0)
                return null;
            for (var step = 0; step < 60; step++)
            {
                var middle = (low + high) / 2.0;
                if (Beyond(middle) < 0.0)
                    low = middle;
                else
                    high = middle;
            }
            return Math.Min(length, high);
        }

        /// <summary>
        /// The farthest along the side arm any place across it meets the line a give-way line keeps clear of (<see cref="ClearLine"/>);
        /// never beyond the port. The row over a sidewalk crossing lies there, and the reach of arrows on the side arm counts from it.
        /// </summary>
        private double StopAlong(double clear)
        {
            var length = layout.Arm.Length;
            var farthest = double.NegativeInfinity;
            foreach (var place in sidePlaces)
            {
                var meets = MeetsClearLine(place.Key, clear);
                if (meets.HasValue)
                    farthest = Math.Max(farthest, meets.Value);
                else
                {
                    // Beyond the line all the way: the place counts from the arm's far end inwards, as before.
                    Place(2, -length, place.Key, out var x, out var y, out _);
                    frame.ToCurve(x, y, out _, out var t);
                    if (sigma * t - clear >= 0.0)
                        farthest = Math.Max(farthest, -length);
                }
            }
            return double.IsNegativeInfinity(farthest) ? 0.0 : Math.Min(length, farthest);
        }

        /// <summary>
        /// The corners' kerb lines and the outline of the mouth's carriageway: along the main carriageway's edge from the upstream corner
        /// to the downstream one, round the downstream corner, along the side carriageway's edge to the port, across the port and back
        /// along the other edge and round the upstream corner.
        /// </summary>
        private void MakeMouthOutline()
        {
            OmsiRoadPieceCornerLayout up = null, down = null;
            foreach (var corner in layout.Corners)
            {
                if (corner.Curve.Count < 2)
                    continue;
                var line = new List<double[]>(corner.Curve.Count);
                foreach (var point in corner.Curve)
                    line.Add(new[] { point.X, point.Y });
                cornerCurves.Add(line);
                if (corner.Upstream)
                    up = corner;
                else
                    down = corner;
            }
            if (up == null || down == null)
                return;
            var upFoot = up.Curve[0];
            var downFoot = down.Curve[0];
            frame.ToCurve(upFoot.X, upFoot.Y, out var upS, out var upT);
            frame.ToCurve(downFoot.X, downFoot.Y, out var downS, out var downT);
            mouthOutline.Add(new[] { upFoot.X, upFoot.Y });
            var count = Math.Max(1, OmsiRoadPieceLayout.StepCount(Math.Abs(downS - upS) / RouteStep));
            for (var step = 1; step < count; step++)
            {
                var share = (double)step / count;
                frame.ToLocal(upS + (downS - upS) * share, upT + (downT - upT) * share, out var x, out var y);
                mouthOutline.Add(new[] { x, y });
            }
            foreach (var point in down.Curve)
                mouthOutline.Add(new[] { point.X, point.Y });
            // Across the port, but never nearer than where the corners end: on a short arm the port may lie before a corner's end, and
            // going back to it would fold the outline over itself.
            var ends = new[] { down.Curve[down.Curve.Count - 1], up.Curve[up.Curve.Count - 1] };
            var port = layout.Arm.Length;
            var acrossEnds = new double[ends.Length];
            for (var index = 0; index < ends.Length; index++)
            {
                if (!LocateOn(2, ends[index].X, ends[index].Y, out var endAlong, out acrossEnds[index]))
                {
                    // Without the corners' ends on the side arm there is no outline; the arms' bands still take points.
                    mouthOutline.Clear();
                    return;
                }
                port = Math.Max(port, endAlong);
            }
            foreach (var across in acrossEnds)
            {
                Place(2, port, across, out var x, out var y, out _);
                mouthOutline.Add(new[] { x, y });
            }
            for (var index = up.Curve.Count - 1; index >= 1; index--)
                mouthOutline.Add(new[] { up.Curve[index].X, up.Curve[index].Y });
        }

        // ---- Where free points lie ----

        /// <summary>
        /// On the main road's band (between the piece's ends, across its outermost places and <paramref name="reach"/> beyond, over the
        /// mouth too), in the mouth's carriageway round the corners (<see cref="MakeMouthOutline"/>) or within reach of it, or on the side
        /// arm's band (from <paramref name="reach"/> inside the mouth point to the port, across its outermost places and reach beyond).
        /// </summary>
        public bool OnCarriageway(double x, double y, double reach)
        {
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            reach = double.IsNaN(reach) || reach < 0.0 ? 0.0 : reach;
            frame.ToCurve(x, y, out var s, out var t);
            if (s >= 0.0 && s <= frame.Length && t >= mainLeast - reach && t <= mainMost + reach)
                return true;
            LocateOn(2, x, y, out var along, out var across);
            if (along >= -reach && along <= layout.Arm.Length && across >= sideLeast - reach && across <= sideMost + reach)
                return true;
            return OmsiMarkingOutline.InOrNear(mouthOutline, x, y, reach);
        }

        /// <summary>
        /// The nearest point on a corner's kerb line or on the main carriageway's edge on the mouth's side (between the piece's ends),
        /// which lies before a verge at carriageway height where the main road's outermost place does not.
        /// </summary>
        public bool NearestEdge(double x, double y, double reach, out double edgeX, out double edgeY, out double directionX, out double directionY)
        {
            edgeX = edgeY = directionX = directionY = 0.0;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y) || double.IsNaN(reach) || reach < 0.0)
                return false;
            var best = double.MaxValue;
            foreach (var curve in cornerCurves)
                if (OmsiMarkingOutline.Nearest(curve, x, y, reach, out var distance, out var footX, out var footY, out var alongX, out var alongY) && distance < best)
                {
                    best = distance;
                    edgeX = footX;
                    edgeY = footY;
                    directionX = alongX;
                    directionY = alongY;
                }
            frame.ToCurve(x, y, out var s, out var t);
            var edgeT = sigma * roadEdge;
            if (s >= 0.0 && s <= frame.Length && Math.Abs(t - edgeT) <= reach && Math.Abs(t - edgeT) < best)
            {
                best = Math.Abs(t - edgeT);
                frame.ToLocal(s, edgeT, out edgeX, out edgeY);
                frame.ToLocal(s + 1.0, edgeT, out var aheadX, out var aheadY);
                var length = Math.Sqrt((aheadX - edgeX) * (aheadX - edgeX) + (aheadY - edgeY) * (aheadY - edgeY));
                directionX = (aheadX - edgeX) / length;
                directionY = (aheadY - edgeY) / length;
            }
            return best <= reach;
        }

        // ---- Placing and locating ----

        /// <summary>
        /// Arm 0 and 1 along the main road from the mouth's station (s), across in t, both as seen leaving the piece; arm 2 along the
        /// side arm's axis from the mouth point, across right of it.
        /// </summary>
        public bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees)
        {
            x = y = inwardDegrees = 0.0;
            if (arm < 0 || arm > 2 || double.IsNaN(along) || double.IsInfinity(along) || double.IsNaN(across) || double.IsInfinity(across))
                return false;
            if (arm == 2)
            {
                var directionX = layout.Arm.DirectionX;
                var directionY = layout.Arm.DirectionY;
                // Right of the direction (dx, dy) in plan is (dy, -dx).
                x = along * directionX + across * directionY;
                y = along * directionY - across * directionX;
                inwardDegrees = Math.Atan2(directionX, directionY) * 180.0 / Math.PI + 180.0;
                return true;
            }
            var s = arm == 0 ? frame.MouthStation - along : frame.MouthStation + along;
            var t = arm == 0 ? -across : across;
            frame.ToLocal(s, t, out x, out y);
            inwardDegrees = CourseDegrees(s) + (arm == 0 ? 0.0 : 180.0);
            return true;
        }

        /// <summary>The main road's course at a station, in degrees clockwise from the piece's y.</summary>
        private double CourseDegrees(double s)
        {
            return frame.Radius == 0.0 ? 0.0 : (s - frame.MouthStation) / frame.Radius * 180.0 / Math.PI;
        }

        public bool LocateOn(int arm, double x, double y, out double along, out double across)
        {
            along = across = 0.0;
            if (arm < 0 || arm > 2 || double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            if (arm == 2)
            {
                along = x * layout.Arm.DirectionX + y * layout.Arm.DirectionY;
                across = x * layout.Arm.DirectionY - y * layout.Arm.DirectionX;
                return true;
            }
            frame.ToCurve(x, y, out var s, out var t);
            along = arm == 0 ? frame.MouthStation - s : s - frame.MouthStation;
            across = arm == 0 ? -t : t;
            return true;
        }

        /// <summary>
        /// The band rule of a star junction, as it fits a piece: on the side arm where the point lies beyond the main carriageway's edge
        /// on the mouth's side, in the mouth or the side arm's corridor; else on arm 0 before the mouth's station and on arm 1 from it.
        /// </summary>
        public bool Locate(double x, double y, out int arm, out double along, out double across)
        {
            arm = -1;
            along = across = 0.0;
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return false;
            frame.ToCurve(x, y, out var s, out var t);
            arm = InMouth(x, y, s, t) ? 2 : s < frame.MouthStation ? 0 : 1;
            return LocateOn(arm, x, y, out along, out across);
        }

        /// <summary>
        /// True for a point beyond the main carriageway's edge on the mouth's side, between the corners or in the side arm's corridor
        /// (its carriageway and <see cref="OmsiJunctionMarkings.LargestSnapMeters"/> either side).
        /// </summary>
        private bool InMouth(double x, double y, double s, double t)
        {
            if (sigma * t <= roadEdge + 1e-9)
                return false;
            if (s > upStation && s < downStation)
                return true;
            LocateOn(2, x, y, out var along, out var across);
            return along > 0.0 && Math.Abs(across) <= sideHalfWidth + OmsiJunctionMarkings.LargestSnapMeters;
        }

        // ---- Ways and surface ----

        /// <summary>
        /// Between two anchors or crossings on the main arms 0 and 1 the line runs straight in curve coordinates, t changing evenly
        /// over s, so it keeps its distance from the edge round a bend; null otherwise.
        /// </summary>
        /// <remarks>
        /// A line's <see cref="OmsiMarkingLine.Curvature"/> does not apply here, between the main arms of a piece: the line follows the
        /// main road, as its lane does. The value stays stored with the line and applies again should it end elsewhere; the editor hides
        /// its control for such lines (ADR 106, stage E8).
        /// </remarks>
        public List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            if (from == null || to == null || from.IsCrossing || to.IsCrossing || from.IsFree || to.IsFree || from.Arm < 0 || from.Arm > 1 ||
                to.Arm < 0 || to.Arm > 1)
                return null;
            frame.ToCurve(from.X, from.Y, out var fromS, out var fromT);
            frame.ToCurve(to.X, to.Y, out var toS, out var toT);
            var span = Math.Max(Math.Abs(toS - fromS), Math.Abs(toT - fromT));
            var count = Math.Max(1, OmsiRoadPieceLayout.StepCount(span / RouteStep));
            var points = new List<double[]>(count + 1) { new[] { from.X, from.Y, from.Height } };
            for (var step = 1; step < count; step++)
            {
                var share = (double)step / count;
                frame.ToLocal(fromS + (toS - fromS) * share, fromT + (toT - fromT) * share, out var x, out var y);
                points.Add(new[] { x, y, from.Height + (to.Height - from.Height) * share });
            }
            points.Add(new[] { to.X, to.Y, to.Height });
            return points;
        }

        /// <summary>
        /// The carriageway as built. Where the piece's own surfaces lie under the point, of those below a kerb's top (<see cref="KerbTop"/>
        /// above the carriageway's computed height) the one nearest that height, so the markings lie exactly on the triangles drawn, also
        /// where these leave the computed height by more than <see cref="BuiltReach"/> (a ramp the triangles cut across); a kerb, a
        /// sidewalk or an island stands higher and is never the carriageway. Elsewhere, such as half a line's width beyond the
        /// carriageway's edge or over a gap in the surfaces, the computed height itself, counted in <see cref="ComputedHeightPlaces"/>:
        /// in the mouth and on the side arm the mouth's surface (<see cref="OmsiRoadPieceLayout.SurfaceAt"/>, with a sidewalk crossing as
        /// lowered there), else the main road's surface with the carriageway's own profile height, running on flat beyond its edges.
        /// </summary>
        public double? SurfaceHeight(double x, double y)
        {
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
                return null;
            frame.ToCurve(x, y, out var s, out var t);
            var carriageway = InMouth(x, y, s, t) ? layout.SurfaceAt(x, y) : frame.SurfaceHeight(s, t) + CarriagewayHeight(t);
            // A surface within BuiltReach, where there is one, is nearer than any beyond it.
            var onBuilt = built.NearestBelow(x, y, carriageway, carriageway + KerbTop);
            if (onBuilt.HasValue)
                return onBuilt;
            computedPlaces.Add((long)Math.Round(x * 100.0) * 2000003L + (long)Math.Round(y * 100.0));
            return carriageway;
        }

        /// <summary>Where the piece is built as laid out, the surface under a point lies this near the carriageway's computed height.</summary>
        public const double BuiltReach = 0.025;

        /// <summary>
        /// A surface built this far above the carriageway's computed height or more is a kerb or stands on one. By the rule that tells a
        /// raised layer from the carriageway, a rise of more than <see cref="OmsiCrossSectionLayers.KerbRise"/> is a kerb; a lowered kerb
        /// (<see cref="OmsiRoadPieceCrossing.LoweredRise"/>, as much) is driven over and keeps the markings that cross it. Half a
        /// centimetre more allows for the surface as built leaving the computed height, as at a ramp the triangles cut across.
        /// </summary>
        public const double KerbTop = OmsiCrossSectionLayers.KerbRise + 0.005;

        private readonly HashSet<long> computedPlaces = new HashSet<long>();

        /// <summary>
        /// How many places, to a centimetre, <see cref="SurfaceHeight"/> gave the computed height because nothing is built under them
        /// below a kerb's top, since the frame was made or <see cref="ForgetComputedHeights"/> was called. A finding, not an error:
        /// beyond the carriageway's edge it is expected, within it a gap in the piece's surfaces.
        /// </summary>
        public int ComputedHeightPlaces => computedPlaces.Count;

        /// <summary>Starts <see cref="ComputedHeightPlaces"/> again, such as after the anchors, which lie on the carriageway's edges too.</summary>
        public void ForgetComputedHeights()
        {
            computedPlaces.Clear();
        }

        /// <summary>
        /// The main carriageway's profile height at t: within a carriageway layer, or beside them at the nearest one's edge, the lowest
        /// strip of the profile there. The road's own line strips lie above the asphalt and kerb faces stand at its edges, so the lowest
        /// strip a millimetre inside the layer is the asphalt the markings lie on.
        /// </summary>
        private double CarriagewayHeight(double t)
        {
            OmsiCrossSectionLayer nearest = null;
            var nearestDistance = double.MaxValue;
            if (mainLayers != null)
                foreach (var layer in mainLayers.Layers)
                {
                    if (layer.Kind != OmsiLayerKind.Carriageway || layer.Width < 0.01)
                        continue;
                    var distance = t < layer.Left ? layer.Left - t : t > layer.Right ? t - layer.Right : 0.0;
                    if (distance < nearestDistance)
                    {
                        nearest = layer;
                        nearestDistance = distance;
                    }
                }
            if (nearest == null)
                return fallbackHeight;
            var at = Math.Max(nearest.Left + 0.001, Math.Min(nearest.Right - 0.001, t));
            var lowest = double.PositiveInfinity;
            foreach (var strip in mainShown.Strips)
                for (var index = 1; index < strip.Points.Count; index++)
                {
                    var a = strip.Points[index - 1];
                    var b = strip.Points[index];
                    if (Math.Abs(b.X - a.X) < 1e-6 || at < Math.Min(a.X, b.X) || at > Math.Max(a.X, b.X))
                        continue;
                    lowest = Math.Min(lowest, a.Height + (b.Height - a.Height) * (at - a.X) / (b.X - a.X));
                }
            return double.IsPositiveInfinity(lowest) ? nearest.Height : lowest;
        }

        /// <summary>
        /// A lane between two anchors of an arm runs into the piece when it travels towards it: on arm 0 with the main road, on arm 1
        /// against it, on the side arm against the side road; true where the profile names no lane there.
        /// </summary>
        public bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
        {
            if (from == null || to == null || from.Arm < 0 || from.Arm > 2)
                return true;
            var profile = from.Arm == 2 ? sideShown : mainShown;
            var middle = (from.Lateral + to.Lateral) / 2.0;
            if (from.Arm == 0)
                middle = -middle;
            OmsiSplineLane nearest = null;
            foreach (var lane in profile.Lanes)
                if (lane.Kind == 0 && Math.Abs(lane.X - middle) <= OmsiJunctionMarkings.HalfWidth(lane) &&
                    (nearest == null || Math.Abs(lane.X - middle) < Math.Abs(nearest.X - middle)))
                    nearest = lane;
            if (nearest == null || nearest.Direction == 2)
                return true;
            return from.Arm == 0 ? nearest.Direction == 0 : nearest.Direction == 1;
        }

        /// <summary><see cref="OmsiJunctionMarkings.ArrowReachMeters"/> beyond the arm's end of the piece, measured from its row 1.</summary>
        public double ArrowReach(int arm)
        {
            var beyond = arm == 0 ? upStation : arm == 1 ? frame.Length - downStation : arm == 2 ? layout.Arm.Length - stopAlong : 0.0;
            return OmsiJunctionMarkings.ArrowReachMeters + Math.Max(0.0, beyond);
        }
    }

    /// <summary>
    /// The surfaces of a built object seen from above, to find their heights under a point quickly: every flat triangle but those of
    /// the editor's own markings (textures <c>MapWorks_marking*</c>), in cells of a metre in plan. Textures that cut or blend with their
    /// alpha count as well: a carriageway may use one, and the road builder's dashed lines lie on the asphalt, which is nearer the
    /// carriageway's height. Positions are in the model's frame: x right, height, y forward.
    /// </summary>
    internal sealed class OmsiBuiltSurface
    {
        private const double CellSize = 1.0;

        private readonly List<double[]> triangles = new List<double[]>();
        private readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();

        public OmsiBuiltSurface(IEnumerable<OmsiGeneratedMesh> meshes)
        {
            foreach (var mesh in meshes)
            {
                if (mesh == null || (mesh.Texture ?? string.Empty).StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase))
                    continue;
                var p = mesh.Positions;
                for (var index = 0; index + 2 < mesh.Triangles.Count; index += 3)
                {
                    int a = mesh.Triangles[index] * 3, b = mesh.Triangles[index + 1] * 3, c = mesh.Triangles[index + 2] * 3;
                    var triangle = new[] { p[a], p[a + 2], p[a + 1], p[b], p[b + 2], p[b + 1], p[c], p[c + 2], p[c + 1] };
                    // Upright faces, such as a kerb's, have no height to give from above.
                    if (Math.Abs((triangle[3] - triangle[0]) * (triangle[7] - triangle[1]) - (triangle[6] - triangle[0]) * (triangle[4] - triangle[1])) < 1e-9)
                        continue;
                    var number = triangles.Count;
                    triangles.Add(triangle);
                    var lowX = Cell(Math.Min(triangle[0], Math.Min(triangle[3], triangle[6])));
                    var highX = Cell(Math.Max(triangle[0], Math.Max(triangle[3], triangle[6])));
                    var lowY = Cell(Math.Min(triangle[1], Math.Min(triangle[4], triangle[7])));
                    var highY = Cell(Math.Max(triangle[1], Math.Max(triangle[4], triangle[7])));
                    for (var cellX = lowX; cellX <= highX; cellX++)
                        for (var cellY = lowY; cellY <= highY; cellY++)
                        {
                            var key = Key(cellX, cellY);
                            if (!cells.TryGetValue(key, out var list))
                                cells[key] = list = new List<int>();
                            list.Add(number);
                        }
                }
            }
        }

        private static long Cell(double value)
        {
            return (long)Math.Floor(value / CellSize);
        }

        private static long Key(long cellX, long cellY)
        {
            return cellX * 2000003L + cellY;
        }

        /// <summary>
        /// Of the surfaces under a point lower than <paramref name="below"/>, the height nearest <paramref name="near"/>; null without
        /// such a surface.
        /// </summary>
        public double? NearestBelow(double x, double y, double near, double below)
        {
            if (!cells.TryGetValue(Key(Cell(x), Cell(y)), out var list))
                return null;
            double? best = null;
            foreach (var number in list)
            {
                var t = triangles[number];
                var determinant = (t[4] - t[7]) * (t[0] - t[6]) + (t[6] - t[3]) * (t[1] - t[7]);
                var first = ((t[4] - t[7]) * (x - t[6]) + (t[6] - t[3]) * (y - t[7])) / determinant;
                var second = ((t[7] - t[1]) * (x - t[6]) + (t[0] - t[6]) * (y - t[7])) / determinant;
                var third = 1.0 - first - second;
                const double edge = -1e-9;
                if (first < edge || second < edge || third < edge)
                    continue;
                var height = first * t[2] + second * t[5] + third * t[8];
                if (height < below && (!best.HasValue || Math.Abs(height - near) < Math.Abs(best.Value - near)))
                    best = height;
            }
            return best;
        }
    }
}
