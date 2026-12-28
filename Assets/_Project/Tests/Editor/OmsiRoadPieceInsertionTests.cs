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
    /// Inserting a road piece into a map (ADR 106, M1 step 7): the plan with the height check for T and X, the exact cut, the side road from
    /// the port, one undo step that restores every file byte for byte, refusal in chrono, and making the piece again with timetables on its paths.
    /// </summary>
    public sealed class OmsiRoadPieceInsertionTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const int MainId = 10;
        private const double ChainOffset = 37.5;

        private string root;
        private string installation;
        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            root = Path.Combine(Path.GetTempPath(), "mapforge-pieces-" + Guid.NewGuid().ToString("N"));
            installation = root;
            mapFolder = Path.Combine(root, "maps", "Pieceville");
            Directory.CreateDirectory(mapFolder);
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "");
            // The main road: 200 m north from 100, 40 at 2 m, its chain 37.5 m on already.
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", "100", "2", "40", "0", "200", "0", "0", "0", "0", "0", "0", "0", "37.5", "");
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var index = 0; index < OmsiTerrain.Resolution * OmsiTerrain.Resolution; index++)
                Buffer.BlockCopy(BitConverter.GetBytes(1.9f), 0, terrain, 4 + index * 4, 4);
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), terrain);
            var splines = Path.Combine(installation, "Splines", "Test");
            Directory.CreateDirectory(splines);
            File.WriteAllBytes(Path.Combine(splines, "Main.sli"), Sli(OmsiRoadPieceLayoutTests.Street));
            File.WriteAllBytes(Path.Combine(splines, "Side.sli"), Sli(OmsiRoadPieceLayoutTests.WideSide));
        }

        [TearDown]
        public void DeleteMap()
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private void Write(string relative, params string[] lines)
        {
            File.WriteAllBytes(Path.Combine(mapFolder, relative), OmsiTextFile.Encode(string.Join("\r\n", lines) + "\r\n", OmsiTextEncoding.Utf16LittleEndian));
        }

        private OmsiMapSession OpenProject()
        {
            return OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Pieces.omproj"));
        }

        private byte[] ReadInstalled(string relative)
        {
            var path = OmsiRelativePath.Resolve(installation, relative);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        private static readonly string[] MapFiles = { "global.cfg", "tile_0_0.map", "tile_0_0.map.terrain" };

        private static Dictionary<string, byte[]> Snapshot(OmsiMapSession session, params string[] more)
        {
            var files = new Dictionary<string, byte[]>();
            foreach (var file in MapFiles.Concat(more))
                files[file] = session.Workspace.FileExists(file) ? session.Workspace.ReadAllBytes(file) : null;
            return files;
        }

        private static void AssertSame(Dictionary<string, byte[]> before, OmsiMapSession session)
        {
            foreach (var pair in before)
                CollectionAssert.AreEqual(pair.Value, session.Workspace.FileExists(pair.Key) ? session.Workspace.ReadAllBytes(pair.Key) : null, pair.Key);
        }

        /// <summary>A side road leaving east at the main road's 100 m, its new end planned at <paramref name="sideHeight"/> there.</summary>
        private OmsiRoadPieceInsertionPlan PlanEast(OmsiMapSummary summary, double sideHeight, ICollection<string> connections = null)
        {
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(candidate => candidate.Id == MainId);
            return OmsiRoadPieceInsertion.Plan(summary, tile, spline, 100.0, 160.0, 140.0, sideHeight, SidePath, ReadInstalled, "Test piece", connections);
        }

        private static OmsiRoadRequest SideRoadEast(double endHeight)
        {
            return new OmsiRoadRequest { EndX = 160.0, EndY = 140.0, EndHeight = endHeight, HeightMode = OmsiRoadHeightMode.Manual };
        }

        private static void UndoAll(OmsiMapSession session, OmsiMapSummary summary, IEnumerable<object> steps)
        {
            foreach (var step in steps.Reverse())
            {
                if (step is OmsiSplineChange change)
                    session.Undo(summary, change);
                else
                    session.Undo(summary, (OmsiObjectChange)step);
            }
        }

        [Test]
        public void InsertingAPieceCutsTheRoadExactlyAndUndoRestoresEveryFile()
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 2.0);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(OmsiJunctionHeightVerdict.Joins, plan.HeightVerdict);
            Assert.AreEqual(OmsiRoadPieceSide.Right, plan.Definition.Mouths[0].Side);
            Assert.AreEqual(90.0, plan.Definition.Mouths[0].AngleDegrees, 1e-6);
            Assert.Less(plan.CutStart, 100.0);
            Assert.Greater(plan.CutEnd, 100.0);
            Assert.AreEqual(plan.CutEnd - plan.CutStart, plan.Definition.Length, 1e-9);

            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            Assert.IsNotNull(result.SideRoad);
            var tile = summary.Tiles[0];
            // The road before the piece keeps its ID and ends at the cut; the road after it starts at the other cut, its chain running on.
            var first = tile.Splines.Single(candidate => candidate.Id == MainId);
            Assert.AreEqual(plan.CutStart, first.LengthMeters, 1e-6);
            Assert.AreEqual(0, first.NextId);
            var after = tile.Splines.Single(candidate => candidate.Id != MainId && Math.Abs(candidate.LocalX - 100.0) < 1e-6 && candidate.HeadingDegrees == 0.0);
            Assert.AreEqual(40.0 + plan.CutEnd, after.LocalY, 1e-6);
            Assert.AreEqual(200.0 - plan.CutEnd, after.LengthMeters, 1e-6);
            Assert.AreEqual(0, after.PreviousId);
            Assert.AreEqual(ChainOffset + plan.CutEnd, after.ChainOffset.Value, 1e-6);
            // The piece stands at the end of the tile, on the main carriageway's edge at the mouth.
            Assert.AreSame(result.Piece, tile.Objects.Last());
            Assert.AreEqual(result.AssetPath, result.Piece.AssetPath);
            Assert.AreEqual(plan.Height, result.Piece.Height, 1e-6);
            var scenery = OmsiSceneryObject.Parse(ReadInstalled(result.AssetPath));
            Assert.AreEqual(plan.Model.Paths.Keys.Count, scenery.Paths.Count);
            // The side road starts at the port.
            var side = tile.Splines.Single(candidate => candidate.Id == result.SideRoad.SplineIds[0]);
            Assert.AreEqual(plan.PortPosition.X, side.LocalX, 1e-6);
            Assert.AreEqual(plan.PortPosition.Y, side.LocalY, 1e-6);
            Assert.AreEqual(plan.PortHeight, side.Height, 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(side.HeadingDegrees - plan.PortHeadingDegrees), 1e-6);
            // Junction ports: the piece's start, end and port all have their road.
            var catalog = new OmsiJunctionCatalog(installation);
            var checks = OmsiJunctionCatalog.Check(summary, catalog.Ports(tile, result.Piece, summary.TileSizeMeters));
            Assert.AreEqual(3, checks.Count);
            foreach (var check in checks)
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);

            // One step back restores every file of the map byte for byte, and the original map was never written.
            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(1, summary.Tiles[0].Splines.Count);
            Assert.AreEqual(0, summary.Tiles[0].Objects.Count);
            CollectionAssert.AreEqual(before["tile_0_0.map"], File.ReadAllBytes(Path.Combine(mapFolder, "tile_0_0.map")));
        }

        [Test]
        public void ThePathNetworkRunsThroughTheInsertedPieceAndKeepsTheOpenEnds()
        {
            var session = OpenProject();
            var summary = session.Read();
            var profiles = new OmsiSplineProfileCatalog(installation);
            var plan = PlanEast(summary, 2.0);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(result.Succeeded, result.Problem);
            var tile = summary.Tiles[0];
            var sceneries = new Dictionary<string, OmsiSceneryObject>(StringComparer.OrdinalIgnoreCase);
            var paths = OmsiMapPaths.OfTile(summary, tile, asset =>
            {
                if (!sceneries.TryGetValue(asset, out var scenery))
                    sceneries[asset] = scenery = OmsiSceneryObject.Parse(ReadInstalled(asset));
                return scenery;
            }, profiles.Get);
            OmsiMapPaths.FindOpenEnds(paths);
            var network = OmsiPathNetwork.Build(paths);

            var afterId = tile.Splines.Single(candidate => candidate.Id != MainId && candidate.HeadingDegrees == 0.0 && Math.Abs(candidate.LocalX - 100.0) < 1e-6).Id;
            var sideIds = new HashSet<int>(result.SideRoad.SplineIds);
            var pieceId = result.Piece.Id;
            HashSet<OmsiLane> Reach(OmsiLane from)
            {
                var seen = new HashSet<OmsiLane> { from };
                var queue = new Queue<OmsiLane>();
                queue.Enqueue(from);
                while (queue.Count > 0)
                    foreach (var next in network.NextOf(queue.Dequeue()))
                        if (seen.Add(next))
                            queue.Enqueue(next);
                return seen;
            }

            var mainOut = network.Lanes.Where(lane => lane.Path.ElementId == MainId && lane.Path.Kind == 0 && lane.Path.Direction == 0).ToList();
            var mainBack = network.Lanes.Where(lane => lane.Path.ElementId == afterId && lane.Path.Kind == 0 && lane.Path.Direction == 1).ToList();
            var sideOut = network.Lanes.Where(lane => sideIds.Contains(lane.Path.ElementId) && lane.Forward).ToList();
            var sideIn = network.Lanes.Where(lane => sideIds.Contains(lane.Path.ElementId) && !lane.Forward).ToList();
            Assert.IsNotEmpty(mainOut);
            Assert.IsNotEmpty(mainBack);
            Assert.IsNotEmpty(sideOut);
            Assert.IsNotEmpty(sideIn);
            foreach (var lane in mainOut)
            {
                var reached = Reach(lane);
                Assert.IsTrue(reached.Any(other => other.Path.ElementId == afterId), "main road on through the piece");
                Assert.IsTrue(reached.Any(sideOut.Contains), "from the main road into the side road");
            }
            foreach (var lane in mainBack)
            {
                var reached = Reach(lane);
                Assert.IsTrue(reached.Any(other => other.Path.ElementId == MainId), "main road back through the piece");
                Assert.IsTrue(reached.Any(sideOut.Contains), "the other way into the side road");
            }
            foreach (var lane in sideIn)
            {
                var reached = Reach(lane);
                Assert.IsTrue(reached.Any(other => other.Path.ElementId == afterId && other.Path.Direction == 0), "out of the side road one way");
                Assert.IsTrue(reached.Any(other => other.Path.ElementId == MainId && other.Path.Direction == 1), "out of the side road the other way");
            }
            // Nothing in the piece ends open; the open ends are the main road's two outer ends and the side road's far end, as before plus the new road.
            foreach (var path in paths.Where(path => path.ElementId == pieceId))
            {
                Assert.IsFalse(path.OpenStart, "piece path " + path.PathIndex + " starts open");
                Assert.IsFalse(path.OpenEnd, "piece path " + path.PathIndex + " ends open");
            }
            foreach (var path in paths.Where(path => path.OnSpline && path.ElementId == MainId))
            {
                Assert.IsTrue(path.OpenStart, "the main road's outer start stays open");
                Assert.IsFalse(path.OpenEnd, "the main road meets the piece");
            }
            foreach (var path in paths.Where(path => path.OnSpline && path.ElementId == afterId))
            {
                Assert.IsFalse(path.OpenStart, "the road after the piece meets it");
                Assert.IsTrue(path.OpenEnd, "the main road's outer end stays open");
            }
            var sideFirst = result.SideRoad.SplineIds[0];
            foreach (var path in paths.Where(path => path.OnSpline && path.ElementId == sideFirst))
                Assert.IsFalse(path.OpenStart, "the side road meets the port");
        }

        [Test]
        public void ARoadThreeAndAHalfMetresAboveGetsNoJunctionAndNothingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 5.5);

            Assert.AreEqual(OmsiJunctionHeightVerdict.PassesOverOrUnder, plan.HeightVerdict);
            Assert.IsFalse(plan.CanInsert);
            StringAssert.Contains("passes over", plan.Problem);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(5.5));
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(plan.Problem, result.Problem);
            AssertSame(before, session);
            Assert.IsFalse(Directory.Exists(Path.Combine(installation, OmsiGeneratedObjectStore.Folder)), "no object is written");
        }

        [Test]
        public void ARoadOneMetreAboveIsJoinedWithAWarningAndLedOntoTheMainRoad()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 3.0);

            Assert.AreEqual(OmsiJunctionHeightVerdict.JoinsWithWarning, plan.HeightVerdict);
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.IsTrue(plan.Warnings.Any(warning => warning.Contains("Height difference 1 m")), string.Join("; ", plan.Warnings));
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(3.0));
            Assert.IsTrue(result.Succeeded, result.Problem);
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("Height difference")));
            // The side road starts on the main road's height at the port and climbs to its own.
            var tile = summary.Tiles[0];
            var pieces = result.SideRoad.SplineIds.Select(id => tile.Splines.Single(candidate => candidate.Id == id)).ToList();
            Assert.AreEqual(plan.PortHeight, pieces[0].Height, 1e-6);
            Assert.AreEqual(3.0, pieces[pieces.Count - 1].EndHeight, 1e-6);
        }

        [Test]
        public void CrossingsKnowTheirHeightDifference()
        {
            var session = OpenProject();
            var summary = session.Read();
            var profiles = new OmsiSplineProfileCatalog(installation);
            // A road from west to east across the main road at 100 m, 5.5 m above it, and one at its height.
            foreach (var height in new[] { 7.5, 2.0, 3.0 })
            {
                var plan = OmsiRoadPlanner.Plan(new OmsiRoadRequest
                {
                    StartX = 60, StartY = 140, StartHeight = height, EndX = 140, EndY = 140, EndHeight = height, HeightMode = OmsiRoadHeightMode.Manual
                }, null);
                var crossing = OmsiRoadJunctions.Crossings(summary, profiles, plan, 1.0, null).Single();
                Assert.AreEqual(height - 2.0, crossing.HeightDifference, 1e-6);
                var expected = height == 7.5 ? OmsiJunctionHeightVerdict.PassesOverOrUnder : height == 3.0 ? OmsiJunctionHeightVerdict.JoinsWithWarning : OmsiJunctionHeightVerdict.Joins;
                Assert.AreEqual(expected, crossing.HeightVerdict);
            }
            Assert.AreEqual(OmsiJunctionHeightVerdict.JoinsWithWarning, OmsiRoadJunctions.HeightVerdictOf(-0.5));
            Assert.AreEqual(OmsiJunctionHeightVerdict.PassesOverOrUnder, OmsiRoadJunctions.HeightVerdictOf(-3.0));
            Assert.AreEqual(OmsiJunctionHeightVerdict.Joins, OmsiRoadJunctions.HeightVerdictOf(0.49));
        }

        [Test]
        public void InAChronoVariantNoPieceIsInserted()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            var made = session.CreateChronoVariant("Road works", new DateTime(1995, 1, 1), null);
            var variants = OmsiChrono.ReadVariants(session.Workspace);
            var overlay = OmsiChrono.Overlay(session.Read(), session.Workspace, variants, out var report);
            session.EditChronoVariant(report.Variants.Single(variant => variant.Name == made.Name), report);
            var before = Snapshot(session);

            var result = session.InsertRoadPiece(overlay, plan, "Test", SideRoadEast(2.0));

            Assert.IsFalse(result.Succeeded);
            StringAssert.Contains("chrono", result.Problem);
            AssertSame(before, session);
            Assert.IsFalse(Directory.Exists(Path.Combine(installation, OmsiGeneratedObjectStore.Folder)), "no object is written");
        }

        private static byte[] Track(int element, int path, int tileNumber, double length)
        {
            return Encoding.UTF8.GetBytes("-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n   0:\r\n[track_entry]\r\n" + element +
                                          "\r\n" + path + "\r\n0\r\n" + tileNumber + "\r\n" + OmsiNumberFormat.Format(length) + "\r\n0\r\n\r\n");
        }

        [Test]
        public void MakingThePieceAgainBlocksOnATimetableOnAPathThatGoesAndRenumbersTheOthers()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            var tile = summary.Tiles[0];
            var piece = inserted.Piece;
            var keys = plan.Model.Paths.Keys;
            var turn = keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && key.Contains(">0.2."));
            var lane = keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && !key.Contains(">"));
            var tileFile = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            var numbers = OmsiTilePathNumbers.Of(tileFile, new OmsiAssetPathCounter(installation).Count);
            var numberBase = numbers[piece.Id];
            // The side road was built after the piece, so its paths count after the piece's in the tile.
            var sideId = inserted.SideRoad.SplineIds[0];
            Assert.Greater(numbers[sideId], numberBase);
            const string trackFile = @"TTData\Line1.ttr";

            // Made again without turns: a track on the turn blocks, and nothing is written.
            var again = OmsiRoadPieceGenerator.Build(OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco), ReadInstalled(MainPath), ReadInstalled(SidePath),
                plan.Spline, null, "Test piece", new HashSet<string>());
            Assert.IsTrue(again.IsBuilt, string.Join("; ", again.Errors));
            session.Workspace.Save(trackFile, Track(piece.Id, keys.IndexOf(turn), numberBase + keys.IndexOf(turn), 12.0));
            var before = Snapshot(session, trackFile);
            var folders = Directory.GetDirectories(Path.Combine(installation, OmsiGeneratedObjectStore.Folder), "*", SearchOption.AllDirectories).Length;

            var blocked = session.RebuildRoadPiece(summary, tile, piece, again, "Test");

            Assert.IsFalse(blocked.Succeeded);
            Assert.IsTrue(blocked.Blockers.Any(blocker => blocker.Contains(turn)), string.Join("; ", blocked.Blockers));
            AssertSame(before, session);
            Assert.AreEqual(inserted.AssetPath, piece.AssetPath);
            Assert.AreEqual(folders, Directory.GetDirectories(Path.Combine(installation, OmsiGeneratedObjectStore.Folder), "*", SearchOption.AllDirectories).Length);

            // A track on a lane the piece keeps stays on it with the lane's length; the side road after the piece in the tile moves its tile-wide
            // number by the paths the piece lost. One undo puts every file back.
            var laneIndex = keys.IndexOf(lane);
            var length = again.Paths.Lengths[again.Paths.Mapping.NewIndexOf(laneIndex)];
            var track = Encoding.UTF8.GetString(Track(piece.Id, laneIndex, numberBase + laneIndex, length)) + "   1:\r\n[track_entry]\r\n" + sideId + "\r\n0\r\n0\r\n" +
                        numbers[sideId] + "\r\n40\r\n0\r\n\r\n";
            session.Workspace.Save(trackFile, Encoding.UTF8.GetBytes(track));
            before = Snapshot(session, trackFile);
            var rebuilt = session.RebuildRoadPiece(summary, tile, piece, again, "Test");
            Assert.IsTrue(rebuilt.Succeeded, string.Join("; ", rebuilt.Blockers));
            Assert.AreNotEqual(inserted.AssetPath, piece.AssetPath);
            var growth = again.Paths.Keys.Count - keys.Count;
            Assert.Less(growth, 0);
            Assert.AreEqual(laneIndex, again.Paths.Mapping.NewIndexOf(laneIndex));
            var expected = track.Replace("\r\n" + numbers[sideId] + "\r\n40", "\r\n" + (numbers[sideId] + growth) + "\r\n40");
            Assert.AreEqual(expected, Encoding.UTF8.GetString(session.Workspace.ReadAllBytes(trackFile)));
            Assert.AreEqual(again.Paths.Keys.Count, OmsiSceneryObject.Parse(ReadInstalled(piece.AssetPath)).Paths.Count);
            session.Undo(summary, rebuilt.Change);
            AssertSame(before, session);
            Assert.AreEqual(inserted.AssetPath, piece.AssetPath);
        }

        [Test]
        public void APieceMadeAgainLinksItsUnchangedTexturesKeepsItsScoBytesAndLeavesNoFolderWhenWritingTheMapFails()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var random = new Random(7);
            foreach (var texture in plan.Model.Generated.Textures)
            {
                var bytes = new byte[9000 + random.Next(1000)];
                random.NextBytes(bytes);
                var path = OmsiRelativePath.Resolve(installation, texture);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
            }
            Assert.Greater(plan.Model.Generated.Textures.Count, 0);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            var tile = summary.Tiles[0];
            var piece = inserted.Piece;
            var again = OmsiRoadPieceGenerator.Build(OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco), ReadInstalled(MainPath), ReadInstalled(SidePath),
                plan.Spline, null, "Test piece", new HashSet<string>());
            Assert.IsTrue(again.IsBuilt, string.Join("; ", again.Errors));

            // Writing the tile fails (a folder stands where its temporary file goes): the files stay, and so does no folder for the piece.
            var before = Snapshot(session);
            var folders = Directory.GetDirectories(Path.Combine(installation, OmsiGeneratedObjectStore.Folder), "*", SearchOption.AllDirectories).Length;
            var blocking = Path.Combine(session.Workspace.WorkspacePath, "tile_0_0.map.mapforge-tmp");
            Directory.CreateDirectory(blocking);
            Assert.Catch<Exception>(() => session.RebuildRoadPiece(summary, tile, piece, again, "Test"));
            AssertSame(before, session);
            Assert.AreEqual(inserted.AssetPath, piece.AssetPath);
            Assert.AreEqual(folders, Directory.GetDirectories(Path.Combine(installation, OmsiGeneratedObjectStore.Folder), "*", SearchOption.AllDirectories).Length,
                "the folder written for the failed step is removed");
            Directory.Delete(blocking);

            // Made again: the .sco kept in memory is the one on the disk, the textures are those of the installation byte for byte, and on
            // Windows they are links of the former folder's files, never of the installation's.
            var rebuilt = session.RebuildRoadPiece(summary, tile, piece, again, "Test");
            Assert.IsTrue(rebuilt.Succeeded, string.Join("; ", rebuilt.Blockers));
            CollectionAssert.AreEqual(ReadInstalled(rebuilt.AssetPath), rebuilt.Written.ScoBytes);
            Assert.AreEqual(OmsiRoadPieceEditing.Read(ReadInstalled(rebuilt.AssetPath)).Markings.Lines.Count,
                OmsiRoadPieceEditing.Read(rebuilt.Written.ScoBytes).Markings.Lines.Count);
            var formerTextures = Path.Combine(Path.GetDirectoryName(OmsiRelativePath.Resolve(installation, inserted.AssetPath)), "texture");
            var newTextures = Path.Combine(Path.GetDirectoryName(OmsiRelativePath.Resolve(installation, rebuilt.AssetPath)), "texture");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var texture in plan.Model.Generated.Textures)
            {
                var name = plan.Model.Generated.TextureNames.TryGetValue(texture, out var own) ? own : Path.GetFileName(texture);
                if (!names.Add(name))
                    continue;
                var source = OmsiRelativePath.Resolve(installation, texture);
                var made = Path.Combine(newTextures, name);
                CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(made), texture);
                Assert.IsFalse(OmsiHardLinks.SameFile(source, made), texture + " is no link of the installation's file");
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    Assert.IsTrue(OmsiHardLinks.SameFile(Path.Combine(formerTextures, name), made), texture + " is linked");
            }
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Assert.AreEqual(names.Count, rebuilt.Written.LinkedFiles);
            Assert.AreEqual(names.Count, rebuilt.Written.LinkedFiles + rebuilt.Written.CopiedFiles);
        }

        private int PieceFiles()
        {
            var store = Path.Combine(installation, OmsiGeneratedObjectStore.Folder);
            return Directory.Exists(store) ? Directory.GetFiles(store, "*", SearchOption.AllDirectories).Length : 0;
        }

        [Test]
        public void ASideRoadThatCannotBePlannedStopsBeforeAnythingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 2.0);
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            // Its end on the port: start and end lie too close together.
            var request = new OmsiRoadRequest { EndX = plan.PortPosition.X, EndY = plan.PortPosition.Y, HeightMode = OmsiRoadHeightMode.Manual };

            var result = session.InsertRoadPiece(summary, plan, "Test", request);

            Assert.IsFalse(result.Succeeded);
            StringAssert.Contains("side road", result.Problem);
            Assert.IsNull(result.AssetPath);
            Assert.IsEmpty(result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(1, summary.Tiles[0].Splines.Count);
            Assert.AreEqual(0, PieceFiles(), "no object is written");
        }

        [Test]
        public void AFailureAfterTheCutTakesEverythingBackAndRemovesThePiecesFolder()
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 2.0);
            // The side road runs out of the map's only tile: building it fails after the cut and after the piece was written.
            var request = new OmsiRoadRequest { EndX = 450.0, EndY = 140.0, EndHeight = 2.0, HeightMode = OmsiRoadHeightMode.Manual };

            Assert.Throws<InvalidOperationException>(() => session.InsertRoadPiece(summary, plan, "Test", request));

            AssertSame(before, session);
            Assert.AreEqual(1, summary.Tiles[0].Splines.Count);
            Assert.AreEqual(0, summary.Tiles[0].Objects.Count);
            Assert.AreEqual(0, PieceFiles(), "the piece's folder is removed");
        }

        [Test]
        public void TheRequestForTheSideRoadIsNotChanged()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var request = SideRoadEast(2.0);

            var result = session.InsertRoadPiece(summary, plan, "Test", request);

            Assert.IsTrue(result.Succeeded, result.Problem);
            Assert.AreEqual(0.0, request.StartX);
            Assert.AreEqual(0.0, request.StartY);
            Assert.IsNull(request.StartHeadingDegrees);
            Assert.IsNull(request.StartHeight);
            Assert.IsNull(request.StartGradientPercent);
            Assert.AreEqual(160.0, request.EndX);
        }

        [Test]
        public void RowsOnTheRoadAfterThePieceKeepTheirPlaceAndUndoPutsThemBack()
        {
            // The main road runs on into spline 11, with a row of lamps 10 m along it (stored from its chain offset on).
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "11", "100", "2", "40", "0", "200", "0", "0", "0", "0", "0", "0", "0", "37.5", "",
                "[spline]", "0", MainPath, "11", MainId.ToString(), "0", "100", "2", "240", "0", "50", "0", "0", "0", "0", "0", "0", "0", "237.5", "",
                "[splineAttachement]", "0", "lamp.sco", "3", "1", "4", "0.5", "247.5", "90", "0", "0", "10", "40", "0", "0", "");
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 2.0);

            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            var tile = summary.Tiles[0];
            var after = tile.Splines.Single(candidate => candidate.Id != MainId && candidate.Id != 11 && Math.Abs(candidate.LocalX - 100.0) < 1e-6 &&
                                                         candidate.HeadingDegrees == 0.0);
            Assert.AreEqual(ChainOffset + plan.CutEnd, after.ChainOffset.Value, 1e-6);
            var next = tile.Splines.Single(candidate => candidate.Id == 11);
            var file = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            var row = OmsiTileRecords.Of<OmsiSplineAttachmentView>(file).Single();
            // The row stays on spline 11, 10 m along it.
            Assert.AreEqual(tile.Splines.IndexOf(next), row.SplineIndex);
            Assert.AreEqual(10.0, row.StartDistance - next.ChainOffset.Value, 1e-6);

            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void MakingThePieceAgainWithStationLinksAndSeveralTracksUndoesAndRedoesByteForByte()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            var tile = summary.Tiles[0];
            var piece = inserted.Piece;
            var keys = plan.Model.Paths.Keys;
            var lane = keys.First(key => key.StartsWith("0.0.", StringComparison.Ordinal) && !key.Contains(">"));
            var laneIndex = keys.IndexOf(lane);
            var tileFile = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("tile_0_0.map"), OmsiTileRecordLayouts.Instance);
            var numberBase = OmsiTilePathNumbers.Of(tileFile, new OmsiAssetPathCounter(installation).Count)[piece.Id];
            var again = OmsiRoadPieceGenerator.Build(OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco), ReadInstalled(MainPath), ReadInstalled(SidePath),
                plan.Spline, null, "Test piece", new HashSet<string>());
            Assert.IsTrue(again.IsBuilt, string.Join("; ", again.Errors));
            var length = again.Paths.Lengths[again.Paths.Mapping.NewIndexOf(laneIndex)];
            const string links = @"TTData\StnLinks.cfg";
            var tracks = new[] { @"TTData\Line1.ttr", @"TTData\Line2.ttr" };
            foreach (var track in tracks)
                session.Workspace.Save(track, Track(piece.Id, laneIndex, numberBase + laneIndex, length + 1.0));
            session.Workspace.Save(links, Encoding.UTF8.GetBytes("[stnlink]\r\n120.5\r\n100\r\n200\r\n1\r\n2\r\n0.5\r\n0.5\r\n0\r\n1\r\n\r\n[stnlink_entry]\r\n" + piece.Id +
                                                                 "\r\n" + laneIndex + "\r\n0\r\n" + OmsiNumberFormat.Format(length + 1.0) + "\r\n\r\n"));
            var files = new[] { links, tracks[0], tracks[1] };
            var before = Snapshot(session, files);

            var rebuilt = session.RebuildRoadPiece(summary, tile, piece, again, "Test");

            Assert.IsTrue(rebuilt.Succeeded, string.Join("; ", rebuilt.Blockers));
            foreach (var file in files)
                CollectionAssert.AreNotEqual(before[file], session.Workspace.ReadAllBytes(file), file + " follows the new length");
            var done = Snapshot(session, files);
            session.Undo(summary, rebuilt.Change);
            AssertSame(before, session);
            Assert.AreEqual(inserted.AssetPath, piece.AssetPath);
            session.Redo(summary, rebuilt.Change);
            AssertSame(done, session);
            Assert.AreEqual(rebuilt.AssetPath, piece.AssetPath);
        }

        [Test]
        public void ASurfaceWrittenAgainUnderThePathIsReadAgain()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(result.Succeeded, result.Problem);
            var outlines = new OmsiObjectOutlineCatalog(installation);
            Assert.IsNotNull(outlines.Surface(result.AssetPath));
            // The folder goes and its path is written again with an object that is not a road piece.
            var sco = OmsiRelativePath.Resolve(installation, result.AssetPath);
            File.WriteAllText(sco, "[mesh]\r\nother.o3d\r\n");
            File.SetLastWriteTimeUtc(sco, DateTime.UtcNow.AddMinutes(1));
            Assert.IsNull(outlines.Surface(result.AssetPath));
        }

        [Test]
        public void TheTerrainUnderAPieceFollowsItsSurface()
        {
            // A surface sloping 5 % forward: the lowest top over a point, null beside it.
            var surface = new OmsiObjectSurface(new[] { 0.0, 0.0, 0.0, 10.0, 0.0, 0.0, 0.0, 10.0, 0.5, 0.0, 0.0, 0.15, 10.0, 0.0, 0.15, 0.0, 10.0, 0.65 });
            Assert.AreEqual(0.25, surface.LowestAt(2.0, 5.0).Value, 1e-9);
            Assert.IsNull(surface.LowestAt(-1.0, 5.0));
            var tile = new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true };
            var item = new OmsiObjectRecord { LocalX = 100, LocalY = 100, Height = 2.0 };
            var square = new[] { new OmsiMapPoint(0, 0), new OmsiMapPoint(10, 0), new OmsiMapPoint(10, 10), new OmsiMapPoint(0, 10) };
            var flat = new OmsiShapedJunction(tile, item, new[] { square }, 0.15, 300.0);
            var sloped = new OmsiShapedJunction(tile, item, new[] { square }, 0.15, 300.0, surface);
            Assert.IsTrue(flat.Locate(102.0, 105.0, out _, out var plane));
            Assert.AreEqual(2.0, plane, 1e-9);
            Assert.IsTrue(sloped.Locate(102.0, 105.0, out var outside, out var top));
            Assert.Less(outside, 0.0);
            Assert.AreEqual(2.25, top, 1e-9);
        }

        [Test]
        public void ASideRoadWithTerrainAlignmentFitsTheTerrainUnderThePieceAndUndoPutsItBack()
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 2.0);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0), null, true);
            Assert.IsTrue(result.Succeeded, result.Problem);
            // The terrain under the mouth now lies just under the piece's carriageway instead of 1.9 m.
            var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
            var size = summary.TileSizeMeters;
            var radians = plan.HeadingDegrees * Math.PI / 180.0;
            // 3 m into the carriageway (to the left of the origin) at the mouth.
            var x = plan.LocalX - 3.0 * Math.Cos(radians);
            var y = plan.LocalY + 3.0 * Math.Sin(radians);
            var column = (int)Math.Round(x / (size / (OmsiTerrain.Resolution - 1)));
            var row = (int)Math.Round(y / (size / (OmsiTerrain.Resolution - 1)));
            var height = terrain[column, row];
            Assert.AreEqual(plan.Height, height, 0.3, "terrain under the piece");
            Assert.Greater(Math.Abs(height - 1.9), 0.01, "the terrain was fitted");
            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void ThePieceItselfOffersItsSurfaceToTheTerrain()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 2.0);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(2.0));
            Assert.IsTrue(result.Succeeded, result.Problem);
            var outlines = new OmsiObjectOutlineCatalog(installation);
            var surface = outlines.Surface(result.AssetPath);
            Assert.IsNotNull(surface);
            Assert.Greater(surface.TriangleCount, 0);
            // On the main carriageway 5 m before the mouth the top is the road's surface over the origin (flat road: the profile height).
            var top = surface.LowestAt(-2.0, -5.0);
            Assert.IsTrue(top.HasValue);
            Assert.AreEqual(0.0, top.Value, 0.2);
            Assert.IsNull(outlines.Surface(MainPath));
        }
        [Test]
        public void TheGroundBesideAPieceOnASlopeFollowsItsRimAndStaysBelowItsSurface()
        {
            // The main road falls 4.5 % from 6 m; the ground lies 2 m above it all along, so the piece lies in a cutting.
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", "100", "6", "40", "0", "200", "0", "-4.5", "-4.5", "0", "0", "0", "0", "37.5", "");
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                {
                    var along = Math.Max(0.0, Math.Min(200.0, row * 5.0 - 40.0));
                    Buffer.BlockCopy(BitConverter.GetBytes((float)(6.0 - 0.045 * along + 2.0)), 0, terrain, 4 + (row * OmsiTerrain.Resolution + column) * 4, 4);
                }
            System.IO.File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), terrain);
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            // At the mouth, 100 m along, the main road lies at 1.5 m; the side road leaves level from there.
            var plan = PlanEast(summary, 1.5);
            Assert.IsTrue(plan.CanInsert, plan.Problem);

            // No road at the piece is fitted but the side road, built with terrain fitting as the road tool's switch says.
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(1.5), null, true);
            Assert.IsTrue(result.Succeeded, result.Problem);
            Assert.IsTrue(session.Workspace.IsModified("tile_0_0.map.terrain"));
            var heights = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain")).CopyHeights();

            var outlines = new OmsiObjectOutlineCatalog(installation);
            var surface = outlines.Surface(result.AssetPath);
            Assert.IsNotNull(surface);
            var piece = new OmsiShapedJunction(summary.Tiles[0], result.Piece, outlines.Get(result.AssetPath).Contours, 0.0, 300, surface);
            // Beside the piece up to 3 m out: at most 5 cm below the rim nearest to it, not the highest end's kerb all round. Where the grid cell
            // reaches under the piece the cap lowers the point further, below the lowest surface the cell spans on the 4.5 % slope, but no more
            // than half a metre: it does not fall into a hole.
            var checkedBeside = 0;
            for (var row = 0; row < OmsiTerrain.Resolution; row++)
                for (var column = 0; column < OmsiTerrain.Resolution; column++)
                {
                    Assert.IsTrue(piece.Locate(column * 5.0, row * 5.0, out var outside, out _, out var rim));
                    if (outside <= 0.0 || outside > 3.0)
                        continue;
                    checkedBeside++;
                    Assert.LessOrEqual(heights[row * OmsiTerrain.Resolution + column], rim.Value - 0.05 + 1e-4, "Grid point " + column + ", " + row);
                    Assert.GreaterOrEqual(heights[row * OmsiTerrain.Resolution + column], rim.Value - 0.05 - 0.5, "Grid point " + column + ", " + row);
                }
            Assert.Greater(checkedBeside, 0);
            // Under the piece the grid, split either way, stays 15 cm below its surface.
            var worst = double.MinValue;
            piece.SampleSurface((x, y, height) => worst = Math.Max(worst, OmsiTerrainClearanceTests.GridHeight(heights, x, y, 5.0) - (height - 0.15)));
            Assert.LessOrEqual(worst, 0.005);

            // One step back puts the ground back byte for byte.
            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
        }
    }
}
