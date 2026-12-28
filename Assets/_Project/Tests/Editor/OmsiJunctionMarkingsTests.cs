using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiJunctionMarkingsTests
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

        private string installation;

        [SetUp]
        public void CreateInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-markings-" + Guid.NewGuid().ToString("N"));
            var textures = Path.Combine(installation, "Splines", "Test", "texture");
            Directory.CreateDirectory(textures);
            File.WriteAllText(Path.Combine(installation, "Splines", "Test", "road.sli"), Profile);
            File.WriteAllBytes(Path.Combine(textures, "side.bmp"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(textures, "asphalt.bmp"), new byte[] { 2 });
        }

        [TearDown]
        public void RemoveInstallation()
        {
            if (Directory.Exists(installation))
                Directory.Delete(installation, true);
        }

        /// <summary>A T junction: arm 0 forward, arm 1 east and arm 2 west, each 12 m long with its mouth at 10 m.</summary>
        private static List<OmsiJunctionArm> Tee()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), ProfilePath);
            return new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm { HeadingDegrees = heading, ProfilePath = ProfilePath, Profile = profile }).ToList();
        }

        [Test]
        public void AnchorsSitOnTheCarriagewayEdgesAndLaneBoundariesOfEachArm()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);

            var anchors = OmsiJunctionMarkings.Anchors(layout);

            // Three across each arm (two edges and the boundary between the lanes), at its end and at its mouth.
            Assert.AreEqual(3 * 2 * 3, anchors.Count);
            var east = anchors.Where(anchor => anchor.Arm == 1 && anchor.Row == 0).OrderBy(anchor => anchor.Index).ToList();
            CollectionAssert.AreEqual(new[] { "edge", "lane", "edge" }, east.Select(anchor => anchor.Kind));
            // Leaving east, the left edge lies north.
            Assert.AreEqual(12.0, east[0].X, 1e-9);
            Assert.AreEqual(4.0, east[0].Y, 1e-9);
            Assert.AreEqual(0.0, east[1].Y, 1e-9);
            Assert.AreEqual(-4.0, east[2].Y, 1e-9);
            Assert.AreEqual(0.1, east[1].Height, 1e-9);
            Assert.AreEqual(270.0, east[1].InwardDegrees, 1e-9);
            Assert.AreEqual("1.0.1", east[1].Key);
            var mouth = anchors.Single(anchor => anchor.Key == "1.1.1");
            Assert.AreEqual(10.0, mouth.X, 1e-9);
        }

        [Test]
        public void LinesRunStraightAcrossAndCurveLikeACircleRoundACorner()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));

            // East to west along the main road: straight through the centre.
            var through = OmsiJunctionMarkings.Path(anchors, new OmsiMarkingLine { From = "1.0.1", To = "2.0.1" });
            Assert.IsTrue(through.All(point => Math.Abs(point[1]) < 1e-9));
            Assert.AreEqual(12.0, through.First()[0], 1e-9);
            Assert.AreEqual(-12.0, through.Last()[0], 1e-9);

            // From the forward arm round to the east arm: close to a quarter circle about (12, 12) through both anchors.
            var corner = OmsiJunctionMarkings.Path(anchors, new OmsiMarkingLine { From = "0.0.1", To = "1.0.1" });
            var middle = corner[corner.Count / 2];
            Assert.AreEqual(12.0, Math.Sqrt((middle[0] - 12.0) * (middle[0] - 12.0) + (middle[1] - 12.0) * (middle[1] - 12.0)), 0.05);

            // Across one arm, such as a stop line, always straight.
            var stop = OmsiJunctionMarkings.Path(anchors, new OmsiMarkingLine { From = "0.1.0", To = "0.1.1", Curvature = 0.5 });
            Assert.AreEqual(2, stop.Count);
            // A missing anchor gives no line.
            Assert.IsNull(OmsiJunctionMarkings.Path(anchors, new OmsiMarkingLine { From = "0.1.0", To = "5.0.1" }));
        }

        [Test]
        public void MarkingsAreBuiltIntoTheJunctionAndReadBackFromItsFile()
        {
            var markings = new List<OmsiMarkingLine>
            {
                new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine },
                new OmsiMarkingLine { From = "0.1.0", To = "0.1.1", Style = OmsiMarkingStyle.StopLine, Curvature = 0 },
                new OmsiMarkingLine { From = "0.0.0", To = "1.0.0", Style = OmsiMarkingStyle.YellowBoundary, Curvature = 0.25 }
            };

            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Marked", markings);

            StringAssert.Contains("MapWorks markings: 1.0.1-2.0.1 laneline auto; 0.1.0-0.1.1 stop 0; 0.0.0-1.0.0 yellowboundary 0.25", made.Sco);
            StringAssert.Contains(OmsiJunctionMarkings.WhiteTexture, made.Model);
            StringAssert.Contains(OmsiJunctionMarkings.YellowTexture, made.Model);
            Assert.IsTrue(made.Files.ContainsKey(@"texture\" + OmsiJunctionMarkings.WhiteTexture));
            Assert.IsTrue(OmsiImageReader.TryDecode(made.Files[@"texture\" + OmsiJunctionMarkings.WhiteTexture], out var white));
            // Since the markings wear (OmsiMarkingWear) the texture is worn and as large as the wear's; it was 8 pixels of plain white before.
            Assert.AreEqual(OmsiMarkingWear.Size, white.Width);

            var assetPath = OmsiGeneratedObjectStore.Write(installation, "Test", "Marked", made);
            Assert.IsTrue(File.Exists(Path.Combine(installation, Path.GetDirectoryName(assetPath), "texture", OmsiJunctionMarkings.YellowTexture)));
            var back = OmsiGeneratedJunction.Read(installation, assetPath, path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
            Assert.AreEqual(3, back.Markings.Count);
            Assert.AreEqual(OmsiMarkingStyle.StopLine, back.Markings[1].Style);
            Assert.AreEqual(0.0, back.Markings[1].Curvature);
            Assert.IsNull(back.Markings[0].Curvature);
            Assert.AreEqual(0.25, back.Markings[2].Curvature);
            Assert.AreEqual(3, back.Arms.Count);
            // The seed of the wear comes back, and the textures are worn after it.
            Assert.IsTrue(back.Wear.HasValue);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.WhiteTexture, back.Wear.Value),
                made.Files[@"texture\" + OmsiJunctionMarkings.WhiteTexture]);
        }

        [Test]
        public void StripsLieJustAboveTheCarriagewayWithStrokesAlongTheLine()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var anchors = OmsiJunctionMarkings.Anchors(layout);
            var meshes = new List<OmsiGeneratedMesh>();

            // 24 m of lane line: strokes at 0-3, 9-12 and 18-21 m.
            OmsiJunctionMarkings.AddMeshes(anchors, new[] { new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine } }, meshes);

            var mesh = meshes.Single();
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, mesh.Texture);
            var xs = new List<double>();
            for (var index = 0; index < mesh.Positions.Count; index += 3)
            {
                Assert.AreEqual(0.1 + OmsiJunctionMarkings.Lift, mesh.Positions[index + 1], 1e-9);
                Assert.AreEqual(0.06, Math.Abs(mesh.Positions[index + 2]), 1e-9);
                xs.Add(mesh.Positions[index]);
            }
            Assert.IsTrue(xs.Any(x => Math.Abs(x - 9.0) < 1e-6) && xs.Any(x => Math.Abs(x - 3.0) < 1e-6));
            Assert.IsFalse(xs.Any(x => x < 8.99 && x > 3.01));
            // Every triangle faces up.
            for (var index = 0; index < mesh.Triangles.Count; index += 3)
            {
                double X(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3];
                double Z(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3 + 2];
                Assert.Greater((Z(1) - Z(0)) * (X(2) - X(0)) - (X(1) - X(0)) * (Z(2) - Z(0)), 0.0);
            }
        }

        [Test]
        public void CrossingLinesFallIntoPiecesThatCanBeHiddenOrRestyledAndGiveAnchors()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            // East to west through the centre, and from the forward arm round to the right edge of the east arm, crossing it.
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine };
            var turn = new OmsiMarkingLine { From = "0.0.1", To = "1.0.2", Style = OmsiMarkingStyle.LaneBoundary };
            var lines = new List<OmsiMarkingLine> { through, turn };

            var anchors = OmsiJunctionMarkings.AllAnchors(layout, lines);

            var crossing = anchors.Single(anchor => anchor.IsCrossing);
            Assert.AreEqual("x0.0.1~1.0.2~1.0.1~2.0.1~0", crossing.Key);
            Assert.AreEqual(0.0, crossing.Y, 0.02);
            Assert.Greater(crossing.X, 0.0);
            var pieces = OmsiJunctionMarkings.Pieces(anchors, lines);
            Assert.AreEqual(2, pieces.Count(piece => piece.Line == 0));
            Assert.AreEqual(2, pieces.Count(piece => piece.Line == 1));
            // The through line's pieces meet at the crossing, 12 m minus its x from the east end.
            Assert.AreEqual(12.0 - crossing.X, pieces.First(piece => piece.Line == 0).To, 0.05);

            // The western piece hidden, the eastern one a stop line: nothing is drawn west of the crossing.
            through.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.75, Hidden = true });
            through.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.1, Style = OmsiMarkingStyle.StopLine });
            pieces = OmsiJunctionMarkings.Pieces(anchors, lines);
            Assert.IsTrue(pieces.Single(piece => piece.Line == 0 && piece.Middle > 0.5).Hidden);
            Assert.AreEqual(OmsiMarkingStyle.StopLine, pieces.Single(piece => piece.Line == 0 && piece.Middle < 0.5).Style);
            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(OmsiJunctionMarkings.Anchors(layout), lines, meshes);
            var mesh = meshes.Single();
            for (var index = 0; index < mesh.Positions.Count; index += 3)
                Assert.Greater(mesh.Positions[index], -0.5);

            // A line from the crossing is straight, and the settings survive the .sco.
            var fromCrossing = new OmsiMarkingLine { From = crossing.Key, To = "2.0.0", Style = OmsiMarkingStyle.EdgeLine };
            Assert.AreEqual(2, OmsiJunctionMarkings.Path(anchors, fromCrossing).Count);
            lines.Add(fromCrossing);
            var back = OmsiJunctionMarkings.Read(OmsiJunctionMarkings.Write(lines));
            Assert.AreEqual(3, back.Count);
            Assert.AreEqual(crossing.Key, back[2].From);
            Assert.AreEqual(2, back[0].Pieces.Count);
            Assert.IsTrue(back[0].Pieces[0].Hidden);
            Assert.IsNull(back[0].Pieces[0].Style);
            Assert.AreEqual(OmsiMarkingStyle.StopLine, back[0].Pieces[1].Style);
            Assert.IsFalse(back[0].Pieces[1].Hidden);
        }

        [Test]
        public void TheSuggestionFollowsTheRightOfWay()
        {
            var arms = Tee();
            // East and west are the main road; the side road comes in from the north.
            arms[0].Main = true;
            arms[1].Main = true;

            var lines = OmsiJunctionMarkings.Suggest(OmsiJunctionLayout.Build(arms, null));

            Assert.AreEqual(3, lines.Count);
            var through = lines.Single(line => line.Style == OmsiMarkingStyle.LaneLine);
            CollectionAssert.AreEquivalent(new[] { "1.0.1", "2.0.1" }, new[] { through.From, through.To });
            // The broken edge line runs along the north side of the main road, across the mouth of the side road.
            var edge = lines.Single(line => line.Style == OmsiMarkingStyle.BrokenEdgeLine);
            CollectionAssert.AreEquivalent(new[] { "1.0.0", "2.0.2" }, new[] { edge.From, edge.To });
            // The give-way line covers the lane coming in, left of the side road's centre as seen leaving it.
            var giveWay = lines.Single(line => line.Style == OmsiMarkingStyle.GiveWayLine);
            CollectionAssert.AreEquivalent(new[] { "0.1.0", "0.1.1" }, new[] { giveWay.From, giveWay.To });

            // Without a main road every arm gets a stop line.
            var equal = OmsiJunctionMarkings.Suggest(OmsiJunctionLayout.Build(Tee(), null));
            Assert.AreEqual(3, equal.Count(line => line.Style == OmsiMarkingStyle.StopLine));

            // Lanes narrower than the carriageway, as on many OMSI roads, still find the edge beyond them.
            var narrow = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile.Replace("-2\r\n0.1\r\n3.6", "-1.2\r\n0.1\r\n2").Replace("\r\n2\r\n0.1\r\n3.6", "\r\n1.2\r\n0.1\r\n2")),
                ProfilePath);
            var narrowArms = new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = ProfilePath, Profile = narrow, Main = heading != 0.0
            }).ToList();
            var narrowGiveWay = OmsiJunctionMarkings.Suggest(OmsiJunctionLayout.Build(narrowArms, null)).Single(line => line.Style == OmsiMarkingStyle.GiveWayLine);
            CollectionAssert.AreEquivalent(new[] { "0.1.0", "0.1.1" }, new[] { narrowGiveWay.From, narrowGiveWay.To });
        }

        [Test]
        public void APedestrianCrossingAcrossAnArmLiesInTheArmAsBarsAlongTheTraffic()
        {
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            var meshes = new List<OmsiGeneratedMesh>();

            // Across the east arm at its mouth (x = 10), from its north edge to its south edge, 8 m.
            OmsiJunctionMarkings.AddMeshes(anchors, new[] { new OmsiMarkingLine { From = "1.1.0", To = "1.1.2", Style = OmsiMarkingStyle.Crosswalk } }, meshes);

            var mesh = meshes.Single();
            var points = Enumerable.Range(0, mesh.Positions.Count / 3).Select(index => new[] { mesh.Positions[index * 3], mesh.Positions[index * 3 + 2] }).ToList();
            // 4 m long into the arm, away from the junction.
            Assert.AreEqual(10.0, points.Min(point => point[0]), 1e-6);
            Assert.AreEqual(14.0, points.Max(point => point[0]), 1e-6);
            // Eight bars of 0.5 m, 0.5 m apart, the first at the north edge.
            Assert.AreEqual(8 * 4, points.Count);
            Assert.AreEqual(4.0, points.Max(point => point[1]), 1e-6);
            Assert.IsTrue(points.Any(point => Math.Abs(point[1] - 3.5) < 1e-6));
            Assert.IsFalse(points.Any(point => point[1] < 3.49 && point[1] > 3.01));
        }

        [Test]
        public void AnAreaIsHatchedWithinItsOutlineAndFollowsTheLinesRoundIt()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var anchors = OmsiJunctionMarkings.Anchors(layout);
            // The east arm between its end and its mouth: 2 m by 8 m.
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "1.0.0", "1.0.2", "1.1.2", "1.1.0" });
            var meshes = new List<OmsiGeneratedMesh>();

            OmsiJunctionMarkings.AddMeshes(anchors, new OmsiMarkingLine[0], meshes, new[] { area });

            var mesh = meshes.Single();
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, mesh.Texture);
            var covered = 0.0;
            for (var index = 0; index < mesh.Triangles.Count; index += 3)
            {
                double X(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3];
                double Z(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3 + 2];
                var up = (Z(1) - Z(0)) * (X(2) - X(0)) - (X(1) - X(0)) * (Z(2) - Z(0));
                Assert.Greater(up, 0.0);
                covered += up / 2.0;
            }
            for (var index = 0; index < mesh.Positions.Count; index += 3)
            {
                Assert.That(mesh.Positions[index], Is.InRange(10.0 - 1e-6, 12.0 + 1e-6));
                Assert.That(mesh.Positions[index + 2], Is.InRange(-4.0 - 1e-6, 4.0 + 1e-6));
                Assert.AreEqual(0.1 + OmsiJunctionMarkings.AreaLift, mesh.Positions[index + 1], 1e-9);
            }
            // Stripes of 0.5 m with 1 m between cover about a third of the 16 m².
            Assert.That(covered, Is.InRange(16.0 / 3.0 - 1.0, 16.0 / 3.0 + 1.0));
            // The stripes run at 45° to the longest side, which runs north to south.
            Assert.AreEqual(-45.0, OmsiJunctionMarkings.StripeDegrees(anchors, area), 1e-9);

            // A side between two corners on a line follows it: here the quarter circle about (12, 12) round the corner.
            var corner = new OmsiMarkingLine { From = "0.0.2", To = "1.0.0", Style = OmsiMarkingStyle.EdgeLine };
            var round = new OmsiMarkingArea();
            round.Corners.AddRange(new[] { "0.0.2", "1.0.0", "1.0.1" });
            var outline = OmsiJunctionMarkings.Outline(anchors, new[] { corner }, round);
            Assert.Greater(outline.Count, 6);
            var middle = outline[outline.Count / 3];
            Assert.AreEqual(8.0, Math.Sqrt((middle[0] - 12.0) * (middle[0] - 12.0) + (middle[1] - 12.0) * (middle[1] - 12.0)), 0.05);
            // Without the line it runs straight, and a missing corner gives none.
            Assert.AreEqual(3, OmsiJunctionMarkings.Outline(anchors, new OmsiMarkingLine[0], round).Count);
            round.Corners.Add("7.0.0");
            Assert.IsNull(OmsiJunctionMarkings.Outline(anchors, new[] { corner }, round));
        }

        [Test]
        public void AreasAreBuiltIntoTheJunctionAndReadBackFromItsFile()
        {
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.YellowHatched, Angle = -30.0 };
            area.Corners.AddRange(new[] { "1.0.0", "1.0.2", "x0.0.1~1.0.2~1.0.1~2.0.1~0" });

            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Areas", null, new[] { area });

            StringAssert.Contains("MapWorks marking areas: yellowhatched -30 1.0.0,1.0.2,x0.0.1~1.0.2~1.0.1~2.0.1~0", made.Sco);
            StringAssert.DoesNotContain("MapWorks markings:", made.Sco);
            var assetPath = OmsiGeneratedObjectStore.Write(installation, "Test", "Areas", made);
            var back = OmsiGeneratedJunction.Read(installation, assetPath, path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
            Assert.AreEqual(0, back.Markings.Count);
            var read = back.Areas.Single();
            Assert.AreEqual(OmsiMarkingFill.YellowHatched, read.Fill);
            Assert.AreEqual(-30.0, read.Angle);
            CollectionAssert.AreEqual(area.Corners, read.Corners);
        }

        [Test]
        public void ArrowsLieInTheirLanePointingTheWayTheLaneRuns()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var anchors = OmsiJunctionMarkings.Anchors(layout);

            // East of the mouth of the east arm (x = 10): north of its centre the lane coming in, south the one going out.
            var lane = OmsiJunctionMarkings.LaneAt(anchors, 13.0, 2.0, 12.0);
            CollectionAssert.AreEqual(new[] { "1.1.0", "1.1.1" }, lane.Select(anchor => anchor.Key));
            Assert.IsTrue(OmsiJunctionMarkings.RunsIn(layout, lane[0], lane[1]));
            var outbound = OmsiJunctionMarkings.LaneAt(anchors, 13.0, -2.0, 12.0);
            CollectionAssert.AreEqual(new[] { "1.1.1", "1.1.2" }, outbound.Select(anchor => anchor.Key));
            Assert.IsFalse(OmsiJunctionMarkings.RunsIn(layout, outbound[0], outbound[1]));
            Assert.IsNull(OmsiJunctionMarkings.LaneAt(anchors, 30.0, 2.0, 12.0));

            // A left arrow coming in 1 m behind the mouth: it ends at x = 11 and turns south, to the left of westward traffic.
            var meshes = new List<OmsiGeneratedMesh>();
            var left = new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = OmsiMarkingArrowKind.Left };
            OmsiJunctionMarkings.AddMeshes(anchors, new OmsiMarkingLine[0], meshes, null, new[] { left });
            var mesh = meshes.Single();
            var xs = Enumerable.Range(0, mesh.Positions.Count / 3).Select(index => mesh.Positions[index * 3]).ToList();
            var ys = Enumerable.Range(0, mesh.Positions.Count / 3).Select(index => mesh.Positions[index * 3 + 2]).ToList();
            Assert.AreEqual(16.0, xs.Max(), 1e-6);
            Assert.Greater(xs.Min(), 11.0 - 1e-6);
            Assert.AreEqual(2.0 - 1.0, ys.Min(), 1e-6);
            Assert.AreEqual(2.0 + 0.185, ys.Max(), 1e-6);
            for (var index = 0; index < mesh.Positions.Count; index += 3)
                Assert.AreEqual(0.1 + OmsiJunctionMarkings.Lift, mesh.Positions[index + 1], 1e-9);
            for (var index = 0; index < mesh.Triangles.Count; index += 3)
            {
                double X(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3];
                double Z(int vertex) => mesh.Positions[mesh.Triangles[index + vertex] * 3 + 2];
                Assert.Greater((Z(1) - Z(0)) * (X(2) - X(0)) - (X(1) - X(0)) * (Z(2) - Z(0)), 0.0);
            }

            // Straight on, out of the junction: from 1 m behind the mouth away from it, the tip at x = 16.
            var straight = new OmsiMarkingArrow { From = "1.1.1", To = "1.1.2", Kind = OmsiMarkingArrowKind.Straight, Outward = true };
            var outline = OmsiJunctionMarkings.ArrowOutlines(anchors, straight);
            Assert.AreEqual(1, outline.Count);
            Assert.AreEqual(16.0, outline[0].Max(point => point[0]), 1e-6);
            Assert.AreEqual(11.0, outline[0][0][0], 1e-6);
            Assert.AreEqual(-2.0 + 0.185, outline[0][0][1], 1e-6);
            Assert.AreEqual(outline[0][0][1], outline[0][outline[0].Count - 1][1], 1e-9);
        }

        [Test]
        public void ArrowsAreShapedLikeGermanDirectionArrows()
        {
            // Straight on: the shaft narrows from 0.37 m at the tail to 0.2 m under a head 0.77 m wide, the tip at 5 m.
            var straight = OmsiJunctionMarkings.ArrowShape(OmsiMarkingArrowKind.Straight).Single();
            Assert.AreEqual(0.37, straight[1][0] - straight[0][0], 1e-6);
            Assert.AreEqual(0.77, straight.Max(point => point[0]) - straight.Min(point => point[0]), 1e-6);
            Assert.AreEqual(5.0, straight.Max(point => point[1]), 1e-6);

            // A turn alone is the shaft bent into a hook, its tall head a metre out; to the left it is the mirror image.
            var right = OmsiJunctionMarkings.ArrowShape(OmsiMarkingArrowKind.Right).Single();
            var left = OmsiJunctionMarkings.ArrowShape(OmsiMarkingArrowKind.Left).Single();
            Assert.AreEqual(1.0, right.Max(point => point[0]), 1e-6);
            Assert.AreEqual(-1.0, left.Min(point => point[0]), 1e-6);
            Assert.Less(right.Max(point => point[1]), 5.0);
            Assert.Greater(right.Max(point => point[1]) - right.Where(point => point[0] > 0.41).Min(point => point[1]), 2.0);

            // Beside straight on, the turn branches off lower with a smaller head.
            var parts = OmsiJunctionMarkings.ArrowShape(OmsiMarkingArrowKind.StraightRight);
            Assert.AreEqual(2, parts.Count);
            var tip = parts[1].OrderByDescending(point => point[0]).First();
            Assert.AreEqual(1.055, tip[0], 1e-6);
            Assert.AreEqual(2.05, tip[1], 1e-6);

            // The lines shown are the border of the whole arrow: on each a centimetre one way is paint, the other way road.
            var anchors = OmsiJunctionMarkings.Anchors(OmsiJunctionLayout.Build(Tee(), null));
            foreach (var kind in new[] { OmsiMarkingArrowKind.StraightRight, OmsiMarkingArrowKind.LeftRight, OmsiMarkingArrowKind.All })
            {
                var shape = OmsiJunctionMarkings.ArrowShape(kind);
                // Coming in on the east arm, 1 m behind its mouth: the tail at x = 16, pointing west, its right to the north.
                var lines = OmsiJunctionMarkings.ArrowOutlines(anchors, new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = kind });
                Assert.IsNotEmpty(lines);
                bool PaintedAt(double x, double y) => Painted(shape, y - 2.0, 16.0 - x);
                foreach (var line in lines)
                    for (var index = 0; index + 1 < line.Count; index++)
                    {
                        var a = line[index];
                        var b = line[index + 1];
                        var length = Math.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]));
                        var x = (a[0] + b[0]) / 2.0;
                        var y = (a[1] + b[1]) / 2.0;
                        var sideX = (b[1] - a[1]) / length * 0.01;
                        var sideY = -(b[0] - a[0]) / length * 0.01;
                        Assert.AreNotEqual(PaintedAt(x + sideX, y + sideY), PaintedAt(x - sideX, y - sideY), kind + " at " + x + ", " + y);
                    }
            }
        }

        private static bool Painted(List<List<double[]>> parts, double x, double y)
        {
            foreach (var ring in parts)
            {
                var inside = false;
                for (int index = 0, previous = ring.Count - 1; index < ring.Count; previous = index++)
                    if (ring[index][1] > y != ring[previous][1] > y &&
                        x < (ring[previous][0] - ring[index][0]) * (y - ring[index][1]) / (ring[previous][1] - ring[index][1]) + ring[index][0])
                        inside = !inside;
                if (inside)
                    return true;
            }
            return false;
        }

        [Test]
        public void ArrowsAreBuiltIntoTheJunctionAndReadBackFromItsFile()
        {
            var arrows = new[]
            {
                new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = OmsiMarkingArrowKind.StraightLeft, Distance = 2.5 },
                new OmsiMarkingArrow { From = "1.1.1", To = "1.1.2", Kind = OmsiMarkingArrowKind.All, Outward = true }
            };

            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Arrows", null, null, arrows);

            StringAssert.Contains("MapWorks marking arrows: 1.1.0~1.1.1 straightleft 2.5; 1.1.1~1.1.2 all 1 out", made.Sco);
            StringAssert.Contains(OmsiJunctionMarkings.WhiteTexture, made.Model);
            var assetPath = OmsiGeneratedObjectStore.Write(installation, "Test", "Arrows", made);
            var back = OmsiGeneratedJunction.Read(installation, assetPath, path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
            Assert.AreEqual(2, back.Arrows.Count);
            Assert.AreEqual(OmsiMarkingArrowKind.StraightLeft, back.Arrows[0].Kind);
            Assert.AreEqual(2.5, back.Arrows[0].Distance);
            Assert.IsFalse(back.Arrows[0].Outward);
            Assert.AreEqual("1.1.2", back.Arrows[1].To);
            Assert.IsTrue(back.Arrows[1].Outward);
            Assert.AreEqual(0, back.Areas.Count);
        }

        [Test]
        public void TheJunctionFrameGivesTheAnchorsReachAndLanesOfItsLayout()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);

            var frame = new OmsiJunctionMarkingFrame(layout);

            Assert.AreSame(layout, frame.Layout);
            Assert.AreEqual(3, frame.ArmCount);
            // Arm by arm, the end before the mouth, each left to right.
            var keys = new List<string>();
            for (var arm = 0; arm < 3; arm++)
                for (var row = 0; row < 2; row++)
                    for (var index = 0; index < 3; index++)
                        keys.Add(arm + "." + row + "." + index);
            CollectionAssert.AreEqual(keys, frame.ArmAnchors.Select(anchor => anchor.Key));
            // Arm 0 runs north: its left edge lies west, 12 m out at its end.
            var northEnd = frame.ArmAnchors[0];
            Assert.AreEqual(-4.0, northEnd.X, 1e-9);
            Assert.AreEqual(12.0, northEnd.Y, 1e-9);
            Assert.AreEqual(0.1, northEnd.Height, 1e-9);
            Assert.AreEqual(180.0, northEnd.InwardDegrees, 1e-9);
            Assert.AreEqual("edge", northEnd.Kind);
            // Arm 2 runs west: the right edge at its mouth lies north, 10 m out.
            var westMouth = frame.ArmAnchors.Single(anchor => anchor.Key == "2.1.2");
            Assert.AreEqual(-10.0, westMouth.X, 1e-9);
            Assert.AreEqual(4.0, westMouth.Y, 1e-9);
            Assert.AreEqual(450.0, westMouth.InwardDegrees, 1e-9);
            Assert.AreEqual("lane", frame.ArmAnchors.Single(anchor => anchor.Key == "1.1.1").Kind);
            // A junction is flat and its lines take the usual ways.
            Assert.IsNull(frame.Route(frame.ArmAnchors[0], frame.ArmAnchors[7]));
            Assert.IsNull(frame.SurfaceHeight(3.0, 4.0));
            // Arms no longer than their mouth and the extension let arrows lie 15 m beyond the mouth.
            for (var arm = 0; arm < frame.ArmCount; arm++)
                Assert.AreEqual(15.0, frame.ArrowReach(arm), 1e-9);
            var lane = OmsiJunctionMarkings.LaneAt(frame, frame.ArmAnchors, 13.0, 2.0);
            CollectionAssert.AreEqual(new[] { "1.1.0", "1.1.1" }, lane.Select(anchor => anchor.Key));
            Assert.IsTrue(frame.RunsIn(lane[0], lane[1]));
            var outbound = OmsiJunctionMarkings.LaneAt(frame, frame.ArmAnchors, 13.0, -2.0);
            Assert.IsFalse(frame.RunsIn(outbound[0], outbound[1]));
            Assert.Throws<ArgumentNullException>(() => new OmsiJunctionMarkingFrame(null));
            Assert.Throws<ArgumentNullException>(() => OmsiJunctionMarkings.AddMeshes((IOmsiMarkingFrame)null, new OmsiMarkingLine[0], new List<OmsiGeneratedMesh>()));
        }

        [Test]
        public void TheJunctionFrameKeepsTheAnchorsAndArmCountItTookFirst()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var anchors = frame.ArmAnchors;

            layout.Arms.Add(layout.Arms[0]);

            Assert.AreSame(anchors, frame.ArmAnchors);
            Assert.AreEqual(3, frame.ArmCount);
            Assert.AreEqual(18, frame.ArmAnchors.Count);
            Assert.AreEqual(4, new OmsiJunctionMarkingFrame(layout).ArmCount);
        }

        [Test]
        public void MarkingsThroughTheJunctionFrameAreBuiltExactlyAsFromItsAnchors()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine };
            through.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.75, Style = OmsiMarkingStyle.YellowBoundary });
            var lines = new List<OmsiMarkingLine>
            {
                through,
                new OmsiMarkingLine { From = "0.0.1", To = "1.0.2", Style = OmsiMarkingStyle.DoubleBoundary, Curvature = 0.6 },
                new OmsiMarkingLine { From = "0.1.0", To = "0.1.2", Style = OmsiMarkingStyle.Crosswalk },
                new OmsiMarkingLine { From = "x0.0.1~1.0.2~1.0.1~2.0.1~0", To = "2.0.0", Style = OmsiMarkingStyle.BrokenEdgeLine },
                new OmsiMarkingLine { From = "0.0.0", To = "5.0.0", Style = OmsiMarkingStyle.EdgeLine }
            };
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.YellowHatched, Angle = 20.0 };
            area.Corners.AddRange(new[] { "1.0.0", "1.0.2", "x0.0.1~1.0.2~1.0.1~2.0.1~0" });
            var arrows = new[] { new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = OmsiMarkingArrowKind.StraightLeft, Distance = 2.0 } };

            var all = OmsiJunctionMarkings.AllAnchors(frame, lines);
            var fromFrame = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, lines, fromFrame, new[] { area }, arrows);

            var expected = OmsiJunctionMarkings.AllAnchors(layout, lines);
            CollectionAssert.AreEqual(expected.Select(anchor => anchor.Key), all.Select(anchor => anchor.Key));
            foreach (var line in lines)
            {
                var path = OmsiJunctionMarkings.Path(frame, all, line);
                var before = OmsiJunctionMarkings.Path(expected, line);
                Assert.AreEqual(before == null, path == null);
                if (path != null)
                    CollectionAssert.AreEqual(before.SelectMany(point => point), path.SelectMany(point => point));
            }
            var pieces = OmsiJunctionMarkings.Pieces(frame, all, lines);
            var piecesBefore = OmsiJunctionMarkings.Pieces(expected, lines);
            CollectionAssert.AreEqual(piecesBefore.Select(piece => piece.Line + " " + piece.From + " " + piece.To + " " + piece.Hidden + " " + piece.Style),
                pieces.Select(piece => piece.Line + " " + piece.From + " " + piece.To + " " + piece.Hidden + " " + piece.Style));
            CollectionAssert.AreEqual(OmsiJunctionMarkings.Outline(expected, lines, area).SelectMany(point => point),
                OmsiJunctionMarkings.Outline(frame, all, lines, area).SelectMany(point => point));
            var fromAnchors = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(OmsiJunctionMarkings.Anchors(layout), lines, fromAnchors, new[] { area }, arrows);
            Assert.AreEqual(2, fromFrame.Count);
            Assert.AreEqual(fromAnchors.Count, fromFrame.Count);
            for (var index = 0; index < fromFrame.Count; index++)
            {
                Assert.AreEqual(fromAnchors[index].Texture, fromFrame[index].Texture);
                CollectionAssert.AreEqual(fromAnchors[index].Positions, fromFrame[index].Positions);
                CollectionAssert.AreEqual(fromAnchors[index].Uvs, fromFrame[index].Uvs);
                CollectionAssert.AreEqual(fromAnchors[index].Triangles, fromFrame[index].Triangles);
            }
        }

        /// <summary>
        /// A frame over the T junction whose surface rises 5 cm per metre eastwards and whose lines between the east and the
        /// west arm run through a point 1 m north of the centre. It hands out the same route each time it is asked.
        /// </summary>
        private sealed class SlopedFrame : IOmsiMarkingFrame
        {
            private readonly OmsiJunctionMarkingFrame junction;

            public SlopedFrame(OmsiJunctionLayout layout)
            {
                junction = new OmsiJunctionMarkingFrame(layout);
            }

            public Dictionary<string, List<double[]>> Routes { get; } = new Dictionary<string, List<double[]>>();

            public int ArmCount => junction.ArmCount;
            public IReadOnlyList<OmsiMarkingAnchor> ArmAnchors => junction.ArmAnchors;

            public bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees) =>
                junction.Place(arm, along, across, out x, out y, out inwardDegrees);

            public IReadOnlyList<OmsiMarkingPlace> Places(int arm) => junction.Places(arm);

            public bool Locate(double x, double y, out int arm, out double along, out double across) =>
                junction.Locate(x, y, out arm, out along, out across);

            public bool LocateOn(int arm, double x, double y, out double along, out double across) =>
                junction.LocateOn(arm, x, y, out along, out across);

            public List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
            {
                if (from.IsCrossing || to.IsCrossing || from.Arm + to.Arm != 3 || from.Arm == to.Arm)
                    return null;
                var key = from.Key + "-" + to.Key;
                if (!Routes.TryGetValue(key, out var route))
                    Routes[key] = route = new List<double[]> { new[] { from.X, from.Y, from.Height }, new[] { 0.0, 1.0, 0.0 }, new[] { to.X, to.Y, to.Height } };
                return route;
            }

            public double? SurfaceHeight(double x, double y)
            {
                return x < -100.0 ? (double?)null : 0.1 + 0.05 * x;
            }

            public bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to)
            {
                return junction.RunsIn(from, to);
            }

            public double ArrowReach(int arm)
            {
                return junction.ArrowReach(arm);
            }

            public bool OnCarriageway(double x, double y, double reach)
            {
                return junction.OnCarriageway(x, y, reach);
            }

            public bool NearestEdge(double x, double y, double reach, out double edgeX, out double edgeY, out double directionX, out double directionY)
            {
                return junction.NearestEdge(x, y, reach, out edgeX, out edgeY, out directionX, out directionY);
            }
        }

        [Test]
        public void MarkingsFollowTheRouteAndLieOnTheSurfaceOfTheirFrame()
        {
            var frame = new SlopedFrame(OmsiJunctionLayout.Build(Tee(), null));
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };

            // The line takes the frame's route, each point on the surface.
            var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, through);
            Assert.AreEqual(3, path.Count);
            Assert.AreEqual(1.0, path[1][1], 1e-12);
            foreach (var point in path)
                Assert.AreEqual(0.1 + 0.05 * point[0], point[2], 1e-12);
            // Without a route, the usual curve, still on the surface.
            var corner = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, new OmsiMarkingLine { From = "0.0.1", To = "1.0.1" });
            Assert.Greater(corner.Count, 3);
            foreach (var point in corner)
                Assert.AreEqual(0.1 + 0.05 * point[0], point[2], 1e-12);

            // Strips, areas and arrows lie on the surface at every corner.
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "1.0.0", "1.0.2", "1.1.2", "1.1.0" });
            var arrow = new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = OmsiMarkingArrowKind.Straight };
            var lines = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, new[] { through }, lines);
            var areas = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, new OmsiMarkingLine[0], areas, new[] { area });
            var arrows = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, new OmsiMarkingLine[0], arrows, null, new[] { arrow });
            foreach (var (meshes, lift) in new[] { (lines, OmsiJunctionMarkings.Lift), (areas, OmsiJunctionMarkings.AreaLift), (arrows, OmsiJunctionMarkings.Lift) })
            {
                var mesh = meshes.Single();
                Assert.Greater(mesh.Positions.Count, 0);
                for (var index = 0; index < mesh.Positions.Count; index += 3)
                    Assert.AreEqual(0.1 + 0.05 * mesh.Positions[index] + lift, mesh.Positions[index + 1], 1e-9);
            }
            // The strip bends through the route's middle point.
            var strip = lines.Single();
            Assert.IsTrue(Enumerable.Range(0, strip.Positions.Count / 3).Any(index =>
                Math.Abs(strip.Positions[index * 3]) < 1e-9 && Math.Abs(strip.Positions[index * 3 + 2] - 1.0) < 0.1));

            // A line from the north arm into the east arm crosses the route on it, on the surface.
            var corner2 = new OmsiMarkingLine { From = "0.0.0", To = "1.0.2", Style = OmsiMarkingStyle.LaneLine };
            var crossing = OmsiJunctionMarkings.AllAnchors(frame, new List<OmsiMarkingLine> { through, corner2 }).Single(anchor => anchor.IsCrossing);
            Assert.Greater(crossing.X, 0.0);
            Assert.AreEqual(1.0 - crossing.X / 12.0, crossing.Y, 1e-9);
            Assert.AreEqual(0.1 + 0.05 * crossing.X, crossing.Height, 1e-9);
            // The side of an area between the two ends of the route follows it.
            var beside = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            beside.Corners.AddRange(new[] { "1.0.1", "2.0.1", "2.0.2", "1.0.0" });
            var outline = OmsiJunctionMarkings.Outline(frame, frame.ArmAnchors, new[] { through }, beside);
            Assert.IsTrue(outline.Any(point => Math.Abs(point[0]) < 1e-9 && Math.Abs(point[1] - 1.0) < 1e-9 && Math.Abs(point[2] - 0.1) < 1e-9));
            var sideMeshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, new[] { through }, sideMeshes, new[] { beside });
            var both = sideMeshes.Single();
            Assert.Greater(both.Positions.Count, lines.Single().Positions.Count);
            for (var index = 0; index < both.Positions.Count; index += 3)
            {
                var surface = 0.1 + 0.05 * both.Positions[index];
                var height = both.Positions[index + 1];
                Assert.IsTrue(Math.Abs(height - surface - OmsiJunctionMarkings.Lift) < 1e-9 || Math.Abs(height - surface - OmsiJunctionMarkings.AreaLift) < 1e-9,
                    "vertex " + index / 3 + " lies off the surface");
            }
        }

        [Test]
        public void TheMarkingsCopyARouteTheFrameHandsOutAgain()
        {
            var frame = new SlopedFrame(OmsiJunctionLayout.Build(Tee(), null));
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "1.0.1", "2.0.1", "2.0.2", "1.0.0" });

            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, new[] { through }, meshes, new[] { area });
            var path = OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, through);

            // The route stays as the frame gave it, without the surface's heights.
            var route = frame.Routes.Values.Single();
            Assert.AreEqual(3, route.Count);
            CollectionAssert.AreEqual(new[] { 12.0, 0.0, 0.1, 0.0, 1.0, 0.0, -12.0, 0.0, 0.1 }, route.SelectMany(point => point).Select(value => Math.Round(value, 9)));
            Assert.AreNotSame(route, path);
            for (var index = 0; index < route.Count; index++)
                Assert.AreNotSame(route[index], path[index]);
            Assert.AreEqual(0.1, path[1][2], 1e-12);
        }

        /// <summary>A frame over the T junction that gives one fixed route for every line between two arms.</summary>
        private sealed class FixedRouteFrame : IOmsiMarkingFrame
        {
            private readonly OmsiJunctionMarkingFrame junction;
            private readonly List<double[]> route;

            public FixedRouteFrame(OmsiJunctionLayout layout, List<double[]> route)
            {
                junction = new OmsiJunctionMarkingFrame(layout);
                this.route = route;
            }

            public int ArmCount => junction.ArmCount;
            public IReadOnlyList<OmsiMarkingAnchor> ArmAnchors => junction.ArmAnchors;

            public bool Place(int arm, double along, double across, out double x, out double y, out double inwardDegrees) =>
                junction.Place(arm, along, across, out x, out y, out inwardDegrees);

            public IReadOnlyList<OmsiMarkingPlace> Places(int arm) => junction.Places(arm);

            public bool Locate(double x, double y, out int arm, out double along, out double across) =>
                junction.Locate(x, y, out arm, out along, out across);

            public bool LocateOn(int arm, double x, double y, out double along, out double across) =>
                junction.LocateOn(arm, x, y, out along, out across);

            public List<double[]> Route(OmsiMarkingAnchor from, OmsiMarkingAnchor to) => route;
            public double? SurfaceHeight(double x, double y) => null;
            public bool RunsIn(OmsiMarkingAnchor from, OmsiMarkingAnchor to) => junction.RunsIn(from, to);
            public double ArrowReach(int arm) => junction.ArrowReach(arm);

            public bool OnCarriageway(double x, double y, double reach) => junction.OnCarriageway(x, y, reach);

            public bool NearestEdge(double x, double y, double reach, out double edgeX, out double edgeY, out double directionX, out double directionY) =>
                junction.NearestEdge(x, y, reach, out edgeX, out edgeY, out directionX, out directionY);
        }

        [Test]
        public void ARouteThatIsEmptyOrMissesItsAnchorsIsRefused()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };
            var routes = new[]
            {
                new List<double[]>(),
                new List<double[]> { new[] { 12.0, 0.0, 0.1 } },
                new List<double[]> { new[] { 12.0, 0.0, 0.1 }, new[] { -11.0, 0.0, 0.1 } },
                new List<double[]> { new[] { 12.0, 0.5, 0.1 }, new[] { -12.0, 0.0, 0.1 } },
                new List<double[]> { new[] { 12.0, 0.0 }, new[] { -12.0, 0.0 } }
            };

            foreach (var route in routes)
            {
                var frame = new FixedRouteFrame(layout, route);
                var error = Assert.Throws<InvalidOperationException>(() => OmsiJunctionMarkings.Path(frame, frame.ArmAnchors, through));
                StringAssert.Contains("1.0.1", error.Message);
                Assert.Throws<InvalidOperationException>(() => OmsiJunctionMarkings.AddMeshes(frame, new[] { through }, new List<OmsiGeneratedMesh>()));
            }
            // Within the tolerance a route is taken.
            var close = new FixedRouteFrame(layout, new List<double[]> { new[] { 12.0 + 5e-7, 0.0, 0.1 }, new[] { -12.0, -5e-7, 0.1 } });
            Assert.AreEqual(2, OmsiJunctionMarkings.Path(close, close.ArmAnchors, through).Count);
        }

        private const string MedianProfilePath = @"Splines\Test\median.sli";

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

        private static OmsiJunctionArm GoldenArm(double heading, bool median, bool main = false, bool mirrored = false, bool crossing = false)
        {
            var path = median ? MedianProfilePath : ProfilePath;
            return new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = path, Profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(median ? MedianProfile : Profile), path),
                Main = main, Mirrored = mirrored, Crossing = crossing ? new OmsiCrossing() : null
            };
        }

        /// <summary>
        /// Three star junctions with markings that together cover areas, arrows, anchors at crossings of lines, a double line,
        /// a zebra crossing, styles and hidden parts per piece of a line and a median, as the generator builds them.
        /// </summary>
        private static List<KeyValuePair<string, OmsiGeneratedObject>> GoldenJunctions()
        {
            var made = new List<KeyValuePair<string, OmsiGeneratedObject>>();

            // A T junction with the suggested markings, a restricted area on the west arm and two arrows on the east arm.
            var tee = new List<OmsiJunctionArm> { GoldenArm(90.0, false, true), GoldenArm(270.0, false, true), GoldenArm(0.0, false) };
            var teeLines = OmsiJunctionMarkings.Suggest(OmsiJunctionLayout.Build(tee, null));
            var teeArea = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched, Angle = 30.0 };
            teeArea.Corners.AddRange(new[] { "1.0.0", "1.0.1", "1.1.1", "1.1.0" });
            var teeArrows = new List<OmsiMarkingArrow>
            {
                new OmsiMarkingArrow { From = "0.1.0", To = "0.1.1", Kind = OmsiMarkingArrowKind.StraightLeft, Distance = 2.5 },
                new OmsiMarkingArrow { From = "0.1.1", To = "0.1.2", Kind = OmsiMarkingArrowKind.Right, Outward = true }
            };
            made.Add(new KeyValuePair<string, OmsiGeneratedObject>("tee", OmsiJunctionGenerator.Junction(tee, null, "Golden tee", teeLines,
                new[] { teeArea }, teeArrows)));

            // A crossing of a dual carriageway with a median and a road with a zebra crossing, a double line and a yellow area.
            var median = new List<OmsiJunctionArm>
            {
                GoldenArm(0.0, true, true), GoldenArm(180.0, true, true, true), GoldenArm(90.0, false, false, false, true), GoldenArm(270.0, false)
            };
            var medianLines = OmsiJunctionMarkings.Suggest(OmsiJunctionLayout.Build(median, null));
            medianLines.Add(new OmsiMarkingLine { From = "3.1.0", To = "3.1.2", Style = OmsiMarkingStyle.Crosswalk });
            medianLines.Add(new OmsiMarkingLine { From = "0.0.2", To = "2.0.3", Style = OmsiMarkingStyle.DoubleBoundary, Curvature = 0.4 });
            var medianArea = new OmsiMarkingArea { Fill = OmsiMarkingFill.YellowHatched, Angle = -20.0 };
            medianArea.Corners.AddRange(new[] { "0.0.2", "0.0.3", "0.1.3", "0.1.2" });
            var medianArrows = new List<OmsiMarkingArrow>
            {
                new OmsiMarkingArrow { From = "0.1.0", To = "0.1.1", Kind = OmsiMarkingArrowKind.Left, Distance = 1.0 },
                new OmsiMarkingArrow { From = "0.1.1", To = "0.1.2", Kind = OmsiMarkingArrowKind.StraightRight }
            };
            made.Add(new KeyValuePair<string, OmsiGeneratedObject>("median", OmsiJunctionGenerator.Junction(median, null, "Golden median", medianLines,
                new[] { medianArea }, medianArrows)));

            // Four arms with crossing lines, a line and an area from their crossing, and styles and gaps on pieces of the lines.
            var cross = new List<OmsiJunctionArm> { GoldenArm(0.0, false), GoldenArm(90.0, false), GoldenArm(180.0, false), GoldenArm(270.0, false) };
            var first = new OmsiMarkingLine { From = "0.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine };
            first.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.3, Style = OmsiMarkingStyle.YellowBoundary });
            first.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.8, Hidden = true });
            var second = new OmsiMarkingLine { From = "1.0.1", To = "3.0.1", Style = OmsiMarkingStyle.BrokenEdgeLine, Curvature = 0.2 };
            second.Pieces.Add(new OmsiMarkingPieceSetting { At = 0.6, Style = OmsiMarkingStyle.GiveWayLine });
            var crossLines = new List<OmsiMarkingLine>
            {
                first, second, new OmsiMarkingLine { From = "0.0.0", To = "1.0.2", Style = OmsiMarkingStyle.EdgeLine },
                new OmsiMarkingLine { From = "2.1.0", To = "2.1.2", Style = OmsiMarkingStyle.StopLine }
            };
            var crossing = OmsiJunctionMarkings.AllAnchors(OmsiJunctionLayout.Build(cross, null), crossLines).First(anchor => anchor.IsCrossing).Key;
            crossLines.Add(new OmsiMarkingLine { From = crossing, To = "3.0.0", Style = OmsiMarkingStyle.DoubleBoundary });
            var crossArea = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            crossArea.Corners.AddRange(new[] { crossing, "0.0.1", "1.0.1" });
            var crossArrows = new List<OmsiMarkingArrow> { new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1", Kind = OmsiMarkingArrowKind.All, Distance = 3.0 } };
            made.Add(new KeyValuePair<string, OmsiGeneratedObject>("crossing", OmsiJunctionGenerator.Junction(cross, null, "Golden crossing", crossLines,
                new[] { crossArea }, crossArrows)));
            return made;
        }

        private static string Sha256(string text)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(value => value.ToString("x2")));
        }

        [Test]
        public void StarJunctionsWithMarkingsAreBuiltAsBeforeTheMarkingFrame()
        {
            // The SHA-256 of model.x up to its texture coordinates and of the .sco without its wear line, as revision 0616144 wrote them, before
            // the markings went through a frame: the same since. Since the markings wear (OmsiMarkingWear) their texture coordinates follow the
            // ground and the .sco keeps the wear's seed; nothing else changed. Revision 0616144 wrote these whole files:
            // model.x ff792ff5..., 62300f9e..., fc26c898...; .sco d963dd8f..., dc3790bf..., 7c07a557... (tee, median, crossing).
            // The values were checked against revision 9d7a4e8 (which writes the same files): its sources compiled from "git archive 9d7a4e8",
            // GoldenJunctions() built there, and the SHA-256 taken of model.x cut before "MeshTextureCoords {" and of the whole .sco (it
            // has no wear line there).
            var expected = new Dictionary<string, string[]>
            {
                ["tee"] = new[] { "a1530d29ed5d14f4766c8960679c9bf185a56298d7d95c38b224e19ce1da6510", "d963dd8ff8214d0bf4eb3bc8f57ef17b42bd4622dff0d78297e2ae6987a30b55" },
                ["median"] = new[] { "61a497705f304c15021dc112c291748dbe77099dc6b1ab5d9532fc163d5ec636", "dc3790bfeb9b0018fc83bf60971961fc418817c2a6ffe2ca9e954c922f9e1f24" },
                ["crossing"] = new[] { "6c3927ca96fa652dac02180dd8552baa2febb90e2139a637c5d37b25935bbccd", "7c07a5572491b0cd641e9b25c063514bbfbb6bdaacfbdd483f9aebbac5024b8d" }
            };
            // The whole files as they are written with worn markings (the .sco with its wear line: version and seed).
            var whole = new Dictionary<string, string[]>
            {
                ["tee"] = new[] { "5d95ebe7ae0da00905e36dd15ce5093bc145d487707df2fd0382dec0ed72c39d", "6648984ea6f26aca29ecfa85111b93cd81f8d37016a55ec6804770ec69d2c65e" },
                ["median"] = new[] { "ea9bd02c71607dc728ae92bc635cc5458081dd89168fcb75fc45e71c2fe9c23e", "a9312888e7406662224497e9cb00aafadc274820d149a7ad306c4dee970d5f4f" },
                ["crossing"] = new[] { "cfb8859eb816de11a08cf2fd809769d2727fc2341e5b40ef5c574733a74a7e1d", "77368011a80affc567e8e8c11c483b464f261d98a99aaf1d97517770d939df0a" }
            };

            var made = GoldenJunctions();

            CollectionAssert.AreEqual(expected.Keys, made.Select(each => each.Key));
            foreach (var each in made)
            {
                StringAssert.Contains(OmsiJunctionMarkings.WhiteTexture, each.Value.Model, each.Key);
                var model = each.Value.Model;
                var coordinates = model.IndexOf("MeshTextureCoords {", StringComparison.Ordinal);
                Assert.Greater(coordinates, 0, each.Key);
                var sco = string.Join("\n", each.Value.Sco.Split('\n').Where(line => !line.StartsWith(OmsiMarkingWear.LinePrefix, StringComparison.Ordinal)));
                Assert.AreEqual(expected[each.Key][0], Sha256(model.Substring(0, coordinates)), each.Key + ": model.x up to its texture coordinates");
                Assert.AreEqual(expected[each.Key][1], Sha256(sco), each.Key + ": .sco without its wear line");
                Assert.AreEqual(whole[each.Key][0], Sha256(model), each.Key + ": model.x");
                Assert.AreEqual(whole[each.Key][1], Sha256(each.Value.Sco), each.Key + ": .sco");
            }
        }

        private static OmsiGeneratedJunction ReadBack(OmsiGeneratedObject made)
        {
            return OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Points\Points.sco", OmsiTextFile.Encode(made.Sco, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
        }

        [Test]
        public void MarkingPointsAreReadAndWrittenBackByteForByteKeepingUnreadEntries()
        {
            const string pointsLine = "MapWorks marking points: p0 2 1.5 -1.75; p1 0 12 3.2 @laneR0; p7 one 2 3";
            var sco = "Made by OMSI MapWorks: a junction of 3 arms.\r\nMapWorks markings: p0-1.0.1 boundary 0\r\n" + pointsLine + "\r\n";

            var set = OmsiMarkingSet.Read(sco, OmsiMarkingPrefixes.Junction);

            Assert.AreEqual(2, set.Points.Count);
            Assert.AreEqual("p0", set.Points[0].Key);
            Assert.AreEqual(2, set.Points[0].Arm);
            Assert.AreEqual(1.5, set.Points[0].Along, 1e-12);
            Assert.AreEqual(-1.75, set.Points[0].Across, 1e-12);
            Assert.IsNull(set.Points[0].SnapPlace);
            Assert.AreEqual("laneR0", set.Points[1].SnapPlace);
            CollectionAssert.AreEqual(new[] { "p7 one 2 3" }, set.UnreadPointEntries);
            Assert.AreEqual("p0", set.Lines.Single().From);
            CollectionAssert.AreEqual(new[] { "MapWorks markings: p0-1.0.1 boundary 0", pointsLine }, set.WriteLines(OmsiMarkingPrefixes.Junction));
            // A copy writes the same, and the prefixes of road pieces neither read nor write the junction's lines.
            CollectionAssert.AreEqual(set.WriteLines(OmsiMarkingPrefixes.Junction), set.Copy().WriteLines(OmsiMarkingPrefixes.Junction));
            Assert.IsTrue(OmsiMarkingSet.Read(sco, OmsiMarkingPrefixes.Piece).IsEmpty);
            var piece = set.WriteLines(OmsiMarkingPrefixes.Piece);
            Assert.AreEqual("MapWorks piece marking points: p0 2 1.5 -1.75; p1 0 12 3.2 @laneR0; p7 one 2 3", piece[1]);
            CollectionAssert.AreEqual(piece, OmsiMarkingSet.Read(string.Join("\r\n", piece), OmsiMarkingPrefixes.Piece).WriteLines(OmsiMarkingPrefixes.Piece));
            Assert.IsTrue(OmsiMarkingSet.Read(string.Join("\r\n", piece), OmsiMarkingPrefixes.Junction).IsEmpty);

            // Entries that do not read as points, and a second point with a key taken, stay word for word.
            var odd = OmsiMarkingSet.Read("MapWorks marking points: p1 0 1 2;  q2 0 1 2 ; p3 0 1; p4 -1 1 2; p5 0 1 2 3; p6 0 1 2 @x; p1 1 1 1; " +
                "p8 0 1 2 @3; p9 0 1 2 @edgeR01; p10 0 1 2 @edgeX0; p11 0 1 2 @kerbR0; p12 0 1 2 @edgeR; p13 0 1 2 @EdgeR0", OmsiMarkingPrefixes.Junction);
            Assert.AreEqual("p1", odd.Points.Single().Key);
            // The bare index of early development files (@3) is no place key any more; such entries stay as they were too.
            CollectionAssert.AreEqual(new[]
            {
                "q2 0 1 2", "p3 0 1", "p4 -1 1 2", "p5 0 1 2 3", "p6 0 1 2 @x", "p1 1 1 1", "p8 0 1 2 @3", "p9 0 1 2 @edgeR01", "p10 0 1 2 @edgeX0",
                "p11 0 1 2 @kerbR0", "p12 0 1 2 @edgeR", "p13 0 1 2 @EdgeR0"
            }, odd.UnreadPointEntries);

            // Metres are kept to the millimetre.
            var rounded = new OmsiMarkingSet();
            rounded.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 1.23449, Across = -0.0004 });
            Assert.AreEqual("MapWorks marking points: p0 1 1.234 0", rounded.WriteLines(OmsiMarkingPrefixes.Junction).Single());

            // Through the junction's .sco and back, and made again from what was read, nothing changes.
            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Points", set.Lines, points: set.Points, unreadPointEntries: set.UnreadPointEntries);
            StringAssert.Contains("\r\n" + pointsLine + "\r\n", made.Sco);
            var back = ReadBack(made);
            CollectionAssert.AreEqual(set.WriteLines(OmsiMarkingPrefixes.Junction), back.MarkingSet().WriteLines(OmsiMarkingPrefixes.Junction));
            var again = OmsiJunctionGenerator.Junction(back.Arms, null, "Points", back.Markings, back.Areas, back.Arrows, back.Connections, back.Signals, back.Points,
                back.UnreadPointEntries);
            Assert.AreEqual(made.Sco, again.Sco);
            Assert.AreEqual(made.Model, again.Model);
        }

        [Test]
        public void AJunctionWithoutPointsIsWrittenAsBefore()
        {
            var lines = new List<OmsiMarkingLine> { new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine } };

            var plain = OmsiJunctionGenerator.Junction(Tee(), null, "Plain", lines);
            var empty = OmsiJunctionGenerator.Junction(Tee(), null, "Plain", lines, points: new List<OmsiMarkingPoint>(), unreadPointEntries: new List<string>());

            Assert.AreEqual(plain.Sco, empty.Sco);
            Assert.AreEqual(plain.Model, empty.Model);
            StringAssert.DoesNotContain("marking points", plain.Sco);
            var back = ReadBack(plain);
            Assert.AreEqual(0, back.Points.Count);
            Assert.AreEqual(0, back.UnreadPointEntries.Count);

            // Points alone draw nothing; they only add their line to the .sco.
            var onlyPoint = OmsiJunctionGenerator.Junction(Tee(), null, "Plain", lines, points: new[] { new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 1, Across = 0 } });
            Assert.AreEqual(plain.Model, onlyPoint.Model);
            Assert.AreEqual(plain.Sco.Replace("MapWorks markings: 1.0.1-2.0.1 laneline auto\r\n", "MapWorks markings: 1.0.1-2.0.1 laneline auto\r\nMapWorks marking points: p0 0 1 0\r\n"),
                onlyPoint.Sco);
        }

        [Test]
        public void LinesFromFreePointsRunStraightAndFallIntoPiecesWithoutMakingCrossingAnchors()
        {
            var frame = new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(Tee(), null));
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 2.0, Across = 0.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = -14.0, Across = 0.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 1, Along = 1.0, Across = 1.5 });
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };
            var down = new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.LaneBoundary };
            // Between two arms, which would make a curve between arm anchors.
            var corner = new OmsiMarkingLine { From = "p2", To = "0.0.2", Style = OmsiMarkingStyle.LaneBoundary };
            set.Lines.AddRange(new[] { through, down, corner });

            var anchors = OmsiJunctionMarkings.AllAnchors(frame, set);

            // The points follow the arm anchors as anchors of their own, on the carriageway of their arm.
            CollectionAssert.AreEqual(frame.ArmAnchors.Select(anchor => anchor.Key).Concat(new[] { "p0", "p1", "p2" }), anchors.Select(anchor => anchor.Key));
            var p0 = anchors.Single(anchor => anchor.Key == "p0");
            Assert.IsTrue(p0.IsFree);
            Assert.AreEqual("point", p0.Kind);
            Assert.AreEqual(0, p0.Arm);
            Assert.AreEqual(-1, p0.Row);
            Assert.AreEqual(-1, p0.Index);
            Assert.AreEqual(0.0, p0.X, 1e-9);
            Assert.AreEqual(12.0, p0.Y, 1e-9);
            Assert.AreEqual(0.1, p0.Height, 1e-12);
            Assert.AreEqual(180.0, p0.InwardDegrees, 1e-9);
            // Leaving east, right of the axis lies south.
            var p2 = anchors.Single(anchor => anchor.Key == "p2");
            Assert.AreEqual(11.0, p2.X, 1e-9);
            Assert.AreEqual(-1.5, p2.Y, 1e-9);
            Assert.AreEqual(1.5, p2.Lateral, 1e-12);

            // Straight, from one end to the other, though the second runs between two arms.
            var downPath = OmsiJunctionMarkings.Path(frame, anchors, down);
            Assert.AreEqual(2, downPath.Count);
            CollectionAssert.AreEqual(new[] { 0.0, 12.0, 0.1, 0.0, -4.0, 0.1 }, downPath.SelectMany(point => point).Select(value => Math.Round(value, 9)));
            var cornerPath = OmsiJunctionMarkings.Path(frame, anchors, corner);
            Assert.AreEqual(2, cornerPath.Count);
            Assert.AreEqual(4.0, cornerPath[1][0], 1e-9);
            Assert.AreEqual(12.0, cornerPath[1][1], 1e-9);

            // Both cross the line through, but give no anchors there; all three still fall into pieces where they cross.
            Assert.IsFalse(anchors.Any(anchor => anchor.IsCrossing));
            var pieces = OmsiJunctionMarkings.Pieces(frame, anchors, set.Lines);
            Assert.AreEqual(3, pieces.Count(piece => piece.Line == 0));
            Assert.AreEqual(2, pieces.Count(piece => piece.Line == 1));
            Assert.AreEqual(2, pieces.Count(piece => piece.Line == 2));
            // A line between arm anchors across the line through does give one.
            var crossingLine = new OmsiMarkingLine { From = "0.0.0", To = "1.0.2", Style = OmsiMarkingStyle.LaneBoundary };
            Assert.AreEqual(1, OmsiJunctionMarkings.AllAnchors(frame, new List<OmsiMarkingLine> { through, crossingLine }).Count(anchor => anchor.IsCrossing));

            // Built in, the strips of the line down lie along x = 0, from the north arm into the junction.
            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, set, meshes);
            var mesh = meshes.Single();
            Assert.IsTrue(Enumerable.Range(0, mesh.Positions.Count / 3).Any(index =>
                Math.Abs(mesh.Positions[index * 3]) < 0.1 && Math.Abs(mesh.Positions[index * 3 + 2] - 12.0) < 1e-6));
            Assert.IsTrue(Enumerable.Range(0, mesh.Positions.Count / 3).Any(index =>
                Math.Abs(mesh.Positions[index * 3]) < 0.1 && Math.Abs(mesh.Positions[index * 3 + 2] + 4.0) < 1e-6));

            // A frame's own route between the arms is not taken from a point, but its surface is.
            var sloped = new SlopedFrame(OmsiJunctionLayout.Build(Tee(), null));
            var west = new OmsiMarkingLine { From = "p2", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };
            var slopedAnchors = OmsiJunctionMarkings.AllAnchors(sloped, set);
            Assert.AreEqual(0.1 + 0.05 * 11.0, slopedAnchors.Single(anchor => anchor.Key == "p2").Height, 1e-12);
            var westPath = OmsiJunctionMarkings.Path(sloped, slopedAnchors, west);
            Assert.AreEqual(2, westPath.Count);
            Assert.IsFalse(sloped.Routes.Keys.Any(key => key.Contains("p")));
            foreach (var point in westPath)
                Assert.AreEqual(0.1 + 0.05 * point[0], point[2], 1e-12);
        }

        [Test]
        public void TurningAnArmTakesItsPointsAlong()
        {
            var lines = new List<OmsiMarkingLine> { new OmsiMarkingLine { From = "p0", To = "0.0.1", Style = OmsiMarkingStyle.LaneBoundary } };
            var points = new List<OmsiMarkingPoint> { new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 2.0, Across = 4.0, SnapPlace = "edgeR0" } };
            var made = ReadBack(OmsiJunctionGenerator.Junction(Tee(), null, "Turn", lines, points: points));
            var beforeLayout = OmsiJunctionLayout.Build(made.Arms, null);
            Assert.AreEqual(90.0, beforeLayout.Arms[1].HeadingDegrees, 1e-9);
            var before = OmsiJunctionMarkings.PointAnchors(new OmsiJunctionMarkingFrame(beforeLayout), made.Points).Single();

            // The arms as OmsiJunctionRebuild.PlanTurn makes them, the east arm turned to 60°, and the junction made again with what it read.
            var turned = made.Arms.Select((arm, index) => new OmsiJunctionArm
            {
                HeadingDegrees = index == 1 ? 60.0 : arm.HeadingDegrees, ProfilePath = arm.ProfilePath, Profile = arm.Profile, Main = arm.Main, Mirrored = arm.Mirrored
            }).ToList();
            var again = ReadBack(OmsiJunctionGenerator.Junction(turned, null, "Turn", made.Markings, made.Areas, made.Arrows, made.Connections, made.Signals, made.Points,
                made.UnreadPointEntries));

            var point = again.Points.Single();
            Assert.AreEqual("p0", point.Key);
            Assert.AreEqual(1, point.Arm);
            Assert.AreEqual(2.0, point.Along, 1e-12);
            Assert.AreEqual(4.0, point.Across, 1e-12);
            Assert.AreEqual("edgeR0", point.SnapPlace);
            var layout = OmsiJunctionLayout.Build(again.Arms, null);
            var arm = layout.Arms[1];
            Assert.AreEqual(60.0, arm.HeadingDegrees, 1e-9);
            var frame = new OmsiJunctionMarkingFrame(layout);
            var after = OmsiJunctionMarkings.PointAnchors(frame, again.Points).Single();
            var radians = 60.0 * Math.PI / 180.0;
            // Snapped to the right edge, it lies on that edge, 4 m right of the axis.
            Assert.AreEqual(4.0, after.Lateral, 1e-12);
            Assert.AreEqual(Math.Sin(radians) * (arm.Mouth + 2.0) + Math.Cos(radians) * 4.0, after.X, 1e-9);
            Assert.AreEqual(Math.Cos(radians) * (arm.Mouth + 2.0) - Math.Sin(radians) * 4.0, after.Y, 1e-9);
            Assert.AreEqual(240.0, after.InwardDegrees, 1e-9);
            // It turned with the arm, 30° further round, and kept its place to the arm's mouth, which moved out as the arm
            // came closer to its neighbour: seen from the centre it lies atan(4 / (mouth + 2)) right of the arm's axis.
            Assert.Greater(arm.Mouth, beforeLayout.Arms[1].Mouth);
            var expectedTurn = 30.0 * Math.PI / 180.0 + Math.Atan2(4.0, beforeLayout.Arms[1].Mouth + 2.0) - Math.Atan2(4.0, arm.Mouth + 2.0);
            Assert.AreEqual(expectedTurn, Math.Atan2(before.X, before.Y) - Math.Atan2(after.X, after.Y), 1e-6);
            Assert.Greater(Math.Abs(after.X - before.X) + Math.Abs(after.Y - before.Y), 1.0);
            // Its line is still drawn from it.
            Assert.IsNotNull(OmsiJunctionMarkings.Path(frame, OmsiJunctionMarkings.AllAnchors(frame, again.MarkingSet()), again.Markings.Single()));
        }

        [Test]
        public void RemovingAPointTakesItsLinesAndAreasAndNewPointsCountOn()
        {
            Assert.IsTrue(OmsiMarkingPoint.IsPointKey("p0"));
            Assert.IsTrue(OmsiMarkingPoint.IsPointKey("p12"));
            foreach (var key in new[] { null, "", "p", "P1", "p1a", "p-1", "p 1", "x0", "0.0.1", "pp1" })
                Assert.IsFalse(OmsiMarkingPoint.IsPointKey(key), key ?? "null");

            var set = new OmsiMarkingSet();
            Assert.IsTrue(set.IsEmpty);
            Assert.AreEqual("p0", set.NextPointKey());
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 1, Across = 0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p3", Arm = 1, Along = 1, Across = 0 });
            Assert.IsFalse(set.IsEmpty);
            Assert.AreEqual("p4", set.NextPointKey());
            set.UnreadPointEntries.Add("p9 bad");
            Assert.AreEqual("p10", set.NextPointKey());
            set.UnreadPointEntries.Clear();

            var crossing = "x0.0.0~1.0.2~1.0.1~2.0.1~0";
            set.Lines.AddRange(new[]
            {
                new OmsiMarkingLine { From = "p0", To = "1.0.1" }, new OmsiMarkingLine { From = "2.0.1", To = "p0" }, new OmsiMarkingLine { From = "p3", To = "1.0.0" },
                new OmsiMarkingLine { From = "1.0.1", To = "2.0.1" }, new OmsiMarkingLine { From = "0.0.0", To = "1.0.2" }, new OmsiMarkingLine { From = crossing, To = "0.0.1" },
                new OmsiMarkingLine { From = "x10.0.1~2.0.1~0.0.0~1.0.2~0", To = "0.0.1" }
            });
            var atPoint = new OmsiMarkingArea();
            atPoint.Corners.AddRange(new[] { "p0", "1.0.0", "1.1.0" });
            var atCrossing = new OmsiMarkingArea();
            atCrossing.Corners.AddRange(new[] { crossing, "0.0.1", "1.0.1" });
            var plain = new OmsiMarkingArea();
            plain.Corners.AddRange(new[] { "1.0.0", "1.0.2", "1.1.2" });
            set.Areas.AddRange(new[] { atPoint, atCrossing, plain });
            set.Arrows.Add(new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1" });
            var copy = set.Copy();

            var removal = set.RemovePoint("p0");

            Assert.AreEqual(2, removal.Lines);
            Assert.AreEqual(1, removal.Areas);
            Assert.AreEqual(0, removal.Arrows);
            Assert.AreEqual("p3", set.Points.Single().Key);
            Assert.AreEqual(5, set.Lines.Count);
            Assert.IsFalse(set.Lines.Any(line => line.From == "p0" || line.To == "p0"));
            CollectionAssert.AreEqual(new[] { atCrossing, plain }, set.Areas);
            Assert.AreEqual("p4", set.NextPointKey());
            // The copy is its own.
            Assert.AreEqual(2, copy.Points.Count);
            Assert.AreEqual(7, copy.Lines.Count);
            Assert.AreEqual(3, copy.Areas.Count);

            // Taking out a line takes the line and area from its crossing, not those of another line's, and keeps the points.
            var line = set.Lines.FindIndex(each => each.From == "1.0.1" && each.To == "2.0.1");
            var lineRemoval = set.RemoveLine(line);
            Assert.AreEqual(2, lineRemoval.Lines);
            Assert.AreEqual(1, lineRemoval.Areas);
            Assert.AreEqual(3, set.Lines.Count);
            Assert.IsTrue(set.Lines.Any(each => each.From.StartsWith("x10.", StringComparison.Ordinal)));
            CollectionAssert.AreEqual(new[] { plain }, set.Areas);
            Assert.AreEqual(1, set.Points.Count);
            Assert.Throws<ArgumentOutOfRangeException>(() => set.RemoveLine(3));
        }

        [Test]
        public void NewPointsCountOnPastPointKeysTheLinesAreasAndArrowsNameWithoutTheirPoint()
        {
            // A line left from a point that is gone, as an older MapWorks may leave it, must not end at the next new point.
            var lines = new OmsiMarkingSet();
            lines.Lines.Add(new OmsiMarkingLine { From = "1.0.1", To = "p2" });
            Assert.AreEqual("p3", lines.NextPointKey());
            lines.Lines.Add(new OmsiMarkingLine { From = "p5", To = "0.0.1" });
            Assert.AreEqual("p6", lines.NextPointKey());

            var areas = new OmsiMarkingSet();
            var area = new OmsiMarkingArea();
            area.Corners.AddRange(new[] { "1.0.0", "p4", "1.1.0" });
            areas.Areas.Add(area);
            Assert.AreEqual("p5", areas.NextPointKey());

            var arrows = new OmsiMarkingSet();
            arrows.Arrows.Add(new OmsiMarkingArrow { From = "1.1.0", To = "p8" });
            Assert.AreEqual("p9", arrows.NextPointKey());
            arrows.Arrows.Add(new OmsiMarkingArrow { From = "p11", To = "1.1.1" });
            Assert.AreEqual("p12", arrows.NextPointKey());

            // Other keys, crossings and keys with leading zeros count for nothing.
            var others = new OmsiMarkingSet();
            others.Lines.Add(new OmsiMarkingLine { From = "x0.0.0~1.0.2~1.0.1~2.0.1~7", To = "p007" });
            Assert.AreEqual("p0", others.NextPointKey());
        }

        [Test]
        public void RemovingAPointRefusesOtherKeysAndTakesItsArrowsAndUnreadEntriesUnderItsKey()
        {
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 1, Across = 0 });
            set.Lines.Add(new OmsiMarkingLine { From = "1.0.1", To = "2.0.1" });
            set.Lines.Add(new OmsiMarkingLine { From = "1.0.1", To = "p0" });
            set.Arrows.Add(new OmsiMarkingArrow { From = "p0", To = "1.1.1" });
            set.Arrows.Add(new OmsiMarkingArrow { From = "1.1.0", To = "1.1.1" });
            set.UnreadPointEntries.AddRange(new[] { "p0 1 2 3 @x", "p0", "p01 1 2 3", "p0x 1", "p1 one 2 3" });

            // An arm anchor's key would take every line at the anchor.
            foreach (var key in new[] { "1.0.1", "x0.0.0~1.0.2~1.0.1~2.0.1~0", "p007", "", "P0" })
                Assert.Throws<ArgumentException>(() => set.RemovePoint(key), key);
            Assert.AreEqual(2, set.Lines.Count);
            Assert.AreEqual(2, set.Arrows.Count);
            Assert.AreEqual(5, set.UnreadPointEntries.Count);

            var removal = set.RemovePoint("p0");

            Assert.AreEqual(1, removal.Lines);
            Assert.AreEqual(0, removal.Areas);
            Assert.AreEqual(1, removal.Arrows);
            Assert.AreEqual(0, set.Points.Count);
            Assert.AreEqual("1.1.0", set.Arrows.Single().From);
            CollectionAssert.AreEqual(new[] { "p01 1 2 3", "p0x 1", "p1 one 2 3" }, set.UnreadPointEntries);

            // A point kept twice in the file is gone for good once removed: its second entry does not come back on reading.
            var twice = OmsiMarkingSet.Read("MapWorks marking points: p0 0 1 2; p0 1 1 1; p1 0 3 0", OmsiMarkingPrefixes.Junction);
            CollectionAssert.AreEqual(new[] { "p0 1 1 1" }, twice.UnreadPointEntries);
            twice.RemovePoint("p0");
            var written = twice.WriteLines(OmsiMarkingPrefixes.Junction);
            CollectionAssert.AreEqual(new[] { "MapWorks marking points: p1 0 3 0" }, written);
            var again = OmsiMarkingSet.Read(string.Join("\r\n", written), OmsiMarkingPrefixes.Junction);
            Assert.AreEqual("p1", again.Points.Single().Key);
            Assert.AreEqual(0, again.UnreadPointEntries.Count);
        }

        [Test]
        public void EveryPointsLineIsReadAndOddEntriesStayWordForWord()
        {
            var sco = string.Join("\r\n",
                "Made by OMSI MapWorks: a junction of 3 arms.",
                "MapWorks markings: p0-1.0.1 boundary 0",
                "MapWorks marking areas: hatched 45 p0,1.0.0,1.1.0",
                "MapWorks marking points: p0 0 1 2; p1 1 2.5 -1;",
                "MapWorks piece marking points: p9 0 1 2",
                "MapWorks marking points: p2 2 3 4 @laneR1; p1 0 0 0; p3 0  1 2; p4\t0 1 2; p5 0 1,5 2; p007 0 1 2;",
                "");

            var set = OmsiMarkingSet.Read(sco, OmsiMarkingPrefixes.Junction);

            // Both lines, keys unique across them; the road piece's line and the other marking lines are not points.
            CollectionAssert.AreEqual(new[] { "p0", "p1", "p2" }, set.Points.Select(point => point.Key));
            Assert.AreEqual(2.5, set.Points[1].Along, 1e-12);
            Assert.AreEqual("laneR1", set.Points[2].SnapPlace);
            CollectionAssert.AreEqual(new[] { "p1 0 0 0", "p3 0  1 2", "p4\t0 1 2", "p5 0 1,5 2", "p007 0 1 2" }, set.UnreadPointEntries);
            Assert.AreEqual(1, set.Lines.Count);
            Assert.AreEqual(1, set.Areas.Count);

            // Written back as one line, with the odd entries as they were; that line reads the same again.
            var expected = "MapWorks marking points: p0 0 1 2; p1 1 2.5 -1; p2 2 3 4 @laneR1; p1 0 0 0; p3 0  1 2; p4\t0 1 2; p5 0 1,5 2; p007 0 1 2";
            var written = set.WriteLines(OmsiMarkingPrefixes.Junction);
            Assert.AreEqual(expected, written.Last());
            Assert.AreEqual(1, written.Count(line => line.StartsWith("MapWorks marking points:", StringComparison.Ordinal)));
            var again = OmsiMarkingSet.Read(string.Join("\r\n", written), OmsiMarkingPrefixes.Junction);
            CollectionAssert.AreEqual(written, again.WriteLines(OmsiMarkingPrefixes.Junction));
            // Unread entries under a point key count for the next one (p5); p007 is no point key, it has no number to count.
            Assert.AreEqual("p6", set.NextPointKey());
            Assert.IsFalse(OmsiMarkingPoint.IsPointKey("p007"));
            Assert.IsFalse(OmsiMarkingPoint.IsPointKey("p00"));
            Assert.IsTrue(OmsiMarkingPoint.IsPointKey("p0"));
            Assert.IsTrue(OmsiMarkingPoint.IsPointKey("p10"));
        }

        [Test]
        public void PointsAreWrittenAndReadWithADecimalPointUnderAnyCulture()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                var set = new OmsiMarkingSet();
                set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 1, Along = 1.5, Across = -0.25, SnapPlace = "laneL0" });
                set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = 1234.5678, Across = 0 });

                var line = set.WriteLines(OmsiMarkingPrefixes.Junction).Single();

                Assert.AreEqual("MapWorks marking points: p0 1 1.5 -0.25 @laneL0; p1 0 1234.568 0", line);
                Assert.AreEqual("laneL0", OmsiMarkingSet.Read(line, OmsiMarkingPrefixes.Junction).Points[0].SnapPlace);
                var back = OmsiMarkingSet.Read(line, OmsiMarkingPrefixes.Junction);
                Assert.AreEqual(1.5, back.Points[0].Along, 1e-12);
                Assert.AreEqual(-0.25, back.Points[0].Across, 1e-12);
                Assert.AreEqual(1234.568, back.Points[1].Along, 1e-12);
                Assert.AreEqual(0, back.UnreadPointEntries.Count);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Test]
        public void AnAreaWithCornersAtPointsIsBuiltIn()
        {
            var frame = new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(Tee(), null));
            var set = new OmsiMarkingSet();
            set.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = 2.0, Across = -3.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 0, Along = 10.0, Across = -3.0 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 0, Along = 10.0, Across = 3.0 });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Hatched };
            area.Corners.AddRange(new[] { "p0", "p1", "p2" });
            set.Areas.Add(area);

            var meshes = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, set, meshes);

            var mesh = meshes.Single();
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, mesh.Texture);
            Assert.Greater(mesh.Positions.Count, 0);
            // Without its points the area has no corners to be drawn between.
            var withoutPoints = set.Copy();
            withoutPoints.Points.Clear();
            var none = new List<OmsiGeneratedMesh>();
            OmsiJunctionMarkings.AddMeshes(frame, withoutPoints, none);
            Assert.AreEqual(0, none.Count);
        }

        [Test]
        public void OnlyCrossingsOfTheLineItselfCountAsItsCrossings()
        {
            const string ends = "0.0.1~2.0.1";
            Assert.IsTrue(OmsiMarkingSet.IsCrossingOf("x0.0.1~2.0.1~0.0.0~1.0.2~0", ends));
            Assert.IsTrue(OmsiMarkingSet.IsCrossingOf("x0.0.0~1.0.2~0.0.1~2.0.1~3", ends));
            // The ends of another line that only contain these.
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf("x10.0.1~2.0.1~0.0.0~1.0.2~0", ends));
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf("x0.0.0~1.0.2~0.0.1~2.0.10~0", ends));
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf("0.0.1~2.0.1~0.0.0~1.0.2~0", ends));
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf("x0.0.1~2.0.1~0", ends));
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf(null, ends));
            Assert.IsFalse(OmsiMarkingSet.IsCrossingOf("p0", ends));
        }

        [Test]
        public void APointOnAnArmTheJunctionDoesNotHaveStaysInTheFileButIsNotDrawn()
        {
            var through = new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneBoundary };
            var lines = new List<OmsiMarkingLine> { through, new OmsiMarkingLine { From = "p0", To = "1.0.1", Style = OmsiMarkingStyle.LaneBoundary } };
            var points = new List<OmsiMarkingPoint> { new OmsiMarkingPoint { Key = "p0", Arm = 5, Along = 1.0, Across = 0.0 } };

            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Missing", lines, points: points);
            var plain = OmsiJunctionGenerator.Junction(Tee(), null, "Missing", new[] { through });

            Assert.AreEqual(plain.Model, made.Model);
            StringAssert.Contains("MapWorks markings: 1.0.1-2.0.1 boundary auto; p0-1.0.1 boundary auto\r\n", made.Sco);
            StringAssert.Contains("MapWorks marking points: p0 5 1 0\r\n", made.Sco);
            var back = ReadBack(made);
            Assert.AreEqual(5, back.Points.Single().Arm);
            Assert.AreEqual(2, back.Markings.Count);
            var frame = new OmsiJunctionMarkingFrame(OmsiJunctionLayout.Build(back.Arms, null));
            var anchors = OmsiJunctionMarkings.AllAnchors(frame, back.MarkingSet());
            Assert.IsFalse(anchors.Any(anchor => anchor.IsFree));
            Assert.IsNull(OmsiJunctionMarkings.Path(frame, anchors, back.Markings[1]));
            Assert.IsFalse(frame.Place(5, 1.0, 0.0, out _, out _, out _));
            Assert.IsFalse(frame.Place(-1, 1.0, 0.0, out _, out _, out _));
        }

        [Test]
        public void CircularCurvatureIsAThirdStraightOnAndAboutAHalfForAQuarterTurn()
        {
            Assert.AreEqual(1.0 / 3.0, OmsiJunctionMarkings.CircularCurvature(0, 1, 0, 1), 1e-9);
            Assert.AreEqual(4.0 / 3.0 * Math.Tan(Math.PI / 8.0) / (2.0 * Math.Sin(Math.PI / 4.0)), OmsiJunctionMarkings.CircularCurvature(0, 1, 1, 0), 1e-9);
        }
    }
}
