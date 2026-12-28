using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Findings of the hand test of stages E7/E8 (ADR 106): free marking points anywhere on the asphalt round the corners of a road
    /// piece's mouth and a star junction (<see cref="IOmsiMarkingFrame.OnCarriageway"/>), snapping onto the kerb round a corner and the
    /// main carriageway's asphalt edge (<see cref="IOmsiMarkingFrame.NearestEdge"/>), and the give-way row of a piece's side arm laid
    /// along the main carriageway's edge.
    /// </summary>
    public sealed class OmsiMarkingCornerPointsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";

        /// <summary>
        /// As the main road of piece #926 in Bremenhaven_Cuxland: a verge at carriageway height between the asphalt and the kerb. The road
        /// builder centres its spline on the whole width, so the asphalt's edge lies at 2.25 m, the kerb behind the verge at 4.75 m; as at
        /// #926 no edge line of the profile lies on the asphalt's edge.
        /// </summary>
        private const string VergeRight = "walk 2 | drive 3.5 back | drive 3.5 right=none | shoulder 2.5 | walk 2";

        /// <summary>The same, mirrored, for a mouth on the left (as piece #922).</summary>
        private const string VergeLeft = "walk 2 | shoulder 2.5 right=none | drive 3.5 back | drive 3.5 | walk 2";

        private const string Side = "walk 2 | drive 2.5 back | drive 2.5 | walk 2";
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";
        private const string CycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1";
        private const string CycleStreetLeft = "shoulder 1 | bike 2 | shoulder 1.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>The reach the editor accepts points within beyond the carriageway.</summary>
        private const double Reach = OmsiJunctionMarkings.LargestSnapMeters;

        private const double Centimetre = 0.01;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length, double radius = 0.0)
        {
            return new OmsiSplineRecord
            {
                LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius,
                GradientStartPercent = 1.3, GradientEndPercent = 1.3
            };
        }

        private static OmsiRoadPieceModel Build(string main, string side, double angle, OmsiRoadPieceSide mouthSide, double radius = 0.0)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = 0, EndStation = 60 };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = 30, Side = mouthSide, AngleDegrees = angle, ProfilePath = SidePath });
            definition.Mouths[0].Upstream.Radius = 8.0;
            definition.Mouths[0].Downstream.Radius = 8.0;
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), Spline(80, radius), null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        private static OmsiRoadPieceMarkingFrame FrameOf(OmsiRoadPieceModel model)
        {
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            Assert.IsNotNull(frame);
            return frame;
        }

        /// <summary>The point of a line a share of its length along it, with the line's unit direction there.</summary>
        private static double[] AtShare(IReadOnlyList<double[]> line, double share, out double directionX, out double directionY)
        {
            var total = 0.0;
            for (var index = 1; index < line.Count; index++)
                total += Distance(line[index - 1], line[index]);
            var wanted = total * share;
            for (var index = 1; index < line.Count; index++)
            {
                var length = Distance(line[index - 1], line[index]);
                if (wanted <= length || index == line.Count - 1)
                {
                    var part = length < 1e-12 ? 0.0 : Math.Min(1.0, wanted / length);
                    directionX = (line[index][0] - line[index - 1][0]) / length;
                    directionY = (line[index][1] - line[index - 1][1]) / length;
                    return new[] { line[index - 1][0] + (line[index][0] - line[index - 1][0]) * part, line[index - 1][1] + (line[index][1] - line[index - 1][1]) * part };
                }
                wanted -= length;
            }
            throw new InvalidOperationException("The line has no length.");
        }

        private static double Distance(double[] a, double[] b)
        {
            return Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
        }

        /// <summary>
        /// The unit normal of a corner's kerb line at a point that points onto the carriageway: away from the middle of its chord, which
        /// lies on the side of the corner's centre, the pavement's side.
        /// </summary>
        private static double[] TowardsCarriageway(IReadOnlyList<double[]> line, double[] point, double directionX, double directionY)
        {
            var first = line[0];
            var last = line[line.Count - 1];
            var chordX = (first[0] + last[0]) / 2.0 - point[0];
            var chordY = (first[1] + last[1]) / 2.0 - point[1];
            var normalX = directionY;
            var normalY = -directionX;
            return normalX * chordX + normalY * chordY > 0.0 ? new[] { -normalX, -normalY } : new[] { normalX, normalY };
        }

        private static double DistanceToLine(IReadOnlyList<double[]> line, double x, double y)
        {
            var best = double.MaxValue;
            for (var index = 1; index < line.Count; index++)
            {
                var a = line[index - 1];
                var b = line[index];
                var dx = b[0] - a[0];
                var dy = b[1] - a[1];
                var share = Math.Max(0.0, Math.Min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / (dx * dx + dy * dy)));
                best = Math.Min(best, Math.Sqrt(Math.Pow(x - a[0] - dx * share, 2) + Math.Pow(y - a[1] - dy * share, 2)));
            }
            return best;
        }

        private static List<double[]> CurveOf(OmsiRoadPieceCornerLayout corner)
        {
            return corner.Curve.Select(point => new[] { point.X, point.Y }).ToList();
        }

        // ---- Points round the corners of a road piece ----

        [TestCase(OmsiRoadPieceSide.Right, 107.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Right, 107.0, 150.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0, -150.0)]
        public void PointsOnTheAsphaltRoundBothCornersAreTakenFreeAndSnapped(OmsiRoadPieceSide side, double angle, double radius)
        {
            var model = Build(side == OmsiRoadPieceSide.Right ? VergeRight : VergeLeft, Side, angle, side, radius);
            var frame = FrameOf(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            // As at #926: the main arm's edge on the mouth's side lies on the asphalt's edge at 2.25 m, not at the kerb behind the verge
            // 2.5 m beyond it (decisions after the hand test E7/E8); the band where points may lie still reaches that kerb.
            var places = frame.Places(1);
            Assert.AreEqual(sigma * 2.25, sigma > 0.0 ? places.Last().Lateral : places.First().Lateral, Centimetre);
            Assert.AreEqual(2, model.Layout.Corners.Count);

            var checkedPoints = 0;
            var refused = 0;
            foreach (var corner in model.Layout.Corners)
            {
                var curve = CurveOf(corner);
                foreach (var share in new[] { 0.1, 0.5, 0.9 })
                {
                    var where = (corner.Upstream ? "upstream" : "downstream") + " corner at " + share;
                    var onCurve = AtShare(curve, share, out var directionX, out var directionY);
                    var inward = TowardsCarriageway(curve, onCurve, directionX, directionY);
                    var x = onCurve[0] + inward[0] * 0.3;
                    var y = onCurve[1] + inward[1] * 0.3;

                    Assert.IsTrue(frame.OnCarriageway(x, y, Reach), where + ": on the carriageway");
                    Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across), where);
                    if (share > 0.3)
                        Assert.AreEqual(2, arm, where + ": in the mouth, the side arm takes it");
                    Assert.IsTrue(frame.Place(arm, along, across, out var placedX, out var placedY, out _), where);
                    Assert.AreEqual(x, placedX, 1e-6, where + ": placed back");
                    Assert.AreEqual(y, placedY, 1e-6, where + ": placed back");

                    // Set freely it stays where it was set and is accepted there.
                    var free = OmsiJunctionMarkings.Snap(frame, null, x, y, true, Reach);
                    Assert.IsTrue(free.Valid, where + ": free");
                    Assert.AreEqual(x, free.X, 1e-6, where + ": free");
                    Assert.AreEqual(y, free.Y, 1e-6, where + ": free");
                    Assert.IsTrue(frame.OnCarriageway(free.X, free.Y, Reach), where + ": free, accepted");

                    // Snapped it lands on the kerb line, in metres without a place, and is accepted there.
                    var snapped = OmsiJunctionMarkings.Snap(frame, null, x, y, false, Reach);
                    Assert.IsTrue(snapped.Valid, where + ": snapped");
                    Assert.IsTrue(frame.OnCarriageway(snapped.X, snapped.Y, Reach), where + ": snapped, accepted");
                    if (snapped.SnappedTo == "edge" && snapped.SnapPlace == null && share > 0.3)
                        Assert.AreEqual(0.0, DistanceToLine(curve, snapped.X, snapped.Y), 1e-6, where + ": on the kerb line");
                    if (share == 0.5)
                    {
                        Assert.AreEqual("edge", snapped.SnappedTo, where);
                        Assert.IsNull(snapped.SnapPlace, where);
                    }
                    checkedPoints++;
                }

                // Two metres behind the kerb line, on the pavement, a point is refused; where that still lies within the main road's band
                // (on the verge at carriageway height, which the main road takes as far as its kerb), the band takes it.
                foreach (var share in new[] { 0.5, 0.9 })
                {
                    var onCurve = AtShare(curve, share, out var directionX, out var directionY);
                    var inward = TowardsCarriageway(curve, onCurve, directionX, directionY);
                    var behindX = onCurve[0] - inward[0] * 2.0;
                    var behindY = onCurve[1] - inward[1] * 2.0;
                    model.Layout.Frame.ToCurve(behindX, behindY, out _, out var behindT);
                    if (sigma * behindT <= 4.75 + Reach)
                        continue;
                    Assert.IsFalse(frame.OnCarriageway(behindX, behindY, Reach), (corner.Upstream ? "upstream" : "downstream") + " corner at " + share + ": behind the kerb");
                    refused++;
                }

                // Where the corner leaves the main carriageway's edge, 0.2 m either side of that edge is taken.
                model.Layout.Frame.ToCurve(corner.Curve[0].X, corner.Curve[0].Y, out var footS, out var footT);
                Assert.AreEqual(sigma * 2.25, footT, Centimetre, "the corner leaves the asphalt's edge");
                foreach (var offset in new[] { -0.2, 0.2 })
                {
                    model.Layout.Frame.ToLocal(footS, footT + sigma * offset, out var footX, out var footY);
                    Assert.IsTrue(frame.OnCarriageway(footX, footY, Reach), "at the corner's foot, " + offset);
                    Assert.IsTrue(OmsiJunctionMarkings.Snap(frame, null, footX, footY, true, Reach).Valid, "at the corner's foot, " + offset);
                }
            }
            Assert.AreEqual(6, checkedPoints);
            Assert.GreaterOrEqual(refused, 2, "points behind the kerb lines were refused");

            // A metre beyond the port is off the piece.
            frame.Place(2, model.Layout.Arm.Length + 1.0, 0.0, out var beyondX, out var beyondY, out _);
            Assert.IsFalse(frame.OnCarriageway(beyondX, beyondY, Reach), "beyond the port");
            frame.Place(2, model.Layout.Arm.Length - 0.5, 0.0, out var beforeX, out var beforeY, out _);
            Assert.IsTrue(frame.OnCarriageway(beforeX, beforeY, Reach), "before the port");
        }

        [TestCase(OmsiRoadPieceSide.Right, 107.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0)]
        public void APointSnapsOntoTheAsphaltsEdgeBeforeTheVerge(OmsiRoadPieceSide side, double angle)
        {
            var model = Build(side == OmsiRoadPieceSide.Right ? VergeRight : VergeLeft, Side, angle, side);
            var frame = FrameOf(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var curve = model.Layout.Frame;

            // Before the mouth, 0.3 m out on the verge: the main arm's edge, which lies on the asphalt's edge, takes it.
            curve.ToLocal(5.0, sigma * 2.55, out var x, out var y);
            var snap = OmsiJunctionMarkings.Snap(frame, null, x, y, false, Reach);
            Assert.IsTrue(snap.Valid);
            Assert.AreEqual("edge", snap.SnappedTo);
            Assert.AreEqual(sigma > 0.0 ? "edgeL0" : "edgeR0", snap.SnapPlace, "arm 0 runs against s, so the mouth's side is its left on the right");
            Assert.AreEqual(0, snap.Arm);
            curve.ToCurve(snap.X, snap.Y, out var s, out var t);
            Assert.AreEqual(sigma * 2.25, t, 1e-6);
            Assert.AreEqual(5.0, s, 1e-6);
            Assert.IsTrue(frame.OnCarriageway(snap.X, snap.Y, Reach));
            // The edge runs along the main road there.
            Assert.IsTrue(frame.NearestEdge(snap.X, snap.Y, 0.001, out _, out _, out var directionX, out var directionY));
            Assert.AreEqual(1.0, Math.Abs(directionY), 1e-6);
            Assert.AreEqual(0.0, directionX, 1e-6);

            // Stored as a point on that place, it comes back where it snapped.
            var point = new OmsiMarkingPoint { Key = "p0", Arm = snap.Arm, Along = snap.Along, Across = snap.Across, SnapPlace = snap.SnapPlace };
            var placed = OmsiJunctionMarkings.PointAnchors(frame, new[] { point }).Single();
            Assert.AreEqual(snap.X, placed.X, 1e-6);
            Assert.AreEqual(snap.Y, placed.Y, 1e-6);

            // Near a kerb line, on the kerb line.
            var corner = model.Layout.Corners.First(each => each.Upstream);
            var onCurve = AtShare(CurveOf(corner), 0.6, out var alongX, out var alongY);
            var inward = TowardsCarriageway(CurveOf(corner), onCurve, alongX, alongY);
            var nearKerb = OmsiJunctionMarkings.Snap(frame, null, onCurve[0] + inward[0] * 0.4, onCurve[1] + inward[1] * 0.4, false, Reach);
            Assert.AreEqual("edge", nearKerb.SnappedTo);
            Assert.AreEqual(0.0, DistanceToLine(CurveOf(corner), nearKerb.X, nearKerb.Y), 1e-6);
            Assert.IsTrue(frame.NearestEdge(nearKerb.X, nearKerb.Y, 0.001, out _, out _, out var kerbX, out var kerbY));
            Assert.AreEqual(1.0, Math.Abs(kerbX * alongX + kerbY * alongY), 0.01, "the guide runs along the kerb line");
        }

        [Test]
        public void APointInTheCornerWithALengthBeforeTheMouthIsReadWrittenAndDrawnWhereItWas()
        {
            var model = Build(VergeRight, Side, 107.0, OmsiRoadPieceSide.Right);
            var frame = FrameOf(model);
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 2, Along = -2.0, Across = 8.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = frame.ArmAnchors.First(anchor => anchor.Arm == 2 && anchor.Row == 0).Key, Style = OmsiMarkingStyle.EdgeLine });

            var text = string.Join("\n", set.WriteLines(OmsiMarkingPrefixes.Piece));
            StringAssert.Contains("p0 2 -2 8", text);
            var read = OmsiMarkingSet.Read(text, OmsiMarkingPrefixes.Piece);
            Assert.AreEqual(1, read.Points.Count);
            Assert.AreEqual(2, read.Points[0].Arm);
            Assert.AreEqual(-2.0, read.Points[0].Along, 1e-9);
            Assert.AreEqual(8.0, read.Points[0].Across, 1e-9);

            frame.Place(2, -2.0, 8.0, out var x, out var y, out _);
            var anchor = OmsiJunctionMarkings.PointAnchors(frame, read.Points).Single();
            Assert.AreEqual(x, anchor.X, 1e-9);
            Assert.AreEqual(y, anchor.Y, 1e-9);
            // Wherever the frame locates it, it is placed back there.
            Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
            Assert.IsTrue(frame.Place(arm, along, across, out var againX, out var againY, out _));
            Assert.AreEqual(x, againX, 1e-6);
            Assert.AreEqual(y, againY, 1e-6);
            // Its line starts at it.
            var path = OmsiJunctionMarkings.Path(frame, OmsiJunctionMarkings.AllAnchors(frame, read), read.Lines[0]);
            Assert.IsNotNull(path);
            Assert.AreEqual(x, path[0][0], 1e-6);
            Assert.AreEqual(y, path[0][1], 1e-6);
        }

        // ---- Points round the corners of a star junction ----

        [Test]
        public void APointInTheCornerOfATeeJunctionIsTakenAndSnapsOntoTheKerb()
        {
            const string path = @"Splines\Test\road.sli";
            var profile = OmsiSplineProfile.Parse(Sli(Street), path);
            var layout = OmsiJunctionLayout.Build(new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = path, Profile = profile
            }), null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            Assert.AreEqual(3, layout.CornerKerbs.Count);
            Assert.Greater(layout.CarriagewayOutline.Count, 8);

            // The corner between the arm to the north and the one to the east, half-way round, 0.3 m onto the carriageway.
            var kerb = layout.CornerKerbs.First(each => each.Count > 2 && each.All(point => point[0] > 0.0 && point[1] > 0.0));
            var onKerb = AtShare(kerb, 0.5, out var directionX, out var directionY);
            var inward = TowardsCarriageway(kerb, onKerb, directionX, directionY);
            var x = onKerb[0] + inward[0] * 0.3;
            var y = onKerb[1] + inward[1] * 0.3;

            // The bands of the arms leave it out: before, it was refused.
            Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
            var places = frame.Places(arm);
            var inBand = across >= places.First().Lateral - Reach && across <= places.Last().Lateral + Reach;
            Assert.IsFalse(inBand, "the point lies in the corner beside the arms' bands");

            Assert.IsTrue(frame.OnCarriageway(x, y, Reach));
            var free = OmsiJunctionMarkings.Snap(frame, null, x, y, true, Reach);
            Assert.IsTrue(free.Valid);
            Assert.IsTrue(frame.OnCarriageway(free.X, free.Y, Reach));
            var snapped = OmsiJunctionMarkings.Snap(frame, null, x, y, false, Reach);
            Assert.AreEqual("edge", snapped.SnappedTo);
            Assert.IsNull(snapped.SnapPlace);
            Assert.AreEqual(0.0, DistanceToLine(kerb, snapped.X, snapped.Y), 1e-6);
            Assert.IsTrue(frame.OnCarriageway(snapped.X, snapped.Y, Reach));
            Assert.IsTrue(frame.Place(snapped.Arm, snapped.Along, snapped.Across, out var placedX, out var placedY, out _));
            Assert.AreEqual(snapped.X, placedX, 1e-9);
            Assert.AreEqual(snapped.Y, placedY, 1e-9);

            // Behind the kerb, on the pavement, and south of the main road, where no arm is, it is refused.
            Assert.IsFalse(frame.OnCarriageway(onKerb[0] - inward[0] * 2.0, onKerb[1] - inward[1] * 2.0, Reach));
            Assert.IsFalse(frame.OnCarriageway(0.0, -6.0, Reach));
        }

        // ---- The give-way row along the main carriageway's edge ----

        [TestCase(45.0, OmsiRoadPieceSide.Right, 0.0)]
        [TestCase(90.0, OmsiRoadPieceSide.Right, 0.0)]
        [TestCase(135.0, OmsiRoadPieceSide.Right, 0.0)]
        [TestCase(45.0, OmsiRoadPieceSide.Left, 0.0)]
        [TestCase(90.0, OmsiRoadPieceSide.Left, 0.0)]
        [TestCase(135.0, OmsiRoadPieceSide.Left, 0.0)]
        [TestCase(45.0, OmsiRoadPieceSide.Right, 150.0)]
        [TestCase(135.0, OmsiRoadPieceSide.Right, -150.0)]
        [TestCase(45.0, OmsiRoadPieceSide.Left, -150.0)]
        [TestCase(135.0, OmsiRoadPieceSide.Left, 150.0)]
        [TestCase(90.0, OmsiRoadPieceSide.Right, 150.0)]
        public void EachAnchorOfTheGiveWayRowLiesAlongTheMainCarriagewaysEdgeJustBehindItsEdgeLine(double angle, OmsiRoadPieceSide side, double radius)
        {
            var model = Build(Street, Side, angle, side, radius);
            var frame = FrameOf(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var row = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).OrderBy(anchor => anchor.Index).ToList();
            // As many anchors as places across the side arm, in their order, at their places.
            CollectionAssert.AreEqual(frame.Places(2).Select(place => place.Lateral), row.Select(anchor => anchor.Lateral));
            // The broken edge line on the carriageway's edge at 3.25 m reaches 0.125 m beyond it; half a give-way line (0.25 m) further
            // the row lies (review of 5cd619e), on a bend a little further still, so the straight give-way line does not dip onto it.
            var clear = 3.25 + OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.BrokenEdgeLine).Width / 2.0 + OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.GiveWayLine).Width / 2.0;
            var rowT = new List<double>();
            var alongs = new List<double>();
            foreach (var anchor in row)
            {
                model.Layout.Frame.ToCurve(anchor.X, anchor.Y, out _, out var t);
                rowT.Add(sigma * t);
                Assert.AreEqual(clear, sigma * t, radius == 0.0 ? Centimetre : 0.06, anchor.Key + " lies along the main carriageway's edge");
                Assert.GreaterOrEqual(sigma * t, clear - 1e-6, anchor.Key + " lies behind the edge line");
                Assert.IsTrue(frame.LocateOn(2, anchor.X, anchor.Y, out var along, out var across));
                Assert.AreEqual(anchor.Lateral, across, 1e-9, anchor.Key);
                alongs.Add(along);
            }
            if (angle == 90.0 && radius == 0.0)
                // Square to a straight main road the row runs straight across the arm, as before.
                Assert.AreEqual(0.0, alongs.Max() - alongs.Min(), 1e-6);
            else if (radius == 0.0)
                Assert.Greater(alongs.Max() - alongs.Min(), 1.0, "a slanting mouth slants the row");

            // A give-way line between the row's outer anchors runs straight between them, on the carriageway along its edge.
            var line = new OmsiMarkingLine { From = row.First().Key, To = row.Last().Key, Style = OmsiMarkingStyle.GiveWayLine, Curvature = 0.0 };
            var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line);
            Assert.IsNotNull(path);
            var dx = row.Last().X - row.First().X;
            var dy = row.Last().Y - row.First().Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            Assert.AreEqual(0.0, rowT.Max() - rowT.Min(), 1e-6, "all on one line along the edge");
            foreach (var point in path)
            {
                Assert.AreEqual(0.0, ((point[0] - row.First().X) * dy - (point[1] - row.First().Y) * dx) / length, 1e-6, "straight");
                model.Layout.Frame.ToCurve(point[0], point[1], out _, out var t);
                // On a bend the chord leaves the line along the edge by at most its sagitta, a few centimetres, never in onto the edge line.
                Assert.AreEqual(clear, sigma * t, radius == 0.0 ? Centimetre : 0.06, "along the edge");
                Assert.GreaterOrEqual(sigma * t, clear - 1e-6, "behind the edge line");
            }
            for (var share = 0.0; share <= 1.0; share += 0.05)
            {
                model.Layout.Frame.ToCurve(row.First().X + dx * share, row.First().Y + dy * share, out _, out var t);
                Assert.GreaterOrEqual(sigma * t, clear - 1e-6, "the chord stays behind the edge line at " + share);
            }

            // The suggestion lays its give-way line between anchors of this row.
            var suggested = OmsiRoadPieceMarkings.Suggest(model, null);
            Assert.IsTrue(suggested.Markings.Lines.Any(each => each.Style == OmsiMarkingStyle.GiveWayLine &&
                                                      row.Any(anchor => anchor.Key == each.From) && row.Any(anchor => anchor.Key == each.To)));
        }

        // ---- Snapping onto the nearest of edge, row and line (review of 5cd619e) ----

        [TestCase(OmsiRoadPieceSide.Right, 107.0)]
        [TestCase(OmsiRoadPieceSide.Left, 79.0)]
        public void APointOnALineBeforeAKerbLineSnapsOntoTheLineNotTheKerb(OmsiRoadPieceSide side, double angle)
        {
            var model = Build(side == OmsiRoadPieceSide.Right ? VergeRight : VergeLeft, Side, angle, side);
            var frame = FrameOf(model);
            // A line 0.3 m before the upstream corner's kerb line, along it, between two free points 1.5 m either side of its middle.
            var kerb = CurveOf(model.Layout.Corners.First(corner => corner.Upstream));
            var middle = AtShare(kerb, 0.5, out var alongX, out var alongY);
            var inward = TowardsCarriageway(kerb, middle, alongX, alongY);
            var set = new OmsiMarkingSet();
            foreach (var offset in new[] { -1.5, 1.5 })
            {
                var x = middle[0] + inward[0] * 0.3 + alongX * offset;
                var y = middle[1] + inward[1] * 0.3 + alongY * offset;
                Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
                set.Points.Add(new OmsiMarkingPoint { Key = set.NextPointKey(), Arm = arm, Along = along, Across = across });
            }
            set.Lines.Add(new OmsiMarkingLine { From = set.Points[0].Key, To = set.Points[1].Key, Style = OmsiMarkingStyle.LaneLine });
            var path = OmsiJunctionMarkings.Path(frame, OmsiJunctionMarkings.AllAnchors(frame, set), set.Lines[0]);

            // On the line, and 0.1 m off it towards the kerb, which is then 0.2 m away: onto the line, at the foot of the perpendicular.
            foreach (var off in new[] { 0.3, 0.2 })
            {
                var x = middle[0] + inward[0] * off;
                var y = middle[1] + inward[1] * off;
                Assert.IsTrue(frame.NearestEdge(x, y, Reach, out _, out _, out _, out _), "the kerb line lies within reach");
                var snap = OmsiJunctionMarkings.Snap(frame, set, x, y, false, Reach);
                Assert.IsTrue(snap.Valid, "at " + off);
                Assert.AreEqual("marking", snap.SnappedTo, "at " + off);
                Assert.AreEqual(0.0, DistanceToLine(path, snap.X, snap.Y), 1e-6, "at " + off + ": on the line");
                // With targets, the same.
                var withTargets = OmsiJunctionMarkings.Snap(OmsiJunctionMarkings.SnapTargets(frame, set), x, y, false, Reach);
                Assert.AreEqual("marking", withTargets.SnappedTo);
                Assert.AreEqual(snap.X, withTargets.X, 1e-12);
                Assert.AreEqual(snap.Y, withTargets.Y, 1e-12);
            }
            // Nearer the kerb than the line, onto the kerb.
            var nearKerb = OmsiJunctionMarkings.Snap(frame, set, middle[0] + inward[0] * 0.1, middle[1] + inward[1] * 0.1, false, Reach);
            Assert.AreEqual("edge", nearKerb.SnappedTo);
            Assert.AreEqual(0.0, DistanceToLine(kerb, nearKerb.X, nearKerb.Y), 1e-6);
        }

        [TestCase(OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0)]
        public void OnlyTheGiveWayRowIsTakenAsItSlantsTheCycleCrossingsCornersAtTheirMean(OmsiRoadPieceSide side, double angle)
        {
            var model = Build(side == OmsiRoadPieceSide.Right ? CycleStreet : CycleStreetLeft, Side, angle, side);
            var frame = FrameOf(model);
            foreach (var arm in new[] { 0, 1 })
            {
                var corners = frame.ArmAnchors.Where(anchor => anchor.Arm == arm && anchor.Row == 2).ToList();
                Assert.AreEqual(2, corners.Count, "arm " + arm + ": the cycle crossing's two corners");
                var alongs = corners.Select(anchor =>
                {
                    frame.LocateOn(arm, anchor.X, anchor.Y, out var along, out _);
                    return along;
                }).ToList();
                Assert.Greater(Math.Abs(alongs[1] - alongs[0]), 0.1, "arm " + arm + ": at an oblique mouth the corners lie apart along the arm");
                var rows = OmsiJunctionMarkings.Rows(frame, arm);
                Assert.AreEqual(3, rows.Count, "arm " + arm + ": rows 0, 1 and 2");
                Assert.IsFalse(rows.Any(row => row.Slants), "arm " + arm + ": no row of a main arm is taken as it slants");
                // Anywhere across, row 2 lies at the mean of its corners, as before the give-way row could slant.
                var mean = alongs.Average();
                foreach (var across in new[] { corners[0].Lateral, (corners[0].Lateral + corners[1].Lateral) / 2.0, corners[1].Lateral })
                    Assert.AreEqual(mean, rows[2].AlongAt(across), 1e-9, "arm " + arm + " at " + across);

                // The targets a dragged point snaps with hold the same row. (A click right beside the corners is located on the side
                // arm, as they lie beyond the main carriageway's edge between the corners; the main arm's rows are what snapping looks at
                // for a point located on the main arm.)
                var targets = OmsiJunctionMarkings.SnapTargets(frame, null);
                Assert.AreEqual(mean, targets.Rows(arm)[2].AlongAt((corners[0].Lateral + corners[1].Lateral) / 2.0), 1e-9);
            }
            var sideRows = OmsiJunctionMarkings.Rows(frame, 2);
            Assert.IsTrue(sideRows[1].Slants, "the give-way row along the main carriageway's edge slants at an oblique mouth");
            Assert.IsFalse(sideRows[0].Slants, "the port's row runs straight across");
        }

        // ---- The mouth's outline on a short arm ----

        [TestCase(OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0)]
        [TestCase(OmsiRoadPieceSide.Right, 90.0)]
        public void OnAVeryShortArmTheMouthsOutlineDoesNotFoldOverItself(OmsiRoadPieceSide side, double angle)
        {
            var auto = Build(Street, Side, angle, side);
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = 0, EndStation = 60 };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = 30, Side = side, AngleDegrees = angle, ProfilePath = SidePath, ArmLength = auto.Layout.Arm.Start });
            definition.Mouths[0].Upstream.Radius = 8.0;
            definition.Mouths[0].Downstream.Radius = 8.0;
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(Street), Sli(Side), Spline(80), null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            var frame = FrameOf(model);
            var outline = frame.MouthOutline;
            Assert.Greater(outline.Count, 8);

            // The port lies no nearer than where either corner ends.
            foreach (var corner in model.Layout.Corners)
            {
                var end = corner.Curve[corner.Curve.Count - 1];
                frame.LocateOn(2, end.X, end.Y, out var endAlong, out _);
                var portAlongs = outline.Select(point =>
                {
                    frame.LocateOn(2, point[0], point[1], out var along, out _);
                    return along;
                }).ToList();
                Assert.GreaterOrEqual(portAlongs.Max(), endAlong - 1e-9, "the port reaches the corner's end");
            }

            // No two edges of the outline that do not share a corner cross.
            var count = outline.Count;
            for (var first = 0; first < count; first++)
                for (var second = first + 2; second < count; second++)
                {
                    if (first == 0 && second == count - 1)
                        continue;
                    Assert.IsFalse(ProperlyCross(outline[first], outline[(first + 1) % count], outline[second], outline[(second + 1) % count]),
                        "edges " + first + " and " + second + " cross");
                }

            // The middle of the mouth is on the carriageway, a point beyond the port is not.
            frame.Place(2, model.Layout.Arm.Length / 2.0, 0.0, out var inX, out var inY, out _);
            Assert.IsTrue(frame.OnCarriageway(inX, inY, Reach));
            frame.Place(2, model.Layout.Arm.Length + 2.0, 0.0, out var outX, out var outY, out _);
            Assert.IsFalse(frame.OnCarriageway(outX, outY, Reach));
        }

        /// <summary>Whether two segments cross at a point inside both (touching ends and overlaps along one line do not count).</summary>
        private static bool ProperlyCross(double[] a, double[] b, double[] c, double[] d)
        {
            double Side(double[] p, double[] q, double[] r) => (q[0] - p[0]) * (r[1] - p[1]) - (q[1] - p[1]) * (r[0] - p[0]);
            const double tiny = 1e-9;
            var abc = Side(a, b, c);
            var abd = Side(a, b, d);
            var cda = Side(c, d, a);
            var cdb = Side(c, d, b);
            return (abc > tiny && abd < -tiny || abc < -tiny && abd > tiny) && (cda > tiny && cdb < -tiny || cda < -tiny && cdb > tiny);
        }

        [TestCase(OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0)]
        public void WithACycleCrossingEachAnchorOfTheGiveWayRowKeepsItsClearanceBehindIt(OmsiRoadPieceSide side, double angle)
        {
            var model = Build(side == OmsiRoadPieceSide.Right ? CycleStreet : CycleStreetLeft, Side, angle, side);
            var frame = FrameOf(model);
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var crossing = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised && !shape.IsLine);
            var outer = crossing.Points.Max(point => sigma * point.T);
            foreach (var anchor in frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1))
            {
                model.Layout.Frame.ToCurve(anchor.X, anchor.Y, out _, out var t);
                Assert.AreEqual(outer + OmsiRoadPieceMarkingFrame.CycleCrossingClearance, sigma * t, Centimetre, anchor.Key);
            }
        }

        [TestCase(OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0)]
        public void APointSnappedOntoTheSlantingGiveWayRowLiesOnIt(OmsiRoadPieceSide side, double angle)
        {
            // With a cycle crossing the row lies well beyond the main carriageway's edge, so between two places across the side arm a
            // point near the row snaps onto the row, not onto the edge: onto the line through its anchors, not the row's mean along.
            var model = Build(side == OmsiRoadPieceSide.Right ? CycleStreet : CycleStreetLeft, Side, angle, side);
            var frame = FrameOf(model);
            var row = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).OrderBy(anchor => anchor.Lateral).ToList();
            var alongs = row.Select(anchor =>
            {
                frame.LocateOn(2, anchor.X, anchor.Y, out var along, out _);
                return along;
            }).ToList();
            Assert.Greater(alongs.Max() - alongs.Min(), 1.0, "the row slants");
            var across = (row[0].Lateral + row[1].Lateral) / 2.0;
            var rowAlong = alongs[0] + (alongs[1] - alongs[0]) * (across - row[0].Lateral) / (row[1].Lateral - row[0].Lateral);
            frame.Place(2, rowAlong + 0.3, across, out var x, out var y, out _);

            var snap = OmsiJunctionMarkings.Snap(frame, null, x, y, false, Reach);
            Assert.IsTrue(snap.Valid);
            Assert.AreEqual("row", snap.SnappedTo);
            Assert.AreEqual(2, snap.Arm);
            Assert.AreEqual(across, snap.Across, 1e-9);
            Assert.AreEqual(rowAlong, snap.Along, 1e-6);
            Assert.AreEqual(0.0, DistanceToLine(new[] { new[] { row[0].X, row[0].Y }, new[] { row[1].X, row[1].Y } }, snap.X, snap.Y), 1e-6,
                "on the give-way line between the row's anchors");
        }

        // ---- Rows measured in the plane (review of 0b621c1) ----

        [TestCase(OmsiRoadPieceSide.Right, 60.0)]
        [TestCase(OmsiRoadPieceSide.Left, 120.0)]
        public void TheSlantingGiveWayRowIsMeasuredSquareToItAndBeatsAFartherLine(OmsiRoadPieceSide side, double angle)
        {
            var model = Build(Street, Side, angle, side);
            var frame = FrameOf(model);
            var row = frame.ArmAnchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 1).OrderBy(anchor => anchor.Lateral).ToList();
            var places = frame.Places(2).Select(place => place.Lateral).ToList();
            // Between the lane boundary and the edge right of it, off both by more than the reach.
            var right = places.First(lateral => lateral > 0.5);
            var across = right / 2.0;
            const double reach = 0.45;
            Assert.IsTrue(places.All(lateral => Math.Abs(lateral - across) > reach));
            var first = row.Last(anchor => anchor.Lateral <= across);
            var second = row.First(anchor => anchor.Lateral > across);
            frame.LocateOn(2, first.X, first.Y, out var firstAlong, out _);
            frame.LocateOn(2, second.X, second.Y, out var secondAlong, out _);
            var rowAlong = firstAlong + (secondAlong - firstAlong) * (across - first.Lateral) / (second.Lateral - first.Lateral);

            // 0.4 m along the arm behind the row, which slants at 30° to the arm's across: square to it the row is about 0.35 m away.
            const double behind = 0.4;
            Assert.IsTrue(frame.Place(2, rowAlong + behind, across, out var x, out var y, out _));
            var square = DistanceToLine(new[] { new[] { first.X, first.Y }, new[] { second.X, second.Y } }, x, y);
            Assert.Less(square, behind - 0.03, "the row slants");
            Assert.IsTrue(frame.Locate(x, y, out var locatedArm, out _, out _));
            Assert.AreEqual(2, locatedArm);
            Assert.IsFalse(frame.NearestEdge(x, y, reach, out _, out _, out _, out _), "no edge within reach");

            // A line along the arm between the two: farther than the row square to it, nearer than the row along the arm.
            var lineOff = (square + behind) / 2.0;
            var set = new OmsiMarkingSet();
            foreach (var offset in new[] { -1.5, 1.5 })
                set.Points.Add(new OmsiMarkingPoint { Key = set.NextPointKey(), Arm = 2, Along = rowAlong + behind + offset, Across = across + lineOff });
            set.Lines.Add(new OmsiMarkingLine { From = set.Points[0].Key, To = set.Points[1].Key, Style = OmsiMarkingStyle.LaneLine });

            var snap = OmsiJunctionMarkings.Snap(frame, set, x, y, false, reach);
            Assert.IsTrue(snap.Valid);
            Assert.AreEqual("row", snap.SnappedTo, "the row square to it beats the line");
            Assert.AreEqual(2, snap.Arm);
            Assert.AreEqual(across, snap.Across, 1e-9);
            Assert.AreEqual(rowAlong, snap.Along, 1e-6);
            var withTargets = OmsiJunctionMarkings.Snap(OmsiJunctionMarkings.SnapTargets(frame, set), x, y, false, reach);
            Assert.AreEqual("row", withTargets.SnappedTo);
            Assert.AreEqual(snap.Along, withTargets.Along, 1e-12);

            // The line nearer still than the row square to it: the line.
            var nearer = new OmsiMarkingSet();
            foreach (var offset in new[] { -1.5, 1.5 })
                nearer.Points.Add(new OmsiMarkingPoint { Key = nearer.NextPointKey(), Arm = 2, Along = rowAlong + behind + offset, Across = across + square - 0.03 });
            nearer.Lines.Add(new OmsiMarkingLine { From = nearer.Points[0].Key, To = nearer.Points[1].Key, Style = OmsiMarkingStyle.LaneLine });
            Assert.AreEqual("marking", OmsiJunctionMarkings.Snap(frame, nearer, x, y, false, reach).SnappedTo);
        }

        [Test]
        public void AtAStarJunctionALineBeatsAFartherKerbAndANearerKerbBeatsTheLine()
        {
            const string path = @"Splines\Test\road.sli";
            var profile = OmsiSplineProfile.Parse(Sli(Street), path);
            var layout = OmsiJunctionLayout.Build(new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = path, Profile = profile
            }), null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var kerb = layout.CornerKerbs.First(each => each.Count > 2 && each.All(point => point[0] > 0.0 && point[1] > 0.0));
            var middle = AtShare(kerb, 0.5, out var alongX, out var alongY);
            var inward = TowardsCarriageway(kerb, middle, alongX, alongY);

            // A line 0.3 m off the kerb round the corner, along its tangent there, between two free points 1 m either side.
            var set = new OmsiMarkingSet();
            foreach (var offset in new[] { -1.0, 1.0 })
            {
                var x = middle[0] + inward[0] * 0.3 + alongX * offset;
                var y = middle[1] + inward[1] * 0.3 + alongY * offset;
                Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
                set.Points.Add(new OmsiMarkingPoint { Key = set.NextPointKey(), Arm = arm, Along = along, Across = across });
            }
            set.Lines.Add(new OmsiMarkingLine { From = set.Points[0].Key, To = set.Points[1].Key, Style = OmsiMarkingStyle.LaneLine });
            var line = OmsiJunctionMarkings.Path(frame, OmsiJunctionMarkings.AllAnchors(frame, set), set.Lines[0]);

            // 0.2 m off the kerb, 0.1 m off the line: onto the line.
            var nearLine = OmsiJunctionMarkings.Snap(frame, set, middle[0] + inward[0] * 0.2, middle[1] + inward[1] * 0.2, false, Reach);
            Assert.IsTrue(nearLine.Valid);
            Assert.AreEqual("marking", nearLine.SnappedTo);
            Assert.AreEqual(0.0, DistanceToLine(line, nearLine.X, nearLine.Y), 1e-6);
            // 0.1 m off the kerb, 0.2 m off the line: onto the kerb.
            var nearKerb = OmsiJunctionMarkings.Snap(frame, set, middle[0] + inward[0] * 0.1, middle[1] + inward[1] * 0.1, false, Reach);
            Assert.IsTrue(nearKerb.Valid);
            Assert.AreEqual("edge", nearKerb.SnappedTo);
            Assert.AreEqual(0.0, DistanceToLine(kerb, nearKerb.X, nearKerb.Y), 1e-6);
        }
    }
}
