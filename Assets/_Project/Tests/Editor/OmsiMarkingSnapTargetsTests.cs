using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Snap targets worked out once for dragging a free marking point (<see cref="OmsiJunctionMarkings.SnapTargets"/>): snapping
    /// with them gives exactly what snapping with the frame and the set gives, at star junctions and at road pieces, and the
    /// anchors with their crossings kept are those worked out afresh after a point moved.
    /// </summary>
    public sealed class OmsiMarkingSnapTargetsTests
    {
        private const string ProfilePath = @"Splines\Test\road.sli";

        // An 8 m carriageway at 0.1 m with a lane each way, 2 m either side of the spline, and pavements beyond.
        private const string Profile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-7\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.1\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-4\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n4\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.1\r\n0\r\n0.2\r\n[profilepnt]\r\n4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n7\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-5.5\r\n0.25\r\n1\r\n2\r\n[path]\r\n0\r\n-2\r\n0.1\r\n3.6\r\n1\r\n[path]\r\n0\r\n2\r\n0.1\r\n3.6\r\n0\r\n[path]\r\n1\r\n5.5\r\n0.25\r\n1\r\n2\r\n";

        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const string LinedStreet = "walk 2.5 right=solid | drive 3.25 back | drive 3.25 right=solid | walk 2.5";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";

        private static readonly double[] Tolerances = { 0.3, OmsiJunctionMarkings.LargestSnapMeters };

        /// <summary>A four-way star junction, arms north, east, south and west.</summary>
        private static IOmsiMarkingFrame Star()
        {
            var arms = new[] { 0.0, 90.0, 180.0, 270.0 }.Select(heading => new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = ProfilePath, Profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), ProfilePath)
            });
            return new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(arms, null));
        }

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        /// <summary>A road piece on a bend with a side road joining it at a right angle.</summary>
        private static IOmsiMarkingFrame RoadPiece()
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = 0, EndStation = 80 };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = 40, Side = OmsiRoadPieceSide.Right, AngleDegrees = 90, ProfilePath = SidePath });
            var spline = new OmsiSplineRecord
            {
                LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = 100, RadiusMeters = 150,
                GradientStartPercent = 2, GradientEndPercent = 2
            };
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(LinedStreet), Sli(NarrowSide), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            Assert.IsNotNull(frame);
            return frame;
        }

        /// <summary>
        /// Markings that use everything snapping looks at: lines between arm anchors that cross, free points (one keeping a
        /// place, one set freely, a second point under a key already taken), lines between points, from a point to a
        /// crossing and from a crossing to an arm anchor, and a line whose point is gone.
        /// </summary>
        private static OmsiMarkingSet Markings(IOmsiMarkingFrame frame)
        {
            var set = new OmsiMarkingSet();
            var anchors = frame.ArmAnchors;
            var count = anchors.Count;
            for (var index = 0; index < count && set.Lines.Count < 10; index++)
            {
                var from = anchors[index];
                var to = anchors[(index + count / 2 + index % 3) % count];
                if (from.Arm == to.Arm || set.Lines.Any(line => line.From == to.Key && line.To == from.Key))
                    continue;
                set.Lines.Add(new OmsiMarkingLine { From = from.Key, To = to.Key, Style = OmsiMarkingStyle.LaneBoundary });
            }
            var key = 0;
            for (var arm = 0; arm < frame.ArmCount; arm++)
            {
                var places = frame.Places(arm);
                set.Points.Add(new OmsiMarkingPoint { Key = "p" + key++, Arm = arm, Along = 2.0, Across = 0.7 });
                set.Points.Add(new OmsiMarkingPoint
                {
                    Key = "p" + key++, Arm = arm, Along = 6.0, Across = places.Count > 0 ? places[0].Lateral : 1.0,
                    SnapPlace = places.Count > 0 ? OmsiMarkingPlace.KeyOf(places, 0) : null
                });
                set.Lines.Add(new OmsiMarkingLine { From = "p" + (key - 2), To = "p" + (key - 1), Style = OmsiMarkingStyle.LaneLine });
            }
            // A second point under a key already taken: left out of the anchors, and the first keeps its place.
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = 9.0, Across = 0.0, SnapPlace = "laneC0" });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p99", Style = OmsiMarkingStyle.LaneLine });

            var crossings = OmsiJunctionMarkings.AllAnchors(frame, set).Where(anchor => anchor.IsCrossing).ToList();
            Assert.Greater(crossings.Count, 2, "The lines between the arms should cross.");
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = crossings[0].Key, Style = OmsiMarkingStyle.LaneBoundary });
            set.Lines.Add(new OmsiMarkingLine { From = crossings[1].Key, To = anchors[0].Key, Style = OmsiMarkingStyle.LaneBoundary });
            return set;
        }

        /// <summary>Where to try snapping: a grid over the frame, beside every anchor and beside the middle of every line.</summary>
        private static List<double[]> Probes(IOmsiMarkingFrame frame, OmsiMarkingSet set)
        {
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);
            var probes = new List<double[]>();
            double left = anchors.Min(anchor => anchor.X) - 3.0, right = anchors.Max(anchor => anchor.X) + 3.0;
            double bottom = anchors.Min(anchor => anchor.Y) - 3.0, top = anchors.Max(anchor => anchor.Y) + 3.0;
            const int steps = 18;
            for (var column = 0; column <= steps; column++)
                for (var row = 0; row <= steps; row++)
                    probes.Add(new[] { left + (right - left) * column / steps, bottom + (top - bottom) * row / steps });
            foreach (var anchor in anchors)
            {
                probes.Add(new[] { anchor.X + 0.1, anchor.Y - 0.05 });
                probes.Add(new[] { anchor.X - 0.4, anchor.Y + 0.2 });
            }
            foreach (var line in set.Lines)
            {
                var path = OmsiJunctionMarkings.Path(frame, anchors, line);
                if (path == null)
                    continue;
                var a = path[path.Count / 2 - 1];
                var b = path[path.Count / 2];
                var dx = b[0] - a[0];
                var dy = b[1] - a[1];
                var length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-6)
                    continue;
                var middleX = (a[0] + b[0]) / 2.0;
                var middleY = (a[1] + b[1]) / 2.0;
                probes.Add(new[] { middleX - dy / length * 0.2, middleY + dx / length * 0.2 });
                probes.Add(new[] { middleX + dy / length * 0.6, middleY - dx / length * 0.6 });
            }
            return probes;
        }

        private static void AssertSame(OmsiMarkingSnap expected, OmsiMarkingSnap actual, string where)
        {
            Assert.AreEqual(expected.Valid, actual.Valid, where);
            Assert.AreEqual(expected.Arm, actual.Arm, where);
            Assert.AreEqual(expected.Along, actual.Along, where);
            Assert.AreEqual(expected.Across, actual.Across, where);
            Assert.AreEqual(expected.X, actual.X, where);
            Assert.AreEqual(expected.Y, actual.Y, where);
            Assert.AreEqual(expected.Height, actual.Height, where);
            Assert.AreEqual(expected.SnappedTo, actual.SnappedTo, where);
            Assert.AreEqual(expected.SnapPlace, actual.SnapPlace, where);
            Assert.AreEqual(expected.AnchorKey, actual.AnchorKey, where);
        }

        /// <summary>
        /// Snapping as it was before snap targets, word for word through the public calls, with the anchors as
        /// <see cref="OmsiJunctionMarkings.AllAnchors(IOmsiMarkingFrame, OmsiMarkingSet)"/> works them out with all points, and
        /// the paths of the set's lines laid through them by <see cref="OmsiJunctionMarkings.Path(IOmsiMarkingFrame, IReadOnlyList{OmsiMarkingAnchor}, OmsiMarkingLine)"/>.
        /// Both used to be worked out at every call; they do not depend on where the point is, so the reference works them
        /// out once per set to keep the test quick. The reference the targets are held to.
        /// </summary>
        private sealed class Reference
        {
            public Reference(IOmsiMarkingFrame frame, OmsiMarkingSet set)
            {
                Anchors = set == null ? new List<OmsiMarkingAnchor>(frame.ArmAnchors) : OmsiJunctionMarkings.AllAnchors(frame, set);
                Paths = set == null ? new List<List<double[]>>() : set.Lines.Select(line => line == null ? null : OmsiJunctionMarkings.Path(frame, Anchors, line)).ToList();
            }

            public List<OmsiMarkingAnchor> Anchors { get; }
            public List<List<double[]>> Paths { get; }
        }

        private static OmsiMarkingSnap SnapAsBefore(IOmsiMarkingFrame frame, OmsiMarkingSet set, Reference reference, double x, double y, bool free,
            double toleranceMeters)
        {
            var snap = new OmsiMarkingSnap();
            if (!frame.Locate(x, y, out var arm, out var along, out var across))
                return snap;
            if (!free)
            {
                var reach = double.IsNaN(toleranceMeters) || toleranceMeters < 0.0 ? 0.0 : toleranceMeters;
                var anchors = reference.Anchors;
                OmsiMarkingAnchor anchor = null;
                var nearestDistance = reach * reach;
                foreach (var each in anchors)
                {
                    var distance = (each.X - x) * (each.X - x) + (each.Y - y) * (each.Y - y);
                    if (distance <= nearestDistance && (anchor == null || distance < nearestDistance))
                    {
                        anchor = each;
                        nearestDistance = distance;
                    }
                }
                if (anchor != null)
                    return OnAnchorAsBefore(frame, set, anchor);
                var places = frame.Places(arm);
                var nearestPlace = -1;
                for (var index = 0; index < places.Count; index++)
                    if (Math.Abs(places[index].Lateral - across) <= reach &&
                        (nearestPlace < 0 || Math.Abs(places[index].Lateral - across) < Math.Abs(places[nearestPlace].Lateral - across)))
                        nearestPlace = index;
                if (nearestPlace >= 0)
                {
                    across = places[nearestPlace].Lateral;
                    snap.SnappedTo = places[nearestPlace].Kind;
                    snap.SnapPlace = OmsiMarkingPlace.KeyOf(places, nearestPlace);
                    var row = NearestRowAsBefore(frame, arm, along, across, reach);
                    along = row ?? Math.Round(along / OmsiJunctionMarkings.AlongStep, MidpointRounding.AwayFromZero) * OmsiJunctionMarkings.AlongStep;
                }
                else
                {
                    // Since the review of 5cd619e: off every place, onto the nearest of an edge of the frame's own (a kerb round a corner,
                    // the asphalt's edge), a row and a line, the edge, then the row, then the line of equally near ones.
                    string kind = null;
                    var best = double.MaxValue;
                    int bestArm = arm;
                    double bestAlong = along, bestAcross = across;
                    if (frame.NearestEdge(x, y, reach, out var edgeX, out var edgeY, out _, out _) &&
                        frame.Locate(edgeX, edgeY, out var edgeArm, out var edgeAlong, out var edgeAcross))
                    {
                        kind = "edge";
                        best = Math.Sqrt((edgeX - x) * (edgeX - x) + (edgeY - y) * (edgeY - y));
                        bestArm = edgeArm;
                        bestAlong = edgeAlong;
                        bestAcross = edgeAcross;
                    }
                    // Since the review of 0b621c1 the row's distance is measured in the plane, square to the row at the place across.
                    if (NearestRowInPlaneAsBefore(frame, arm, across, x, y, reach, out var rowAlong, out var rowDistance) && rowDistance < best)
                    {
                        kind = "row";
                        best = rowDistance;
                        bestArm = arm;
                        bestAlong = rowAlong;
                        bestAcross = across;
                    }
                    int lineArm = arm;
                    double lineAlong = along, lineAcross = across;
                    if (OnMarkingAsBefore(frame, set, reference.Paths, x, y, reach, out var lineDistance, ref lineArm, ref lineAlong, ref lineAcross) &&
                        lineDistance < best)
                    {
                        kind = "marking";
                        bestArm = lineArm;
                        bestAlong = lineAlong;
                        bestAcross = lineAcross;
                    }
                    if (kind == null)
                        along = Math.Round(along / OmsiJunctionMarkings.AlongStep, MidpointRounding.AwayFromZero) * OmsiJunctionMarkings.AlongStep;
                    else
                    {
                        snap.SnappedTo = kind;
                        arm = bestArm;
                        along = bestAlong;
                        across = bestAcross;
                    }
                }
            }
            if (!frame.Place(arm, along, across, out var placedX, out var placedY, out _))
                return new OmsiMarkingSnap();
            var height = frame.SurfaceHeight(placedX, placedY) ?? NearestHeightAsBefore(frame.ArmAnchors, arm, placedX, placedY);
            if (!height.HasValue)
                return new OmsiMarkingSnap();
            snap.Valid = true;
            snap.Arm = arm;
            snap.Along = along;
            snap.Across = across;
            snap.X = placedX;
            snap.Y = placedY;
            snap.Height = height.Value;
            return snap;
        }

        private static OmsiMarkingSnap OnAnchorAsBefore(IOmsiMarkingFrame frame, OmsiMarkingSet set, OmsiMarkingAnchor anchor)
        {
            var snap = new OmsiMarkingSnap();
            int arm;
            double along;
            double across;
            if (anchor.Arm >= 0)
            {
                arm = anchor.Arm;
                if (!frame.LocateOn(arm, anchor.X, anchor.Y, out along, out across))
                    return snap;
            }
            else if (!frame.Locate(anchor.X, anchor.Y, out arm, out along, out across))
                return snap;
            if (anchor.IsFree)
                snap.SnapPlace = set?.Points.Find(point => point != null && string.Equals(point.Key, anchor.Key, StringComparison.Ordinal))?.SnapPlace;
            else if (anchor.Row >= 0)
            {
                var places = frame.Places(arm);
                for (var index = 0; index < places.Count; index++)
                    if (places[index].Index == anchor.Index && Math.Abs(places[index].Lateral - anchor.Lateral) <= OmsiMarkingPlace.OnAxis)
                        snap.SnapPlace = OmsiMarkingPlace.KeyOf(places, index);
            }
            var height = anchor.Height;
            if (anchor.IsCrossing)
            {
                var onArm = frame.SurfaceHeight(anchor.X, anchor.Y) ?? NearestHeightAsBefore(frame.ArmAnchors, arm, anchor.X, anchor.Y);
                if (!onArm.HasValue)
                    return snap;
                height = onArm.Value;
            }
            snap.Valid = true;
            snap.SnappedTo = "anchor";
            snap.AnchorKey = anchor.Key;
            snap.Arm = arm;
            snap.Along = along;
            snap.Across = across;
            snap.X = anchor.X;
            snap.Y = anchor.Y;
            snap.Height = height;
            return snap;
        }

        /// <summary>The rows of an arm by row number, each as its anchors' (across, along).</summary>
        private static SortedDictionary<int, List<double[]>> RowsAsBefore(IOmsiMarkingFrame frame, int arm)
        {
            var rows = new SortedDictionary<int, List<double[]>>();
            foreach (var anchor in frame.ArmAnchors)
            {
                if (anchor.Arm != arm || anchor.Row < 0 || !frame.LocateOn(arm, anchor.X, anchor.Y, out var anchorAlong, out var anchorAcross))
                    continue;
                if (!rows.TryGetValue(anchor.Row, out var row))
                    rows.Add(anchor.Row, row = new List<double[]>());
                row.Add(new[] { anchorAcross, anchorAlong });
            }
            return rows;
        }

        private static double RowAlongAsBefore(IOmsiMarkingFrame frame, int arm, int rowNumber, List<double[]> row, double across)
        {
            // Since the review of 5cd619e only a road piece's give-way row (side arm, row 1) is taken as it slants, along the line
            // through its anchors at the place across; every other row at its mean, as before rows could slant.
            var rowAlong = row.Average(point => point[1]);
            if (frame is OmsiRoadPieceMarkingFrame && arm == 2 && rowNumber == 1 && row.Max(point => point[1]) - row.Min(point => point[1]) > 1e-6)
            {
                var ordered = row.OrderBy(point => point[0]).ToList();
                rowAlong = ordered[ordered.Count - 1][1];
                if (across <= ordered[0][0])
                    rowAlong = ordered[0][1];
                else
                    for (var index = 1; index < ordered.Count; index++)
                        if (across <= ordered[index][0])
                        {
                            var width = ordered[index][0] - ordered[index - 1][0];
                            var share = width < 1e-12 ? 0.0 : (across - ordered[index - 1][0]) / width;
                            rowAlong = ordered[index - 1][1] + (ordered[index][1] - ordered[index - 1][1]) * share;
                            break;
                        }
            }
            return rowAlong;
        }

        private static double? NearestRowAsBefore(IOmsiMarkingFrame frame, int arm, double along, double across, double reach)
        {
            double? nearest = null;
            foreach (var pair in RowsAsBefore(frame, arm))
            {
                var rowAlong = RowAlongAsBefore(frame, arm, pair.Key, pair.Value, across);
                if (Math.Abs(rowAlong - along) <= reach && (!nearest.HasValue || Math.Abs(rowAlong - along) < Math.Abs(nearest.Value - along)))
                    nearest = rowAlong;
            }
            return nearest;
        }

        /// <summary>Since the review of 0b621c1: the row nearest (x, y) in the plane, square to the row's course 5 cm either side of the place across.</summary>
        private static bool NearestRowInPlaneAsBefore(IOmsiMarkingFrame frame, int arm, double across, double x, double y, double reach,
            out double rowAlong, out double distance)
        {
            rowAlong = 0.0;
            distance = double.MaxValue;
            foreach (var pair in RowsAsBefore(frame, arm))
            {
                var along = RowAlongAsBefore(frame, arm, pair.Key, pair.Value, across);
                if (!frame.Place(arm, along, across, out var onX, out var onY, out _) ||
                    !frame.Place(arm, RowAlongAsBefore(frame, arm, pair.Key, pair.Value, across - 0.05), across - 0.05, out var beforeX, out var beforeY, out _) ||
                    !frame.Place(arm, RowAlongAsBefore(frame, arm, pair.Key, pair.Value, across + 0.05), across + 0.05, out var afterX, out var afterY, out _))
                    continue;
                var courseX = afterX - beforeX;
                var courseY = afterY - beforeY;
                var length = Math.Sqrt(courseX * courseX + courseY * courseY);
                var off = length < 1e-12
                    ? Math.Sqrt((x - onX) * (x - onX) + (y - onY) * (y - onY))
                    : Math.Abs((x - onX) * courseY - (y - onY) * courseX) / length;
                if (off <= reach && off < distance)
                {
                    distance = off;
                    rowAlong = along;
                }
            }
            return distance <= reach;
        }

        private static bool OnMarkingAsBefore(IOmsiMarkingFrame frame, OmsiMarkingSet set, List<List<double[]>> paths, double x, double y,
            double reach, out double distanceFound, ref int arm, ref double along, ref double across)
        {
            distanceFound = double.MaxValue;
            if (set == null || set.Lines.Count == 0)
                return false;
            double[] foot = null;
            var best = reach * reach;
            foreach (var path in paths)
            {
                if (path == null)
                    continue;
                for (var index = 1; index < path.Count; index++)
                {
                    var a = path[index - 1];
                    var b = path[index];
                    var dx = b[0] - a[0];
                    var dy = b[1] - a[1];
                    var length = dx * dx + dy * dy;
                    var t = length < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / length));
                    var footX = a[0] + dx * t;
                    var footY = a[1] + dy * t;
                    var distance = (footX - x) * (footX - x) + (footY - y) * (footY - y);
                    if (distance <= best)
                    {
                        best = distance;
                        foot = new[] { footX, footY };
                    }
                }
            }
            if (foot == null || !frame.Locate(foot[0], foot[1], out var footArm, out var footAlong, out var footAcross))
                return false;
            arm = footArm;
            along = footAlong;
            across = footAcross;
            distanceFound = Math.Sqrt(best);
            return true;
        }

        private static double? NearestHeightAsBefore(IReadOnlyList<OmsiMarkingAnchor> anchors, int arm, double x, double y)
        {
            double? height = null;
            var best = double.MaxValue;
            foreach (var anchor in anchors)
            {
                if (anchor.Arm != arm || anchor.IsCrossing)
                    continue;
                var distance = (anchor.X - x) * (anchor.X - x) + (anchor.Y - y) * (anchor.Y - y);
                if (distance < best)
                {
                    best = distance;
                    height = anchor.Height;
                }
            }
            return height;
        }

        /// <summary>
        /// Snaps at every probe as before and with targets, and at every tenth also with the frame and the set, which works
        /// the targets out afresh each time; asserts the results alike and returns how often each kind of snap came up.
        /// </summary>
        private static Dictionary<string, int> AssertSnapsAlike(IOmsiMarkingFrame frame, OmsiMarkingSet set, IReadOnlyList<double[]> probes)
        {
            var kinds = new Dictionary<string, int>();
            var reference = new Reference(frame, set);
            var targets = OmsiJunctionMarkings.SnapTargets(frame, set);
            foreach (var tolerance in Tolerances)
                foreach (var free in new[] { false, true })
                    for (var index = 0; index < probes.Count; index++)
                    {
                        var probe = probes[index];
                        var where = "at " + probe[0] + ", " + probe[1] + (free ? ", free" : "") + ", reach " + tolerance + (set == null ? ", no set" : "");
                        var expected = SnapAsBefore(frame, set, reference, probe[0], probe[1], free, tolerance);
                        if (index % 10 == 0)
                            AssertSame(expected, OmsiJunctionMarkings.Snap(frame, set, probe[0], probe[1], free, tolerance), where + ", with the set");
                        var actual = OmsiJunctionMarkings.Snap(targets, probe[0], probe[1], free, tolerance);
                        AssertSame(expected, actual, where + ", with targets");
                        var kind = !expected.Valid ? "invalid" : expected.SnappedTo ?? "none";
                        kinds.TryGetValue(kind, out var seen);
                        kinds[kind] = seen + 1;
                    }
            return kinds;
        }

        private static void AssertSnapsAlikeWithAndWithoutMarkings(IOmsiMarkingFrame frame)
        {
            var set = Markings(frame);
            var probes = Probes(frame, set);

            var kinds = AssertSnapsAlike(frame, set, probes);
            // The probes reach every way a point snaps, so the comparison is not empty.
            foreach (var kind in new[] { "anchor", "marking", "row", "none" })
                Assert.IsTrue(kinds.ContainsKey(kind), "No probe snapped " + kind + ": " + string.Join(", ", kinds.Select(pair => pair.Key + " " + pair.Value)));
            Assert.IsTrue(kinds.Keys.Any(kind => kind == "edge" || kind == "lane" || kind == "line"), "No probe snapped onto a place.");

            AssertSnapsAlike(frame, null, probes);
        }

        [Test]
        public void SnappingWithTargetsGivesWhatSnappingWithTheSetGivesAtAStarJunction()
        {
            AssertSnapsAlikeWithAndWithoutMarkings(Star());
        }

        [Test]
        public void SnappingWithTargetsGivesWhatSnappingWithTheSetGivesAtARoadPiece()
        {
            AssertSnapsAlikeWithAndWithoutMarkings(RoadPiece());
        }

        [Test]
        public void TargetsHoldTheAnchorsOfTheSetAndTheirCrossings()
        {
            var frame = Star();
            var set = Markings(frame);

            var targets = OmsiJunctionMarkings.SnapTargets(frame, set);

            var expected = OmsiJunctionMarkings.AllAnchors(frame, set);
            AssertAnchorsAlike(expected, targets.Anchors);
            AssertAnchorsAlike(expected.Where(anchor => anchor.IsCrossing).ToList(), targets.Crossings);
            Assert.AreSame(frame, targets.Frame);
            Assert.AreSame(set, targets.Set);
            // Read only, so no caller spoils them, nor the frame's own anchors.
            Assert.IsNotInstanceOf<List<OmsiMarkingAnchor>>(targets.Anchors);
            Assert.IsNotInstanceOf<List<OmsiMarkingAnchor>>(targets.Crossings);
            Assert.AreNotSame(frame.ArmAnchors, targets.Anchors);

            var bare = OmsiJunctionMarkings.SnapTargets(frame, null);
            AssertAnchorsAlike(frame.ArmAnchors, bare.Anchors);
            Assert.IsEmpty(bare.Crossings);
            Assert.IsNull(bare.Set);

            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.SnapTargets(null, set));
            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.Snap((OmsiMarkingSnapTargets)null, 0.0, 0.0, false, 0.3));
        }

        [Test]
        public void TheAnchorsWithTheirCrossingsKeptAreThoseWorkedOutAfreshAfterAPointMoved()
        {
            foreach (var frame in new[] { Star(), RoadPiece() })
            {
                var set = Markings(frame);
                var targets = OmsiJunctionMarkings.SnapTargets(frame, set);
                var crossingCount = targets.Crossings.Count;

                // The point dragged elsewhere on its arm, another onto another arm, and a new point.
                var moved = set.Copy();
                moved.Points[0].Along += 1.7;
                moved.Points[0].Across -= 0.4;
                moved.Points[2].Arm = 0;
                moved.Points[2].SnapPlace = null;
                moved.Points.Add(new OmsiMarkingPoint { Key = moved.NextPointKey(), Arm = 1, Along = 3.0, Across = -1.0 });

                var kept = OmsiJunctionMarkings.AllAnchors(frame, moved, targets.Crossings);

                AssertAnchorsAlike(OmsiJunctionMarkings.AllAnchors(frame, moved), kept);
                // The list given out is the caller's own: changing it leaves the targets as they were.
                kept.Clear();
                Assert.AreEqual(crossingCount, targets.Crossings.Count);
                Assert.Greater(targets.Anchors.Count, crossingCount);
            }
            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.AllAnchors(Star(), new OmsiMarkingSet(), null));
            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.AllAnchors(Star(), (OmsiMarkingSet)null, new List<OmsiMarkingAnchor>()));
        }

        private static void AssertAnchorsAlike(IReadOnlyList<OmsiMarkingAnchor> expected, IReadOnlyList<OmsiMarkingAnchor> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                var where = "anchor " + index + " " + expected[index].Key;
                Assert.AreEqual(expected[index].Key, actual[index].Key, where);
                Assert.AreEqual(expected[index].Kind, actual[index].Kind, where);
                Assert.AreEqual(expected[index].Arm, actual[index].Arm, where);
                Assert.AreEqual(expected[index].Row, actual[index].Row, where);
                Assert.AreEqual(expected[index].Index, actual[index].Index, where);
                Assert.AreEqual(expected[index].Lateral, actual[index].Lateral, where);
                Assert.AreEqual(expected[index].X, actual[index].X, where);
                Assert.AreEqual(expected[index].Y, actual[index].Y, where);
                Assert.AreEqual(expected[index].Height, actual[index].Height, where);
                Assert.AreEqual(expected[index].InwardDegrees, actual[index].InwardDegrees, where);
            }
        }
    }
}
