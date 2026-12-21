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
    /// Changing the angle of a placed road piece's mouth (ADR 106, G1): the piece is made again with the new angle, the object stays where it
    /// stands, the side road on the old port is cut back and led to the new one, all as one undo step; and what stops it, before anything changes.
    /// </summary>
    public sealed class OmsiRoadPieceReshapeTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const int MainId = 10;
        private const double MouthAlong = 100.0;

        private string root;
        private string mapFolder;
        private double mainX;
        private double mainY;
        private double mainHeading;
        private OmsiRoadPieceFrame insertedFrame;

        [SetUp]
        public void CreateMap()
        {
            // NUnit runs every test of a fixture on the same instance: a field a test changes must be set again here.
            mainX = 100.0;
            mainY = 40.0;
            mainHeading = 0.0;
            insertedFrame = null;
            root = Path.Combine(Path.GetTempPath(), "mapforge-reshape-" + Guid.NewGuid().ToString("N"));
            mapFolder = Path.Combine(root, "maps", "Reshapeville");
            Directory.CreateDirectory(mapFolder);
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "");
            // The main road: 200 m north from 100, 40 at 2 m.
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", "100", "2", "40", "0", "200", "0", "0", "0", "0", "0", "0", "0", "0", "");
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var index = 0; index < OmsiTerrain.Resolution * OmsiTerrain.Resolution; index++)
                Buffer.BlockCopy(BitConverter.GetBytes(1.9f), 0, terrain, 4 + index * 4, 4);
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), terrain);
            var splines = Path.Combine(root, "Splines", "Test");
            Directory.CreateDirectory(splines);
            File.WriteAllBytes(Path.Combine(splines, "Main.sli"), Sli(OmsiRoadPieceLayoutTests.Street));
            File.WriteAllBytes(Path.Combine(splines, "Side.sli"), Sli(OmsiRoadPieceLayoutTests.NarrowSide));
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

        private byte[] ReadInstalled(string relative)
        {
            var path = OmsiRelativePath.Resolve(root, relative);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        private OmsiMapSession OpenProject()
        {
            return OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Reshape.omproj"));
        }

        /// <summary>
        /// Inserts a piece at 100 m along the main road whose side road leaves to the right at <paramref name="angle"/> (from the main road's
        /// direction) for <paramref name="sideLength"/> metres from the mouth point.
        /// </summary>
        private OmsiRoadPieceInsertionResult Insert(OmsiMapSession session, OmsiMapSummary summary, double angle, double sideLength = 150.0, bool left = false)
        {
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(candidate => candidate.Id == MainId);
            // The mouth lies MouthAlong metres along the main road; the side road leaves it at the angle from the main road's direction, to the right or the left.
            var heading = mainHeading * Math.PI / 180.0;
            var radians = heading + (left ? -angle : angle) * Math.PI / 180.0;
            var endX = mainX + Math.Sin(heading) * MouthAlong + Math.Sin(radians) * sideLength;
            var endY = mainY + Math.Cos(heading) * MouthAlong + Math.Cos(radians) * sideLength;
            var plan = OmsiRoadPieceInsertion.Plan(summary, tile, spline, MouthAlong, endX, endY, 2.0, SidePath, ReadInstalled, "Test piece");
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            insertedFrame = plan.Model.Layout.Frame;
            Assert.AreEqual(angle, plan.Definition.Mouths[0].AngleDegrees, 1e-6);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", new OmsiRoadRequest { EndX = endX, EndY = endY, EndHeight = 2.0, HeightMode = OmsiRoadHeightMode.Manual });
            Assert.IsTrue(inserted.Succeeded, inserted.Problem + string.Join("; ", inserted.Blockers));
            return inserted;
        }

        private OmsiRoadPieceReshape Prepare(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            var reshape = OmsiRoadPieceReshape.Prepare(summary, summary.Tiles.First(tile => tile.Objects.Contains(piece)), piece, ReadInstalled);
            Assert.IsTrue(reshape.CanReshape, reshape.Problem);
            return reshape;
        }

        /// <summary>Every file of the workspace a reshape may write, with null for one that is not there.</summary>
        private static Dictionary<string, byte[]> Snapshot(OmsiMapSession session, params string[] more)
        {
            var files = new Dictionary<string, byte[]>();
            foreach (var file in new[] { "global.cfg", "tile_0_0.map", "tile_0_0.map.terrain" }.Concat(more))
                files[file] = session.Workspace.FileExists(file) ? session.Workspace.ReadAllBytes(file) : null;
            return files;
        }

        private static void AssertSame(Dictionary<string, byte[]> before, OmsiMapSession session)
        {
            foreach (var pair in before)
            {
                if (pair.Value == null)
                    Assert.IsFalse(session.Workspace.FileExists(pair.Key), pair.Key);
                else
                    CollectionAssert.AreEqual(pair.Value, session.Workspace.ReadAllBytes(pair.Key), pair.Key);
            }
        }

        /// <summary>The object folders the editor wrote so far.</summary>
        private int MadeFolders()
        {
            var store = Path.Combine(root, OmsiGeneratedObjectStore.Folder);
            return Directory.Exists(store) ? Directory.GetDirectories(store, "*", SearchOption.AllDirectories).Length : 0;
        }

        /// <summary>All three connection points of the piece meet their spline ends exactly (ADR 024, junction tolerances 5 cm and 1°, here 1 mm and 0.01°).</summary>
        private void AssertPortsMet(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            var catalog = new OmsiJunctionCatalog(root);
            var checks = OmsiJunctionCatalog.Check(summary, catalog.Ports(summary.Tiles[0], piece, summary.TileSizeMeters));
            Assert.AreEqual(3, checks.Count);
            foreach (var check in checks)
            {
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
                Assert.Less(Math.Abs(check.HeightOffsetMeters), 1e-3, check.Message);
                Assert.Less(check.HeadingOffsetDegrees, 0.01, check.Message);
            }
            var model = OmsiRoadPieceEditing.BuildStored(OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)), ReadInstalled);
            CollectionAssert.IsEmpty(OmsiRoadPieceEditing.CheckPorts(model, piece, summary.Tiles[0].Splines));
        }

        private static void Undo(OmsiMapSession session, OmsiMapSummary summary, IReadOnlyList<object> steps)
        {
            for (var index = steps.Count - 1; index >= 0; index--)
            {
                if (steps[index] is OmsiSplineChange spline)
                    session.Undo(summary, spline);
                else
                    session.Undo(summary, (OmsiObjectChange)steps[index]);
            }
        }

        private static void Redo(OmsiMapSession session, OmsiMapSummary summary, IReadOnlyList<object> steps)
        {
            foreach (var step in steps)
            {
                if (step is OmsiSplineChange spline)
                    session.Redo(summary, spline);
                else
                    session.Redo(summary, (OmsiObjectChange)step);
            }
        }

        [TestCase(60.0, 75.0)]
        [TestCase(60.0, 55.0)]
        [TestCase(90.0, 100.0)]
        [TestCase(120.0, 110.0)]
        [TestCase(30.0, 40.0)]
        [TestCase(30.0, 70.0)]
        public void ANewAngleLeadsTheSideRoadToTheNewPortTheObjectStaysAndUndoAndRedoRestoreEveryFile(double from, double to)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, from).Piece;
            var place = new[] { piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees };
            var assetBefore = piece.AssetPath;
            AssertPortsMet(summary, piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            Assert.IsNotNull(reshape.SideEnd, "the side road built from the port is found on it");
            CollectionAssert.IsEmpty(reshape.Warnings);
            Assert.AreEqual(from, reshape.AngleDegrees, 1e-9);

            var plan = reshape.Plan(null, to);

            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsNotNull(plan.Lead);
            Assert.Greater(plan.PortShiftMeters, 0.5);
            Assert.AreEqual(Math.Abs(to - from), plan.PortTurnDegrees, 1e-6, "the port turns with the side road");
            Assert.GreaterOrEqual(plan.CutMeters, 5.0, "the side road is cut at least 5 m beyond the new port");
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            Assert.AreSame(result.Change, result.Steps[0]);
            Assert.IsNotNull(result.SideRoad);
            Assert.AreSame(result.SideRoad, result.Steps[result.Steps.Count - 1]);
            Assert.AreNotEqual(assetBefore, piece.AssetPath);
            Assert.AreEqual(result.AssetPath, piece.AssetPath);
            CollectionAssert.AreEqual(place, new[] { piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees },
                "the object stays where it stands");
            var written = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            Assert.AreEqual(to, written.Mouths[0].AngleDegrees, 1e-9);
            Assert.AreEqual(reshape.Stored.StartStation, written.StartStation, 1e-9);
            Assert.AreEqual(reshape.Stored.EndStation, written.EndStation, 1e-9);
            // The side road's end lies exactly on the new port: position, height and heading.
            AssertPortsMet(summary, piece);
            var catalog = new OmsiJunctionCatalog(root);
            var port = catalog.Ports(summary.Tiles[0], piece, summary.TileSizeMeters)[2];
            Assert.AreEqual(plan.Port.Position.X, port.Position.X, 1e-6);
            Assert.AreEqual(plan.Port.Position.Y, port.Position.Y, 1e-6);
            Assert.AreEqual(plan.Port.Height, port.Height, 1e-6);
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(plan.Port.OutwardHeadingDegrees - port.OutwardHeadingDegrees), 1e-6);
            var after = Snapshot(session);

            Undo(session, summary, result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(assetBefore, piece.AssetPath);
            AssertPortsMet(summary, piece);

            Redo(session, summary, result.Steps);
            AssertSame(after, session);
            Assert.AreEqual(result.AssetPath, piece.AssetPath);
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void ThePreviewLaysThePieceOutWithoutBuildingItAndFindsThePortTheFullPlanFinds()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);

            var preview = reshape.PlanPreview(null, 70.0);
            var full = reshape.Plan(null, 70.0);

            Assert.IsTrue(preview.IsPreview);
            Assert.IsFalse(preview.HasErrors, preview.Problem);
            Assert.IsFalse(preview.CanApply, "a preview is not put in place");
            Assert.IsNull(preview.Model);
            Assert.IsNotNull(preview.Layout);
            Assert.IsNotNull(preview.Lead);
            Assert.IsTrue(full.CanApply, full.Problem);
            Assert.AreEqual(full.Port.Position.X, preview.Port.Position.X, 1e-9);
            Assert.AreEqual(full.Port.Position.Y, preview.Port.Position.Y, 1e-9);
            Assert.AreEqual(full.Port.Height, preview.Port.Height, 1e-9);
            Assert.AreEqual(full.Port.OutwardHeadingDegrees, preview.Port.OutwardHeadingDegrees, 1e-9);
            Assert.AreEqual(full.CutMeters, preview.CutMeters, 1e-9);
            // The full plan's port is the third connection point of the piece it built.
            var connection = full.Model.Connections[2];
            Assert.AreEqual(full.Layout.Arm.Port.X, connection.X, 1e-9);
            Assert.AreEqual(full.Layout.Arm.Port.Y, connection.Y, 1e-9);
            Assert.Throws<ArgumentException>(() => session.ReshapeRoadPiece(summary, reshape, preview, "Test"));
        }

        // The main road starts at (x, y) with this heading; the piece's mouth is 100 m along it, the side road 100 m long (all within the tile).
        [TestCase(0.0, 100.0, 40.0, 60.0, 70.0, false)]
        [TestCase(37.0, 100.0, 40.0, 60.0, 70.0, false)]
        [TestCase(37.0, 100.0, 40.0, 60.0, 56.0, true)]
        [TestCase(37.0, 100.0, 40.0, 100.0, 90.0, true)]
        [TestCase(217.0, 200.0, 260.0, 60.0, 70.0, false)]
        [TestCase(217.0, 200.0, 260.0, 60.0, 56.0, true)]
        [TestCase(300.0, 150.0, 100.0, 90.0, 100.0, true)]
        public void TheOutlineOfAPreviewLiesAtThePieceWhereTheLayoutFrameHasItWhateverTheMainRoadsHeadingAndSide(double heading, double startX, double startY, double from,
            double to, bool left)
        {
            mainHeading = heading;
            mainX = startX;
            mainY = startY;
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", startX.ToString(System.Globalization.CultureInfo.InvariantCulture), "2",
                startY.ToString(System.Globalization.CultureInfo.InvariantCulture), heading.ToString(System.Globalization.CultureInfo.InvariantCulture), "200", "0", "0", "0",
                "0", "0", "0", "0", "0", "");
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, from, 100.0, left).Piece;
            var tile = summary.Tiles.Find(candidate => candidate.Objects.Contains(piece));
            var reshape = Prepare(summary, piece);
            var preview = reshape.PlanPreview(null, to);
            var label = heading + "°, " + (left ? "left" : "right") + ", " + from + "° to " + to + "°";
            Assert.IsFalse(preview.HasErrors, label + ": " + preview.Problem);
            Assert.IsNotNull(preview.Layout?.MouthSurface, label);
            Assert.AreEqual(heading, piece.HeadingDegrees, 1e-6, label + ": the object stands turned as the main road is, so a missing turn would show");

            // A preview is laid out on a main road of its own, so its layout's frame is no map frame; the frame the piece was inserted with is the
            // one of the spline in the tile, and the object stands at its origin. Every point of the preview's outline, as the interface puts it, is
            // where that frame puts the same piece-local point.
            var frame = insertedFrame;
            Assert.AreEqual(piece.LocalX, frame.OriginTileX, 1e-6, label);
            Assert.AreEqual(piece.LocalY, frame.OriginTileY, 1e-6, label);
            var previewPoints = preview.Layout.MouthSurface.Points;
            Assert.Greater(previewPoints.Count, 2, label);
            var nearest = double.MaxValue;
            foreach (var point in previewPoints)
            {
                var world = OmsiRoadPieceReshape.PieceToWorld(point, tile, piece, summary.TileSizeMeters);
                frame.ToTile(point.X, point.Y, out var tileX, out var tileY);
                var expected = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, tileX, tileY, summary.TileSizeMeters);
                Assert.AreEqual(expected.X, world.X, 1e-6, label + " " + point);
                Assert.AreEqual(expected.Y, world.Y, 1e-6, label + " " + point);
                nearest = Math.Min(nearest, Math.Sqrt((world.X - preview.Port.Position.X) * (world.X - preview.Port.Position.X) +
                                                     (world.Y - preview.Port.Position.Y) * (world.Y - preview.Port.Position.Y)));
            }
            Assert.Less(nearest, 25.0, label + ": the outline reaches to the port of the piece");
            // The port itself, from the layout's arm, lands exactly on the planned port.
            var armPort = OmsiRoadPieceReshape.PieceToWorld(preview.Layout.Arm.Port, tile, piece, summary.TileSizeMeters);
            Assert.AreEqual(preview.Port.Position.X, armPort.X, 1e-6, label);
            Assert.AreEqual(preview.Port.Position.Y, armPort.Y, 1e-6, label);
        }

        [Test]
        public void APreviewAtThePlacedAngleChangesNothingButStillHasTheOutline()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);

            var preview = reshape.PlanPreview(null, 60.0);

            Assert.IsTrue(preview.IsUnchanged);
            Assert.IsNull(preview.Lead);
            Assert.IsNotNull(preview.Layout, "the outline stays when the handle comes back to the angle the piece has");
            Assert.IsNotNull(preview.Layout.MouthSurface);
            var tile = summary.Tiles.Find(candidate => candidate.Objects.Contains(piece));
            var armPort = OmsiRoadPieceReshape.PieceToWorld(preview.Layout.Arm.Port, tile, piece, summary.TileSizeMeters);
            Assert.AreEqual(reshape.Port.Position.X, armPort.X, 1e-6, "the outline's arm port lands on the port of the piece");
            Assert.AreEqual(reshape.Port.Position.Y, armPort.Y, 1e-6);
        }

        [Test]
        public void APieceTurnedPitchedAndBankedPutsAPointWhereTheObjectsRotationDoes()
        {
            var tile = new OmsiTileSummary { X = 2, Y = -1 };
            var piece = new OmsiObjectRecord { LocalX = 120.0, LocalY = 80.0, HeadingDegrees = 90.0, PitchDegrees = 10.0, BankDegrees = 5.0 };
            const double tileSize = 300.0;
            var point = new OmsiPiecePoint(0.0, 0.0, 3.0, 20.0, 4.0);

            var world = OmsiRoadPieceReshape.PieceToWorld(point, tile, piece, tileSize);

            // Independent expectation: the point as (right, up, forward) is banked about the forward axis, then pitched about the right axis
            // (a positive pitch lowers the front), then turned about up by the heading (clockwise seen from above, 90 degrees puts forward to the east).
            var bank = 5.0 * Math.PI / 180.0;
            var pitch = 10.0 * Math.PI / 180.0;
            var heading = 90.0 * Math.PI / 180.0;
            double right = 3.0, up = 4.0, forward = 20.0;
            var bankedRight = right * Math.Cos(bank) - up * Math.Sin(bank);
            var bankedUp = right * Math.Sin(bank) + up * Math.Cos(bank);
            var pitchedForward = forward * Math.Cos(pitch) + bankedUp * Math.Sin(pitch);
            var east = bankedRight * Math.Cos(heading) + pitchedForward * Math.Sin(heading);
            var north = pitchedForward * Math.Cos(heading) - bankedRight * Math.Sin(heading);
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, 120.0, 80.0, tileSize);

            Assert.AreEqual(origin.X + east, world.X, 1e-9);
            Assert.AreEqual(origin.Y + north, world.Y, 1e-9);
            Assert.Greater(Math.Abs(world.X - (origin.X + 20.0)), 0.1, "pitch and height move the point away from the flat result");
        }

        [Test]
        public void TheSameAngleChangesNothing()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(null, 60.0);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(plan.IsUnchanged);
            Assert.IsFalse(plan.HasErrors);
            Assert.IsFalse(plan.CanApply);
            Assert.IsTrue(result.IsUnchanged);
            Assert.IsFalse(result.Succeeded);
            Assert.IsNull(result.Problem);
            CollectionAssert.IsEmpty(result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
            Assert.IsTrue(reshape.PlanPreview(null, null).IsUnchanged, "no angle keeps the placed one");
        }

        [TestCase(19.9)]
        [TestCase(160.1)]
        [TestCase(-60.0)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void AnAngleOutsideTwentyToHundredSixtyDegreesIsRefusedAndNothingChanges(double angle)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);

            var preview = reshape.PlanPreview(null, angle);
            var plan = reshape.Plan(null, angle);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.AreEqual(OmsiRoadPieceReshapeProblem.AngleOutOfRange, preview.ProblemKind);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.AngleOutOfRange, plan.ProblemKind);
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(plan.Problem, result.Problem);
            AssertSame(before, session);
        }

        [TestCase(60.0, 45.0)]
        [TestCase(90.0, 120.0)]
        [TestCase(45.0, 30.0)]
        public void AnAngleWhoseCornersNeedMoreRoadThanThePieceHasIsRefusedAndTheLimitsSayWhereItStops(double from, double to)
        {
            // The piece keeps its length on the main road (G1), and the insertion makes it only as long as its corners need.
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, from).Piece;
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(null, to);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            var limits = reshape.AngleLimits();

            Assert.AreEqual(OmsiRoadPieceReshapeProblem.CannotLayOut, plan.ProblemKind, plan.Problem);
            StringAssert.Contains("make the piece longer", plan.ProblemDetail);
            Assert.IsFalse(result.Succeeded);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders(), "nothing is written for a refused plan");
            Assert.LessOrEqual(limits.MinimumDegrees, from);
            Assert.GreaterOrEqual(limits.MaximumDegrees, from);
            Assert.IsTrue(to < limits.MinimumDegrees || to > limits.MaximumDegrees);
            Assert.AreEqual(to < from ? limits.MinimumDegrees : limits.MaximumDegrees, limits.Clamp(to), 1e-9);
            // At the limits the piece lays out; a little beyond them it does not.
            foreach (var direction in new[] { -1.0, 1.0 })
            {
                var limit = direction < 0.0 ? limits.MinimumDegrees : limits.MaximumDegrees;
                Assert.IsFalse(reshape.PlanPreview(null, limit).HasErrors, limit + "°");
                var beyond = limit + direction * 2.0 * OmsiRoadPieceReshape.AngleLimitPrecision;
                if (beyond >= OmsiRoadPieceMouth.MinimumAngle && beyond <= OmsiRoadPieceMouth.MaximumAngle)
                    Assert.AreEqual(OmsiRoadPieceReshapeProblem.CannotLayOut, reshape.PlanPreview(null, beyond).ProblemKind, beyond + "°");
            }
            Assert.AreSame(limits, reshape.AngleLimits(), "worked out once");
        }

        [Test]
        public void ARowAlongThePartOfTheSideRoadToCutAwayBlocksAndNothingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var tile = summary.Tiles[0];
            var side = tile.Splines.Single(candidate => candidate.Id == inserted.SideRoad.SplineIds[0]);
            var row = OmsiAttachmentRows.Plan(summary, new OmsiSplineAttachmentLayout(summary), tile, side,
                new OmsiAttachmentRowRequest { AssetPath = @"Sceneryobjects\lamp.sco", LateralOffset = 5, Interval = 10 }, 0.0, 30.0);
            Assert.IsNull(row.Problem, row.Problem);
            session.AddAttachmentRow(summary, row);
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, inserted.Piece);
            var plan = reshape.Plan(null, 75.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsFalse(result.Succeeded);
            Assert.IsNull(result.Problem);
            Assert.IsTrue(result.References.Any(reference => reference.Kind == "attachment on spline"), string.Join("; ", result.References));
            CollectionAssert.IsEmpty(result.Steps);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders(), "nothing is written before every check passed");
        }

        [Test]
        public void ATimetableTripOnTheSideRoadBlocksAndNothingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            const string track = @"TTData\Line1.ttr";
            session.Workspace.Save(track, Encoding.UTF8.GetBytes("-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n   0:\r\n[track_entry]\r\n" +
                                                                inserted.SideRoad.SplineIds[0] + "\r\n0\r\n0\r\n0\r\n12\r\n0\r\n\r\n"));
            var before = Snapshot(session, track);
            var folders = MadeFolders();
            var reshape = Prepare(summary, inserted.Piece);
            var plan = reshape.Plan(null, 75.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsFalse(result.Succeeded);
            Assert.IsTrue(result.References.Any(reference => reference.Kind == "track entry"), string.Join("; ", result.References));
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
        }

        [Test]
        public void ASideRoadTooShortToBeLedToTheNewPortIsRefused()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            // In its place a side road of 4 m from the port: no cut along it leaves the 5 m of road a lead joins (OmsiJunctionInsertion.ConnectorMeters).
            var tile = summary.Tiles[0];
            foreach (var id in inserted.SideRoad.SplineIds)
                Assert.IsTrue(session.DeleteSpline(summary, tile, tile.Splines.Single(candidate => candidate.Id == id)).Succeeded);
            var port = new OmsiJunctionCatalog(root).Ports(tile, piece, summary.TileSizeMeters)[2];
            var radians = port.OutwardHeadingDegrees * Math.PI / 180.0;
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = port.Position.X, StartY = port.Position.Y, StartHeadingDegrees = port.OutwardHeadingDegrees, StartHeight = port.Height,
                EndX = port.Position.X + Math.Sin(radians) * 4.0, EndY = port.Position.Y + Math.Cos(radians) * 4.0, EndHeight = port.Height,
                HeightMode = OmsiRoadHeightMode.Manual
            }, null), SidePath, null, null);
            AssertPortsMet(summary, piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            Assert.IsNotNull(reshape.SideEnd);

            var preview = reshape.PlanPreview(null, 75.0);
            var plan = reshape.Plan(null, 75.0);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.AreEqual(OmsiRoadPieceReshapeProblem.SideRoadTooShort, preview.ProblemKind, preview.Problem);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.SideRoadTooShort, plan.ProblemKind, plan.Problem);
            Assert.IsNotNull(plan.Layout, "the piece itself lays out; only the side road cannot follow");
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(plan.Problem, result.Problem);
            AssertSame(before, session);
        }

        [Test]
        public void APieceWithoutASideRoadOnItsPortChangesAloneAndLeavesThePortOpen()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var tile = summary.Tiles[0];
            foreach (var id in inserted.SideRoad.SplineIds)
            {
                var deleted = session.DeleteSpline(summary, tile, tile.Splines.Single(candidate => candidate.Id == id));
                Assert.IsTrue(deleted.Succeeded);
            }
            var piece = inserted.Piece;
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            Assert.IsNull(reshape.SideEnd);

            var plan = reshape.Plan(null, 75.0);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsNull(plan.Lead);
            Assert.AreEqual(0.0, plan.CutMeters);
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            Assert.AreEqual(1, result.Steps.Count);
            Assert.IsNull(result.SideRoad);
            Assert.AreEqual(75.0, OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)).Mouths[0].AngleDegrees, 1e-9);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void APlanIsPutInPlaceOnceAndOnlyForThePreparationItWasMadeFor()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);
            var other = Prepare(summary, piece);
            var plan = reshape.Plan(null, 70.0);
            Assert.Throws<ArgumentException>(() => session.ReshapeRoadPiece(summary, other, plan, "Test"));
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem);
            var after = Snapshot(session);
            var folders = MadeFolders();

            // The piece has another file now, and its side road another end: the old preparation no longer fits.
            var again = session.ReshapeRoadPiece(summary, reshape, reshape.Plan(null, 75.0), "Test");

            Assert.IsFalse(again.Succeeded);
            StringAssert.Contains("prepare it again", again.Problem);
            AssertSame(after, session);
            Assert.AreEqual(folders, MadeFolders());
            // Prepared again, it goes on from the new angle.
            var next = Prepare(summary, piece);
            Assert.AreEqual(70.0, next.AngleDegrees, 1e-9);
            Assert.IsTrue(session.ReshapeRoadPiece(summary, next, next.Plan(null, 75.0), "Test").Succeeded);
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void MovingTheMouthAlongTheRoadIsNotPartOfThisStepYet()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(reshape.Station + 1.0, 70.0);
            var same = reshape.Plan(reshape.Station, 70.0);

            Assert.AreEqual(OmsiRoadPieceReshapeProblem.StationNotSupported, plan.ProblemKind);
            Assert.IsTrue(same.CanApply, same.Problem);
        }

        [Test]
        public void ObjectsThatAreNoRoadPieceCannotBeReshaped()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = OmsiRoadPieceReshape.Prepare(summary, summary.Tiles[0], piece, path => path == piece.AssetPath ? Encoding.ASCII.GetBytes("[mesh]\r\nfoo.x\r\n") : ReadInstalled(path));

            Assert.IsFalse(reshape.CanReshape);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.NotAPiece, reshape.ProblemKind);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.NotAPiece, reshape.Plan(null, 70.0).ProblemKind);
            Assert.IsNull(reshape.AngleLimits());
        }

        [Test]
        public void HowLongAPreviewAndAFullPlanTake()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var reshape = Prepare(summary, piece);
            var prepared = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var limits = reshape.AngleLimits();
            var limitsTime = watch.Elapsed.TotalMilliseconds;
            var angles = new[] { 56.0, 62.0, 66.0, 70.0, 74.0, 78.0 };
            reshape.PlanPreview(null, 58.0);
            watch.Restart();
            foreach (var angle in angles)
                Assert.IsFalse(reshape.PlanPreview(null, angle).HasErrors, angle + "°");
            var preview = watch.Elapsed.TotalMilliseconds / angles.Length;
            watch.Restart();
            foreach (var angle in angles)
                Assert.IsTrue(reshape.Plan(null, angle).CanApply, angle + "°");
            var full = watch.Elapsed.TotalMilliseconds / angles.Length;
            Console.WriteLine("Reshape of a road piece: prepare " + prepared.ToString("0.0") + " ms, angle limits " + limits.MinimumDegrees.ToString("0.0") + "°–" +
                              limits.MaximumDegrees.ToString("0.0") + "° in " + limitsTime.ToString("0.0") + " ms, preview " + preview.ToString("0.0") + " ms, full plan " +
                              full.ToString("0.0") + " ms");
        }

        // ---- Review of G1 (19 December 2026): failures while writing, stale preparations, tile borders, side roads of several splines ----

        /// <summary>Puts the main road at <paramref name="x"/> metres east and adds the tile east of the first, before the project is opened.</summary>
        private void UseMainRoadAtWithNeighbour(double x)
        {
            mainX = x;
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", x.ToString(System.Globalization.CultureInfo.InvariantCulture), "2", "40", "0", "200", "0", "0", "0",
                "0", "0", "0", "0", "0", "");
            Write("tile_1_0.map", "[version]", "14", "");
            File.Copy(Path.Combine(mapFolder, "tile_0_0.map.terrain"), Path.Combine(mapFolder, "tile_1_0.map.terrain"));
        }

        private static OmsiTileSummary TileOf(OmsiMapSummary summary, int splineId)
        {
            return summary.Tiles.First(tile => tile.Splines.Any(spline => spline.Id == splineId));
        }

        /// <summary>
        /// Replaces the side road the insertion built with a straight one from the port, made of splines of the given lengths joined end to
        /// end; returns the IDs of each road's splines (the road tool splits long roads), from the port outwards.
        /// </summary>
        private List<List<int>> ReplaceSideRoad(OmsiMapSession session, OmsiMapSummary summary, OmsiObjectRecord piece, IEnumerable<int> sideIds, params double[] lengths)
        {
            foreach (var id in sideIds.ToList())
            {
                var holder = TileOf(summary, id);
                Assert.IsTrue(session.DeleteSpline(summary, holder, holder.Splines.Single(candidate => candidate.Id == id)).Succeeded);
            }
            var pieceTile = summary.Tiles.First(tile => tile.Objects.Contains(piece));
            var port = new OmsiJunctionCatalog(root).Ports(pieceTile, piece, summary.TileSizeMeters)[2];
            var radians = port.OutwardHeadingDegrees * Math.PI / 180.0;
            var roads = new List<List<int>>();
            var along = 0.0;
            OmsiSplineEnd join = null;
            foreach (var length in lengths)
            {
                var startX = port.Position.X + Math.Sin(radians) * along;
                var startY = port.Position.Y + Math.Cos(radians) * along;
                var endX = port.Position.X + Math.Sin(radians) * (along + length);
                var endY = port.Position.Y + Math.Cos(radians) * (along + length);
                var made = session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
                {
                    StartX = startX, StartY = startY, StartHeadingDegrees = port.OutwardHeadingDegrees, StartHeight = port.Height,
                    EndX = endX, EndY = endY, EndHeight = port.Height, HeightMode = OmsiRoadHeightMode.Manual
                }, null), SidePath, join, null);
                roads.Add(new List<int>(made.SplineIds));
                along += length;
                join = OmsiSplineEnd.FindFree(summary, endX, endY, 0.05);
                Assert.IsNotNull(join);
            }
            return roads;
        }

        private static string Ttr(int splineId)
        {
            return "-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n   0:\r\n[track_entry]\r\n" + splineId + "\r\n0\r\n0\r\n0\r\n12\r\n0\r\n\r\n";
        }

        /// <summary>Fails with what a reshape that was expected to throw returned instead.</summary>
        private static void Describe(OmsiRoadPieceReshapeResult result)
        {
            Assert.Fail("No failure; the reshape " + (result.Succeeded ? "succeeded" : "was refused: " + result.Problem + string.Join("; ", result.Blockers) +
                                                     string.Join("; ", result.References)));
        }

        /// <summary>The folder of the object file an object change gave the piece.</summary>
        private string FolderOf(object step)
        {
            return Path.GetDirectoryName(OmsiRelativePath.Resolve(root, ((OmsiObjectChange)step).AssetAfter));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFailureAfterThePieceWasWrittenTakesEveryStepBackAndRemovesTheNewFolder(bool afterTheSideRoad)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var assetBefore = piece.AssetPath;
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 75.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            var reached = 0;
            session.ReshapeStepWritten = steps =>
            {
                reached = steps.Count;
                // Right after the piece's file, or after the cut and the piece leading the side road (two or more steps more).
                if (steps.Count == 1 ? !afterTheSideRoad : afterTheSideRoad)
                    throw new IOException("The disk is full.");
            };
            OmsiRollBackFailedException reported = null;
            session.RollBackFailed += failure => reported = failure;

            var thrown = Assert.Throws<IOException>(() => Describe(session.ReshapeRoadPiece(summary, reshape, plan, "Test")));

            Assert.AreEqual("The disk is full.", thrown.Message);
            Assert.That(reached, afterTheSideRoad ? Is.GreaterThanOrEqualTo(3) : Is.EqualTo(1));
            Assert.IsNull(reported);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders(), "the new folder is removed again");
            Assert.AreEqual(assetBefore, piece.AssetPath);
            Assert.IsFalse(reshape.IsSpent, "nothing was put in place");
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void ANewFolderThatCannotBeRemovedAfterAFailureIsNoFailedRollBack()
        {
            // The files are all back; only the folder stays (a file in it is held open), which is not "part of the step in the workspace".
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var assetBefore = piece.AssetPath;
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 75.0);
            FileStream held = null;
            string folder = null;
            session.ReshapeStepWritten = steps =>
            {
                if (steps.Count < 2)
                    return;
                folder = FolderOf(steps[0]);
                held = new FileStream(Directory.GetFiles(folder, "*.sco")[0], FileMode.Open, FileAccess.Read, FileShare.None);
                throw new IOException("The disk is full.");
            };
            OmsiRollBackFailedException reported = null;
            session.RollBackFailed += failure => reported = failure;
            try
            {
                var thrown = Assert.Throws<InvalidOperationException>(() => Describe(session.ReshapeRoadPiece(summary, reshape, plan, "Test")));

                Assert.IsNotInstanceOf<OmsiRollBackFailedException>(thrown);
                Assert.IsFalse(OmsiMapSession.HoldsRollBackFailure(thrown));
                Assert.IsNull(reported);
                StringAssert.StartsWith("The disk is full.", thrown.Message);
                StringAssert.Contains("could not be removed", thrown.Message);
                AssertSame(before, session);
                Assert.AreEqual(assetBefore, piece.AssetPath);
                Assert.IsTrue(Directory.Exists(folder), "the held folder stays; the clean-up on export offers it");
            }
            finally
            {
                held?.Dispose();
            }
        }

        [Test]
        public void AReferenceFoundOnlyWhenCuttingRefusesEvenWhenTheNewFolderCannotBeRemoved()
        {
            // A trip naming the side road appears between the checks and the cut; the refusal stands and the folder is only reported.
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            var assetBefore = piece.AssetPath;
            const string track = @"TTData\Late.ttr";
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 75.0);
            FileStream held = null;
            string folder = null;
            session.ReshapeStepWritten = steps =>
            {
                if (steps.Count != 1)
                    return;
                session.Workspace.Save(track, Encoding.UTF8.GetBytes(Ttr(plan.Lead.SplineId)));
                folder = FolderOf(steps[0]);
                held = new FileStream(Directory.GetFiles(folder, "*.sco")[0], FileMode.Open, FileAccess.Read, FileShare.None);
            };
            try
            {
                var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

                Assert.IsFalse(result.Succeeded);
                Assert.IsTrue(result.References.Any(reference => reference.Kind == "track entry"), string.Join("; ", result.References));
                Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("could not be removed")), string.Join("; ", result.Warnings));
                CollectionAssert.IsEmpty(result.Steps);
                AssertSame(before, session);
                Assert.AreEqual(assetBefore, piece.AssetPath);
                Assert.IsTrue(Directory.Exists(folder));
            }
            finally
            {
                held?.Dispose();
            }
        }

        [Test]
        public void WhileAChronoVariantIsEditedNothingIsWritten()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 75.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            var variant = session.CreateChronoVariant("Edit", new DateTime(1993, 5, 1), null);
            var variants = OmsiChrono.ReadVariants(session.Workspace);
            OmsiChrono.Overlay(session.Read(), session.Workspace, variants.FindAll(v => v.IsActiveOn(variant.FirstDay ?? DateTime.Today)), out var report);
            session.EditChronoVariant(report.Variants.Single(v => v.Name == variant.Name), report);
            var before = Snapshot(session);
            var folders = MadeFolders();
            var writes = session.Workspace.WriteCount;

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsFalse(result.Succeeded);
            StringAssert.Contains("chrono variant", result.Problem);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
            Assert.AreEqual(writes, session.Workspace.WriteCount, "nothing is saved");
        }

        [Test]
        public void APortAndASideRoadInTheNeighbouringTileAreFoundAndLedAcrossTheBorder()
        {
            // The piece stands near the east edge of tile 0 0; its port, the side road and the cut lie in tile 1 0.
            UseMainRoadAtWithNeighbour(290.0);
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            Assert.IsTrue(summary.Tiles.Single(tile => tile.X == 0).Objects.Contains(piece));
            var before = Snapshot(session, "tile_1_0.map", "tile_1_0.map.terrain");
            var reshape = Prepare(summary, piece);
            Assert.Greater(reshape.Port.Position.X, summary.TileSizeMeters, "the port lies in the tile east of the piece");
            Assert.IsNotNull(reshape.SideEnd, "the side road is found across the tile border");
            Assert.AreEqual(inserted.SideRoad.SplineIds[0], reshape.SideEnd.Spline.Id);
            CollectionAssert.IsEmpty(reshape.Warnings);

            var plan = reshape.Plan(null, 75.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.Greater(plan.Lead.Cut.X, summary.TileSizeMeters, "the cut lies in the tile east of the piece");
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            var tile = summary.Tiles.Single(candidate => candidate.X == 0);
            var catalog = new OmsiJunctionCatalog(root);
            foreach (var check in OmsiJunctionCatalog.Check(summary, catalog.Ports(tile, piece, summary.TileSizeMeters)))
            {
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
                Assert.Less(check.HeadingOffsetDegrees, 0.01, check.Message);
            }
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [TestCase(-2.0)]
        [TestCase(0.0)]
        [TestCase(1.0)]
        public void ASideRoadOfSeveralSplinesIsCutOnTheSplineOrJointTheCutFallsOn(double firstAgainstCut)
        {
            // The side road from the port: a first spline ending 2 m before the cut, at it or 1 m beyond it, then the rest.
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            var single = ReplaceSideRoad(session, summary, piece, inserted.SideRoad.SplineIds, 150.0).SelectMany(road => road);
            var cut = Prepare(summary, piece).Plan(null, 65.0).CutMeters;
            Assert.Greater(cut, 5.0);
            var ids = ReplaceSideRoad(session, summary, piece, single, cut + firstAgainstCut, 150.0 - cut - firstAgainstCut);
            Assert.AreEqual(1, ids[0].Count, "the first road is one spline");
            AssertPortsMet(summary, piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            Assert.AreEqual(ids[0][0], reshape.SideEnd.Spline.Id);

            var plan = reshape.Plan(null, 65.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            // The cut is looked for along the road anew; it may move a little where the road has a joint.
            Assert.AreEqual(cut, plan.CutMeters, 1.0);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            AssertPortsMet(summary, piece);
            // The part before the cut goes with the ID of the spline it was split from; a spline wholly beyond the cut stays as it is.
            Assert.IsFalse(summary.Tiles.Any(tile => tile.Splines.Any(spline => spline.Id == ids[0][0])));
            Assert.AreEqual(plan.CutMeters <= cut + firstAgainstCut + 1e-6, summary.Tiles.Any(tile => tile.Splines.Any(spline => spline.Id == ids[1][0])));
            var after = Snapshot(session);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
            Redo(session, summary, result.Steps);
            AssertSame(after, session);
        }

        [TestCase(-2.0, true)]
        [TestCase(1.0, false)]
        public void ATripOnTheSplineTheCutFallsOnBlocksEvenWhereItKeepsThatSplinesFarPart(double firstAgainstCut, bool blocks)
        {
            // Strict as the arm handles of a star junction: a trip naming the spline that is cut blocks, though it would only use the part
            // beyond the cut; one naming a spline beyond the cut does not.
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            var single = ReplaceSideRoad(session, summary, piece, inserted.SideRoad.SplineIds, 150.0).SelectMany(road => road);
            var cut = Prepare(summary, piece).Plan(null, 65.0).CutMeters;
            var ids = ReplaceSideRoad(session, summary, piece, single, cut + firstAgainstCut, 150.0 - cut - firstAgainstCut);
            const string track = @"TTData\Line1.ttr";
            session.Workspace.Save(track, Encoding.UTF8.GetBytes(Ttr(ids[1][0])));
            var before = Snapshot(session, track);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 65.0);
            Assert.IsTrue(plan.CanApply, plan.Problem);

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            if (blocks)
            {
                Assert.IsFalse(result.Succeeded);
                Assert.IsTrue(result.References.Any(reference => reference.Kind == "track entry"), string.Join("; ", result.References));
                AssertSame(before, session);
                Assert.AreEqual(folders, MadeFolders());
            }
            else
            {
                Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.References) + " cut " + cut + " / " + plan.CutMeters);
                CollectionAssert.AreEqual(before[track], session.Workspace.ReadAllBytes(track), "the trip beyond the cut stays as it is");
            }
        }

        [Test]
        public void APreparationGoesStaleWhenThePieceMovesOrItsSideRoadChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            var tile = summary.Tiles[0];

            // The side road split since it was prepared: it is shorter at the port now.
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(null, 75.0);
            var side = tile.Splines.Single(spline => spline.Id == reshape.SideEnd.Spline.Id);
            var split = session.SplitSpline(summary, tile, side, side.LengthMeters / 2.0);
            Assert.IsTrue(split.Succeeded, string.Join("; ", split.Blockers));
            var before = Snapshot(session);
            var folders = MadeFolders();
            var stale = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsFalse(stale.Succeeded);
            StringAssert.Contains("prepare it again", stale.Problem);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());

            // The piece moved since it was prepared.
            reshape = Prepare(summary, piece);
            plan = reshape.Plan(null, 75.0);
            var moved = session.UpdateObjectsFollowingRoads(summary,
                new[] { new OmsiObjectValueEdit(tile, piece, piece.LocalX + 1.0, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees) });
            Assert.IsNotNull(moved);
            before = Snapshot(session);
            stale = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsFalse(stale.Succeeded);
            StringAssert.Contains("prepare it again", stale.Problem);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
        }

        [Test]
        public void APreparationIsNotPutInPlaceAgainAfterUndoAndOneBoundToTheWorkspaceGoesStaleWithAnyWrite()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var used = Prepare(summary, piece);
            var bound = session.PrepareRoadPieceReshape(summary, summary.Tiles[0], piece, ReadInstalled);
            Assert.IsTrue(bound.CanReshape, bound.Problem);
            var boundPlan = bound.Plan(null, 70.0);
            var other = Prepare(summary, piece);
            var otherPlan = other.Plan(null, 70.0);
            var plan = used.Plan(null, 75.0);
            var result = session.ReshapeRoadPiece(summary, used, plan, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem);
            Assert.IsTrue(used.IsSpent);

            // Undone, the map is as it was when both were prepared; still neither is put in place.
            Undo(session, summary, result.Steps);
            var before = Snapshot(session);
            var folders = MadeFolders();
            foreach (var attempt in new[]
                     {
                         session.ReshapeRoadPiece(summary, used, plan, "Test"), session.ReshapeRoadPiece(summary, used, used.Plan(null, 70.0), "Test"),
                         session.ReshapeRoadPiece(summary, bound, boundPlan, "Test"),
                         // Not bound to the workspace and never used, but its side road's record was read anew by the undo.
                         session.ReshapeRoadPiece(summary, other, otherPlan, "Test")
                     })
            {
                Assert.IsFalse(attempt.Succeeded);
                StringAssert.Contains("prepare it again", attempt.Problem);
            }
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());

            // Prepared again through the session, it is put in place; any write in between makes it stale.
            var fresh = session.PrepareRoadPieceReshape(summary, summary.Tiles[0], piece, ReadInstalled);
            session.Workspace.Save(@"TTData\Note.ttr", Encoding.UTF8.GetBytes("x"));
            Assert.IsFalse(session.ReshapeRoadPiece(summary, fresh, fresh.Plan(null, 70.0), "Test").Succeeded);
            fresh = session.PrepareRoadPieceReshape(summary, summary.Tiles[0], piece, ReadInstalled);
            Assert.IsTrue(session.ReshapeRoadPiece(summary, fresh, fresh.Plan(null, 70.0), "Test").Succeeded);
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void AFixedArmLengthStaysWhenItIsLongEnoughAndIsLengthenedWithAWarningWhenNot()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var tile = summary.Tiles[0];
            // The arm fixed at the length the automatic arm has now: the port stays where it is.
            var stored = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            var automatic = OmsiRoadPieceEditing.BuildStored(stored, ReadInstalled).Layout.Arm.Length;
            var edit = OmsiRoadPieceEditing.Plan(stored, definition => definition.Mouths[0].ArmLength = automatic, ReadInstalled);
            Assert.IsNull(edit.Problem, edit.Problem);
            Assert.IsTrue(session.RebuildRoadPiece(summary, tile, piece, edit.Model, "Test").Succeeded);
            AssertPortsMet(summary, piece);
            var reshape = Prepare(summary, piece);
            Assert.AreEqual(automatic, reshape.Stored.Mouths[0].ArmLength.Value, 1e-9);
            var limits = reshape.AngleLimits();

            OmsiRoadPieceReshapePlan lengthened = null, kept = null;
            for (var angle = Math.Ceiling(limits.MinimumDegrees); angle <= limits.MaximumDegrees; angle += 1.0)
            {
                if (Math.Abs(angle - 60.0) < 1e-9)
                    continue;
                var candidate = reshape.Plan(null, angle);
                if (!candidate.CanApply)
                    continue;
                if (candidate.ArmLengthened)
                    lengthened = lengthened ?? candidate;
                else
                    kept = kept ?? candidate;
            }

            Assert.IsNotNull(lengthened, "some angle needs a longer arm than the fixed one");
            Assert.Greater(lengthened.ArmLength, automatic);
            Assert.IsTrue(lengthened.Warnings.Any(warning => warning.Contains("lengthened")), string.Join("; ", lengthened.Warnings));
            Assert.AreEqual(lengthened.ArmLength, lengthened.Edited.Mouths[0].ArmLength.Value, 1e-9, "the longer arm is fixed in the new file");
            if (kept != null)
                Assert.AreEqual(automatic, kept.Edited.Mouths[0].ArmLength.Value, 1e-9, "a fixed arm long enough stays as it is");
            var result = session.ReshapeRoadPiece(summary, reshape, lengthened, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            Assert.AreEqual(lengthened.ArmLength, OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)).Mouths[0].ArmLength.Value, 1e-6);
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void SeveralFreeRoadEndsOnThePortAreReportedAndTheNearestIsLed()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            var piece = inserted.Piece;
            var port = new OmsiJunctionCatalog(root).Ports(summary.Tiles[0], piece, summary.TileSizeMeters)[2];
            // A second road starting 0.3 m beside the port, leaving it outwards.
            var heading = port.OutwardHeadingDegrees;
            var across = (heading + 90.0) * Math.PI / 180.0;
            var startX = port.Position.X + Math.Sin(across) * 0.3;
            var startY = port.Position.Y + Math.Cos(across) * 0.3;
            var radians = heading * Math.PI / 180.0;
            session.CreateRoad(summary, OmsiRoadPlanner.Plan(new OmsiRoadRequest
            {
                StartX = startX, StartY = startY, StartHeadingDegrees = heading, StartHeight = port.Height,
                EndX = startX + Math.Sin(radians) * 40.0, EndY = startY + Math.Cos(radians) * 40.0, EndHeight = port.Height, HeightMode = OmsiRoadHeightMode.Manual
            }, null), SidePath, null, null);

            var reshape = Prepare(summary, piece);

            Assert.AreEqual(inserted.SideRoad.SplineIds[0], reshape.SideEnd.Spline.Id, "the nearest end is the side road joined to the port");
            Assert.IsTrue(reshape.Warnings.Any(warning => warning.StartsWith("2 free road ends meet the port")), string.Join("; ", reshape.Warnings));
            Assert.IsTrue(reshape.Plan(null, 75.0).Warnings.Any(warning => warning.StartsWith("2 free road ends")));
        }

        [Test]
        public void WhenThePlacedAngleItselfNoLongerLaysOutTheLimitsHoldTheHandleAtIt()
        {
            // The side road's profile became much wider in the installation since the piece was made: its corners no longer fit at all.
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var wide = Sli("walk 4.9 | drive 5 back | drive 5 back | drive 5 | drive 5 | walk 4.9");
            var reshape = OmsiRoadPieceReshape.Prepare(summary, summary.Tiles[0], piece,
                path => string.Equals(path, SidePath, StringComparison.OrdinalIgnoreCase) ? wide : ReadInstalled(path));
            Assert.IsTrue(reshape.CanReshape, reshape.Problem);

            var limits = reshape.AngleLimits();

            Assert.IsFalse(limits.PlacedAngleLaysOut);
            Assert.AreEqual(60.0, limits.MinimumDegrees, 1e-9);
            Assert.AreEqual(60.0, limits.MaximumDegrees, 1e-9);
            Assert.AreEqual(60.0, limits.Clamp(75.0), 1e-9);
            Assert.IsTrue(reshape.Plan(null, 60.0).IsUnchanged, "the placed angle is no change");
            Assert.IsTrue(Prepare(summary, piece).AngleLimits().PlacedAngleLaysOut);
        }

        [TestCase(20.0)]
        [TestCase(30.0)]
        public void HowLongTheAngleLimitsTakeOnALongPiece(double angle)
        {
            // An acute insertion makes a long piece (30°: 65 m) whose limits span far: the coarse search with halving needs far fewer layouts
            // than whole degrees, and finds the same limits to within the precision.
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, angle).Piece;
            var fine = Prepare(summary, piece);
            fine.SearchLimits(5.0);
            fine = Prepare(summary, piece);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var byDegree = fine.SearchLimits(1.0);
            var byDegreeTime = watch.Elapsed.TotalMilliseconds;
            var byDegreeLayouts = fine.LayoutCount;
            var coarse = Prepare(summary, piece);
            watch.Restart();
            var limits = coarse.AngleLimits();
            var coarseTime = watch.Elapsed.TotalMilliseconds;
            var coarseLayouts = coarse.LayoutCount;

            Assert.IsTrue(limits.PlacedAngleLaysOut);
            Assert.AreEqual(byDegree.MinimumDegrees, limits.MinimumDegrees, OmsiRoadPieceReshape.AngleLimitPrecision + 1e-9);
            Assert.AreEqual(byDegree.MaximumDegrees, limits.MaximumDegrees, OmsiRoadPieceReshape.AngleLimitPrecision + 1e-9);
            Assert.Less(coarseLayouts, byDegreeLayouts);
            Console.WriteLine("Angle limits of a " + angle.ToString("0") + "° piece (" + (fine.Stored.EndStation - fine.Stored.StartStation).ToString("0.0") + " m): " +
                              limits.MinimumDegrees.ToString("0.0") + "°–" + limits.MaximumDegrees.ToString("0.0") + "°, in steps of 5° " + coarseLayouts + " layouts " +
                              coarseTime.ToString("0.0") + " ms, by whole degrees " + byDegreeLayouts + " layouts " + byDegreeTime.ToString("0.0") + " ms");
        }
    }
}
