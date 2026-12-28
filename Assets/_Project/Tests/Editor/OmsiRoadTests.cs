using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiRoadTests
    {
        /// <summary>Terrain given by a function of the world position; positions with no value lie outside the terrain.</summary>
        private sealed class FakeTerrain : IOmsiTerrainHeights
        {
            private readonly Func<double, double, double?> height;

            public FakeTerrain(Func<double, double, double?> height)
            {
                this.height = height;
            }

            public bool TryGetHeight(double worldX, double worldY, out double value)
            {
                var result = height(worldX, worldY);
                value = result ?? 0.0;
                return result.HasValue;
            }
        }

        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            mapFolder = Path.Combine(Path.GetTempPath(), "mapforge-roads-" + Guid.NewGuid().ToString("N"), "maps", "Roadtown");
            Directory.CreateDirectory(mapFolder);
            WriteUtf16("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            // Spline 10 runs 50 m north from 100, 100 of tile 0, 0; spline 11 carries a lamp row and cannot be deleted.
            WriteUtf16("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", @"Splines\road.sli", "10", "0", "0", "100", "2", "100", "0", "50", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[spline]", "0", @"Splines\road.sli", "11", "0", "0", "200", "0", "100", "0", "30", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[splineAttachement]", "0", "lamp.sco", "50", "1", "2", "0", "0", "0", "0", "0", "10", "30", "0", "0", "");
            WriteUtf16("tile_1_0.map", "[version]", "14", "");
            // The terrain rises 5 % to the east: 0.05 m per metre of world x.
            WriteTerrain("tile_0_0.map.terrain", 0);
            WriteTerrain("tile_1_0.map.terrain", 1);
            // The road profile in the installation two folders up: 8 m wide with kerbs 0.15 m high at its edges.
            var splines = Path.Combine(Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName, "Splines");
            Directory.CreateDirectory(splines);
            File.WriteAllText(Path.Combine(splines, "road.sli"),
                "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n");
        }

        [TearDown]
        public void DeleteMap()
        {
            var root = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        [Test]
        public void StraightRoadOnFlatTerrainIsSplitIntoEqualPiecesEndingAtThePoint()
        {
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 60, MaximumPieceLength = 25 },
                new FakeTerrain((x, y) => 3.0));

            Assert.IsFalse(plan.HasErrors, string.Join("; ", plan.Issues));
            Assert.AreEqual(3, plan.Pieces.Count);
            Assert.AreEqual(60.0, plan.LengthMeters, 1e-9);
            foreach (var piece in plan.Pieces)
            {
                Assert.AreEqual(20.0, piece.LengthMeters, 1e-9);
                Assert.AreEqual(0.0, piece.RadiusMeters);
                Assert.AreEqual(0.0, piece.HeadingDegrees, 1e-9);
                Assert.AreEqual(3.0, piece.StartHeight, 1e-9);
                Assert.AreEqual(0.0, piece.GradientStartPercent, 1e-9);
            }
            Assert.AreEqual(40.0, plan.Pieces[2].StartY, 1e-9);
            plan.Pieces[2].PointAt(20.0, out var endX, out var endY, out var endHeight);
            Assert.AreEqual(0.0, endX, 1e-9);
            Assert.AreEqual(60.0, endY, 1e-9);
            Assert.AreEqual(3.0, endHeight, 1e-9);
            CollectionAssert.IsEmpty(plan.Issues);
        }

        [Test]
        public void FollowingRisingFallingAndIrregularTerrainPutsEveryPieceBoundaryOnTheGround()
        {
            var rising = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 100 }, new FakeTerrain((x, y) => 0.05 * y));
            Assert.AreEqual(4, rising.Pieces.Count);
            Assert.IsTrue(rising.Pieces.All(piece => Math.Abs(piece.GradientStartPercent - 5.0) < 1e-9));
            Assert.AreEqual(5.0, rising.EndHeight, 1e-9);
            Assert.AreEqual(5.0, rising.MaximumGradientPercent, 1e-9);
            CollectionAssert.IsEmpty(rising.Issues);

            // 12 % down is steeper than the warning threshold of 10 %.
            var falling = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 50 }, new FakeTerrain((x, y) => -0.12 * y));
            Assert.AreEqual(-12.0, falling.Pieces[0].GradientStartPercent, 1e-9);
            Assert.IsFalse(falling.HasErrors);
            Assert.That(falling.Issues.Select(issue => issue.Message), Has.All.Contains("Gradient of 12.0 % is steeper than 10.0 %"));

            Func<double, double, double?> bumpy = (x, y) => 4.0 + Math.Sin(y / 7.0) * 2.0;
            var irregular = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 90, MaximumPieceLength = 10 },
                new FakeTerrain(bumpy));
            Assert.AreEqual(9, irregular.Pieces.Count);
            foreach (var piece in irregular.Pieces)
            {
                Assert.AreEqual(bumpy(piece.StartX, piece.StartY).Value, piece.StartHeight, 1e-9);
                piece.PointAt(piece.LengthMeters, out var x, out var y, out var height);
                Assert.AreEqual(bumpy(x, y).Value, height, 1e-9);
            }
        }

        [Test]
        public void ManualHeightsRunEvenlyAndAreCheckedAgainstTheTerrain()
        {
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 0, EndY = 60, StartHeight = 10, EndHeight = 16, HeightMode = OmsiRoadHeightMode.Manual
            }, new FakeTerrain((x, y) => 0.0));

            Assert.IsTrue(plan.Pieces.All(piece => Math.Abs(piece.GradientStartPercent - 10.0) < 1e-9));
            Assert.AreEqual(16.0, plan.EndHeight, 1e-9);
            // 10 % is not steeper than the threshold; 10 to 16 m over flat ground at 0 is noted as high above it.
            Assert.That(plan.Issues.Select(issue => issue.ToString()), Is.EquivalentTo(new[] { "Note: The road runs up to 16.0 m above the terrain." }));

            var buried = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 0, EndY = 60, StartHeight = 0, EndHeight = 0, HeightMode = OmsiRoadHeightMode.Manual
            }, new FakeTerrain((x, y) => y < 20 || y > 40 ? 0.0 : 2.0));
            Assert.That(buried.Issues.Select(issue => issue.Message), Has.Some.Contains("runs up to 2.0 m below the terrain"));
            Assert.IsFalse(buried.HasErrors);
        }

        [Test]
        public void SmoothRoadsKeepHeightAndGradientContinuousAndContinueAJoinedRoad()
        {
            Func<double, double, double?> bumpy = (x, y) => 4.0 + Math.Sin(y / 9.0) * 3.0 + y * 0.04;
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 0, EndY = 200, HeightMode = OmsiRoadHeightMode.Smooth, StartHeight = 4, StartGradientPercent = 6
            }, new FakeTerrain(bumpy));
            Assert.IsFalse(plan.HasErrors, string.Join("; ", plan.Issues));
            Assert.AreEqual(8, plan.Pieces.Count);
            Assert.AreEqual(4.0, plan.Pieces[0].StartHeight, 1e-12);
            Assert.AreEqual(6.0, plan.Pieces[0].GradientStartPercent, 1e-9);
            for (var index = 0; index + 1 < plan.Pieces.Count; index++)
            {
                Assert.AreEqual(plan.Pieces[index].EndHeight, plan.Pieces[index + 1].StartHeight, 1e-9, "height at boundary " + index);
                Assert.AreEqual(plan.Pieces[index].GradientEndPercent, plan.Pieces[index + 1].GradientStartPercent, 1e-9, "gradient at boundary " + index);
            }
            // The bumps of 3 m every 57 m are averaged out: the steepest gradient stays far below that of following the
            // terrain in steps, which climbs and falls with every bump.
            var stepped = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 200, StartHeight = 4 },
                new FakeTerrain(bumpy));
            Assert.Less(plan.MaximumGradientPercent, stepped.MaximumGradientPercent / 2.0);
            Assert.Less(plan.MaximumGradientPercent, 12.0);
            // The smooth road stays near the ground on average, within the bumps.
            plan.Pieces[4].PointAt(0.0, out var x, out var y, out var height);
            Assert.AreEqual(bumpy(x, y).Value, height, 3.5);

            // Joining a road at the end keeps the end height exactly.
            var joined = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 0, EndY = 80, HeightMode = OmsiRoadHeightMode.Smooth, StartHeight = 4, EndHeight = 9
            }, new FakeTerrain(bumpy));
            Assert.AreEqual(9.0, joined.EndHeight, 1e-9);
            Assert.AreEqual(9.0, joined.Pieces[joined.Pieces.Count - 1].EndHeight, 1e-9);

            // Following the terrain in steps notes the kink where it continues a road with another gradient.
            var kinked = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 0, EndY = 50, StartHeight = 4, StartGradientPercent = 8
            }, new FakeTerrain((px, py) => 4.0));
            Assert.That(kinked.Issues.Select(issue => issue.ToString()), Has.Some.Contains("Note: The gradient changes from +8.0 % to +0.0 %"));
        }

        [Test]
        public void SplineHeightsFollowTheirGradientsAndEndHeight()
        {
            var spline = new OmsiSplineRecord { Height = 1, LengthMeters = 100, GradientStartPercent = 0, GradientEndPercent = 4, EndHeight = 3 };
            Assert.AreEqual(1.0, spline.HeightAt(0), 1e-12);
            Assert.AreEqual(1.0 + 50 * (0 + 2) / 200.0, spline.HeightAt(50), 1e-12);
            Assert.AreEqual(3.0, spline.HeightAt(100), 1e-12);
            Assert.AreEqual(4.0, spline.GradientAtPercent(100), 1e-12);
            // A [spline_h] runs as openOMSI's cubic: it leaves and arrives with its gradients and reaches the stated end height.
            var stated = new OmsiSplineRecord { Height = 1, LengthMeters = 100, GradientStartPercent = 0, GradientEndPercent = 4, EndHeight = 4, IsSplineH = true };
            Assert.AreEqual(4.0, stated.HeightAt(100), 1e-12);
            Assert.AreEqual(2.0, stated.HeightAt(50), 1e-12);
            Assert.AreEqual(0.0, stated.GradientAtPercent(0), 1e-12);
            Assert.AreEqual(4.0, stated.GradientAtPercent(100), 1e-12);
            // A plain [spline] follows its gradients alone, as openOMSI draws it, whatever end height a record states.
            var plain = new OmsiSplineRecord { Height = 1, LengthMeters = 100, GradientStartPercent = 0, GradientEndPercent = 4, EndHeight = 4 };
            Assert.AreEqual(3.0, plain.HeightAt(100), 1e-12);
        }

        [Test]
        public void ArcLeavesTangentiallyAndReachesThePoint()
        {
            // Heading north from 0, 0 to 20, 20 turns right by 90° on a radius of 20 m.
            OmsiRoadPlanner.TangentArc(0, 0, 0, 20, 20, out var length, out var radius, out var endHeading);
            Assert.AreEqual(20.0, radius, 1e-9);
            Assert.AreEqual(10.0 * Math.PI, length, 1e-9);
            Assert.AreEqual(90.0, endHeading, 1e-9);

            OmsiRoadPlanner.TangentArc(0, 0, 0, -20, 20, out _, out var leftRadius, out var leftHeading);
            Assert.AreEqual(-20.0, leftRadius, 1e-9);
            Assert.AreEqual(-90.0, leftHeading, 1e-9);

            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 20, EndY = 20 },
                new FakeTerrain((x, y) => 1.0));
            Assert.AreEqual(2, plan.Pieces.Count);
            Assert.AreEqual(45.0, plan.Pieces[1].HeadingDegrees, 1e-9);
            plan.Pieces[1].PointAt(plan.Pieces[1].LengthMeters, out var x, out var y, out _);
            Assert.AreEqual(20.0, x, 1e-9);
            Assert.AreEqual(20.0, y, 1e-9);
            Assert.AreEqual(90.0, plan.EndHeadingDegrees, 1e-9);
        }

        [Test]
        public void ContinuedRoadKeepsHeightAndHeadingAndMeetsJoinedRoadsWithoutAKink()
        {
            var terrain = new FakeTerrain((x, y) => 0.02 * y);
            var first = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 40 }, terrain);
            var second = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 40, StartHeadingDegrees = first.EndHeadingDegrees, StartHeight = first.EndHeight, EndX = 30, EndY = 70
            }, terrain);
            Assert.AreEqual(first.EndHeight, second.Pieces[0].StartHeight, 1e-12);
            Assert.AreEqual(first.EndHeadingDegrees, second.Pieces[0].HeadingDegrees, 1e-12);
            CollectionAssert.IsEmpty(second.Issues.Where(issue => issue.Message.Contains("kink")));

            // Joining a road that continues east at the end: arriving at 90° fits one arc, which both arcs then lie on.
            var smooth = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 20, EndY = 20, EndJoinHeadingDegrees = 90, EndHeight = 7
            }, terrain);
            CollectionAssert.IsEmpty(smooth.Issues.Where(issue => issue.Message.Contains("kink")));
            Assert.AreEqual(7.0, smooth.EndHeight, 1e-12);
            Assert.IsTrue(smooth.Pieces.All(piece => Math.Abs(piece.RadiusMeters - 20.0) < 1e-9));
            AssertSmooth(smooth, 20, 20, 90);
            // Arriving at 45° no single arc fits: two arcs meet both headings, where one arc used to leave a kink of 45°.
            var twoArcs = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 20, EndY = 20, EndJoinHeadingDegrees = 45, EndHeight = 7
            }, terrain);
            CollectionAssert.IsEmpty(twoArcs.Issues.Where(issue => issue.Message.Contains("kink")));
            Assert.AreEqual(45.0, twoArcs.EndHeadingDegrees, 1e-9);
            Assert.AreEqual(7.0, twoArcs.EndHeight, 1e-9);
            AssertSmooth(twoArcs, 20, 20, 45);
            // A road beside the joined one and parallel to it: an S-curve of two arcs turning opposite ways.
            var sideways = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 10, EndY = 60, EndJoinHeadingDegrees = 0, HeightMode = OmsiRoadHeightMode.Smooth,
                EndHeight = 1.2
            }, terrain);
            CollectionAssert.IsEmpty(sideways.Issues.Where(issue => issue.Severity != OmsiRoadIssueSeverity.Note));
            Assert.Greater(sideways.Pieces.First().RadiusMeters, 0.0);
            Assert.Less(sideways.Pieces.Last().RadiusMeters, 0.0);
            Assert.AreEqual(1.2, sideways.EndHeight, 1e-9);
            AssertSmooth(sideways, 10, 60, 0);
            // In line with both headings the road stays straight.
            var straight = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 0, EndY = 30, EndJoinHeadingDegrees = 0
            }, terrain);
            Assert.IsTrue(straight.Pieces.All(piece => piece.RadiusMeters == 0.0));
            AssertSmooth(straight, 0, 30, 0);
            // A point straight behind would need an endless radius, with one arc and with two: refused, nothing is built.
            var behind = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 0, EndY = -30 }, terrain);
            Assert.IsTrue(behind.HasErrors);
            CollectionAssert.IsEmpty(behind.Pieces);
            var behindJoined = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 0, EndY = -30, EndJoinHeadingDegrees = 0
            }, terrain);
            Assert.That(behindJoined.Issues.Select(issue => issue.Message), Has.Some.Contains("straight behind"));
            CollectionAssert.IsEmpty(behindJoined.Pieces);
            // A curve tighter than half the road's width folds its inner edge over: reported, still built.
            var tight = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 8, EndY = 0, EndJoinHeadingDegrees = 180, HalfWidthMeters = 5.5
            }, terrain);
            Assert.That(tight.Issues.Select(issue => issue.Message), Has.Some.Contains("tighter than half the road's width (5.5 m)"));
            AssertSmooth(tight, 8, 0, 180);
            Assert.IsFalse(OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, StartHeadingDegrees = 0, EndX = 20, EndY = 0, EndJoinHeadingDegrees = 180, HalfWidthMeters = 5.5
            }, terrain).Issues.Exists(issue => issue.Message.Contains("tighter")));

            // With a free start the road is planned from the joined end: it arrives along the joined road and starts at the
            // requested point, its pieces running from start to end and their heights meeting.
            var backwards = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 0, StartY = 0, EndX = 20, EndY = 20, EndJoinHeadingDegrees = 90, EndHeight = 7, MaximumPieceLength = 10
            }, terrain);
            CollectionAssert.IsEmpty(backwards.Issues.Where(issue => issue.Message.Contains("kink")));
            Assert.AreEqual(0.0, backwards.Pieces[0].StartX, 1e-12);
            Assert.AreEqual(0.0, backwards.Pieces[0].StartY, 1e-12);
            var last = backwards.Pieces[backwards.Pieces.Count - 1];
            last.PointAt(last.LengthMeters, out var endX, out var endY, out var endHeight);
            Assert.AreEqual(20.0, endX, 1e-6);
            Assert.AreEqual(20.0, endY, 1e-6);
            Assert.AreEqual(7.0, endHeight, 1e-9);
            OmsiMapGeometry.GetLocalFrameAt(last.AsRecord(), last.LengthMeters, out _, out var arrival);
            Assert.AreEqual(90.0, OmsiRoadPlanner.Normalize(arrival * 180.0 / Math.PI), 1e-6);
            for (var index = 1; index < backwards.Pieces.Count; index++)
            {
                backwards.Pieces[index - 1].PointAt(backwards.Pieces[index - 1].LengthMeters, out var x, out var y, out var height);
                Assert.AreEqual(backwards.Pieces[index].StartX, x, 1e-6);
                Assert.AreEqual(backwards.Pieces[index].StartY, y, 1e-6);
                Assert.AreEqual(backwards.Pieces[index].StartHeight, height, 1e-9);
            }
        }

        [Test]
        public void TerrainOutsideAndDegenerateInputAreErrorsNotZeroHeights()
        {
            var outside = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 100 },
                new FakeTerrain((x, y) => y <= 50 ? 1.0 : (double?)null));
            Assert.IsTrue(outside.HasErrors);
            Assert.That(outside.Issues.Select(issue => issue.Message), Has.Some.Contains("leaves the terrain"));
            // The preview keeps the last known height instead of falling to 0.
            Assert.AreEqual(1.0, outside.EndHeight, 1e-12);

            var noStart = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 0, StartY = 0, EndX = 0, EndY = 30 }, null);
            Assert.IsTrue(noStart.HasErrors);

            var tooShort = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 5, StartY = 5, EndX = 5.1, EndY = 5 }, new FakeTerrain((x, y) => 0.0));
            Assert.IsTrue(tooShort.HasErrors);
            CollectionAssert.IsEmpty(tooShort.Pieces);

            var invalid = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = double.NaN, StartY = 0, EndX = 10, EndY = 0 }, new FakeTerrain((x, y) => 0.0));
            Assert.IsTrue(invalid.HasErrors);
            CollectionAssert.IsEmpty(invalid.Pieces);
        }

        [Test]
        public void TerrainSamplerReadsTilesAndReportsPositionsWithoutTerrain()
        {
            var source = new OmsiFolderSource(mapFolder);
            var sampler = new OmsiTerrainSampler(OmsiMapReader.Read(source), source);
            Assert.IsTrue(sampler.TryGetHeight(100, 50, out var height));
            Assert.AreEqual(5.0, height, 1e-4);
            Assert.IsTrue(sampler.TryGetHeight(450, 50, out var east));
            Assert.AreEqual(22.5, east, 1e-4);
            Assert.IsFalse(sampler.TryGetHeight(-10, 50, out _));
            Assert.IsFalse(sampler.TryGetHeight(100, 400, out _));
            Assert.IsFalse(sampler.TryGetHeight(double.NaN, 0, out _));
        }

        [Test]
        public void RoadJoinsAFreeSplineEndAcrossTilesAndUndoRestoresTheFiles()
        {
            var session = OpenProject();
            var summary = session.Read();
            var originalTile = File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map"));
            var end = OmsiSplineEnd.FindFree(summary, 100, 151, 2.0);
            Assert.IsNotNull(end);
            Assert.IsTrue(end.AtEnd);
            Assert.AreEqual(10, end.Spline.Id);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(end.OutwardHeadingDegrees), 1e-9);

            // From the end of spline 10 at 100, 150 east across the tile border to 340, 150, at the spline's height of 2 m.
            var start = end.Position(summary.TileSizeMeters);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = start.X, StartY = start.Y, StartHeadingDegrees = end.OutwardHeadingDegrees, StartHeight = end.Height, EndX = 340, EndY = 150,
                HeightMode = OmsiRoadHeightMode.Manual, EndHeight = 2
            }, new OmsiTerrainSampler(summary, session.Source));
            var change = session.CreateRoad(summary, plan, @"Splines\road.sli", end, null);

            Assert.AreEqual(plan.Pieces.Count, change.SplineIds.Count);
            CollectionAssert.AreEqual(Enumerable.Range(100, plan.Pieces.Count), change.SplineIds);
            var all = summary.Tiles.SelectMany(tile => tile.Splines).ToList();
            var created = change.SplineIds.Select(id => all.Single(spline => spline.Id == id)).ToList();
            Assert.AreEqual(10, created[0].PreviousId);
            Assert.AreEqual(created[1].Id, created[0].NextId);
            Assert.AreEqual(0, created[created.Count - 1].NextId);
            Assert.AreEqual(100, all.Single(spline => spline.Id == 10).NextId);
            Assert.IsTrue(summary.Tiles[1].Splines.Count > 0, "pieces starting east of x 300 belong to tile 1, 0");
            Assert.AreEqual(summary.Tiles[0].Splines.Count + summary.Tiles[1].Splines.Count, summary.SplineCount);
            Assert.AreEqual(100 + plan.Pieces.Count, summary.NextIdCode);

            // The written files read back with the same geometry, and every join meets.
            var reread = session.Read();
            Assert.AreEqual(summary.SplineCount, reread.SplineCount);
            var continuity = OmsiSplineContinuity.Check(reread);
            // The pieces join each other and the first joins spline 10: one link per piece, all within 0.5 m.
            Assert.AreEqual(plan.Pieces.Count, continuity.LinkCount);
            Assert.AreEqual(continuity.LinkCount, continuity.ConnectedCount,
                string.Join("; ", continuity.Gaps.Select(gap => gap.SplineId + "-" + gap.NeighbourId + " " + gap.DistanceMeters)));
            Assert.AreEqual(0, continuity.MissingNeighbourCount);
            Assert.IsTrue(continuity.LargestGapMeters < 1e-6, continuity.LargestGapMeters.ToString());
            Assert.AreEqual(100 + plan.Pieces.Count, reread.NextIdCode);
            // The original map is never touched.
            CollectionAssert.AreEqual(originalTile, File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map")));

            session.Undo(summary, change);
            Assert.AreEqual(2, summary.Tiles[0].Splines.Count);
            Assert.AreEqual(0, summary.Tiles[1].Splines.Count);
            Assert.AreEqual(0, summary.Tiles[0].Splines.Single(spline => spline.Id == 10).NextId);
            Assert.IsFalse(session.IsTileModified("tile_0_0.map"));
            session.Redo(summary, change);
            Assert.AreEqual(100, summary.Tiles[0].Splines.Single(spline => spline.Id == 10).NextId);
        }

        [Test]
        public void DeletingASplineOpensItsNeighboursAndRidersOrReferencesBlockIt()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2
            }, null);
            var road = session.CreateRoad(summary, plan, @"Splines\road.sli", end, null);
            var newSpline = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]);

            // Spline 10 is now joined to the new spline; deleting spline 10 opens the new spline's start.
            var spline10 = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var deleted = session.DeleteSpline(summary, summary.Tiles[0], spline10);
            Assert.IsTrue(deleted.Succeeded);
            Assert.IsFalse(summary.Tiles[0].Splines.Any(spline => spline.Id == 10));
            Assert.AreEqual(0, summary.Tiles[0].Splines.Single(spline => spline.Id == newSpline.Id).PreviousId);
            // The lamp row on spline 11 still names spline 11, now the first spline of the tile.
            var tileFile = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            Assert.AreEqual(0, OmsiTileRecords.Of<OmsiSplineAttachmentView>(tileFile).Single().SplineIndex);
            Assert.AreEqual(11, OmsiTileRecords.Of<OmsiSplineView>(tileFile).First().Id);

            var blocked = session.DeleteSpline(summary, summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == 11));
            Assert.IsFalse(blocked.Succeeded);
            Assert.That(blocked.Blockers.Select(reference => reference.Kind), Has.Some.EqualTo("attachment on spline"));
            Assert.IsTrue(summary.Tiles[0].Splines.Any(spline => spline.Id == 11));

            session.Undo(summary, deleted.Change);
            Assert.AreEqual(10, summary.Tiles[0].Splines.Single(spline => spline.Id == newSpline.Id).PreviousId);
            Assert.AreEqual(newSpline.Id, summary.Tiles[0].Splines.Single(spline => spline.Id == 10).NextId);
        }

        [Test]
        public void SeveralSplinesDeletedOneAfterAnotherLeaveOnlyTheBlockedOnesAndUndoInReverseOrder()
        {
            var session = OpenProject();
            var summary = session.Read();
            var first = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2
            }, null);
            var roadA = session.CreateRoad(summary, first, @"Splines\road.sli", OmsiSplineEnd.FindFree(summary, 100, 150, 1.0), null);
            var second = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 140, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 140, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2
            }, null);
            var roadB = session.CreateRoad(summary, second, @"Splines\road.sli", null, null);
            var idA = roadA.SplineIds[0];
            var idB = roadB.SplineIds[0];

            // As the shell does: each spline is looked up by its ID again, as a deletion reads the tiles again; spline 11 is held by a row of lamps.
            var steps = new List<OmsiSplineChange>();
            var refused = 0;
            foreach (var id in new[] { idA, 11, idB })
            {
                var tile = summary.Tiles.Find(candidate => candidate.Splines.Exists(spline => spline.Id == id));
                var result = session.DeleteSpline(summary, tile, tile.Splines.Single(spline => spline.Id == id));
                if (result.Succeeded)
                    steps.Add(result.Change);
                else
                    refused++;
            }
            Assert.AreEqual(2, steps.Count);
            Assert.AreEqual(1, refused);
            Assert.IsFalse(summary.Tiles.SelectMany(tile => tile.Splines).Any(spline => spline.Id == idA || spline.Id == idB));
            Assert.IsTrue(summary.Tiles.SelectMany(tile => tile.Splines).Any(spline => spline.Id == 11));

            for (var index = steps.Count - 1; index >= 0; index--)
                session.Undo(summary, steps[index]);
            var present = summary.Tiles.SelectMany(tile => tile.Splines).Select(spline => spline.Id).ToList();
            CollectionAssert.IsSupersetOf(present, new[] { idA, idB, 10, 11 });
            foreach (var step in steps)
                session.Redo(summary, step);
            Assert.IsFalse(summary.Tiles.SelectMany(tile => tile.Splines).Any(spline => spline.Id == idA || spline.Id == idB));
        }

        [Test]
        public void RulesOfSplinePathsAreSetForSeveralSplinesAsOneUndoStep()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var edits = tile.Splines.Where(spline => spline.Id == 10 || spline.Id == 11).Select(spline =>
            {
                var edit = new OmsiSplinePathRules { Tile = tile, Spline = spline, Names = new[] { "no_cars", "bus" } };
                edit.Rules.Add(new OmsiPathRule(1, "no_cars", 0));
                edit.Rules.Add(new OmsiPathRule(1, "bus", 0));
                return edit;
            }).ToList();

            var change = session.SetSplinePathRules(summary, edits);

            Assert.AreEqual(OmsiSplineChangeKind.Rules, change.Kind);
            CollectionAssert.AreEquivalent(new[] { 10, 11 }, change.SplineIds);
            foreach (var spline in summary.Tiles[0].Splines.Where(spline => spline.Id == 10 || spline.Id == 11))
                CollectionAssert.AreEqual(new[] { "1 no_cars", "1 bus" }, spline.Rules.Select(rule => rule.PathIndex + " " + rule.Name));
            // Written again, the rules are replaced, not doubled.
            Assert.IsNull(session.SetSplinePathRules(summary, edits));
            session.Undo(summary, change);
            Assert.IsTrue(summary.Tiles[0].Splines.Where(spline => spline.Id == 10 || spline.Id == 11).All(spline => spline.Rules.Count == 0));
            session.Redo(summary, change);
            Assert.AreEqual(2, summary.Tiles[0].Splines.Single(spline => spline.Id == 11).Rules.Count);
        }

        [Test]
        public void AnOvertakingBanIsASwitchRuleTheEditorManagesWithTheOtherTrafficRules()
        {
            CollectionAssert.Contains(OmsiMapSession.TrafficRuleNames, "overtaking_prohib");
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(candidate => candidate.Id == 10);
            var ban = new OmsiSplinePathRules { Tile = tile, Spline = spline, Names = OmsiMapSession.TrafficRuleNames.ToList() };
            ban.Rules.Add(new OmsiPathRule(1, "overtaking_prohib", 0));
            ban.Rules.Add(new OmsiPathRule(1, "speedlimit", 30));

            var change = session.SetSplinePathRules(summary, new[] { ban });
            Assert.IsNotNull(change);
            CollectionAssert.AreEqual(new[] { "1 overtaking_prohib", "1 speedlimit" },
                tile.Splines.Single(candidate => candidate.Id == 10).Rules.Select(rule => rule.PathIndex + " " + rule.Name));

            // Applying the same lanes again without the ban takes it off and leaves the other rule.
            var lifted = new OmsiSplinePathRules { Tile = tile, Spline = tile.Splines.Single(candidate => candidate.Id == 10), Names = OmsiMapSession.TrafficRuleNames.ToList() };
            lifted.Rules.Add(new OmsiPathRule(1, "speedlimit", 30));
            Assert.IsNotNull(session.SetSplinePathRules(summary, new[] { lifted }));
            CollectionAssert.AreEqual(new[] { "1 speedlimit" }, tile.Splines.Single(candidate => candidate.Id == 10).Rules.Select(rule => rule.PathIndex + " " + rule.Name));
        }

        [Test]
        public void RoadsCannotJoinTakenEndsOrStartOutsideTheTiles()
        {
            var session = OpenProject();
            var summary = session.Read();
            var outside = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = -50, StartY = 10, StartHeight = 0, EndX = 50, EndY = 10, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            Assert.Throws<InvalidOperationException>(() => session.CreateRoad(summary, outside, @"Splines\road.sli", null, null));
            Assert.IsFalse(session.IsTileModified("tile_0_0.map"));

            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            session.CreateRoad(summary, plan, @"Splines\road.sli", end, null);
            var taken = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == 10), true);
            Assert.IsFalse(taken.IsFree);
            Assert.Throws<InvalidOperationException>(() => session.CreateRoad(summary, plan, @"Splines\road.sli", taken, null));
            Assert.IsNull(OmsiSplineEnd.FindFree(summary, 100, 150, 1.0));
        }

        [Test]
        public void TerrainLiesUnderTheRoadKeepsAShoulderAndSlopesBackToTheGround()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(
                "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n"), @"Splines\road.sli");
            Assert.AreEqual(-4.0, profile.LeftEdge);
            Assert.AreEqual(4.0, profile.RightEdge);
            Assert.AreEqual(0.15, profile.EdgeHeight, 1e-12);
            var tile = new OmsiTileSummary();
            // A road 2 m high running north from 150, 100 to 150, 200 over flat ground at 0: an embankment.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 200, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 200
            }, null);
            var spline = plan.Pieces[0].AsRecord();
            var road = new OmsiShapedRoad(tile, spline, profile, 300);
            var flat = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            var changed = OmsiTerrainShaping.Shape(flat, 0, 0, 300, new[] { road }, new OmsiTerrainShapeSettings());
            Assert.Greater(changed, 0);
            // Grid points every 5 m: column 30 is x 150 under the road, 15 cm below its surface, as openOMSI fits the ground to the road
            // rather than cutting it away (ADR 107). Column 31 lies 1 m outside the edge, but its cell reaches under the road, so it stays as
            // low; column 32, 6 m out, lies on the shoulder, which reaches a grid diagonal of 7.07 m, 5 cm below the kerb.
            Assert.AreEqual(2.00, Height(flat, 30, 30), 1e-5);
            Assert.AreEqual(2.00, Height(flat, 31, 30), 1e-5);
            Assert.AreEqual(2.10, Height(flat, 32, 30), 1e-5);
            // 11 m outside: the slope of 1:1.5 from the shoulder would end below the ground, so the ground stays.
            Assert.AreEqual(0.0, Height(flat, 33, 30), 1e-5);
            // Beyond the open north end on its line the shoulder and slopes round off around the end, from the carriageway rather
            // than the kerbs, so no gap opens below the end of the road surface: flat at 5 m, ground at 15 m.
            Assert.AreEqual(1.95, Height(flat, 30, 41), 1e-5);
            Assert.AreEqual(0.0, Height(flat, 30, 43), 1e-5);
            // Far away nothing changes.
            Assert.AreEqual(0.0, Height(flat, 0, 0), 0.0);

            // The same road through a hill at 6 m: a cutting.
            var hill = Enumerable.Repeat(6f, OmsiTerrain.Resolution * OmsiTerrain.Resolution).ToArray();
            OmsiTerrainShaping.Shape(hill, 0, 0, 300, new[] { road }, new OmsiTerrainShapeSettings());
            Assert.AreEqual(2.00, Height(hill, 30, 30), 1e-5);
            Assert.AreEqual(2.10, Height(hill, 32, 30), 1e-5);
            Assert.AreEqual(2.10 + (11.0 - 5.0 * Math.Sqrt(2.0)) / 1.5, Height(hill, 33, 30), 1e-5);
            Assert.AreEqual(6.0, Height(hill, 36, 30), 1e-5);
        }

        [Test]
        public void TerrainMeetsTheCarriagewayAtAnOpenEndAndTheKerbsAtAJoinedOne()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(
                "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n"), @"Splines\road.sli");
            var tile = new OmsiTileSummary();
            // A road 2 m high running north from 150, 100 to 150, 200, open at its start and joined to a spline at its end.
            var spline = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 150, EndY = 200, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 200
            }, null).Pieces[0].AsRecord();
            spline.NextId = 7;
            var heights = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            OmsiTerrainShaping.Shape(heights, 0, 0, 300, new[] { new OmsiShapedRoad(tile, spline, profile, 300) }, new OmsiTerrainShapeSettings());
            // Open start: under the road at the end 15 cm below the lowest surface and 5 m beyond it 5 cm below the carriageway, not the kerbs.
            Assert.AreEqual(2.00, Height(heights, 30, 20), 1e-5);
            Assert.AreEqual(1.95, Height(heights, 30, 19), 1e-5);
            // Joined end: the next spline goes on, so beyond it the terrain keeps to the kerbs; the road ends on the grid line, so the cell
            // beyond it does not reach under it.
            Assert.AreEqual(2.00, Height(heights, 30, 40), 1e-5);
            Assert.AreEqual(2.10, Height(heights, 30, 41), 1e-5);
            // Halfway along nothing changes.
            Assert.AreEqual(2.00, Height(heights, 30, 30), 1e-5);
        }

        [Test]
        public void TerrainBetweenRoadsAtDifferentHeightsRampsFromKerbToKerbInsteadOfLeavingAWall()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(
                "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n"), @"Splines\road.sli");
            var tile = new OmsiTileSummary();
            // Two roads running north 20 m apart, at 2 m and 6 m: their kerbs are 12 m apart, closer than two shoulders.
            OmsiShapedRoad Road(double x, double height) => new OmsiShapedRoad(tile, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = x, StartY = 100, StartHeight = height, EndX = x, EndY = 200, EndHeight = height, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 200
            }, null).Pieces[0].AsRecord(), profile, 300);
            var low = Road(150, 2);
            var high = Road(170, 6);
            foreach (var order in new[] { new[] { low, high }, new[] { high, low } })
            {
                var heights = Enumerable.Repeat(4f, OmsiTerrain.Resolution * OmsiTerrain.Resolution).ToArray();
                OmsiTerrainShaping.Shape(heights, 0, 0, 300, order, new OmsiTerrainShapeSettings());
                // No height lies within both slopes: the terrain runs from kerb to kerb, 1 m from one and 11 m from the other
                // close to the near kerb, halfway in between, whichever road comes first. 1 m from the low road the grid cell reaches under it,
                // so the point stays below its surface.
                Assert.AreEqual(2.00, Height(heights, 31, 30), 1e-5);
                Assert.AreEqual((6.10 / 1.0 + 2.10 / 11.0) / (1.0 + 1.0 / 11.0), Height(heights, 33, 30), 1e-5);
                Assert.AreEqual(4.10, Height(heights, 32, 30), 1e-5);
            }
        }

        [Test]
        public void RoadsWithTerrainAlignmentFitTheTerrainAndLeaveTheOriginalAlone()
        {
            var session = OpenProject();
            var summary = session.Read();
            var originalTerrain = File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"));
            // 2 m above the 5 % slope at x 100, which lies at 5 m: a cutting through the rising ground to the east.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var change = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);

            CollectionAssert.AreEquivalent(new[] { summary.Tiles[0], summary.Tiles[1] }.Where(tile => tile.X == 0), change.TerrainTiles);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));
            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            Assert.AreEqual(2.00, terrain[20, 46], 1e-4);
            Assert.AreEqual(2.00, terrain[21, 46], 1e-4);
            Assert.AreEqual(2.10, terrain[22, 46], 1e-4);
            // Far from the road the ground is as it was.
            Assert.AreEqual(0.05 * 250, terrain[50, 46], 1e-4);
            Assert.IsTrue(summary.Tiles[0].Splines.Where(spline => change.SplineIds.Contains(spline.Id)).All(spline => spline.AlignsTerrain));
            var tileFile = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            Assert.AreEqual(plan.Pieces.Count, tileFile.Records.Count(record => record.Name == "spline_terrain_align_2" && record.GetField(0) == "1"));
            // Splines of the original map keep the terrain they have.
            Assert.IsFalse(session.ShapesTerrain(summary.Tiles[0].Splines.Single(spline => spline.Id == 10)));

            // Fitting all roads again gives the same terrain.
            var fitted = session.Workspace.ReadAllBytes("tile_0_0.map.terrain");
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary));
            CollectionAssert.AreEqual(fitted, session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            // After the way of fitting changed, fitting again reshapes the tile, and changing it back restores it.
            session.TerrainShape.ShoulderMeters = 10.0;
            Assert.AreEqual(1, session.RefitAllTerrain(summary).Count);
            CollectionAssert.AreNotEqual(fitted, session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            session.TerrainShape.ShoulderMeters = 2.0;
            Assert.AreEqual(1, session.RefitAllTerrain(summary).Count);
            CollectionAssert.AreEqual(fitted, session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));

            // Undo returns to the original terrain, redo fits it again.
            session.Undo(summary, change);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            session.Redo(summary, change);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));

            // Deleting the road piece by piece gives the original terrain back.
            foreach (var id in change.SplineIds.AsEnumerable().Reverse())
            {
                var spline = summary.Tiles[0].Splines.Single(candidate => candidate.Id == id);
                Assert.IsTrue(session.DeleteSpline(summary, summary.Tiles[0], spline).Succeeded);
            }
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(tileFileHasAlignment(session));
            CollectionAssert.AreEqual(originalTerrain, File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain")));
        }

        [Test]
        public void RevertingATileFitsTheTerrainAroundAgainAndUndoPutsEveryTerrainFileBack()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A cutting 2 m high along the east edge of tile 0, 0, which the ground of tile 1, 0 beside it follows too.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 295, StartY = 100, StartHeight = 2, EndX = 295, EndY = 160, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var road = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsTrue(session.Workspace.IsModified("tile_1_0.map.terrain"), "The cutting reaches into the tile beside.");
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var modified = session.ModifiedFiles().ToList();
            var splines = summary.Tiles[0].Splines.ToList();

            var revert = session.RevertTile(summary, "tile_0_0.map");

            CollectionAssert.IsSupersetOf(revert.FilePaths(), new[] { "tile_0_0.map", "tile_0_0.map.terrain", "tile_1_0.map.terrain" });
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map"));
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(session.Workspace.IsModified("tile_1_0.map.terrain"));
            CollectionAssert.AreEquivalent(summary.Tiles, revert.TerrainTiles);
            CollectionAssert.AreEqual(new[] { 10, 11 }, summary.Tiles[0].Splines.Select(spline => spline.Id).ToArray());
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary), "Nothing is left to fit outside the step.");

            session.Undo(summary, revert);

            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            CollectionAssert.AreEquivalent(modified, session.ModifiedFiles());
            CollectionAssert.AreEqual(splines, summary.Tiles[0].Splines, "The road's own records are back, which its step holds.");
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary), "The terrain put back is the one fitted to the road.");

            // The road built before the revert is taken back as ever, with the terrain it fitted.
            session.Undo(summary, road);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(session.Workspace.IsModified("tile_1_0.map.terrain"));
            CollectionAssert.IsEmpty(session.ModifiedFiles());
            // Undoing a road leaves the range of heights the summary tells for a tile as it was; the records follow the files.
            CollectionAssert.AreEqual(new[] { 10, 11 }, summary.Tiles[0].Splines.Select(spline => spline.Id).ToArray());
            Assert.AreEqual(session.Read().SplineCount, summary.SplineCount);
        }

        [Test]
        public void UndoAndRedoOfARevertAreRefusedWithoutWritingWhenATerrainFileItWroteChangedSince()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 295, StartY = 100, StartHeight = 2, EndX = 295, EndY = 160, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);
            var revert = session.RevertTile(summary, "tile_0_0.map");
            CollectionAssert.Contains(revert.FilePaths().ToArray(), "tile_1_0.map.terrain");
            var reverted = session.Workspace.ReadAllBytes("tile_1_0.map.terrain");

            // The terrain beside is saved by another way, such as a terrain brush outside the history.
            session.Workspace.Save("tile_1_0.map.terrain", ChangedLastByte(reverted));
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var splines = summary.Tiles[0].Splines.ToList();

            var refused = Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, revert));

            StringAssert.Contains("tile_1_0.map.terrain was changed in the meantime", refused.Message);
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            Assert.IsTrue(revert.IsApplied);
            CollectionAssert.AreEqual(splines, summary.Tiles[0].Splines);

            // With the terrain as the revert left it, the undo goes through; the terrain changed after it refuses the redo.
            session.Workspace.Save("tile_1_0.map.terrain", reverted);
            session.Undo(summary, revert);
            var undone = session.Workspace.ReadAllBytes("tile_1_0.map.terrain");
            session.Workspace.Save("tile_1_0.map.terrain", ChangedLastByte(undone));
            files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            splines = summary.Tiles[0].Splines.ToList();

            refused = Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, revert));

            StringAssert.Contains("tile_1_0.map.terrain was changed in the meantime", refused.Message);
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            Assert.IsFalse(revert.IsApplied);
            CollectionAssert.AreEqual(splines, summary.Tiles[0].Splines);
        }

        private static byte[] ChangedLastByte(byte[] bytes)
        {
            var changed = (byte[])bytes.Clone();
            changed[changed.Length - 1] ^= 0x01;
            return changed;
        }

        [Test]
        public void TerrainIsLeftAloneBeyondARoadEndOnAJunctionAndLiesBelowTheSplineBeforeIt()
        {
            // A junction whose one connection point lies at its origin, facing south.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "junction.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n0\r\n180\r\n");
            var session = OpenProject();
            var summary = session.Read();
            summary.Tiles[0].Objects.Add(new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\junction.sco", Id = 90, LocalX = 100, LocalY = 260, Height = 2 });
            // 2 m high at x 100, where the ground lies at 5 m, ending on the junction's point.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);

            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            // Under the road 15 m before the end: 15 cm below its surface, as everywhere.
            Assert.AreEqual(2.00, terrain[20, 49], 1e-4);
            // 5 m before the end, within a grid diagonal: 15 cm below the lowest surface, under the junction's carriageway.
            Assert.AreEqual(2.00, terrain[20, 51], 1e-4);
            // Beside it the shoulder stays at the kerb, but the cell reaching under the road stays below it.
            Assert.AreEqual(2.00, terrain[21, 51], 1e-4);
            Assert.AreEqual(2.10, terrain[22, 51], 1e-4);
            // 5 m beyond the end, inside the junction, the ground stays as it was.
            Assert.AreEqual(5.0, terrain[20, 53], 1e-4);
            // The start is free, so slopes still round off around it, from the carriageway at an open end.
            Assert.AreEqual(1.95, terrain[20, 39], 1e-4);
        }

        [Test]
        public void TerrainUnderAJunctionPlacedHereFollowsItsCarriagewayOnceAFittedRoadJoinsIt()
        {
            // A junction 20 m square whose one connection point lies 10 m behind its origin, facing back.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "square.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            // Placed here: its ID lies above those of the original map. Its point is at 100, 260, where the road ends.
            var junction = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\square.sco", Id = 500, LocalX = 100, LocalY = 270, Height = 2 };
            summary.Tiles[0].Objects.Add(junction);
            Assert.AreEqual(string.Empty, session.JunctionTerrainState(summary).Replace(@"500 Sceneryobjects\Test\square.sco 0 0 100 270 2 0 0 0;", string.Empty));
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);

            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            // Under the junction, where the ground lies at 5 m and more: 5 cm below its carriageway at 2 m.
            Assert.AreEqual(1.95, terrain[20, 54], 1e-4);
            Assert.AreEqual(1.95, terrain[21, 55], 1e-4);
            // 5 m beside it on the shoulder: 5 cm below the kerb of the profile it suggests, 0.15 m high.
            Assert.AreEqual(2.10, terrain[23, 54], 1e-4);
            // 10 m beside it the cutting rises 1:1.5 from the shoulder, which reaches a grid diagonal.
            Assert.AreEqual(2.10 + (10.0 - 5.0 * Math.Sqrt(2.0)) / 1.5, terrain[24, 54], 1e-4);

            // Moved away from the road end, the junction is no longer joined: fitted again, the free road end rounds its
            // shoulder and slopes off around itself there instead, from the carriageway.
            junction.LocalX = 150;
            Assert.AreEqual(1, session.RefitAllTerrain(summary).Count);
            terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            Assert.AreEqual(1.95 + (10.0 - 5.0 * Math.Sqrt(2.0)) / 1.5, terrain[20, 54], 1e-4);
            // A junction of the original map keeps its terrain even when a fitted road joins it.
            junction.LocalX = 100;
            junction.Id = 90;
            session.RefitAllTerrain(summary);
            terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            Assert.AreEqual(5.0, terrain[20, 54], 1e-4);
        }

        [Test]
        public void FittingTheTerrainAroundMovedJunctionsGivesTheTerrainOfAFullFit()
        {
            // Four tiles in a row; a junction 20 m square whose one connection point lies 10 m behind its origin, facing back.
            WriteUtf16("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "",
                "[map]", "2", "0", "tile_2_0.map", "", "[map]", "3", "0", "tile_3_0.map", "");
            WriteUtf16("tile_2_0.map", "[version]", "14", "");
            WriteUtf16("tile_3_0.map", "[version]", "14", "");
            WriteTerrain("tile_2_0.map.terrain", 2);
            WriteTerrain("tile_3_0.map.terrain", 3);
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "square.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            var junction = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\square.sco", Id = 500, LocalX = 100, LocalY = 270, Height = 2 };
            summary.Tiles[0].Objects.Add(junction);
            // A fitted road ending on the junction's point, and one far away in tile 3, 0, which no junction reaches.
            foreach (var x in new[] { 100.0, 1000.0 })
                session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
                {
                    StartX = x, StartY = 200, StartHeight = 2, EndX = x, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
                }, null), @"Splines\road.sli", null, null, true);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary), "The terrain is fitted to the junction as it lies.");
            var places = session.JunctionTerrainPlaces(summary);
            Assert.AreEqual(session.JunctionTerrainState(summary), string.Concat(places.Select(place => place.State)));
            var far = session.Workspace.Stamp("tile_3_0.map.terrain");

            // Away from the road end, to the edge of its tile, out of its tile with coordinates outside, where the map has no tile, and back.
            foreach (var place in new[] { new[] { 150.0, 270.0 }, new[] { 295.0, 150.0 }, new[] { 310.0, 280.0 }, new[] { -5.0, 100.0 }, new[] { 100.0, 270.0 } })
            {
                junction.LocalX = place[0];
                junction.LocalY = place[1];
                var now = session.JunctionTerrainPlaces(summary);
                var fitted = session.RefitTerrainAtJunctions(summary, places, now);
                places = now;

                Assert.IsFalse(fitted.Exists(tile => tile.X == 3), "Tile 3, 0 lies beyond the junction's reach.");
                CollectionAssert.IsEmpty(session.RefitAllTerrain(summary), "A full fit after the junction moved to " + place[0] + ", " + place[1] + " changes nothing.");
            }
            Assert.AreEqual(far, session.Workspace.Stamp("tile_3_0.map.terrain"));
            // The junction away from the road and back: the terrain under it changed and came back.
            junction.LocalX = 150;
            var away = session.RefitTerrainAtJunctions(summary, places, session.JunctionTerrainPlaces(summary));
            CollectionAssert.Contains(away, summary.Tiles[0]);

            // Without the junctions the terrain was fitted to, the whole map is fitted.
            junction.LocalX = 100;
            CollectionAssert.Contains(session.RefitTerrainAtJunctions(summary, null, session.JunctionTerrainPlaces(summary)), summary.Tiles[0]);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary));
        }

        [Test]
        public void FittingTheTerrainAroundAJunctionThatTakesARoadEndFromAnotherGivesTheTerrainOfAFullFit()
        {
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "square.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            // Its point lies 60 m behind its origin, so it can take the road end while it lies well away from the other junction.
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "long.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-60\r\n180\r\n\r\n[boundingbox]\r\n30\r\n30\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            // The long junction comes first in the tile, so a road end on both points is joined to it and the square one leaves the fit.
            var taker = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\long.sco", Id = 501, LocalX = 200, LocalY = 150, Height = 2 };
            var square = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\square.sco", Id = 500, LocalX = 100, LocalY = 270, Height = 2 };
            summary.Tiles[0].Objects.Add(taker);
            summary.Tiles[0].Objects.Add(square);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary));
            var places = session.JunctionTerrainPlaces(summary);
            var underSquare = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[20, 54];
            Assert.AreEqual(1.95, underSquare, 1e-4, "The square junction is fitted.");

            // On the road end, then away again.
            foreach (var place in new[] { new[] { 100.0, 320.0 }, new[] { 200.0, 150.0 } })
            {
                taker.LocalX = place[0];
                taker.LocalY = place[1];
                var now = session.JunctionTerrainPlaces(summary);
                AssertLocalFitIsFullFit(session, summary, places, now, "the junction moved to " + place[0] + ", " + place[1]);
                places = now;
                CollectionAssert.IsEmpty(session.RefitAllTerrain(summary), "A full fit after the junction moved to " + place[0] + ", " + place[1] + " changes nothing.");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FittingTheTerrainAroundJunctionsGivesEveryTileTheBytesOfAFullFitFromTheSameStart(bool worldCoordinates)
        {
            // A grid of three by two tiles and a tile apart; on a [worldcoordinates] map at Berlin's latitude tiles are 371.9 m wide.
            var originX = worldCoordinates ? 2402 : 0;
            var originY = worldCoordinates ? 11279 : 0;
            var config = new List<string>();
            if (worldCoordinates)
                config.AddRange(new[] { "[worldcoordinates]", "" });
            config.AddRange(new[] { "[NextIDCode]", "100", "" });
            foreach (var place in new[] { new[] { 0, 0 }, new[] { 1, 0 }, new[] { 2, 0 }, new[] { 0, 1 }, new[] { 1, 1 }, new[] { 2, 1 }, new[] { 5, 0 } })
            {
                var name = "tile_" + (originX + place[0]) + "_" + (originY + place[1]) + ".map";
                config.AddRange(new[] { "[map]", (originX + place[0]).ToString(CultureInfo.InvariantCulture), (originY + place[1]).ToString(CultureInfo.InvariantCulture), name, "" });
                WriteUtf16(name, "[version]", "14", "");
                WriteUnevenTerrain(name + ".terrain", place[0], place[1]);
            }
            WriteUtf16("global.cfg", config.ToArray());
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "square.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            var size = summary.TileSizeMeters;
            Assert.AreEqual(worldCoordinates ? 371.9 : 300.0, size, 0.1);
            var home = summary.Tiles.Single(tile => tile.X == originX && tile.Y == originY);
            // Near the north-east corner of its tile: its point lies 20 m from both edges, where a fitted road ends.
            var junction = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\square.sco", Id = 500, LocalX = size - 20, LocalY = size - 10, Height = 2 };
            home.Objects.Add(junction);
            var westEdge = originX * size;
            var southEdge = originY * size;
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = westEdge + size - 20, StartY = southEdge + size - 100, StartHeight = 2, EndX = westEdge + size - 20, EndY = southEdge + size - 20,
                EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            // A fitted road in the tile apart, which no junction reaches.
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = westEdge + 5 * size + 100, StartY = southEdge + 100, StartHeight = 2, EndX = westEdge + 5 * size + 100, EndY = southEdge + 160,
                EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            session.RefitAllTerrain(summary);
            var places = session.JunctionTerrainPlaces(summary);
            var changedSomewhere = false;

            // Away across the corner with coordinates outside its tile, back onto the road end, from there straight into the tile two east
            // where no full fit looks (so the tiles where it lay have to be fitted as well as those where it lies), outside to the north,
            // back, outside to the west where the map has no tile, and back.
            foreach (var place in new[]
                     {
                         new[] { size + 5, size + 5 }, new[] { size - 20, size - 10 }, new[] { 2 * size + 150, 150.0 }, new[] { size - 15, size + 8 },
                         new[] { size - 20, size - 10 }, new[] { -5.0, size - 10 }, new[] { size - 20, size - 10 }
                     })
            {
                junction.LocalX = place[0];
                junction.LocalY = place[1];
                var now = session.JunctionTerrainPlaces(summary);
                var fitted = AssertLocalFitIsFullFit(session, summary, places, now, "the junction moved to " + place[0] + ", " + place[1]);
                places = now;
                changedSomewhere |= fitted.Count > 0;
                Assert.IsFalse(fitted.Exists(tile => tile.X == originX + 5), "The tile apart lies beyond the junction's reach.");
            }
            Assert.IsTrue(changedSomewhere, "Joining and leaving the road end changes the terrain.");
        }

        [Test]
        public void AJunctionLosingARoadEndToOneTwoTilesAwayGetsItsTerrainFittedToo()
        {
            // Four tiles in a row, tile 2, 0 listed first, so a road end on points of junctions in tiles 1 and 2 is joined to the one in tile 2.
            WriteUtf16("global.cfg", "[NextIDCode]", "100", "", "[map]", "2", "0", "tile_2_0.map", "", "[map]", "0", "0", "tile_0_0.map", "",
                "[map]", "1", "0", "tile_1_0.map", "", "[map]", "3", "0", "tile_3_0.map", "");
            foreach (var column in new[] { 0, 1, 2, 3 })
            {
                WriteUtf16("tile_" + column + "_0.map", "[version]", "14", "");
                WriteUnevenTerrain("tile_" + column + "_0.map.terrain", column, 0);
            }
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            // 100 m wide, its point 10 m behind its origin: its slopes reach out of its tile to the west.
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "wide.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n100\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            // Its point lies 246 m to the west and 10 m behind its origin, less than a tile away with what a road joined to it reaches.
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "arm.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n-246\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            var tile1 = summary.Tiles.Single(tile => tile.X == 1);
            var tile2 = summary.Tiles.Single(tile => tile.X == 2);
            // The wide junction at 355, 150 in the world, 10 m below the ground, with its point at 355, 140 where a fitted road ends.
            tile1.Objects.Add(new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\wide.sco", Id = 500, LocalX = 55, LocalY = 150, Height = -10 });
            var arm = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\arm.sco", Id = 501, LocalX = 150, LocalY = 250, Height = -10 };
            tile2.Objects.Add(arm);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 355, StartY = 60, StartHeight = -10, EndX = 355, EndY = 140, EndHeight = -10, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            session.RefitAllTerrain(summary);
            var places = session.JunctionTerrainPlaces(summary);
            var westBefore = session.Workspace.ReadAllBytes("tile_0_0.map.terrain");

            // The arm's point onto the road end: the wide junction leaves the fit, and the terrain two tiles from the arm, in tile 0, 0, changes.
            arm.LocalX = 1;
            arm.LocalY = 150;
            var now = session.JunctionTerrainPlaces(summary);
            AssertLocalFitIsFullFit(session, summary, places, now, "the arm took the road end");
            CollectionAssert.AreNotEqual(westBefore, session.Workspace.ReadAllBytes("tile_0_0.map.terrain"), "The wide junction's slopes left tile 0, 0.");
            places = now;

            // And back: the wide junction takes the road end again.
            arm.LocalX = 150;
            arm.LocalY = 250;
            AssertLocalFitIsFullFit(session, summary, places, session.JunctionTerrainPlaces(summary), "the arm let go of the road end");
            CollectionAssert.AreEqual(westBefore, session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
        }

        [Test]
        public void AJunctionReachingATileOrFurtherFitsTheWholeMap()
        {
            // Four tiles in a row with a fitted road in the last one.
            WriteUtf16("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "",
                "[map]", "2", "0", "tile_2_0.map", "", "[map]", "3", "0", "tile_3_0.map", "");
            WriteUtf16("tile_2_0.map", "[version]", "14", "");
            WriteUtf16("tile_3_0.map", "[version]", "14", "");
            WriteTerrain("tile_2_0.map.terrain", 2);
            WriteTerrain("tile_3_0.map.terrain", 3);
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "square.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-10\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            // Its point lies 400 m behind its origin, further than a tile.
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "far.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n-400\r\n180\r\n\r\n[boundingbox]\r\n20\r\n20\r\n1\r\n0\r\n0\r\n0\r\n");
            var session = OpenProject();
            var summary = session.Read();
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 1000, StartY = 200, StartHeight = 2, EndX = 1000, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            session.RefitAllTerrain(summary);
            var fittedFar = session.Workspace.ReadAllBytes("tile_3_0.map.terrain");
            // The terrain of tile 3, 0 put back to the original's, as if it had not been fitted: only a full fit mends it.
            session.Workspace.Revert("tile_3_0.map.terrain");
            CollectionAssert.AreNotEqual(fittedFar, session.Workspace.ReadAllBytes("tile_3_0.map.terrain"));
            var farTile = summary.Tiles.Single(tile => tile.X == 3);
            var places = session.JunctionTerrainPlaces(summary);

            // A junction reaching less than a tile is fitted around: tile 3, 0 stays as it is.
            summary.Tiles[0].Objects.Add(new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\square.sco", Id = 500, LocalX = 100, LocalY = 100, Height = 2 });
            var now = session.JunctionTerrainPlaces(summary);
            CollectionAssert.DoesNotContain(session.RefitTerrainAtJunctions(summary, places, now), farTile);
            places = now;
            CollectionAssert.AreNotEqual(fittedFar, session.Workspace.ReadAllBytes("tile_3_0.map.terrain"));

            // One reaching a tile or further fits the whole map, tile 3, 0 as well.
            summary.Tiles[0].Objects.Add(new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\far.sco", Id = 501, LocalX = 150, LocalY = 150, Height = 2 });
            CollectionAssert.Contains(session.RefitTerrainAtJunctions(summary, places, session.JunctionTerrainPlaces(summary)), farTile);
            CollectionAssert.AreEqual(fittedFar, session.Workspace.ReadAllBytes("tile_3_0.map.terrain"));
        }

        /// <summary>
        /// Fits the terrain around the junctions that changed from <paramref name="before"/> to <paramref name="now"/>, then puts every tile's
        /// terrain back as it was and fits the whole map from there: every tile's terrain has to come out byte for byte the same, also in
        /// tiles a full fit does not look at. Returns the tiles the local fit changed; the terrain is that of the full fit afterwards.
        /// </summary>
        private static List<OmsiTileSummary> AssertLocalFitIsFullFit(OmsiMapSession session, OmsiMapSummary summary,
            IReadOnlyList<OmsiJunctionTerrainPlace> before, IReadOnlyList<OmsiJunctionTerrainPlace> now, string what)
        {
            var start = TerrainFiles(session, summary);
            var fitted = session.RefitTerrainAtJunctions(summary, before, now);
            var local = TerrainFiles(session, summary);
            foreach (var file in start)
                session.Workspace.Save(file.Key, file.Value);
            session.RefitTerrainAtJunctions(summary, null, now);
            var full = TerrainFiles(session, summary);
            CollectionAssert.AreEquivalent(full.Keys, local.Keys);
            foreach (var file in full)
                Assert.IsTrue(file.Value.SequenceEqual(local[file.Key]), "After " + what + ", " + file.Key + " differs from a full fit from the same start.");
            return fitted;
        }

        /// <summary>The terrain file of every tile with terrain, as the workspace holds it.</summary>
        private static Dictionary<string, byte[]> TerrainFiles(OmsiMapSession session, OmsiMapSummary summary)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var tile in summary.Tiles)
                if (tile.IsAvailable && tile.HasTerrain)
                {
                    var path = OmsiRelativePath.Normalize(tile.FileName) + ".terrain";
                    files[path] = session.Workspace.ReadAllBytes(path);
                }
            return files;
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ASurfaceWithManyTrianglesAnswersBitForBitAsLookingAtEveryTriangleWould(int seed)
        {
            // A road piece's top as the terrain fit sees it (ADR 106): a carriageway in strips, kerbs rising at its rims, and markings laid a
            // centimetre above, some reaching the very rim; upright faces and slivers that cover no area, and copies of triangles at other
            // heights, which tie. The surface looks only at the triangles near a place; the answers have to be those of every triangle in turn.
            var random = new Random(seed);
            var corners = new List<double>();
            void Triangle(double ax, double ay, double ah, double bx, double by, double bh, double cx, double cy, double ch)
            {
                corners.AddRange(new[] { ax, ay, ah, bx, by, bh, cx, cy, ch });
            }
            var length = 40.0 + 20.0 * random.NextDouble();
            const double half = 6.0;
            for (var along = 0.0; along < length; along += 2.5)
            {
                var next = Math.Min(length, along + 2.5);
                var fall = -0.03 * along;
                var fallNext = -0.03 * next;
                for (var across = -half; across < half; across += 1.5)
                {
                    Triangle(across, along, fall, across + 1.5, along, fall, across + 1.5, next, fallNext);
                    Triangle(across, along, fall, across + 1.5, next, fallNext, across, next, fallNext);
                }
                foreach (var side in new[] { -1.0, 1.0 })
                {
                    // An upright kerb face, then the kerb's top half a metre wide.
                    var rim = side * half;
                    var outer = side * (half + 0.5);
                    Triangle(rim, along, fall, rim, next, fallNext, rim, next, fallNext + 0.15);
                    Triangle(rim, along, fall + 0.15, outer, along, fall + 0.15, outer, next, fallNext + 0.15);
                    Triangle(rim, along, fall + 0.15, outer, next, fallNext + 0.15, rim, next, fallNext + 0.15);
                }
            }
            for (var marking = 0; marking < 300; marking++)
            {
                var across = -half - 0.5 + (2.0 * half + 1.0) * random.NextDouble();
                var along = length * random.NextDouble();
                var width = 0.12 + 0.3 * random.NextDouble();
                var lift = 0.01 - 0.03 * along;
                // Every tenth on the outer rim exactly, every seventh a copy at another height of the triangle before it.
                if (marking % 10 == 0)
                    across = half + 0.5 - width;
                Triangle(across, along, lift, across + width, along, lift, across + width, Math.Min(length, along + 1.0), lift);
                if (marking % 7 == 0)
                {
                    var at = corners.Count - 9;
                    Triangle(corners[at], corners[at + 1], corners[at + 2] + 0.02, corners[at + 3], corners[at + 4], corners[at + 5] + 0.02,
                        corners[at + 6], corners[at + 7], corners[at + 8] + 0.02);
                }
                if (marking % 13 == 0)
                    Triangle(across, along, lift, across + width, along, lift, across + 2.0 * width, along, lift);
            }
            var surface = new OmsiObjectSurface(corners);
            Assert.Greater(surface.TriangleCount, 600);
            Assert.IsTrue(surface.HasGrid, "The triangles are sorted into cells.");

            var places = new List<double[]>();
            for (var y = -45.0; y <= length + 45.0; y += 0.73)
                for (var x = -half - 45.0; x <= half + 45.0; x += 0.61)
                    places.Add(new[] { x, y });
            // Corners and edges of triangles themselves, and the borders of the surface.
            for (var index = 0; index + 8 < corners.Count; index += 9 * 7)
            {
                places.Add(new[] { corners[index], corners[index + 1] });
                places.Add(new[] { (corners[index] + corners[index + 3]) / 2.0, (corners[index + 1] + corners[index + 4]) / 2.0 });
            }
            foreach (var x in new[] { -half - 0.5, half + 0.5, -half, half })
                for (var y = -1.0; y <= length + 1.0; y += 0.25)
                    places.Add(new[] { x, y });
            places.Add(new[] { double.NaN, 3.0 });
            places.Add(new[] { 1.0, double.NaN });
            places.Add(new[] { double.PositiveInfinity, 3.0 });
            places.Add(new[] { 1.0, double.NegativeInfinity });

            var on = 0;
            foreach (var place in places)
            {
                var where = place[0].ToString("R", CultureInfo.InvariantCulture) + ", " + place[1].ToString("R", CultureInfo.InvariantCulture);
                var lowest = surface.LowestAt(place[0], place[1]);
                Assert.AreEqual(Bits(LowestByEveryTriangle(corners, place[0], place[1])), Bits(lowest), "Lowest top at " + where);
                var nearest = surface.NearestHeight(place[0], place[1], out var distance);
                var expected = NearestByEveryTriangle(corners, place[0], place[1], out var expectedDistance);
                Assert.AreEqual(Bits(expected), Bits(nearest), "Nearest height at " + where);
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedDistance), BitConverter.DoubleToInt64Bits(distance), "Distance at " + where);
                if (lowest.HasValue)
                    on++;
            }
            Assert.Greater(on, 100, "Places on the surface were asked for.");
            // The surface's samples, every half metre over it, find the same places and tops as every triangle in turn gives them.
            var tile = new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true };
            var item = new OmsiObjectRecord { LocalX = 150, LocalY = 100, Height = 2.0 };
            var outline = new[] { new OmsiMapPoint(-half - 0.5, 0), new OmsiMapPoint(half + 0.5, 0), new OmsiMapPoint(half + 0.5, length), new OmsiMapPoint(-half - 0.5, length) };
            var piece = new OmsiShapedJunction(tile, item, new[] { outline }, 0.15, 300.0, surface);
            var sampled = new List<double>();
            piece.SampleSurface((x, y, height) => sampled.Add(height));
            var expectedSamples = new List<double>();
            surface.Bounds(out var minX, out var minY, out var maxX, out var maxY);
            var columns = (int)Math.Ceiling((maxX - minX) / 0.5);
            var rows = (int)Math.Ceiling((maxY - minY) / 0.5);
            for (var row = 0; row <= rows; row++)
                for (var column = 0; column <= columns; column++)
                {
                    var localX = Math.Min(maxX, minX + column * 0.5);
                    var localY = Math.Min(maxY, minY + row * 0.5);
                    var top = LowestByEveryTriangle(corners, localX, localY);
                    // The piece lies level (no pitch, no bank), so its plane is its height of 2 m everywhere.
                    if (top.HasValue)
                        expectedSamples.Add(2.0 + top.Value);
                }
            Assert.Greater(expectedSamples.Count, 500);
            CollectionAssert.AreEqual(expectedSamples.Select(BitConverter.DoubleToInt64Bits).ToList(), sampled.Select(BitConverter.DoubleToInt64Bits).ToList());
        }

        [Test]
        public void ASurfaceOfManyLargeTrianglesAnswersAsEveryTriangleToo()
        {
            // 2,000 triangles each over nearly all of a 20 m disc: too many cells each to list, so every triangle is looked at.
            var corners = new List<double>();
            for (var index = 0; index < 2000; index++)
            {
                var angle = index * 2.0 * Math.PI / 2000.0;
                corners.AddRange(new[] { 10.0 * Math.Cos(angle), 10.0 * Math.Sin(angle), 0.001 * index, -10.0 * Math.Cos(angle + 0.3), -10.0 * Math.Sin(angle + 0.3), 0.5,
                    -10.0 * Math.Cos(angle - 0.3), -10.0 * Math.Sin(angle - 0.3), -0.5 });
            }
            var surface = new OmsiObjectSurface(corners);
            Assert.IsFalse(surface.HasGrid, "Every triangle is looked at.");
            for (var y = -14.0; y <= 14.0; y += 1.7)
                for (var x = -14.0; x <= 14.0; x += 1.3)
                {
                    Assert.AreEqual(Bits(LowestByEveryTriangle(corners, x, y)), Bits(surface.LowestAt(x, y)), x + ", " + y);
                    Assert.AreEqual(Bits(NearestByEveryTriangle(corners, x, y, out var expected)), Bits(surface.NearestHeight(x, y, out var distance)), x + ", " + y);
                    Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(distance), x + ", " + y);
                }
        }

        [TestCase(0.9e-6, true)]
        [TestCase(1.2e-6, false)]
        public void AHigherEdgeJustWithinTheToleranceBeyondTheNearestWinsAlsoAfterFarTrianglesWerePassedOver(double beyond, bool wins)
        {
            // A low edge 1 m north of the place, then 600 triangles far away, passed over in runs of 16 and 256, then a higher edge just
            // over 1 m south. Edges within 1e-6 of the nearest tie and the highest counts, so the higher edge wins at 1 m + 0.9e-6 and
            // loses at 1 m + 1.2e-6, whatever runs of triangles before it were passed over. The distances are exact: the edge's nearest
            // point lies straight south of the place, so the root of its square gives the coordinate back.
            var corners = new List<double> { -1.0, 1.0, 0.0, 1.0, 1.0, 0.0, 0.0, 3.0, 0.0 };
            for (var filler = 0; filler < 600; filler++)
                corners.AddRange(new[] { 1000.0 + filler, 1000.0, 5.0, 1001.0 + filler, 1000.0, 5.0, 1000.0 + filler, 1001.0, 5.0 });
            var south = 1.0 + beyond;
            corners.AddRange(new[] { -1.0, -south, 1.0, 1.0, -south, 1.0, 0.0, -3.0, 1.0 });
            var surface = new OmsiObjectSurface(corners);

            var height = surface.NearestHeight(0.0, 0.0, out var distance);
            var expected = NearestByEveryTriangle(corners, 0.0, 0.0, out var expectedDistance);
            Assert.AreEqual(Bits(expected), Bits(height));
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedDistance), BitConverter.DoubleToInt64Bits(distance));
            Assert.AreEqual(wins ? 1.0 : 0.0, height);
            Assert.AreEqual(1.0, distance);
        }

        [Test]
        public void LocatingAPieceFurtherOutThanTheFitReachesLeavesItsRimAsideAndTheRestAsBefore()
        {
            var surface = new OmsiObjectSurface(new[] { 0.0, 0.0, 0.0, 10.0, 0.0, 0.0, 10.0, 10.0, 0.5, 0.0, 0.0, 0.0, 10.0, 10.0, 0.5, 0.0, 10.0, 0.5 });
            var tile = new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true };
            var item = new OmsiObjectRecord { LocalX = 100, LocalY = 100, Height = 2.0 };
            var square = new[] { new OmsiMapPoint(0, 0), new OmsiMapPoint(10, 0), new OmsiMapPoint(10, 10), new OmsiMapPoint(0, 10) };
            var piece = new OmsiShapedJunction(tile, item, new[] { square }, 0.15, 300.0, surface);
            for (var x = 40.0; x <= 170.0; x += 2.5)
            {
                Assert.IsTrue(piece.Locate(x, 104.0, out var outside, out var plane, out var rim));
                Assert.IsTrue(piece.Locate(x, 104.0, 40.0, out var outsideWithin, out var planeWithin, out var rimWithin));
                Assert.AreEqual(outside, outsideWithin);
                Assert.AreEqual(plane, planeWithin);
                Assert.IsTrue(rim.HasValue);
                if (outside > 40.0)
                    Assert.IsNull(rimWithin, "No rim " + outside + " m out.");
                else
                    Assert.AreEqual(rim, rimWithin, "The rim " + outside + " m out.");
            }
        }

        [Test]
        public void APieceMadeAgainWithMarkingsFitsTheTerrainAsAFullFitAndAByteEqualCopyChangesNothing()
        {
            // As a marking edit does (ADR 106): the piece is written again into a new folder, with its markings in its model a centimetre above
            // the carriageway, and the placed piece names the new file.
            WriteUtf16("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            WriteUnevenTerrain("tile_0_0.map.terrain", 0, 0);
            WriteUnevenTerrain("tile_1_0.map.terrain", 1, 0);
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            const string plain = "    4; -4;0;0;, 4;0;0;, 4;0;20;, -4;0;20;;\n    2; 3;0,1,2;, 3;0,2,3;;\n";
            const string marked = "    10; -4;0;0;, 4;0;0;, 4;0;20;, -4;0;20;, -0.1;0.01;2;, 0.1;0.01;2;, 0.1;0.01;6;, 3.88;0.01;2;, 4;0.01;2;, 4;0.01;18;;\n" +
                                  "    4; 3;0,1,2;, 3;0,2,3;, 3;4,5,6;, 3;7,8,9;;\n";
            string WritePiece(string name, string mesh)
            {
                var folder = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Roads", name);
                Directory.CreateDirectory(Path.Combine(folder, "model"));
                File.WriteAllText(Path.Combine(folder, "model", "model.x"), "xof 0303txt 0032\nMesh Piece {\n" + mesh + "}\n");
                File.WriteAllText(Path.Combine(folder, name + ".sco"), "MapWorks road piece: 1\r\n\r\n[mesh]\r\nmodel.x\r\n\r\n" +
                                                                       "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n0\r\n180\r\n");
                return @"Sceneryobjects\Mapforge\Roads\" + name + @"\" + name + ".sco";
            }
            var first = WritePiece("Road piece 500", plain);
            var session = OpenProject();
            var summary = session.Read();
            var piece = new OmsiObjectRecord { AssetPath = first, Id = 500, LocalX = 150, LocalY = 150, Height = 4 };
            summary.Tiles[0].Objects.Add(piece);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 80, StartHeight = 4, EndX = 150, EndY = 150, EndHeight = 4, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);
            session.RefitAllTerrain(summary);
            Assert.IsNotNull(new OmsiObjectOutlineCatalog(installation).Surface(first), "The piece offers its surface.");
            var places = session.JunctionTerrainPlaces(summary);

            // Made again with markings: the fit around it gives the bytes of a full fit.
            piece.AssetPath = WritePiece("Road piece 500_2", marked);
            var now = session.JunctionTerrainPlaces(summary);
            AssertLocalFitIsFullFit(session, summary, places, now, "the piece was made again with markings");
            places = now;
            var fitted = TerrainFiles(session, summary);

            // Made again with the very same files: nothing changes.
            var copy = WritePiece("Road piece 500_3", marked);
            piece.AssetPath = copy;
            now = session.JunctionTerrainPlaces(summary);
            CollectionAssert.IsEmpty(session.RefitTerrainAtJunctions(summary, places, now));
            foreach (var file in TerrainFiles(session, summary))
                CollectionAssert.AreEqual(fitted[file.Key], file.Value, file.Key);
            CollectionAssert.IsEmpty(session.RefitAllTerrain(summary));
        }

        private static long? Bits(double? value)
        {
            return value.HasValue ? BitConverter.DoubleToInt64Bits(value.Value) : (long?)null;
        }

        /// <summary><see cref="OmsiObjectSurface.LowestAt"/> as it was before its triangles were sorted into cells: every triangle in turn.</summary>
        private static double? LowestByEveryTriangle(IReadOnlyList<double> corners, double x, double y)
        {
            double? lowest = null;
            for (var at = 0; at + 8 < corners.Count; at += 9)
            {
                double ax = corners[at], ay = corners[at + 1], bx = corners[at + 3], by = corners[at + 4], cx = corners[at + 6], cy = corners[at + 7];
                if (x < Math.Min(ax, Math.Min(bx, cx)) - 1e-9 || y < Math.Min(ay, Math.Min(by, cy)) - 1e-9 ||
                    x > Math.Max(ax, Math.Max(bx, cx)) + 1e-9 || y > Math.Max(ay, Math.Max(by, cy)) + 1e-9)
                    continue;
                var area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
                if (Math.Abs(area) < 1e-9)
                    continue;
                var u = ((bx - x) * (cy - y) - (cx - x) * (by - y)) / area;
                var v = ((cx - x) * (ay - y) - (ax - x) * (cy - y)) / area;
                var w = 1.0 - u - v;
                if (u < -1e-9 || v < -1e-9 || w < -1e-9)
                    continue;
                var height = u * corners[at + 2] + v * corners[at + 5] + w * corners[at + 8];
                if (!lowest.HasValue || height < lowest.Value)
                    lowest = height;
            }
            return lowest;
        }

        /// <summary><see cref="OmsiObjectSurface.NearestHeight"/> as it was before far triangles were passed over: every edge in turn.</summary>
        private static double? NearestByEveryTriangle(IReadOnlyList<double> corners, double x, double y, out double distance)
        {
            distance = double.MaxValue;
            var on = LowestByEveryTriangle(corners, x, y);
            if (on.HasValue)
            {
                distance = 0.0;
                return on;
            }
            double? height = null;
            for (var at = 0; at + 8 < corners.Count; at += 9)
            {
                double ax = corners[at], ay = corners[at + 1], bx = corners[at + 3], by = corners[at + 4], cx = corners[at + 6], cy = corners[at + 7];
                if (Math.Abs((bx - ax) * (cy - ay) - (cx - ax) * (by - ay)) < 1e-9)
                    continue;
                for (var edge = 0; edge < 3; edge++)
                {
                    var from = at + edge * 3;
                    var to = at + (edge + 1) % 3 * 3;
                    double px = corners[from], py = corners[from + 1], qx = corners[to], qy = corners[to + 1];
                    var dx = qx - px;
                    var dy = qy - py;
                    var lengthSquared = dx * dx + dy * dy;
                    var t = lengthSquared < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - px) * dx + (y - py) * dy) / lengthSquared));
                    var ex = px + dx * t - x;
                    var ey = py + dy * t - y;
                    var reach = Math.Sqrt(ex * ex + ey * ey);
                    var value = corners[from + 2] + (corners[to + 2] - corners[from + 2]) * t;
                    if (reach < distance - 1e-6)
                    {
                        distance = reach;
                        height = value;
                    }
                    else if (reach <= distance + 1e-6 && (!height.HasValue || value > height.Value))
                    {
                        distance = Math.Min(distance, reach);
                        height = value;
                    }
                }
            }
            return height;
        }

        /// <summary>A terrain rising unevenly to the north-east, a little different in every tile, whatever the tile size.</summary>
        private void WriteUnevenTerrain(string relative, int column, int row)
        {
            var bytes = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, bytes, 0, 4);
            for (var y = 0; y < OmsiTerrain.Resolution; y++)
                for (var x = 0; x < OmsiTerrain.Resolution; x++)
                {
                    var height = 3.0 + 0.02 * (column * 60 + x) + 0.03 * (row * 60 + y) + 0.4 * Math.Sin((column * 60 + x) / 5.0) * Math.Cos((row * 60 + y) / 7.0);
                    Buffer.BlockCopy(BitConverter.GetBytes((float)height), 0, bytes, 4 + (y * OmsiTerrain.Resolution + x) * 4, 4);
                }
            File.WriteAllBytes(Path.Combine(mapFolder, relative), bytes);
        }

        [Test]
        public void TheMapCheckSumsUpTheConnectionPointsOfJunctions()
        {
            using var english = EnglishTexts.Use();
            // One point where spline 10 starts, 2 m high and facing along it, and one 10 m to the left with nothing there.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "junction.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n0\r\n0\r\n\r\n[splinehelper]\r\nSplines\\road.sli\r\n-10\r\n0\r\n0\r\n270\r\n");
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            summary.Tiles[0].Objects.Add(new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\junction.sco", Id = 90, LocalX = 100, LocalY = 100, Height = 2 });

            var section = OmsiMapCheck.Run(summary, new OmsiFolderSource(mapFolder), installation).Sections.Single(candidate => candidate.Key == "Junctions");

            Assert.AreEqual(OmsiCheckStatus.Note, section.Status);
            Assert.AreEqual("1 of 2 connection points of 1 junction objects are connected; 0 to review, 0 invalid, 1 free.", section.Summary);
            CollectionAssert.AreEqual(new[] { "free: #90 junction in tile 0, 0: Point 2 is not connected." }, section.Findings);
            Assert.AreSame(summary.Tiles[0], section.Tile);
        }

        [Test]
        public void SplittingASplineKeepsTheRoadAndJoinsBothPartsAndTheNeighbour()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tileBefore = File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map"));
            // A curved road rising from 2 m to 5 m in one piece, and a straight road going on from its end.
            var curve = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 140, EndY = 250, EndHeight = 5, HeightMode = OmsiRoadHeightMode.Manual,
                MaximumPieceLength = 200
            }, null), @"Splines\road.sli", null, null);
            OmsiSplineRecord Spline(int id) => summary.Tiles[0].Splines.Single(candidate => candidate.Id == id);
            var curveId = curve.SplineIds.Single();
            var original = Spline(curveId);
            var end = new OmsiSplineEnd(summary.Tiles[0], original, true);
            var endPosition = end.Position(300);
            var on = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = endPosition.X, StartY = endPosition.Y, StartHeadingDegrees = end.OutwardHeadingDegrees, StartHeight = 5, EndX = 170, EndY = 270,
                EndHeight = 5, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null), @"Splines\road.sli", end, null);
            var onId = on.SplineIds.Single();
            var length = Spline(curveId).LengthMeters;
            var endHeading = new OmsiSplineEnd(summary.Tiles[0], Spline(curveId), true).OutwardHeadingDegrees;
            var stations = new[] { 0.0, 5.0, 15.0, length * 0.5, length };
            var heightsBefore = stations.Select(station => Spline(curveId).HeightAt(station)).ToArray();

            var result = session.SplitSpline(summary, summary.Tiles[0], Spline(curveId), 15);

            Assert.IsTrue(result.Succeeded);
            var newId = result.Change.SplineIds[1];
            var first = Spline(curveId);
            var second = Spline(newId);
            Assert.AreEqual(newId, first.NextId);
            Assert.AreEqual(curveId, second.PreviousId);
            Assert.AreEqual(onId, second.NextId);
            Assert.AreEqual(newId, Spline(onId).PreviousId);
            Assert.AreEqual(15.0, first.LengthMeters, 1e-6);
            Assert.AreEqual(length, first.LengthMeters + second.LengthMeters, 1e-6);
            Assert.AreEqual(first.RadiusMeters, second.RadiusMeters, 1e-9);
            // The parts meet without a gap, kink or step, and the second ends where the spline ended.
            var joint = new OmsiSplineEnd(summary.Tiles[0], first, true);
            var start = new OmsiSplineEnd(summary.Tiles[0], second, false);
            Assert.AreEqual(0.0, Distance(joint.Position(300), start.Position(300)), 1e-4);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(joint.OutwardHeadingDegrees + 180.0 - start.OutwardHeadingDegrees), 1e-4);
            Assert.AreEqual(first.EndHeight, second.Height, 1e-4);
            Assert.AreEqual(first.GradientEndPercent, second.GradientStartPercent, 1e-4);
            Assert.AreEqual(0.0, Distance(endPosition, new OmsiSplineEnd(summary.Tiles[0], second, true).Position(300)), 1e-4);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(endHeading - new OmsiSplineEnd(summary.Tiles[0], second, true).OutwardHeadingDegrees), 1e-4);
            Assert.AreEqual(5.0, second.EndHeight, 1e-4);
            // Both parts draw the heights the whole spline drew, and meet at the same height at the cut.
            Assert.AreEqual(first.HeightAt(first.LengthMeters), second.HeightAt(0.0), 1e-4);
            for (var index = 0; index < stations.Length; index++)
            {
                var station = stations[index];
                var height = station <= 15.0 ? first.HeightAt(station) : second.HeightAt(station - 15.0);
                Assert.AreEqual(heightsBefore[index], height, 1e-4, "station " + station);
            }

            // Undo puts the one spline back, redo splits it again.
            session.Undo(summary, result.Change);
            Assert.IsFalse(summary.Tiles[0].Splines.Exists(candidate => candidate.Id == newId));
            Assert.AreEqual(onId, Spline(curveId).NextId);
            session.Redo(summary, result.Change);
            Assert.AreEqual(newId, Spline(onId).PreviousId);

            // Too close to an end, and on a spline with a row of lamps along it, nothing is split.
            Assert.Throws<InvalidOperationException>(() => session.SplitSpline(summary, summary.Tiles[0], Spline(curveId), 0.2));
            var blocked = session.SplitSpline(summary, summary.Tiles[0], Spline(11), 10);
            Assert.IsFalse(blocked.Succeeded);
            CollectionAssert.IsNotEmpty(blocked.Blockers);
            // The original map is never written.
            CollectionAssert.AreEqual(tileBefore, File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map")));
        }

        [Test]
        public void AJunctionInsertedIntoARoadSitsOnItsCentreLineAndIsJoinedOnBothSides()
        {
            // A T junction: one arm 7 m ahead, two 7 m to the right and left, facing out.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "tee.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n7\r\n0\r\n\r\n" +
                "[splinehelper]\r\nSplines\\road.sli\r\n7\r\n0\r\n0\r\n90\r\n\r\n" +
                "[splinehelper]\r\nSplines\\road.sli\r\n-7\r\n0\r\n0\r\n-90\r\n");
            const string tee = @"Sceneryobjects\Test\tee.sco";
            var session = OpenProject();
            var summary = session.Read();
            // A straight road 100 m north from 100, 180 at 2 m, in four pieces.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 180, StartHeight = 2, EndX = 100, EndY = 280, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var tileBytes = session.Workspace.ReadAllBytes("tile_0_0.map");
            var catalog = new OmsiJunctionCatalog(installation);
            // The pointer lies east of the road at 230: the third arm points east.
            var spline = summary.Tiles[0].Splines.Single(candidate => candidate.Id == road.SplineIds[1]);
            var plan = OmsiJunctionInsertion.Plan(summary, catalog, tee, summary.Tiles[0], spline, 25.0, 110, 230);

            Assert.IsNull(plan.Problem);
            Assert.AreEqual(90.0, plan.HeadingDegrees, 1e-6);
            Assert.AreEqual(100.0, plan.Position.X, 1e-6);
            Assert.AreEqual(230.0, plan.Position.Y, 1e-6);
            Assert.AreEqual(2.0, plan.Height, 1e-6);
            Assert.AreEqual(223.0, plan.PortAtStart.Position.Y, 1e-6);
            Assert.AreEqual(237.0, plan.PortAtEnd.Position.Y, 1e-6);

            var result = session.InsertJunction(summary, plan);

            Assert.IsTrue(result.Succeeded);
            var ports = catalog.Ports(summary.Tiles[0], result.Junction, 300);
            var checks = OmsiJunctionCatalog.Check(summary, ports);
            Assert.AreEqual(OmsiJunctionPortState.Unconnected, checks[0].State);
            Assert.AreEqual(OmsiJunctionPortState.Connected, checks[1].State, checks[1].Message);
            Assert.AreEqual(OmsiJunctionPortState.Connected, checks[2].State, checks[2].Message);
            // No road runs under the junction, and the road keeps its two open ends plus one at each connection point.
            foreach (var piece in summary.Tiles[0].Splines.Where(candidate => candidate.Id >= road.SplineIds[0]))
            {
                OmsiMapGeometry.GetLocalFrameAt(piece, piece.LengthMeters / 2.0, out var middle, out _);
                Assert.IsFalse(middle.X > 99 && middle.X < 101 && middle.Y > 223 && middle.Y < 237, "spline " + piece.Id + " runs under the junction");
            }
            // Every piece runs north as the road did, also the one after the junction, so a profile that differs left and
            // right stays the right way round.
            foreach (var piece in summary.Tiles[0].Splines.Where(candidate => candidate.Id >= road.SplineIds[0]))
                Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(piece.HeadingDegrees), 1e-6, "spline " + piece.Id);
            var freeEnds = summary.Tiles[0].Splines.Where(candidate => candidate.Id >= road.SplineIds[0])
                .SelectMany(candidate => new[] { new OmsiSplineEnd(summary.Tiles[0], candidate, false), new OmsiSplineEnd(summary.Tiles[0], candidate, true) })
                .Count(end => end.IsFree);
            Assert.AreEqual(4, freeEnds);

            // Taking every step back, the last first, leaves the road as it was.
            foreach (var step in result.Steps.Reverse())
            {
                if (step is OmsiSplineChange change)
                    session.Undo(summary, change);
                else
                    session.Undo(summary, (OmsiObjectChange)step);
            }
            CollectionAssert.AreEqual(tileBytes, session.Workspace.ReadAllBytes("tile_0_0.map"));
        }

        [Test]
        public void TurningAnArmOfAMadeJunctionMakesItAgainAndLeadsEveryJoinedRoadToItsPoint()
        {
            // The map's road profile with a lane each way, so junctions can be made of it.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            File.WriteAllText(Path.Combine(installation, "Splines", "road.sli"),
                "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n" +
                "[path]\r\n0\r\n-2\r\n0.15\r\n3.5\r\n1\r\n[path]\r\n0\r\n2\r\n0.15\r\n3.5\r\n0\r\n");
            var profiles = new OmsiSplineProfileCatalog(installation);
            var road = profiles.Get(@"Splines\road.sli");
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var built = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 180, StartHeight = 2, EndX = 100, EndY = 280, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            // A T junction made of the road with its side arm east, inserted into the road at 230 ...
            var tee = OmsiJunctionGenerator.Junction(OmsiRoadJunctions.Arms(@"Splines\road.sli", road, @"Splines\road.sli", road, new double[0], new[] { 90.0 }),
                null, "Tee");
            var teePath = OmsiGeneratedObjectStore.Write(installation, "Roads", "Tee", tee);
            var catalog = new OmsiJunctionCatalog(installation);
            var spline = tile.Splines.Single(candidate => candidate.Id == built.SplineIds[1]);
            var insertion = session.InsertJunction(summary, OmsiJunctionInsertion.Plan(summary, catalog, teePath, tile, spline, 25.0, 110, 230,
                OmsiRoadJunctions.MainPair(catalog.Helpers(teePath))));
            Assert.IsTrue(insertion.Succeeded);
            var junction = insertion.Junction;
            // ... and a street leaving its east point.
            var east = catalog.Ports(tile, junction, 300).Single(port => Math.Abs(OmsiRoadPlanner.Normalize(port.OutwardHeadingDegrees - 90.0)) < 1e-6);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = east.Position.X, StartY = east.Position.Y, StartHeadingDegrees = east.OutwardHeadingDegrees, StartHeight = east.Height,
                EndX = east.Position.X + 40, EndY = east.Position.Y, EndHeight = east.Height, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var tileBytes = session.Workspace.ReadAllBytes("tile_0_0.map");

            var made = OmsiGeneratedJunction.Read(installation, teePath, profiles.Get);
            Assert.IsNotNull(made);
            Assert.IsTrue(made.SidesKnown);
            var rebuild = OmsiJunctionRebuild.Prepare(summary, catalog, made, tile, junction);
            for (var index = 0; index < made.Arms.Count; index++)
                Assert.IsNotNull(rebuild.JoinedAt(index), "no road at point " + (index + 1));
            var side = made.Arms.FindIndex(arm => !arm.Main);
            // The side arm stays 30° clear of the road's arms, between them.
            Assert.AreEqual(30.0, rebuild.PlanTurn(side, 10, null).HeadingDegrees, 1e-9);
            Assert.AreEqual(150.0, rebuild.PlanTurn(side, 200, null).HeadingDegrees, 1e-9);

            var turn = rebuild.PlanTurn(side, 60, null);
            Assert.IsFalse(turn.HasErrors, turn.Problem ?? string.Join("; ", turn.Leads.SelectMany(lead => lead.Piece.Issues).Select(issue => issue.Message)));
            // Nearer the street, the corner ahead needs more room: that arm grows past the 5 m piece leading to it, so its road
            // is cut 5 m beyond the new point, at the joint 0.7 m further on, and runs on from there as before.
            var ahead = made.Arms.FindIndex(arm => arm.Main && Math.Abs(arm.HeadingDegrees) < 1e-6);
            var aheadLead = turn.Leads.Single(lead => lead.Arm == ahead);
            Assert.Greater(aheadLead.Port.Position.Y, 242.0);
            Assert.AreEqual(255.0, aheadLead.Cut.Y, 1e-6);
            Assert.GreaterOrEqual(aheadLead.Cut.Y - aheadLead.Port.Position.Y, OmsiJunctionInsertion.ConnectorMeters);
            var beyond = tile.Splines.Single(candidate => Math.Abs(new OmsiSplineEnd(tile, candidate, false).Position(300).Y - 255.0) < 1e-6);
            var beyondLength = beyond.LengthMeters;
            var again = OmsiGeneratedObjectStore.Write(installation, "Roads", made.Name, OmsiJunctionGenerator.Junction(turn.Arms, null, "Tee"));
            var result = session.RebuildJunction(summary, rebuild, turn, again);
            Assert.IsTrue(result.Succeeded);
            StringAssert.EndsWith(@"Tee_2\Tee_2.sco", again);
            Assert.AreEqual(again, junction.AssetPath);
            // Every road meets its point again, the street at its new heading.
            var checks = OmsiJunctionCatalog.Check(summary, catalog.Ports(tile, junction, 300));
            foreach (var check in checks)
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
            Assert.IsTrue(checks.Any(check => Math.Abs(OmsiRoadPlanner.Normalize(check.Port.OutwardHeadingDegrees - 60.0)) < 1e-6));
            Assert.AreEqual(beyondLength, tile.Splines.Single(candidate => candidate.Id == beyond.Id).LengthMeters, 1e-9);

            // Taking every step back, the last first, leaves the junction and the roads as they were.
            foreach (var step in result.Steps.Reverse())
            {
                if (step is OmsiSplineChange change)
                    session.Undo(summary, change);
                else
                    session.Undo(summary, (OmsiObjectChange)step);
            }
            Assert.AreEqual(teePath, junction.AssetPath);
            CollectionAssert.AreEqual(tileBytes, session.Workspace.ReadAllBytes("tile_0_0.map"));
            // Redoing the replacement names the junction made again.
            session.Redo(summary, (OmsiObjectChange)result.Steps[0]);
            Assert.AreEqual(again, junction.AssetPath);
        }

        [Test]
        public void ARowAlongARoadIsLaidAsOneRecordPerTileThatOmsiPlacesAsPlanned()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A road east at y 100: from 200 to 290 in tile 0, then a second one built from 420 back west, ending on the
            // first, so the chain runs against it in tile 1.
            var first = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 290, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var firstEnd = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == first.SplineIds.Last()), true);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 420, StartY = 100, StartHeight = 2, StartHeadingDegrees = 270, EndX = 290, EndY = 100, EndHeight = 2,
                EndJoinHeadingDegrees = 270, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, firstEnd);
            var tilesBefore = new[] { session.Workspace.ReadAllBytes("tile_0_0.map"), session.Workspace.ReadAllBytes("tile_1_0.map") };
            var layout = new OmsiSplineAttachmentLayout(summary);
            var start = summary.Tiles[0].Splines.Single(spline => spline.Id == first.SplineIds[0]);
            var request = new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 };

            var plan = OmsiAttachmentRows.Plan(summary, layout, summary.Tiles[0], start, request);

            // 220 m of road: eleven lamps 20 m apart, 10 m in from both ends, 6 m south of the road (right of east).
            Assert.IsNull(plan.Problem);
            Assert.AreEqual(220.0, plan.Chain.Last().End, 1e-6);
            Assert.AreEqual(11, plan.Objects.Count);
            for (var number = 0; number < 11; number++)
            {
                Assert.AreEqual(210.0 + 20 * number, plan.Objects[number].WorldX, 1e-6);
                Assert.AreEqual(94.0, plan.Objects[number].WorldY, 1e-6);
            }
            // One record per tile: five lamps in tile 0, six in tile 1 counted from the chain's other end.
            Assert.AreEqual(2, plan.Parts.Count);
            Assert.AreSame(summary.Tiles[0], plan.Parts[0].Tile);
            Assert.AreEqual(5, plan.Parts[0].Count);
            Assert.AreSame(summary.Tiles[1], plan.Parts[1].Tile);
            Assert.AreEqual(6, plan.Parts[1].Count);
            Assert.AreEqual(-6.0, plan.Parts[1].LateralOffset, 1e-9);

            var change = session.AddAttachmentRow(summary, plan);

            // Read again from the files, OMSI's way of laying rows gives exactly the planned lamps.
            var reread = session.Read();
            var placed = new List<OmsiPlacedAttachment>();
            var rereadLayout = new OmsiSplineAttachmentLayout(reread);
            foreach (var tile in reread.Tiles)
                foreach (var row in tile.SplineAttachments.Where(item => item.AssetPath == @"Sceneryobjects\lamp.sco"))
                    placed.AddRange(rereadLayout.Place(tile, row));
            Assert.AreEqual(11, placed.Count);
            foreach (var lamp in plan.Objects)
                Assert.IsTrue(placed.Any(item => Math.Abs(item.WorldX - lamp.WorldX) < 0.01 && Math.Abs(item.WorldY - lamp.WorldY) < 0.01), "no lamp at " + lamp.WorldX);
            Assert.AreEqual(2, change.Added.Count);
            Assert.AreEqual(1, summary.Tiles[1].SplineAttachments.Count(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));

            // Deleting the part in tile 1 and taking everything back leaves the tiles as they were.
            var deletion = session.DeleteAttachmentRow(summary, summary.Tiles[1], change.Added[1].Value);
            Assert.IsTrue(deletion.Succeeded);
            Assert.AreEqual(0, summary.Tiles[1].SplineAttachments.Count(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));
            session.Undo(summary, deletion.Change);
            session.Undo(summary, change);
            CollectionAssert.AreEqual(tilesBefore[0], session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(tilesBefore[1], session.Workspace.ReadAllBytes("tile_1_0.map"));
            Assert.AreEqual(0, summary.Tiles[0].SplineAttachments.Count(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));
            session.Redo(summary, change);
            Assert.AreEqual(1, summary.Tiles[0].SplineAttachments.Count(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));

            // Between two points along the road: from 30 m to 75 m, every 20 m.
            var part = OmsiAttachmentRows.Plan(summary, layout, summary.Tiles[0], start, request, 75, 30);
            Assert.AreEqual(new[] { 230.0, 250.0, 270.0 }, part.Objects.Select(item => Math.Round(item.WorldX, 6)).ToArray());
        }

        [Test]
        public void TheTerrainBrushRaisesTheGroundWhereTilesMeetAlikeAndIsTakenBackAsOneStep()
        {
            WriteUtf16("global.cfg", "[friendlyname]", "Roadtown", "", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            var session = OpenProject();
            var summary = session.Read();
            var stroke = session.BeginTerrainStroke(summary);

            // Raised for a second at half strength on the edge between the tiles, at x 300, where the slope lies at 15 m.
            var touched = session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Raise, 300, 100, 20, 0.5, 1.0);
            CollectionAssert.AreEquivalent(summary.Tiles.Where(tile => tile.Y == 0 && tile.X <= 1), touched);
            var change = session.EndTerrainStroke(summary, stroke);

            var west = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            var east = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"));
            Assert.AreEqual(21.0, west[60, 20], 1e-4);
            Assert.AreEqual(21.0, east[0, 20], 1e-4);
            // 10 m off, (1 − 0.25)² of it.
            Assert.AreEqual(14.5 + 6.0 * 0.5625, west[58, 20], 1e-4);
            Assert.AreEqual(west[60, 22], east[0, 22], 1e-6);
            Assert.AreEqual(0.05 * 250, west[50, 20], 1e-4);
            Assert.IsTrue(session.Workspace.IsModified(@"Mapforge\Terrain\tile_0_0.map.terrain"));

            session.Undo(summary, change);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(session.Workspace.IsModified("tile_1_0.map.terrain"));
            Assert.IsFalse(session.Workspace.IsModified(@"Mapforge\Terrain\tile_0_0.map.terrain"));
            session.Redo(summary, change);
            Assert.AreEqual(21.0, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"))[0, 20], 1e-4);

            // An export takes the ground as shown, not the shaped ground kept for the project.
            var target = Path.Combine(Directory.GetParent(mapFolder).FullName, "Roadtown (MapWorks)");
            var report = OmsiMapExporter.Export(session.Workspace, target, "Roadtown (MapWorks)");
            Assert.AreEqual(21.0, OmsiTerrain.Parse(File.ReadAllBytes(Path.Combine(target, "tile_1_0.map.terrain")))[0, 20], 1e-4);
            Assert.IsFalse(Directory.Exists(Path.Combine(target, "Mapforge")));
            Assert.IsFalse(report.EditedFiles.Exists(file => file.StartsWith("Mapforge", StringComparison.OrdinalIgnoreCase)));
        }

        [Test]
        public void DeferredTerrainStrokeSkipsDiskWritesUntilEndTerrainStroke()
        {
            WriteUtf16("global.cfg", "[friendlyname]", "Roadtown", "", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            var session = OpenProject();
            var summary = session.Read();
            var writesBefore = session.Workspace.WriteCount;
            var stroke = session.BeginTerrainStroke(summary);

            var touched = session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Raise, 300, 100, 20, 0.5, 1.0, writeNow: false);
            CollectionAssert.AreEquivalent(summary.Tiles.Where(tile => tile.Y == 0 && tile.X <= 1), touched);
            Assert.AreEqual(writesBefore, session.Workspace.WriteCount, "Deferred sculpting must not write to disk during the stroke.");
            CollectionAssert.IsEmpty(stroke.WrittenTiles);

            var liveWest = stroke.GetShownTerrain(summary.Tiles.First(tile => tile.X == 0 && tile.Y == 0));
            var liveEast = stroke.GetShownTerrain(summary.Tiles.First(tile => tile.X == 1 && tile.Y == 0));
            Assert.IsNotNull(liveWest);
            Assert.IsNotNull(liveEast);
            Assert.AreEqual(21.0, liveWest[60, 20], 1e-4);
            Assert.AreEqual(21.0, liveEast[0, 20], 1e-4);

            var change = session.EndTerrainStroke(summary, stroke);
            Assert.IsNotNull(change);
            var west = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            var east = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"));
            Assert.AreEqual(21.0, west[60, 20], 1e-4);
            Assert.AreEqual(21.0, east[0, 20], 1e-4);

            session.Undo(summary, change);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(session.Workspace.IsModified("tile_1_0.map.terrain"));
            session.Redo(summary, change);
            Assert.AreEqual(21.0, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"))[0, 20], 1e-4);
        }

        [Test]
        public void FlattenSmoothRoughenAndRampShapeTheGroundAsOpenMapperDoes()
        {
            var session = OpenProject();
            var summary = session.Read();
            var stroke = session.BeginTerrainStroke(summary);
            // Away from the roads at x 100 and 200: flatten at full strength puts the middle right on the height;
            // smoothing leaves an even slope as it is.
            stroke.FlattenTo = 10.0;
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Flatten, 60, 200, 15, 1.0, 1.0);
            Assert.AreEqual(10.0, stroke.HeightAt(60, 200).Value, 1e-4);
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Smooth, 240, 200, 15, 1.0, 1.0);
            Assert.AreEqual(12.0, stroke.HeightAt(240, 200).Value, 1e-4);
            // Roughening moves the ground by the rolls of that place.
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Roughen, 250, 260, 15, 1.0, 0.5);
            Assert.AreEqual(12.5 + OmsiTerrainBrush.Rolls(250, 260) * 1.5, stroke.HeightAt(250, 260).Value, 1e-4);
            for (var x = -500.0; x < 500.0; x += 7.3)
            {
                Assert.LessOrEqual(Math.Abs(OmsiTerrainBrush.Rolls(x, x * 0.7)), 1.0);
                Assert.Less(Math.Abs(OmsiTerrainBrush.Rolls(x, 3) - OmsiTerrainBrush.Rolls(x + 0.05, 3)), 0.05);
            }

            // A ramp from the flattened 10 m at x 60 up the slope to 12.5 m at x 250: even between, as wide as the brush.
            session.ApplyTerrainRamp(stroke, 60, 200, 250, 200, 10, out var gradient);
            Assert.AreEqual(2.5 / 190 * 100, gradient, 1e-3);
            Assert.AreEqual(10.0 + 2.5 * 95 / 190, stroke.HeightAt(155, 200).Value, 1e-3);
            Assert.AreEqual(10.0 + 2.5 * 95 / 190, stroke.HeightAt(155, 205).Value, 1e-3);
            Assert.AreEqual(0.05 * 155, stroke.HeightAt(155, 215).Value, 1e-4);
            Assert.IsNotNull(session.EndTerrainStroke(summary, stroke));
        }

        [Test]
        public void GroundShapedByHandStaysWhenARoadFittedIntoItGoesAndNeverRisesThroughARoad()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A road with terrain fitting at x 100, 2 m high in a cutting through the 5 m ground.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, true);

            // Raising beside the road and on it: beside, the ground rises; on the road it stays where it was.
            var stroke = session.BeginTerrainStroke(summary);
            var onRoad = stroke.HeightAt(100, 230).Value;
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Raise, 160, 230, 20, 0.5, 1.0);
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Raise, 100, 230, 20, 0.5, 1.0);
            Assert.LessOrEqual(stroke.HeightAt(100, 230).Value, Math.Max(onRoad, 2.0 - 0.12) + 1e-4);
            var change = session.EndTerrainStroke(summary, stroke);
            Assert.AreEqual(0.05 * 160 + 6.0, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[32, 46], 1e-4);

            // Without the road the shaped ground comes back, not the original: the raise at x 160 stays.
            foreach (var id in road.SplineIds.AsEnumerable().Reverse())
            {
                var spline = summary.Tiles[0].Splines.Single(item => item.Id == id);
                Assert.IsTrue(session.DeleteSpline(summary, summary.Tiles[0], spline).Succeeded);
            }
            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            Assert.AreEqual(0.05 * 160 + 6.0, terrain[32, 46], 1e-4);
            Assert.IsNotNull(change);
        }

        [Test]
        public void TheGroundUnderAnObjectIsLevelledWithItsFootAndEasesIntoTheGroundAround()
        {
            // A house 10 m wide and 6 m deep, a junction plate with its height absolute, and a tree, in the installation.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            var objects = Path.Combine(installation, "Sceneryobjects");
            Directory.CreateDirectory(objects);
            File.WriteAllText(Path.Combine(objects, "house.sco"), "[boundingbox]\r\n10\r\n6\r\n5\r\n0\r\n0\r\n2.5\r\n");
            File.WriteAllText(Path.Combine(objects, "plate.sco"), "[absheight]\r\n\r\n[boundingbox]\r\n8\r\n8\r\n1\r\n0\r\n0\r\n0.5\r\n");
            File.WriteAllText(Path.Combine(objects, "tree.sco"), "[tree]\r\ntree.bmp\r\n8\r\n12\r\n0.5\r\n0.7\r\n");
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var house = session.PlaceObject(summary, tile, @"Sceneryobjects\house.sco", 60, 250, 0, 0).Record;
            var turned = session.PlaceObject(summary, tile, @"Sceneryobjects\house.sco", 160, 250, 0, 90).Record;
            var plate = session.PlaceObject(summary, tile, @"Sceneryobjects\plate.sco", 250, 250, 20, 0).Record;
            var tree = session.PlaceObject(summary, tile, @"Sceneryobjects\tree.sco", 250, 200, 0, 0).Record;

            var change = session.LevelGroundUnder(summary, new[] { house, turned, plate, tree }.Select(item => new KeyValuePair<OmsiTileSummary, OmsiObjectRecord>(tile, item)),
                out var levelled);

            Assert.AreEqual(3, levelled);
            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            // The house on the 5 % slope: 3 m under its middle, its whole outline at 3 m, 5 m past its side as it was.
            Assert.AreEqual(3.0, terrain[11, 50], 1e-4);
            Assert.AreEqual(3.0, terrain[13, 50], 1e-4);
            Assert.AreEqual(0.05 * 70, terrain[14, 50], 1e-4);
            // Turned a quarter, its 10 m run north and south: 5 m north of its middle is inside, 5 m east is 2 m out.
            Assert.AreEqual(8.0, terrain[32, 51], 1e-4);
            Assert.Greater(terrain[33, 50], 8.0 + 1e-3);
            Assert.Less(terrain[33, 50], 0.05 * 165 - 1e-3);
            // The plate keeps its absolute height of 20 m; the tree's ground is left alone.
            Assert.AreEqual(20.0, terrain[50, 50], 1e-4);
            Assert.AreEqual(0.05 * 250, terrain[50, 40], 1e-4);
            session.Undo(summary, change);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
        }

        [Test]
        public void AHeightMapGivesTheGroundBackAndAddsToIt()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A slope and a bump across both tiles, as openMapper's own test has them.
            var stroke = session.BeginTerrainStroke(summary);
            for (long gy = 0; gy <= 60; gy++)
                for (long gx = 0; gx <= 120; gx++)
                    stroke.Shaped.Set(gx, gy, (float)(20.0 + gx * 5 * 0.05 + Math.Sin(gy * 5 * 0.02) * 4.0));
            session.EndTerrainStroke(summary, stroke);
            var before = new[] { OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain")), OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain")) };

            var export = session.ExportHeightMap(summary);
            Assert.AreEqual(121, export.Width);
            Assert.AreEqual(61, export.Height);
            var range = OmsiHeightMap.ReadRange(export.Note).Value;
            Assert.AreEqual(export.Range.Lowest, range.Lowest, 1e-6);
            Assert.AreEqual(export.Range.Highest, range.Highest, 1e-6);
            StringAssert.Contains("tiles 0 0 to 1 0", export.Note);
            var picture = OmsiPng.DecodeGrey(export.Png);
            Assert.IsFalse(picture.Coarse);

            // Laid back over flat ground, the ground comes back to a centimetre; added, it is twice as high.
            session.ImportHeightMap(summary, new OmsiGreyPicture(2, 2, new float[4], false), new OmsiHeightRange { Lowest = 0, Highest = 1 }, false);
            Assert.AreEqual(0.0, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30], 1e-6);
            var back = session.ImportHeightMap(summary, picture, range, false);
            Assert.IsNotNull(back);
            var after = new[] { OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain")), OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain")) };
            for (var tile = 0; tile < 2; tile++)
                for (var row = 0; row < OmsiTerrain.Resolution; row++)
                    for (var column = 0; column < OmsiTerrain.Resolution; column++)
                        Assert.AreEqual(before[tile][column, row], after[tile][column, row], 0.01, "tile " + tile + " at " + column + ", " + row);
            session.ImportHeightMap(summary, picture, range, true);
            Assert.AreEqual(before[0][30, 30] * 2, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30], 0.02);
        }

        [Test]
        public void PngPicturesInEightBitColourAreReadAsTheirGrey()
        {
            // 3 × 2 RGB, 8 bits, the first row filtered "Sub", the second "Paeth", made with Python's zlib.
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAHUlEQVR4nGPkOiH31eIRI8N/lm/mjxobGn5V/QYAWAEKBL8nYeUAAAAASUVORK5CYII=");
            var picture = OmsiPng.DecodeGrey(png);
            Assert.AreEqual(3, picture.Width);
            Assert.AreEqual(2, picture.Height);
            Assert.IsTrue(picture.Coarse);
            CollectionAssert.AreEqual(new[] { 0.577773, 0.2126, 0.0722, 0.7152, 0.501961, 0.980392 }, picture.Values.Select(value => Math.Round(value, 6)).ToArray());
            // Halfway between the top-left and bottom-left pixel; smoothing evens a pixel out with its neighbours.
            Assert.AreEqual((0.577773 + 0.7152) / 2, picture.At(0, 0.5), 1e-5);
            picture.Smooth(1);
            Assert.AreEqual((0.577773 + 0.2126 + 0.7152 + 0.501961) / 4, picture.Values[0], 1e-5);
            Assert.Throws<System.IO.InvalidDataException>(() => OmsiPng.DecodeGrey(new byte[40]));
        }

        [Test]
        public void TheWaterBrushDigsABedAndLaysWaterOnTheTile()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            Assert.IsNull(tile.Water);
            // At x 60 the ground lies at 3 m; the water 0.3 m under it, dug 1.5 m deeper, as openMapper starts a lake.
            var stroke = session.BeginTerrainStroke(summary);
            stroke.WaterLevel = 2.7;
            stroke.WaterDepth = 1.5;
            session.ApplyTerrainBrush(summary, stroke, OmsiTerrainBrushMode.Water, 60, 200, 20, 1.0, 1.0);
            Assert.AreEqual(1.2, stroke.HeightAt(60, 200).Value, 1e-4);
            // Ground already below the bed is never filled.
            var change = session.EndTerrainStroke(summary, stroke);
            CollectionAssert.AreEqual(new[] { 2.7f, 2.7f, 2.7f, 2.7f }, tile.Water);
            var reread = session.Read().Tiles[0];
            CollectionAssert.AreEqual(new[] { 2.7f, 2.7f, 2.7f, 2.7f }, reread.Water);
            var text = Encoding.Unicode.GetString(session.Workspace.ReadAllBytes("tile_0_0.map"));
            StringAssert.Contains("[version]\r\n14\r\n\r\n[water]\r\n\r\n\r\n", text);
            Assert.AreEqual(20, session.Workspace.ReadAllBytes("tile_0_0.map.water").Length);

            session.Undo(summary, change);
            Assert.IsNull(tile.Water);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map"));
            Assert.IsFalse(session.Workspace.FileExists("tile_0_0.map.water"));

            // By hand: water at 5 m on the second tile, raised to 6 m, then taken away.
            var other = summary.Tiles[1];
            Assert.IsNotNull(session.SetTileWater(summary, other, 5.0));
            CollectionAssert.AreEqual(new[] { 5f, 5f, 5f, 5f }, other.Water);
            Assert.IsNotNull(session.SetTileWater(summary, other, 6.0));
            CollectionAssert.AreEqual(new[] { 6f, 6f, 6f, 6f }, session.Read().Tiles[1].Water);
            Assert.IsNull(session.SetTileWater(summary, other, 6.0));
            var off = session.SetTileWater(summary, other, null);
            Assert.IsNull(other.Water);
            Assert.IsFalse(session.Workspace.FileExists("tile_1_0.map.water"));
            session.Undo(summary, off);
            CollectionAssert.AreEqual(new[] { 6f, 6f, 6f, 6f }, other.Water);

            // A [water] tile without its file has its surface at −5 m, as in Omsi.exe.
            session.Workspace.Revert("tile_1_0.map.water");
            CollectionAssert.AreEqual(new[] { -5f, -5f, -5f, -5f }, session.Read().Tiles[1].Water);
        }

        [Test]
        public void APlacedMapTurnsItsMetresIntoLatitudesAndLongitudesAndBack()
        {
            // The middle of tile 0, 0 at Berlin's Alexanderplatz, north turned 30°.
            var geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { TileX = 0, TileY = 0, Latitude = 52.5219, Longitude = 13.4132, RotationDegrees = 30 }, 300);
            var middle = geo.LatLon(150, 150);
            Assert.AreEqual(52.5219, middle.Latitude, 1e-9);
            Assert.AreEqual(13.4132, middle.Longitude, 1e-9);
            foreach (var point in new[] { new OmsiMapPoint(2150, -850), new OmsiMapPoint(-3000, 4000), new OmsiMapPoint(151, 149) })
            {
                var position = geo.LatLon(point.X, point.Y);
                var back = geo.World(position.Latitude, position.Longitude);
                Assert.AreEqual(point.X, back.X, 1e-3);
                Assert.AreEqual(point.Y, back.Y, 1e-3);
            }
            // Unturned, 1 km north is a thousandth of the length of a degree of latitude there (111,132.954 − 559.822 cos 2φ
            // + 1.175 cos 4φ metres), and the longitude stays.
            var straight = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 52.5219, Longitude = 13.4132 }, 300);
            var north = straight.LatLon(150, 1150);
            var phi = 52.5219 * Math.PI / 180.0;
            Assert.AreEqual(1000.0 / (111132.954 - 559.822 * Math.Cos(2 * phi) + 1.175 * Math.Cos(4 * phi)), north.Latitude - 52.5219, 1e-7);
            Assert.AreEqual(13.4132, north.Longitude, 1e-9);
            // A [worldcoordinates] map: the corner of tile 2402, 11279 is the Web Mercator tile corner of zoom 16.
            var world = OmsiGeoreference.ForWorldCoordinates(371.9);
            var corner = world.Mercator(2402 * 371.9, 11279 * 371.9);
            Assert.AreEqual((2402 + 32768) / 65536.0, corner.X, 1e-12);
            Assert.AreEqual((32768 - 11279) / 65536.0, corner.Y, 1e-12);

            // The settings keep the anchor and the options.
            var settings = new OmsiGeoSettings
            {
                Anchor = new OmsiGeoAnchor { TileX = 2, TileY = -1, Latitude = 48.1, Longitude = 11.5, RotationDegrees = 12.5 }, ImageryOpacity = 0.6,
                Source = "Bayern DOP40", WithTerrain = true, AutoNewTiles = true
            };
            settings.Heights.Relative = false;
            settings.Heights.Offset = 3;
            settings.Heights.Base = 517.25;
            var parsed = OmsiGeoSettings.Parse(settings.ToString());
            Assert.AreEqual(2, parsed.Anchor.TileX);
            Assert.AreEqual(-1, parsed.Anchor.TileY);
            Assert.AreEqual(12.5, parsed.Anchor.RotationDegrees);
            Assert.AreEqual(0.6, parsed.ImageryOpacity, 1e-12);
            Assert.IsFalse(parsed.Heights.Relative);
            Assert.AreEqual(3.0, parsed.Heights.Offset);
            Assert.AreEqual(517.25, parsed.Heights.Base);
            Assert.AreEqual("Bayern DOP40", parsed.Source);
            Assert.IsTrue(parsed.WithTerrain);
            Assert.IsTrue(parsed.AutoNewTiles);
            Assert.IsFalse(OmsiGeoSettings.Parse(new OmsiGeoSettings().ToString()).AutoNewTiles);
            Assert.IsNull(OmsiGeoSettings.Parse(new OmsiGeoSettings().ToString()).Heights.Base);
            Assert.IsNull(OmsiGeoSettings.Parse(new OmsiGeoSettings().ToString()).Source);
        }

        [Test]
        public void ImagerySourcesAskForTheirTilesAndTheSharpestComesFirst()
        {
            var berlin = OmsiImagerySource.Imagery.Single(source => source.Name == "Berlin TrueDOP 2024");
            var esri = OmsiImagerySource.Imagery.Single(source => source.Name == OmsiImagerySource.EsriName);
            StringAssert.Contains("BBOX=-20037508.343,0.000,0.000,20037508.343&", berlin.TileUrl(1, 0, 0));
            StringAssert.Contains("WIDTH=512&HEIGHT=512", berlin.TileUrl(1, 0, 0));
            Assert.AreEqual("https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/18/88/140?blankTile=false", esri.TileUrl(18, 140, 88));
            Assert.IsTrue(berlin.Covers(52.5, 13.4));
            Assert.IsFalse(berlin.Covers(48.1, 11.5));
            Assert.AreEqual(18, berlin.UsefulZoom(52.5));
            Assert.AreEqual("berlin-truedop-2024", berlin.Slug);
            // Equal detail: the orthophoto before Esri; finer detail first.
            var ranked = OmsiImagerySource.Rank(new[]
            {
                new KeyValuePair<OmsiImagerySource, double?>(esri, 0.3), new KeyValuePair<OmsiImagerySource, double?>(berlin, 0.3),
                new KeyValuePair<OmsiImagerySource, double?>(OmsiImagerySource.Imagery[3], 0.1)
            });
            Assert.AreEqual(new[] { OmsiImagerySource.Imagery[3].Name, berlin.Name, esri.Name }, ranked.Select(pair => pair.Key.Name).ToArray());
            Assert.AreEqual(128.5f, OmsiImagerySource.TerrariumHeight(128, 128, 128));
        }

        [Test]
        public void TilesAreFetchedOnceAndTheirMosaicMakesAPictureWithoutSeams()
        {
            var cache = Path.Combine(Path.GetTempPath(), "mapforge-tiles-" + Guid.NewGuid().ToString("N"));
            var asked = new List<string>();
            var fetcher = new OmsiTileFetcher(cache, (url, cancel) =>
            {
                asked.Add(url);
                // Zoom 18 has nothing; zoom 17 has a picture.
                return url.Contains("/tile/18/") ? new KeyValuePair<int, byte[]>(404, new byte[0]) : new KeyValuePair<int, byte[]>(200, Jpeg);
            });
            var esri = OmsiImagerySource.Imagery.Single(source => source.Name == OmsiImagerySource.EsriName);
            try
            {
                Assert.IsNull(fetcher.Tile(esri, 18, 1, 2, CancellationToken.None));
                Assert.IsNull(fetcher.Tile(esri, 18, 1, 2, CancellationToken.None));
                CollectionAssert.AreEqual(Jpeg, fetcher.Tile(esri, 17, 0, 1, CancellationToken.None));
                CollectionAssert.AreEqual(Jpeg, fetcher.Tile(esri, 17, 0, 1, CancellationToken.None));
                Assert.AreEqual(2, asked.Count);
            }
            finally
            {
                Directory.Delete(cache, true);
            }

            var places = OmsiTileFetcher.ParsePlaces("[{\"place_id\":1,\"lat\":\"52.5219\",\"lon\":\"13.4132\",\"display_name\":\"Alexanderplatz, Mitte, Berlin\",\"boundingbox\":[\"52.5\",\"52.6\",\"13.4\",\"13.5\"]}," +
                                                     "{\"lat\":\"48.137\",\"lon\":\"11.575\",\"display_name\":\"M\\u00fcnchen\"}]");
            Assert.AreEqual(2, places.Count);
            Assert.AreEqual("Alexanderplatz, Mitte, Berlin", places[0].Name);
            Assert.AreEqual("München", places[1].Name);
            Assert.AreEqual(11.575, places[1].Longitude, 1e-9);

            // Source tiles of zoom 2 painted by their column; only column 1 of zoom 2 is missing, so its part comes from zoom 1.
            OmsiRgbImage Solid(byte value)
            {
                var rgb = new byte[16 * 16 * 3];
                for (var index = 0; index < rgb.Length; index++)
                    rgb[index] = value;
                return new OmsiRgbImage(16, 16, rgb);
            }
            var mosaic = OmsiMosaic.Fetch(2, new OmsiMapPoint(0.01, 0.3), new OmsiMapPoint(0.6, 0.4), false,
                (z, x, y) => z == 2 && x == 1 ? null : Solid((byte)(z * 100 + x * 10)), CancellationToken.None);
            Assert.IsTrue(mosaic.Coarser);
            var colour = new byte[3];
            mosaic.Colour(new OmsiMapPoint(0.1, 0.35), colour, 0);
            Assert.AreEqual(200, colour[0]);
            mosaic.Colour(new OmsiMapPoint(0.4, 0.35), colour, 0);
            Assert.AreEqual(100, colour[0]);
            mosaic.Colour(new OmsiMapPoint(0.55, 0.35), colour, 0);
            Assert.AreEqual(220, colour[0]);
            Assert.AreEqual(1024, OmsiAerial.ImageSize(300, 0.3));
            Assert.AreEqual(512, OmsiAerial.ImageSize(300, 5));
            Assert.AreEqual(4096, OmsiAerial.ImageSize(371.9, 0.05));
        }

        [Test]
        public void HeightsFromTheWorldComeRelativeToTheMiddleTileAndAreTakenBackAsOneStep()
        {
            var cache = Path.Combine(Path.GetTempPath(), "mapforge-tiles-" + Guid.NewGuid().ToString("N"));
            // Terrarium tiles of one grey 128 everywhere: 128.5 m above the sea.
            var grey = new ushort[256 * 256];
            for (var index = 0; index < grey.Length; index++)
                grey[index] = 128 * 257;
            var png = OmsiPng.EncodeGrey16(256, 256, grey);
            var fetcher = new OmsiTileFetcher(cache, (url, cancel) => new KeyValuePair<int, byte[]>(200, png));
            var session = OpenProject();
            var summary = session.Read();
            var job = new OmsiAerialJob
            {
                Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 52.5, Longitude = 13.4 }, 300), TileSize = 300, Fetcher = fetcher,
                Heights = new OmsiGeoHeightOptions { Relative = true, Offset = 2, Smoothing = 10 }
            };
            job.Tiles.AddRange(summary.Tiles);
            var heights = new Dictionary<OmsiTileSummary, float[]>();
            job.HeightsReady = (tile, values) => heights[tile] = values;
            try
            {
                job.Run(CancellationToken.None);
            }
            finally
            {
                Directory.Delete(cache, true);
            }
            Assert.AreEqual(128.5, job.Base.Value, 1e-9);
            Assert.AreEqual(2, heights.Count);
            Assert.IsTrue(heights.Values.All(values => values.All(value => Math.Abs(value - 2.0) < 1e-4)));

            // A base kept from an earlier load is taken off as it is, so tiles loaded later meet the earlier ones.
            var later = new OmsiAerialJob
            {
                Geo = job.Geo, TileSize = 300, Fetcher = new OmsiTileFetcher(cache, (url, cancel) => new KeyValuePair<int, byte[]>(200, png)),
                Heights = new OmsiGeoHeightOptions { Relative = true, Smoothing = 0, Base = 100 }
            };
            later.Tiles.Add(summary.Tiles[1]);
            float[] laterHeights = null;
            later.HeightsReady = (tile, values) => laterHeights = values;
            try
            {
                later.Run(CancellationToken.None);
            }
            finally
            {
                Directory.Delete(cache, true);
            }
            Assert.AreEqual(100.0, later.Base.Value);
            Assert.AreEqual(28.5, laterHeights[0], 1e-4);

            var change = session.ImportTerrainHeights(summary, heights);
            Assert.AreEqual(2.0, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"))[30, 30], 1e-4);
            // The tiles tell the range of the heights now laid, as the inspector shows it (it showed the old one before).
            foreach (var imported in heights.Keys)
            {
                Assert.AreEqual(2.0, imported.TerrainMinHeight, 1e-4);
                Assert.AreEqual(2.0, imported.TerrainMaxHeight, 1e-4);
            }
            session.Undo(summary, change);
            Assert.IsFalse(session.Workspace.IsModified("tile_1_0.map.terrain"));

            // Settings and imagery stay in the project, outside the map.
            session.SaveGeoSettings(new OmsiGeoSettings { Anchor = new OmsiGeoAnchor { Latitude = 52.5, Longitude = 13.4 } });
            Assert.AreEqual(52.5, session.ReadGeoSettings().Anchor.Latitude);
            session.SaveImagery(summary.Tiles[0], new byte[] { 9 }, new OmsiImageryMeta { Source = "Esri World Imagery", Zoom = 19, Stamp = "s" });
            CollectionAssert.AreEqual(new byte[] { 9 }, session.ReadImagery(summary.Tiles[0], out var meta));
            Assert.AreEqual(19, meta.Zoom);
            Assert.AreEqual(@"Mapforge\Imagery\tile_0_0.map.jpg", OmsiMapSession.ImageryPath(summary.Tiles[0]));
        }

        [Test]
        public void TheJobLaysWaterFlatUnderTheSurfaceOfItsBanksAndAFailureOfOpenStreetMapOnlyLeavesTheDataAsItIs()
        {
            var grey = new ushort[256 * 256];
            for (var index = 0; index < grey.Length; index++)
                grey[index] = 128 * 257;
            var png = OmsiPng.EncodeGrey16(256, 256, grey);
            // A lake of 100 m by 100 m in the middle of the first tile, as Overpass would answer.
            var centre = new OmsiLatLon(52.5, 13.4);
            var corners = new[] { new[] { -50.0, -50.0 }, new[] { 50.0, -50.0 }, new[] { 50.0, 50.0 }, new[] { -50.0, 50.0 }, new[] { -50.0, -50.0 } };
            var geometry = string.Join(",", corners.Select(corner =>
            {
                var at = OmsiGeoreference.Moved(centre, corner[0], corner[1]);
                return "{\"lat\":" + at.Latitude.ToString("R", CultureInfo.InvariantCulture) + ",\"lon\":" + at.Longitude.ToString("R", CultureInfo.InvariantCulture) + "}";
            }));
            var lake = "{\"elements\":[{\"type\":\"way\",\"id\":1,\"tags\":{\"natural\":\"water\"},\"geometry\":[" + geometry + "]}]}";
            var summary = OpenProject().Read();

            OmsiAerialJob Run(bool overpassAnswers, out float[] firstTile)
            {
                var root = Path.Combine(Path.GetTempPath(), "mapforge-water-" + Guid.NewGuid().ToString("N"));
                var fetcher = new OmsiTileFetcher(Path.Combine(root, "tiles"), (url, cancel) =>
                    url.Contains("overpass") ? new KeyValuePair<int, byte[]>(overpassAnswers ? 200 : 503, Encoding.UTF8.GetBytes(lake)) : new KeyValuePair<int, byte[]>(200, png));
                var job = new OmsiAerialJob
                {
                    Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 52.5, Longitude = 13.4 }, 300), TileSize = 300, Fetcher = fetcher,
                    Heights = new OmsiGeoHeightOptions { Relative = false, Offset = 0, Smoothing = 0 }
                };
                job.Tiles.AddRange(summary.Tiles);
                float[] first = null;
                job.HeightsReady = (tile, values) =>
                {
                    if (tile.X == 0 && tile.Y == 0)
                        first = values;
                };
                try
                {
                    job.Run(CancellationToken.None);
                }
                finally
                {
                    Directory.Delete(root, true);
                }
                firstTile = first;
                return job;
            }

            // The data says 128.5 m everywhere: the lake's bank and its inside alike, so the surface is 128.5 m and the bed 1.5 m under it.
            var job1 = Run(true, out var laid);
            Assert.IsNull(job1.WaterNote);
            Assert.AreEqual(1, job1.WaterBodies);
            Assert.AreEqual(1, job1.WaterSurfaces.Count);
            Assert.AreEqual(128.5, job1.WaterSurfaces[0], 1e-3);
            Assert.AreEqual(127.0, laid[30 * OmsiTerrain.Resolution + 30], 1e-3, "the bed in the middle of the lake");
            Assert.AreEqual(128.5, laid[0], 1e-3, "land stays as the data has it");
            // The tile the lake lies in proposes its surface for water; the other tile has no water to propose for.
            Assert.AreEqual(128.5, job1.SuggestedWaterLevel(summary.Tiles.Find(tile => tile.X == 0 && tile.Y == 0)).Value, 1e-3);
            Assert.IsNull(job1.SuggestedWaterLevel(summary.Tiles.Find(tile => tile.X == 1 && tile.Y == 0)));

            // OpenStreetMap does not answer: the heights come all the same, as the data has them, and the note says why.
            var job2 = Run(false, out var asIs);
            Assert.IsNotNull(job2.WaterNote);
            Assert.AreEqual(0, job2.WaterSurfaces.Count);
            Assert.AreEqual(128.5, asIs[30 * OmsiTerrain.Resolution + 30], 1e-3);
        }

        [Test]
        public void OwnPicturesAreStretchedOverTheirTilesAndCutIntoPieces()
        {
            // As openMapper's own.rs tests: the west tile's west edge is the picture's left, the east tile's east edge its right.
            var picture = new OmsiOwnPicture { Id = "own_0_0", File = "own_0_0.png", West = 0, South = 0, East = 1, North = 0 };
            void AssertUv(OmsiOwnPicture item, double x, double y, double u, double v, double tolerance = 1e-9)
            {
                Assert.IsTrue(item.Uv(300, x, y, out var gotU, out var gotV), x + ", " + y);
                Assert.AreEqual(u, gotU, tolerance);
                Assert.AreEqual(v, gotV, tolerance);
            }
            AssertUv(picture, 0, 300, 0, 0);
            AssertUv(picture, 600, 0, 1, 1);
            AssertUv(picture, 300, 150, 0.5, 0.5);
            Assert.IsFalse(picture.Uv(300, 601, 10, out _, out _));

            // Red on the left half, blue on the right: each tile gets its half.
            var pixels = new byte[200 * 50 * 4];
            for (var y = 0; y < 50; y++)
                for (var x = 0; x < 200; x++)
                {
                    var index = (y * 200 + x) * 4;
                    pixels[index] = (byte)(x < 100 ? 255 : 0);
                    pixels[index + 2] = (byte)(x < 100 ? 0 : 255);
                    pixels[index + 3] = 255;
                }
            var image = new OmsiImage(200, 50, 4, pixels);
            var west = picture.Cut(image, 0, 0, 300, 64);
            var east = picture.Cut(image, 1, 0, 300, 64);
            CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255 }, west.Pixels.Skip((10 * 64 + 10) * 4).Take(4).ToArray());
            CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255 }, west.Pixels.Skip((60 * 64 + 60) * 4).Take(4).ToArray());
            CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255 }, east.Pixels.Skip((30 * 64 + 3) * 4).Take(4).ToArray());
            Assert.AreEqual(256, picture.PieceSize(300, 200));
            Assert.AreEqual(2048, picture.PieceSize(300, 4000));

            // A quarter turn clockwise: the picture's top left corner goes to the north east, its top right to the south east.
            var turned = new OmsiOwnPicture { Rotation = 90 };
            AssertUv(turned, 299.999, 299.999, 0, 0, 1e-4);
            AssertUv(turned, 299.999, 0.001, 1, 0, 1e-4);
            // Mirrored: left and right swap, or top and bottom.
            AssertUv(new OmsiOwnPicture { MirrorX = true }, 0, 300, 1, 0);
            AssertUv(new OmsiOwnPicture { MirrorY = true }, 0, 300, 0, 1);
            // Moved 30 m east: the tile's west 30 m are left bare.
            var moved = new OmsiOwnPicture { OffsetX = 30 };
            Assert.IsFalse(moved.Uv(300, 29, 150, out _, out _));
            AssertUv(moved, 30, 150, 0, 0.5);
            // Half the size round the same middle.
            var half = new OmsiOwnPicture { Scale = 0.5 };
            Assert.IsFalse(half.Uv(300, 74, 150, out _, out _));
            AssertUv(half, 225, 225, 1, 0);
            // A free turn keeps the middle where it is.
            AssertUv(new OmsiOwnPicture { West = 2, South = 3, East = 4, North = 5, Rotation = 33 }, 3.5 * 300, 4.5 * 300, 0.5, 0.5);
            // A quarter turn of a wide rectangle swaps the sides, so it still fills it.
            var wide = new OmsiOwnPicture { East = 1, Rotation = 90 };
            wide.Frame(300, out _, out _, out var width, out var height, out _);
            Assert.AreEqual(300.0, width);
            Assert.AreEqual(600.0, height);
            Assert.IsTrue(wide.Uv(300, 1, 1, out _, out _) && wide.Uv(300, 599, 299, out _, out _));
            // A transparent rim where a moved picture leaves the tile.
            var grey = new byte[10 * 10 * 4];
            for (var index = 0; index < grey.Length; index++)
                grey[index] = 9;
            for (var index = 3; index < grey.Length; index += 4)
                grey[index] = 255;
            var piece = new OmsiOwnPicture { OffsetX = 150 }.Cut(new OmsiImage(10, 10, 4, grey), 0, 0, 300, 32);
            Assert.AreEqual(0, piece.Pixels[(16 * 32 + 2) * 4 + 3]);
            CollectionAssert.AreEqual(new byte[] { 9, 9, 9, 255 }, piece.Pixels.Skip((16 * 32 + 30) * 4).Take(4).ToArray());
        }

        [Test]
        public void OwnPicturesStayInTheProjectWithTheirFit()
        {
            var pictures = new List<OmsiOwnPicture>
            {
                new OmsiOwnPicture { Id = "own_0_0", File = "own_0_0.png", West = 0, South = -1, East = 1, North = 0, Rotation = -12.5, MirrorY = true, OffsetX = 3.25, Scale = 1.1 },
                new OmsiOwnPicture { Id = "own_1_0", File = "own_1_0.jpg", West = 1, South = 0, East = 1, North = 0 }
            };
            var parsed = OmsiOwnPictures.Parse(OmsiOwnPictures.Write(pictures));
            Assert.AreEqual(2, parsed.Count);
            Assert.AreEqual("own_0_0.png", parsed[0].File);
            Assert.AreEqual(-1, parsed[0].South);
            Assert.AreEqual(-12.5, parsed[0].Rotation);
            Assert.IsTrue(parsed[0].MirrorY);
            Assert.IsFalse(parsed[0].MirrorX);
            Assert.AreEqual(3.25, parsed[0].OffsetX);
            Assert.AreEqual(1.1, parsed[0].Scale);
            // The tile both cover shows the one added last.
            Assert.AreEqual("own_1_0", OmsiOwnPictures.On(parsed, 1, 0).Id);
            Assert.AreEqual("own_0_0", OmsiOwnPictures.On(parsed, 0, -1).Id);
            Assert.IsNull(OmsiOwnPictures.On(parsed, 5, 5));
            Assert.AreEqual("own_0_0_2", OmsiOwnPictures.NewId(parsed, 0, 0));

            var session = OpenProject();
            session.SaveOwnPictureFile("own_0_0.png", new byte[] { 1, 2 });
            session.SaveOwnPictures(parsed);
            Assert.AreEqual(2, session.ReadOwnPictures().Count);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, session.ReadOwnPictureFile("own_0_0.png"));
            session.DeleteOwnPictureFile("own_0_0.png");
            Assert.IsNull(session.ReadOwnPictureFile("own_0_0.png"));
            Assert.Throws<ArgumentException>(() => session.SaveOwnPictureFile("..\\tile_0_0.map", new byte[] { 1 }));
        }

        private const string OsmBody = "{\"elements\":[" +
            "{\"type\":\"way\",\"tags\":{\"highway\":\"residential\",\"name\":\"Ленина улица\"},\"geometry\":[{\"lat\":0.0,\"lon\":0.0},{\"lat\":0.0,\"lon\":0.002}]}," +
            "{\"type\":\"way\",\"tags\":{\"building\":\"yes\"},\"geometry\":[{\"lat\":0.0003,\"lon\":0.0003},{\"lat\":0.0003,\"lon\":0.0006},{\"lat\":0.0006,\"lon\":0.0006},{\"lat\":0.0006,\"lon\":0.0003},{\"lat\":0.0003,\"lon\":0.0003}]}," +
            "{\"type\":\"way\",\"tags\":{\"natural\":\"water\"},\"geometry\":[{\"lat\":-0.0008,\"lon\":0.0},{\"lat\":-0.0008,\"lon\":0.0008},{\"lat\":-0.0004,\"lon\":0.0008},{\"lat\":-0.0004,\"lon\":0.0},{\"lat\":-0.0008,\"lon\":0.0}]}," +
            "{\"type\":\"node\",\"lat\":0.0002,\"lon\":0.0012,\"tags\":{\"highway\":\"bus_stop\",\"name\":\"Центр\"}}]}";

        /// <summary>The interface's font, as the player has it; the tests run from the project folder.</summary>
        private static OmsiTrueTypeFont InterFont()
        {
            return new OmsiTrueTypeFont(File.ReadAllBytes(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "_Project", "UI", "Resources", "Fonts", "Inter-Regular.ttf")));
        }

        private static OmsiRgbImage OsmPicture()
        {
            // As openMapper's tests: 0.002° of longitude is about 222 m, so 1 px is about 0.4 m at 600 px.
            var data = OmsiOsmMap.Parse(OsmBody);
            return OmsiOsmMap.Draw(data, 600, point => new OmsiMapPoint(point.Longitude / 0.002 * 600.0, 300.0 - point.Latitude / 0.002 * 600.0), 600.0 / 222.0,
                InterFont(), CancellationToken.None);
        }

        [Test]
        public void TheOsmMapIsDrawnWithItsRoadsHousesWaterAndStops()
        {
            var picture = OsmPicture();
            uint At(int x, int y)
            {
                var index = (y * picture.Width + x) * 3;
                return ((uint)picture.Rgb[index] << 16) | ((uint)picture.Rgb[index + 1] << 8) | picture.Rgb[index + 2];
            }
            // The land, a road (white), a house, a pond, a stop's blue sign.
            Assert.AreEqual(0xf2efe9u, At(10, 100));
            Assert.AreEqual(0xffffffu, At(100, 300));
            Assert.AreEqual(0xd9d0c9u, At(135, 165));
            Assert.AreEqual(0xaad3dfu, At(100, 450));
            var blue = false;
            for (var x = 350; x < 370; x++)
                for (var y = 230; y < 250; y++)
                    blue |= (At(x, y) & 0xff) > 150 && (At(x, y) >> 16) < 80;
            Assert.IsTrue(blue, "no sign of the stop");
        }

        [Test]
        public void TheStreetsNameIsWrittenInDarkInkOnTheRoad()
        {
            var picture = OsmPicture();
            var dark = 0;
            for (var x = 0; x < 600; x++)
            {
                var found = false;
                for (var y = 270; y < 330 && !found; y++)
                {
                    var index = (y * 600 + x) * 3;
                    found = picture.Rgb[index] < 160 && picture.Rgb[index + 1] < 160 && picture.Rgb[index + 2] < 160;
                }
                if (found)
                    dark++;
            }
            Assert.Greater(dark, 10, dark + " dark columns");

            // The letters: Inter has Latin and Cyrillic, a word is wider than its first letter, and an "o" has a hole.
            var font = InterFont();
            var word = font.TextOutline("Ленина", 20, out var wordWidth);
            font.TextOutline("Л", 20, out var letterWidth);
            Assert.Greater(word.Count, 5);
            Assert.Greater(wordWidth, letterWidth * 4);
            var o = font.TextOutline("o", 100, out _);
            Assert.AreEqual(2, o.Count);
            var placedO = o.Select(ring => (IList<OmsiMapPoint>)ring.Select(point => new OmsiMapPoint(point.X + 10, point.Y + 100)).ToList()).ToList();
            var canvas = new OmsiCanvas(120, 120, 0xffffff);
            canvas.Fill(placedO, 0x000000, false);
            var all = placedO.SelectMany(ring => ring).ToList();
            var middleX = (int)((all.Min(point => point.X) + all.Max(point => point.X)) / 2);
            var middleY = (int)((all.Min(point => point.Y) + all.Max(point => point.Y)) / 2);
            Assert.AreEqual(0x000000u, canvas.At((int)all.Min(point => point.X) + 3, middleY), "the ring of the o");
            Assert.AreEqual(0xffffffu, canvas.At(middleX, middleY), "the hole of the o");
        }

        [Test]
        public void TheCanvasFillsWithSoftEdgesAndDrawsLinesWithTheirEnds()
        {
            var canvas = new OmsiCanvas(40, 20, 0x000000);
            // A square half a pixel off the grid: full inside, half at its edge.
            canvas.Fill(new[] { new OmsiMapPoint(2.5, 2), new OmsiMapPoint(10.5, 2), new OmsiMapPoint(10.5, 10), new OmsiMapPoint(2.5, 10) }, 0xffffff);
            Assert.AreEqual(0xffffffu, canvas.At(5, 5));
            Assert.AreEqual(0x808080u, canvas.At(2, 5));
            Assert.AreEqual(0x000000u, canvas.At(12, 5));
            // Even-odd: a ring inside another is a hole.
            var holed = new OmsiCanvas(20, 20, 0x000000);
            holed.Fill(new IList<OmsiMapPoint>[]
            {
                new[] { new OmsiMapPoint(0, 0), new OmsiMapPoint(20, 0), new OmsiMapPoint(20, 20), new OmsiMapPoint(0, 20) },
                new[] { new OmsiMapPoint(5, 5), new OmsiMapPoint(15, 5), new OmsiMapPoint(15, 15), new OmsiMapPoint(5, 15) }
            }, 0xff0000, true);
            Assert.AreEqual(0xff0000u, holed.At(2, 2));
            Assert.AreEqual(0x000000u, holed.At(10, 10));
            // A line 4 px wide: flat ends stop at the points, round ones reach 2 px further; a dash leaves gaps.
            var lines = new OmsiCanvas(40, 20, 0x000000);
            lines.Stroke(new[] { new OmsiMapPoint(10, 5), new OmsiMapPoint(30, 5) }, 4, 0xffffff, false);
            lines.Stroke(new[] { new OmsiMapPoint(10, 14), new OmsiMapPoint(30, 14) }, 4, 0xffffff, true);
            Assert.AreEqual(0xffffffu, lines.At(20, 5));
            Assert.AreEqual(0x000000u, lines.At(8, 5));
            Assert.AreEqual(0xffffffu, lines.At(9, 14));
            Assert.AreEqual(0x000000u, lines.At(6, 14));
            Assert.AreEqual(0x000000u, lines.At(20, 9));
            var dashed = new OmsiCanvas(40, 10, 0x000000);
            dashed.Stroke(new[] { new OmsiMapPoint(0, 5), new OmsiMapPoint(40, 5) }, 2, 0xffffff, false, false, new[] { 5.0, 5.0 });
            Assert.AreEqual(0xffffffu, dashed.At(2, 5));
            Assert.AreEqual(0x000000u, dashed.At(7, 5));
            Assert.AreEqual(0xffffffu, dashed.At(12, 5));
        }

        [Test]
        public void OverpassAnswersAreReadAndKeptAWeek()
        {
            var parsed = OmsiJson.Parse("{\"a\":[1,-2.5e1,true,null,\"x\\u00e4\\n\"],\"b\":{}}") as Dictionary<string, object>;
            Assert.AreEqual(-25.0, ((List<object>)parsed["a"])[1]);
            Assert.AreEqual("xä\n", ((List<object>)parsed["a"])[4]);
            Assert.Throws<InvalidDataException>(() => OmsiJson.Parse("{\"a\":"));
            var data = OmsiOsmMap.Parse(OsmBody);
            Assert.AreEqual(4, data.Count);
            Assert.AreEqual("Ленина улица", data[0].Tag("name"));
            Assert.AreEqual(5, data[1].Way.Count);
            Assert.AreEqual(0.0012, data[3].Node.Value.Longitude, 1e-12);
            // Pieces of a multipolygon's outline become one ring.
            var rings = OmsiOsmMap.Rings(new List<List<OmsiLatLon>>
            {
                new List<OmsiLatLon> { new OmsiLatLon(0, 0), new OmsiLatLon(0, 1), new OmsiLatLon(1, 1) },
                new List<OmsiLatLon> { new OmsiLatLon(0, 0), new OmsiLatLon(1, 0), new OmsiLatLon(1, 1) }
            });
            Assert.AreEqual(1, rings.Count);
            Assert.AreEqual(5, rings[0].Count);
            StringAssert.Contains("way[\"highway\"](52.500000,13.400000,52.510000,13.420000);", OmsiOsmMap.Query(52.5, 13.4, 52.51, 13.42));

            var cache = Path.Combine(Path.GetTempPath(), "mapforge-osm-" + Guid.NewGuid().ToString("N"), "Tiles");
            var asked = 0;
            var fetcher = new OmsiTileFetcher(cache, (url, cancel) =>
            {
                asked++;
                StringAssert.StartsWith("https://overpass-api.de/api/interpreter?data=", url);
                return new KeyValuePair<int, byte[]>(200, Encoding.UTF8.GetBytes(OsmBody));
            });
            try
            {
                Assert.AreEqual(OsmBody, fetcher.Overpass("[out:json];node(1,2,3,4);out;", CancellationToken.None));
                Assert.AreEqual(OsmBody, fetcher.Overpass("[out:json];node(1,2,3,4);out;", CancellationToken.None));
                Assert.AreEqual(1, asked);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(cache), true);
            }

            // A place on a map placed by hand and on a [worldcoordinates] map comes back as metres in its tile.
            var placed = OmsiGeoreference.Placed(new OmsiGeoAnchor { TileX = 0, TileY = 0, Latitude = 52.5, Longitude = 13.4, RotationDegrees = 20 }, 300);
            var where = placed.LatLon(2 * 300 + 120, -300 + 45);
            var local = placed.Local(2, -1, where.Latitude, where.Longitude);
            Assert.AreEqual(120.0, local.X, 1e-3);
            Assert.AreEqual(45.0, local.Y, 1e-3);
            var world = OmsiGeoreference.ForWorldCoordinates(371.9);
            var spandau = world.LatLon(2402 * 371.9 + 200, 11279 * 371.9 + 300);
            var back = world.Local(2402, 11279, spandau.Latitude, spandau.Longitude);
            Assert.AreEqual(200.0, back.X, 0.01);
            Assert.AreEqual(300.0, back.Y, 0.01);
        }

        [Test]
        public void SourcesWithAKeyAndOwnServersAreAskedWithTheKeyOnlyThisComputerKeeps()
        {
            var mapbox = OmsiImagerySource.Imagery.Single(source => source.Name == "Mapbox Satellite");
            Assert.IsTrue(mapbox.NeedsKey);
            Assert.AreEqual("https://api.mapbox.com/v4/mapbox.satellite/17/5/6@2x.jpg90?access_token=pk.a%2Bb", mapbox.TileUrl(17, 5, 6, "pk.a+b"));
            var preferences = new OmsiImageryPreferences();
            Assert.IsFalse(preferences.Usable(mapbox));
            preferences.Keys["Mapbox Satellite"] = " pk.secret ";
            Assert.IsTrue(preferences.Usable(mapbox));
            Assert.AreEqual("pk.secret", preferences.Key("Mapbox Satellite"));
            preferences.Sources.Add(OmsiImagerySource.Own("City WMS", "https://example.org/wms?BBOX={bbox}&WIDTH={width}&HEIGHT={height}", "© City", 19, true));
            preferences.Sources.Add(OmsiImagerySource.Own("Esri World Imagery", "https://example.org/{z}/{x}/{y}.png", "", 18, false));
            var parsed = OmsiImageryPreferences.Parse(preferences.ToString());
            Assert.AreEqual("pk.secret", parsed.Key("Mapbox Satellite"));
            Assert.AreEqual(2, parsed.Sources.Count);
            Assert.AreEqual(OmsiImageryKind.Wms, parsed.Sources[0].Kind);
            Assert.AreEqual(512, parsed.Sources[0].TilePixels);
            Assert.AreEqual(19, parsed.Sources[0].MaxZoom);
            Assert.IsTrue(parsed.Sources[0].IsOwn);
            // An own source named as one of the editor's does not hide it.
            Assert.AreEqual(OmsiImagerySource.Imagery.Count + 1, parsed.All().Count);
            // Mapbox before MapTiler before Esri at the same detail.
            var maptiler = OmsiImagerySource.Imagery.Single(source => source.Name == "MapTiler Satellite");
            var esri = OmsiImagerySource.Imagery.Single(source => source.Name == OmsiImagerySource.EsriName);
            var ranked = OmsiImagerySource.Rank(new[]
            {
                new KeyValuePair<OmsiImagerySource, double?>(esri, 0.3), new KeyValuePair<OmsiImagerySource, double?>(maptiler, 0.3),
                new KeyValuePair<OmsiImagerySource, double?>(mapbox, 0.3), new KeyValuePair<OmsiImagerySource, double?>(parsed.Sources[0], 0.3)
            });
            Assert.AreEqual(new[] { "Mapbox Satellite", "MapTiler Satellite", OmsiImagerySource.EsriName, "City WMS" }, ranked.Select(pair => pair.Key.Name).ToArray());

            var cache = Path.Combine(Path.GetTempPath(), "mapforge-keys-" + Guid.NewGuid().ToString("N"));
            var asked = new List<string>();
            var fetcher = new OmsiTileFetcher(cache, (url, cancel) =>
            {
                asked.Add(url);
                return new KeyValuePair<int, byte[]>(403, new byte[0]);
            });
            try
            {
                // Without a key nothing is asked; a refused key is said without the key.
                var none = Assert.Throws<IOException>(() => fetcher.Tile(mapbox, 17, 5, 6, CancellationToken.None));
                StringAssert.Contains("no key", none.Message);
                Assert.AreEqual(0, asked.Count);
                fetcher.Keys = name => parsed.Key(name);
                var refused = Assert.Throws<IOException>(() => fetcher.Tile(mapbox, 17, 5, 6, CancellationToken.None));
                StringAssert.Contains("refused the key", refused.Message);
                StringAssert.DoesNotContain("secret", refused.Message);
                StringAssert.Contains("access_token=pk.secret", asked[0]);
            }
            finally
            {
                if (Directory.Exists(cache))
                    Directory.Delete(cache, true);
            }

            // A picture made smaller keeps the mean of the pixels each new one covers.
            var big = new OmsiRgbImage(4, 2, new byte[] { 0, 0, 0, 100, 100, 100, 10, 10, 10, 20, 20, 20, 0, 0, 0, 100, 100, 100, 30, 30, 30, 40, 40, 40 });
            var small = big.Reduced(2);
            Assert.AreEqual(2, small.Width);
            Assert.AreEqual(1, small.Height);
            Assert.AreEqual(50, small.Rgb[0]);
            Assert.AreEqual(25, small.Rgb[3]);
            Assert.AreSame(small, small.Reduced(4));
            var settings = OmsiGeoSettings.Parse(new OmsiGeoSettings { PictureSize = 2048 }.ToString());
            Assert.AreEqual(2048, settings.PictureSize);
            Assert.AreEqual(0, OmsiGeoSettings.Parse("picture 1000\n").PictureSize);
        }

        [Test]
        public void TilesBesideLoadedHeightsBendToMeetThem()
        {
            var session = OpenProject();
            var summary = session.Read();
            var east = summary.Tiles.Single(tile => tile.X == 1 && tile.Y == 0);
            var west = summary.Tiles.Single(tile => tile.X == 0 && tile.Y == 0);
            var before = OmsiTerrain.Parse(session.Source.ReadAllBytes("tile_1_0.map.terrain"));
            var heights = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            for (var index = 0; index < heights.Length; index++)
                heights[index] = 10f;
            var edges = new List<OmsiTerrainEdge>();
            var change = session.ImportTerrainHeights(summary, new[] { new KeyValuePair<OmsiTileSummary, float[]>(west, heights) }, edges);
            Assert.IsNotNull(change);
            var stepped = edges.Single();
            Assert.AreEqual(1, stepped.TileX);
            Assert.AreEqual(1, stepped.DirectionX);
            Assert.AreEqual(before[0, 30], stepped.Before[30], 1e-4);
            // The shared edge already has the loaded heights; one sample inside the step is still there.
            var laid = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"));
            Assert.AreEqual(10.0, laid[0, 30], 1e-4);
            Assert.AreEqual(before[1, 30], laid[1, 30], 1e-4);

            var fit = session.FitTerrainEdges(session.Read(), edges);
            Assert.IsNotNull(fit);
            var bent = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"));
            var delta = 10f - before[0, 30];
            var t = 1f / 12f;
            Assert.AreEqual(before[1, 30] + delta * (1f - t * t * (3f - 2f * t)), bent[1, 30], 1e-3);
            Assert.AreEqual(10.0, bent[0, 30], 1e-4);
            // Past the reach the tile is as it was.
            Assert.AreEqual(before[12, 30], bent[12, 30], 1e-4);
            Assert.AreEqual(before[40, 30], bent[40, 30], 1e-4);
            // With the heights taken back, the edge is as it was and there is nothing to fit.
            session.Undo(session.Read(), fit);
            session.Undo(session.Read(), change);
            Assert.IsNull(session.FitTerrainEdges(session.Read(), edges));
        }

        /// <summary>The start of a JPEG file, enough for the fetcher to take it as a picture.</summary>
        private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6 };

        [Test]
        public void APageInPlaceOfAPictureIsNotKeptAndTheSharpestPassesItsSourceOver()
        {
            var cache = Path.Combine(Path.GetTempPath(), "mapforge-nopicture-" + Guid.NewGuid().ToString("N"));
            var page = Encoding.UTF8.GetBytes("<html><head><title>\nWartungsarbeiten\n</title></head></html>");
            var jpeg = Jpeg;
            var maintenance = true;
            var asked = 0;
            var fetcher = new OmsiTileFetcher(cache, (url, cancel) =>
            {
                asked++;
                return new KeyValuePair<int, byte[]>(200, maintenance ? page : jpeg);
            });
            var lower = OmsiImagerySource.Imagery.Single(source => source.Name == "Niedersachsen DOP20");
            try
            {
                var refused = Assert.Throws<IOException>(() => fetcher.Tile(lower, 18, 1, 2, CancellationToken.None));
                StringAssert.Contains("the server sent no picture (Wartungsarbeiten)", refused.Message);
                // Not kept: once the service is back, the tile comes.
                maintenance = false;
                CollectionAssert.AreEqual(jpeg, fetcher.Tile(lower, 18, 1, 2, CancellationToken.None));
                Assert.AreEqual(2, asked);
                // A page an older version kept is thrown away and asked for again.
                var kept = Path.Combine(cache, lower.Slug, "18", "1", "3.tile");
                Directory.CreateDirectory(Path.GetDirectoryName(kept));
                File.WriteAllBytes(kept, page);
                CollectionAssert.AreEqual(jpeg, fetcher.Tile(lower, 18, 1, 3, CancellationToken.None));
                CollectionAssert.AreEqual(jpeg, File.ReadAllBytes(kept));
            }
            finally
            {
                Directory.Delete(cache, true);
            }
            Assert.IsTrue(OmsiTileFetcher.IsPicture(OmsiPng.EncodeGrey16(2, 2, new ushort[4])));
            Assert.IsFalse(OmsiTileFetcher.IsPicture(page));

            // Looking for the sharpest in Hanover, the service under maintenance is passed over and Esri is taken.
            var session = OpenProject();
            var job = new OmsiAerialJob
            {
                Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 52.3745, Longitude = 9.7386 }, 300), TileSize = 300, MaxImageSize = 512,
                Fetcher = new OmsiTileFetcher(cache, (url, cancel) => new KeyValuePair<int, byte[]>(200, url.Contains("lgln") ? page : Jpeg)),
                Decode = bytes => new OmsiRgbImage(1, 1, new byte[] { 90, 90, 90 })
            };
            job.Tiles.Add(session.Read().Tiles[0]);
            job.ImagerySources.Add(lower);
            job.ImagerySources.Add(OmsiImagerySource.Imagery.Single(source => source.Name == OmsiImagerySource.EsriName));
            var pictures = 0;
            job.ImageReady = (tile, picture, meta) => pictures++;
            try
            {
                job.Run(CancellationToken.None);
            }
            finally
            {
                Directory.Delete(cache, true);
            }
            Assert.AreEqual(OmsiImagerySource.EsriName, job.ChosenSource.Name);
            StringAssert.Contains("Wartungsarbeiten", job.PassedOver.Single());
            Assert.AreEqual(1, pictures);
        }

        /// <summary>
        /// A small TIFF writer for the tests: one picture of one sample a pixel, in strips of some rows or in square tiles,
        /// the samples given in the file's byte order.
        /// </summary>
        private static byte[] Tiff(int width, int height, int bits, int format, byte[] samples, int compression, int predictor, bool bigEndian, int rowsPerStrip = 0,
            int tileSize = 0, string noData = null)
        {
            var bytesPerSample = bits / 8;
            int blockWidth = tileSize > 0 ? tileSize : width, blockHeight = tileSize > 0 ? tileSize : rowsPerStrip > 0 ? rowsPerStrip : height;
            int across = (width + blockWidth - 1) / blockWidth, down = (height + blockHeight - 1) / blockHeight;
            var blocks = new List<byte[]>();
            for (var by = 0; by < down; by++)
                for (var bx = 0; bx < across; bx++)
                {
                    var rows = tileSize > 0 ? blockHeight : Math.Min(blockHeight, height - by * blockHeight);
                    var rowBytes = blockWidth * bytesPerSample;
                    var block = new byte[rows * rowBytes];
                    for (var row = 0; row < rows; row++)
                        for (var column = 0; column < blockWidth; column++)
                        {
                            int x = bx * blockWidth + column, y = by * blockHeight + row;
                            if (x < width && y < height)
                                Array.Copy(samples, (y * width + x) * bytesPerSample, block, row * rowBytes + column * bytesPerSample, bytesPerSample);
                        }
                    for (var row = 0; row < rows; row++)
                    {
                        var start = row * rowBytes;
                        if (predictor == 2 && bytesPerSample == 1)
                            for (var index = rowBytes - 1; index > 0; index--)
                                block[start + index] = (byte)(block[start + index] - block[start + index - 1]);
                        else if (predictor == 3)
                        {
                            var planes = new byte[rowBytes];
                            for (var sample = 0; sample < blockWidth; sample++)
                                for (var b = 0; b < bytesPerSample; b++)
                                    planes[b * blockWidth + sample] = block[start + sample * bytesPerSample + (bigEndian ? b : bytesPerSample - 1 - b)];
                            for (var index = rowBytes - 1; index > 0; index--)
                                planes[index] = (byte)(planes[index] - planes[index - 1]);
                            Array.Copy(planes, 0, block, start, rowBytes);
                        }
                    }
                    blocks.Add(compression == 8 ? Zlib(block) : compression == 5 ? Lzw(block) : compression == 32773 ? PackBits(block) : block);
                }
            var output = new List<byte>();
            void U16(int value)
            {
                if (bigEndian)
                    output.AddRange(new[] { (byte)(value >> 8), (byte)value });
                else
                    output.AddRange(new[] { (byte)value, (byte)(value >> 8) });
            }
            void U32(long value)
            {
                for (var b = 0; b < 4; b++)
                    output.Add((byte)(value >> (bigEndian ? 8 * (3 - b) : 8 * b)));
            }
            output.AddRange(bigEndian ? new byte[] { (byte)'M', (byte)'M', 0, 42 } : new byte[] { (byte)'I', (byte)'I', 42, 0 });
            U32(0);
            var offsets = new List<long>();
            foreach (var block in blocks)
            {
                offsets.Add(output.Count);
                output.AddRange(block);
            }
            var offsetTable = output.Count;
            foreach (var offset in offsets)
                U32(offset);
            var countTable = output.Count;
            foreach (var block in blocks)
                U32(block.Length);
            var noDataAt = output.Count;
            var noDataBytes = noData != null ? System.Text.Encoding.ASCII.GetBytes(noData + "\0") : new byte[0];
            output.AddRange(noDataBytes);
            if (output.Count % 2 == 1)
                output.Add(0);
            var directory = output.Count;
            var entries = new List<long[]>
            {
                new long[] { 256, 4, 1, width }, new long[] { 257, 4, 1, height }, new long[] { 258, 3, 1, bits }, new long[] { 259, 3, 1, compression },
                new long[] { 262, 3, 1, 1 }, new long[] { 277, 3, 1, 1 }, new long[] { 317, 3, 1, predictor }, new long[] { 339, 3, 1, format }
            };
            if (tileSize > 0)
            {
                entries.Add(new long[] { 322, 4, 1, tileSize });
                entries.Add(new long[] { 323, 4, 1, tileSize });
                entries.Add(new long[] { 324, 4, blocks.Count, blocks.Count == 1 ? offsets[0] : offsetTable });
                entries.Add(new long[] { 325, 4, blocks.Count, blocks.Count == 1 ? blocks[0].Length : countTable });
            }
            else
            {
                entries.Add(new long[] { 273, 4, blocks.Count, blocks.Count == 1 ? offsets[0] : offsetTable });
                entries.Add(new long[] { 278, 4, 1, blockHeight });
                entries.Add(new long[] { 279, 4, blocks.Count, blocks.Count == 1 ? blocks[0].Length : countTable });
            }
            if (noData != null)
                entries.Add(new long[] { 42113, 2, noDataBytes.Length, noDataAt });
            entries.Sort((a, b) => a[0].CompareTo(b[0]));
            U16(entries.Count);
            foreach (var entry in entries)
            {
                U16((int)entry[0]);
                U16((int)entry[1]);
                U32(entry[2]);
                if (entry[1] == 3 && entry[2] == 1)
                {
                    U16((int)entry[3]);
                    U16(0);
                }
                else
                    U32(entry[3]);
            }
            U32(0);
            var file = output.ToArray();
            var at = BitConverter.GetBytes((uint)directory);
            for (var b = 0; b < 4; b++)
                file[4 + b] = bigEndian ? at[3 - b] : at[b];
            return file;
        }

        private static byte[] Zlib(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                output.WriteByte(0x78);
                output.WriteByte(0x9C);
                using (var deflate = new System.IO.Compression.DeflateStream(output, System.IO.Compression.CompressionMode.Compress, true))
                    deflate.Write(data, 0, data.Length);
                output.Write(new byte[4], 0, 4);
                return output.ToArray();
            }
        }

        /// <summary>TIFF's LZW as libtiff writes it: a clear code first, codes one bit wider as soon as the table is full for them.</summary>
        private static byte[] Lzw(byte[] data)
        {
            var codes = new List<KeyValuePair<int, int>>();
            var table = new Dictionary<string, int>();
            for (var index = 0; index < 256; index++)
                table[((char)index).ToString()] = index;
            var next = 258;
            var width = 9;
            codes.Add(new KeyValuePair<int, int>(256, width));
            var current = string.Empty;
            foreach (var value in data)
            {
                var longer = current + (char)value;
                if (table.ContainsKey(longer))
                {
                    current = longer;
                    continue;
                }
                codes.Add(new KeyValuePair<int, int>(table[current], width));
                table[longer] = next++;
                if (next >= 1 << width && width < 12)
                    width++;
                current = ((char)value).ToString();
            }
            if (current.Length > 0)
                codes.Add(new KeyValuePair<int, int>(table[current], width));
            codes.Add(new KeyValuePair<int, int>(257, width));
            var bits = new List<bool>();
            foreach (var code in codes)
                for (var bit = code.Value - 1; bit >= 0; bit--)
                    bits.Add(((code.Key >> bit) & 1) == 1);
            var bytes = new byte[(bits.Count + 7) / 8];
            for (var index = 0; index < bits.Count; index++)
                if (bits[index])
                    bytes[index / 8] |= (byte)(0x80 >> (index % 8));
            return bytes;
        }

        private static byte[] PackBits(byte[] data)
        {
            var output = new List<byte>();
            for (var index = 0; index < data.Length;)
            {
                var run = 1;
                while (index + run < data.Length && run < 128 && data[index + run] == data[index])
                    run++;
                if (run > 1)
                {
                    output.Add((byte)(1 - run));
                    output.Add(data[index]);
                    index += run;
                    continue;
                }
                var literal = 1;
                while (index + literal < data.Length && literal < 128 && (index + literal + 1 >= data.Length || data[index + literal] != data[index + literal + 1]))
                    literal++;
                output.Add((byte)(literal - 1));
                for (var copy = 0; copy < literal; copy++)
                    output.Add(data[index + copy]);
                index += literal;
            }
            return output.ToArray();
        }

        [Test]
        public void TiffHeightMapsAreReadInTheirManyKinds()
        {
            // 16 bits, uncompressed, little-endian: black and white and a middle.
            var grey = new byte[3 * 2 * 2];
            var greyValues = new ushort[] { 0, 65535, 32768, 1000, 2000, 3000 };
            for (var index = 0; index < greyValues.Length; index++)
            {
                grey[index * 2] = (byte)greyValues[index];
                grey[index * 2 + 1] = (byte)(greyValues[index] >> 8);
            }
            var picture = OmsiTiff.Decode(Tiff(3, 2, 16, 1, grey, 1, 1, false), out var range);
            Assert.IsNull(range);
            Assert.IsFalse(picture.Coarse);
            Assert.AreEqual(0f, picture.Values[0]);
            Assert.AreEqual(1f, picture.Values[1]);
            Assert.AreEqual(32768 / 65535f, picture.Values[2], 1e-6);

            // 8 bits with LZW and the horizontal predictor, in strips of two rows.
            var bytes8 = new byte[40 * 5];
            for (var index = 0; index < bytes8.Length; index++)
                bytes8[index] = (byte)(index * 7 % 251);
            var lzw = OmsiTiff.Decode(Tiff(40, 5, 8, 1, bytes8, 5, 2, false, 2), out _);
            Assert.IsTrue(lzw.Coarse);
            for (var index = 0; index < bytes8.Length; index++)
                Assert.AreEqual(bytes8[index] / 255f, lzw.Values[index], 1e-6, "pixel " + index);
            // The same with PackBits, big-endian.
            var packed = OmsiTiff.Decode(Tiff(40, 5, 8, 1, bytes8, 32773, 1, true), out _);
            Assert.AreEqual(bytes8[123] / 255f, packed.Values[123], 1e-6);

            // Heights in metres as big-endian floats, Deflate with the floating point predictor, one point without data.
            var heights = new[] { 12.5f, 40f, 87.25f, -9999f, 50f, 20f };
            var floats = new byte[heights.Length * 4];
            for (var index = 0; index < heights.Length; index++)
            {
                var b = BitConverter.GetBytes(heights[index]);
                for (var k = 0; k < 4; k++)
                    floats[index * 4 + k] = b[3 - k];
            }
            var dem = OmsiTiff.Decode(Tiff(3, 2, 32, 3, floats, 8, 3, true, 0, 0, "-9999"), out range);
            Assert.IsTrue(range.HasValue);
            Assert.AreEqual(12.5, range.Value.Lowest, 1e-6);
            Assert.AreEqual(87.25, range.Value.Highest, 1e-6);
            Assert.AreEqual(0f, dem.Values[0], 1e-6);
            Assert.AreEqual(1f, dem.Values[2], 1e-6);
            Assert.AreEqual((40 - 12.5) / (87.25 - 12.5), dem.Values[1], 1e-6);
            Assert.AreEqual(0f, dem.Values[3], 1e-6);

            // Signed 16-bit heights in square tiles larger than the picture.
            var signed = new byte[20 * 20 * 2];
            for (var index = 0; index < 400; index++)
            {
                var value = (short)(index - 100);
                signed[index * 2] = (byte)value;
                signed[index * 2 + 1] = (byte)(value >> 8);
            }
            var tiled = OmsiTiff.Decode(Tiff(20, 20, 16, 2, signed, 1, 1, false, 0, 16), out range);
            Assert.AreEqual(-100.0, range.Value.Lowest);
            Assert.AreEqual(299.0, range.Value.Highest);
            Assert.AreEqual((17 * 20 + 18 - 0.0) / 399.0, tiled.Values[17 * 20 + 18], 1e-6);

            Assert.Throws<InvalidDataException>(() => OmsiTiff.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, out _));
        }

        [Test]
        public void WaterSlopesWithACornerHeightEachAndPicturesHaveAnOpacityEachTile()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var change = session.SetTileWaterCorners(summary, tile, new[] { 1f, 2f, 3f, 4f });
            Assert.IsNotNull(change);
            var water = session.Workspace.ReadAllBytes(OmsiRelativePath.Normalize(tile.FileName) + ".water");
            Assert.AreEqual(1u, BitConverter.ToUInt32(water, 0));
            Assert.AreEqual(new[] { 1f, 2f, 3f, 4f }, new[] { BitConverter.ToSingle(water, 4), BitConverter.ToSingle(water, 8), BitConverter.ToSingle(water, 12), BitConverter.ToSingle(water, 16) });
            CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f }, session.Read().Tiles[0].Water);
            Assert.Throws<ArgumentException>(() => session.SetTileWaterCorners(summary, tile, new[] { 1f }));

            var settings = new OmsiGeoSettings();
            settings.SetOpacityOf(2, -3, 0.25);
            settings.SetOpacityOf(0, 0, 0);
            settings.SetOpacityOf(5, 5, 1);
            var parsed = OmsiGeoSettings.Parse(settings.ToString());
            Assert.AreEqual(0.25, parsed.OpacityOf(2, -3));
            Assert.AreEqual(0.0, parsed.OpacityOf(0, 0));
            Assert.AreEqual(1.0, parsed.OpacityOf(5, 5));
            Assert.AreEqual(2, parsed.TileOpacity.Count);
        }

        [Test]
        public void CopiedObjectsComeWithLabelsPitchBankRulesAndWhatHangsOnThemAndOneUndoTakesThemAllBack()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var mast = session.PlaceObject(summary, tile, @"Sceneryobjects\mast.sco", 100, 100, 2, 30, 5, -3, new[] { "Stop", "12" },
                new[] { new OmsiPathRule(0, "speedlimit", 30), new OmsiPathRule(1, "priority", 192) }).Record;
            var lamp = session.AttachObject(summary, tile, mast.Id, 1, @"Sceneryobjects\lamp.sco", 180, 4, 0, new[] { "L1" }).Added.Single().Value;
            session.AttachObject(summary, tile, lamp.Id, 0, @"Sceneryobjects\sign.sco", 90);
            var reread = session.Read();
            var source = reread.Tiles[0].Objects.Single(item => item.Id == mast.Id);
            Assert.AreEqual(5.0, source.PitchDegrees, 1e-9);
            CollectionAssert.AreEqual(new[] { "Stop", "12" }, source.Labels);
            Assert.AreEqual(2, source.Rules.Count);

            var data = OmsiClipboardData.Capture(reread, new[] { new KeyValuePair<OmsiTileSummary, OmsiObjectRecord>(reread.Tiles[0], source) });
            Assert.AreEqual(1, data.Items.Count);
            Assert.AreEqual(2, data.AttachedCount);
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");
            var configBefore = session.Workspace.ReadAllBytes("global.cfg");
            var nextBefore = reread.NextIdCode;

            var result = session.PasteObjects(reread, data.PlaceAt(data.CentreX + 40, data.CentreY + 10, 0));

            var after = session.Read().Tiles[0];
            Assert.AreEqual(2, after.Objects.Count);
            var copy = after.Objects.Single(item => item.Id != mast.Id);
            Assert.AreEqual(140.0, copy.LocalX, 1e-6);
            Assert.AreEqual(110.0, copy.LocalY, 1e-6);
            Assert.AreEqual(2.0, copy.Height, 1e-9);
            Assert.AreEqual(30.0, copy.HeadingDegrees, 1e-9);
            Assert.AreEqual(5.0, copy.PitchDegrees, 1e-9);
            Assert.AreEqual(-3.0, copy.BankDegrees, 1e-9);
            CollectionAssert.AreEqual(new[] { "Stop", "12" }, copy.Labels);
            CollectionAssert.AreEqual(new[] { "speedlimit", "priority" }, copy.Rules.Select(rule => rule.Name).ToArray());
            Assert.AreEqual(4, after.AttachedObjects.Count, "two for the mast and two for the copy");
            var copiedLamp = after.AttachedObjects.Single(item => item.ParentId == copy.Id);
            Assert.AreEqual(4.0, copiedLamp.PitchDegrees, 1e-9);
            CollectionAssert.AreEqual(new[] { "L1" }, copiedLamp.Labels);
            Assert.AreEqual(@"Sceneryobjects\sign.sco", after.AttachedObjects.Single(item => item.ParentId == copiedLamp.Id).AssetPath);
            var ids = after.Objects.Select(item => item.Id).Concat(after.AttachedObjects.Select(item => item.Id)).ToList();
            Assert.AreEqual(ids.Count, ids.Distinct().Count(), "every copy has a new ID");
            Assert.Greater(session.Read().NextIdCode, nextBefore);
            Assert.AreEqual(3, result.Changes.Count);
            Assert.AreEqual(2, result.AttachedPasted);

            // Taking the changes back in reverse order restores both files byte for byte; redoing them forwards writes them again.
            for (var index = result.Changes.Count - 1; index >= 0; index--)
            {
                if (result.Changes[index] is OmsiObjectChange placed)
                    session.Undo(reread, placed);
                else
                    session.Undo(reread, (OmsiAttachedObjectChange)result.Changes[index]);
            }
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(configBefore, session.Workspace.ReadAllBytes("global.cfg"));
            foreach (var change in result.Changes)
            {
                if (change is OmsiObjectChange placed)
                    session.Redo(reread, placed);
                else
                    session.Redo(reread, (OmsiAttachedObjectChange)change);
            }
            Assert.AreEqual(4, session.Read().Tiles[0].AttachedObjects.Count);
        }

        [Test]
        public void CopiesCanLandInAnotherTileAndAPasteThatCannotBeDoneWritesNothing()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var tree = session.PlaceObject(summary, tile, @"Sceneryobjects\tree.sco", 290, 100, 0, 0).Record;
            var data = OmsiClipboardData.Capture(summary, new[] { new KeyValuePair<OmsiTileSummary, OmsiObjectRecord>(tile, tree) });

            // 50 m east of the tile border: tile 1 takes it, with the position as that tile counts it.
            session.PasteObjects(summary, data.PlaceAt(data.CentreX + 50, data.CentreY, 0));
            var east = session.Read().Tiles.Single(item => item.X == 1 && item.Y == 0);
            Assert.AreEqual(1, east.Objects.Count);
            Assert.AreEqual(40.0, east.Objects[0].LocalX, 1e-6);

            // One target is outside the map: nothing at all is written, not even for the first.
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");
            var eastBefore = session.Workspace.ReadAllBytes("tile_1_0.map");
            var configBefore = session.Workspace.ReadAllBytes("global.cfg");
            var targets = data.PlaceAt(data.CentreX + 5, data.CentreY, 0);
            targets.AddRange(data.PlaceAt(data.CentreX + 9000, data.CentreY, 0));
            Assert.Throws<InvalidOperationException>(() => session.PasteObjects(session.Read(), targets));
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(eastBefore, session.Workspace.ReadAllBytes("tile_1_0.map"));
            CollectionAssert.AreEqual(configBefore, session.Workspace.ReadAllBytes("global.cfg"));
        }

        [Test]
        public void AGroupTurnsClockwiseAboutItsMiddleLikeTheRotateToolAndGeneratedObjectsStayOut()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var west = session.PlaceObject(summary, tile, @"Sceneryobjects\a.sco", 100, 100, 0, 0).Record;
            var east = session.PlaceObject(summary, tile, @"Sceneryobjects\b.sco", 110, 100, 0, 20).Record;
            var generated = session.PlaceObject(summary, tile, @"Sceneryobjects\Mapforge\Demo\junction.sco", 130, 100, 0, 0).Record;
            var data = OmsiClipboardData.Capture(summary, new[] { west, east, generated }.Select(record => new KeyValuePair<OmsiTileSummary, OmsiObjectRecord>(tile, record)));
            Assert.AreEqual(2, data.Items.Count);
            Assert.AreEqual(1, data.GeneratedLeftOut);
            Assert.AreEqual(105.0, data.CentreX, 1e-9);

            // A quarter turn clockwise: what lay east of the middle lies south of it, what lay west lies north; headings turn with it.
            var turned = data.PlaceAt(200, 200, 90);
            Assert.AreEqual(200.0, turned[0].WorldX, 1e-9);
            Assert.AreEqual(205.0, turned[0].WorldY, 1e-9);
            Assert.AreEqual(200.0, turned[1].WorldX, 1e-9);
            Assert.AreEqual(195.0, turned[1].WorldY, 1e-9);
            Assert.AreEqual(90.0, turned[0].HeadingDegrees, 1e-9);
            Assert.AreEqual(110.0, turned[1].HeadingDegrees, 1e-9);
            Assert.AreEqual(350.0, data.PlaceAt(0, 0, -30)[1].HeadingDegrees, 1e-9);
        }

        [Test]
        public void ARandomTurnPerObjectChangesOnlyTheHeadingsOfAPastedGroup()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var first = session.PlaceObject(summary, tile, @"Sceneryobjects\a.sco", 100, 100, 0, 10).Record;
            var second = session.PlaceObject(summary, tile, @"Sceneryobjects\b.sco", 110, 100, 0, 350).Record;
            var data = OmsiClipboardData.Capture(summary, new[] { first, second }.Select(record => new KeyValuePair<OmsiTileSummary, OmsiObjectRecord>(tile, record)));

            var plain = data.PlaceAt(200, 200, 90);
            var random = data.PlaceAt(200, 200, 90, new[] { 45.0, 20.0 });
            for (var index = 0; index < 2; index++)
            {
                Assert.AreEqual(plain[index].WorldX, random[index].WorldX, 1e-9);
                Assert.AreEqual(plain[index].WorldY, random[index].WorldY, 1e-9);
            }
            Assert.AreEqual(145.0, random[0].HeadingDegrees, 1e-9);
            Assert.AreEqual(100.0, random[1].HeadingDegrees, 1e-9);
            Assert.Throws<ArgumentException>(() => data.PlaceAt(0, 0, 0, new[] { 1.0 }));
        }

        [Test]
        public void ObjectsHangOnAttachmentPointsAndGoWithTheirParent()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var mast = session.PlaceObject(summary, tile, @"Sceneryobjects\mast.sco", 100, 100, 0, 30).Record;
            var before = session.Workspace.ReadAllBytes("tile_0_0.map");

            // A lamp head on point 2 of the mast, and a sign on point 1 of the lamp head.
            var lamp = session.AttachObject(summary, tile, mast.Id, 1, @"Sceneryobjects\lamp.sco", 0);
            var lampRecord = lamp.Added.Single().Value;
            var sign = session.AttachObject(summary, tile, lampRecord.Id, 0, @"Sceneryobjects\sign.sco", 90);
            var reread = session.Read().Tiles[0];
            Assert.AreEqual(2, reread.AttachedObjects.Count);
            var readLamp = reread.AttachedObjects.Single(item => item.Id == lampRecord.Id);
            Assert.AreEqual(mast.Id, readLamp.ParentId);
            Assert.AreEqual(1, readLamp.AttachPointIndex);
            Assert.AreEqual(90.0, reread.AttachedObjects.Single(item => item.ParentId == lampRecord.Id).HeadingDegrees, 1e-9);
            Assert.Throws<InvalidOperationException>(() => session.AttachObject(summary, tile, mast.Id, 1, @"Sceneryobjects\lamp.sco", 0));

            // Deleting the mast takes both off with it; taking that back brings all three again.
            var deletion = session.DeleteObject(summary, tile, mast);
            Assert.IsTrue(deletion.Succeeded);
            Assert.AreEqual(2, deletion.Change.RemovedAttachedObjectCount);
            Assert.AreEqual(0, tile.AttachedObjects.Count);
            Assert.AreEqual(0, session.Read().Tiles[0].AttachedObjects.Count);
            session.Undo(summary, deletion.Change);
            Assert.AreEqual(2, tile.AttachedObjects.Count);
            Assert.AreEqual(2, session.Read().Tiles[0].AttachedObjects.Count);

            // Taking the lamp head off takes the sign with it, and only them.
            var off = session.DeleteAttachedObject(summary, tile, tile.AttachedObjects.Single(item => item.Id == lampRecord.Id));
            Assert.IsTrue(off.Succeeded);
            Assert.AreEqual(2, off.Change.Removed.Count);
            Assert.AreEqual(1, session.Read().Tiles[0].Objects.Count(item => item.Id == mast.Id));
            Assert.AreEqual(0, session.Read().Tiles[0].AttachedObjects.Count);
            session.Undo(summary, off.Change);
            session.Undo(summary, sign);
            session.Undo(summary, lamp);
            CollectionAssert.AreEqual(before, session.Workspace.ReadAllBytes("tile_0_0.map"));
            Assert.AreEqual(0, tile.AttachedObjects.Count);
        }

        [Test]
        public void SplinesBuiltAcrossATileBorderStoreHowFarAlongTheirChainTheyBegin()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 420, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);

            // Read again from the files: each spline's last number is the length of the road before it, also past the border.
            var reread = session.Read();
            var splines = road.SplineIds.Select(id => reread.Tiles.SelectMany(tile => tile.Splines).Single(spline => spline.Id == id)).ToList();
            Assert.Greater(splines.Count, 1);
            Assert.IsTrue(reread.Tiles[1].Splines.Any(spline => road.SplineIds.Contains(spline.Id)), "the road reaches tile 1");
            var before = 0.0;
            foreach (var spline in splines)
            {
                Assert.AreEqual(before, spline.ChainOffset.Value, 1e-3, "spline " + spline.Id);
                before += spline.LengthMeters;
            }

            // A piece built on at the start moves every offset on by its length; taking it back moves them back.
            var start = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]), false);
            var piece = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 200, EndY = 100, EndHeight = 2, EndJoinHeadingDegrees = 90, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, start);
            var built = session.Read().Tiles.SelectMany(tile => tile.Splines).ToList();
            Assert.AreEqual(50.0, built.Single(spline => spline.Id == road.SplineIds[0]).ChainOffset.Value, 1e-3);
            session.Undo(summary, piece);
            Assert.AreEqual(0.0, session.Read().Tiles.SelectMany(tile => tile.Splines).Single(spline => spline.Id == road.SplineIds[0]).ChainOffset.Value, 1e-3);
        }

        [Test]
        public void StoringChainOffsetsWrittenAs0KeepsTheRowsAlongThemWhereTheyStand()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 420, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            // As earlier versions of the editor wrote them: every chain offset 0.
            foreach (var name in new[] { "tile_0_0.map", "tile_1_0.map" })
            {
                var file = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes(name), OmsiTileRecordLayouts.Instance);
                foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(file))
                    view.ChainOffset = 0;
                session.Workspace.Save(name, file);
            }
            summary = session.Read();
            var stale = OmsiMapSession.StaleChainOffsets(summary);
            Assert.AreEqual(road.SplineIds.Count - 1, stale.Count);
            var first = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var plan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(plan.Problem);
            session.AddAttachmentRow(summary, plan);
            var lamps = Lamps(summary);
            Assert.AreEqual(11, lamps.Count);
            var before = new[] { session.Workspace.ReadAllBytes("tile_0_0.map"), session.Workspace.ReadAllBytes("tile_1_0.map") };

            var change = session.StoreChainOffsets(summary);

            Assert.IsNotNull(change);
            Assert.AreEqual(0, OmsiMapSession.StaleChainOffsets(session.Read()).Count);
            AssertSamePlaces(lamps, Lamps(session.Read()));
            Assert.IsNull(session.StoreChainOffsets(summary));
            session.Undo(summary, change);
            CollectionAssert.AreEqual(before[0], session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(before[1], session.Workspace.ReadAllBytes("tile_1_0.map"));
        }

        [Test]
        public void DeletingATileGivesTheChainsBesideItTheirNewOffsetsAndKeepsTheirRowsWhereTheyStand()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 420, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var first = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var plan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(plan.Problem);
            session.AddAttachmentRow(summary, plan);
            summary = session.Read();
            // The lamps of tile 1, 0, which stays.
            var layout = new OmsiSplineAttachmentLayout(summary);
            var tile1 = summary.Tiles.Single(tile => tile.X == 1);
            var lampsOfTile1 = tile1.SplineAttachments.Where(row => row.AssetPath == @"Sceneryobjects\lamp.sco").SelectMany(row => layout.Place(tile1, row))
                .OrderBy(item => item.WorldX).ToList();
            Assert.Greater(lampsOfTile1.Count, 0);
            var firstOfTile1 = tile1.Splines.First(spline => road.SplineIds.Contains(spline.Id));
            Assert.Greater(firstOfTile1.ChainOffset.Value, 90.0);
            var tileBefore = session.Workspace.ReadAllBytes("tile_1_0.map");

            var result = session.DeleteTile(summary, summary.Tiles.Single(tile => tile.X == 0));

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Blockers));
            var read = session.Read();
            Assert.AreEqual(1, read.Tiles.Count);
            // The chain begins at the edge now, every offset counted from there; the lamps stand where they stood.
            var kept = read.Tiles[0].Splines.Where(spline => road.SplineIds.Contains(spline.Id)).ToList();
            Assert.AreEqual(0.0, kept.Single(spline => spline.Id == firstOfTile1.Id).ChainOffset.Value, 1e-3);
            Assert.AreEqual(0, OmsiMapSession.StaleChainOffsets(read).Count);
            AssertSamePlaces(lampsOfTile1, Lamps(read));

            // One step: taking it back brings the offsets and rows back too.
            session.ApplyTileChange(result.Change, true);
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_1_0.map"));
            Assert.AreEqual(2, session.Read().Tiles.Count);
        }

        [Test]
        public void AnObjectHangsOnTheFirstObjectOfARowAndGoesWithTheRow()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 50, StartY = 100, StartHeight = 2, EndX = 250, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var tile = summary.Tiles[0];
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var plan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), tile, first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(plan.Problem);
            session.AddAttachmentRow(summary, plan);
            var row = tile.SplineAttachments.Single(item => item.AssetPath == @"Sceneryobjects\lamp.sco");

            // As openOMSI reads it: an [attachObj] after the row naming the row's ID, instance 0, the point's index.
            var hung = session.AttachObject(summary, tile, row.Id, 1, @"Sceneryobjects\head.sco", 0);
            Assert.IsNotNull(hung);
            var attached = tile.AttachedObjects.Single();
            Assert.AreEqual(row.Id, attached.ParentId);
            Assert.AreEqual(1, attached.AttachPointIndex);
            var text = OmsiTextFile.Decode(session.Workspace.ReadAllBytes("tile_0_0.map")).Replace("\r", string.Empty);
            StringAssert.Contains("[attachObj]\n0\n" + @"Sceneryobjects\head.sco" + "\n" + attached.Id + "\n" + row.Id + "\n0\n1\n", text);
            Assert.Greater(text.IndexOf("[attachObj]", StringComparison.Ordinal), text.IndexOf("[splineAttachement]", StringComparison.Ordinal));
            Assert.AreEqual(1, session.Read().Tiles[0].AttachedObjects.Count(item => item.ParentId == row.Id));

            // Deleting the row takes the object hung on it with it; taking it back brings both back.
            var deleted = session.DeleteAttachmentRow(summary, tile, row);
            Assert.IsTrue(deleted.Succeeded, string.Join("; ", deleted.Blockers.Select(blocker => blocker.ToString())));
            Assert.AreEqual(0, tile.AttachedObjects.Count);
            Assert.AreEqual(0, session.Read().Tiles[0].AttachedObjects.Count);
            session.Undo(summary, deleted.Change);
            Assert.AreEqual(1, tile.AttachedObjects.Count);
            Assert.AreEqual(row.Id, session.Read().Tiles[0].AttachedObjects.Single().ParentId);
        }

        [Test]
        public void UndoingARevertPutsTheVeryRecordsOfRowsAndAttachedObjectsBackAndRedoTheRevertedOnes()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 50, StartY = 100, StartHeight = 2, EndX = 250, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var tile = summary.Tiles[0];
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var plan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), tile, first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(plan.Problem);
            session.AddAttachmentRow(summary, plan);
            var row = tile.SplineAttachments.Single(item => item.AssetPath == @"Sceneryobjects\lamp.sco");
            Assert.IsNotNull(session.AttachObject(summary, tile, row.Id, 1, @"Sceneryobjects\head.sco", 0));
            var attached = tile.AttachedObjects.Single(item => item.ParentId == row.Id);

            var revert = session.RevertTile(summary, "tile_0_0.map");

            CollectionAssert.DoesNotContain(tile.SplineAttachments, row);
            CollectionAssert.DoesNotContain(tile.AttachedObjects, attached);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
            var revertedRows = tile.SplineAttachments.ToList();
            var revertedAttached = tile.AttachedObjects.ToList();

            session.Undo(summary, revert);

            // The row and the object hung on it are the records the steps before the revert hold, not ones read again.
            Assert.AreSame(row, tile.SplineAttachments.Single(item => item.Id == row.Id));
            Assert.AreSame(attached, tile.AttachedObjects.Single(item => item.Id == attached.Id));
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);

            session.Redo(summary, revert);

            Assert.AreEqual(revertedRows.Count, tile.SplineAttachments.Count);
            for (var index = 0; index < revertedRows.Count; index++)
                Assert.AreSame(revertedRows[index], tile.SplineAttachments[index]);
            Assert.AreEqual(revertedAttached.Count, tile.AttachedObjects.Count);
            for (var index = 0; index < revertedAttached.Count; index++)
                Assert.AreSame(revertedAttached[index], tile.AttachedObjects[index]);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void RevertingATileWhoseEditsLaidWaterKeepsTheSummaryAsTheFilesSayThroughUndoAndRedo()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            Assert.IsNull(tile.Water);
            Assert.IsNotNull(session.SetTileWater(summary, tile, 5.0));
            StringAssert.Contains("[water]", OmsiTextFile.Decode(session.Workspace.ReadAllBytes("tile_0_0.map")));

            var revert = session.RevertTile(summary, "tile_0_0.map");

            Assert.IsNull(tile.Water);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
            // The water file is not one the revert writes: its copy stays, unread while the tile has no [water] entry.
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.water"));

            session.Undo(summary, revert);

            CollectionAssert.AreEqual(new[] { 5f, 5f, 5f, 5f }, tile.Water);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);

            session.Redo(summary, revert);

            Assert.IsNull(tile.Water);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void ARowOnlyLaysObjectsAlongItsOwnTileAndNotBeforeItsOwnSpline()
        {
            var session = OpenProject();
            var summary = session.Read();
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 420, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var layout = new OmsiSplineAttachmentLayout(summary);
            var tile0 = summary.Tiles[0];
            var first = tile0.Splines.Single(spline => spline.Id == road.SplineIds[0]);

            // Every 20 m from 10 m on along the first spline: the objects stop where the road's last spline of tile 0 ends,
            // which may reach a little past x 300.
            var record = new OmsiSplineAttachmentRecord
            {
                AssetPath = @"Sceneryobjects\lamp.sco", SplineIndex = tile0.Splines.IndexOf(first), LateralOffset = 6, StartDistance = 10, Interval = 20, Range = 200
            };
            var inTile0 = tile0.Splines.Where(spline => road.SplineIds.Contains(spline.Id)).Sum(spline => spline.LengthMeters);
            Assert.Less(inTile0, 220.0);
            var placed = layout.Place(tile0, record);
            Assert.AreEqual(Enumerable.Range(0, 11).Select(number => 10.0 + 20 * number).Where(along => along <= inTile0).Select(along => 200.0 + along).ToArray(),
                placed.Select(item => Math.Round(item.WorldX, 6)).ToArray());

            // A spline in tile 1 counts from its stored offset; a start before that offset is not drawn at all.
            var tile1 = summary.Tiles[1];
            var later = tile1.Splines.First(spline => road.SplineIds.Contains(spline.Id));
            var offset = later.ChainOffset.Value;
            Assert.Greater(offset, 90.0);
            var onLater = new OmsiSplineAttachmentRecord
            {
                AssetPath = @"Sceneryobjects\lamp.sco", SplineIndex = tile1.Splines.IndexOf(later), LateralOffset = 6, StartDistance = offset + 5, Interval = 0
            };
            Assert.AreEqual(1, layout.Place(tile1, onLater).Count);
            Assert.AreEqual(200.0 + offset + 5, layout.Place(tile1, onLater)[0].WorldX, 1e-6);
            onLater.StartDistance = 5;
            Assert.AreEqual(0, layout.Place(tile1, onLater).Count);

            // Laid by the tool, the row has a record in each tile, and each gives its tile's lamps.
            var plan = OmsiAttachmentRows.Plan(summary, layout, tile0, first, new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(plan.Problem);
            Assert.AreEqual(2, plan.Parts.Count);
            Assert.AreSame(tile1, plan.Parts[1].Tile);
            // Its start is its first lamp's distance along the road, as the stored offsets count it.
            Assert.AreEqual(plan.Objects[plan.Parts[0].Count].WorldX - 200.0, plan.Parts[1].StartDistance, 1e-6);
            session.AddAttachmentRow(summary, plan);
            Assert.AreEqual(11, Lamps(session.Read()).Count);
        }

        [Test]
        public void ARowLaidInPartsPerTileIsChangedAsOneKeepingItsRecords()
        {
            var session = OpenProject();
            var summary = session.Read();
            var start = BuildRoadAcrossTiles(session, summary);
            var laid = session.AddAttachmentRow(summary, OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], start,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 }));
            var tilesLaid = new[] { session.Workspace.ReadAllBytes("tile_0_0.map"), session.Workspace.ReadAllBytes("tile_1_0.map") };
            var ids = laid.Added.Select(item => item.Value.Id).ToArray();

            // Picked at its part in tile 1, the row is both records, seen along the road from its east end: lamps 10 m
            // to 210 m along it, 6 m to the left of west.
            var row = OmsiAttachmentRows.RowOf(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[1], laid.Added[1].Value);
            Assert.AreEqual(2, row.Records.Count);
            Assert.AreEqual(11, row.ObjectCount);
            Assert.AreEqual(-6.0, row.Request.LateralOffset, 1e-9);
            Assert.AreEqual(10.0, row.From, 1e-6);
            Assert.AreEqual(210.0, row.To, 1e-6);
            Assert.IsFalse(row.Continues);

            // Every 25 m and 8 m from the centre: nine lamps from the same first one on, in the same two records.
            var result = session.ChangeAttachmentRow(summary, row, new OmsiAttachmentRowRequest
            {
                AssetPath = row.Request.AssetPath, LateralOffset = -8, Height = row.Request.Height, HeadingDegrees = row.Request.HeadingDegrees, Interval = 25
            });
            Assert.IsTrue(result.Succeeded, result.Problem);
            CollectionAssert.AreEquivalent(ids, result.Change.Added.Select(item => item.Value.Id).ToArray());
            var lamps = Lamps(session.Read());
            Assert.AreEqual(Enumerable.Range(0, 9).Select(number => 210.0 + 25 * number).ToArray(), lamps.Select(item => Math.Round(item.WorldX, 6)).ToArray());
            Assert.IsTrue(lamps.All(item => Math.Abs(item.WorldY - 92.0) < 1e-6));
            Assert.AreEqual(9, Lamps(summary).Count);

            // Taken back, the tiles are as laid; done again, the nine lamps return.
            session.Undo(summary, result.Change);
            CollectionAssert.AreEqual(tilesLaid[0], session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(tilesLaid[1], session.Workspace.ReadAllBytes("tile_1_0.map"));
            Assert.AreEqual(11, Lamps(summary).Count);
            session.Redo(summary, result.Change);
            Assert.AreEqual(9, Lamps(summary).Count);

            // Another object stands where the lamps stood.
            var changed = OmsiAttachmentRows.RowOf(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0],
                summary.Tiles[0].SplineAttachments.Single(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));
            Assert.AreEqual(2, changed.Records.Count);
            var swap = session.ChangeAttachmentRow(summary, changed, new OmsiAttachmentRowRequest
            {
                AssetPath = @"Sceneryobjects\bench.sco", LateralOffset = changed.Request.LateralOffset, Height = changed.Request.Height,
                HeadingDegrees = changed.Request.HeadingDegrees, Interval = changed.Request.Interval
            });
            Assert.IsTrue(swap.Succeeded, swap.Problem);
            var reread = session.Read();
            var layout = new OmsiSplineAttachmentLayout(reread);
            var benches = reread.Tiles.SelectMany(tile => tile.SplineAttachments.Where(item => item.AssetPath == @"Sceneryobjects\bench.sco")
                .SelectMany(item => layout.Place(tile, item))).OrderBy(item => item.WorldX).ToList();
            AssertSamePlaces(lamps, benches);
            Assert.AreEqual(0, Lamps(reread).Count);
        }

        [Test]
        public void ARowShortenedToOneObjectLeavesTheTileItNoLongerReaches()
        {
            var session = OpenProject();
            var summary = session.Read();
            var start = BuildRoadAcrossTiles(session, summary);
            // Lamps at 280, 300 and 320: one in tile 0, two in tile 1.
            var laid = session.AddAttachmentRow(summary, OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], start,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 }, 80, 120));
            Assert.AreEqual(2, laid.Added.Count);
            var row = OmsiAttachmentRows.RowOf(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], laid.Added[0].Value);
            var request = new OmsiAttachmentRowRequest
            {
                AssetPath = row.Request.AssetPath, LateralOffset = row.Request.LateralOffset, Height = row.Request.Height, HeadingDegrees = row.Request.HeadingDegrees
            };

            // Every 40 m: lamps at 280 and 320, still one per tile.
            request.Interval = 40;
            var wider = session.ChangeAttachmentRow(summary, row, request);
            Assert.IsTrue(wider.Succeeded, wider.Problem);
            Assert.AreEqual(new[] { 280.0, 320.0 }, Lamps(session.Read()).Select(item => Math.Round(item.WorldX, 6)).ToArray());

            // A single lamp: the record in tile 1 goes, the one in tile 0 keeps its ID.
            var single = OmsiAttachmentRows.RowOf(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0],
                summary.Tiles[0].SplineAttachments.Single(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));
            request.Interval = 0;
            var one = session.ChangeAttachmentRow(summary, single, request);
            Assert.IsTrue(one.Succeeded, one.Problem);
            Assert.AreEqual(new[] { 280.0 }, Lamps(session.Read()).Select(item => Math.Round(item.WorldX, 6)).ToArray());
            Assert.AreEqual(0, summary.Tiles[1].SplineAttachments.Count(item => item.AssetPath == @"Sceneryobjects\lamp.sco"));
            Assert.AreEqual(laid.Added[0].Value.Id, summary.Tiles[0].SplineAttachments.Single(item => item.AssetPath == @"Sceneryobjects\lamp.sco").Id);
            session.Undo(summary, one.Change);
            Assert.AreEqual(2, Lamps(summary).Count);
        }

        [Test]
        public void ARowContinuedOnAnotherTileGetsTheNewValuesInEveryContinuation()
        {
            var session = OpenProject();
            var summary = session.Read();
            var start = BuildRoadAcrossTiles(session, summary);
            var laid = session.AddAttachmentRow(summary, OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], start,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 }, 10, 50));
            var master = laid.Added.Single().Value;
            // A continuation on tile 1 with the master's values, as the OMSI editor writes them.
            var tile = Encoding.Unicode.GetString(session.Workspace.ReadAllBytes("tile_1_0.map"));
            tile += string.Join("\r\n", "[splineAttachement_repeater]", "0", "0", "3", @"Sceneryobjects\lamp.sco", master.Id.ToString(CultureInfo.InvariantCulture), "0",
                "6", "0", master.StartDistance.ToString(CultureInfo.InvariantCulture), "0", "0", "0", "20", master.Range.ToString(CultureInfo.InvariantCulture), "0", "0", "") + "\r\n";
            session.Workspace.Save("tile_1_0.map", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(tile.TrimStart('﻿'))).ToArray());
            summary = session.Read();
            var before = session.Workspace.ReadAllBytes("tile_1_0.map");
            var record = summary.Tiles[0].SplineAttachments.Single(item => item.Id == master.Id);

            var row = OmsiAttachmentRows.RowOf(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], record);
            Assert.IsTrue(row.Continues);
            Assert.AreEqual(1, row.Records.Count);
            var result = session.ChangeAttachmentRow(summary, row, new OmsiAttachmentRowRequest
            {
                AssetPath = @"Sceneryobjects\bench.sco", LateralOffset = 8, Height = 0.5, HeadingDegrees = 90, Interval = 20
            });
            Assert.IsTrue(result.Succeeded, result.Problem);

            var reread = session.Read();
            var rows = reread.Tiles.SelectMany(item => item.SplineAttachments).Where(item => item.Id == master.Id).ToList();
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual(1, rows.Count(item => item.IsRepeater));
            foreach (var item in rows)
            {
                Assert.AreEqual(@"Sceneryobjects\bench.sco", item.AssetPath);
                Assert.AreEqual(8.0, item.LateralOffset, 1e-9);
                Assert.AreEqual(0.5, item.Height, 1e-9);
                Assert.AreEqual(90.0, item.HeadingDegrees, 1e-9);
                Assert.AreEqual(master.StartDistance, item.StartDistance, 1e-6);
            }
            session.Undo(summary, result.Change);
            CollectionAssert.AreEqual(before, session.Workspace.ReadAllBytes("tile_1_0.map"));
        }

        /// <summary>
        /// A road east at y 100 from 200 to 290 in tile 0, then one built from 420 back west ending on it, so the chain runs
        /// against it in tile 1; returns the first spline.
        /// </summary>
        private static OmsiSplineRecord BuildRoadAcrossTiles(OmsiMapSession session, OmsiMapSummary summary)
        {
            var first = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 290, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var firstEnd = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == first.SplineIds.Last()), true);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 420, StartY = 100, StartHeight = 2, StartHeadingDegrees = 270, EndX = 290, EndY = 100, EndHeight = 2,
                EndJoinHeadingDegrees = 270, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, firstEnd);
            return summary.Tiles[0].Splines.Single(spline => spline.Id == first.SplineIds[0]);
        }

        [Test]
        public void RowsStayWhereTheyStandWhenARoadIsBuiltOnAtTheStartOfTheirChain()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A road east from 200 to 290 at y 100 with a lamp every 20 m along it.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 290, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var first = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var plan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            session.AddAttachmentRow(summary, plan);
            var lamps = Lamps(summary);
            Assert.AreEqual(4, lamps.Count);

            // A piece built on at the road's start makes its chain begin 50 m earlier; the lamps stay.
            var start = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]), false);
            var before = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 200, EndY = 100, EndHeight = 2, EndJoinHeadingDegrees = 90,
                HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, start);
            AssertSamePlaces(lamps, Lamps(summary));
            AssertSamePlaces(lamps, Lamps(session.Read()));

            // Deleting the piece again and taking that back keeps them too.
            var piece = summary.Tiles[0].Splines.Single(spline => spline.Id == before.SplineIds[0]);
            var deletion = session.DeleteSpline(summary, summary.Tiles[0], piece);
            Assert.IsTrue(deletion.Succeeded);
            AssertSamePlaces(lamps, Lamps(summary));
            session.Undo(summary, deletion.Change);
            AssertSamePlaces(lamps, Lamps(summary));
            session.Undo(summary, before);
            AssertSamePlaces(lamps, Lamps(session.Read()));
        }

        private static List<OmsiPlacedAttachment> Lamps(OmsiMapSummary summary)
        {
            var layout = new OmsiSplineAttachmentLayout(summary);
            var result = new List<OmsiPlacedAttachment>();
            foreach (var tile in summary.Tiles)
                foreach (var row in tile.SplineAttachments.Where(item => item.AssetPath == @"Sceneryobjects\lamp.sco"))
                    result.AddRange(layout.Place(tile, row));
            return result.OrderBy(item => item.WorldX).ToList();
        }

        private static void AssertSamePlaces(List<OmsiPlacedAttachment> expected, List<OmsiPlacedAttachment> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                Assert.AreEqual(expected[index].WorldX, actual[index].WorldX, 0.01, "lamp " + index);
                Assert.AreEqual(expected[index].WorldY, actual[index].WorldY, 0.01, "lamp " + index);
            }
        }

        [Test]
        public void RoadsMeetingOtherRoadsAreFoundWhereTheyEndOnOrCrossThem()
        {
            // The map's road profile, now with a lane each way: an 8 m carriageway, a road for junctions.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            File.WriteAllText(Path.Combine(installation, "Splines", "road.sli"),
                "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n" +
                "[path]\r\n0\r\n-2\r\n0.15\r\n3.5\r\n1\r\n[path]\r\n0\r\n2\r\n0.15\r\n3.5\r\n0\r\n");
            File.WriteAllText(Path.Combine(installation, "Splines", "rail.sli"),
                "[texture]\r\nrail.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-1.5\r\n0.2\r\n0\r\n1\r\n\r\n[profilepnt]\r\n1.5\r\n0.2\r\n1\r\n1\r\n" +
                "[path]\r\n2\r\n0\r\n0.2\r\n1.4\r\n2\r\n");
            var profiles = new OmsiSplineProfileCatalog(installation);
            Assert.IsTrue(OmsiRoadJunctions.IsRoad(profiles.Get(@"Splines\road.sli")));
            Assert.IsFalse(OmsiRoadJunctions.IsRoad(profiles.Get(@"Splines\rail.sli")));
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));

            // Spline 10 runs north from 100, 100 to 100, 150. A road east at 125 crosses it 20 m from its start.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 80, StartY = 125, EndX = 120, EndY = 125, HeightMode = OmsiRoadHeightMode.Manual }, null);
            var crossing = OmsiRoadJunctions.FirstCrossing(summary, profiles, plan, 1.0, new int[0]);
            Assert.AreEqual(10, crossing.Road.Spline.Id);
            Assert.AreEqual(25.0, crossing.Road.Distance, 1e-6);
            Assert.AreEqual(20.0, crossing.Along, 1e-6);
            Assert.AreEqual(90.0, crossing.HeadingDegrees, 1e-6);
            // Ignored, or too near an end of the new road, it does not count.
            Assert.IsNull(OmsiRoadJunctions.FirstCrossing(summary, profiles, plan, 1.0, new[] { 10 }));
            Assert.IsNull(OmsiRoadJunctions.FirstCrossing(summary, profiles, plan, 25.0, new int[0]));

            // Further east it crosses spline 11 too, which runs north from 200, 100: both in the order the road meets them.
            var longer = OmsiRoadPlanner.Plan(new OmsiRoadRequest { StartX = 80, StartY = 125, EndX = 220, EndY = 125, HeightMode = OmsiRoadHeightMode.Manual }, null);
            var crossings = OmsiRoadJunctions.Crossings(summary, profiles, longer, 1.0, new int[0]);
            CollectionAssert.AreEqual(new[] { 10, 11 }, crossings.Select(each => each.Road.Spline.Id));
            Assert.AreEqual(20.0, crossings[0].Along, 1e-6);
            Assert.AreEqual(120.0, crossings[1].Along, 1e-6);
            Assert.AreEqual(25.0, crossings[1].Road.Distance, 1e-6);
            CollectionAssert.AreEqual(new[] { 11 }, OmsiRoadJunctions.Crossings(summary, profiles, longer, 1.0, new[] { 10 }).Select(each => each.Road.Spline.Id));

            // An end on its carriageway lies on it; 6 m beside it, past its 4 m half width, does not.
            Assert.AreEqual(10, OmsiRoadJunctions.RoadAt(summary, profiles, 101, 140).Spline.Id);
            Assert.IsNull(OmsiRoadJunctions.RoadAt(summary, profiles, 106, 140));

            // Side arms stay between 35° and 145° off the road, on their side.
            Assert.AreEqual(35.0, OmsiRoadJunctions.SideHeading(10), 1e-9);
            Assert.AreEqual(-145.0, OmsiRoadJunctions.SideHeading(-170), 1e-9);
            Assert.AreEqual(90.0, OmsiRoadJunctions.SideHeading(450), 1e-9);

            // A junction of the road and a street joining at 60°: the road's arms ahead and back are the pair to lay on it.
            var road = profiles.Get(@"Splines\road.sli");
            var junction = OmsiJunctionGenerator.Junction(OmsiRoadJunctions.Arms(@"Splines\road.sli", road, @"Splines\road.sli", road, new[] { 60.0 }, new double[0]), null, "Joined");
            var helpers = OmsiSceneryObject.Parse(OmsiTextFile.Encode(junction.Sco, OmsiTextEncoding.Windows1252)).SplineHelpers;
            var pair = OmsiRoadJunctions.MainPair(helpers);
            Assert.AreEqual(180.0, Math.Abs(OmsiRoadPlanner.Normalize(helpers[pair[0]].HeadingDegrees)), 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(helpers[pair[1]].HeadingDegrees), 1e-6);
            Assert.AreEqual(3, helpers.Count);
        }

        private static double Distance(OmsiMapPoint a, OmsiMapPoint b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }

        [Test]
        public void ParkingSpacesStandBesideTheOutermostLaneOfASideInLineWithItAsOpenOmsiWantsThem()
        {
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            // A lane each way, 3.5 m wide, at 2 m: the right one runs along the spline, the left one against it.
            File.WriteAllText(Path.Combine(installation, "Splines", "road.sli"),
                "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n" +
                "[path]\r\n0\r\n-2\r\n0.15\r\n3.5\r\n1\r\n[path]\r\n0\r\n2\r\n0.15\r\n3.5\r\n0\r\n");
            var profiles = new OmsiSplineProfileCatalog(installation);
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var tile = summary.Tiles.First(each => each.Splines.Any(spline => spline.Id == 10));
            var chain = OmsiSplineChain.Around(summary, tile, tile.Splines.First(spline => spline.Id == 10), 0.0);

            // On the right: beside the right lane (1.75 + 0.1 + 1 m from its middle), heading with it, whole spaces only.
            var right = OmsiParkingRow.Plan(chain, profiles, 0.0, 50.0, true);
            Assert.IsNull(right.Problem);
            Assert.AreEqual(8, right.Spaces.Count);
            Assert.AreEqual(104.85, right.Spaces[1].Position.X, 1e-6);
            Assert.AreEqual(100.0 + 2.75 + 5.5, right.Spaces[1].Position.Y, 1e-6);
            Assert.AreEqual(0.0, right.Spaces[1].HeadingDegrees, 1e-9);
            // The side bounds openOMSI checks: 1.2 to 4.2 m right of the lane's middle.
            var beside = right.Spaces[1].Position.X - 102.0;
            Assert.That(beside, Is.InRange(OmsiParkingRow.NearestBesideLane, OmsiParkingRow.FarthestBesideLane));
            // A car parks in only from 8 m after the lane's start: not in the first space, in the second.
            Assert.IsFalse(right.Spaces[0].ParkInPossible);
            Assert.IsTrue(right.Spaces[1].ParkInPossible);
            Assert.IsTrue(right.Spaces[right.Spaces.Count - 1].ParkInPossible);

            // On the left: beside the left lane, which runs the other way, so the spaces face south.
            var left = OmsiParkingRow.Plan(chain, profiles, 0.0, 50.0, false);
            Assert.AreEqual(95.15, left.Spaces[1].Position.X, 1e-6);
            Assert.AreEqual(180.0, left.Spaces[1].HeadingDegrees, 1e-9);
            // Its lane starts at the spline's end, so the first space (near the spline's start) is the one too near the lane's end.
            Assert.IsFalse(left.Spaces[0].ParkInPossible);
            Assert.IsTrue(left.Spaces[left.Spaces.Count - 1].ParkInPossible);

            // A stretch shorter than a space, or a side with no lane for traffic that way, makes no row.
            Assert.AreEqual("short", OmsiParkingRow.Plan(chain, profiles, 10.0, 12.0, true).Problem);
            File.WriteAllText(Path.Combine(installation, "Splines", "road.sli"),
                "[texture]\r\nroad.bmp\r\n\r\n[profile]\r\n0\r\n\r\n[profilepnt]\r\n-4\r\n0.15\r\n0\r\n1\r\n\r\n[profilepnt]\r\n4\r\n0.15\r\n1\r\n1\r\n" +
                "[path]\r\n0\r\n2\r\n0.15\r\n3.5\r\n0\r\n");
            Assert.AreEqual("no_lane", OmsiParkingRow.Plan(chain, new OmsiSplineProfileCatalog(installation), 0.0, 50.0, false).Problem);
        }

        [Test]
        public void TerrainCanBeFittedToABuiltRoadLaterAndReleasedAgain()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 200, StartHeight = 2, EndX = 100, EndY = 260, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var built = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));

            var piece = summary.Tiles[0].Splines.Single(spline => spline.Id == built.SplineIds[1]);
            var road = session.BuiltRoadOf(summary, piece);
            CollectionAssert.AreEquivalent(built.SplineIds, road.Select(pair => pair.Value.Id));
            // Spline 10 of the original map is never part of a road built here.
            Assert.IsFalse(session.IsBuiltHere(summary.Tiles[0].Splines.Single(spline => spline.Id == 10)));

            var fit = session.SetTerrainAlignment(summary, road, true);
            Assert.AreEqual(OmsiSplineChangeKind.TerrainAlignment, fit.Kind);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsTrue(tileFileHasAlignment(session));
            Assert.IsNull(session.SetTerrainAlignment(summary, session.BuiltRoadOf(summary, piece), true));

            session.Undo(summary, fit);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(tileFileHasAlignment(session));
            session.Redo(summary, fit);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));

            var release = session.SetTerrainAlignment(summary, session.BuiltRoadOf(summary, piece), false);
            Assert.AreEqual(plan.Pieces.Count, release.SplineIds.Count);
            Assert.IsFalse(session.Workspace.IsModified("tile_0_0.map.terrain"));
            Assert.IsFalse(tileFileHasAlignment(session));
        }

        [Test]
        public void MovingAJointWithoutKinksKeepsItsHeadingAndBendsSplinesWithFreeEndsAsOneArc()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 3
            }, null), @"Splines\road.sli", end, null);
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");

            // The joint between spline 10 and the new spline moves 10 m east; both other ends are free.
            var joint = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == 10), true);
            var move = OmsiSplineEditing.PlanJointMove(summary, joint, 110, 150, true);
            Assert.IsFalse(move.HasErrors, string.Join("; ", move.Issues));
            Assert.IsFalse(move.Splines.Any(geometry => geometry.SplitOff));
            CollectionAssert.AreEquivalent(new[] { 10, road.SplineIds[0] }, move.Splines.Select(geometry => geometry.Spline.Id));
            var changes = session.ApplyJointMove(summary, move, out var blockers);
            Assert.IsEmpty(blockers);

            var spline10 = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var next = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]);
            // Both bend through the new point, still heading north there, and keep their other ends and heights.
            var moved = OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], spline10, 300, true);
            Assert.AreEqual(110.0, moved.X, 1e-6);
            Assert.AreEqual(150.0, moved.Y, 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(new OmsiSplineEnd(summary.Tiles[0], spline10, true).OutwardHeadingDegrees), 1e-6);
            Assert.AreNotEqual(0.0, spline10.RadiusMeters);
            Assert.AreEqual(100.0, OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], spline10, 300, false).Y, 1e-6);
            Assert.AreEqual(2.0, spline10.EndHeight, 1e-9);
            var start = OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], next, 300, false);
            var finish = OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], next, 300, true);
            Assert.AreEqual(110.0, start.X, 1e-6);
            Assert.AreEqual(100.0, finish.X, 1e-6);
            Assert.AreEqual(170.0, finish.Y, 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(next.HeadingDegrees), 1e-6);
            Assert.AreEqual(3.0, next.EndHeight, 1e-9);
            var continuity = OmsiSplineContinuity.Check(session.Read());
            Assert.AreEqual(continuity.LinkCount, continuity.ConnectedCount);

            for (var index = changes.Count - 1; index >= 0; index--)
                session.Undo(summary, changes[index]);
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
        }

        [Test]
        public void MovingAJointWithoutKinksSplitsASplineWithAJoinedOtherEndIntoTwoArcs()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            // Two pieces after spline 10: the first one's far end is joined to the second.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 190, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2, MaximumPieceLength = 20
            }, null), @"Splines\road.sli", end, null);
            Assert.AreEqual(2, road.SplineIds.Count);
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");
            var configBefore = session.Workspace.ReadAllBytes("global.cfg");
            var tile = summary.Tiles[0];
            var joint = new OmsiSplineEnd(tile, tile.Splines.Single(spline => spline.Id == 10), true);

            // 8 m east: the first piece must leave the joint northwards and reach the second one northwards, an S of two arcs.
            var move = OmsiSplineEditing.PlanJointMove(summary, joint, 108, 150, true);
            Assert.IsFalse(move.HasErrors, string.Join("; ", move.Issues));
            Assert.That(move.Issues.Select(issue => issue.Message), Has.None.Contains("kink"));
            Assert.AreEqual(1, move.Splines.Count(geometry => geometry.SplitOff));
            var splinesBefore = tile.Splines.Count;
            var changes = session.ApplyJointMove(summary, move, out var blockers);
            Assert.IsEmpty(blockers);
            Assert.AreEqual(splinesBefore + 1, tile.Splines.Count);

            // From the joint to the second piece: positions and headings meet at every end, the joint still faces north.
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var split = tile.Splines.Single(spline => spline.Id == first.NextId);
            var second = tile.Splines.Single(spline => spline.Id == road.SplineIds[1]);
            Assert.AreEqual(split.Id, second.PreviousId);
            var firstStart = OmsiMapGeometry.GetSplineEndpoint(tile, first, 300, false);
            Assert.AreEqual(108.0, firstStart.X, 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(first.HeadingDegrees), 1e-6);
            AssertMeet(tile, first, split);
            AssertMeet(tile, split, second);
            Assert.AreEqual(2.0, split.EndHeight, 1e-9);
            var continuity = OmsiSplineContinuity.Check(session.Read());
            Assert.AreEqual(continuity.LinkCount, continuity.ConnectedCount);

            for (var index = changes.Count - 1; index >= 0; index--)
                session.Undo(summary, changes[index]);
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
            CollectionAssert.AreEqual(configBefore, session.Workspace.ReadAllBytes("global.cfg"));

            // Moving the start of spline 11, whose end is free too, keeps its end and runs straight to the new start.
            var start11 = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == 11), false);
            var startMove = OmsiSplineEditing.PlanJointMove(summary, start11, 195, 95);
            var geometry = startMove.Splines.Single();
            Assert.AreEqual(195.0, geometry.LocalX, 1e-6);
            Assert.AreEqual(95.0, geometry.LocalY, 1e-6);
            var preview = geometry.Preview();
            var tail = OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], preview, 300, true);
            Assert.AreEqual(200.0, tail.X, 1e-6);
            Assert.AreEqual(130.0, tail.Y, 1e-6);
        }

        /// <summary>The end of one spline is the start of the next, with the same heading.</summary>
        private static void AssertMeet(OmsiTileSummary tile, OmsiSplineRecord before, OmsiSplineRecord after)
        {
            var end = OmsiMapGeometry.GetSplineEndpoint(tile, before, 300, true);
            var start = OmsiMapGeometry.GetSplineEndpoint(tile, after, 300, false);
            Assert.AreEqual(start.X, end.X, 1e-6, "x where #" + before.Id + " meets #" + after.Id);
            Assert.AreEqual(start.Y, end.Y, 1e-6, "y where #" + before.Id + " meets #" + after.Id);
            var heading = new OmsiSplineEnd(tile, before, true).OutwardHeadingDegrees;
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(heading - after.HeadingDegrees), 1e-6, "heading where #" + before.Id + " meets #" + after.Id);
        }

        [Test]
        public void MovingAJointKeepsTheShapeOfBothSplinesAndReportsTheKink()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 3
            }, null), @"Splines\road.sli", end, null);

            // Both splines are straight and stay straight; they meet with a kink at the moved joint instead of bending.
            var joint = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == 10), true);
            var move = OmsiSplineEditing.PlanJointMove(summary, joint, 110, 150);
            Assert.IsFalse(move.HasErrors, string.Join("; ", move.Issues));
            Assert.AreEqual(2, move.Splines.Count);
            foreach (var geometry in move.Splines)
                Assert.AreEqual(0.0, geometry.RadiusMeters, "spline " + geometry.Spline.Id);
            // Spline 10 now heads 11.3° east of north, the new spline leaves the joint 26.6° west of north.
            Assert.That(move.Issues.Select(issue => issue.Message), Has.Some.Contains("now meet with a kink of 38°"));
            var next = move.Splines.Single(geometry => geometry.Spline.Id == road.SplineIds[0]).Preview();
            var finish = OmsiMapGeometry.GetSplineEndpoint(summary.Tiles[0], next, 300, true);
            Assert.AreEqual(100.0, finish.X, 1e-6);
            Assert.AreEqual(170.0, finish.Y, 1e-6);
        }

        [Test]
        public void BendingASplineRunsItThroughTheHandleAndAnotherJointMoveKeepsTheBend()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 3
            }, null), @"Splines\road.sli", end, null);
            var tile = summary.Tiles[0];
            var spline10 = tile.Splines.Single(spline => spline.Id == 10);

            // Spline 10 runs from 100, 100 to 100, 150; bent through 95, 125 it turns 45.2° to the right and keeps its ends.
            var bend = OmsiSplineEditing.PlanBend(summary, tile, spline10, 95, 125);
            Assert.IsFalse(bend.HasErrors, string.Join("; ", bend.Issues));
            var bent = bend.Splines.Single().Preview();
            Assert.AreEqual(45.24, bent.LengthMeters / bent.RadiusMeters * 180.0 / Math.PI, 0.01);
            var middle = OmsiSplineEditing.CurvePoint(tile, bent, 300);
            Assert.AreEqual(95.0, middle.X, 1e-6);
            Assert.AreEqual(125.0, middle.Y, 1e-6);
            var bentEnd = OmsiMapGeometry.GetSplineEndpoint(tile, bent, 300, true);
            Assert.AreEqual(100.0, bentEnd.X, 1e-6);
            Assert.AreEqual(150.0, bentEnd.Y, 1e-6);
            Assert.AreEqual(2.0, bent.EndHeight, 1e-9);
            Assert.That(bend.Issues.Select(issue => issue.Message), Has.Some.Contains("now meets #" + road.SplineIds[0] + " with a kink of 23°"));
            // Straight runs it along the chord.
            Assert.AreEqual(0.0, OmsiSplineEditing.PlanBend(summary, tile, spline10, 95, 125, true).Splines.Single().RadiusMeters);

            session.UpdateSplines(summary, bend.Splines);
            spline10 = tile.Splines.Single(spline => spline.Id == 10);
            var joint = new OmsiSplineEnd(tile, spline10, true);
            var moved = OmsiSplineEditing.PlanJointMove(summary, joint, 110, 150).Splines.Single(geometry => geometry.Spline.Id == 10);
            Assert.AreEqual(45.24, moved.LengthMeters / moved.RadiusMeters * 180.0 / Math.PI, 0.01);
        }

        [Test]
        public void RaisingAJointKeepsTheFarEndsAndMeetsSmoothlyWhereOneFarEndIsFree()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            // Two 20 m pieces north of spline 10, all level at 2 m.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 190, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2, MaximumPieceLength = 20
            }, null), @"Splines\road.sli", end, null);
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");
            var tile = summary.Tiles[0];
            var joint = new OmsiSplineEnd(tile, tile.Splines.Single(spline => spline.Id == 10), true);

            var plan = OmsiSplineEditing.PlanJointHeight(summary, joint, 3.0);
            Assert.IsFalse(plan.HasErrors, string.Join("; ", plan.Issues));
            Assert.AreEqual(2, plan.Splines.Count);
            var change = session.UpdateSplines(summary, plan.Splines);

            var spline10 = tile.Splines.Single(spline => spline.Id == 10);
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var second = tile.Splines.Single(spline => spline.Id == road.SplineIds[1]);
            Assert.AreEqual(2.0, spline10.Height, 1e-9);
            Assert.AreEqual(3.0, spline10.EndHeight, 1e-9);
            Assert.AreEqual(3.0, first.Height, 1e-9);
            Assert.AreEqual(2.0, first.EndHeight, 1e-9);
            // The piece beyond keeps meeting level; spline 10, free at its start, follows the gradient of the joint.
            Assert.AreEqual(0.0, first.GradientAtPercent(first.LengthMeters), 1e-9);
            Assert.AreEqual(first.GradientAtPercent(0.0), spline10.GradientAtPercent(spline10.LengthMeters), 1e-9);
            Assert.AreEqual(-10.0, first.GradientAtPercent(0.0), 1e-9);
            Assert.AreEqual(2.0, second.Height, 1e-9);
            Assert.That(plan.Issues.Select(issue => issue.Message), Has.Some.Contains("steeper than 10.0 %"));
            Assert.That(plan.Issues.Select(issue => issue.Message), Has.None.Contains("apart"));
            var continuity = OmsiSplineContinuity.Check(session.Read());
            Assert.AreEqual(continuity.LinkCount, continuity.ConnectedCount);

            session.Undo(summary, change);
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
        }

        [Test]
        public void CantAtAJoinedEndGoesToTheSplineJoinedThereAndUndoRestoresTheFile()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 190, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2, MaximumPieceLength = 20
            }, null), @"Splines\road.sli", end, null);
            var tileBefore = session.Workspace.ReadAllBytes("tile_0_0.map");
            var tile = summary.Tiles[0];
            var spline10 = tile.Splines.Single(spline => spline.Id == 10);
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);

            // The end of spline 10 is joined to the first new piece, which therefore starts with the same cant.
            var plan = OmsiSplineEditing.PlanCross(summary, tile, spline10, spline10.CantStartPercent, 4.0, null, null);
            Assert.IsFalse(plan.HasErrors);
            Assert.AreEqual(2, plan.Splines.Count);
            var change = session.UpdateSplineCross(summary, plan.Splines);
            Assert.IsNotNull(change);
            spline10 = tile.Splines.Single(spline => spline.Id == 10);
            first = tile.Splines.Single(spline => spline.Id == first.Id);
            Assert.AreEqual(4.0, spline10.CantEndPercent, 1e-9);
            Assert.AreEqual(4.0, first.CantStartPercent, 1e-9);
            Assert.AreEqual(0.0, first.CantEndPercent, 1e-9);
            var continuity = OmsiSplineContinuity.Check(session.Read());
            Assert.AreEqual(continuity.LinkCount, continuity.ConnectedCount);
            Assert.IsNull(session.UpdateSplineCross(summary, OmsiSplineEditing.PlanCross(summary, tile, spline10, spline10.CantStartPercent, 4.0, null, null).Splines),
                "Writing the values it already has changes nothing.");

            var steep = OmsiSplineEditing.PlanCross(summary, tile, first, 4.0, 20.0, null, null);
            Assert.That(steep.Issues.Select(issue => issue.Message), Has.Some.Contains("steeper than 12 %"));
            Assert.IsTrue(OmsiSplineEditing.PlanCross(summary, tile, first, double.NaN, 0.0, null, null).HasErrors);

            session.Undo(summary, change);
            CollectionAssert.AreEqual(tileBefore, session.Workspace.ReadAllBytes("tile_0_0.map"));
            Assert.AreEqual(0.0, tile.Splines.Single(spline => spline.Id == 10).CantEndPercent, 1e-9);
            session.Redo(summary, change);
            Assert.AreEqual(4.0, tile.Splines.Single(spline => spline.Id == first.Id).CantStartPercent, 1e-9);
        }

        [Test]
        public void SkewIsOnlyThatOfTheSplineAndOnlyWhereTheTileHasIt()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var spline10 = tile.Splines.Single(spline => spline.Id == 10);
            if (!spline10.SkewStart.HasValue)
                Assert.Pass("The sample tile is older than version 14 and has no skew.");

            var plan = OmsiSplineEditing.PlanCross(summary, tile, spline10, spline10.CantStartPercent, spline10.CantEndPercent, 1.0, -1.0);
            Assert.AreEqual(1, plan.Splines.Count, "Skew is not carried to a neighbour.");
            session.UpdateSplineCross(summary, plan.Splines);
            spline10 = tile.Splines.Single(spline => spline.Id == 10);
            Assert.AreEqual(1.0, spline10.SkewStart.Value, 1e-9);
            Assert.AreEqual(-1.0, spline10.SkewEnd.Value, 1e-9);
        }

        [Test]
        public void MirroringAndTheTextureOffsetOfASplineAreWrittenAndUndone()
        {
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var before = session.Workspace.ReadAllBytes("tile_0_0.map");
            var spline = tile.Splines.Single(candidate => candidate.Id == 10);
            Assert.IsFalse(spline.IsMirrored);
            Assert.IsNotNull(spline.ChainOffset);

            var change = session.UpdateSplineLook(summary, new[] { new OmsiSplineLook { Tile = tile, Spline = spline, Mirrored = true, TextureOffset = 12.5 } });
            Assert.IsNotNull(change);
            spline = tile.Splines.Single(candidate => candidate.Id == 10);
            Assert.IsTrue(spline.IsMirrored);
            Assert.AreEqual(12.5, spline.ChainOffset.Value, 1e-9);
            var view = OmsiTileRecords.Of<OmsiSplineView>(OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance))
                .Single(candidate => candidate.Id == 10);
            Assert.IsTrue(view.IsMirrored);
            Assert.AreEqual(12.5, view.ChainOffset, 1e-9);
            Assert.IsNull(session.UpdateSplineLook(summary, new[] { new OmsiSplineLook { Tile = tile, Spline = spline, Mirrored = true, TextureOffset = 12.5 } }),
                "The same values change nothing.");

            // Mirroring alone keeps the offset; turning it off removes the line again.
            var plain = session.UpdateSplineLook(summary, new[] { new OmsiSplineLook { Tile = tile, Spline = spline, Mirrored = false } });
            Assert.IsNotNull(plain);
            spline = tile.Splines.Single(candidate => candidate.Id == 10);
            Assert.IsFalse(spline.IsMirrored);
            Assert.AreEqual(12.5, spline.ChainOffset.Value, 1e-9);
            Assert.Throws<ArgumentException>(() => session.UpdateSplineLook(summary, new[] { new OmsiSplineLook { Tile = tile, Spline = spline, TextureOffset = double.NaN } }));

            session.Undo(summary, plain);
            session.Undo(summary, change);
            CollectionAssert.AreEqual(before, session.Workspace.ReadAllBytes("tile_0_0.map"));
        }

        [Test]
        public void ChangingTheHeightOfAFreeEndKeepsTheGradientAtTheJoinedOtherEnd()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 170, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2
            }, null), @"Splines\road.sli", end, null);
            var tile = summary.Tiles[0];
            var start = new OmsiSplineEnd(tile, tile.Splines.Single(spline => spline.Id == 10), false);

            var plan = OmsiSplineEditing.PlanJointHeight(summary, start, 1.0);
            var geometry = plan.Splines.Single();
            Assert.AreEqual(1.0, geometry.Height, 1e-9);
            // 1 m over 50 m with a level end: the gradient runs from 4 % at the start to 0 at the joined end.
            Assert.AreEqual(4.0, geometry.GradientStartPercent, 1e-9);
            Assert.AreEqual(0.0, geometry.GradientEndPercent, 1e-9);
            Assert.IsEmpty(plan.Issues);
        }

        [Test]
        public void RaisingAJointBetweenSplinesJoinedOnBothSidesReportsTheChangeOfGradient()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 150, 1.0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 150, StartHeadingDegrees = 0, StartHeight = 2, EndX = 100, EndY = 210, HeightMode = OmsiRoadHeightMode.Manual,
                EndHeight = 2, MaximumPieceLength = 20
            }, null), @"Splines\road.sli", end, null);
            Assert.AreEqual(3, road.SplineIds.Count);
            var tile = summary.Tiles[0];
            var first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var joint = new OmsiSplineEnd(tile, first, true);

            var plan = OmsiSplineEditing.PlanJointHeight(summary, joint, 2.5);
            Assert.AreEqual(2, plan.Splines.Count);
            session.UpdateSplines(summary, plan.Splines);
            first = tile.Splines.Single(spline => spline.Id == road.SplineIds[0]);
            var second = tile.Splines.Single(spline => spline.Id == road.SplineIds[1]);
            Assert.AreEqual(2.5, first.EndHeight, 1e-9);
            Assert.AreEqual(2.5, second.Height, 1e-9);
            Assert.AreEqual(0.0, first.GradientAtPercent(0.0), 1e-9);
            Assert.AreEqual(0.0, second.GradientAtPercent(second.LengthMeters), 1e-9);
            // 0.5 m over 20 m with level far ends: +5 % arriving, -5 % leaving.
            Assert.AreEqual(5.0, first.GradientAtPercent(first.LengthMeters), 1e-9);
            Assert.AreEqual(-5.0, second.GradientAtPercent(0.0), 1e-9);
            Assert.That(plan.Issues.Select(issue => issue.Message), Has.Some.Contains("10.0 % apart"));
        }

        [Test]
        public void SplinesMeetingEndToEndWithoutNeighbourIdsMoveAndRiseTogether()
        {
            // Spline 12 runs 20 m south from 100, 170 and ends where spline 10 ends; neither names the other, as at the
            // tile borders of Grundorf.
            WriteUtf16("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", @"Splines\road.sli", "10", "0", "0", "100", "0", "100", "0", "50", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[spline]", "0", @"Splines\road.sli", "12", "0", "0", "100", "0", "170", "180", "20", "0", "0", "0", "0", "0", "0", "0", "0", "");
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var joint = new OmsiSplineEnd(tile, tile.Splines.Single(spline => spline.Id == 10), true);

            var touching = OmsiSplineEditing.Neighbour(summary, joint);
            Assert.AreEqual(12, touching.Spline.Id);
            Assert.IsTrue(touching.AtEnd);

            var plan = OmsiSplineEditing.PlanJointHeight(summary, joint, 1.0);
            Assert.AreEqual(2, plan.Splines.Count);
            session.UpdateSplines(summary, plan.Splines);
            var spline10 = tile.Splines.Single(spline => spline.Id == 10);
            var spline12 = tile.Splines.Single(spline => spline.Id == 12);
            Assert.AreEqual(1.0, spline10.EndHeight, 1e-9);
            Assert.AreEqual(1.0, spline12.EndHeight, 1e-9);
            Assert.AreEqual(0.0, spline10.Height, 1e-9);
            Assert.AreEqual(0.0, spline12.Height, 1e-9);
            // Both other ends are free, so the joint takes the gradient from one to the other: level here.
            Assert.AreEqual(0.0, spline10.GradientAtPercent(spline10.LengthMeters), 1e-9);
            Assert.AreEqual(0.0, spline12.GradientAtPercent(spline12.LengthMeters), 1e-9);

            var move = OmsiSplineEditing.PlanJointMove(summary, new OmsiSplineEnd(tile, spline10, true), 105, 150);
            CollectionAssert.AreEquivalent(new[] { 10, 12 }, move.Splines.Select(geometry => geometry.Spline.Id));
        }

        [Test]
        public void ARoadEndOnAJunctionPointKeepsItsHeightAndTheRoadMeetsThePointLevel()
        {
            // A junction at the end of spline 10, 100, 150, with its point at its origin facing south into the spline.
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "junction.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n0\r\n180\r\n");
            var session = OpenProject();
            var summary = session.Read();
            var tile = summary.Tiles[0];
            var junction = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\junction.sco", Id = 90, LocalX = 100, LocalY = 150, Height = 2 };
            tile.Objects.Add(junction);
            var ports = new OmsiJunctionCatalog(installation).Ports(tile, junction, 300);
            var spline10 = tile.Splines.Single(spline => spline.Id == 10);

            var onPoint = OmsiSplineEditing.PlanJointHeight(summary, new OmsiSplineEnd(tile, spline10, true), 3.0, ports);
            Assert.IsTrue(onPoint.HasErrors);
            Assert.That(onPoint.Issues.Select(issue => issue.Message), Has.Some.Contains("connection point of object #90"));

            // Raising the free start by 1 m: the spline still meets the point level, rising 4 % at the start.
            var geometry = OmsiSplineEditing.PlanJointHeight(summary, new OmsiSplineEnd(tile, spline10, false), 3.0, ports).Splines.Single();
            Assert.AreEqual(3.0, geometry.Height, 1e-9);
            Assert.AreEqual(-4.0, geometry.GradientStartPercent, 1e-9);
            Assert.AreEqual(0.0, geometry.GradientEndPercent, 1e-9);
            // Without the point the far end is free and the spline falls evenly.
            var free = OmsiSplineEditing.PlanJointHeight(summary, new OmsiSplineEnd(tile, spline10, false), 3.0).Splines.Single();
            Assert.AreEqual(-2.0, free.GradientStartPercent, 1e-9);
            Assert.AreEqual(-2.0, free.GradientEndPercent, 1e-9);
        }

        private static bool tileFileHasAlignment(OmsiMapSession session)
        {
            var tileFile = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            return tileFile.Records.Any(record => record.Name == "spline_terrain_align_2");
        }

        /// <summary>
        /// Every piece starts where the one before ends, with its heading and height, and the last ends at the point with
        /// the heading.
        /// </summary>
        private static void AssertSmooth(OmsiRoadPlan plan, double endX, double endY, double endHeading)
        {
            for (var index = 0; index < plan.Pieces.Count; index++)
            {
                var piece = plan.Pieces[index];
                piece.PointAt(piece.LengthMeters, out var x, out var y, out var height);
                var heading = piece.RadiusMeters == 0.0 ? piece.HeadingDegrees : piece.HeadingDegrees + piece.LengthMeters / piece.RadiusMeters * 180.0 / Math.PI;
                var nextX = index + 1 < plan.Pieces.Count ? plan.Pieces[index + 1].StartX : endX;
                var nextY = index + 1 < plan.Pieces.Count ? plan.Pieces[index + 1].StartY : endY;
                var nextHeading = index + 1 < plan.Pieces.Count ? plan.Pieces[index + 1].HeadingDegrees : endHeading;
                Assert.AreEqual(nextX, x, 1e-6, "x at the end of piece " + index);
                Assert.AreEqual(nextY, y, 1e-6, "y at the end of piece " + index);
                Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(nextHeading - heading), 1e-6, "heading at the end of piece " + index);
                if (index + 1 < plan.Pieces.Count)
                    Assert.AreEqual(plan.Pieces[index + 1].StartHeight, height, 1e-6, "height at the end of piece " + index);
            }
        }

        private static double Height(float[] heights, int column, int row)
        {
            return heights[row * OmsiTerrain.Resolution + column];
        }

        [Test]
        public void AnUndoOfARoadWhoseFileWasChangedSinceIsRefusedAndWritesNothing()
        {
            var session = OpenProject();
            var road = RoadAcrossTwoTiles(session, out var summary);
            session.PlaceObject(summary, summary.Tiles[0], @"Sceneryobjects\tree.sco", 20, 20, 0, 0);
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            var refused = Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, road));

            StringAssert.Contains("was changed in the meantime", refused.Message);
            Assert.IsEmpty(raised, "A refused step wrote nothing, so no failed roll-back is reported.");
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            Assert.IsTrue(road.IsApplied);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void AnUndoOfARoadWhoseFileWasTakenAwayIsRefusedAndWritesNothing()
        {
            var session = OpenProject();
            var road = RoadAcrossTwoTiles(session, out var summary);
            // Before, the check read the missing file and failed with FileNotFoundException; now it is a refusal like any other change.
            session.Workspace.Delete("tile_1_0.map");
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);

            var refused = Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, road));

            StringAssert.Contains("tile_1_0.map was changed in the meantime", refused.Message);
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            Assert.IsTrue(session.Workspace.IsDeleted("tile_1_0.map"));
            Assert.IsTrue(road.IsApplied);
        }

        [Test]
        public void AnUndoOfARoadWhoseWriteFailsHalfWayPutsTheFilesBackAndCanBeDoneLater()
        {
            var session = OpenProject();
            var road = RoadAcrossTwoTiles(session, out var summary);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var paths = road.Files.Select(file => file.RelativePath).ToList();
            var first = paths[0];
            var firstStamp = session.Workspace.Stamp(first);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            Exception failed;
            // The undo gives every file its original back, which takes the edited copy away; the last copy is held open, so that fails.
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, paths[paths.Count - 1], true))
                failed = Assert.Catch(() => session.Undo(summary, road));

            OmsiMapWorkspaceTests.AssertWriteFailure(failed);
            Assert.IsEmpty(raised, "The files were put back, so no failed roll-back is reported.");
            Assert.AreNotEqual(firstStamp, session.Workspace.Stamp(first), "The undo wrote " + first + " before it failed.");
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
            Assert.IsTrue(road.IsApplied);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);

            // Without the obstacle the very step succeeds.
            session.Undo(summary, road);

            Assert.IsFalse(road.IsApplied);
            foreach (var path in paths)
                Assert.IsFalse(session.Workspace.IsModified(path), path);
            Assert.AreEqual(0, summary.Tiles[1].Splines.Count);
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void AnUndoOfARoadWhoseRollBackFailsReportsBothFailuresTheStepsFirst()
        {
            var session = OpenProject();
            var road = RoadAcrossTwoTiles(session, out var summary);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var paths = road.Files.Select(file => file.RelativePath).ToList();
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            OmsiRollBackFailedException failed;
            // The first file's undo takes its copy away, which needs no save; putting the copy back does, and cannot.
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, paths[0], false))
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, paths[paths.Count - 1], true))
                failed = Assert.Throws<OmsiRollBackFailedException>(() => session.Undo(summary, road));

            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreSame(failed, raised[0]);

            var both = (AggregateException)failed.InnerException;
            Assert.AreEqual(2, both.InnerExceptions.Count);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[0]);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[1]);
            StringAssert.StartsWith(both.InnerExceptions[0].Message, failed.Message);
            StringAssert.Contains("Putting the files back as they were failed as well", failed.Message);
            // Part of the step stayed in the files: the first file is the original again, while the road still counts as built.
            Assert.IsFalse(session.Workspace.IsModified(paths[0]));
            Assert.IsTrue(road.IsApplied);
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
        }

        [Test]
        public void APasteThatFailsIsTakenBackAndKeepsItsFailure()
        {
            var session = OpenProject();
            var summary = session.Read();
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var calls = 0;
            var failure = new IOException("The ground could not be read.");
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            var thrown = Assert.Throws<IOException>(() => session.PasteObjects(summary, TwoPasteTargets(), asset => true, (x, y) =>
            {
                // The first object is put down; reading the ground for the second fails.
                if (++calls == 2)
                    throw failure;
                return 0.0;
            }));

            Assert.AreSame(failure, thrown);
            Assert.IsEmpty(raised, "What was pasted was taken back, so no failed roll-back is reported.");
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void APasteWhoseRollBackFailsReportsBothFailuresThePastesFirst()
        {
            var session = OpenProject();
            var summary = session.Read();
            var calls = 0;
            FileStream held = null;
            var failure = new IOException("The ground could not be read.");
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);
            OmsiRollBackFailedException failed;
            try
            {
                failed = Assert.Throws<OmsiRollBackFailedException>(() => session.PasteObjects(summary, TwoPasteTargets(), asset => true, (x, y) =>
                {
                    if (++calls < 2)
                        return 0.0;
                    // The first object is in the tile's copy now; holding the copy open keeps taking it back from taking the copy away.
                    held = new FileStream(Path.Combine(session.Workspace.WorkspacePath, "tile_0_0.map"), FileMode.Open, FileAccess.Read, FileShare.Read);
                    throw failure;
                }));
            }
            finally
            {
                held?.Dispose();
            }

            // Taking back the first object fails on its own write, with nothing written to put back: the paste reports the failed roll-back, once.
            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreSame(failed, raised[0]);
            var both = (AggregateException)failed.InnerException;
            Assert.AreEqual(2, both.InnerExceptions.Count);
            Assert.AreSame(failure, both.InnerExceptions[0]);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[1]);
            StringAssert.StartsWith(failure.Message, failed.Message);
            StringAssert.Contains("Putting the files back as they were failed as well", failed.Message);
        }

        [Test]
        public void APasteWhoseRollBackFailsInsideTheUndoOfAnObjectReportsTheFailedRollBackOnce()
        {
            var session = OpenProject();
            var summary = session.Read();
            var calls = 0;
            var obstacles = new List<IDisposable>();
            var failure = new IOException("The ground could not be read.");
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);
            OmsiRollBackFailedException failed;
            try
            {
                failed = Assert.Throws<OmsiRollBackFailedException>(() => session.PasteObjects(summary, TwoPasteTargets(), asset => true, (x, y) =>
                {
                    if (++calls < 2)
                        return 0.0;
                    // Taking the first object back writes the tile, then global.cfg: the tile's copy goes, which needs no save; global.cfg's
                    // copy is held open, so that fails; putting the tile's copy back needs a save, and cannot. The undo's own roll-back fails.
                    obstacles.Add(OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_0_0.map", false));
                    obstacles.Add(OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "global.cfg", true));
                    throw failure;
                }));
            }
            finally
            {
                for (var index = obstacles.Count - 1; index >= 0; index--)
                    obstacles[index].Dispose();
            }

            var both = (AggregateException)failed.InnerException;
            Assert.AreSame(failure, both.InnerExceptions[0]);
            Assert.IsInstanceOf<OmsiRollBackFailedException>(both.InnerExceptions[1]);
            // The undo of the object reported its failed roll-back; the paste that holds it does not report it again.
            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreSame(both.InnerExceptions[1], raised[0]);
        }

        [Test]
        public void ARoadWhoseChainOffsetsCannotBeWrittenIsTakenBackAndKeepsItsFailure()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A road from tile 0, 0 into tile 1, 0; a piece built on at its start moves the chain offsets of both tiles.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 420, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var start = new OmsiSplineEnd(summary.Tiles[0], summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[0]), false);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2, EndX = 200, EndY = 100, EndHeight = 2, EndJoinHeadingDegrees = 90, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            Exception failed;
            // The piece itself writes tile 0, 0 and global.cfg; only the chain pass writes tile 1, 0, and cannot.
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map", false))
                failed = Assert.Catch(() => session.CreateRoad(summary, plan, @"Splines\road.sli", null, start));

            OmsiMapWorkspaceTests.AssertWriteFailure(failed);
            Assert.IsEmpty(raised, "The files were put back, so no failed roll-back is reported.");
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
            // The road's start, read again from the files, is free again.
            var freeStart = OmsiSplineEnd.FindFree(summary, 200, 100, 0.05);
            Assert.IsNotNull(freeStart);
            Assert.AreEqual(road.SplineIds[0], freeStart.Spline.Id);

            // Without the obstacle the very piece is built.
            var piece = session.CreateRoad(summary, plan, @"Splines\road.sli", null, freeStart);
            Assert.AreEqual(50.0, session.Read().Tiles.SelectMany(tile => tile.Splines).Single(spline => spline.Id == road.SplineIds[0]).ChainOffset.Value, 1e-3);
            Assert.IsTrue(piece.Files.Exists(file => file.RelativePath == "tile_1_0.map"), "The chain pass joins the piece's step.");
        }

        [Test]
        public void ARoadWhoseTerrainCannotBeFittedIsTakenBackAndKeepsItsFailure()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A cutting along the east edge of tile 0, 0, whose terrain fit reaches into tile 1, 0 beside it.
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 295, StartY = 100, StartHeight = 2, EndX = 295, EndY = 160, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            Exception failed;
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", false))
                failed = Assert.Catch(() => session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true));

            OmsiMapWorkspaceTests.AssertWriteFailure(failed);
            Assert.IsEmpty(raised, "The files were put back, so no failed roll-back is reported.");
            // The terrain of tile 0, 0 was fitted first and went back with the rest; the tiles and global.cfg are the original's again.
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
            CollectionAssert.IsEmpty(session.ModifiedFiles());
            // The splines are read again from the files, as after an undo.
            CollectionAssert.AreEqual(new[] { 10, 11 }, summary.Tiles[0].Splines.Select(spline => spline.Id).ToArray());
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void ARoadWhoseTerrainCannotBeFittedNorPutBackReportsTheFailedRollBackOnce()
        {
            var session = OpenProject();
            var summary = session.Read();
            // A copy of the terrain beside, saved by another way; with no road near it, fitting it again gives the original back,
            // which takes the copy away. Held open, the copy cannot go, neither when the road is built nor when it is taken back.
            session.Workspace.Save("tile_1_0.map.terrain", ChangedLastByte(session.Workspace.ReadAllBytes("tile_1_0.map.terrain")));
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 100, StartY = 180, StartHeight = 2, EndX = 100, EndY = 280, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            OmsiRollBackFailedException failed;
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", true))
                failed = Assert.Throws<OmsiRollBackFailedException>(() => session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true));

            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreSame(failed, raised[0]);
            var both = (AggregateException)failed.InnerException;
            Assert.AreEqual(2, both.InnerExceptions.Count);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[0]);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[1]);
            StringAssert.Contains("Putting the files back as they were failed as well", failed.Message);
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
        }

        [Test]
        public void AJunctionInsertionWhoseRollBackFailsReportsTheFailedRollBackOnce()
        {
            var installation = Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName;
            Directory.CreateDirectory(Path.Combine(installation, "Sceneryobjects", "Test"));
            File.WriteAllText(Path.Combine(installation, "Sceneryobjects", "Test", "tee.sco"),
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n7\r\n0\r\n\r\n" +
                "[splinehelper]\r\nSplines\\road.sli\r\n7\r\n0\r\n0\r\n90\r\n\r\n" +
                "[splinehelper]\r\nSplines\\road.sli\r\n-7\r\n0\r\n0\r\n-90\r\n");
            var session = OpenProject();
            var summary = session.Read();
            // A road near the border of tile 1, 0 with only the first cut piece aligned to terrain: the cut on the unaligned
            // piece succeeds first, then cutting the aligned piece fails to fit tile 1, 0's terrain and fails to roll back.
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 290, StartY = 180, StartHeight = 2, EndX = 290, EndY = 280, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null, alignTerrain: false);
            var alignedPiece = summary.Tiles[0].Splines.Single(candidate => candidate.Id == road.SplineIds[1]);
            session.SetTerrainAlignment(summary, new[] { new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(summary.Tiles[0], alignedPiece) }, true);
            var spline = summary.Tiles[0].Splines.Single(candidate => candidate.Id == road.SplineIds[1]);
            var plan = OmsiJunctionInsertion.Plan(summary, new OmsiJunctionCatalog(installation), @"Sceneryobjects\Test\tee.sco", summary.Tiles[0], spline, 25.0, 295, 230);
            Assert.IsNull(plan.Problem);
            // Alter the saved shaped terrain copy so refitting must write it again, and block that write; once the inner
            // roll-back fails, also block tile_0_0.map so the insertion's own roll-back of the earlier cut fails too.
            session.Workspace.Save("tile_1_0.map.terrain", ChangedLastByte(session.Workspace.ReadAllBytes("tile_1_0.map.terrain")));
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);
            IDisposable blockTile = null;
            session.RollBackFailed += _ =>
            {
                if (blockTile == null)
                    blockTile = OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_0_0.map", false);
            };

            OmsiRollBackFailedException failed;
            try
            {
                using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", false))
                    failed = Assert.Throws<OmsiRollBackFailedException>(() => session.InsertJunction(summary, plan));
            }
            finally
            {
                blockTile?.Dispose();
            }

            // Cutting the aligned piece fails to fit the terrain and to be taken back, which it reports; taking back the earlier
            // cut fails too, and the insertion that holds both does not report it again.
            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreNotSame(failed, raised[0], "The insertion's own roll-back failed as well.");
            Assert.IsTrue(HoldsException(failed, raised[0]), "The failure thrown holds the one reported.");
            StringAssert.Contains("Putting the files back as they were failed as well", failed.Message);
        }

        [Test]
        public void ATerrainStrokeWhoseGroundCannotBeFittedIsTakenBackAndKeepsItsFailure()
        {
            var session = OpenProject();
            var summary = session.Read();
            var stroke = session.BeginTerrainStroke(summary);
            // A bump in each tile, shaped by hand; the ground shown follows it in both.
            stroke.Shaped.Set(30, 30, 50f);
            stroke.Shaped.Set(90, 30, 50f);
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);

            Exception failed;
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", false))
                failed = Assert.Catch(() => session.EndTerrainStroke(summary, stroke));

            OmsiMapWorkspaceTests.AssertWriteFailure(failed);
            Assert.IsEmpty(raised, "The files were put back, so no failed roll-back is reported.");
            // The shaped ground and the ground of tile 0, 0 fitted first are gone again.
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
            CollectionAssert.IsEmpty(session.ModifiedFiles());
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        /// <summary>
        /// A brush stroke over tile 1, 0 that draws its ground while it goes on; a bump shaped by hand beside it makes the fit write the
        /// tile's ground once more when the stroke ends.
        /// </summary>
        /// <param name="water">Digs with the Water brush instead, so the tile gets water when the stroke is kept, as the shell starts it.</param>
        private static OmsiTerrainStroke DragOverTileBeside(OmsiMapSession session, OmsiMapSummary summary, bool water = false)
        {
            var stroke = session.BeginTerrainStroke(summary);
            stroke.WaterLevel = (stroke.HeightAt(450, 150) ?? 0.0) - 0.3;
            var shownBefore = session.Workspace.ReadAllBytes("tile_1_0.map.terrain");
            var touched = session.ApplyTerrainBrush(summary, stroke, water ? OmsiTerrainBrushMode.Water : OmsiTerrainBrushMode.Raise, 450, 150, 20, 0.5, 1.0);
            if (water)
                CollectionAssert.AreEqual(new[] { "tile_1_0.map" }, stroke.WaterTiles.Select(tile => tile.FileName).ToArray(), "The tile gets water with the stroke.");
            CollectionAssert.AreEqual(new[] { "tile_1_0.map" }, touched.Select(tile => tile.FileName).ToArray());
            CollectionAssert.AreNotEqual(shownBefore, session.Workspace.ReadAllBytes("tile_1_0.map.terrain"), "The drag draws the ground at once.");
            CollectionAssert.AreEqual(new[] { "tile_1_0.map" }, stroke.WrittenTiles.Select(tile => tile.FileName).ToArray());
            stroke.Shaped.Set(90, 10, 50f);
            return stroke;
        }

        [Test]
        public void ADraggedTerrainStrokeWhoseGroundCannotBeFittedPutsBackTheGroundItDrewAndItsWater()
        {
            var session = OpenProject();
            var summary = session.Read();
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var heights = summary.Tiles.Select(tile => tile.TerrainMinHeight + " " + tile.TerrainMaxHeight).ToArray();
            var water = summary.Tiles.Select(tile => tile.Water).ToArray();
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);
            var stroke = DragOverTileBeside(session, summary, true);

            Exception failed;
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", false))
                failed = Assert.Catch(() => session.EndTerrainStroke(summary, stroke));

            OmsiMapWorkspaceTests.AssertWriteFailure(failed);
            Assert.IsEmpty(raised, "The files were put back, so no failed roll-back is reported.");
            // The ground the drag drew, the shaped ground, the water and the ground fitted are as before the stroke: no stroke is kept that no step holds.
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
            CollectionAssert.IsEmpty(session.ModifiedFiles());
            CollectionAssert.AreEqual(heights, summary.Tiles.Select(tile => tile.TerrainMinHeight + " " + tile.TerrainMaxHeight).ToArray());
            CollectionAssert.AreEqual(water, summary.Tiles.Select(tile => tile.Water).ToArray());
            OmsiMapWorkspaceTests.AssertSummaryMatchesFiles(session, summary);
        }

        [Test]
        public void ADraggedTerrainStrokeWhoseGroundCanNeitherBeFittedNorPutBackReportsTheFailedRollBackOnce()
        {
            var session = OpenProject();
            var summary = session.Read();
            var originalFolder = OmsiMapWorkspaceTests.FolderFiles(mapFolder);
            var raised = OmsiMapWorkspaceTests.WatchRollBackFailures(session);
            var stroke = DragOverTileBeside(session, summary);

            OmsiRollBackFailedException failed;
            // Held open, the ground the drag drew can neither be fitted nor go back to the original's.
            using (OmsiMapWorkspaceTests.BlockWrites(session.Workspace, "tile_1_0.map.terrain", true))
                failed = Assert.Throws<OmsiRollBackFailedException>(() => session.EndTerrainStroke(summary, stroke));

            Assert.AreEqual(1, raised.Count, "The failed roll-back is reported once.");
            Assert.AreSame(failed, raised[0]);
            var both = (AggregateException)failed.InnerException;
            Assert.AreEqual(2, both.InnerExceptions.Count);
            OmsiMapWorkspaceTests.AssertWriteFailure(both.InnerExceptions[0]);
            StringAssert.Contains("Putting the files back as they were failed as well", failed.Message);
            OmsiMapWorkspaceTests.AssertSameFiles(originalFolder, OmsiMapWorkspaceTests.FolderFiles(mapFolder));
        }

        [Test]
        public void UndoingAStepAlreadyUndoneOrRedoingOneAlreadyDoneIsRefused()
        {
            var session = OpenProject();
            var summary = session.Read();
            var placed = session.PlaceObject(summary, summary.Tiles[0], @"Sceneryobjects\tree.sco", 20, 20, 0, 0);
            var road = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 280, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null), @"Splines\road.sli", null, null);
            var stroke = session.BeginTerrainStroke(summary);
            stroke.Shaped.Set(30, 30, 50f);
            var terrain = session.EndTerrainStroke(summary, stroke);
            var tile = session.AddTile(summary, 2, 0);
            var revert = session.RevertTile(summary, "tile_0_0.map");
            var first = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var rowPlan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), summary.Tiles[0], first,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 6, Interval = 20 });
            Assert.IsNull(rowPlan.Problem);
            var row = session.AddAttachmentRow(summary, rowPlan);
            Assert.IsNotNull(terrain);
            Assert.IsNotNull(revert);

            // Each is in effect: redoing it is refused, without writing.
            var files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, row));
            Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, revert));
            Assert.Throws<OmsiStepRefusedException>(() => session.ApplyTileChange(tile, false));
            Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, terrain));
            Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, road));
            Assert.Throws<OmsiStepRefusedException>(() => session.Redo(summary, placed));
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));

            // Undone, the last first: undoing it again is refused, without writing.
            session.Undo(summary, row);
            session.Undo(summary, revert);
            session.ApplyTileChange(tile, true);
            session.Undo(summary, terrain);
            session.Undo(summary, road);
            session.Undo(summary, placed);
            files = OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace);
            Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, row));
            Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, revert));
            Assert.Throws<OmsiStepRefusedException>(() => session.ApplyTileChange(tile, true));
            Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, terrain));
            Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, road));
            Assert.Throws<OmsiStepRefusedException>(() => session.Undo(summary, placed));
            OmsiMapWorkspaceTests.AssertSameFiles(files, OmsiMapWorkspaceTests.WorkspaceFiles(session.Workspace));
        }

        private sealed class CountingSource : IOmsiFileSource
        {
            private readonly IOmsiFileSource inner;
            public readonly List<string> ReadPaths = new List<string>();

            public CountingSource(IOmsiFileSource inner)
            {
                this.inner = inner;
            }

            public string RootPath => inner.RootPath;
            public bool FileExists(string relativePath) => inner.FileExists(relativePath);
            public IReadOnlyList<string> EnumerateFiles(string relativeFolder, string searchPattern, bool recursive) =>
                inner.EnumerateFiles(relativeFolder, searchPattern, recursive);

            public byte[] ReadAllBytes(string relativePath)
            {
                ReadPaths.Add(relativePath);
                return inner.ReadAllBytes(relativePath);
            }
        }

        [Test]
        public void IdAllocatorFromSummaryMatchesForMapWithoutRereadingBaseTiles()
        {
            var chronoFolder = Path.Combine(mapFolder, "Chrono", "V1");
            Directory.CreateDirectory(chronoFolder);
            WriteUtf16(Path.Combine("Chrono", "V1", "tile_0_0.map"), "[version]", "14", "",
                "[object]", "0", @"Sceneryobjects\stop.sco", "150", "10", "10", "0", "0", "0", "0", "0", "");

            var source = new OmsiFolderSource(mapFolder);
            var summary = OmsiMapReader.Read(source, "global.cfg");
            var fromMap = OmsiIdAllocator.ForMap(source, "global.cfg");
            var counting = new CountingSource(source);
            var fromSummary = OmsiIdAllocator.FromSummary(summary, counting, "global.cfg");

            Assert.AreEqual(fromMap.NextIdCode, fromSummary.NextIdCode);
            Assert.AreEqual(fromMap.HighestUsedId, fromSummary.HighestUsedId);
            Assert.AreEqual(fromMap.NextFreeId, fromSummary.NextFreeId);
            Assert.AreEqual(fromMap.UsedIdCount, fromSummary.UsedIdCount);
            Assert.AreEqual(151, fromSummary.NextFreeId);
            CollectionAssert.AreEqual(new[] { Path.Combine("Chrono", "V1", "tile_0_0.map") }, counting.ReadPaths);
        }

        [Test]
        public void IdAllocatorFromSummaryRespectsHighestBaseTileIdWhenChronoDeletesHighestBaseElement()
        {
            // Stale NextIDCode (10) below base spline 200; Chrono variant deletes spline 200 from the overlaid tiles.
            WriteUtf16("global.cfg", "[NextIDCode]", "10", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            WriteUtf16("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", @"Splines\road.sli", "200", "0", "0", "100", "2", "100", "0", "50", "0", "0", "0", "0", "0", "0", "0", "0", "");
            var chronoFolder = Path.Combine(mapFolder, "Chrono", "V1");
            Directory.CreateDirectory(chronoFolder);
            WriteUtf16(Path.Combine("Chrono", "V1", "Chrono.cfg"), "[startdate]", "19920401", "", "[enddate]", "19920414", "");
            WriteUtf16(Path.Combine("Chrono", "V1", "tile_0_0.map"), "[version]", "14", "",
                "[selspline]", "200", "", "[delete]", "");

            var source = new OmsiFolderSource(mapFolder);
            var baseSummary = OmsiMapReader.Read(source, "global.cfg");
            var overlay = OmsiChrono.Overlay(baseSummary, source, OmsiChrono.ReadVariants(source), out _);
            CollectionAssert.IsEmpty(overlay.Tiles[0].Splines);
            Assert.AreEqual(200, overlay.HighestBaseTileId);

            var fromSummary = OmsiIdAllocator.FromSummary(overlay, source, "global.cfg");
            Assert.AreEqual(200, fromSummary.HighestUsedId);
            Assert.AreEqual(201, fromSummary.NextFreeId);
        }

        [Test]
        public void WarmUpIdBoundaryWithSummarySnapshotsBeforeMainThreadMutations()
        {
            var session = OpenProject();
            var summary = session.Read();
            var originalSpline = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);

            session.WarmUpIdBoundary(summary);
            // Immediately mutate summary on the main thread (NextIdCode, HighestBaseTileId, tile.Objects, tile.Splines)
            // before querying FirstNewId via IsBuiltHere / ShapesTerrain.
            var placed = session.PlaceObject(summary, summary.Tiles[0], @"Sceneryobjects\stop.sco", 15, 15, 0, 0);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 280, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var created = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);
            var firstBuiltSpline = summary.Tiles[0].Splines.Single(spline => spline.Id == created.SplineIds[0]);

            Assert.AreEqual(100, placed.Record.Id);
            Assert.AreEqual(101, created.SplineIds[0]);
            Assert.IsFalse(session.IsBuiltHere(originalSpline), "original spline should remain below FirstNewId");
            Assert.IsTrue(session.ShapesTerrain(firstBuiltSpline), "first spline built after WarmUpIdBoundary should shape terrain");
        }

        [Test]
        public void WarmUpIdBoundaryWithSummaryIncludesChronoAndModifiedBaseTilesOnReopen()
        {
            var chronoFolder = Path.Combine(mapFolder, "Chrono", "V1");
            Directory.CreateDirectory(chronoFolder);
            WriteUtf16(Path.Combine("Chrono", "V1", "tile_0_0.map"), "[version]", "14", "",
                "[object]", "0", @"Sceneryobjects\stop.sco", "150", "10", "10", "0", "0", "0", "0", "0", "");

            var session = OpenProject();
            var summary = session.Read();
            session.WarmUpIdBoundary(summary);

            var originalSpline = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            Assert.IsFalse(session.IsBuiltHere(originalSpline));

            var readsBefore = session.Workspace.ReadCount;
            var placed = session.PlaceObject(summary, summary.Tiles[0], @"Sceneryobjects\stop.sco", 15, 15, 0, 0);
            var placeReads = session.Workspace.ReadCount - readsBefore;
            Assert.AreEqual(5, placeReads,
                "PlaceObject should read only the target tile, global.cfg and the Chrono tile without re-reading unmodified base tiles (got " + placeReads + ").");
            Assert.AreEqual(151, placed.Record.Id);

            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 200, StartY = 100, StartHeight = 2, EndX = 280, EndY = 100, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual
            }, null);
            var created = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, true);
            var builtId = created.SplineIds[0];
            var builtSpline = summary.Tiles[0].Splines.Single(spline => spline.Id == builtId);
            Assert.AreEqual(152, builtId);
            Assert.IsTrue(session.ShapesTerrain(builtSpline), "built spline should shape terrain");

            // Reopening the project after global.cfg and tile_0_0.map were modified in the workspace keeps the original ID boundary.
            var reopened = OpenProject();
            var reopenedSummary = reopened.Read();
            reopened.WarmUpIdBoundary(reopenedSummary);
            var reopenedOriginal = reopenedSummary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var reopenedBuilt = reopenedSummary.Tiles[0].Splines.Single(spline => spline.Id == builtId);
            Assert.IsFalse(reopened.IsBuiltHere(reopenedOriginal), "original spline should not be built here");
            Assert.IsTrue(reopened.ShapesTerrain(reopenedBuilt), "reopened built spline should shape terrain");
        }

        [Test]
        public void WarmUpReferenceIndexCachesIndexUntilWorkspaceWritesAdvance()
        {
            // Read-only sessions have no workspace; WarmUpReferenceIndex is a safe no-op.
            var readOnlySession = OmsiMapSession.OpenReadOnly(Path.Combine(mapFolder, "global.cfg"));
            readOnlySession.WarmUpReferenceIndex();

            var session = OpenProject();
            var summary = session.Read();
            session.WarmUpReferenceIndex();
            var first = session.GetReferenceIndex();
            var second = session.GetReferenceIndex();
            Assert.AreSame(first, second);
            Assert.AreSame(first, session.BuildReferenceIndex());

            var spline10 = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var deleted = session.DeleteSpline(summary, summary.Tiles[0], spline10, first);
            Assert.IsTrue(deleted.Succeeded);

            var afterWrite = session.GetReferenceIndex();
            Assert.AreNotSame(first, afterWrite);
            Assert.AreSame(afterWrite, session.GetReferenceIndex());
        }

        [Test]
        public void BatchDeleteSplinesWithSharedReferenceIndexOpensNeighboursAndAvoidsReferenceRebuilds()
        {
            var session = OpenProject();
            var summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 151, 2.0);
            var start = end.Position(summary.TileSizeMeters);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = start.X, StartY = start.Y, StartHeadingDegrees = end.OutwardHeadingDegrees, StartHeight = end.Height,
                EndX = start.X, EndY = start.Y + 60, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 25
            }, null);
            var road = session.CreateRoad(summary, plan, @"Splines\road.sli", end, null);
            Assert.AreEqual(3, road.SplineIds.Count);

            session.WarmUpReferenceIndex();
            var references = session.GetReferenceIndex();

            foreach (var id in new[] { road.SplineIds[0], road.SplineIds[1] })
            {
                var tile = summary.Tiles.Single(candidate => candidate.Splines.Exists(spline => spline.Id == id));
                var record = tile.Splines.Single(spline => spline.Id == id);
                var result = session.DeleteSpline(summary, tile, record, references);
                Assert.IsTrue(result.Succeeded, "Expected spline " + id + " to delete cleanly.");
            }

            var spline10 = summary.Tiles[0].Splines.Single(spline => spline.Id == 10);
            var remaining = summary.Tiles[0].Splines.Single(spline => spline.Id == road.SplineIds[2]);
            Assert.AreEqual(0, spline10.NextId);
            Assert.AreEqual(0, remaining.PreviousId);
            Assert.IsFalse(summary.Tiles[0].Splines.Exists(spline => spline.Id == road.SplineIds[0] || spline.Id == road.SplineIds[1]));

            var refreshed = session.GetReferenceIndex();
            Assert.AreNotSame(references, refreshed);
            CollectionAssert.IsEmpty(refreshed.To(road.SplineIds[0]));
            CollectionAssert.IsEmpty(refreshed.To(road.SplineIds[1]));
        }

        [Test]
        public void CreateRoadWithoutAlignTerrainSkipsTerrainReshapeOnCreateUndoRedo()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 20, StartY = 20, EndX = 80, EndY = 20,
                StartHeight = 2, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 25
            }, null);
            var change = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, alignTerrain: false);

            Assert.IsFalse(change.AffectsTerrain);
            CollectionAssert.IsEmpty(change.TerrainTiles);

            session.Undo(summary, change);
            CollectionAssert.IsEmpty(change.TerrainTiles);

            session.Redo(summary, change);
            CollectionAssert.IsEmpty(change.TerrainTiles);

            var alignedPlan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 20, StartY = 50, EndX = 80, EndY = 50,
                StartHeight = 5, EndHeight = 5, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 25
            }, null);
            var aligned = session.CreateRoad(summary, alignedPlan, @"Splines\road.sli", null, null, alignTerrain: true);
            Assert.IsTrue(aligned.AffectsTerrain);
            CollectionAssert.IsNotEmpty(aligned.TerrainTiles);

            session.Undo(summary, aligned);
            CollectionAssert.IsNotEmpty(aligned.TerrainTiles);

            session.Redo(summary, aligned);
            CollectionAssert.IsNotEmpty(aligned.TerrainTiles);
        }

        [Test]
        public void IncrementalKeepChainsUpdatesChainOffsetsAndRowStartDistancesOnCreateSplitDelete()
        {
            var session = OpenProject();
            var summary = session.Read();

            // Build a 3-piece road continuing from spline 10 (length 50, north from 100,100 to 100,150).
            var endOf10 = OmsiSplineEnd.FindFree(summary, 100, 150, 2.0);
            var start = endOf10.Position(summary.TileSizeMeters);
            var extendPlan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = start.X, StartY = start.Y, StartHeadingDegrees = endOf10.OutwardHeadingDegrees, StartHeight = endOf10.Height,
                EndX = start.X, EndY = start.Y + 60, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 20
            }, null);
            var created = session.CreateRoad(summary, extendPlan, @"Splines\road.sli", endOf10, null, alignTerrain: false);
            Assert.AreEqual(3, created.SplineIds.Count);
            CollectionAssert.IsEmpty(OmsiMapSession.StaleChainOffsets(summary));

            var tile = summary.Tiles[0];
            var piece0 = tile.Splines.Single(s => s.Id == created.SplineIds[0]);
            var piece1 = tile.Splines.Single(s => s.Id == created.SplineIds[1]);
            var piece2 = tile.Splines.Single(s => s.Id == created.SplineIds[2]);
            Assert.AreEqual(50.0, piece0.ChainOffset.Value, 1e-3);
            Assert.AreEqual(70.0, piece1.ChainOffset.Value, 1e-3);
            Assert.AreEqual(90.0, piece2.ChainOffset.Value, 1e-3);

            // Attach a row on piece2 (at ChainOffset 90) so we can verify row start distances shift on middle-chain deletion.
            var rowPlan = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), tile, piece2,
                new OmsiAttachmentRowRequest { AssetPath = "lamp.sco", Interval = 10.0 }, 95.0, 105.0);
            Assert.IsNull(rowPlan.Problem);
            var attached = session.AddAttachmentRow(summary, rowPlan);
            Assert.AreEqual(1, attached.Added.Count);
            var rowId = attached.Added[0].Value.Id;
            var rowBefore = tile.SplineAttachments.Single(r => r.Id == rowId);
            Assert.AreEqual(95.0, rowBefore.StartDistance, 1e-3);

            // Split piece0 (length 20) at 8 m: total chain length before piece1 & piece2 stays 70 & 90, new piece starts at 58.
            var split = session.SplitSpline(summary, tile, tile.Splines.Single(s => s.Id == created.SplineIds[0]), 8.0);
            Assert.IsTrue(split.Succeeded);
            Assert.IsFalse(split.Change.AffectsTerrain);
            CollectionAssert.IsEmpty(OmsiMapSession.StaleChainOffsets(summary));
            var splitNew = tile.Splines.Single(s => s.Id == split.Change.SplineIds[1]);
            Assert.AreEqual(58.0, splitNew.ChainOffset.Value, 1e-3);
            Assert.AreEqual(70.0, tile.Splines.Single(s => s.Id == created.SplineIds[1]).ChainOffset.Value, 1e-3);
            Assert.AreEqual(90.0, tile.Splines.Single(s => s.Id == created.SplineIds[2]).ChainOffset.Value, 1e-3);

            // Delete piece1 in the middle of the chain: piece2 now starts a new chain at 0, and its row shifts by -90 to 5.0!
            var deleted = session.DeleteSpline(summary, tile, tile.Splines.Single(s => s.Id == created.SplineIds[1]));
            Assert.IsTrue(deleted.Succeeded);
            Assert.IsFalse(deleted.Change.AffectsTerrain);
            CollectionAssert.IsEmpty(OmsiMapSession.StaleChainOffsets(summary));
            var piece2After = tile.Splines.Single(s => s.Id == created.SplineIds[2]);
            Assert.AreEqual(0.0, piece2After.ChainOffset.Value, 1e-3);
            var rowAfter = tile.SplineAttachments.Single(r => r.Id == rowId);
            Assert.AreEqual(5.0, rowAfter.StartDistance, 1e-3);
        }

        [Test]
        public void UpdateSplinesAndSetTerrainAlignmentTrackAffectsTerrain()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 20, StartY = 20, EndX = 60, EndY = 20,
                StartHeight = 2, EndHeight = 2, HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 40
            }, null);
            var created = session.CreateRoad(summary, plan, @"Splines\road.sli", null, null, alignTerrain: false);
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(s => s.Id == created.SplineIds[0]);

            var movedNoAlign = session.UpdateSplines(summary, new[]
            {
                new OmsiSplineGeometry
                {
                    Tile = tile, Spline = spline, LocalX = spline.LocalX, LocalY = spline.LocalY,
                    Height = 3.0, HeadingDegrees = spline.HeadingDegrees, LengthMeters = spline.LengthMeters,
                    RadiusMeters = spline.RadiusMeters, GradientStartPercent = 0, GradientEndPercent = 0
                }
            });
            Assert.IsFalse(movedNoAlign.AffectsTerrain);
            CollectionAssert.IsEmpty(movedNoAlign.TerrainTiles);

            var aligned = session.SetTerrainAlignment(summary, new[] { new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(tile, tile.Splines.Single(s => s.Id == created.SplineIds[0])) }, true);
            Assert.IsTrue(aligned.AffectsTerrain);
            CollectionAssert.IsNotEmpty(aligned.TerrainTiles);

            var alignedSpline = tile.Splines.Single(s => s.Id == created.SplineIds[0]);
            var movedAligned = session.UpdateSplines(summary, new[]
            {
                new OmsiSplineGeometry
                {
                    Tile = tile, Spline = alignedSpline, LocalX = alignedSpline.LocalX, LocalY = alignedSpline.LocalY,
                    Height = 5.0, HeadingDegrees = alignedSpline.HeadingDegrees, LengthMeters = alignedSpline.LengthMeters,
                    RadiusMeters = alignedSpline.RadiusMeters, GradientStartPercent = 0, GradientEndPercent = 0
                }
            });
            Assert.IsTrue(movedAligned.AffectsTerrain);
            CollectionAssert.IsNotEmpty(movedAligned.TerrainTiles);
        }

        /// <summary>True when <paramref name="inner"/> is the exception or among its inner exceptions, however deep.</summary>
        private static bool HoldsException(Exception exception, Exception inner)
        {
            if (exception == null)
                return false;
            if (ReferenceEquals(exception, inner))
                return true;
            if (exception is AggregateException aggregate)
                return aggregate.InnerExceptions.Any(candidate => HoldsException(candidate, inner));
            return HoldsException(exception.InnerException, inner);
        }

        /// <summary>Two copies of an object of absolute height to put down in tile 0, 0, so the ground under each is read before it is placed.</summary>
        private static List<OmsiPasteTarget> TwoPasteTargets()
        {
            var item = new OmsiPasteItem { AssetPath = @"Sceneryobjects\stop.sco", WorldX = 20, WorldY = 20, Height = 0, SourceGround = 0 };
            return new List<OmsiPasteTarget>
            {
                new OmsiPasteTarget { Item = item, WorldX = 20, WorldY = 20 },
                new OmsiPasteTarget { Item = item, WorldX = 40, WorldY = 20 }
            };
        }

        /// <summary>A road built from the end of spline 10 east across the tile border, with the step that built it: it writes both tiles and global.cfg.</summary>
        private OmsiSplineChange RoadAcrossTwoTiles(OmsiMapSession session, out OmsiMapSummary summary)
        {
            summary = session.Read();
            var end = OmsiSplineEnd.FindFree(summary, 100, 151, 2.0);
            var start = end.Position(summary.TileSizeMeters);
            var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = start.X, StartY = start.Y, StartHeadingDegrees = end.OutwardHeadingDegrees, StartHeight = end.Height, EndX = 340, EndY = 150,
                HeightMode = OmsiRoadHeightMode.Manual, EndHeight = 2
            }, new OmsiTerrainSampler(summary, session.Source));
            var road = session.CreateRoad(summary, plan, @"Splines\road.sli", end, null);
            CollectionAssert.AreEquivalent(new[] { "tile_0_0.map", "tile_1_0.map", "global.cfg" }, road.Files.Select(file => file.RelativePath).ToArray());
            return road;
        }

        private OmsiMapSession OpenProject()
        {
            var project = Path.Combine(Directory.GetParent(Directory.GetParent(mapFolder).FullName).FullName, "Projects", "Roads.omproj");
            return OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), project);
        }

        private void WriteUtf16(string relative, params string[] lines)
        {
            var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n")).ToArray();
            File.WriteAllBytes(Path.Combine(mapFolder, relative), bytes);
        }

        private void WriteTerrain(string relative, int tileX)
        {
            var bytes = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, bytes, 0, 4);
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                {
                    var worldX = tileX * 300.0 + column * 5.0;
                    Buffer.BlockCopy(BitConverter.GetBytes((float)(0.05 * worldX)), 0, bytes, 4 + (row * OmsiTerrain.Resolution + column) * 4, 4);
                }
            File.WriteAllBytes(Path.Combine(mapFolder, relative), bytes);
        }
    }
}
