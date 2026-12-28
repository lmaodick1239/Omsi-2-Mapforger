using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiJunctionTests
    {
        private const string Junction = @"Sceneryobjects\Test\junction.sco";

        private string installation;

        [SetUp]
        public void CreateInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-junctions-" + Guid.NewGuid().ToString("N"));
            var folder = Path.Combine(installation, "Sceneryobjects", "Test");
            Directory.CreateDirectory(folder);
            // Two points: 10 m ahead facing ahead, and 10 m to the left, 0.5 m up, facing left.
            File.WriteAllBytes(Path.Combine(folder, "junction.sco"), Encoding.ASCII.GetBytes(
                "[splinehelper]\r\nSplines\\road.sli\r\n0\r\n0\r\n10\r\n0\r\n\r\n" +
                "[splinehelper]\r\nSplines\\other.sli\r\n-10\r\n0.5\r\n0\r\n-90\r\n"));
        }

        [TearDown]
        public void RemoveInstallation()
        {
            if (Directory.Exists(installation))
                Directory.Delete(installation, true);
        }

        [Test]
        public void PortsTurnWithTheObjectAndCarryItsHeight()
        {
            var catalog = new OmsiJunctionCatalog(installation);
            var tile = new OmsiTileSummary();
            // Facing east: ahead is east, left is north.
            var item = new OmsiObjectRecord { AssetPath = Junction, Id = 5, LocalX = 100, LocalY = 100, Height = 2, HeadingDegrees = 90 };

            var ports = catalog.Ports(tile, item, 300);

            Assert.AreEqual(2, ports.Count);
            Assert.AreEqual(110.0, ports[0].Position.X, 1e-9);
            Assert.AreEqual(100.0, ports[0].Position.Y, 1e-9);
            Assert.AreEqual(2.0, ports[0].Height, 1e-9);
            Assert.AreEqual(90.0, ports[0].OutwardHeadingDegrees, 1e-9);
            Assert.AreEqual(100.0, ports[1].Position.X, 1e-9);
            Assert.AreEqual(110.0, ports[1].Position.Y, 1e-9);
            Assert.AreEqual(2.5, ports[1].Height, 1e-9);
            Assert.AreEqual(0.0, ports[1].OutwardHeadingDegrees, 1e-9);
            Assert.AreEqual(@"Splines\other.sli", ports[1].ProfilePath);

            // A positive pitch lowers the front: the point 10 m ahead sinks by 10 m × sin 10°.
            item.PitchDegrees = 10;
            Assert.AreEqual(2.0 - 10.0 * Math.Sin(10.0 * Math.PI / 180.0), catalog.Ports(tile, item, 300)[0].Height, 1e-9);

            // An object without the file stays known as unresolved and has no points.
            var missing = new OmsiObjectRecord { AssetPath = @"Sceneryobjects\Test\missing.sco" };
            CollectionAssert.IsEmpty(catalog.Ports(tile, missing, 300));
            StringAssert.Contains("not found", catalog.Problem(missing.AssetPath));
            Assert.IsNull(catalog.Problem(Junction));
        }

        [Test]
        public void ASplineEndOnAConnectionPointKeepsNoEndFaceButAnOpenEndDoes()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(
                "[texture]\r\nroad.bmp\r\n[profile]\r\n0\r\n[profilepnt]\r\n-2\r\n0\r\n0\r\n1\r\n[profilepnt]\r\n2\r\n0\r\n1\r\n1\r\n"), @"Splines\road.sli");
            var tile = new OmsiTileSummary { IsAvailable = true };
            var item = new OmsiObjectRecord { AssetPath = Junction, Id = 5, LocalX = 100, LocalY = 100, Height = 2, HeadingDegrees = 90 };
            // Leaves the first point (110, 100) eastwards; its start joins the object (ID 0), its end at 130 is open.
            var spline = new OmsiSplineRecord { AssetPath = @"Splines\road.sli", Id = 20, LocalX = 110, LocalY = 100, Height = 2, EndHeight = 2, HeadingDegrees = 90, LengthMeters = 20 };
            tile.Objects.Add(item);
            tile.Splines.Add(spline);
            var placements = new[]
            {
                new OmsiHolePlacement { AssetPath = item.AssetPath, LocalX = 100, LocalY = 100, HeadingDegrees = 90 }
            };
            var tiles = new[] { new System.Collections.Generic.KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, tile.Splines.ToArray()) };

            var points = OmsiConnectionPoints.Build(placements, tiles, new OmsiJunctionCatalog(installation), 300);

            Assert.IsNotNull(points);
            Assert.IsTrue(points.Covers(0, 0, 110.0, 100.0));
            Assert.IsTrue(points.Covers(0, 0, 110.04, 100.0));
            Assert.IsFalse(points.Covers(0, 0, 130.0, 100.0));
            Assert.IsFalse(points.Covers(0, 0, 110.2, 100.0));

            var start = !points.Covers(0, 0, 110.0, 100.0);
            var end = !points.Covers(0, 0, 130.0, 100.0);
            var meshes = OmsiSplineSurface.Build(spline, profile, true, start, end);
            var heights = meshes.SelectMany(mesh => Enumerable.Range(0, mesh.VertexCount).Select(vertex => (East: mesh.Positions[vertex * 3], Height: mesh.Positions[vertex * 3 + 1])))
                .ToList();
            // Surface at 2 m; an end face reaches 0.5 m below it.
            Assert.IsFalse(heights.Any(vertex => vertex.East < 111.0 && vertex.Height < 2.0 - 1e-9), "No face at the start on the connection point.");
            Assert.IsTrue(heights.Any(vertex => vertex.East > 129.0 && Math.Abs(vertex.Height - 1.5) < 1e-9), "The open end keeps its face.");

            // Without the object nearby there are no points at all.
            Assert.IsNull(OmsiConnectionPoints.Build(Array.Empty<OmsiHolePlacement>(), tiles, new OmsiJunctionCatalog(installation), 300));
        }

        [TestCase(300.0)]
        [TestCase(371.9)]
        public void ASplineEndInTheNextTileLiesOnAConnectionPointOfAnObjectInTheTileBefore(double tileSize)
        {
            // The object stands 10 m before the east edge of tile (0, 0), facing east: its first point lies on the edge, at (0, 100) of tile (1, 0).
            var placements = new[]
            {
                new OmsiHolePlacement { AssetPath = Junction, TileX = 0, TileY = 0, LocalX = tileSize - 10.0, LocalY = 100, HeadingDegrees = 90 }
            };
            var tile = new OmsiTileSummary { X = 1, Y = 0, IsAvailable = true };
            var near = new OmsiSplineRecord { AssetPath = @"Splines\road.sli", Id = 20, LocalX = 0, LocalY = 100, Height = 2, EndHeight = 2, HeadingDegrees = 90, LengthMeters = 20 };
            var tiles = new[] { new System.Collections.Generic.KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, new[] { near }) };

            var points = OmsiConnectionPoints.Build(placements, tiles, new OmsiJunctionCatalog(installation), tileSize);

            Assert.IsNotNull(points);
            Assert.IsTrue(points.Covers(1, 0, 0.0, 100.0), "the start in tile (1, 0) lies on the point of the object in tile (0, 0)");
            Assert.IsTrue(points.Covers(0, 0, tileSize, 100.0), "the same place seen from tile (0, 0)");
            Assert.IsFalse(points.Covers(1, 0, 20.0, 100.0), "the far end is open");
            Assert.IsFalse(points.Covers(1, 0, 0.2, 100.0));

            // A spline whose open ends are all far from the object finds no points.
            var far = new OmsiSplineRecord { AssetPath = @"Splines\road.sli", Id = 21, LocalX = 250, LocalY = 100, Height = 2, EndHeight = 2, HeadingDegrees = 90, LengthMeters = 20 };
            var farTiles = new[] { new System.Collections.Generic.KeyValuePair<OmsiTileSummary, OmsiSplineRecord[]>(tile, new[] { far }) };
            var farPoints = OmsiConnectionPoints.Build(placements, farTiles, new OmsiJunctionCatalog(installation), tileSize);
            Assert.IsTrue(farPoints == null || !farPoints.Covers(1, 0, 250.0, 100.0));
        }

        [Test]
        public void ChecksTellConnectedPointsFromOnesToReviewInvalidAndUnconnected()
        {
            var catalog = new OmsiJunctionCatalog(installation);
            var summary = new OmsiMapSummary();
            var tile = new OmsiTileSummary { IsAvailable = true };
            summary.Tiles.Add(tile);
            var item = new OmsiObjectRecord { AssetPath = Junction, Id = 5, LocalX = 100, LocalY = 100, Height = 2, HeadingDegrees = 90 };
            tile.Objects.Add(item);
            // Leaving the first point eastwards at its height: connected, with the profile the object names.
            tile.Splines.Add(new OmsiSplineRecord
            {
                AssetPath = @"Splines\road.sli", Id = 20, LocalX = 110, LocalY = 100, Height = 2, EndHeight = 2, HeadingDegrees = 90, LengthMeters = 20
            });
            // Arriving from the north 0.3 m short of the second point.
            var arriving = new OmsiSplineRecord
            {
                AssetPath = @"Splines\road.sli", Id = 21, LocalX = 100, LocalY = 130, Height = 2.5, EndHeight = 2.5, HeadingDegrees = 180, LengthMeters = 19.7
            };
            tile.Splines.Add(arriving);

            var checks = OmsiJunctionCatalog.Check(summary, catalog.Ports(tile, item, 300));

            Assert.AreEqual(OmsiJunctionPortState.Connected, checks[0].State, checks[0].Message);
            Assert.AreEqual(20, checks[0].End.Spline.Id);
            Assert.IsFalse(checks[0].End.AtEnd);
            Assert.AreEqual(OmsiJunctionPortState.NeedsReview, checks[1].State, checks[1].Message);
            StringAssert.Contains("0.30 m", checks[1].Message);

            // The free point can be snapped to; the connected one cannot.
            var ports = catalog.AllPorts(summary);
            Assert.AreSame(item, OmsiJunctionCatalog.FindFree(summary, ports, 100.5, 110, 1.0)?.Object);
            Assert.AreEqual(1, OmsiJunctionCatalog.FindFree(summary, ports, 100.5, 110, 1.0).Index);
            Assert.IsNull(OmsiJunctionCatalog.FindFree(summary, ports, 110.5, 100, 1.0));

            // Reaching the second point exactly but heading into the object is invalid; turned 5° and 0.2 m low it needs review.
            arriving.LengthMeters = 20;
            arriving.LocalY = 90;
            arriving.HeadingDegrees = 0;
            Assert.AreEqual(OmsiJunctionPortState.Invalid, OmsiJunctionCatalog.Check(summary, ports)[1].State);
            // Arriving with heading 185 from 20 m back along it.
            arriving.HeadingDegrees = 185;
            arriving.LocalX = 100 + 20 * Math.Sin(5.0 * Math.PI / 180.0);
            arriving.LocalY = 110 + 20 * Math.Cos(5.0 * Math.PI / 180.0);
            arriving.Height = 2.3;
            arriving.EndHeight = 2.3;
            var turned = OmsiJunctionCatalog.Check(summary, ports)[1];
            Assert.AreEqual(OmsiJunctionPortState.NeedsReview, turned.State, turned.Message);
            Assert.AreEqual(5.0, turned.HeadingOffsetDegrees, 1e-6);
            Assert.AreEqual(-0.2, turned.HeightOffsetMeters, 1e-9);
            StringAssert.Contains("profile road.sli instead of other.sli", turned.Message);

            // Without splines nearby both points are unconnected.
            tile.Splines.Clear();
            Assert.IsTrue(OmsiJunctionCatalog.Check(summary, ports).All(check => check.State == OmsiJunctionPortState.Unconnected));

            // A second junction turned round, its first point on the first one's: they meet face to face and connect without a spline.
            var facing = new OmsiObjectRecord { AssetPath = Junction, Id = 6, LocalX = 120, LocalY = 100, Height = 2, HeadingDegrees = 270 };
            tile.Objects.Add(facing);
            var all = catalog.AllPorts(summary);
            var met = OmsiJunctionCatalog.Check(summary, all);
            Assert.AreEqual(OmsiJunctionPortState.Connected, met[0].State, met[0].Message);
            Assert.AreSame(facing, met[0].Partner.Object);
            Assert.AreEqual(OmsiJunctionPortState.Connected, met[2].State, met[2].Message);
            Assert.IsNull(OmsiJunctionCatalog.FindFree(summary, all, 110.2, 100, 1.0));
        }

        [Test]
        public void UpdateChecksForTilesMatchesFullCheckAfterSplineEdit()
        {
            var mapFolder = CreateTwoTileJunctionMap();
            try
            {
                var source = new OmsiFolderSource(mapFolder);
                var summary = OmsiMapReader.Read(source, "global.cfg");
                var catalog = new OmsiJunctionCatalog(Path.GetDirectoryName(Path.GetDirectoryName(mapFolder)));
                var ports = catalog.AllPorts(summary);
                var initial = OmsiJunctionCatalog.Check(summary, ports);

                // Remove spline on tile (0,0) in summary and compare incremental update against full check.
                summary.Tiles[0].Splines.Clear();
                var updated = OmsiJunctionCatalog.UpdateChecksForTiles(summary, ports, initial, new[] { summary.Tiles[0] });
                var full = OmsiJunctionCatalog.Check(summary, ports);

                Assert.AreEqual(full.Count, updated.Count);
                for (var i = 0; i < full.Count; i++)
                {
                    Assert.AreSame(full[i].Port, updated[i].Port);
                    Assert.AreEqual(full[i].State, updated[i].State);
                    Assert.AreEqual(full[i].Message, updated[i].Message);
                }

                // Null or mismatched existingChecks falls back to full check.
                var fromNull = OmsiJunctionCatalog.UpdateChecksForTiles(summary, ports, null, new[] { summary.Tiles[0] });
                Assert.AreEqual(full.Count, fromNull.Count);
                for (var i = 0; i < full.Count; i++)
                    Assert.AreEqual(full[i].State, fromNull[i].State);
            }
            finally
            {
                if (Directory.Exists(mapFolder))
                    Directory.Delete(mapFolder, true);
            }
        }

        [Test]
        public void CheckHandlesCrossTilePartnersAndNegativeTileCoordinates()
        {
            var catalog = new OmsiJunctionCatalog(installation);
            var summary = new OmsiMapSummary();
            var west = new OmsiTileSummary { X = -1, Y = -1, IsAvailable = true };
            var east = new OmsiTileSummary { X = 0, Y = -1, IsAvailable = true };
            var far = new OmsiTileSummary { X = 3, Y = 0, IsAvailable = true };
            summary.Tiles.Add(west);
            summary.Tiles.Add(east);
            summary.Tiles.Add(far);

            // Port 0 of west junction is at world (-0.01, -200), facing east (90°).
            var westJunction = new OmsiObjectRecord { AssetPath = Junction, Id = 1, LocalX = 289.99, LocalY = 100, Height = 2, HeadingDegrees = 90 };
            west.Objects.Add(westJunction);
            // Port 0 of east junction is at world (0.01, -200), facing west (270°): meets westJunction across x=0 tile border.
            var eastJunction = new OmsiObjectRecord { AssetPath = Junction, Id = 2, LocalX = 10.01, LocalY = 100, Height = 2, HeadingDegrees = 270 };
            east.Objects.Add(eastJunction);
            // Distant junction on tile (3, 0).
            var farJunction = new OmsiObjectRecord { AssetPath = Junction, Id = 3, LocalX = 50, LocalY = 50, Height = 0, HeadingDegrees = 0 };
            far.Objects.Add(farJunction);

            var ports = catalog.AllPorts(summary);
            var checks = OmsiJunctionCatalog.Check(summary, ports);

            Assert.AreEqual(OmsiJunctionPortState.Connected, checks[0].State, checks[0].Message);
            Assert.AreSame(eastJunction, checks[0].Partner.Object);
            Assert.AreEqual(OmsiJunctionPortState.Connected, checks[2].State, checks[2].Message);
            Assert.AreSame(westJunction, checks[2].Partner.Object);
            Assert.AreEqual(OmsiJunctionPortState.Unconnected, checks[4].State);

            // Incremental update on tile (-1, -1) must preserve the distant tile (3, 0) check instance.
            var updated = OmsiJunctionCatalog.UpdateChecksForTiles(summary, ports, checks, new[] { west });
            Assert.AreSame(checks[4], updated[4]);
            Assert.AreSame(checks[5], updated[5]);
        }

        [Test]
        public void CrossingsAndRoadAtSkipGradeSeparatedRoads()
        {
            var splinesFolder = Path.Combine(installation, "Splines");
            Directory.CreateDirectory(splinesFolder);
            File.WriteAllBytes(Path.Combine(splinesFolder, "road.sli"), Encoding.ASCII.GetBytes(
                "[texture]\r\nasphalt.bmp\r\n\r\n" +
                "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0\r\n0\r\n1\r\n[profilepnt]\r\n4\r\n0\r\n1\r\n1\r\n\r\n" +
                "[path]\r\n0\r\n2\r\n0\r\n3\r\n0\r\n"));

            var tile = new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true };
            // Existing road running east-west at y = 150, height = 2 m.
            tile.Splines.Add(new OmsiSplineRecord
            {
                AssetPath = @"Splines\road.sli", Id = 1, LocalX = 100, LocalY = 150, Height = 2.0, EndHeight = 2.0,
                HeadingDegrees = 90.0, LengthMeters = 100.0
            });
            var summary = new OmsiMapSummary { TileSizeMeters = 300.0 };
            summary.Tiles.Add(tile);
            var profiles = new OmsiSplineProfileCatalog(installation);

            // At-grade crossing (height 2 m): detected.
            var levelPlan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2.0, EndX = 150, EndY = 200, EndHeight = 2.0,
                HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null);
            var levelCrossings = OmsiRoadJunctions.Crossings(summary, profiles, levelPlan, 1.0, null);
            Assert.AreEqual(1, levelCrossings.Count);
            Assert.AreEqual(0.0, levelCrossings[0].HeightDifference, 1e-6);
            Assert.IsNotNull(OmsiRoadJunctions.RoadAt(summary, profiles, 150, 150, 2.0));

            // Bridge crossing 5 m above (height 7 m): skipped.
            var bridgePlan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 7.0, EndX = 150, EndY = 200, EndHeight = 7.0,
                HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null);
            var bridgeCrossings = OmsiRoadJunctions.Crossings(summary, profiles, bridgePlan, 1.0, null);
            Assert.AreEqual(0, bridgeCrossings.Count);
            Assert.IsNull(OmsiRoadJunctions.RoadAt(summary, profiles, 150, 150, 7.0));
        }

        [Test]
        public void FitTerrainToSplineOverridesPreexistingNearbySplineAndUndoes()
        {
            var splinesFolder = Path.Combine(installation, "Splines");
            Directory.CreateDirectory(splinesFolder);
            File.WriteAllBytes(Path.Combine(splinesFolder, "road.sli"), Encoding.ASCII.GetBytes(
                "[texture]\r\nasphalt.bmp\r\n\r\n" +
                "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0\r\n0\r\n1\r\n[profilepnt]\r\n4\r\n0\r\n1\r\n1\r\n\r\n" +
                "[path]\r\n0\r\n2\r\n0\r\n3\r\n0\r\n"));

            var mapFolder = Path.Combine(installation, "maps", "TerrainOverride-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapFolder);
            File.WriteAllBytes(Path.Combine(mapFolder, "global.cfg"), Encoding.ASCII.GetBytes(
                "File created with a test\r\n\r\n[name]\r\nTerrainOverride\r\n\r\n[NextIDCode]\r\n100\r\n\r\n[map]\r\n0\r\n0\r\ntile_0_0.map\r\n"));
            // Original-map spline #10 at height 6 m (overlapping the same corridor as a newly built aligned road at height 2 m).
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map"), Encoding.ASCII.GetBytes(
                "[version]\r\n14\r\n\r\n[terrain]\r\n\r\n" +
                "[spline]\r\n0\r\nSplines\\road.sli\r\n10\r\n0\r\n0\r\n150\r\n6\r\n100\r\n0\r\n100\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n"));
            var flatHeights = new float[OmsiTerrain.Resolution * OmsiTerrain.Resolution];
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), OmsiTerrain.Encode(flatHeights));

            var projectPath = Path.Combine(installation, "project-" + Guid.NewGuid().ToString("N") + ".omproj");
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), projectPath);
            var summary = OmsiMapReader.Read(session.Source);
            var tile = summary.Tiles[0];

            // Build a new terrain-aligned road at height 2 m along the same corridor.
            var lowPlan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = 150, StartY = 100, StartHeight = 2.0, EndX = 150, EndY = 200, EndHeight = 2.0,
                HeightMode = OmsiRoadHeightMode.Manual, MaximumPieceLength = 200
            }, null);
            session.CreateRoad(summary, lowPlan, @"Splines\road.sli", null, null, true);

            float SampleCenter()
            {
                var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
                return terrain.CopyHeights()[30 * OmsiTerrain.Resolution + 30];
            }

            // Preexisting aligned spline set center ground to ~1.95 m (2.0 - 0.05 BelowEdgeMeters).
            Assert.AreEqual(1.95f, SampleCenter(), 0.05f);

            // Now run Terrain to spline on the original spline #10 at height 6 m: it must override the 2 m spline.
            var originalSpline = tile.Splines.Find(s => s.Id == 10);
            Assert.IsNotNull(originalSpline);
            var change = session.FitTerrainToSpline(summary, tile, originalSpline);
            Assert.IsNotNull(change);
            Assert.IsTrue(change.DirectTerrain);
            Assert.AreEqual(5.95f, SampleCenter(), 0.05f);

            // Undo must restore the previous ~1.95 m ground, and Redo must restore ~5.95 m without being clobbered.
            session.Undo(summary, change);
            Assert.AreEqual(1.95f, SampleCenter(), 0.05f);
            session.Redo(summary, change);
            Assert.AreEqual(5.95f, SampleCenter(), 0.05f);

            // Unhooking the priority spline detaches it while preserving the ~5.95 m terrain height.
            Assert.IsTrue(session.IsTerrainHooked(originalSpline));
            var unhookOriginal = session.UnhookSplineTerrain(summary, tile, originalSpline, out var unhookedOriginal);
            Assert.IsTrue(unhookedOriginal);
            Assert.IsNull(unhookOriginal);
            Assert.IsFalse(session.IsTerrainHooked(originalSpline));
            Assert.AreEqual(5.95f, SampleCenter(), 0.05f);

            // Unhooking a built spline with [spline_terrain_align_2] removes the alignment record while keeping current terrain baked.
            var builtSpline = tile.Splines.Find(s => s.Id != 10);
            Assert.IsNotNull(builtSpline);
            Assert.IsTrue(builtSpline.AlignsTerrain);
            Assert.IsTrue(session.IsTerrainHooked(builtSpline));
            var unhookBuilt = session.UnhookSplineTerrain(summary, tile, builtSpline, out var unhookedBuilt);
            Assert.IsTrue(unhookedBuilt);
            Assert.IsNotNull(unhookBuilt);
            var refreshedBuilt = tile.Splines.Find(s => s.Id == builtSpline.Id);
            Assert.IsFalse(refreshedBuilt.AlignsTerrain);
            Assert.IsFalse(session.IsTerrainHooked(refreshedBuilt));
            Assert.AreEqual(5.95f, SampleCenter(), 0.05f);
        }

        [Test]
        public void HelpersIsThreadSafeUnderConcurrentReads()
        {
            var catalog = new OmsiJunctionCatalog(installation);
            var tasks = Enumerable.Range(0, 16)
                .Select(i => System.Threading.Tasks.Task.Run(() =>
                {
                    var list = catalog.Helpers(Junction);
                    Assert.AreEqual(2, list.Count);
                    var missing = catalog.Problem(@"Sceneryobjects\Test\missing-" + (i % 4) + ".sco");
                    Assert.IsNotNull(missing);
                }))
                .ToArray();
            System.Threading.Tasks.Task.WaitAll(tasks);
        }

        private string CreateTwoTileJunctionMap()
        {
            var mapFolder = Path.Combine(installation, "maps", "TwoTile-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mapFolder);
            File.WriteAllBytes(Path.Combine(mapFolder, "global.cfg"), Encoding.ASCII.GetBytes(
                "File created with a test\r\n\r\n" +
                "[name]\r\nTwoTile\r\n\r\n" +
                "[map]\r\n0\r\n0\r\ntile_0_0.map\r\n\r\n" +
                "[map]\r\n1\r\n0\r\ntile_1_0.map\r\n"));
            // Tile (0,0): junction at (280, 100) facing east (port 0 at world 290,100), spline leaving east into tile (1,0).
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map"), Encoding.ASCII.GetBytes(
                "[version]\r\n14\r\n\r\n" +
                "[object]\r\n0\r\n" + Junction + "\r\n10\r\n280\r\n100\r\n2\r\n90\r\n0\r\n0\r\n0\r\n\r\n" +
                "[spline]\r\n0\r\nSplines\\road.sli\r\n20\r\n0\r\n0\r\n290\r\n2\r\n100\r\n90\r\n30\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n"));
            // Tile (1,0): junction at local (30, 100) = world (330, 100) facing west (port 0 at world 320,100), meeting spline #20's end,
            // plus a second spline leaving its other port.
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_1_0.map"), Encoding.ASCII.GetBytes(
                "[version]\r\n14\r\n\r\n" +
                "[object]\r\n0\r\n" + Junction + "\r\n11\r\n30\r\n100\r\n2\r\n270\r\n0\r\n0\r\n0\r\n\r\n" +
                "[spline]\r\n0\r\nSplines\\other.sli\r\n21\r\n0\r\n0\r\n30\r\n2.5\r\n90\r\n180\r\n20\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n0\r\n\r\n"));
            return mapFolder;
        }
    }
}
