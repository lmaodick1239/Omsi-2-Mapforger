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
    /// Road pieces after the owner's decisions of 29 November 2026 (ADR 106, M1.8b): pieces across the joint of two seamless splines, a clear
    /// refusal where the next spline differs, deleting a piece closes the main road again (one undo step, blocked by timetables on its paths),
    /// and rows along the road no longer block: before the piece they stay, within it they go, after it they move to the road after it.
    /// </summary>
    public sealed class OmsiRoadPieceJointsAndRowsTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string OtherPath = @"Splines\Test\Other.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const int MainId = 10;
        private const double ChainOffset = 37.5;

        private string root;
        private string installation;
        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            root = Path.Combine(Path.GetTempPath(), "mapforge-joints-" + Guid.NewGuid().ToString("N"));
            installation = root;
            mapFolder = Path.Combine(root, "maps", "Jointville");
            Directory.CreateDirectory(mapFolder);
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "");
            // The main road: 200 m north from 100, 40 at 2 m, its chain 37.5 m on already.
            OneSpline();
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var index = 0; index < OmsiTerrain.Resolution * OmsiTerrain.Resolution; index++)
                Buffer.BlockCopy(BitConverter.GetBytes(1.9f), 0, terrain, 4 + index * 4, 4);
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), terrain);
            var splines = Path.Combine(installation, "Splines", "Test");
            Directory.CreateDirectory(splines);
            File.WriteAllBytes(Path.Combine(splines, "Main.sli"), Sli(OmsiRoadPieceLayoutTests.Street));
            File.WriteAllBytes(Path.Combine(splines, "Other.sli"), Sli(OmsiRoadPieceLayoutTests.Street));
            File.WriteAllBytes(Path.Combine(splines, "Side.sli"), Sli(OmsiRoadPieceLayoutTests.WideSide));
        }

        [TearDown]
        public void DeleteMap()
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        private void OneSpline(params string[] more)
        {
            var lines = new List<string>
            {
                "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", "100", "2", "40", "0", "200", "0", "0", "0", "0", "0", "0", "0", "37.5", ""
            };
            lines.AddRange(more);
            Write("tile_0_0.map", lines.ToArray());
        }

        /// <summary>The same 200 m of road as two splines joined at 90 m; the second one's profile is <paramref name="secondPath"/>.</summary>
        private void TwoSplines(string secondPath)
        {
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "11", "100", "2", "40", "0", "90", "0", "0", "0", "0", "0", "0", "0", "37.5", "",
                "[spline]", "0", secondPath, "11", MainId.ToString(), "0", "100", "2", "130", "0", "110", "0", "0", "0", "0", "0", "0", "0", "127.5", "");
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
            return OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Joints.omproj"));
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

        /// <summary>A side road leaving east from <paramref name="along"/> metres along spline 10.</summary>
        private OmsiRoadPieceInsertionPlan PlanEast(OmsiMapSummary summary, double along)
        {
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(candidate => candidate.Id == MainId);
            return OmsiRoadPieceInsertion.Plan(summary, tile, spline, along, 160.0, 40.0 + along, 2.0, SidePath, ReadInstalled, "Test piece");
        }

        private static OmsiRoadRequest SideRoadEast(double along)
        {
            return new OmsiRoadRequest { EndX = 160.0, EndY = 40.0 + along, EndHeight = 2.0, HeightMode = OmsiRoadHeightMode.Manual };
        }

        private void AssertPortsConnected(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            var catalog = new OmsiJunctionCatalog(installation);
            var checks = OmsiJunctionCatalog.Check(summary, catalog.Ports(summary.Tiles[0], piece, summary.TileSizeMeters));
            Assert.AreEqual(3, checks.Count);
            foreach (var check in checks)
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
        }

        [Test]
        public void ThePieceReachesAcrossTheJointIntoTheNextSplineOfTheSameRoad()
        {
            TwoSplines(MainPath);
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            // The mouth 85 m along spline 10: the piece needs the road past its end at 90 m.
            var plan = PlanEast(summary, 85.0);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.IsTrue(plan.SpansJoints);
            CollectionAssert.AreEqual(new[] { MainId, 11 }, plan.Segments.Select(segment => segment.Id).ToArray());
            Assert.Less(plan.CutStart, 90.0);
            Assert.Greater(plan.CutEnd, 90.0);
            Assert.AreEqual(85.0, plan.MouthDistance, 1e-9);
            Assert.AreEqual(200.0, plan.Spline.LengthMeters, 1e-9);

            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(85.0));

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            var tile = summary.Tiles[0];
            var first = tile.Splines.Single(candidate => candidate.Id == MainId);
            Assert.AreEqual(plan.CutStart, first.LengthMeters, 1e-6);
            Assert.AreEqual(0, first.NextId);
            Assert.IsFalse(tile.Splines.Any(candidate => candidate.Id == 11), "the part of spline 11 under the piece went");
            var after = tile.Splines.Single(candidate => candidate.Id != MainId && Math.Abs(candidate.LocalX - 100.0) < 1e-6 && candidate.HeadingDegrees == 0.0);
            Assert.AreEqual(40.0 + plan.CutEnd, after.LocalY, 1e-6);
            Assert.AreEqual(200.0 - plan.CutEnd, after.LengthMeters, 1e-6);
            Assert.AreEqual(ChainOffset + plan.CutEnd, after.ChainOffset.Value, 1e-6);
            AssertPortsConnected(summary, result.Piece);

            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(2, summary.Tiles[0].Splines.Count);
        }

        [Test]
        public void ANextSplineOfAnotherProfileIsRefusedWithItsReason()
        {
            TwoSplines(OtherPath);
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var plan = PlanEast(summary, 85.0);

            Assert.IsFalse(plan.CanInsert);
            Assert.IsTrue(plan.SplineTooShort);
            Assert.IsFalse(plan.SpansJoints);
            StringAssert.Contains("spline 11 has another profile", plan.Problem);
            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(85.0));
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(plan.Problem, result.Problem);
            AssertSame(before, session);
        }

        [Test]
        public void ANextSplineWithABendIsRefusedWithItsReason()
        {
            // Spline 11 carries on at the joint but turns right with a 300 m radius.
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "11", "100", "2", "40", "0", "90", "0", "0", "0", "0", "0", "0", "0", "37.5", "",
                "[spline]", "0", MainPath, "11", MainId.ToString(), "0", "100", "2", "130", "0", "60", "300", "0", "0", "0", "0", "0", "0", "127.5", "");
            var session = OpenProject();
            var plan = PlanEast(session.Read(), 85.0);

            Assert.IsFalse(plan.CanInsert);
            Assert.IsTrue(plan.SplineTooShort);
            StringAssert.Contains("changes its curve at spline 11", plan.Problem);
        }

        [Test]
        public void TheDefaultPieceLengthIsLongerWithJunctionPieces()
        {
            Assert.AreEqual(OmsiRoadPieceInsertion.JunctionPieceRoadLengthMeters, OmsiRoadPieceInsertion.DefaultRoadPieceLength(true));
            Assert.AreEqual(OmsiRoadPieceInsertion.StandardRoadPieceLengthMeters, OmsiRoadPieceInsertion.DefaultRoadPieceLength(false));
            Assert.AreEqual(new OmsiRoadRequest().MaximumPieceLength, OmsiRoadPieceInsertion.StandardRoadPieceLengthMeters);
            Assert.Greater(OmsiRoadPieceInsertion.JunctionPieceRoadLengthMeters, OmsiRoadPieceInsertion.StandardRoadPieceLengthMeters);
        }

        [Test]
        public void DeletingAPieceClosesTheMainRoadAndOneUndoBringsThePieceBack()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 100.0);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(100.0));
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            var tile = summary.Tiles[0];
            var rearId = tile.Splines.Single(candidate => candidate.Id != MainId && candidate.HeadingDegrees == 0.0 && Math.Abs(candidate.LocalX - 100.0) < 1e-6).Id;
            var sideId = inserted.SideRoad.SplineIds[0];
            var withPiece = Snapshot(session);

            var deleted = session.DeleteRoadPiece(summary, tile, inserted.Piece, ReadInstalled);

            Assert.IsTrue(deleted.Succeeded, deleted.Problem + string.Join("; ", deleted.Blockers));
            CollectionAssert.IsEmpty(deleted.Warnings);
            Assert.IsFalse(tile.Objects.Any(item => item.Id == inserted.Piece.Id), "the piece is gone");
            var closing = tile.Splines.Single(candidate => candidate.Id == deleted.Replacement.SplineIds[0]);
            // Where the piece was: the same road, joined to both ends, its chain offset running on.
            Assert.AreEqual(MainPath, closing.AssetPath);
            Assert.AreEqual(100.0, closing.LocalX, 1e-3);
            Assert.AreEqual(40.0 + plan.CutStart, closing.LocalY, 1e-3);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(closing.HeadingDegrees), 1e-3);
            Assert.AreEqual(plan.CutEnd - plan.CutStart, closing.LengthMeters, 1e-6);
            Assert.AreEqual(2.0, closing.Height, 1e-6);
            Assert.AreEqual(0.0, closing.CantStartPercent, 1e-9);
            Assert.AreEqual(ChainOffset + plan.CutStart, closing.ChainOffset.Value, 1e-3);
            Assert.AreEqual(MainId, closing.PreviousId);
            Assert.AreEqual(rearId, closing.NextId);
            Assert.AreEqual(closing.Id, tile.Splines.Single(candidate => candidate.Id == MainId).NextId);
            Assert.AreEqual(closing.Id, tile.Splines.Single(candidate => candidate.Id == rearId).PreviousId);
            Assert.AreEqual(ChainOffset + plan.CutEnd, tile.Splines.Single(candidate => candidate.Id == rearId).ChainOffset.Value, 1e-3);
            // The side road stays, with an open start at the old port.
            var side = tile.Splines.Single(candidate => candidate.Id == sideId);
            Assert.AreEqual(0, side.PreviousId);

            UndoAll(session, summary, deleted.Steps);
            AssertSame(withPiece, session);
            Assert.IsTrue(tile.Objects.Any(item => item.Id == inserted.Piece.Id));
        }

        [Test]
        public void ATripOnAPathOfThePieceBlocksDeletingItAndNothingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var plan = PlanEast(summary, 100.0);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(100.0));
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            const string track = @"TTData\Line1.ttr";
            session.Workspace.Save(track, Encoding.UTF8.GetBytes("-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n   0:\r\n[track_entry]\r\n" +
                                                                inserted.Piece.Id + "\r\n0\r\n0\r\n0\r\n12\r\n0\r\n\r\n"));
            var before = Snapshot(session, track);

            var deleted = session.DeleteRoadPiece(summary, summary.Tiles[0], inserted.Piece, ReadInstalled);

            Assert.IsFalse(deleted.Succeeded);
            Assert.IsNull(deleted.Problem);
            Assert.IsTrue(deleted.Blockers.Any(blocker => blocker.Kind == "track entry"), string.Join("; ", deleted.Blockers));
            CollectionAssert.IsEmpty(deleted.Steps);
            AssertSame(before, session);
            Assert.IsTrue(summary.Tiles[0].Objects.Any(item => item.Id == inserted.Piece.Id));
        }

        private static List<OmsiMapPoint> RowObjects(OmsiMapSummary summary)
        {
            var layout = new OmsiSplineAttachmentLayout(summary);
            var tile = summary.Tiles[0];
            var points = new List<OmsiMapPoint>();
            foreach (var row in tile.SplineAttachments)
                foreach (var item in layout.Place(tile, row))
                    points.Add(new OmsiMapPoint(item.WorldX, item.WorldY));
            return points;
        }

        [Test]
        public void RowsNoLongerBlockTheyStayBeforeGoWithinAndMoveAfterThePiece()
        {
            // Lamps every 10 m from 10 m to 190 m along the road, 4 m to its right, and a single bench at 100 m, under the piece.
            OneSpline("[splineAttachement]", "0", "lamp.sco", "3", "0", "4", "0.5", "47.5", "90", "0", "0", "10", "180", "0", "0", "",
                "[splineAttachement]", "0", "bench.sco", "4", "0", "-4", "0", "137.5", "0", "0", "0", "0", "0", "0", "0", "");
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session);
            var objects = RowObjects(summary);
            Assert.AreEqual(20, objects.Count);
            var plan = PlanEast(summary, 100.0);
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            // Positions along the road: lamps at 10 .. 190 m, the bench at 100 m.
            bool Inside(OmsiMapPoint point) => point.Y - 40.0 >= plan.CutStart - 1e-3 && point.Y - 40.0 <= plan.CutEnd + 1e-3;
            var within = objects.Count(Inside);
            var afterPiece = objects.Count(point => point.Y - 40.0 > plan.CutEnd + 1e-3);
            Assert.Greater(within, 1);
            Assert.Greater(afterPiece, 0);

            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(100.0));

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            Assert.AreEqual(within, result.DroppedRowObjects);
            Assert.AreEqual(afterPiece, result.MovedRowObjects);
            // Every lamp outside the piece stands where it stood; none within it.
            var now = RowObjects(summary);
            var expected = objects.Where(point => !Inside(point)).ToList();
            Assert.AreEqual(expected.Count, now.Count);
            foreach (var point in expected)
                Assert.IsTrue(now.Any(other => Math.Abs(other.X - point.X) < 1e-3 && Math.Abs(other.Y - point.Y) < 1e-3), "lamp at " + point.X + ", " + point.Y);
            // The lamps after the piece hang on the road after it, by a new record at the tile's end.
            var tile = summary.Tiles[0];
            var rear = tile.Splines.Single(candidate => candidate.Id != MainId && candidate.HeadingDegrees == 0.0 && Math.Abs(candidate.LocalX - 100.0) < 1e-6);
            var moved = tile.SplineAttachments.Single(row => row.SplineIndex == tile.Splines.IndexOf(rear));
            Assert.AreEqual("lamp.sco", moved.AssetPath);
            Assert.AreNotEqual(3, moved.Id);
            Assert.GreaterOrEqual(summary.HighestBaseTileId, moved.Id, "the new row's ID counts as used");
            Assert.AreEqual(4.0, moved.LateralOffset, 1e-9);
            Assert.IsFalse(tile.SplineAttachments.Any(row => row.Id == 4), "the bench under the piece went");

            UndoAll(session, summary, result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(20, RowObjects(summary).Count);
        }

        private const string LampRow = "[splineAttachement]";

        private void AssertRowBlocksInsertion(string blockerKind, params string[] moreFiles)
        {
            var session = OpenProject();
            var summary = session.Read();
            var before = Snapshot(session, moreFiles);
            var plan = PlanEast(summary, 100.0);
            Assert.IsTrue(plan.CanInsert, plan.Problem);

            var result = session.InsertRoadPiece(summary, plan, "Test", SideRoadEast(100.0));

            Assert.IsFalse(result.Succeeded);
            Assert.IsNull(result.Problem);
            Assert.IsTrue(result.Blockers.Any(blocker => blocker.Kind == blockerKind && blocker.TargetId == 3), string.Join("; ", result.Blockers));
            CollectionAssert.IsEmpty(result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(1, summary.Tiles[0].Splines.Count, "the road stays whole");
        }

        [Test]
        public void AnObjectAttachedToACutRowBlocksThePieceAndNothingChanges()
        {
            OneSpline(LampRow, "0", "lamp.sco", "3", "0", "4", "0.5", "47.5", "90", "0", "0", "10", "180", "0", "0", "",
                "[attachObj]", "0", "sign.sco", "50", "3", "0", "1", "0", "0", "0", "0", "");

            AssertRowBlocksInsertion("attached object parent");
        }

        [Test]
        public void ARepeaterOfACutRowInANeighbourTileBlocksThePieceAndNothingChanges()
        {
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            OneSpline(LampRow, "0", "lamp.sco", "3", "0", "4", "0.5", "47.5", "90", "0", "0", "10", "180", "0", "0", "");
            // The row carries on in the tile to the east, on a road of its own there.
            Write("tile_1_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, "20", "0", "0", "50", "2", "40", "0", "100", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[splineAttachement_repeater]", "0", "0", "19", "lamp.sco", "3", "0", "4", "0.5", "0", "90", "0", "0", "10", "50", "0", "0", "");
            File.Copy(Path.Combine(mapFolder, "tile_0_0.map.terrain"), Path.Combine(mapFolder, "tile_1_0.map.terrain"));

            AssertRowBlocksInsertion("repeater of attachment", "tile_1_0.map");
        }
    }
}
