using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Road markings at road pieces (ADR 106, markings at road pieces, stage E5): the piece's marking frame (anchors along the main
    /// road's curve and the side arm, lines that keep their distance from the edge round a bend, markings on the surface as built),
    /// the markings stored in the piece's definition and kept through every change, and remaking a piece with new markings in one build.
    /// </summary>
    public sealed class OmsiRoadPieceMarkingsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";

        /// <summary>The street with edge lines 0.2 m inside both kerbs, as the road builder draws them in white.</summary>
        private const string LinedStreet = "walk 2.5 right=solid | drive 3.25 back | drive 3.25 right=solid | walk 2.5";
        private const string WideStreet = "walk 2.5 | drive 3.25 back | drive 3.25 back | drive 3.25 | drive 3.25 | walk 2.5";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";
        private const string WideSide = "walk 2 | drive 3.5 back | drive 3.5 | walk 2";
        private const string SharedSurface = "drive 3 back | drive 3";
        private const string VergeStreet = "walk 2 | drive 3.5 back | drive 3.5 | parking 2.5 | walk 2";
        private const string CycleStreet = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1";

        /// <summary>One centimetre: anchors and lines lie where they should to it.</summary>
        private const double Centimetre = 0.01;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length, double radius = 0.0, double gradientStart = 0.0, double gradientEnd = 0.0, double cantStart = 0.0,
            double cantEnd = 0.0, double chain = 0.0)
        {
            return new OmsiSplineRecord
            {
                LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius,
                GradientStartPercent = gradientStart, GradientEndPercent = gradientEnd, CantStartPercent = cantStart, CantEndPercent = cantEnd, ChainOffset = chain
            };
        }

        private static OmsiRoadPieceDefinition Piece(double start, double end, double station, OmsiRoadPieceSide side, double angle)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = start, EndStation = end };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = station, Side = side, AngleDegrees = angle, ProfilePath = SidePath });
            return definition;
        }

        /// <summary>Lets the layer of a kind on the mouth's side run across the mouth at both corners.</summary>
        private static void Across(OmsiRoadPieceDefinition definition, string main, OmsiLayerKind kind)
        {
            var layers = OmsiCrossSectionLayers.Classify(Sli(main), MainPath, false);
            var layer = (definition.Mouths[0].Side == OmsiRoadPieceSide.Right ? layers.RightSide : layers.LeftSide).First(each => each.Kind == kind);
            definition.Mouths[0].UpstreamLayers.Set(layer, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(layer, OmsiLayerBehaviour.ContinuesAcross);
        }

        private static OmsiRoadPieceModel Build(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        private static OmsiRoadPieceMarkingFrame FrameOf(OmsiRoadPieceModel model)
        {
            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            Assert.IsNotNull(frame);
            return frame;
        }

        /// <summary>The markings' own white mesh: the one whose texture the piece writes itself.</summary>
        private static OmsiGeneratedMesh MarkingMesh(OmsiRoadPieceModel model)
        {
            return model.Meshes.Single(mesh => mesh.Texture.StartsWith("MapWorks_marking_white", StringComparison.OrdinalIgnoreCase) &&
                                               model.Generated.Files.ContainsKey("texture\\" + mesh.Texture));
        }

        private static OmsiMarkingAnchor Anchor(IOmsiMarkingFrame frame, string key)
        {
            return frame.ArmAnchors.Single(anchor => anchor.Key == key);
        }

        /// <summary>The anchor of a row of an arm at a lateral, within a centimetre.</summary>
        private static OmsiMarkingAnchor AnchorAt(IOmsiMarkingFrame frame, int arm, int row, double lateral)
        {
            return frame.ArmAnchors.Single(anchor => anchor.Arm == arm && anchor.Row == row && Math.Abs(anchor.Lateral - lateral) < Centimetre);
        }

        // ---- Anchors ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(0.0, OmsiRoadPieceSide.Right, 135.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Right, 45.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 90.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 135.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 135.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 90.0)]
        public void AnchorsLieAtTheirStationsAndPlacesAcrossOnStraightAndCurvedMainRoads(double radius, OmsiRoadPieceSide side, double angle)
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, side, angle), Spline(100, radius));
            var frame = FrameOf(model);
            var curve = model.Layout.Frame;
            var up = model.Layout.Corners.Single(corner => corner.Upstream).MainStation;
            var down = model.Layout.Corners.Single(corner => !corner.Upstream).MainStation;

            // Across the main road, as seen leaving the piece at its end (arm 1): the kerbs, the road builder's edge lines 0.2 m on the
            // carriageway and the lane boundary, on which the centre line lies (and so gives no place of its own).
            var expected = new[] { -3.25, -3.05, 0.0, 3.05, 3.25 };
            var kinds = new[] { "edge", "line", "lane", "line", "edge" };
            CollectionAssert.AreEqual(kinds, frame.Places(1).Select(place => place.Kind));
            CollectionAssert.AreEqual(expected, frame.Places(1).Select(place => Math.Round(place.Lateral, 3)));
            // Leaving at the start (arm 0) the same places turn round.
            CollectionAssert.AreEqual(expected, frame.Places(0).Select(place => Math.Round(place.Lateral, 3)));
            CollectionAssert.AreEqual(new[] { "edgeL0", "lineL0", "laneC0", "lineR0", "edgeR0" },
                Enumerable.Range(0, 5).Select(index => OmsiMarkingPlace.KeyOf(frame.Places(0), index)));

            foreach (var anchor in frame.ArmAnchors.Where(each => each.Arm < 2 && each.Row < 2))
            {
                curve.ToCurve(anchor.X, anchor.Y, out var s, out var t);
                var station = anchor.Arm == 0 ? anchor.Row == 0 ? 0.0 : up : anchor.Row == 0 ? 80.0 : down;
                Assert.AreEqual(station, s, Centimetre, anchor.Key + ": station");
                Assert.AreEqual(anchor.Arm == 0 ? -anchor.Lateral : anchor.Lateral, t, Centimetre, anchor.Key + ": t");
                Assert.AreEqual(expected[anchor.Index], anchor.Lateral, Centimetre, anchor.Key + ": place");
                // The anchors point into the piece along the main road's course there.
                var course = radius == 0.0 ? 0.0 : (s - 40.0) / radius * 180.0 / Math.PI;
                Assert.AreEqual(0.0, Math.IEEERemainder(anchor.InwardDegrees - course - (anchor.Arm == 0 ? 0.0 : 180.0), 360.0), 1e-6, anchor.Key);
            }
            Assert.AreEqual(10, frame.ArmAnchors.Count(each => each.Arm == 0 && each.Row < 2));
            Assert.AreEqual(10, frame.ArmAnchors.Count(each => each.Arm == 1 && each.Row < 2));
            Assert.IsFalse(frame.ArmAnchors.Any(each => each.Row == 2), "no cycle path crosses the mouth");

            // The side arm: across its carriageway, at its port and at the give-way row, which keeps clear of the main carriageway.
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var sideAnchors = frame.ArmAnchors.Where(each => each.Arm == 2).ToList();
            CollectionAssert.AreEqual(new[] { -2.75, 0.0, 2.75, -2.75, 0.0, 2.75 }, sideAnchors.Select(each => Math.Round(each.Lateral, 3)));
            var farthest = double.MinValue;
            foreach (var anchor in sideAnchors)
            {
                frame.LocateOn(2, anchor.X, anchor.Y, out var along, out var across);
                Assert.AreEqual(anchor.Lateral, across, 1e-9, anchor.Key);
                if (anchor.Row == 0)
                {
                    Assert.AreEqual(model.Layout.Arm.Length, along, Centimetre, anchor.Key + ": at the port");
                    continue;
                }
                curve.ToCurve(anchor.X, anchor.Y, out _, out var t);
                Assert.GreaterOrEqual(sigma * t, 3.25 - Centimetre, anchor.Key + " lies on the main carriageway");
                farthest = Math.Max(farthest, sigma * t);
            }
            // The row lies as near the main road as it can: right behind the broken edge line (0.25 m wide) on the profile's edge line at
            // 3.05 m, half a give-way line (0.5 m) beyond it (review of 5cd619e); on a bend up to a few centimetres further, so its
            // straight chord keeps off the edge line.
            var nearestRow = sideAnchors.Where(each => each.Row == 1).Min(each =>
            {
                curve.ToCurve(each.X, each.Y, out _, out var t);
                return sigma * t;
            });
            Assert.AreEqual(3.05 + 0.125 + 0.25, nearestRow, radius == 0.0 ? Centimetre : 0.06);
            Assert.GreaterOrEqual(nearestRow, 3.05 + 0.125 + 0.25 - 1e-6);
            var port = model.Connections[2];
            var portAnchor = sideAnchors.Single(each => each.Row == 0 && Math.Abs(each.Lateral) < 1e-9);
            Assert.AreEqual(port.X, portAnchor.X, Centimetre);
            Assert.AreEqual(port.Y, portAnchor.Y, Centimetre);
        }

        [Test]
        public void ACycleCrossingGivesTheMainArmsARowAtItsCornersAndMovesTheGiveWayRowBehindIt()
        {
            var model = Build(CycleStreet, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60), Spline(100));
            var frame = FrameOf(model);
            var crossing = model.Layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.Raised);
            var cycle = OmsiCrossSectionLayers.Classify(Sli(CycleStreet), MainPath).ByIndex(crossing.LayerIndex);

            // Two corners of the band on each main arm, at its inner and outer edge, on the ring of its shape.
            foreach (var arm in new[] { 0, 1 })
            {
                var row = frame.ArmAnchors.Where(each => each.Arm == arm && each.Row == 2).ToList();
                Assert.AreEqual(2, row.Count, "arm " + arm);
                CollectionAssert.AreEqual(arm == 0 ? new[] { -cycle.Right, -cycle.Left } : new[] { cycle.Left, cycle.Right },
                    row.Select(each => Math.Round(each.Lateral, 6)));
                foreach (var anchor in row)
                    Assert.IsTrue(crossing.Points.Any(point =>
                    {
                        model.Layout.Frame.ToLocal(point.S, point.T, out var x, out var y);
                        return Math.Abs(x - anchor.X) < 1e-6 && Math.Abs(y - anchor.Y) < 1e-6;
                    }), anchor.Key + " is a corner of the band");
            }
            // Arm 0's corners lie before the mouth, arm 1's after it.
            Assert.IsTrue(frame.ArmAnchors.Where(each => each.Row == 2).All(each =>
            {
                frame.LocateOn(each.Arm, each.X, each.Y, out var along, out _);
                return along > 0.0;
            }));
            // The give-way row keeps the clearance behind the band's outer edge.
            var stop = frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1).Min(each =>
            {
                model.Layout.Frame.ToCurve(each.X, each.Y, out _, out var t);
                return t;
            });
            Assert.AreEqual(cycle.Right + OmsiRoadPieceMarkingFrame.CycleCrossingClearance, stop, Centimetre);

            // A point snapped onto a corner of the band takes it by its key and keeps its metres: the corner is no place across the arm.
            var corner = frame.ArmAnchors.First(each => each.Row == 2);
            var snap = OmsiJunctionMarkings.Snap(frame, null, corner.X + 0.05, corner.Y, false, 0.3);
            Assert.AreEqual("anchor", snap.SnappedTo);
            Assert.AreEqual(corner.Key, snap.AnchorKey);
            Assert.IsNull(snap.SnapPlace);
            var point = new OmsiMarkingPoint { Key = "p0", Arm = snap.Arm, Along = snap.Along, Across = snap.Across, SnapPlace = snap.SnapPlace };
            var placed = OmsiJunctionMarkings.PointAnchors(frame, new[] { point }).Single();
            Assert.AreEqual(corner.X, placed.X, 0.001);
            Assert.AreEqual(corner.Y, placed.Y, 0.001);
        }

        // ---- Lines ----

        [TestCase(150.0, OmsiRoadPieceSide.Right)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right)]
        [TestCase(150.0, OmsiRoadPieceSide.Left)]
        public void ALineFromArmZeroToArmOneKeepsItsDistanceFromTheEdgeRoundABend(double radius, OmsiRoadPieceSide side)
        {
            var definition = Piece(0, 80, 40, side, 90);
            var model = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
            var frame = FrameOf(model);
            var curve = model.Layout.Frame;
            // The edge line on the far side, and the edge across the mouth, both from the piece's start to its end.
            foreach (var t in new[] { side == OmsiRoadPieceSide.Right ? -3.05 : 3.05, side == OmsiRoadPieceSide.Right ? 3.25 : -3.25 })
            {
                var line = new OmsiMarkingLine { From = AnchorAt(frame, 0, 0, -t).Key, To = AnchorAt(frame, 1, 0, t).Key, Style = OmsiMarkingStyle.EdgeLine };
                var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, line);
                Assert.Greater(path.Count, 100);
                foreach (var point in path)
                {
                    curve.ToCurve(point[0], point[1], out _, out var at);
                    Assert.AreEqual(t, at, Centimetre);
                }
                // Built in, the strips hug the line: every vertex lies within half the line's width of it.
                definition.Markings.Lines.Clear();
                definition.Markings.Lines.Add(line);
                var built = Build(LinedStreet, NarrowSide, definition, Spline(100, radius));
                var white = MarkingMesh(built);
                var half = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.EdgeLine).Width / 2.0;
                for (var index = 0; index < white.Positions.Count; index += 3)
                {
                    curve.ToCurve(white.Positions[index], white.Positions[index + 2], out _, out var at);
                    Assert.AreEqual(half, Math.Abs(at - t), Centimetre);
                }
            }
        }

        [Test]
        public void LinesBetweenTheSideArmAndTheMainRoadTakeTheUsualCurve()
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100, 150));
            var frame = FrameOf(model);
            var turn = new OmsiMarkingLine { From = AnchorAt(frame, 2, 1, 2.75).Key, To = AnchorAt(frame, 0, 1, -3.25).Key, Style = OmsiMarkingStyle.EdgeLine };

            Assert.IsNull(frame.Route(Anchor(frame, turn.From), Anchor(frame, turn.To)));
            var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, turn);
            Assert.Greater(path.Count, 8);
            Assert.AreEqual(Anchor(frame, turn.From).X, path[0][0], 1e-9);
            Assert.AreEqual(Anchor(frame, turn.To).Y, path[path.Count - 1][1], 1e-9);
        }

        // ---- Heights ----

        /// <summary>
        /// The heights of the piece's own surfaces at a point in plan, from every triangle over it; without lines, neither the markings'
        /// nor the road builder's line strips.
        /// </summary>
        private static List<double> SurfaceHeights(OmsiRoadPieceModel model, double x, double y)
        {
            var heights = new List<double>();
            if (!SurfaceCells(model).TryGetValue(CellKey((long)Math.Floor(x), (long)Math.Floor(y)), out var triangles))
                return heights;
            foreach (var t in triangles)
            {
                double ax = t[0], ay = t[1], bx = t[3], by = t[4], cx = t[6], cy = t[7];
                var determinant = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
                var first = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / determinant;
                var second = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / determinant;
                var third = 1.0 - first - second;
                if (first < -1e-9 || second < -1e-9 || third < -1e-9)
                    continue;
                heights.Add(first * t[2] + second * t[5] + third * t[8]);
            }
            return heights;
        }

        private static long CellKey(long x, long y) => x * 2000003L + y;

        /// <summary>The model whose surfaces <see cref="cells"/> hold; its meshes are read once, so a test changes none after reading.</summary>
        private static OmsiRoadPieceModel indexed;

        private static Dictionary<long, List<double[]>> cells;

        /// <summary>
        /// The flat triangles of the piece's own surfaces (x, y, height of each corner), by cells of a metre in plan; without lines,
        /// neither the markings' nor the road builder's line strips.
        /// </summary>
        private static Dictionary<long, List<double[]>> SurfaceCells(OmsiRoadPieceModel model)
        {
            if (ReferenceEquals(model, indexed))
                return cells;
            var found = new Dictionary<long, List<double[]>>();
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Texture.StartsWith("MapWorks_marking", StringComparison.OrdinalIgnoreCase))
                    continue;
                var p = mesh.Positions;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    int a = mesh.Triangles[index], b = mesh.Triangles[index + 1], c = mesh.Triangles[index + 2];
                    var t = new[] { p[a * 3], p[a * 3 + 2], p[a * 3 + 1], p[b * 3], p[b * 3 + 2], p[b * 3 + 1], p[c * 3], p[c * 3 + 2], p[c * 3 + 1] };
                    if (Math.Abs((t[4] - t[7]) * (t[0] - t[6]) + (t[6] - t[3]) * (t[1] - t[7])) < 1e-9)
                        continue;
                    // A centimetre more on each side, so a point on a cell's border finds the triangles of both.
                    var lowX = (long)Math.Floor(Math.Min(t[0], Math.Min(t[3], t[6])) - Centimetre);
                    var highX = (long)Math.Floor(Math.Max(t[0], Math.Max(t[3], t[6])) + Centimetre);
                    var lowY = (long)Math.Floor(Math.Min(t[1], Math.Min(t[4], t[7])) - Centimetre);
                    var highY = (long)Math.Floor(Math.Max(t[1], Math.Max(t[4], t[7])) + Centimetre);
                    for (var cellX = lowX; cellX <= highX; cellX++)
                        for (var cellY = lowY; cellY <= highY; cellY++)
                        {
                            if (!found.TryGetValue(CellKey(cellX, cellY), out var list))
                                found[CellKey(cellX, cellY)] = list = new List<double[]>();
                            list.Add(t);
                        }
                }
            }
            indexed = model;
            cells = found;
            return found;
        }

        /// <summary>
        /// The height of the surface built under a point that a marking at <paramref name="height"/> lies on: of the surfaces there, the
        /// one its lift (<see cref="OmsiJunctionMarkings.Lift"/> or <see cref="OmsiJunctionMarkings.AreaLift"/>) fits best; on a seam
        /// of the surfaces, such as the foot of a kerb, a centimetre aside. Null where nothing is built under it.
        /// </summary>
        private static double? SurfaceUnder(OmsiRoadPieceModel model, double x, double y, double height, bool aside)
        {
            var under = SurfaceHeights(model, x, y);
            for (var turn = 0; aside && turn < 8 && under.Count == 0; turn++)
                under = SurfaceHeights(model, x + Centimetre * Math.Cos(turn * Math.PI / 4.0), y + Centimetre * Math.Sin(turn * Math.PI / 4.0));
            if (under.Count == 0)
                return null;
            return under.OrderBy(each => Math.Min(Math.Abs(height - each - OmsiJunctionMarkings.Lift), Math.Abs(height - each - OmsiJunctionMarkings.AreaLift))).First();
        }

        private static bool Lifted(double lift)
        {
            return Math.Abs(lift - OmsiJunctionMarkings.Lift) <= 0.005 || Math.Abs(lift - OmsiJunctionMarkings.AreaLift) <= 0.005;
        }

        /// <summary>
        /// Every vertex of the markings lies its lift above the surface built under it, to 5 mm; so does the middle of every marking
        /// triangle, so no strip sinks between its points where the surface bends. Over a step of the surface, such as a lowered kerb,
        /// which no flat triangle can follow, the middle only has to stay above it. Returns how many vertices were checked.
        /// </summary>
        private static int AssertOnTheSurface(OmsiRoadPieceModel model, string what)
        {
            var checkedVertices = 0;
            foreach (var mesh in model.Meshes.Where(each => model.Generated.Files.Keys.Any(key => key.EndsWith("\\" + each.Texture, StringComparison.OrdinalIgnoreCase))))
            {
                var p = mesh.Positions;
                var surface = new double?[p.Count / 3];
                for (var index = 0; index < p.Count; index += 3)
                {
                    var where = what + ": vertex " + index / 3 + " at " + p[index].ToString("0.000") + ", " + p[index + 2].ToString("0.000");
                    surface[index / 3] = SurfaceUnder(model, p[index], p[index + 2], p[index + 1], true);
                    Assert.IsTrue(surface[index / 3].HasValue, where + ": nothing built under it");
                    var lift = p[index + 1] - surface[index / 3].Value;
                    Assert.IsTrue(Lifted(lift), where + " lies " + lift.ToString("0.0000") + " m above the surface");
                    checkedVertices++;
                }
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    int a = mesh.Triangles[index], b = mesh.Triangles[index + 1], c = mesh.Triangles[index + 2];
                    double x = (p[a * 3] + p[b * 3] + p[c * 3]) / 3.0, y = (p[a * 3 + 2] + p[b * 3 + 2] + p[c * 3 + 2]) / 3.0;
                    var height = (p[a * 3 + 1] + p[b * 3 + 1] + p[c * 3 + 1]) / 3.0;
                    var under = SurfaceUnder(model, x, y, height, true);
                    Assert.IsTrue(under.HasValue, what + ": nothing built under triangle " + index / 3);
                    var where = what + ": triangle " + index / 3 + " at " + x.ToString("0.000") + ", " + y.ToString("0.000");
                    var step = Math.Abs(under.Value - (surface[a].Value + surface[b].Value + surface[c].Value) / 3.0) > Centimetre ||
                               CrossesStep(model, p, a, b, surface[a].Value) || CrossesStep(model, p, b, c, surface[b].Value) ||
                               CrossesStep(model, p, c, a, surface[c].Value);
                    var lift = height - under.Value;
                    Assert.IsTrue(step ? lift > 0.0 : Lifted(lift), where + " lies " + lift.ToString("0.0000") + " m above the surface");
                }
            }
            return checkedVertices;
        }

        /// <summary>
        /// True where the surface under the straight way from vertex <paramref name="a"/> to <paramref name="b"/> jumps by more than a
        /// centimetre within a centimetre, as at a kerb's face: followed from <paramref name="from"/>, the height under a's place.
        /// </summary>
        private static bool CrossesStep(OmsiRoadPieceModel model, List<double> p, int a, int b, double from)
        {
            double ax = p[a * 3], ay = p[a * 3 + 2], bx = p[b * 3], by = p[b * 3 + 2];
            var count = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) / Centimetre));
            var previous = from;
            for (var step = 1; step <= count; step++)
            {
                var share = (double)step / count;
                var heights = SurfaceHeights(model, ax + (bx - ax) * share, ay + (by - ay) * share);
                if (heights.Count == 0)
                    continue;
                var next = heights.OrderBy(height => Math.Abs(height - previous)).First();
                if (Math.Abs(next - previous) > Centimetre)
                    return true;
                previous = next;
            }
            return false;
        }

        /// <summary>Lines along and across the piece, from the side arm into the main road, between free points and an area, all on the carriageway.</summary>
        private static void AddMarkings(OmsiMarkingSet set, IOmsiMarkingFrame frame, double sigma)
        {
            set.Lines.Clear();
            set.Areas.Clear();
            set.Points.Clear();
            // The edge line on the far side, the lane boundary, the give-way line and a curve from the side road into the main road.
            set.Lines.Add(new OmsiMarkingLine { From = AnchorAt(frame, 0, 0, sigma * 3.05).Key, To = AnchorAt(frame, 1, 0, -sigma * 3.05).Key, Style = OmsiMarkingStyle.EdgeLine });
            set.Lines.Add(new OmsiMarkingLine { From = AnchorAt(frame, 0, 0, 0.0).Key, To = AnchorAt(frame, 1, 0, 0.0).Key, Style = OmsiMarkingStyle.LaneBoundary });
            var stop = frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1).OrderBy(each => each.Lateral).ToList();
            set.Lines.Add(new OmsiMarkingLine { From = stop[0].Key, To = stop[stop.Count - 1].Key, Style = OmsiMarkingStyle.GiveWayLine, Curvature = 0.0 });
            set.Lines.Add(new OmsiMarkingLine { From = stop[stop.Count - 1].Key, To = AnchorAt(frame, 0, 1, -sigma * 3.05).Key, Style = OmsiMarkingStyle.LaneLine });
            // Free points across the main road and along the side arm, with a straight line between them.
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = -6.0, Across = -sigma * 2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 1, Along = 9.0, Across = sigma * 2.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 2, Along = 4.0, Across = 0.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneBoundary });
            set.Lines.Add(new OmsiMarkingLine { From = "p1", To = "p2", Style = OmsiMarkingStyle.LaneLine });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { AnchorAt(frame, 1, 1, -sigma * 3.05).Key, AnchorAt(frame, 1, 1, 0.0).Key, "p0" });
            set.Areas.Add(area);
        }

        [TestCase(0.0, OmsiRoadPieceSide.Right)]
        [TestCase(150.0, OmsiRoadPieceSide.Left)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right)]
        public void MarkingsLieTwoCentimetresAboveASlopedAndCantedSurface(double radius, OmsiRoadPieceSide side)
        {
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            var definition = Piece(0, 80, 40, side, 90);
            var spline = Spline(100, radius, 5, 5, 2.5, 2.5);
            AddMarkings(definition.Markings, FrameOf(Build(LinedStreet, NarrowSide, Piece(0, 80, 40, side, 90), spline)), sigma);

            var model = Build(LinedStreet, NarrowSide, definition, spline);

            Assert.Greater(AssertOnTheSurface(model, "sloped"), 500);
            // The surface does rise: 5 % along the piece.
            var frame = FrameOf(model);
            Assert.AreEqual(80.0 * 0.05, Anchor(frame, "1.0.2").Height - Anchor(frame, "0.0.2").Height, 0.05);
        }

        [Test]
        public void MarkingsLieOnASidewalkCrossingAndOnAGradientThatChanges()
        {
            // A Gehwegüberfahrt (ADR 106, M1.9) in a bend whose gradient changes from 1 % to 6 %: lines run over the lowered kerb.
            var definition = Piece(20, 80, 40, OmsiRoadPieceSide.Right, 90);
            Across(definition, VergeStreet, OmsiLayerKind.Sidewalk);
            var spline = Spline(120, -150, 1, 6, 0, 0, 3.25);
            var plain = Build(VergeStreet, SharedSurface, definition, spline);
            Assert.IsNotNull(plain.Layout.Crossing, "the sidewalk crosses the mouth");
            var frame = FrameOf(plain);
            var set = definition.Markings;
            // Along the side arm from the port over the crossing to the main carriageway: in the middle from anchor to anchor, and
            // 2 m either side between free points.
            set.Lines.Add(new OmsiMarkingLine { From = AnchorAt(frame, 2, 0, 0.0).Key, To = AnchorAt(frame, 2, 1, 0.0).Key, Style = OmsiMarkingStyle.LaneBoundary });
            var length = plain.Layout.Arm.Length;
            set.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 2, Along = length - 0.1, Across = -2.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p3", Arm = 2, Along = 1.0, Across = -2.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p4", Arm = 2, Along = length - 0.1, Across = 2.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p5", Arm = 2, Along = 1.0, Across = 2.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p2", To = "p3", Style = OmsiMarkingStyle.LaneBoundary });
            set.Lines.Add(new OmsiMarkingLine { From = "p4", To = "p5", Style = OmsiMarkingStyle.LaneBoundary });
            // A point on the crossing and one far out on the main road, joined straight across the changing gradient.
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 2, Along = 0.5, Across = 1.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = 15.0, Across = 2.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneLine });

            var model = Build(VergeStreet, SharedSurface, definition, spline);

            Assert.Greater(AssertOnTheSurface(model, "crossing"), 200);
            // The straight line from the point is cut into stretches of at most half a metre, each point on the surface.
            var markingFrame = FrameOf(model);
            var anchors = OmsiJunctionMarkings.AllAnchors(markingFrame, set);
            var path = OmsiJunctionMarkings.Path(markingFrame, anchors, set.Lines.Last());
            Assert.Greater(path.Count, 2);
            for (var index = 1; index < path.Count; index++)
                Assert.LessOrEqual(Math.Sqrt(Math.Pow(path[index][0] - path[index - 1][0], 2) + Math.Pow(path[index][1] - path[index - 1][1], 2)),
                    OmsiJunctionMarkings.SurfaceStep + 1e-9);
            foreach (var point in path)
                Assert.AreEqual(markingFrame.SurfaceHeight(point[0], point[1]).Value, point[2], 1e-9);
        }

        /// <summary>
        /// The middle of every edge of the markings lies its lift above the surface built under it, to 5 mm, so no area or arrow sinks
        /// between its points where the surface bends; over a step of the surface, such as a lowered kerb, it only has to stay above it.
        /// Returns how many edges were checked.
        /// </summary>
        private static int AssertEdgesOnTheSurface(OmsiRoadPieceModel model, string what)
        {
            var checkedEdges = 0;
            foreach (var mesh in model.Meshes.Where(each => model.Generated.Files.Keys.Any(key => key.EndsWith("\\" + each.Texture, StringComparison.OrdinalIgnoreCase))))
            {
                var p = mesh.Positions;
                var surface = new double?[p.Count / 3];
                for (var index = 0; index < p.Count; index += 3)
                    surface[index / 3] = SurfaceUnder(model, p[index], p[index + 2], p[index + 1], true);
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        int a = mesh.Triangles[index + corner], b = mesh.Triangles[index + (corner + 1) % 3];
                        double x = (p[a * 3] + p[b * 3]) / 2.0, y = (p[a * 3 + 2] + p[b * 3 + 2]) / 2.0, height = (p[a * 3 + 1] + p[b * 3 + 1]) / 2.0;
                        var under = SurfaceUnder(model, x, y, height, true);
                        var where = what + ": the middle of edge " + a + "-" + b + " at " + x.ToString("0.000") + ", " + y.ToString("0.000");
                        Assert.IsTrue(under.HasValue && surface[a].HasValue && surface[b].HasValue, where + ": nothing built under it");
                        var step = CrossesStep(model, p, a, b, surface[a].Value);
                        var lift = height - under.Value;
                        Assert.IsTrue(step ? lift > -1e-6 : Lifted(lift), where + " lies " + lift.ToString("0.0000") + " m above the surface");
                        checkedEdges++;
                    }
            }
            return checkedEdges;
        }

        /// <summary>
        /// The street with edge lines and its carriageway crowned: 18 cm high in the middle, 10 cm at the kerbs; the dashed line in the
        /// middle 2 cm above the crown, as the road builder lays its lines above the asphalt.
        /// </summary>
        private static byte[] CrownedStreet()
        {
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(LinedStreet)).Sli;
            foreach (var change in new[]
                     {
                         "[profilepnt]\r\n0.000\r\n0.100", "[profilepnt]\r\n0.000\r\n0.180", "[profilepnt]\r\n-0.060\r\n0.120", "[profilepnt]\r\n-0.060\r\n0.198",
                         "[profilepnt]\r\n0.060\r\n0.120", "[profilepnt]\r\n0.060\r\n0.198"
                     }.Select((text, index) => new { text, index }).GroupBy(each => each.index / 2).Select(pair => pair.Select(each => each.text).ToArray()))
            {
                Assert.IsTrue(text.Contains(change[0]), "the street holds no \"" + change[0] + "\"");
                text = text.Replace(change[0], change[1]);
            }
            return OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252);
        }

        private static OmsiRoadPieceModel Build(byte[] main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, main, Sli(side), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        /// <summary>A free point of the side arm where the main road's curve coordinates (s, t) lie.</summary>
        private static OmsiMarkingPoint SidePoint(OmsiRoadPieceModel model, IOmsiMarkingFrame frame, string key, double s, double t)
        {
            model.Layout.Frame.ToLocal(s, t, out var x, out var y);
            Assert.IsTrue(frame.LocateOn(2, x, y, out var along, out var across));
            return new OmsiMarkingPoint { Key = key, Arm = 2, Along = along, Across = across };
        }

        [Test]
        public void AreasAndArrowsFollowTheSurfaceOverALoweredKerbAndARamp()
        {
            // A Sperrfläche and an arrow over the Gehwegüberfahrt of a bend: from the mouth's carriageway over the lowered kerb, along
            // the crossing's ramp and down beyond it, where the surface bends between the corners of their triangles.
            var definition = Piece(20, 80, 40, OmsiRoadPieceSide.Right, 90);
            Across(definition, VergeStreet, OmsiLayerKind.Sidewalk);
            var spline = Spline(120, -150, 1, 6, 0, 0, 3.25);
            var plain = Build(VergeStreet, SharedSurface, definition, spline);
            var crossing = plain.Layout.Crossing;
            Assert.IsNotNull(crossing, "the sidewalk crosses the mouth");
            var frame = FrameOf(plain);
            var station = plain.Layout.Frame.MouthStation;
            var set = definition.Markings;
            set.Points.Add(SidePoint(plain, frame, "p10", station - 1.5, crossing.InnerT - 1.0));
            set.Points.Add(SidePoint(plain, frame, "p11", station + 1.5, crossing.InnerT - 1.0));
            set.Points.Add(SidePoint(plain, frame, "p12", station + 1.5, crossing.OuterT + 1.5));
            set.Points.Add(SidePoint(plain, frame, "p13", station - 1.5, crossing.OuterT + 1.5));
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "p10", "p11", "p12", "p13" });
            set.Areas.Add(area);
            // The arrow lies between the give-way line's ends, moved back so it starts a metre before the lowered kerb.
            var stop = frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1).OrderBy(each => each.Lateral).ToList();
            plain.Layout.Frame.ToCurve((stop[0].X + stop[stop.Count - 1].X) / 2.0, (stop[0].Y + stop[stop.Count - 1].Y) / 2.0, out _, out var stopT);
            set.Arrows.Add(new OmsiMarkingArrow { From = stop[0].Key, To = stop[stop.Count - 1].Key, Distance = crossing.InnerT - 1.0 - stopT, Outward = true });

            var model = Build(VergeStreet, SharedSurface, definition, spline);

            Assert.Greater(AssertOnTheSurface(model, "crossing"), 100);
            Assert.Greater(AssertEdgesOnTheSurface(model, "crossing"), 300);
        }

        [TestCase(0.0)]
        [TestCase(150.0)]
        public void AreasAndArrowsFollowACrownedCarriagewayWithChangingCant(double radius)
        {
            // A Sperrfläche and an arrow across both lanes of a carriageway crowned in its middle, its cant changing along the piece.
            var main = CrownedStreet();
            var spline = Spline(100, radius, 1, 6, 2.5, -2.5);
            var definition = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var frame = FrameOf(Build(main, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), spline));
            var set = definition.Markings;
            set.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 1, Along = 8.0, Across = -2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 1, Along = 8.0, Across = 2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p12", Arm = 1, Along = 16.0, Across = 2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p13", Arm = 1, Along = 16.0, Across = -2.5 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.YellowHatched };
            area.Corners.AddRange(new[] { "p10", "p11", "p12", "p13" });
            set.Areas.Add(area);
            // The arrow between the lanes' outer edges at the piece's end, moved back to lie 20 to 25 m along arm 1, beside the area.
            var left = AnchorAt(frame, 1, 0, -3.05);
            var right = AnchorAt(frame, 1, 0, 3.05);
            Assert.IsTrue(frame.LocateOn(1, (left.X + right.X) / 2.0, (left.Y + right.Y) / 2.0, out var anchorsAlong, out _));
            set.Arrows.Add(new OmsiMarkingArrow { From = left.Key, To = right.Key, Distance = 20.0 - anchorsAlong, Outward = true });

            var model = Build(main, NarrowSide, definition, spline);

            // The crown is built: 8 cm between the middle and the edge of the carriageway, as the markings lie.
            var markingFrame = FrameOf(model);
            var curve = model.Layout.Frame;
            curve.ToLocal(curve.MouthStation + 12.0, 0.0, out var middleX, out var middleY);
            curve.ToLocal(curve.MouthStation + 12.0, 3.2, out var edgeX, out var edgeY);
            Assert.AreEqual(0.08, markingFrame.SurfaceHeight(middleX, middleY).Value - markingFrame.SurfaceHeight(edgeX, edgeY).Value, 0.02);
            Assert.Greater(AssertOnTheSurface(model, "crowned"), 100);
            Assert.Greater(AssertEdgesOnTheSurface(model, "crowned"), 300);
        }

        /// <summary>The street with its asphalt in a texture that cuts with its alpha, as some carriageways do.</summary>
        private static byte[] AlphaStreet()
        {
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(LinedStreet)).Sli;
            var asphalt = "[texture]\r\n" + System.IO.Path.GetFileName(OmsiRoadTypeWriter.AsphaltTexture) + "\r\n\r\n";
            Assert.IsTrue(text.Contains(asphalt), "the street names its asphalt");
            return OmsiTextFile.Encode(text.Replace(asphalt, asphalt + "[matl_alpha]\r\n1\r\n\r\n"), OmsiTextEncoding.Windows1252);
        }

        [Test]
        public void MarkingsLieOnACarriagewayWhoseTextureUsesAlphaAndOnTheSurfaceAsBuilt()
        {
            var main = AlphaStreet();
            var spline = Spline(100, 150, 2, 2, 2.5, 2.5);
            var model = Build(main, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), spline);
            var road = model.Meshes.Where(mesh => mesh.UsesAlpha && mesh.Texture.IndexOf("MapWorks_marking", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            Assert.IsNotEmpty(road, "the carriageway is drawn with alpha");
            var curve = model.Layout.Frame;
            curve.ToLocal(curve.MouthStation + 20.37, -1.63, out var x, out var y);
            var built = SurfaceHeights(model, x, y);
            Assert.AreEqual(1, built.Count, "one surface under the lane");
            Assert.AreEqual(built[0], FrameOf(model).SurfaceHeight(x, y).Value, 1e-9, "the marking lies on the carriageway with alpha");

            // Raised by 2.7 cm, beyond the reach a surface built as laid out has, but below a kerb's top: still the surface as built.
            void Raise(double by)
            {
                foreach (var mesh in road)
                    for (var index = 1; index < mesh.Positions.Count; index += 3)
                        mesh.Positions[index] += by;
            }
            Raise(0.027);
            var frame = FrameOf(model);
            frame.ForgetComputedHeights();
            Assert.AreEqual(built[0] + 0.027, frame.SurfaceHeight(x, y).Value, 1e-9);
            Assert.AreEqual(0, frame.ComputedHeightPlaces);
            // Raised to a kerb's top: that is no carriageway; the computed height, counted as such.
            Raise(OmsiRoadPieceMarkingFrame.KerbTop - 0.027 + 0.01);
            frame = FrameOf(model);
            frame.ForgetComputedHeights();
            Assert.AreEqual(built[0], frame.SurfaceHeight(x, y).Value, 0.002);
            Assert.AreEqual(1, frame.ComputedHeightPlaces);
            Raise(-OmsiRoadPieceMarkingFrame.KerbTop - 0.01);

            // Markings built into that piece lie on its alpha carriageway, and every place of them inside the carriageway is on it.
            var definition = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            definition.Markings.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 1, Along = 8.0, Across = -2.5 });
            definition.Markings.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 1, Along = 8.0, Across = 2.5 });
            definition.Markings.Points.Add(new OmsiMarkingPoint { Key = "p12", Arm = 1, Along = 16.0, Across = 0.0 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "p10", "p11", "p12" });
            definition.Markings.Areas.Add(area);
            definition.Markings.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p12", Style = OmsiMarkingStyle.LaneBoundary });
            var marked = Build(main, NarrowSide, definition, spline);
            Assert.Greater(AssertOnTheSurface(marked, "alpha"), 50);
            CollectionAssert.IsEmpty(marked.MarkingFindings);
        }

        [Test]
        public void TheFrameOfAPieceWithoutAMouthOrSideProfileIsNull()
        {
            var model = Build(Street, NarrowSide, Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            Assert.IsNotNull(OmsiRoadPieceMarkingFrame.Of(model));
            var mouth = model.Mouth;
            model.Mouth = null;
            Assert.IsNull(OmsiRoadPieceMarkingFrame.Of(model));
            model.Mouth = mouth;
            model.SideShown = null;
            Assert.IsNull(OmsiRoadPieceMarkingFrame.Of(model));
            Assert.IsNull(OmsiRoadPieceMarkingFrame.Of(null));
        }

        // ---- Storing ----

        private static string Sha256(string text)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty)).Select(value => value.ToString("x2")));
        }

        /// <summary>One hash over everything a piece writes: model, .sco, textures to copy, their names and the files it writes itself.</summary>
        private static string Hash(OmsiGeneratedObject generated)
        {
            var all = new StringBuilder();
            all.Append(Sha256(generated.Model)).Append('|').Append(Sha256(generated.Sco)).Append('|').Append(string.Join(",", generated.Textures));
            foreach (var key in generated.TextureNames.Keys.OrderBy(key => key, StringComparer.Ordinal))
                all.Append('|').Append(key).Append('=').Append(generated.TextureNames[key]);
            foreach (var key in generated.Files.Keys.OrderBy(key => key, StringComparer.Ordinal))
                using (var sha = SHA256.Create())
                    all.Append('|').Append(key).Append('=').Append(string.Concat(sha.ComputeHash(generated.Files[key]).Select(value => value.ToString("x2"))));
            return Sha256(all.ToString());
        }

        private const string A1Main = "walk 2.5 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 2 | shoulder 1 row=\"Sceneryobjects\\Test\\Hedge_long.sco\"";

        [Test]
        public void PiecesWithoutMarkingsAreBuiltAsBeforeTheMarkingFrame()
        {
            // One hash over all files of each piece as revision 742d1e5 wrote them, before road pieces had markings. Except "crossing":
            // its mouth, in a bend, is now cut along the curve where the sidewalk crosses it, which closes the lens it left open there
            // (TheMouthMeetsTheLayersAcrossItAlongTheBend); 742d1e5 wrote 7d01f51d2077093bc3e025bf8eadd558990981185045135217c6b175da2a835c.
            // And except "a1right": the road builder's edge line on the mouth's side lies on the edge of the shoulder before the cycle path
            // and ended with it at the corners; it now runs across the mouth (BesideACyclePathTheEdgeLineRunsAcrossTheMouthUnlessItIsCut),
            // and it no longer lifts the shoulder's corner 2 cm to its own height there (4 vertices of the asphalt, only their height).
            // Only those two meshes changed; 742d1e5 wrote 38dd28f41440f5ffff9007b21924fbd8e0ce768db954b2f63b9b034c09e24ebc.
            // And except "a2": its downstream corner is a taper (35°), where the sidewalk's outer edge now leaves the main road mitred and
            // all its bands begin there, at the spline's cut, with the spline's v (RoundATaperAWideSidewalksOuterEdgeLeavesTheMainRoadMitred,
            // RoundATaperTheBandsHaveTheSplinesVWhereItIsCut); before, they began 0.166 m before the cut with a warning. Only the sidewalk's
            // mesh changed, with as many vertices and triangles; 742d1e5 wrote ec9c671bac7f976d068a71a06cba799ac0877846614b9436c122b5ba4af0d988.
            // And since the auto flare stops at 15 m (owner, 19.12.2026), a2's taper beside its 7-m side carriageway widens over 15 m
            // instead of 21 m, kinking off by atan(3.5 / 15) = 13.1° instead of 9.5° (TheAutoTaperFlareIsThreeSideWidthsAtMostFifteenMetres);
            // the mitred sidewalk alone wrote 1bbf8ac9f7c6f4ab598a2e1166167ec2c85dcaafd8dd4ae464f17b58a66194f1.
            var expected = new Dictionary<string, string>
            {
                ["a1right"] = "8ce4ff27e5aa46a37205e729a9f70fa66207703c0f970c417e8e179b8bf0301c",
                ["a1left"] = "8778e85f446eed1f07c7106afc85698673ce6b84b57a8a0904bb13ec2217451c",
                ["a2"] = "87cc21c5c3d841a07054fa04248dd08510a0dbb1abeee98ab0f94724a17432f6",
                ["a3left"] = "0f41225be2f4b8b66c5b0e074751ed77db175f344b690d7531bbecfee99c48fa",
                ["crossing"] = "131908e456f30cab12ae25726e55a3e7363987a28be7dc8e20b620c76282ea07",
                ["curve135"] = "707fcfa8d5211e6fa74c4b87b00cac97d9cb97c5faa908e0aae2c8493754a107"
            };
            var made = new Dictionary<string, OmsiRoadPieceModel>
            {
                ["a1right"] = Build(A1Main, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60), Spline(100, chain: 37.3)),
                ["a1left"] = Build(A1Main, NarrowSide, Piece(10, 90, 40, OmsiRoadPieceSide.Left, 60), Spline(100, chain: 37.3)),
                ["a2"] = Build(Street, WideSide, Piece(0, 160, 60, OmsiRoadPieceSide.Right, 35), Spline(200, chain: 12.75))
            };
            var a3 = Piece(20, 80, 30, OmsiRoadPieceSide.Left, 80);
            Across(a3, Street, OmsiLayerKind.Sidewalk);
            made["a3left"] = Build(Street, SharedSurface, a3, Spline(120, 150, 3, 5, 2.5, 1.5, 5.5));
            var crossing = Piece(20, 80, 40, OmsiRoadPieceSide.Right, 90);
            Across(crossing, VergeStreet, OmsiLayerKind.Sidewalk);
            made["crossing"] = Build(VergeStreet, SharedSurface, crossing, Spline(120, -150, 2, 2, 0, 0, 3.25));
            made["curve135"] = Build(Street, NarrowSide, Piece(0, 70, 35, OmsiRoadPieceSide.Left, 135), Spline(90, 150, 5, 5, 2.5, 2.5));

            foreach (var each in made)
            {
                Assert.IsTrue(each.Value.Definition.Markings.IsEmpty, each.Key);
                StringAssert.DoesNotContain("MapWorks piece marking", each.Value.Generated.Sco, each.Key);
                Assert.AreEqual(expected[each.Key], Hash(each.Value.Generated), each.Key);
            }
        }

        /// <summary>The lines a road piece of MapWorks M1 wrote, with markings lines it did not know after its path keys.</summary>
        private const string M1Lines =
            "MapWorks road piece: 1\r\n" +
            "MapWorks piece main: profile=\"Splines\\Test\\Main.sli\" s0=0 s1=80 mirrored=0 radius=0 h0=0 h1=0 g0=0 g1=0 c0=0 c1=0 skew0=0 skew1=0 chain=0\r\n" +
            "MapWorks piece mouth 0: at=40 side=right angle=90 profile=\"Splines\\Test\\Side.sli\" mirrored=0 length=auto\r\n" +
            "MapWorks piece corner 0.up: radius=8 flare=0 kind=kerb\r\n" +
            "MapWorks piece corner 0.down: radius=8 flare=0 kind=kerb\r\n" +
            "MapWorks path keys: 0.0.1.0 0.0.1.1\r\n" +
            "MapWorks piece markings: 0.0.1-1.0.3 edge 0; 2.1.0-2.1.2 giveway 0; p0-p1 boundary 0\r\n" +
            "MapWorks piece marking areas: hatched 45 1.1.0,1.1.2,p0\r\n" +
            "MapWorks piece marking arrows: 1.1.2~1.1.3 straight 1\r\n" +
            "MapWorks piece marking points: p0 1 -6 -2.5; p1 2 4 0 @laneC0\r\n" +
            "MapWorks piece of the future: kept\r\n";

        [Test]
        public void MarkingLinesAnEarlierVersionKeptAsUnknownLinesAreReadAndWrittenBackAsTheyWere()
        {
            var definition = OmsiRoadPieceDefinition.Parse("Made by OMSI MapWorks: a road piece.\r\n" + M1Lines + "\r\n[mesh]\r\nmodel.x\r\n");

            Assert.AreEqual(3, definition.Markings.Lines.Count);
            Assert.AreEqual(OmsiMarkingStyle.GiveWayLine, definition.Markings.Lines[1].Style);
            Assert.AreEqual("p0", definition.Markings.Lines[2].From);
            Assert.AreEqual(3, definition.Markings.Areas.Single().Corners.Count);
            Assert.AreEqual(OmsiMarkingArrowKind.Straight, definition.Markings.Arrows.Single().Kind);
            Assert.AreEqual(2, definition.Markings.Points.Count);
            Assert.AreEqual("laneC0", definition.Markings.Points[1].SnapPlace);
            CollectionAssert.AreEqual(new[] { "MapWorks piece of the future: kept" }, definition.UnknownLines);
            Assert.AreEqual(M1Lines, definition.Write());
            // A copy keeps them, and the star junction's prefixes see none of them.
            Assert.AreEqual(M1Lines, OmsiRoadPieceEditing.Copy(definition).Write());
            Assert.IsTrue(OmsiMarkingSet.Read(M1Lines, OmsiMarkingPrefixes.Junction).IsEmpty);
        }

        [Test]
        public void TheEdgeLineChoiceIsKeptOnTheMouthLineOnlyWhenItCuts()
        {
            var definition = OmsiRoadPieceDefinition.Parse(M1Lines);
            Assert.IsNull(definition.Mouths[0].CutsEdgeLine, "a choice never made is no token");
            StringAssert.DoesNotContain("edgeline", definition.Write());
            definition.Mouths[0].CutsEdgeLine = true;
            var cut = definition.Write();
            StringAssert.Contains("length=auto edgeline=cut\r\n", cut);
            Assert.IsTrue(OmsiRoadPieceDefinition.Parse(cut).Mouths[0].CutsEdgeLine);
            Assert.AreEqual(false, OmsiRoadPieceDefinition.Parse(cut.Replace("edgeline=cut", "edgeline=keep")).Mouths[0].CutsEdgeLine);
            // Kept on purpose is written, so it can be told from never chosen.
            definition.Mouths[0].CutsEdgeLine = false;
            var kept = definition.Write();
            StringAssert.Contains("length=auto edgeline=keep\r\n", kept);
            Assert.AreEqual(false, OmsiRoadPieceDefinition.Parse(kept).Mouths[0].CutsEdgeLine);
            Assert.AreEqual(kept, OmsiRoadPieceDefinition.Parse(kept).Write());
            Assert.Throws<FormatException>(() => OmsiRoadPieceDefinition.Parse(cut.Replace("edgeline=cut", "edgeline=half")));
        }

        // ---- Remaking ----

        private sealed class Installation
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            public int Reads;

            public byte[] Read(string path)
            {
                Reads++;
                return Files.TryGetValue(path, out var bytes) ? bytes : null;
            }
        }

        /// <summary>A piece as placed: built, then read back from its .sco as the editor reads it.</summary>
        private static OmsiRoadPieceDefinition Placed(Installation installation, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, installation.Files[MainPath], installation.Files[SidePath], spline, null, "Test piece", null,
                installation.Read);
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            var stored = OmsiRoadPieceEditing.Read(OmsiTextFile.Encode(model.Generated.Sco, OmsiTextEncoding.Windows1252));
            Assert.IsNotNull(stored);
            return stored;
        }

        private static Installation Install(string main, string side)
        {
            var installation = new Installation();
            installation.Files[MainPath] = Sli(main);
            installation.Files[SidePath] = Sli(side);
            return installation;
        }

        [Test]
        public void PlanningMarkingsBuildsOnceAndKeepsThePortAndThePathKeys()
        {
            var installation = Install(LinedStreet, WideSide);
            var stored = Placed(installation, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70), Spline(100, 150, 2, 2));
            var asStored = OmsiRoadPieceEditing.MarkingModel(stored, installation.Read);
            var frame = FrameOf(asStored);
            var markings = new OmsiMarkingSet();
            AddMarkings(markings, frame, 1.0);

            installation.Reads = 0;
            OmsiRoadPieceEditing.MarkingModel(stored, installation.Read);
            var oneBuild = installation.Reads;
            installation.Reads = 0;
            var edit = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, installation.Read, "Test piece");

            Assert.IsNull(edit.Problem, edit.Problem);
            Assert.IsTrue(edit.CanApply);
            Assert.AreEqual(oneBuild, installation.Reads, "one build, as many reads as building the stored piece");
            Assert.IsNull(edit.Reference);
            // The port where the side road is joined and the path keys stay as they were.
            for (var index = 0; index < 3; index++)
            {
                Assert.AreEqual(asStored.Connections[index].X, edit.Model.Connections[index].X, 1e-9);
                Assert.AreEqual(asStored.Connections[index].Y, edit.Model.Connections[index].Y, 1e-9);
                Assert.AreEqual(asStored.Connections[index].Height, edit.Model.Connections[index].Height, 1e-9);
                Assert.AreEqual(asStored.Connections[index].HeadingDegrees, edit.Model.Connections[index].HeadingDegrees, 1e-9);
            }
            CollectionAssert.AreEqual(stored.PathKeys, edit.Model.Definition.PathKeys);
            CollectionAssert.AreEqual(asStored.Paths.Keys, edit.Model.Paths.Keys);
            // The file keeps the stations of the spline, the markings and the stored arm length.
            var written = OmsiRoadPieceDefinition.Parse(edit.Model.Generated.Sco);
            Assert.AreEqual(10.0, written.StartStation, 1e-9);
            Assert.AreEqual(90.0, written.EndStation, 1e-9);
            Assert.IsFalse(written.Mouths[0].ArmLength.HasValue);
            CollectionAssert.AreEqual(markings.WriteLines(OmsiMarkingPrefixes.Piece), written.Markings.WriteLines(OmsiMarkingPrefixes.Piece));
            // The road builder's own white line texture keeps its name; the markings write theirs under the next free one.
            Assert.IsTrue(edit.Model.Generated.Files.ContainsKey("texture\\MapWorks_marking_white_2.bmp"));
            Assert.IsTrue(edit.Model.Meshes.Any(mesh => mesh.Texture == OmsiJunctionMarkings.WhiteTexture));
            Assert.IsTrue(edit.Model.Generated.Textures.Any(path => path.EndsWith("\\" + OmsiJunctionMarkings.WhiteTexture)));
            // The model is the stored one with the markings added: the same surfaces first.
            var before = asStored.Meshes.Count;
            for (var index = 0; index < before; index++)
                CollectionAssert.AreEqual(asStored.Meshes[index].Positions, edit.Model.Meshes[index].Positions);
            Assert.AreSame(MarkingMesh(edit.Model), edit.Model.Meshes.Last());
            // The stored definition is not touched, and the edge line choice is kept or set.
            Assert.IsTrue(stored.Markings.IsEmpty);
            Assert.IsNull(edit.Edited.Mouths[0].CutsEdgeLine);
            Assert.AreEqual(true, OmsiRoadPieceEditing.PlanMarkings(stored, markings, true, installation.Read).Edited.Mouths[0].CutsEdgeLine);
            Assert.AreEqual(false, OmsiRoadPieceEditing.PlanMarkings(stored, markings, false, installation.Read).Edited.Mouths[0].CutsEdgeLine);
        }

        [Test]
        public void PlanningMarkingsSaysWhyAPieceCannotTakeThem()
        {
            var installation = Install(LinedStreet, WideSide);
            var stored = Placed(installation, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 70), Spline(100));
            installation.Files.Remove(SidePath);
            var missing = OmsiRoadPieceEditing.PlanMarkings(stored, new OmsiMarkingSet(), null, installation.Read);
            Assert.AreEqual(OmsiRoadPieceProblem.ProfileMissing, missing.ProblemKind);
            Assert.IsFalse(missing.CanApply);
            Assert.IsNull(OmsiRoadPieceEditing.MarkingModel(stored, installation.Read));
            Assert.Throws<ArgumentNullException>(() => OmsiRoadPieceEditing.PlanMarkings(stored, null, null, installation.Read));
        }

        [Test]
        public void MarkingsSurviveChangesOfCornersLayersAndRoadType()
        {
            var installation = Install(LinedStreet, WideSide);
            var stored = Placed(installation, Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90), Spline(100));
            var frame = FrameOf(OmsiRoadPieceEditing.MarkingModel(stored, installation.Read));
            var markings = new OmsiMarkingSet();
            markings.Lines.Add(new OmsiMarkingLine { From = AnchorAt(frame, 0, 0, -3.05).Key, To = AnchorAt(frame, 1, 0, 3.05).Key, Style = OmsiMarkingStyle.BrokenEdgeLine });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 20.0, Across = -3.25, SnapPlace = "edgeL0" });
            markings.Lines.Add(new OmsiMarkingLine { From = "p0", To = AnchorAt(frame, 1, 0, 0.0).Key, Style = OmsiMarkingStyle.LaneLine });
            var withMarkings = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, installation.Read);
            Assert.IsTrue(withMarkings.CanApply, withMarkings.Problem);
            var placed = OmsiRoadPieceEditing.Read(OmsiTextFile.Encode(withMarkings.Model.Generated.Sco, OmsiTextEncoding.Windows1252));
            var expected = markings.WriteLines(OmsiMarkingPrefixes.Piece);
            CollectionAssert.AreEqual(expected, placed.Markings.WriteLines(OmsiMarkingPrefixes.Piece));

            void AssertKept(OmsiRoadPieceEdit edit, string what)
            {
                Assert.IsTrue(edit.CanApply, what + ": " + edit.Problem);
                CollectionAssert.AreEqual(expected, edit.Edited.Markings.WriteLines(OmsiMarkingPrefixes.Piece), what);
                CollectionAssert.AreEqual(expected, OmsiRoadPieceDefinition.Parse(edit.Model.Generated.Sco).Markings.WriteLines(OmsiMarkingPrefixes.Piece), what);
                Assert.IsNotNull(MarkingMesh(edit.Model), what + ": drawn");
            }

            AssertKept(OmsiRoadPieceEditing.Plan(placed, definition => definition.Mouths[0].Upstream.Radius = 9.0, installation.Read), "corner");
            var layers = OmsiRoadPieceEditing.MouthSideLayers(placed, installation.Files[MainPath]);
            var sidewalk = layers.First(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            AssertKept(OmsiRoadPieceEditing.Plan(placed, definition => definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross),
                installation.Read), "layers");

            // Rewriting the road type: the main road gets two lanes each way. The point snapped to the left edge goes with it.
            installation.Files[MainPath] = Sli(WideStreet);
            var rewritten = OmsiRoadPieceEditing.Plan(placed, definition => { }, installation.Read);
            AssertKept(rewritten, "road type");
            var wider = FrameOf(rewritten.Model);
            var point = OmsiJunctionMarkings.PointAnchors(wider, rewritten.Edited.Markings.Points).Single();
            Assert.AreEqual(-6.5, point.Lateral, 1e-9);
        }

        // ---- Placing, locating and snapping ----

        [TestCase(0.0, OmsiRoadPieceSide.Right, 90.0)]
        [TestCase(150.0, OmsiRoadPieceSide.Left, 45.0)]
        [TestCase(-150.0, OmsiRoadPieceSide.Right, 135.0)]
        public void PointsAreLocatedOnTheArmTheyLieOnAndPlacedBackWhereTheyWere(double radius, OmsiRoadPieceSide side, double angle)
        {
            var model = Build(LinedStreet, NarrowSide, Piece(0, 80, 40, side, angle), Spline(100, radius));
            var frame = FrameOf(model);
            var curve = model.Layout.Frame;
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;

            // On the main road before and after the mouth's station, beyond its far edge too; in the mouth and up the side arm.
            int ArmAt(double s, double t)
            {
                curve.ToLocal(s, t, out var x, out var y);
                Assert.IsTrue(frame.Locate(x, y, out var arm, out _, out _));
                return arm;
            }
            Assert.AreEqual(0, ArmAt(10.0, 0.0));
            Assert.AreEqual(1, ArmAt(70.0, 0.0));
            Assert.AreEqual(0, ArmAt(39.0, -sigma * 3.6));
            Assert.AreEqual(1, ArmAt(41.0, sigma * 3.0));
            Assert.AreEqual(2, ArmAt(40.0, sigma * 3.6));
            frame.Place(2, model.Layout.Arm.Length - 1.0, 1.0, out var upX, out var upY, out _);
            Assert.IsTrue(frame.Locate(upX, upY, out var upArm, out var upAlong, out var upAcross));
            Assert.AreEqual(2, upArm);
            Assert.AreEqual(model.Layout.Arm.Length - 1.0, upAlong, 1e-9);
            Assert.AreEqual(1.0, upAcross, 1e-9);
            // Beside the main road away from the mouth it stays on the main road.
            Assert.AreEqual(0, ArmAt(5.0, sigma * 3.6));
            Assert.IsFalse(frame.Locate(double.NaN, 0.0, out _, out _, out _));

            for (var s = -2.0; s <= 82.0; s += 3.7)
                for (var t = -5.0; t <= 5.0; t += 0.9)
                {
                    curve.ToLocal(s, t, out var x, out var y);
                    Assert.IsTrue(frame.Locate(x, y, out var arm, out var along, out var across));
                    Assert.IsTrue(frame.Place(arm, along, across, out var placedX, out var placedY, out _));
                    Assert.AreEqual(x, placedX, 0.001, "s " + s + ", t " + t);
                    Assert.AreEqual(y, placedY, 0.001, "s " + s + ", t " + t);
                    foreach (var other in new[] { 0, 1, 2 })
                    {
                        Assert.IsTrue(frame.LocateOn(other, x, y, out var otherAlong, out var otherAcross));
                        frame.Place(other, otherAlong, otherAcross, out placedX, out placedY, out _);
                        Assert.AreEqual(x, placedX, 0.001);
                        Assert.AreEqual(y, placedY, 0.001);
                    }
                }
            Assert.IsFalse(frame.Place(3, 0.0, 0.0, out _, out _, out _));
            Assert.IsFalse(frame.LocateOn(-1, 0.0, 0.0, out _, out _));
        }

        [Test]
        public void PointsSnapOnTheProfilesLinesAndRowsAndComeBackFromTheFileWhereTheySnapped()
        {
            var installation = Install(LinedStreet, NarrowSide);
            var definition = Piece(0, 80, 40, OmsiRoadPieceSide.Right, 90);
            var spline = Spline(100, 150, 3, 3, 2.5, 2.5);
            var stored = Placed(installation, definition, spline);
            var model = OmsiRoadPieceEditing.MarkingModel(stored, installation.Read);
            var frame = FrameOf(model);
            var curve = model.Layout.Frame;
            var set = new OmsiMarkingSet();
            const double tolerance = 0.3;

            // 0.2 m beside the far edge line, mid-way between the rows: onto the line, which the point keeps by its place key.
            curve.ToLocal(60.0, -2.85, out var x, out var y);
            var onLine = OmsiJunctionMarkings.Snap(frame, set, x, y, false, tolerance);
            Assert.IsTrue(onLine.Valid);
            Assert.AreEqual("line", onLine.SnappedTo);
            Assert.AreEqual("lineL0", onLine.SnapPlace);
            Assert.AreEqual(1, onLine.Arm);
            Assert.AreEqual(-3.05, onLine.Across, 1e-9);
            // Near the cycle-free mouth's give-way row, which lies along the main carriageway's edge just behind its edge line: onto the
            // row, nearer than the edge (review of 5cd619e). On the bend the row slants a little; the point lies on it between its anchors.
            var stop = frame.ArmAnchors.Where(each => each.Arm == 2 && each.Row == 1).OrderBy(each => each.Lateral).ToList();
            var stopAlongs = stop.Select(each =>
            {
                frame.LocateOn(2, each.X, each.Y, out var along, out _);
                return along;
            }).ToList();
            var after = stop.FindIndex(each => each.Lateral > 1.3);
            var stopAlong = stopAlongs[after - 1] + (stopAlongs[after] - stopAlongs[after - 1]) * (1.3 - stop[after - 1].Lateral) /
                            (stop[after].Lateral - stop[after - 1].Lateral);
            frame.Place(2, stopAlong + 0.2, 1.3, out var nearStopX, out var nearStopY, out _);
            var onStop = OmsiJunctionMarkings.Snap(frame, set, nearStopX, nearStopY, false, tolerance);
            Assert.AreEqual(2, onStop.Arm);
            Assert.AreEqual("row", onStop.SnappedTo);
            Assert.IsNull(onStop.SnapPlace);
            Assert.AreEqual(stopAlong, onStop.Along, 1e-9);
            Assert.AreEqual(1.3, onStop.Across, 1e-9);
            // Near the upstream corner's kerb line, off every place: onto the kerb line, in metres without a place.
            var kerb = model.Layout.Corners.First(corner => corner.Upstream).Curve;
            var middle = kerb[kerb.Count / 2];
            var chordX = (kerb[0].X + kerb[kerb.Count - 1].X) / 2.0;
            var chordY = (kerb[0].Y + kerb[kerb.Count - 1].Y) / 2.0;
            var outward = Math.Sqrt((middle.X - chordX) * (middle.X - chordX) + (middle.Y - chordY) * (middle.Y - chordY));
            var onEdge = OmsiJunctionMarkings.Snap(frame, set, middle.X + (middle.X - chordX) / outward * 0.2, middle.Y + (middle.Y - chordY) / outward * 0.2,
                false, tolerance);
            Assert.AreEqual("edge", onEdge.SnappedTo);
            Assert.IsNull(onEdge.SnapPlace);
            Assert.IsTrue(frame.NearestEdge(onEdge.X, onEdge.Y, 1e-6, out _, out _, out _, out _), "on the kerb line");
            // Near the upstream corner's row on the main road, between the places across: onto the row.
            var cornerRow = AnchorAt(frame, 0, 1, 0.0);
            frame.LocateOn(0, cornerRow.X, cornerRow.Y, out var rowAlong, out _);
            frame.Place(0, rowAlong + 0.2, 1.6, out var nearRowX, out var nearRowY, out _);
            var onRow = OmsiJunctionMarkings.Snap(frame, set, nearRowX, nearRowY, false, tolerance);
            Assert.AreEqual(0, onRow.Arm);
            Assert.AreEqual("row", onRow.SnappedTo);
            Assert.AreEqual(rowAlong, onRow.Along, 1e-9);
            // Onto an anchor of the main arm, by its key.
            var anchor = AnchorAt(frame, 0, 1, 0.0);
            var onAnchor = OmsiJunctionMarkings.Snap(frame, set, anchor.X + 0.1, anchor.Y, false, tolerance);
            Assert.AreEqual("anchor", onAnchor.SnappedTo);
            Assert.AreEqual(anchor.Key, onAnchor.AnchorKey);
            Assert.AreEqual("laneC0", onAnchor.SnapPlace);
            // Free, it stays where it was set.
            var free = OmsiJunctionMarkings.Snap(frame, set, x, y, true, tolerance);
            Assert.IsNull(free.SnappedTo);
            Assert.AreEqual(x, free.X, 1e-9);
            Assert.AreEqual(y, free.Y, 1e-9);

            // Stored, written, read and built: each point comes back where it snapped, to the millimetre, and its line starts there.
            var snaps = new[] { onLine, onStop, onEdge, onRow, onAnchor, free };
            var markings = new OmsiMarkingSet();
            for (var index = 0; index < snaps.Length; index++)
            {
                var snap = snaps[index];
                var key = markings.NextPointKey();
                markings.Points.Add(new OmsiMarkingPoint { Key = key, Arm = snap.Arm, Along = snap.Along, Across = snap.Across, SnapPlace = snap.SnapPlace });
                markings.Lines.Add(new OmsiMarkingLine { From = key, To = AnchorAt(frame, 2, 0, 0.0).Key, Style = OmsiMarkingStyle.LaneBoundary });
            }
            var edit = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, installation.Read);
            Assert.IsTrue(edit.CanApply, edit.Problem);
            var placed = OmsiRoadPieceEditing.Read(OmsiTextFile.Encode(edit.Model.Generated.Sco, OmsiTextEncoding.Windows1252));
            var built = OmsiRoadPieceEditing.MarkingModel(placed, installation.Read);
            var builtFrame = FrameOf(built);
            var points = OmsiJunctionMarkings.PointAnchors(builtFrame, placed.Markings.Points);
            Assert.AreEqual(snaps.Length, points.Count);
            var white = MarkingMesh(built);
            for (var index = 0; index < snaps.Length; index++)
            {
                Assert.AreEqual(snaps[index].X, points[index].X, 0.001, "point " + index);
                Assert.AreEqual(snaps[index].Y, points[index].Y, 0.001, "point " + index);
                Assert.AreEqual(snaps[index].Height, points[index].Height, 0.001, "point " + index);
                // The strip of its line starts at it: the middle of a pair of vertices lies on it.
                var p = white.Positions;
                Assert.IsTrue(Enumerable.Range(0, p.Count / 6).Any(pair =>
                    Math.Abs((p[pair * 6] + p[pair * 6 + 3]) / 2.0 - snaps[index].X) < 0.001 &&
                    Math.Abs((p[pair * 6 + 2] + p[pair * 6 + 5]) / 2.0 - snaps[index].Y) < 0.001), "the line from point " + index + " starts at it");
            }
        }
    }
}
