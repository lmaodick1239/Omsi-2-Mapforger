using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiMarkingPointsTests
    {
        private const string ProfilePath = @"Splines\Test\road.sli";
        private const string WideProfilePath = @"Splines\Test\wide.sli";
        private const string MedianProfilePath = @"Splines\Test\median.sli";

        // An 8 m carriageway at 0.1 m with a lane each way, 2 m either side of the spline, and pavements beyond.
        private const string Profile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-7\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.1\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-4\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n4\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.1\r\n0\r\n0.2\r\n[profilepnt]\r\n4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n7\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-5.5\r\n0.25\r\n1\r\n2\r\n[path]\r\n0\r\n-2\r\n0.1\r\n3.6\r\n1\r\n[path]\r\n0\r\n2\r\n0.1\r\n3.6\r\n0\r\n[path]\r\n1\r\n5.5\r\n0.25\r\n1\r\n2\r\n";

        // The same road 2 m wider: a 10 m carriageway, its lanes 2.5 m either side of the spline.
        private const string WideProfile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-8\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-5\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-5\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-5\r\n0.1\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-5\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n5\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n5\r\n0.1\r\n0\r\n0.2\r\n[profilepnt]\r\n5\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n5\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n8\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-6.5\r\n0.25\r\n1\r\n2\r\n[path]\r\n0\r\n-2.5\r\n0.1\r\n4.5\r\n1\r\n[path]\r\n0\r\n2.5\r\n0.1\r\n4.5\r\n0\r\n[path]\r\n1\r\n6.5\r\n0.25\r\n1\r\n2\r\n";

        // A dual carriageway: two lanes each way, 10 m either side of the spline, with a 3 m grass median between them.
        private const string MedianProfile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n[texture]\r\ngrass.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-13\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-10\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-10\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n-1.5\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n2\r\n[profilepnt]\r\n-1.5\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n1.5\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n1.5\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n10\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n10\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n13\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n0\r\n-8\r\n0.1\r\n3.5\r\n1\r\n[path]\r\n0\r\n-4.5\r\n0.1\r\n3.5\r\n1\r\n" +
            "[path]\r\n0\r\n4.5\r\n0.1\r\n3.5\r\n0\r\n[path]\r\n0\r\n8\r\n0.1\r\n3.5\r\n0\r\n";

        private const string FourLaneProfilePath = @"Splines\Test\four.sli";

        // A 16 m carriageway with two lanes each way, their boundaries 4 m left of, on and 4 m right of the spline.
        private const string FourLaneProfile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-11\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-8\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-8\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-8\r\n0.1\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-8\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n8\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n8\r\n0.1\r\n0\r\n0.2\r\n[profilepnt]\r\n8\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n8\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n11\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-9.5\r\n0.25\r\n1\r\n2\r\n[path]\r\n0\r\n-6\r\n0.1\r\n3.6\r\n1\r\n[path]\r\n0\r\n-2\r\n0.1\r\n3.6\r\n1\r\n" +
            "[path]\r\n0\r\n2\r\n0.1\r\n3.6\r\n0\r\n[path]\r\n0\r\n6\r\n0.1\r\n3.6\r\n0\r\n[path]\r\n1\r\n9.5\r\n0.25\r\n1\r\n2\r\n";

        private const double Reach = 0.5;

        private static OmsiJunctionArm Arm(double heading, string profile = Profile, string path = ProfilePath, bool crossing = false)
        {
            return new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = path, Profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(profile), path),
                Crossing = crossing ? new OmsiCrossing() : null
            };
        }

        /// <summary>A star whose arms meet at right angles: a T junction, arms east, west and north.</summary>
        private static OmsiJunctionMarkingFrame RightAngled(string profile = Profile, string path = ProfilePath)
        {
            return new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(new[] { 90.0, 270.0, 0.0 }.Select(heading => Arm(heading, profile, path)), null));
        }

        /// <summary>A star with an arm 60 degrees off the main road: arms north, south and north-east.</summary>
        private static OmsiJunctionMarkingFrame SixtyDegrees()
        {
            return new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(new[] { 0.0, 180.0, 60.0 }.Select(heading => Arm(heading)), null));
        }

        private static IEnumerable<OmsiJunctionMarkingFrame> Stars()
        {
            yield return RightAngled();
            yield return SixtyDegrees();
        }

        private static double[] At(IOmsiMarkingFrame frame, int arm, double along, double across)
        {
            Assert.IsTrue(frame.Place(arm, along, across, out var x, out var y, out _));
            return new[] { x, y };
        }

        [Test]
        public void TheJunctionFrameGivesThePlacesOfItsAnchorsAcrossEachArm()
        {
            var frame = RightAngled();

            for (var arm = 0; arm < 3; arm++)
            {
                var places = frame.Places(arm);
                CollectionAssert.AreEqual(new[] { "edge", "lane", "edge" }, places.Select(place => place.Kind));
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, places.Select(place => place.Index));
                CollectionAssert.AreEqual(new[] { -4.0, 0.0, 4.0 }, places.Select(place => place.Lateral));
                // The places are those of the arm's anchors, under the same index.
                foreach (var anchor in frame.ArmAnchors.Where(anchor => anchor.Arm == arm))
                    Assert.AreEqual(places[anchor.Index].Lateral, anchor.Lateral, 1e-12);
            }
            Assert.IsEmpty(frame.Places(3));
            Assert.IsEmpty(frame.Places(-1));

            var median = RightAngled(MedianProfile, MedianProfilePath);
            CollectionAssert.AreEqual(new[] { "edge", "lane", "median", "median", "lane", "edge" }, median.Places(1).Select(place => place.Kind));
        }

        [Test]
        public void AClickNearALaneBoundarySnapsOntoItAndOneAMetreOffDoesNot()
        {
            foreach (var frame in Stars())
                for (var arm = 0; arm < 3; arm++)
                {
                    // 0.3 m right of the boundary between the lanes, which is the arm's axis.
                    var near = At(frame, arm, 1.27, 0.3);
                    var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);
                    Assert.IsTrue(snap.Valid);
                    Assert.AreEqual(arm, snap.Arm);
                    Assert.AreEqual("lane", snap.SnappedTo);
                    // The boundary on the axis lies on it: the centre line, side C.
                    Assert.AreEqual("laneC0", snap.SnapPlace);
                    Assert.IsNull(snap.AnchorKey);
                    Assert.AreEqual(0.0, snap.Across, 1e-12);
                    // Along it is rounded to a decimetre.
                    Assert.AreEqual(1.3, snap.Along, 1e-9);
                    var placed = At(frame, arm, 1.3, 0.0);
                    Assert.AreEqual(placed[0], snap.X, 1e-9);
                    Assert.AreEqual(placed[1], snap.Y, 1e-9);
                    Assert.AreEqual(0.1, snap.Height, 1e-9);

                    // 0.3 m inside the left edge.
                    var edge = At(frame, arm, 1.27, -3.7);
                    snap = OmsiJunctionMarkings.Snap(frame, null, edge[0], edge[1], false, Reach);
                    Assert.AreEqual("edge", snap.SnappedTo);
                    Assert.AreEqual("edgeL0", snap.SnapPlace);
                    Assert.AreEqual(-4.0, snap.Across, 1e-12);

                    // A metre off the boundary it stays where it was set across.
                    var far = At(frame, arm, 1.27, 1.0);
                    snap = OmsiJunctionMarkings.Snap(frame, null, far[0], far[1], false, Reach);
                    Assert.IsTrue(snap.Valid);
                    Assert.AreEqual(arm, snap.Arm);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.IsNull(snap.SnapPlace);
                    Assert.AreEqual(1.0, snap.Across, 1e-9);
                    Assert.AreEqual(1.3, snap.Along, 1e-9);
                }
        }

        [Test]
        public void AMedianEdgeIsSnappedOntoUnderItsKind()
        {
            var frame = RightAngled(MedianProfile, MedianProfilePath);
            var places = frame.Places(0);
            var median = places.First(place => place.Kind == "median");
            var near = At(frame, 0, 3.0, median.Lateral - 0.2);

            var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);

            Assert.AreEqual("median", snap.SnappedTo);
            Assert.AreEqual("medianL0", snap.SnapPlace);
            Assert.Less(median.Lateral, 0.0);
            Assert.AreEqual(median.Lateral, snap.Across, 1e-12);
        }

        [Test]
        public void AFreePointNeverSnapsAndIsNotRounded()
        {
            foreach (var frame in Stars())
            {
                var set = new OmsiMarkingSet();
                set.Lines.Add(new OmsiMarkingLine { From = "0.0.1", To = "1.0.1", Style = OmsiMarkingStyle.LaneBoundary });
                for (var arm = 0; arm < 3; arm++)
                {
                    // On a lane boundary and right at the mouth's row, still exactly where it was set.
                    var near = At(frame, arm, 0.07, 0.03);
                    var snap = OmsiJunctionMarkings.Snap(frame, set, near[0], near[1], true, Reach);
                    Assert.IsTrue(snap.Valid);
                    Assert.AreEqual(arm, snap.Arm);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.IsNull(snap.SnapPlace);
                    Assert.AreEqual(0.07, snap.Along, 1e-9);
                    Assert.AreEqual(0.03, snap.Across, 1e-9);
                    Assert.AreEqual(near[0], snap.X, 1e-9);
                    Assert.AreEqual(near[1], snap.Y, 1e-9);
                }
            }
        }

        [Test]
        public void AlongAnArmAPointSnapsOntoTheRowsOfItsAnchors()
        {
            foreach (var frame in Stars())
                for (var arm = 0; arm < 3; arm++)
                {
                    // Near the mouth (row 1), away from any place across: only along.
                    var mouth = At(frame, arm, 0.23, 1.0);
                    var snap = OmsiJunctionMarkings.Snap(frame, null, mouth[0], mouth[1], false, Reach);
                    Assert.AreEqual("row", snap.SnappedTo);
                    Assert.IsNull(snap.SnapPlace);
                    Assert.AreEqual(0.0, snap.Along, 1e-9);
                    Assert.AreEqual(1.0, snap.Across, 1e-9);

                    // Near the arm's end (row 0) and a lane boundary, but beyond reach of the anchor there: snapped both
                    // ways, named by the place.
                    var end = At(frame, arm, OmsiJunctionLayout.ArmExtension - 0.45, 0.3);
                    snap = OmsiJunctionMarkings.Snap(frame, null, end[0], end[1], false, Reach);
                    Assert.AreEqual("lane", snap.SnappedTo);
                    Assert.AreEqual("laneC0", snap.SnapPlace);
                    Assert.IsNull(snap.AnchorKey);
                    Assert.AreEqual(OmsiJunctionLayout.ArmExtension, snap.Along, 1e-9);
                    Assert.AreEqual(0.0, snap.Across, 1e-12);
                    // The snapped point lies on the anchor there.
                    var anchor = frame.ArmAnchors.Single(candidate => candidate.Arm == arm && candidate.Row == 0 && candidate.Index == 1);
                    Assert.AreEqual(anchor.X, snap.X, 1e-9);
                    Assert.AreEqual(anchor.Y, snap.Y, 1e-9);

                    // Within reach of that anchor it is the anchor itself.
                    var nearAnchor = At(frame, arm, OmsiJunctionLayout.ArmExtension - 0.37, 0.2);
                    snap = OmsiJunctionMarkings.Snap(frame, null, nearAnchor[0], nearAnchor[1], false, Reach);
                    Assert.IsTrue(snap.Valid);
                    Assert.AreEqual("anchor", snap.SnappedTo);
                    Assert.AreEqual(anchor.Key, snap.AnchorKey);
                    Assert.AreEqual("laneC0", snap.SnapPlace);
                    Assert.AreEqual(arm, snap.Arm);
                    Assert.AreEqual(OmsiJunctionLayout.ArmExtension, snap.Along, 1e-9);
                    Assert.AreEqual(0.0, snap.Across, 1e-9);
                    Assert.AreEqual(anchor.X, snap.X, 1e-12);
                    Assert.AreEqual(anchor.Y, snap.Y, 1e-12);
                    Assert.AreEqual(anchor.Height, snap.Height, 1e-12);

                    // Beyond the reach of both rows: rounded.
                    var between = At(frame, arm, 1.04, 1.0);
                    snap = OmsiJunctionMarkings.Snap(frame, null, between[0], between[1], false, Reach);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.AreEqual(1.0, snap.Along, 1e-9);
                }
        }

        [Test]
        public void TheRowAtTheMouthOfAnArmWithACrossingIsItsStopLine()
        {
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0), Arm(180.0), Arm(90.0, crossing: true), Arm(270.0) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            // The layout orders its arms round the junction; the crossing is on the east arm.
            var arm = layout.Arms.FindIndex(candidate => candidate.HeadingDegrees == 90.0);
            var stop = layout.Arms[arm].StopLineAlong - layout.Arms[arm].Mouth;
            Assert.Greater(stop, 0.5);

            var near = At(frame, arm, stop + 0.2, 1.0);
            var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);

            Assert.AreEqual("row", snap.SnappedTo);
            Assert.AreEqual(stop, snap.Along, 1e-9);
        }

        [Test]
        public void PlacingALocatedPointGivesThePointBack()
        {
            foreach (var frame in Stars())
            {
                var inside = 0;
                var seen = new HashSet<int>();
                for (var x = -16.0; x <= 16.0; x += 0.73)
                    for (var y = -16.0; y <= 16.0; y += 0.69)
                    {
                        Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
                        Assert.IsTrue(frame.Place(arm, along, across, out var placedX, out var placedY, out _));
                        Assert.AreEqual(x, placedX, 1e-3);
                        Assert.AreEqual(y, placedY, 1e-3);
                        seen.Add(arm);
                        if (along < 0.0)
                            inside++;
                    }
                CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, seen);
                Assert.Greater(inside, 0);

                // A point placed on an arm, also a little inside the junction, is located on that arm where it was placed.
                for (var arm = 0; arm < 3; arm++)
                    foreach (var along in new[] { -1.5, 0.0, 4.2 })
                        foreach (var across in new[] { -3.0, 0.0, 2.5 })
                        {
                            var point = At(frame, arm, along, across);
                            Assert.IsTrue(frame.Locate(point[0], point[1], out var located, out var locatedAlong, out var locatedAcross));
                            Assert.AreEqual(arm, located);
                            Assert.AreEqual(along, locatedAlong, 1e-9);
                            Assert.AreEqual(across, locatedAcross, 1e-9);
                        }
            }
            Assert.IsFalse(RightAngled().Locate(double.NaN, 0.0, out _, out _, out _));
            Assert.IsFalse(RightAngled().LocateOn(3, 0.0, 0.0, out _, out _));
        }

        [Test]
        public void ASnappedPointFollowsItsPlaceWhenTheProfileWidensAndAFreeOneKeepsItsMetres()
        {
            var points = new List<OmsiMarkingPoint>
            {
                new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 3.0, Across = 4.0, SnapPlace = "edgeR0" },
                new OmsiMarkingPoint { Key = "p1", Arm = 1, Along = 3.0, Across = 4.0 },
                // The road has no median: the point keeps its metres.
                new OmsiMarkingPoint { Key = "p2", Arm = 1, Along = 3.0, Across = 1.5, SnapPlace = "medianR0" }
            };

            var narrow = OmsiJunctionMarkings.PointAnchors(RightAngled(), points);
            var wideFrame = RightAngled(WideProfile, WideProfilePath);
            var wide = OmsiJunctionMarkings.PointAnchors(wideFrame, points);

            CollectionAssert.AreEqual(new[] { 4.0, 4.0, 1.5 }, narrow.Select(anchor => anchor.Lateral));
            // The right edge moved out by a metre; the snapped point went with it, onto its anchors' line.
            CollectionAssert.AreEqual(new[] { 5.0, 4.0, 1.5 }, wide.Select(anchor => anchor.Lateral));
            var edge = wideFrame.ArmAnchors.Single(anchor => anchor.Arm == 1 && anchor.Row == 0 && anchor.Index == 2);
            Assert.AreEqual(edge.Y, wide[0].Y, 1e-9);
            var placed = At(wideFrame, 1, 3.0, 5.0);
            Assert.AreEqual(placed[0], wide[0].X, 1e-9);
            // The stored point is left as it was.
            Assert.AreEqual(4.0, points[0].Across);
            Assert.AreEqual(5.0, OmsiJunctionMarkings.AcrossOf(wideFrame, points[0]), 1e-12);
            Assert.AreEqual(1.5, OmsiJunctionMarkings.AcrossOf(wideFrame, points[2]), 1e-12);
        }

        [Test]
        public void APointSnapsOntoALineOfTheMarkingsWhenNothingElseIsNear()
        {
            var frame = RightAngled();
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 3.0, Across = 1.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = 8.0, Across = 2.5 });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneBoundary });
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);
            var path = OmsiJunctionMarkings.Path(frame, anchors, set.Lines[0]);
            // Beside the middle of the slanting line, far from the places and rows of the arm.
            var first = path[0];
            var last = path[path.Count - 1];
            var length = Math.Sqrt((last[0] - first[0]) * (last[0] - first[0]) + (last[1] - first[1]) * (last[1] - first[1]));
            var x = (first[0] + last[0]) / 2.0 - (last[1] - first[1]) / length * 0.3;
            var y = (first[1] + last[1]) / 2.0 + (last[0] - first[0]) / length * 0.3;

            var snap = OmsiJunctionMarkings.Snap(frame, set, x, y, false, Reach);

            Assert.IsTrue(snap.Valid);
            Assert.AreEqual("marking", snap.SnappedTo);
            Assert.IsNull(snap.SnapPlace);
            Assert.Less(DistanceTo(path, snap.X, snap.Y), 1e-6);
            // Without the line, or beyond reach, it stays where it was set across.
            var plain = OmsiJunctionMarkings.Snap(frame, null, x, y, false, Reach);
            Assert.IsNull(plain.SnappedTo);
            Assert.AreEqual(0.3, DistanceTo(path, plain.X, plain.Y), 0.06);
            Assert.AreEqual(0, plain.Arm);
            Assert.IsNull(OmsiJunctionMarkings.Snap(frame, set, x, y, false, 0.2).SnappedTo);
        }

        private static double DistanceTo(List<double[]> path, double x, double y)
        {
            var best = double.MaxValue;
            for (var index = 1; index < path.Count; index++)
            {
                var a = path[index - 1];
                var b = path[index];
                var dx = b[0] - a[0];
                var dy = b[1] - a[1];
                var t = Math.Max(0.0, Math.Min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / (dx * dx + dy * dy)));
                best = Math.Min(best, Math.Sqrt(Math.Pow(a[0] + dx * t - x, 2) + Math.Pow(a[1] + dy * t - y, 2)));
            }
            return best;
        }

        [Test]
        public void TheSnappingReachIsTenPixelsInMetresBetweenFifteenAndSeventyFiveCentimetres()
        {
            Assert.AreEqual(0.5, OmsiJunctionMarkings.SnapTolerance(0.05), 1e-12);
            Assert.AreEqual(0.15, OmsiJunctionMarkings.SnapTolerance(0.001), 1e-12);
            Assert.AreEqual(0.75, OmsiJunctionMarkings.SnapTolerance(2.0), 1e-12);
            Assert.AreEqual(0.15, OmsiJunctionMarkings.SnapTolerance(0.0), 1e-12);
            Assert.AreEqual(0.15, OmsiJunctionMarkings.SnapTolerance(double.NaN), 1e-12);
        }

        [Test]
        public void SnappingNeedsAFrameAndIsNotValidWhereTheFrameHasNoArm()
        {
            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.Snap(null, null, 0.0, 0.0, false, Reach));
            Assert.IsFalse(OmsiJunctionMarkings.Snap(RightAngled(), null, double.PositiveInfinity, 5.0, false, Reach).Valid);
        }

        private static int ArmHeading(IOmsiMarkingFrame frame, double heading)
        {
            return ((OmsiJunctionMarkingFrame)frame).Layout.Arms.FindIndex(arm => Math.Abs(arm.HeadingDegrees - heading) < 1e-9);
        }

        [Test]
        public void AClickBesideTheEdgeOfAWideArmNearItsMouthStaysOnThatArm()
        {
            // A wide road north (carriageway edges 10 m either side) between narrow ones east and west (4 m).
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0, MedianProfile, MedianProfilePath), Arm(90.0), Arm(270.0) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var wide = ArmHeading(frame, 0.0);
            var east = ArmHeading(frame, 90.0);
            Assert.AreEqual(10.0, frame.Places(wide).Last().Lateral, 1e-9);

            foreach (var across in new[] { 9.7, 10.3 })
            {
                // Just inside the mouth, 0.3 m inside or outside the right edge: from the centre it looks nearer the east arm.
                var click = At(frame, wide, -0.6, across);
                var bearing = Math.Atan2(click[0], click[1]) * 180.0 / Math.PI;
                Assert.Greater(bearing, 45.0, "the click must lie nearer the east arm's axis for the test to mean anything");

                Assert.IsTrue(frame.Locate(click[0], click[1], out var arm, out var along, out var locatedAcross));
                Assert.AreEqual(wide, arm);
                Assert.AreEqual(-0.6, along, 1e-9);
                Assert.AreEqual(across, locatedAcross, 1e-9);

                var snap = OmsiJunctionMarkings.Snap(frame, null, click[0], click[1], false, Reach);
                Assert.AreEqual(wide, snap.Arm);
                Assert.AreEqual("edge", snap.SnappedTo);
                Assert.AreEqual("edgeR0", snap.SnapPlace);
                Assert.AreEqual(10.0, snap.Across, 1e-12);
                Assert.AreEqual(-0.6, snap.Along, 1e-9);
            }

            // Beyond the band of the wide arm and its reserve, the angle decides again.
            var outside = At(frame, wide, -0.6, 11.0);
            Assert.IsTrue(frame.Locate(outside[0], outside[1], out var outsideArm, out _, out _));
            Assert.AreEqual(east, outsideArm);
        }

        [Test]
        public void NearTheBisectorOfTwoEqualArmsEachSideKeepsItsArm()
        {
            var frame = RightAngled();
            var north = ArmHeading(frame, 0.0);
            var east = ArmHeading(frame, 90.0);
            for (var distance = 0.25; distance <= 20.0; distance += 0.25)
            {
                Assert.IsTrue(frame.Locate(distance, distance + 0.05, out var arm, out _, out _));
                Assert.AreEqual(north, arm, "north of the bisector at " + distance);
                Assert.IsTrue(frame.Locate(distance + 0.05, distance, out arm, out _, out _));
                Assert.AreEqual(east, arm, "east of the bisector at " + distance);
            }
        }

        [Test]
        public void ArmsWithoutAProfileTakeNoPoint()
        {
            var layout = OmsiJunctionLayout.Build(new[] { 90.0, 270.0, 0.0 }.Select(heading => Arm(heading)), null);
            var north = layout.Arms.FindIndex(arm => arm.HeadingDegrees == 0.0);
            layout.Arms[north].Profile = null;
            var frame = new OmsiJunctionMarkingFrame(layout);
            var click = new[] { 0.3, 15.0 };

            Assert.IsEmpty(frame.Places(north));
            Assert.IsFalse(frame.LocateOn(north, click[0], click[1], out _, out _));
            // A click on the north arm goes to an arm with a carriageway.
            Assert.IsTrue(frame.Locate(click[0], click[1], out var arm, out _, out _));
            Assert.AreNotEqual(north, arm);
            var snap = OmsiJunctionMarkings.Snap(frame, null, click[0], click[1], false, Reach);
            Assert.IsTrue(snap.Valid);
            Assert.AreNotEqual(north, snap.Arm);

            // Without any arm with a carriageway nothing is located or snapped.
            foreach (var junctionArm in layout.Arms)
                junctionArm.Profile = null;
            var bare = new OmsiJunctionMarkingFrame(layout);
            Assert.IsFalse(bare.Locate(1.0, 1.0, out _, out _, out _));
            Assert.IsFalse(OmsiJunctionMarkings.Snap(bare, null, 1.0, 1.0, false, Reach).Valid);
        }

        [Test]
        public void AClickAtTheCentreGoesToTheArmPointingNearestNorth()
        {
            foreach (var frame in Stars())
            {
                var north = ArmHeading(frame, 0.0);
                Assert.IsTrue(frame.Locate(0.0, 0.0, out var arm, out var along, out var across));
                Assert.AreEqual(north, arm);
                var mouth = ((OmsiJunctionMarkingFrame)frame).Layout.Arms[north].Mouth;
                Assert.AreEqual(-mouth, along, 1e-9);
                Assert.AreEqual(0.0, across, 1e-12);

                var snap = OmsiJunctionMarkings.Snap(frame, null, 0.0, 0.0, false, Reach);
                Assert.IsTrue(snap.Valid);
                Assert.AreEqual(north, snap.Arm);
                Assert.AreEqual("lane", snap.SnappedTo);
                Assert.AreEqual("laneC0", snap.SnapPlace);
                Assert.AreEqual(0.0, snap.Across, 1e-12);
                Assert.AreEqual(Math.Round(-mouth / 0.1, MidpointRounding.AwayFromZero) * 0.1, snap.Along, 1e-9);
            }
        }

        [Test]
        public void PlacesAreKeyedByKindSideAndOrderFromTheOuterEdge()
        {
            var median = RightAngled(MedianProfile, MedianProfilePath).Places(0);
            CollectionAssert.AreEqual(new[] { "edgeL0", "laneL0", "medianL0", "medianR0", "laneR0", "edgeR0" },
                Enumerable.Range(0, median.Count).Select(index => OmsiMarkingPlace.KeyOf(median, index)));
            var four = RightAngled(FourLaneProfile, FourLaneProfilePath).Places(0);
            CollectionAssert.AreEqual(new[] { -8.0, -4.0, 0.0, 4.0, 8.0 }, four.Select(place => place.Lateral));
            // The boundary on the axis lies on it, side C; the sides count only the places off the axis.
            CollectionAssert.AreEqual(new[] { "edgeL0", "laneL0", "laneC0", "laneR0", "edgeR0" },
                Enumerable.Range(0, four.Count).Select(index => OmsiMarkingPlace.KeyOf(four, index)));
            Assert.IsNull(OmsiMarkingPlace.KeyOf(four, -1));
            Assert.IsNull(OmsiMarkingPlace.KeyOf(four, 5));
            Assert.IsNull(OmsiMarkingPlace.KeyOf(null, 0));
            Assert.IsNull(OmsiMarkingPlace.KeyOf(new[] { new OmsiMarkingPlace { Kind = "kerb", Lateral = 1.0 } }, 0));
            // Within a millimetre of the axis is on it; just beyond is on a side; two on the axis count from the left.
            var nearAxis = new[]
            {
                new OmsiMarkingPlace { Kind = "line", Lateral = 0.0005 }, new OmsiMarkingPlace { Kind = "line", Lateral = -0.001 },
                new OmsiMarkingPlace { Kind = "line", Lateral = 0.0011 }, new OmsiMarkingPlace { Kind = "line", Lateral = -0.0011 }
            };
            CollectionAssert.AreEqual(new[] { "lineC1", "lineC0", "lineR0", "lineL0" },
                Enumerable.Range(0, nearAxis.Length).Select(index => OmsiMarkingPlace.KeyOf(nearAxis, index)));

            foreach (var key in new[] { "edgeR0", "laneL12", "medianR1", "lineL0", "laneC0", "lineC1" })
                Assert.IsTrue(OmsiMarkingPlace.IsKey(key), key);
            foreach (var key in new[] { null, "", "edge", "edgeR", "edgeX0", "laneX0", "edgeR01", "laneC01", "laneC", "lanec0", "edgeR-1", "EdgeR0", "edger0", "kerbR0", "3", "edgeR0 ", "edgeR99999999999" })
                Assert.IsFalse(OmsiMarkingPlace.IsKey(key), key ?? "null");

            Assert.AreEqual(4.0, OmsiMarkingPlace.LateralOf(four, "laneR0", 1.0), 1e-12);
            Assert.AreEqual(0.0, OmsiMarkingPlace.LateralOf(four, "laneC0", 1.0), 1e-12);
            // No second lane boundary on the right: the right one nearest the stored metres, never the one on the axis.
            Assert.AreEqual(4.0, OmsiMarkingPlace.LateralOf(four, "laneR1", 0.5), 1e-12);
            Assert.AreEqual(-4.0, OmsiMarkingPlace.LateralOf(four, "laneL1", -0.5), 1e-12);
            // No second one on the axis: the one there.
            Assert.AreEqual(0.0, OmsiMarkingPlace.LateralOf(four, "laneC1", 2.5), 1e-12);
            // No median at all, none of a kind on the axis, or a key that does not read: the stored metres.
            Assert.AreEqual(1.5, OmsiMarkingPlace.LateralOf(four, "medianR0", 1.5), 1e-12);
            Assert.AreEqual(0.3, OmsiMarkingPlace.LateralOf(four, "edgeC0", 0.3), 1e-12);
            Assert.AreEqual(1.5, OmsiMarkingPlace.LateralOf(four, "3", 1.5), 1e-12);
        }

        [Test]
        public void ASnappedPointKeepsItsKindSideAndOrderWhenLanesComeOrGo()
        {
            var two = RightAngled();
            var four = RightAngled(FourLaneProfile, FourLaneProfilePath);
            var arm = ArmHeading(two, 90.0);
            Assert.AreEqual(arm, ArmHeading(four, 90.0));

            // Set on the narrow road: on its right edge and on its lane boundary, the centre line on the axis.
            var edgeClick = At(two, arm, 3.0, 3.8);
            var laneClick = At(two, arm, 3.0, 0.2);
            var onEdge = OmsiJunctionMarkings.Snap(two, null, edgeClick[0], edgeClick[1], false, Reach);
            var onLane = OmsiJunctionMarkings.Snap(two, null, laneClick[0], laneClick[1], false, Reach);
            Assert.AreEqual("edgeR0", onEdge.SnapPlace);
            Assert.AreEqual("laneC0", onLane.SnapPlace);
            var points = new List<OmsiMarkingPoint>
            {
                new OmsiMarkingPoint { Key = "p0", Arm = arm, Along = onEdge.Along, Across = onEdge.Across, SnapPlace = onEdge.SnapPlace },
                new OmsiMarkingPoint { Key = "p1", Arm = arm, Along = onLane.Along, Across = onLane.Across, SnapPlace = onLane.SnapPlace }
            };
            var set = new OmsiMarkingSet();
            set.Points.AddRange(points);
            var written = set.WriteLines(OmsiMarkingPrefixes.Junction).Single();
            Assert.AreEqual("MapWorks marking points: p0 " + arm + " 3 4 @edgeR0; p1 " + arm + " 3 0 @laneC0", written);
            points = OmsiMarkingSet.Read(written, OmsiMarkingPrefixes.Junction).Points;
            Assert.AreEqual("laneC0", points[1].SnapPlace);
            CollectionAssert.AreEqual(new[] { written }, new OmsiMarkingSet { Points = { points[0], points[1] } }.WriteLines(OmsiMarkingPrefixes.Junction));

            // Two lanes each way: still on the right edge, and still on the centre line, not on a lane boundary beside it.
            CollectionAssert.AreEqual(new[] { 8.0, 0.0 }, OmsiJunctionMarkings.PointAnchors(four, points).Select(anchor => anchor.Lateral));
            CollectionAssert.AreEqual(new[] { 4.0, 0.0 }, OmsiJunctionMarkings.PointAnchors(two, points).Select(anchor => anchor.Lateral));

            // Set on the wide road: its first lane boundary right of the axis, counted from the right edge, stays there.
            var wideClick = At(four, arm, 3.0, 3.8);
            var onWideLane = OmsiJunctionMarkings.Snap(four, null, wideClick[0], wideClick[1], false, Reach);
            Assert.AreEqual("laneR0", onWideLane.SnapPlace);
            Assert.AreEqual(4.0, onWideLane.Across, 1e-12);

            // Set on the wide road and taken back to one lane each way.
            var back = new List<OmsiMarkingPoint>
            {
                // The centre line stays the centre line.
                new OmsiMarkingPoint { Key = "p0", Arm = arm, Along = 3.0, Across = 0.0, SnapPlace = "laneC0" },
                // The lane boundary right of the axis: the narrow road has none, so the point keeps its metres.
                new OmsiMarkingPoint { Key = "p1", Arm = arm, Along = 3.0, Across = 4.0, SnapPlace = "laneR0" },
                // A second one the wide road does not have either: the right boundary nearest its stored metres.
                new OmsiMarkingPoint { Key = "p2", Arm = arm, Along = 3.0, Across = 3.9, SnapPlace = "laneR1" },
                // The left boundary: the narrow road has none left of the axis, so the point keeps its metres.
                new OmsiMarkingPoint { Key = "p3", Arm = arm, Along = 3.0, Across = -4.0, SnapPlace = "laneL0" },
                new OmsiMarkingPoint { Key = "p4", Arm = arm, Along = 3.0, Across = -8.0, SnapPlace = "edgeL0" }
            };
            CollectionAssert.AreEqual(new[] { 0.0, 4.0, 4.0, -4.0, -8.0 }, OmsiJunctionMarkings.PointAnchors(four, back).Select(anchor => anchor.Lateral));
            CollectionAssert.AreEqual(new[] { 0.0, 4.0, 3.9, -4.0, -4.0 }, OmsiJunctionMarkings.PointAnchors(two, back).Select(anchor => anchor.Lateral));
        }

        [Test]
        public void AClickNearACrossingOrALineEndTakesThatAnchor()
        {
            var frame = RightAngled();
            var north = ArmHeading(frame, 0.0);
            var east = ArmHeading(frame, 90.0);
            var west = ArmHeading(frame, 270.0);
            var set = new OmsiMarkingSet();
            // Two lines between arms that cross in the junction, and one from a point to another.
            set.Lines.Add(new OmsiMarkingLine { From = east + ".1.0", To = west + ".1.2", Style = OmsiMarkingStyle.LaneBoundary });
            set.Lines.Add(new OmsiMarkingLine { From = north + ".1.0", To = east + ".1.2", Style = OmsiMarkingStyle.LaneBoundary });
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = north, Along = 4.0, Across = 1.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = north, Along = 8.0, Across = 2.5, SnapPlace = "edgeR0" });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneBoundary });
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);
            var crossing = anchors.Single(anchor => anchor.IsCrossing);

            // 0.2 m beside the crossing: the crossing itself, on the arm the frame locates it on.
            var snap = OmsiJunctionMarkings.Snap(frame, set, crossing.X + 0.2, crossing.Y, false, Reach);
            Assert.IsTrue(snap.Valid);
            Assert.AreEqual("anchor", snap.SnappedTo);
            Assert.AreEqual(crossing.Key, snap.AnchorKey);
            Assert.IsNull(snap.SnapPlace);
            Assert.AreEqual(crossing.X, snap.X, 1e-12);
            Assert.AreEqual(crossing.Y, snap.Y, 1e-12);
            Assert.AreEqual(crossing.Height, snap.Height, 1e-12);
            Assert.IsTrue(frame.Locate(crossing.X, crossing.Y, out var crossingArm, out var crossingAlong, out var crossingAcross));
            Assert.AreEqual(crossingArm, snap.Arm);
            Assert.AreEqual(crossingAlong, snap.Along, 1e-12);
            Assert.AreEqual(crossingAcross, snap.Across, 1e-12);

            // 0.2 m beside the end of the line at p1: that point, with the place it keeps, not a foot on its line.
            var end = anchors.Single(anchor => anchor.Key == "p1");
            Assert.AreEqual(4.0, end.Lateral, 1e-12);
            snap = OmsiJunctionMarkings.Snap(frame, set, end.X + 0.1, end.Y - 0.17, false, Reach);
            Assert.AreEqual("anchor", snap.SnappedTo);
            Assert.AreEqual("p1", snap.AnchorKey);
            Assert.AreEqual("edgeR0", snap.SnapPlace);
            Assert.AreEqual(north, snap.Arm);
            Assert.AreEqual(8.0, snap.Along, 1e-9);
            Assert.AreEqual(4.0, snap.Across, 1e-9);
            Assert.AreEqual(end.X, snap.X, 1e-12);

            // Shift: no snapping, not onto an anchor either.
            snap = OmsiJunctionMarkings.Snap(frame, set, crossing.X + 0.2, crossing.Y, true, Reach);
            Assert.IsNull(snap.SnappedTo);
            Assert.IsNull(snap.AnchorKey);
            Assert.AreEqual(crossing.X + 0.2, snap.X, 1e-9);
        }

        [Test]
        public void ALineIsSnappedOntoWhereItsFootLiesOnAnotherArm()
        {
            var frame = RightAngled();
            var north = ArmHeading(frame, 0.0);
            var east = ArmHeading(frame, 90.0);
            // A line running north at x = 4.9 inside the junction, just beyond the north arm's band (its right edge at 4 m
            // and the reserve), from a point on the east arm to one on the north arm.
            OmsiMarkingPoint PointAt(string key, double x, double y)
            {
                Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
                return new OmsiMarkingPoint { Key = key, Arm = arm, Along = along, Across = across };
            }

            var set = new OmsiMarkingSet();
            set.Points.Add(PointAt("p0", 4.9, 1.5));
            set.Points.Add(PointAt("p1", 4.9, 7.5));
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneBoundary });
            Assert.AreEqual(east, set.Points[0].Arm);
            var path = OmsiJunctionMarkings.Path(frame, OmsiJunctionMarkings.AllAnchors(frame, set), set.Lines[0]);

            // The click, 0.3 m west of the line, lies on the north arm; the foot of the perpendicular on the east arm.
            Assert.IsTrue(frame.Locate(4.6, 4.7, out var clickArm, out _, out _));
            Assert.AreEqual(north, clickArm);
            Assert.IsTrue(frame.Locate(4.9, 4.7, out var footArm, out var footAlong, out var footAcross));
            Assert.AreEqual(east, footArm);

            var snap = OmsiJunctionMarkings.Snap(frame, set, 4.6, 4.7, false, Reach);

            Assert.AreEqual("marking", snap.SnappedTo);
            Assert.IsNull(snap.SnapPlace);
            Assert.AreEqual(east, snap.Arm);
            Assert.AreEqual(footAlong, snap.Along, 1e-9);
            Assert.AreEqual(footAcross, snap.Across, 1e-9);
            Assert.AreEqual(4.9, snap.X, 1e-9);
            Assert.AreEqual(4.7, snap.Y, 1e-9);
            Assert.Less(DistanceTo(path, snap.X, snap.Y), 1e-9);
        }

        [Test]
        public void TheLargestReachSnapsSeventyFiveCentimetresAndNoFurther()
        {
            var reach = OmsiJunctionMarkings.SnapTolerance(1.0);
            Assert.AreEqual(OmsiJunctionMarkings.LargestSnapMeters, reach, 1e-12);
            foreach (var frame in Stars())
                for (var arm = 0; arm < 3; arm++)
                {
                    // The rows lie 2 m apart, at the mouth and at the arm's end.
                    var row = At(frame, arm, 0.7, 2.0);
                    Assert.AreEqual("row", OmsiJunctionMarkings.Snap(frame, null, row[0], row[1], false, reach).SnappedTo);
                    Assert.AreEqual(0.0, OmsiJunctionMarkings.Snap(frame, null, row[0], row[1], false, reach).Along, 1e-9);
                    row = At(frame, arm, OmsiJunctionLayout.ArmExtension - 0.7, 2.0);
                    Assert.AreEqual(OmsiJunctionLayout.ArmExtension, OmsiJunctionMarkings.Snap(frame, null, row[0], row[1], false, reach).Along, 1e-9);
                    var between = At(frame, arm, 1.0, 2.0);
                    var snap = OmsiJunctionMarkings.Snap(frame, null, between[0], between[1], false, reach);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.AreEqual(1.0, snap.Along, 1e-9);

                    // Across: 0.7 m inside the right edge snaps onto it, 0.8 m inside does not.
                    var edge = At(frame, arm, 1.0, 3.3);
                    snap = OmsiJunctionMarkings.Snap(frame, null, edge[0], edge[1], false, reach);
                    Assert.AreEqual("edgeR0", snap.SnapPlace);
                    Assert.AreEqual(4.0, snap.Across, 1e-12);
                    var inside = At(frame, arm, 1.0, 3.2);
                    snap = OmsiJunctionMarkings.Snap(frame, null, inside[0], inside[1], false, reach);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.AreEqual(3.2, snap.Across, 1e-9);
                }
        }

        [Test]
        public void OnAnArmWithACrossingAPointSnapsAcrossAndOntoTheStopLineAtOnce()
        {
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0), Arm(180.0), Arm(90.0, crossing: true), Arm(270.0) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var arm = layout.Arms.FindIndex(candidate => candidate.HeadingDegrees == 90.0);
            var stop = layout.Arms[arm].StopLineAlong - layout.Arms[arm].Mouth;

            // 0.4 m off both the stop line and the right edge: farther than the reach from the anchor where they meet.
            var near = At(frame, arm, stop + 0.4, 3.6);
            var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);

            Assert.AreEqual("edge", snap.SnappedTo);
            Assert.AreEqual("edgeR0", snap.SnapPlace);
            Assert.IsNull(snap.AnchorKey);
            Assert.AreEqual(stop, snap.Along, 1e-9);
            Assert.AreEqual(4.0, snap.Across, 1e-12);
            var anchor = frame.ArmAnchors.Single(candidate => candidate.Arm == arm && candidate.Row == 1 && candidate.Index == 2);
            Assert.AreEqual(anchor.X, snap.X, 1e-9);
            Assert.AreEqual(anchor.Y, snap.Y, 1e-9);
        }

        private const string HighProfilePath = @"Splines\Test\high.sli";

        // The road of Profile with its carriageway at 0.15 m and its pavements at 0.3 m.
        private const string HighProfile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-7\r\n0.3\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.3\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.3\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.15\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n0.1\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.15\r\n0\r\n0.2\r\n[profilepnt]\r\n4\r\n0.3\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.3\r\n0\r\n0.2\r\n[profilepnt]\r\n7\r\n0.3\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-5.5\r\n0.3\r\n1\r\n2\r\n[path]\r\n0\r\n-2\r\n0.15\r\n3.6\r\n1\r\n[path]\r\n0\r\n2\r\n0.15\r\n3.6\r\n0\r\n[path]\r\n1\r\n5.5\r\n0.3\r\n1\r\n2\r\n";

        /// <summary>
        /// Stores a point as the editor makes it from a snap, writes and reads it back and checks that the frame draws it
        /// where the snap showed it, to the millimetre the file keeps.
        /// </summary>
        private static void AssertStoredWhereSnapped(IOmsiMarkingFrame frame, OmsiMarkingSnap snap)
        {
            Assert.IsTrue(snap.Valid);
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p9", Arm = snap.Arm, Along = snap.Along, Across = snap.Across, SnapPlace = snap.SnapPlace });
            var written = set.WriteLines(OmsiMarkingPrefixes.Junction).Single();
            var read = OmsiMarkingSet.Read(written, OmsiMarkingPrefixes.Junction);
            Assert.AreEqual(snap.SnapPlace, read.Points.Single().SnapPlace);

            var drawn = OmsiJunctionMarkings.PointAnchors(frame, read.Points).Single();
            var among = OmsiJunctionMarkings.AllAnchors(frame, read).Single(anchor => anchor.Key == "p9");
            foreach (var anchor in new[] { drawn, among })
            {
                Assert.AreEqual(snap.X, anchor.X, 1e-3);
                Assert.AreEqual(snap.Y, anchor.Y, 1e-3);
                Assert.AreEqual(snap.Height, anchor.Height, 1e-3);
            }
        }

        [Test]
        public void APointStoredFromASnapAcrossIsDrawnWhereTheSnapShowedIt()
        {
            foreach (var frame in Stars())
                for (var arm = 0; arm < 3; arm++)
                {
                    var near = At(frame, arm, 1.27, 0.3);
                    var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);
                    Assert.AreEqual("laneC0", snap.SnapPlace);
                    AssertStoredWhereSnapped(frame, snap);

                    var edge = At(frame, arm, 1.43, -3.7);
                    snap = OmsiJunctionMarkings.Snap(frame, null, edge[0], edge[1], false, Reach);
                    Assert.AreEqual("edgeL0", snap.SnapPlace);
                    AssertStoredWhereSnapped(frame, snap);
                }
        }

        [Test]
        public void APointStoredFromASnapOntoTheStopLineIsDrawnWhereTheSnapShowedIt()
        {
            // A crossing 3.1234 m out, so the stop line does not lie on a round millimetre.
            var crossingArm = Arm(90.0, crossing: true);
            crossingArm.Crossing.DistanceMeters = 3.1234;
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0), Arm(180.0), crossingArm, Arm(270.0) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var arm = layout.Arms.FindIndex(candidate => candidate.HeadingDegrees == 90.0);
            var stop = layout.Arms[arm].StopLineAlong - layout.Arms[arm].Mouth;
            // The stop line does not lie on a round millimetre, so the file rounds it.
            Assert.Greater(Math.Abs(stop - Math.Round(stop, 3)), 1e-9);

            var near = At(frame, arm, stop + 0.2, 1.0);
            var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);
            Assert.AreEqual("row", snap.SnappedTo);
            Assert.AreEqual(stop, snap.Along, 1e-9);
            AssertStoredWhereSnapped(frame, snap);

            var both = At(frame, arm, stop + 0.4, 3.6);
            snap = OmsiJunctionMarkings.Snap(frame, null, both[0], both[1], false, Reach);
            Assert.AreEqual("edgeR0", snap.SnapPlace);
            AssertStoredWhereSnapped(frame, snap);
        }

        [Test]
        public void AFreePointStoredFromASnapIsDrawnWhereTheSnapShowedIt()
        {
            foreach (var frame in Stars())
                for (var arm = 0; arm < 3; arm++)
                {
                    var near = At(frame, arm, 2.3456, 1.2345);
                    var snap = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], true, Reach);
                    Assert.IsNull(snap.SnappedTo);
                    Assert.IsNull(snap.SnapPlace);
                    AssertStoredWhereSnapped(frame, snap);
                }
        }

        [Test]
        public void APointSnappedOntoACrossingBetweenArmsOfDifferentHeightsIsShownAtTheHeightItIsDrawnAt()
        {
            // The carriageways north and west lie at 0.15 m, the one east at 0.1 m.
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0, HighProfile, HighProfilePath), Arm(90.0), Arm(270.0, HighProfile, HighProfilePath) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var north = ArmHeading(frame, 0.0);
            var east = ArmHeading(frame, 90.0);
            var west = ArmHeading(frame, 270.0);
            Assert.AreEqual(0.1, frame.ArmAnchors.First(anchor => anchor.Arm == east).Height, 1e-9);
            Assert.AreEqual(0.15, frame.ArmAnchors.First(anchor => anchor.Arm == west).Height, 1e-9);
            var set = new OmsiMarkingSet();
            set.Lines.Add(new OmsiMarkingLine { From = east + ".1.0", To = west + ".1.2", Style = OmsiMarkingStyle.LaneBoundary });
            set.Lines.Add(new OmsiMarkingLine { From = north + ".1.0", To = east + ".1.2", Style = OmsiMarkingStyle.LaneBoundary });
            var crossing = OmsiJunctionMarkings.AllAnchors(frame, set).Single(anchor => anchor.IsCrossing);

            var snap = OmsiJunctionMarkings.Snap(frame, set, crossing.X + 0.2, crossing.Y, false, Reach);

            Assert.AreEqual("anchor", snap.SnappedTo);
            Assert.AreEqual(crossing.Key, snap.AnchorKey);
            Assert.IsNull(snap.SnapPlace);
            Assert.AreEqual(crossing.X, snap.X, 1e-12);
            Assert.AreEqual(crossing.Y, snap.Y, 1e-12);
            // The crossing's own height lies between the arms' on its line; the point takes that of the arm it is on.
            Assert.Greater(Math.Abs(crossing.Height - snap.Height), 0.005, "the crossing must not lie at its arm's height for the test to mean anything");
            Assert.AreEqual(snap.Arm == east ? 0.1 : 0.15, snap.Height, 1e-9);
            AssertStoredWhereSnapped(frame, snap);
        }

        [Test]
        public void SnappingOntoAFreePointWithoutAPlaceKeepsNoPlace()
        {
            var frame = RightAngled();
            var north = ArmHeading(frame, 0.0);
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = north, Along = 4.0, Across = 1.5 });
            var point = OmsiJunctionMarkings.AllAnchors(frame, set).Single(anchor => anchor.Key == "p0");

            var snap = OmsiJunctionMarkings.Snap(frame, set, point.X + 0.1, point.Y - 0.17, false, Reach);

            Assert.AreEqual("anchor", snap.SnappedTo);
            Assert.AreEqual("p0", snap.AnchorKey);
            Assert.IsNull(snap.SnapPlace);
            Assert.AreEqual(north, snap.Arm);
            Assert.AreEqual(4.0, snap.Along, 1e-9);
            Assert.AreEqual(1.5, snap.Across, 1e-9);
            Assert.AreEqual(point.Height, snap.Height, 1e-12);
            AssertStoredWhereSnapped(frame, snap);
        }

        [Test]
        public void SnappingOntoTheStopLineAnchorOfACrossingArmLiesWhereSnappingAcrossAndAlongDoes()
        {
            var layout = OmsiJunctionLayout.Build(new[] { Arm(0.0), Arm(180.0), Arm(90.0, crossing: true), Arm(270.0) }, null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var arm = layout.Arms.FindIndex(candidate => candidate.HeadingDegrees == 90.0);
            var stop = layout.Arms[arm].StopLineAlong - layout.Arms[arm].Mouth;
            var anchor = frame.ArmAnchors.Single(candidate => candidate.Arm == arm && candidate.Row == 1 && candidate.Index == 2);

            var near = At(frame, arm, stop + 0.4, 3.6);
            var acrossAndAlong = OmsiJunctionMarkings.Snap(frame, null, near[0], near[1], false, Reach);
            var close = At(frame, arm, stop + 0.2, 3.8);
            var onAnchor = OmsiJunctionMarkings.Snap(frame, null, close[0], close[1], false, Reach);

            Assert.AreEqual("anchor", onAnchor.SnappedTo);
            Assert.AreEqual(anchor.Key, onAnchor.AnchorKey);
            Assert.AreEqual("edgeR0", onAnchor.SnapPlace);
            Assert.AreEqual(acrossAndAlong.SnapPlace, onAnchor.SnapPlace);
            Assert.AreEqual(acrossAndAlong.Arm, onAnchor.Arm);
            Assert.AreEqual(acrossAndAlong.Along, onAnchor.Along, 1e-9);
            Assert.AreEqual(acrossAndAlong.Across, onAnchor.Across, 1e-9);
            Assert.AreEqual(acrossAndAlong.X, onAnchor.X, 1e-9);
            Assert.AreEqual(acrossAndAlong.Y, onAnchor.Y, 1e-9);
            Assert.AreEqual(acrossAndAlong.Height, onAnchor.Height, 1e-9);
            AssertStoredWhereSnapped(frame, onAnchor);
        }
    }
}
