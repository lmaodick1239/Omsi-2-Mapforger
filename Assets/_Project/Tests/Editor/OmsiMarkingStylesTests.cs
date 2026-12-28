using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The styles of ADR 106, stage E6: shark teeth (sign 342) beside their line with their tips away from the junction, the cycle
    /// crossing's broken Breitstrich and the red surface filled whole in its own texture, at star junctions and at road pieces.
    /// </summary>
    public sealed class OmsiMarkingStylesTests
    {
        private const string ProfilePath = @"Splines\Test\road.sli";

        // An 8 m carriageway at 0.1 m with a lane each way and pavements beyond, as in OmsiJunctionMarkingsTests.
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
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";

        private string installation;

        [SetUp]
        public void CreateInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-styles-" + Guid.NewGuid().ToString("N"));
            var textures = Path.Combine(installation, "Splines", "Test", "texture");
            Directory.CreateDirectory(textures);
            File.WriteAllText(Path.Combine(installation, "Splines", "Test", "road.sli"), Profile);
            File.WriteAllBytes(Path.Combine(textures, "side.bmp"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(textures, "asphalt.bmp"), new byte[] { 2 });
        }

        [TearDown]
        public void RemoveInstallation()
        {
            if (installation != null && Directory.Exists(installation))
                Directory.Delete(installation, true);
        }

        /// <summary>A T junction: arm 1 east and arm 2 west, each 12 m long with its mouth at 10 m.</summary>
        private static List<OmsiJunctionArm> Tee()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), ProfilePath);
            return new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm { HeadingDegrees = heading, ProfilePath = ProfilePath, Profile = profile }).ToList();
        }

        private static double[] Middle(double[] a, double[] b)
        {
            return new[] { (a[0] + b[0]) / 2.0, (a[1] + b[1]) / 2.0, (a[2] + b[2]) / 2.0 };
        }

        private static double Distance(double[] a, double[] b)
        {
            return Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
        }

        /// <summary>The teeth of every piece of the lines, in the order of the pieces.</summary>
        private static List<double[][]> Teeth(IOmsiMarkingFrame frame, IReadOnlyList<OmsiMarkingAnchor> anchors, IList<OmsiMarkingLine> lines)
        {
            var pieces = frame == null ? OmsiJunctionMarkings.Pieces(anchors, lines) : OmsiJunctionMarkings.Pieces(frame, anchors, lines);
            return pieces.SelectMany(piece => OmsiJunctionMarkings.ToothTriangles(frame, anchors, lines, piece)).ToList();
        }

        /// <summary>The plan area a mesh's triangles cover, each counted as it faces; every triangle faces up.</summary>
        private static double CoveredArea(OmsiGeneratedMesh mesh)
        {
            var covered = 0.0;
            for (var index = 0; index < mesh.Triangles.Count; index += 3)
            {
                double X(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3];
                double Z(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3 + 2];
                var up = (Z(1) - Z(0)) * (X(2) - X(0)) - (X(1) - X(0)) * (Z(2) - Z(0));
                Assert.Greater(up, 0.0, "every triangle faces up");
                covered += up / 2.0;
            }
            return covered;
        }

        private static double SignedArea(IList<double[]> ring)
        {
            var area = 0.0;
            for (var index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                area += a[0] * b[1] - b[0] * a[1];
            }
            return area / 2.0;
        }

        private static bool Inside(IList<double[]> ring, double x, double y)
        {
            var inside = false;
            for (int index = 0, previous = ring.Count - 1; index < ring.Count; previous = index++)
                if (ring[index][1] > y != ring[previous][1] > y &&
                    x < (ring[previous][0] - ring[index][0]) * (y - ring[index][1]) / (ring[previous][1] - ring[index][1]) + ring[index][0])
                    inside = !inside;
            return inside;
        }

        /// <summary>Free points of a star junction at the given places, 0.1 m high, keyed p0, p1, … in order.</summary>
        private static List<OmsiMarkingAnchor> FreePoints(IList<double[]> points)
        {
            return points.Select((point, index) => new OmsiMarkingAnchor
            {
                Arm = -1, Row = -1, Index = -1, Kind = "point", X = point[0], Y = point[1], Height = 0.1, Key = "p" + index
            }).ToList();
        }

        /// <summary>The meshes of an area through free points at the given places, in order, at a star junction without lines.</summary>
        private static List<OmsiGeneratedMesh> AreaMeshes(IList<double[]> points, OmsiMarkingFill fill)
        {
            var anchors = FreePoints(points);
            var area = new OmsiMarkingArea { Fill = fill };
            area.Corners.AddRange(anchors.Select(anchor => anchor.Key));
            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(anchors, new List<OmsiMarkingLine>(), meshes, new[] { area });
            return meshes;
        }

        private static OmsiGeneratedMesh RedFill(IList<double[]> points)
        {
            return AreaMeshes(points, OmsiMarkingFill.Red).Single(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture);
        }

        /// <summary>How far a point lies from the nearest side of an outline in plan.</summary>
        private static double DistanceToOutline(IList<double[]> outline, double x, double y)
        {
            var nearest = double.MaxValue;
            for (var index = 0; index < outline.Count; index++)
            {
                var a = outline[index];
                var b = outline[(index + 1) % outline.Count];
                double dx = b[0] - a[0], dy = b[1] - a[1];
                var squared = dx * dx + dy * dy;
                var share = squared < 1e-18 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a[0]) * dx + (y - a[1]) * dy) / squared));
                nearest = Math.Min(nearest, Math.Sqrt((a[0] + dx * share - x) * (a[0] + dx * share - x) + (a[1] + dy * share - y) * (a[1] + dy * share - y)));
            }
            return nearest;
        }

        /// <summary>How many of a mesh's triangles lie over a point in plan.</summary>
        private static int TrianglesOver(OmsiGeneratedMesh mesh, double x, double y)
        {
            var over = 0;
            for (var index = 0; index < mesh.Triangles.Count; index += 3)
            {
                double X(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3];
                double Y(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3 + 2];
                double Side(int from, int to) => (X(to) - X(from)) * (y - Y(from)) - (Y(to) - Y(from)) * (x - X(from));
                double first = Side(0, 1), second = Side(1, 2), third = Side(2, 0);
                if (first >= 0.0 && second >= 0.0 && third >= 0.0 || first <= 0.0 && second <= 0.0 && third <= 0.0)
                    over++;
            }
            return over;
        }

        /// <summary>
        /// The mesh fills the outline by the even-odd rule, as the stripes do: every point of a fine grid over the outline lies under
        /// exactly one of its triangles where the outline goes round it an odd number of times, and under none elsewhere.
        /// </summary>
        private static void AssertFillsEvenOdd(IList<double[]> outline, OmsiGeneratedMesh mesh)
        {
            double left = outline.Min(point => point[0]), right = outline.Max(point => point[0]);
            double bottom = outline.Min(point => point[1]), top = outline.Max(point => point[1]);
            var step = Math.Max(right - left, top - bottom) / 89.0;
            var inside = 0;
            // Off the grid of the corners, so no point falls on a side.
            for (var x = left - step + 0.3137 * step; x < right + step; x += step)
                for (var y = bottom - step + 0.4291 * step; y < top + step; y += step)
                {
                    var expected = Inside(outline, x, y) ? 1 : 0;
                    inside += expected;
                    Assert.AreEqual(expected, TrianglesOver(mesh, x, y), "at (" + x + ", " + y + ")");
                }
            Assert.Greater(inside, 0);
        }

        // ---- Styles ----

        [Test]
        public void TheNewStylesAndTheRedFillHaveTheirKeysMeasuresAndComeLast()
        {
            var teeth = OmsiMarkingStyleInfo.ByKey("sharkteeth");
            Assert.AreEqual(OmsiMarkingStyle.SharkTeeth, teeth.Style);
            Assert.AreEqual("Shark teeth", teeth.Name);
            Assert.AreEqual(0.6, teeth.Width);
            Assert.AreEqual(0.5, teeth.Stroke);
            Assert.AreEqual(0.25, teeth.Gap);
            Assert.IsTrue(teeth.Teeth);
            Assert.IsTrue(teeth.Beside);
            Assert.IsFalse(teeth.Yellow);
            var crossing = OmsiMarkingStyleInfo.ByKey("cyclecrossing");
            Assert.AreEqual(OmsiMarkingStyle.CycleCrossing, crossing.Style);
            Assert.AreEqual("Cycle crossing", crossing.Name);
            Assert.AreEqual(0.25, crossing.Width);
            Assert.AreEqual(0.5, crossing.Stroke);
            Assert.AreEqual(0.2, crossing.Gap);
            Assert.IsFalse(crossing.Beside || crossing.Teeth || crossing.TwoLines);
            var red = OmsiMarkingFillInfo.ByKey("red");
            Assert.AreEqual(OmsiMarkingFill.Red, red.Fill);
            Assert.AreEqual("Red surface", red.Name);
            Assert.IsTrue(red.Solid);
            Assert.AreEqual(OmsiJunctionMarkings.RedTexture, red.Texture);
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, OmsiMarkingFillInfo.Of(OmsiMarkingFill.Hatched).Texture);
            Assert.AreEqual(OmsiJunctionMarkings.YellowTexture, OmsiMarkingFillInfo.Of(OmsiMarkingFill.YellowHatched).Texture);
            // The tables list every value in the order of the enums, the new ones last.
            CollectionAssert.AreEqual(Enum.GetValues(typeof(OmsiMarkingStyle)).Cast<OmsiMarkingStyle>(), OmsiMarkingStyleInfo.All.Select(info => info.Style));
            CollectionAssert.AreEqual(Enum.GetValues(typeof(OmsiMarkingFill)).Cast<OmsiMarkingFill>(), OmsiMarkingFillInfo.All.Select(info => info.Fill));
            Assert.AreEqual(OmsiMarkingStyle.CycleCrossing, OmsiMarkingStyleInfo.All.Last().Style);
            Assert.AreEqual(OmsiMarkingFill.Red, OmsiMarkingFillInfo.All.Last().Fill);
            Assert.IsTrue(OmsiMarkingStyleInfo.All.All(info => !string.IsNullOrEmpty(info.Description)));
            Assert.IsTrue(OmsiMarkingFillInfo.All.All(info => !string.IsNullOrEmpty(info.Description)));
        }

        // ---- Shark teeth ----

        [Test]
        public void SharkTeethStandOnAStraightLineAcrossAnArmWithTheirTipsAwayFromTheJunction()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            // Across the east arm at its mouth (x = 10), from its north edge to its south edge, 8 m: eleven teeth fill it exactly.
            var lines = new[] { new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.SharkTeeth } };

            var teeth = Teeth(null, anchors, lines);

            Assert.AreEqual(11, teeth.Count);
            var bases = teeth.Select(tooth => Middle(tooth[0], tooth[1])).OrderByDescending(point => point[1]).ToList();
            for (var index = 0; index < teeth.Count; index++)
            {
                var tooth = teeth[index];
                // The base lies on the line, 0.5 m long; the tip 0.6 m beyond its middle, into the arm, away from the junction.
                Assert.AreEqual(10.0, tooth[0][0], 1e-9);
                Assert.AreEqual(10.0, tooth[1][0], 1e-9);
                Assert.AreEqual(0.5, Distance(tooth[0], tooth[1]), 1e-9);
                Assert.AreEqual(10.6, tooth[2][0], 1e-9);
                Assert.AreEqual((tooth[0][1] + tooth[1][1]) / 2.0, tooth[2][1], 1e-9);
                Assert.AreEqual(0.6, Distance(tooth[2], Middle(tooth[0], tooth[1])), 1e-9);
            }
            // 0.75 m from tooth to tooth (0.25 m between the bases), the first base at the north edge.
            Assert.AreEqual(3.75, bases[0][1], 1e-9);
            for (var index = 1; index < bases.Count; index++)
                Assert.AreEqual(0.75, bases[index - 1][1] - bases[index][1], 1e-9);

            // The mesh: one triangle each, just above the carriageway, the tips where the teeth say.
            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(anchors, lines, meshes);
            var mesh = meshes.Single();
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, mesh.Texture);
            Assert.AreEqual(11 * 3, mesh.Triangles.Count);
            Assert.AreEqual(11 * 0.5 * 0.5 * 0.6, CoveredArea(mesh), 1e-9);
            for (var index = 0; index < mesh.Positions.Count; index += 3)
            {
                Assert.That(mesh.Positions[index], Is.InRange(10.0 - 1e-9, 10.6 + 1e-9));
                Assert.AreEqual(0.1 + OmsiJunctionMarkings.Lift, mesh.Positions[index + 1], 1e-9);
            }

            // Drawn the other way round, the teeth stay on the same side.
            var back = Teeth(null, anchors, new[] { new OmsiMarkingLine { From = "1.1.2", To = "1.1.0", Style = OmsiMarkingStyle.SharkTeeth } });
            Assert.AreEqual(11, back.Count);
            Assert.IsTrue(back.All(tooth => Math.Abs(tooth[2][0] - 10.6) < 1e-9));
        }

        [Test]
        public void SharkTeethPointAwayFromTheJunctionOnEveryArmOfAStarAndBetweenFreePoints()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var set = new OmsiMarkingSet();
            for (var arm = 0; arm < 3; arm++)
            {
                var row = frame.ArmAnchors.Where(anchor => anchor.Arm == arm && anchor.Row == 1).OrderBy(anchor => anchor.Index).ToList();
                // Every other arm the other way round.
                set.Lines.Add(arm % 2 == 0
                    ? new OmsiMarkingLine { From = row.First().Key, To = row.Last().Key, Style = OmsiMarkingStyle.SharkTeeth }
                    : new OmsiMarkingLine { From = row.Last().Key, To = row.First().Key, Style = OmsiMarkingStyle.SharkTeeth });
            }
            // Between two free points set on arm 2, a metre out from its mouth.
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 2, Along = 1.0, Across = -3.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 2, Along = 1.0, Across = 3.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p1", To = "p0", Style = OmsiMarkingStyle.SharkTeeth });
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);

            var pieces = OmsiJunctionMarkings.Pieces(frame, anchors, set.Lines);
            Assert.AreEqual(4, pieces.Count);
            foreach (var piece in pieces)
            {
                var arm = piece.Line == 3 ? 2 : piece.Line;
                var teeth = OmsiJunctionMarkings.ToothTriangles(frame, anchors, set.Lines, piece);
                Assert.Greater(teeth.Count, 6, "line " + piece.Line);
                foreach (var tooth in teeth)
                {
                    // The tip lies 0.6 m farther out along the arm than the middle of its base.
                    var middle = Middle(tooth[0], tooth[1]);
                    Assert.IsTrue(frame.LocateOn(arm, middle[0], middle[1], out var baseAlong, out var baseAcross));
                    Assert.IsTrue(frame.LocateOn(arm, tooth[2][0], tooth[2][1], out var tipAlong, out var tipAcross));
                    Assert.AreEqual(baseAlong + 0.6, tipAlong, 1e-6, "line " + piece.Line);
                    Assert.AreEqual(baseAcross, tipAcross, 1e-6, "line " + piece.Line);
                    // The free points' line lies a metre out from arm 2's mouth, the others on the mouth.
                    Assert.AreEqual(piece.Line == 3 ? 1.0 : 0.0, baseAlong, 1e-6, "line " + piece.Line);
                }
            }

            // A built junction carries them in its white mesh.
            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, set, meshes);
            Assert.AreEqual(pieces.Sum(piece => OmsiJunctionMarkings.ToothTriangles(frame, anchors, set.Lines, piece).Count) * 3, meshes.Single().Triangles.Count);
        }

        [Test]
        public void SharkTeethOnALineBetweenArmsLieRightOfItsWay()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            // From the east arm's mouth straight to the west arm's, along y = 0 westwards: right of that way is north.
            var lines = new[] { new OmsiMarkingLine { From = "1.1.1", To = "2.1.1", Style = OmsiMarkingStyle.SharkTeeth, Curvature = 0 } };

            var teeth = Teeth(null, anchors, lines);

            // 20 m: 27 teeth fill it exactly.
            Assert.AreEqual(27, teeth.Count);
            Assert.IsTrue(teeth.All(tooth => Math.Abs(tooth[0][1]) < 1e-9 && Math.Abs(tooth[1][1]) < 1e-9 && Math.Abs(tooth[2][1] - 0.6) < 1e-9));
            Assert.AreEqual(10.0, teeth.Max(tooth => Math.Max(tooth[0][0], tooth[1][0])), 1e-9);
            Assert.AreEqual(-10.0, teeth.Min(tooth => Math.Min(tooth[0][0], tooth[1][0])), 1e-9);
        }

        [Test]
        public void SharkTeethBetweenTheEndsOfAGiveWayOrStopLineWithItsCurvatureStartBehindIt()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            var teeth = new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.SharkTeeth };

            // The bases' x across the east arm, whose mouth lies at x = 10; the tips 0.6 m beyond them.
            double Start(params OmsiMarkingLine[] others)
            {
                var lines = new List<OmsiMarkingLine>(others) { teeth };
                var all = Teeth(null, anchors, lines);
                Assert.AreEqual(11, all.Count);
                var start = all[0][0][0];
                foreach (var tooth in all)
                {
                    Assert.AreEqual(start, tooth[0][0], 1e-9);
                    Assert.AreEqual(start, tooth[1][0], 1e-9);
                    Assert.AreEqual(start + 0.6, tooth[2][0], 1e-9);
                }
                return start;
            }

            Assert.AreEqual(10.0, Start(), 1e-9);
            // A give-way line between the same ends, either way round: the teeth start beyond its far edge and the clearance.
            var giveWay = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.GiveWayLine).Width / 2.0 + OmsiJunctionMarkings.TeethClearance;
            Assert.AreEqual(10.0 + giveWay, Start(new OmsiMarkingLine { From = "1.1.2", To = "1.1.0", Style = OmsiMarkingStyle.GiveWayLine }), 1e-9);
            var stop = OmsiMarkingStyleInfo.Of(OmsiMarkingStyle.StopLine).Width / 2.0 + OmsiJunctionMarkings.TeethClearance;
            Assert.AreEqual(10.0 + stop, Start(new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.StopLine }), 1e-9);
            // Another curvature, other ends or another style: the teeth stay on their line.
            Assert.AreEqual(10.0, Start(new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.GiveWayLine, Curvature = 0.5 }), 1e-9);
            Assert.AreEqual(10.0, Start(new OmsiMarkingLine { From = "1.1.0", To = "1.1.1", Style = OmsiMarkingStyle.GiveWayLine }), 1e-9);
            Assert.AreEqual(10.0, Start(new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.LaneLine }), 1e-9);
        }

        [Test]
        public void SharkTeethSitInTheMiddleOfALineTheyDoNotFill()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            // From the east arm's north edge to its middle at the mouth, 4 m: five teeth take 3.5 m, a quarter metre free at each end.
            var teeth = Teeth(null, anchors, new[] { new OmsiMarkingLine { From = "1.1.0", To = "1.1.1", Style = OmsiMarkingStyle.SharkTeeth } });

            Assert.AreEqual(5, teeth.Count);
            Assert.AreEqual(3.75, teeth.Max(tooth => Math.Max(tooth[0][1], tooth[1][1])), 1e-9);
            Assert.AreEqual(0.25, teeth.Min(tooth => Math.Min(tooth[0][1], tooth[1][1])), 1e-9);
            Assert.IsTrue(teeth.All(tooth => Math.Abs(tooth[2][0] - 10.6) < 1e-9));
        }

        [Test]
        public void HiddenPiecesAndOtherStylesHaveNoTeeth()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            var line = new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.SharkTeeth };
            line.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.5, Hidden = true });
            Assert.AreEqual(0, Teeth(null, anchors, new[] { line }).Count);
            Assert.AreEqual(0, Teeth(null, anchors, new[] { new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.GiveWayLine } }).Count);
            // A piece restyled as teeth on a give-way line has teeth.
            var restyled = new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.GiveWayLine };
            restyled.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.5, Style = OmsiMarkingStyle.SharkTeeth });
            Assert.AreEqual(11, Teeth(null, anchors, new[] { restyled }).Count);
        }

        // ---- Cycle crossing ----

        [Test]
        public void ACycleCrossingIsABreitstrichOfHalfMetreStrokesWithGapsOfTwentyCentimetres()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            var meshes = new List<OmsiGeneratedMesh>();

            // Along the east arm's end (x = 12), from its north edge to its south edge, 8 m.
            OmsiJunctionMarkings.AddMeshes(anchors, new[] { new OmsiMarkingLine { From = "1.0.0", To = "1.0.2", Style = OmsiMarkingStyle.CycleCrossing } }, meshes);

            var mesh = meshes.Single();
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, mesh.Texture);
            // Strokes start every 0.7 m: 12 of them, the last one cut to 0.3 m at the line's end; four corners each.
            Assert.AreEqual(12 * 4, mesh.Positions.Count / 3);
            var xs = Enumerable.Range(0, mesh.Positions.Count / 3).Select(index => mesh.Positions[index * 3]).ToList();
            Assert.AreEqual(12.0 - 0.125, xs.Min(), 1e-9);
            Assert.AreEqual(12.0 + 0.125, xs.Max(), 1e-9);
            var ys = Enumerable.Range(0, mesh.Positions.Count / 3).Select(index => Math.Round(mesh.Positions[index * 3 + 2], 6)).Distinct().OrderByDescending(y => y).ToList();
            var expected = new List<double>();
            for (var start = 0.0; start < 8.0 - 0.01; start += 0.7)
            {
                expected.Add(Math.Round(4.0 - start, 6));
                expected.Add(Math.Round(4.0 - Math.Min(start + 0.5, 8.0), 6));
            }
            CollectionAssert.AreEqual(expected, ys);
            Assert.AreEqual(11 * 0.5 * 0.25 + 0.3 * 0.25, CoveredArea(mesh), 1e-9);
        }

        // ---- Red surface ----

        [Test]
        public void ConvexAndConcaveOutlinesAreFilledOnceInBandsEitherWayRound()
        {
            // A rectangle with points along its sides, an L, a U and a comb with a point repeated.
            var rectangle = new List<double[]>
            {
                new[] { 0.0, 0.0 }, new[] { 1.0, 0.0 }, new[] { 2.0, 0.0 }, new[] { 4.0, 0.0 }, new[] { 4.0, 3.0 }, new[] { 2.0, 3.0 }, new[] { 0.0, 3.0 },
                new[] { 0.0, 1.5 }
            };
            var l = new List<double[]>
            {
                new[] { 0.0, 0.0 }, new[] { 4.0, 0.0 }, new[] { 4.0, 1.0 }, new[] { 1.0, 1.0 }, new[] { 1.0, 4.0 }, new[] { 0.0, 4.0 }
            };
            var u = new List<double[]>
            {
                new[] { 0.0, 0.0 }, new[] { 5.0, 0.0 }, new[] { 5.0, 4.0 }, new[] { 4.0, 4.0 }, new[] { 4.0, 1.0 }, new[] { 1.0, 1.0 }, new[] { 1.0, 4.0 },
                new[] { 0.0, 4.0 }
            };
            var comb = new List<double[]>
            {
                new[] { 0.0, 0.0 }, new[] { 6.0, 0.0 }, new[] { 6.0, 3.0 }, new[] { 5.0, 3.0 }, new[] { 5.0, 1.0 }, new[] { 4.0, 1.0 }, new[] { 4.0, 1.0 },
                new[] { 4.0, 3.0 }, new[] { 3.0, 3.0 }, new[] { 3.0, 1.0 }, new[] { 2.0, 1.0 }, new[] { 2.0, 3.0 }, new[] { 1.0, 3.0 }, new[] { 1.0, 1.0 },
                new[] { 0.0, 1.0 }, new[] { 0.0, 0.0 }
            };
            foreach (var outline in new[] { rectangle, l, u, comb })
                foreach (var points in new[] { outline, Enumerable.Reverse(outline).ToList() })
                {
                    var mesh = RedFill(points);
                    Assert.AreEqual(Math.Abs(SignedArea(points)), CoveredArea(mesh), 1e-9, "the bands cover the outline exactly once");
                    AssertFillsEvenOdd(points, mesh);
                    for (var index = 1; index < mesh.Positions.Count; index += 3)
                        Assert.AreEqual(0.1 + OmsiJunctionMarkings.SolidLift, mesh.Positions[index], 1e-9);
                }
            Assert.AreEqual(12.0, CoveredArea(RedFill(rectangle)), 1e-9);
            // A rectangle of 8 m by 5 m takes three bands along its long side, each of two triangles.
            Assert.AreEqual(6, RedFill(new List<double[]> { new[] { 0.0, 0.0 }, new[] { 8.0, 0.0 }, new[] { 8.0, 5.0 }, new[] { 0.0, 5.0 } }).Triangles.Count / 3);
            // Three points on a line enclose nothing.
            Assert.IsFalse(AreaMeshes(new List<double[]> { new[] { 0.0, 0.0 }, new[] { 1.0, 0.0 }, new[] { 3.0, 0.0 } }, OmsiMarkingFill.Red).Any());
        }

        [Test]
        public void AnOutlineThatCrossesItselfIsFilledEvenOddAsTheStripesAre()
        {
            // Corners clicked across: two triangles meeting in (0.5, 0.5), half the square.
            var crossed = new List<double[]> { new[] { 0.0, 0.0 }, new[] { 1.0, 1.0 }, new[] { 1.0, 0.0 }, new[] { 0.0, 1.0 } };
            // Skewed, so the crossing lies between the corners' levels, and a star of five points whose middle is left out.
            var skewed = new List<double[]> { new[] { 0.0, 0.0 }, new[] { 6.0, 2.5 }, new[] { 5.0, -1.0 }, new[] { 0.5, 3.0 } };
            var star = Enumerable.Range(0, 5).Select(index =>
            {
                var radians = (90.0 + index * 144.0) * Math.PI / 180.0;
                return new[] { 4.0 * Math.Cos(radians), 4.0 * Math.Sin(radians) };
            }).ToList();

            foreach (var outline in new[] { crossed, skewed, star })
            {
                var red = RedFill(outline);
                AssertFillsEvenOdd(outline, red);
                CoveredArea(red);
                // The same outline hatched follows the same rule: every stripe lies on the red, but within its bands of 10 cm of a
                // crossing or a corner, where the stripes cut it short.
                var stripes = AreaMeshes(outline, OmsiMarkingFill.Hatched).Single();
                var checkedStripes = 0;
                for (var index = 0; index < stripes.Triangles.Count; index += 3)
                {
                    double x = 0.0, y = 0.0;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        x += stripes.Positions[stripes.Triangles[index + corner] * 3] / 3.0;
                        y += stripes.Positions[stripes.Triangles[index + corner] * 3 + 2] / 3.0;
                    }
                    if (DistanceToOutline(outline, x, y) < 0.1)
                        continue;
                    Assert.IsTrue(Inside(outline, x, y), "stripe at (" + x + ", " + y + ")");
                    Assert.AreEqual(1, TrianglesOver(red, x, y), "stripe at (" + x + ", " + y + ")");
                    checkedStripes++;
                }
                Assert.Greater(checkedStripes, 0);
            }
            Assert.AreEqual(0.5, CoveredArea(RedFill(crossed)), 1e-9);
            Assert.AreEqual(0, TrianglesOver(RedFill(star), 0.0, 0.0), "the star's middle is left out");
        }

        [Test]
        public void ARedAreaIsFilledWholeInItsOwnTextureBelowTheLinesAndTheStripes()
        {
            Assert.Less(OmsiJunctionMarkings.SolidLift, OmsiJunctionMarkings.AreaLift);
            Assert.Less(OmsiJunctionMarkings.AreaLift, OmsiJunctionMarkings.Lift);
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            // The east arm between its end and its mouth: 2 m by 8 m, beside a hatched area of the same size on the west arm.
            var red = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red, Angle = 10.0 };
            red.Corners.AddRange(new[] { "1.0.0", "1.0.2", "1.1.2", "1.1.0" });
            var hatched = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            hatched.Corners.AddRange(new[] { "2.0.0", "2.0.2", "2.1.2", "2.1.0" });
            var meshes = new List<OmsiGeneratedMesh>();

            OmsiJunctionMarkings.AddMeshes(anchors, new[] { new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.StopLine } }, meshes,
                new[] { red, hatched });

            // White first (the stop line and the stripes), then red: a junction without red keeps its meshes as they were.
            CollectionAssert.AreEqual(new[] { OmsiJunctionMarkings.WhiteTexture, OmsiJunctionMarkings.RedTexture }, meshes.Select(mesh => mesh.Texture));
            var mesh = meshes[1];
            Assert.AreEqual(16.0, CoveredArea(mesh), 1e-9);
            for (var index = 0; index < mesh.Positions.Count; index += 3)
            {
                Assert.That(mesh.Positions[index], Is.InRange(10.0 - 1e-9, 12.0 + 1e-9));
                Assert.That(mesh.Positions[index + 2], Is.InRange(-4.0 - 1e-9, 4.0 + 1e-9));
                Assert.AreEqual(0.1 + OmsiJunctionMarkings.SolidLift, mesh.Positions[index + 1], 1e-9);
            }

            // A side that follows a line bows into the area: from (4, 12) round the corner to (12, 4), on to the east arm's south edge
            // and across to the west arm's: the outline is concave and still covered once.
            var corner = new OmsiMarkingLine { From = "0.0.2", To = "1.0.0", Style = OmsiMarkingStyle.EdgeLine };
            var round = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
            var west = anchors.Where(anchor => anchor.Arm == 2 && anchor.Row == 0).OrderBy(anchor => anchor.Y).First();
            Assert.AreEqual(-12.0, west.X, 1e-9);
            Assert.AreEqual(-4.0, west.Y, 1e-9);
            round.Corners.AddRange(new[] { "0.0.2", "1.0.0", "1.0.2", west.Key });
            var outline = OmsiJunctionMarkings.Outline(anchors, new[] { corner }, round);
            Assert.Greater(outline.Count, 6);
            meshes.Clear();
            OmsiJunctionMarkings.AddMeshes(anchors, new[] { corner }, meshes, new[] { round });
            var filled = meshes.Single(each => each.Texture == OmsiJunctionMarkings.RedTexture);
            Assert.AreEqual(Math.Abs(SignedArea(outline)), CoveredArea(filled), 1e-6);
            AssertFillsEvenOdd(outline, filled);
            // An area whose corners are gone has none.
            round.Corners.Add("7.0.0");
            meshes.Clear();
            OmsiJunctionMarkings.AddMeshes(anchors, new[] { corner }, meshes, new[] { round });
            Assert.IsFalse(meshes.Any(each => each.Texture == OmsiJunctionMarkings.RedTexture));
        }

        [Test]
        public void TheRedTextureIsAPlainBitmapOfEightPixels()
        {
            var bytes = OmsiJunctionMarkings.PlainMarkingBitmap(OmsiJunctionMarkings.RedTexture);

            Assert.AreEqual(54 + 8 * 8 * 3, bytes.Length);
            Assert.AreEqual((byte)'B', bytes[0]);
            Assert.AreEqual((byte)'M', bytes[1]);
            Assert.AreEqual(bytes.Length, BitConverter.ToInt32(bytes, 2));
            Assert.AreEqual(54, BitConverter.ToInt32(bytes, 10));
            Assert.AreEqual(40, BitConverter.ToInt32(bytes, 14));
            Assert.AreEqual(8, BitConverter.ToInt32(bytes, 18));
            Assert.AreEqual(8, BitConverter.ToInt32(bytes, 22));
            Assert.AreEqual(24, BitConverter.ToInt16(bytes, 28));
            for (var pixel = 54; pixel < bytes.Length; pixel += 3)
            {
                // Blue, green, red.
                Assert.AreEqual(50, bytes[pixel]);
                Assert.AreEqual(60, bytes[pixel + 1]);
                Assert.AreEqual(170, bytes[pixel + 2]);
            }
            Assert.IsTrue(OmsiImageReader.TryDecode(bytes, out var image));
            Assert.AreEqual(8, image.Width);
            // The white and yellow pictures are as they were.
            CollectionAssert.AreEqual(OmsiJunctionMarkings.PlainBitmap(240, 240, 235), OmsiJunctionMarkings.PlainMarkingBitmap(OmsiJunctionMarkings.WhiteTexture));
            CollectionAssert.AreEqual(OmsiJunctionMarkings.PlainBitmap(245, 190, 30), OmsiJunctionMarkings.PlainMarkingBitmap(OmsiJunctionMarkings.YellowTexture));
        }

        [Test]
        public void TheNewStylesAreBuiltIntoAStarJunctionAndReadBackFromItsFile()
        {
            var crossing = new OmsiMarkingLine { From = "1.0.0", To = "1.0.2", Style = OmsiMarkingStyle.CycleCrossing, Curvature = 0 };
            crossing.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.25, Style = OmsiMarkingStyle.SharkTeeth });
            var markings = new List<OmsiMarkingLine> { new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.SharkTeeth }, crossing };
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red, Angle = -30.0 };
            area.Corners.AddRange(new[] { "2.0.0", "2.0.2", "2.1.2", "2.1.0" });

            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Styles", markings, new[] { area });

            StringAssert.Contains("MapWorks markings: 1.1.0-1.1.2 sharkteeth auto; 1.0.0-1.0.2 cyclecrossing 0 0.25:sharkteeth", made.Sco);
            StringAssert.Contains("MapWorks marking areas: red -30 2.0.0,2.0.2,2.1.2,2.1.0", made.Sco);
            StringAssert.Contains(OmsiJunctionMarkings.RedTexture, made.Model);
            Assert.IsTrue(made.Files.ContainsKey(@"texture\" + OmsiJunctionMarkings.RedTexture));
            // The red texture is worn after the junction's seed (OmsiMarkingWear); it was the plain picture (PlainMarkingBitmap) before.
            var seed = OmsiMarkingWear.ReadLine(made.Sco);
            Assert.IsTrue(seed.HasValue);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.RedTexture, seed.Value), made.Files[@"texture\" + OmsiJunctionMarkings.RedTexture]);

            var assetPath = OmsiGeneratedObjectStore.Write(installation, "Test", "Styles", made);
            Assert.IsTrue(File.Exists(Path.Combine(installation, Path.GetDirectoryName(assetPath), "texture", OmsiJunctionMarkings.RedTexture)));
            var back = OmsiGeneratedJunction.Read(installation, assetPath, path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
            Assert.AreEqual(2, back.Markings.Count);
            Assert.AreEqual(OmsiMarkingStyle.SharkTeeth, back.Markings[0].Style);
            Assert.AreEqual(OmsiMarkingStyle.CycleCrossing, back.Markings[1].Style);
            Assert.AreEqual(OmsiMarkingStyle.SharkTeeth, back.Markings[1].Pieces.Single().Style);
            var read = back.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, read.Fill);
            Assert.AreEqual(-30.0, read.Angle);
            CollectionAssert.AreEqual(area.Corners, read.Corners);
            Assert.AreEqual(OmsiJunctionMarkings.Write(markings), OmsiJunctionMarkings.Write(back.Markings));

            // Without a red area no red texture is written or named.
            var plain = OmsiJunctionGenerator.Junction(Tee(), null, "Plain", markings);
            Assert.IsFalse(plain.Files.Keys.Any(key => key.IndexOf("marking_red", StringComparison.OrdinalIgnoreCase) >= 0));
            StringAssert.DoesNotContain(OmsiJunctionMarkings.RedTexture, plain.Model);
            // Keys the editor does not know are still left out as before.
            Assert.AreEqual(0, OmsiJunctionMarkings.ReadAreas("MapWorks marking areas: purple 0 1.0.0,1.0.2,1.1.2").Count);
            Assert.AreEqual(1, OmsiJunctionMarkings.Read("MapWorks markings: 1.1.0-1.1.2 wavy 0; 1.1.0-1.1.2 sharkteeth 0").Count);
        }

        // ---- Road pieces ----

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length, double radius = 0.0, double gradientStart = 0.0, double gradientEnd = 0.0)
        {
            return new OmsiSplineRecord
            {
                LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length, RadiusMeters = radius,
                GradientStartPercent = gradientStart, GradientEndPercent = gradientEnd
            };
        }

        private static OmsiRoadPieceDefinition Piece(OmsiRoadPieceSide side, double angle)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, StartStation = 0, EndStation = 80 };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = 40, Side = side, AngleDegrees = angle, ProfilePath = SidePath });
            return definition;
        }

        private static OmsiRoadPieceModel Build(OmsiRoadPieceDefinition definition, OmsiSplineRecord spline)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(Street), Sli(NarrowSide), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        /// <summary>Every vertex of a mesh lies <paramref name="lift"/> above the piece's surface, to 5 mm.</summary>
        private static void AssertOnTheSurface(IOmsiMarkingFrame frame, OmsiGeneratedMesh mesh, double lift)
        {
            var checkedPoints = 0;
            for (var index = 0; index < mesh.Positions.Count; index += 3)
            {
                var surface = frame.SurfaceHeight(mesh.Positions[index], mesh.Positions[index + 2]);
                if (!surface.HasValue)
                    continue;
                Assert.AreEqual(surface.Value + lift, mesh.Positions[index + 1], 0.005);
                checkedPoints++;
            }
            Assert.Greater(checkedPoints, 0);
        }

        [TestCase(OmsiRoadPieceSide.Right, 90.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Left, 60.0, 0.0)]
        [TestCase(OmsiRoadPieceSide.Right, 120.0, 150.0)]
        public void SharkTeethAtARoadPiecePointAwayFromTheMouthOnItsArmsAndBetweenItsPoints(OmsiRoadPieceSide side, double angle, double radius)
        {
            var spline = Spline(100, radius, 2, 4);
            var definition = Piece(side, angle);
            var frame = OmsiRoadPieceMarkingFrame.Of(Build(Piece(side, angle), spline));
            Assert.IsNotNull(frame);
            var set = definition.Markings;
            // Across the side road at its give-way row, across the main road at the end of arm 1, and between two points on arm 2.
            foreach (var arm in new[] { 2, 1 })
            {
                var row = frame.ArmAnchors.Where(anchor => anchor.Arm == arm && anchor.Row == 1).OrderBy(anchor => anchor.Lateral).ToList();
                set.Lines.Add(new OmsiMarkingLine { From = row.Last().Key, To = row.First().Key, Style = OmsiMarkingStyle.SharkTeeth });
            }
            set.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 2, Along = 6.0, Across = -2.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 2, Along = 6.0, Across = 2.0 });
            set.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p11", Style = OmsiMarkingStyle.SharkTeeth });

            var model = Build(definition, spline);

            var built = OmsiRoadPieceMarkingFrame.Of(model);
            var anchors = OmsiJunctionMarkings.AllAnchors(built, set);
            var pieces = OmsiJunctionMarkings.Pieces(built, anchors, set.Lines);
            var total = 0;
            foreach (var piece in pieces)
            {
                var arm = piece.Line == 1 ? 1 : 2;
                foreach (var tooth in OmsiJunctionMarkings.ToothTriangles(built, anchors, set.Lines, piece))
                {
                    var middle = Middle(tooth[0], tooth[1]);
                    Assert.IsTrue(built.LocateOn(arm, middle[0], middle[1], out var baseAlong, out _));
                    Assert.IsTrue(built.LocateOn(arm, tooth[2][0], tooth[2][1], out var tipAlong, out _));
                    if (piece.Line == 0)
                    {
                        // The give-way row runs along the main carriageway's edge since the hand test of E7/E8, slanting across a side road
                        // that meets it at an angle: the tip lies 0.6 m from its base at right angles to the row, out along the arm, towards
                        // the traffic giving way.
                        Assert.AreEqual(0.6, Distance(middle, tooth[2]), 0.02, "line 0");
                        Assert.AreEqual(0.0, (tooth[2][0] - middle[0]) * (tooth[1][0] - tooth[0][0]) + (tooth[2][1] - middle[1]) * (tooth[1][1] - tooth[0][1]), 1e-6,
                            "line 0: the tip stands at right angles to the base");
                        Assert.Greater(tipAlong, baseAlong + 0.3, "line 0");
                    }
                    else
                    {
                        // The tip lies 0.6 m farther out along the arm than its base: away from the mouth, towards the traffic giving way.
                        Assert.AreEqual(baseAlong + 0.6, tipAlong, 0.02, "line " + piece.Line);
                    }
                    Assert.AreEqual(0.5, Distance(tooth[0], tooth[1]), 1e-6);
                    total++;
                }
            }
            Assert.Greater(total, 12);
            // The teeth are in the markings' white mesh, Lift above the surface as built.
            var mesh = model.Meshes.Single(each => each.Texture.StartsWith("MapWorks_marking_white", StringComparison.OrdinalIgnoreCase) &&
                                                   model.Generated.Files.ContainsKey("texture\\" + each.Texture));
            Assert.GreaterOrEqual(mesh.Triangles.Count, total * 3);
            AssertOnTheSurface(built, mesh, OmsiJunctionMarkings.Lift);
            Assert.IsFalse(model.Generated.Files.Keys.Any(key => key.IndexOf("marking_red", StringComparison.OrdinalIgnoreCase) >= 0));
            // The piece's file keeps the teeth.
            var written = OmsiRoadPieceDefinition.Parse(model.Generated.Sco);
            Assert.IsTrue(written.Markings.Lines.All(line => line.Style == OmsiMarkingStyle.SharkTeeth));
            Assert.AreEqual(3, written.Markings.Lines.Count);
        }

        [Test]
        public void ARoadPieceFillsARedAreaOnItsSurfaceAndWritesTheRedTextureIntoItsFolder()
        {
            var spline = Spline(100, 150, 1, 6);
            var definition = Piece(OmsiRoadPieceSide.Right, 90);
            var set = definition.Markings;
            set.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 1, Along = 8.0, Across = -2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 1, Along = 8.0, Across = 2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p12", Arm = 1, Along = 16.0, Across = 2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p13", Arm = 1, Along = 16.0, Across = -2.5 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red, Angle = 12.5 };
            area.Corners.AddRange(new[] { "p10", "p11", "p12", "p13" });
            set.Areas.Add(area);
            set.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p11", Style = OmsiMarkingStyle.CycleCrossing });

            var model = Build(definition, spline);

            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var red = model.Meshes.Single(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture);
            Assert.AreSame(red, model.Meshes.Last(), "red after the white markings");
            Assert.IsTrue(model.Generated.Files.ContainsKey("texture\\" + OmsiJunctionMarkings.RedTexture));
            // Worn after the piece's seed (OmsiMarkingWear.SeedOf); it was the plain picture (PlainMarkingBitmap) before.
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.RedTexture, OmsiMarkingWear.SeedOf(definition)),
                model.Generated.Files["texture\\" + OmsiJunctionMarkings.RedTexture]);
            StringAssert.Contains(OmsiJunctionMarkings.RedTexture, model.Generated.Model);
            AssertOnTheSurface(frame, red, OmsiJunctionMarkings.SolidLift);
            // The area as the frame outlines it, filled once: 5 m by 8 m along the bend, near enough.
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);
            var outline = OmsiJunctionMarkings.Outline(frame, anchors, set.Lines, area);
            Assert.AreEqual(Math.Abs(SignedArea(outline)), CoveredArea(red), 1e-6);
            Assert.AreEqual(40.0, CoveredArea(red), 1.0);

            // The piece's file keeps the red area, its angle and the cycle crossing.
            var written = OmsiRoadPieceDefinition.Parse(model.Generated.Sco);
            var read = written.Markings.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.Red, read.Fill);
            Assert.AreEqual(12.5, read.Angle);
            CollectionAssert.AreEqual(area.Corners, read.Corners);
            Assert.AreEqual(OmsiMarkingStyle.CycleCrossing, written.Markings.Lines.Single().Style);
            CollectionAssert.AreEqual(set.WriteLines(OmsiMarkingPrefixes.Piece), written.Markings.WriteLines(OmsiMarkingPrefixes.Piece));
        }

        [Test]
        public void ALongRedStripAlongTheBendOfARoadPieceFollowsItsSurfaceThroughout()
        {
            // 30 m by 1.5 m over the crown of the main road, on a bend whose gradient climbs from 1 % to 6 %.
            var spline = Spline(100, 150, 1, 6);
            var definition = Piece(OmsiRoadPieceSide.Right, 90);
            var set = definition.Markings;
            set.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 1, Along = 2.0, Across = -0.75 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 1, Along = 2.0, Across = 0.75 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p12", Arm = 1, Along = 32.0, Across = 0.75 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p13", Arm = 1, Along = 32.0, Across = -0.75 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
            area.Corners.AddRange(new[] { "p10", "p11", "p12", "p13" });
            set.Areas.Add(area);

            var model = Build(definition, spline);

            var frame = OmsiRoadPieceMarkingFrame.Of(model);
            var red = model.Meshes.Single(mesh => mesh.Texture == OmsiJunctionMarkings.RedTexture);
            AssertOnTheSurface(frame, red, OmsiJunctionMarkings.SolidLift);
            // Not only its points: the middle of every triangle lies on the surface as well, so no stretch of it sinks.
            for (var index = 0; index < red.Triangles.Count; index += 3)
            {
                double x = 0.0, height = 0.0, y = 0.0;
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = red.Triangles[index + corner] * 3;
                    x += red.Positions[vertex] / 3.0;
                    height += red.Positions[vertex + 1] / 3.0;
                    y += red.Positions[vertex + 2] / 3.0;
                }
                var surface = frame.SurfaceHeight(x, y);
                Assert.IsTrue(surface.HasValue);
                Assert.AreEqual(surface.Value + OmsiJunctionMarkings.SolidLift, height, 0.005, "triangle at (" + x + ", " + y + ")");
            }
            var outline = OmsiJunctionMarkings.Outline(frame, OmsiJunctionMarkings.AllAnchors(frame, set), set.Lines, area);
            Assert.AreEqual(Math.Abs(SignedArea(outline)), CoveredArea(red), 1e-6);
            Assert.AreEqual(45.0, CoveredArea(red), 1.0);
            AssertFillsEvenOdd(outline, red);
        }
    }
}
