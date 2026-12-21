using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Moving the mouth of a placed road piece along it (ADR 106, G2): the piece's ends stay, the object moves and turns along the main road
    /// as inserting the piece at the new station would place it, the side road is led to the new port, all as one undo step; the limits, the
    /// refusals, the free marking points, and the reserve the insertion now leaves past the corners (owner's decision 1b).
    /// </summary>
    public sealed class OmsiRoadPieceStationTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const int MainId = 10;
        private const double MouthAlong = 100.0;

        private string root;
        private string mapFolder;
        private double mainY;

        [SetUp]
        public void CreateMap()
        {
            // NUnit runs every test of a fixture on the same instance: a field a test changes must be set again here.
            mainY = 40.0;
            root = Path.Combine(Path.GetTempPath(), "mapforge-station-" + Guid.NewGuid().ToString("N"));
            mapFolder = Path.Combine(root, "maps", "Stationville");
            Directory.CreateDirectory(mapFolder);
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "");
            // The main road: 200 m north from 100, 40 at 2 m.
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 100.0, 40.0, 200.0, 0.0), "");
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), FlatTerrain());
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

        private static byte[] FlatTerrain()
        {
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var index = 0; index < OmsiTerrain.Resolution * OmsiTerrain.Resolution; index++)
                Buffer.BlockCopy(BitConverter.GetBytes(1.9f), 0, terrain, 4 + index * 4, 4);
            return terrain;
        }

        /// <summary>
        /// A [spline] of the main profile starting at 2 m, with its neighbours and chain offset, as the lines of a tile file: by default straight,
        /// level and heading north; otherwise with the heading, radius and an even gradient (percent) given.
        /// </summary>
        private static string Spline(int id, int previous, int next, double x, double y, double length, double chain, double heading = 0.0, double radius = 0.0,
            double gradient = 0.0)
        {
            return string.Join("\r\n", "[spline]", "0", MainPath, Int(id), Int(previous), Int(next), Number(x), "2", Number(y), Number(heading), Number(length),
                Number(radius), Number(gradient), Number(gradient), "0", "0", "0", "0", Number(chain));
        }

        private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
        private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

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
            return OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Station.omproj"));
        }

        /// <summary>Plans a piece <paramref name="along"/> metres along spline <paramref name="splineId"/> whose side road leaves to the right at <paramref name="angle"/>.</summary>
        private OmsiRoadPieceInsertionPlan PlanInsertion(OmsiMapSummary summary, double angle, double along, int splineId = MainId)
        {
            var tile = summary.Tiles.First(candidate => candidate.Splines.Any(spline => spline.Id == splineId));
            var spline = tile.Splines.Single(candidate => candidate.Id == splineId);
            OmsiMapGeometry.GetLocalFrameAt(spline, along, out var centre, out var heading);
            var mouth = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, centre.X, centre.Y, summary.TileSizeMeters);
            var radians = heading + angle * Math.PI / 180.0;
            return OmsiRoadPieceInsertion.Plan(summary, tile, spline, along, mouth.X + Math.Sin(radians) * 150.0, mouth.Y + Math.Cos(radians) * 150.0, 2.0, SidePath,
                ReadInstalled, "Test piece");
        }

        private static OmsiRoadPieceInsertionResult Insert(OmsiMapSession session, OmsiMapSummary summary, OmsiRoadPieceInsertionPlan plan, double sideLength = 140.0)
        {
            Assert.IsTrue(plan.CanInsert, plan.Problem);
            var radians = plan.PortHeadingDegrees * Math.PI / 180.0;
            var endX = plan.PortPosition.X + Math.Sin(radians) * sideLength;
            var endY = plan.PortPosition.Y + Math.Cos(radians) * sideLength;
            var inserted = session.InsertRoadPiece(summary, plan, "Test",
                new OmsiRoadRequest { EndX = endX, EndY = endY, EndHeight = 2.0, HeightMode = OmsiRoadHeightMode.Manual });
            Assert.IsTrue(inserted.Succeeded, inserted.Problem + string.Join("; ", inserted.Blockers));
            return inserted;
        }

        private OmsiRoadPieceInsertionResult Insert(OmsiMapSession session, OmsiMapSummary summary, double angle)
        {
            return Insert(session, summary, PlanInsertion(summary, angle, MouthAlong));
        }

        private static OmsiTileSummary TileOf(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            return summary.Tiles.First(tile => tile.Objects.Contains(piece));
        }

        private OmsiRoadPieceReshape Prepare(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            var reshape = OmsiRoadPieceReshape.Prepare(summary, TileOf(summary, piece), piece, ReadInstalled);
            Assert.IsTrue(reshape.CanReshape, reshape.Problem);
            return reshape;
        }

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

        private int MadeFolders()
        {
            var store = Path.Combine(root, OmsiGeneratedObjectStore.Folder);
            return Directory.Exists(store) ? Directory.GetDirectories(store, "*", SearchOption.AllDirectories).Length : 0;
        }

        private List<OmsiJunctionPort> Ports(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            return new OmsiJunctionCatalog(root).Ports(TileOf(summary, piece), piece, summary.TileSizeMeters);
        }

        /// <summary>All three connection points of the piece meet their spline ends exactly: no open end at the piece's start, end or port.</summary>
        private void AssertPortsMet(OmsiMapSummary summary, OmsiObjectRecord piece)
        {
            var checks = OmsiJunctionCatalog.Check(summary, Ports(summary, piece));
            Assert.AreEqual(3, checks.Count);
            foreach (var check in checks)
            {
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
                Assert.Less(Math.Abs(check.HeightOffsetMeters), 1e-3, check.Message);
                Assert.Less(check.HeadingOffsetDegrees, 0.01, check.Message);
            }
            var model = OmsiRoadPieceEditing.BuildStored(OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)), ReadInstalled);
            CollectionAssert.IsEmpty(OmsiRoadPieceEditing.CheckPorts(model, piece, TileOf(summary, piece).Splines));
        }

        private static double[] Pose(OmsiObjectRecord piece)
        {
            return new[] { piece.LocalX, piece.LocalY, piece.Height, piece.HeadingDegrees, piece.PitchDegrees, piece.BankDegrees };
        }

        private static void AssertPose(double[] expected, OmsiObjectRecord piece, double tolerance, string label)
        {
            var actual = Pose(piece);
            for (var index = 0; index < expected.Length; index++)
                Assert.AreEqual(expected[index], actual[index], tolerance, label + " [" + index + "]");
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

        private static void AssertSamePoint(OmsiMapPoint expected, OmsiMapPoint actual, double tolerance, string label)
        {
            Assert.AreEqual(expected.X, actual.X, tolerance, label + " (east)");
            Assert.AreEqual(expected.Y, actual.Y, tolerance, label + " (north)");
        }

        // ---- Moving the mouth ----

        [TestCase(60.0, 4.0)]
        [TestCase(60.0, -4.0)]
        [TestCase(90.0, 5.5)]
        [TestCase(90.0, -5.5)]
        [TestCase(120.0, 3.0)]
        public void MovingTheMouthPlacesObjectAndPortAsInsertingAtTheNewStationKeepsTheEndsAndUndoRestoresEveryFile(double angle, double shift)
        {
            var session = OpenProject();
            var summary = session.Read();
            // What inserting the piece at the new station would give, planned on the road before anything is inserted.
            var expected = PlanInsertion(summary, angle, MouthAlong + shift);
            Assert.IsTrue(expected.CanInsert, expected.Problem);
            var inserted = Insert(session, summary, angle);
            var piece = inserted.Piece;
            var placedPose = Pose(piece);
            var endsBefore = Ports(summary, piece);
            AssertPortsMet(summary, piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            var label = angle + "°, " + shift + " m";

            var plan = reshape.Plan(reshape.Station + shift, null);

            Assert.IsTrue(plan.CanApply, label + ": " + plan.Problem);
            Assert.IsTrue(plan.ObjectMoves, label);
            Assert.AreEqual(shift, plan.StationShiftMeters, 1e-9, label);
            Assert.AreEqual(reshape.Station + shift, plan.Station, 1e-9, label);
            // The object where the insertion at the new station puts it, to the centimetre.
            Assert.AreEqual(expected.LocalX, plan.LocalX, 0.01, label + ": east");
            Assert.AreEqual(expected.LocalY, plan.LocalY, 0.01, label + ": north");
            Assert.AreEqual(expected.Height, plan.Height, 0.01, label + ": height");
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(expected.HeadingDegrees - plan.HeadingDegrees), 0.01, label + ": heading");
            Assert.AreEqual(0.0, plan.PitchDegrees, 1e-9);
            Assert.AreEqual(0.0, plan.BankDegrees, 1e-9);
            // The port too, in world metres.
            AssertSamePoint(expected.PortPosition, plan.Port.Position, 0.01, label + ": port");
            Assert.AreEqual(expected.PortHeight, plan.Port.Height, 0.01, label + ": port height");
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(expected.PortHeadingDegrees - plan.Port.OutwardHeadingDegrees), 0.01, label + ": port heading");
            var dx = plan.Port.Position.X - reshape.Port.Position.X;
            var dy = plan.Port.Position.Y - reshape.Port.Position.Y;
            Assert.AreEqual(Math.Sqrt(dx * dx + dy * dy), plan.PortShiftMeters, 0.01, label + ": the port moves by the shift in world metres");
            Assert.AreEqual(Math.Abs(shift), plan.PortShiftMeters, 0.05, label + ": on a straight road the port moves as far as the mouth");
            Assert.IsNotNull(plan.Lead, label);
            // The preview finds the same place, and draws the layout where the object will stand.
            var preview = reshape.PlanPreview(reshape.Station + shift, null);
            Assert.IsFalse(preview.HasErrors, preview.Problem);
            Assert.AreEqual(plan.LocalX, preview.LocalX, 1e-9);
            Assert.AreEqual(plan.HeadingDegrees, preview.HeadingDegrees, 1e-9);
            AssertSamePoint(plan.Port.Position, preview.ToWorld(preview.Layout.Arm.Port), 1e-6, label + ": the preview's arm port");

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(result.Succeeded, label + ": " + result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            Assert.AreSame(result.Change, result.Steps[0]);
            AssertPose(new[] { plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees, plan.PitchDegrees, plan.BankDegrees }, piece, 1e-3, label + ": moved");
            var written = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            Assert.AreEqual(reshape.Station + shift, written.Mouths[0].Station, 1e-3, label);
            Assert.AreEqual(angle, written.Mouths[0].AngleDegrees, 1e-9, label);
            Assert.AreEqual(reshape.Stored.StartStation, written.StartStation, 1e-9, label);
            Assert.AreEqual(reshape.Stored.EndStation, written.EndStation, 1e-9, label);
            // The piece's ends stay where they were on the main road; every connection point meets its road.
            var endsAfter = Ports(summary, piece);
            for (var index = 0; index < 2; index++)
            {
                AssertSamePoint(endsBefore[index].Position, endsAfter[index].Position, 1e-3, label + ": end " + index);
                Assert.AreEqual(endsBefore[index].Height, endsAfter[index].Height, 1e-3, label + ": end " + index);
                Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(endsBefore[index].OutwardHeadingDegrees - endsAfter[index].OutwardHeadingDegrees), 0.01, label);
            }
            AssertSamePoint(plan.Port.Position, endsAfter[2].Position, 1e-3, label + ": port written");
            AssertPortsMet(summary, piece);
            var after = Snapshot(session);

            Undo(session, summary, result.Steps);
            AssertSame(before, session);
            AssertPose(placedPose, piece, 0.0, label + ": undone");
            Assert.AreEqual(inserted.AssetPath, piece.AssetPath);
            AssertPortsMet(summary, piece);

            Redo(session, summary, result.Steps);
            AssertSame(after, session);
            AssertPose(new[] { plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees, plan.PitchDegrees, plan.BankDegrees }, piece, 1e-3, label + ": redone");
            AssertPortsMet(summary, piece);
        }

        // The main road starts at 150, 150 with this heading, radius (positive turns right) and gradient; the mouth lies 70 m along it.
        [TestCase(37.0, 0.0, 0.0, 5.0)]
        [TestCase(37.0, 250.0, 0.0, 5.0)]
        [TestCase(37.0, 250.0, 0.0, -5.0)]
        [TestCase(300.0, -250.0, 2.0, 5.0)]
        [TestCase(300.0, -250.0, 2.0, -5.0)]
        public void OnATurnedCurvedOrClimbingRoadTheObjectMovesAndTurnsAsInsertingAtTheNewStation(double heading, double radius, double gradient, double shift)
        {
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 150.0, 150.0, 140.0, 0.0, heading, radius, gradient), "");
            var session = OpenProject();
            var summary = session.Read();
            var expected = PlanInsertion(summary, 90.0, 70.0 + shift);
            Assert.IsTrue(expected.CanInsert, expected.Problem);
            var piece = Insert(session, summary, PlanInsertion(summary, 90.0, 70.0), 50.0).Piece;
            var endsBefore = Ports(summary, piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            var label = heading + "°, radius " + radius + " m, " + gradient + " %, " + shift + " m";

            var plan = reshape.Plan(reshape.Station + shift, null);

            Assert.IsTrue(plan.CanApply, label + ": " + plan.Problem);
            Assert.AreEqual(expected.LocalX, plan.LocalX, 0.01, label + ": east");
            Assert.AreEqual(expected.LocalY, plan.LocalY, 0.01, label + ": north");
            Assert.AreEqual(expected.Height, plan.Height, 0.01, label + ": height");
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(expected.HeadingDegrees - plan.HeadingDegrees), 0.01, label + ": heading");
            if (Math.Abs(radius) > 0.0)
                Assert.Greater(Math.Abs(OmsiRoadPlanner.Normalize(plan.HeadingDegrees - piece.HeadingDegrees)), 0.5, label + ": on a curve the object turns");
            if (Math.Abs(gradient) > 0.0)
                Assert.Greater(Math.Abs(plan.Height - piece.Height), 0.05, label + ": on a gradient the object climbs or sinks");
            AssertSamePoint(expected.PortPosition, plan.Port.Position, 0.01, label + ": port");
            Assert.AreEqual(expected.PortHeight, plan.Port.Height, 0.01, label + ": port height");
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(expected.PortHeadingDegrees - plan.Port.OutwardHeadingDegrees), 0.01, label + ": port heading");
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsTrue(result.Succeeded, label + ": " + result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            var endsAfter = Ports(summary, piece);
            for (var index = 0; index < 2; index++)
            {
                AssertSamePoint(endsBefore[index].Position, endsAfter[index].Position, 1e-3, label + ": end " + index);
                Assert.AreEqual(endsBefore[index].Height, endsAfter[index].Height, 1e-3, label + ": end " + index);
            }
            AssertPortsMet(summary, piece);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void StationAndAngleChangeTogetherAsInsertingWithBoth()
        {
            var session = OpenProject();
            var summary = session.Read();
            var expected = PlanInsertion(summary, 70.0, MouthAlong + 4.0);
            Assert.IsTrue(expected.CanInsert, expected.Problem);
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(reshape.Station + 4.0, 70.0);

            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsTrue(plan.ObjectMoves);
            Assert.AreEqual(10.0, plan.PortTurnDegrees, 1e-6);
            Assert.AreEqual(expected.LocalX, plan.LocalX, 0.01);
            Assert.AreEqual(expected.LocalY, plan.LocalY, 0.01);
            AssertSamePoint(expected.PortPosition, plan.Port.Position, 0.01, "port");
            Assert.AreEqual(0.0, OmsiRoadPlanner.Normalize(expected.PortHeadingDegrees - plan.Port.OutwardHeadingDegrees), 0.01);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            var written = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            Assert.AreEqual(70.0, written.Mouths[0].AngleDegrees, 1e-9);
            Assert.AreEqual(reshape.Station + 4.0, written.Mouths[0].Station, 1e-3);
            AssertPortsMet(summary, piece);
            // Prepared again, it goes on from where it is now.
            var next = Prepare(summary, piece);
            Assert.AreEqual(reshape.Station + 4.0, next.Station, 1e-3);
            Assert.IsTrue(next.Plan(next.Station - 4.0, 60.0).CanApply);
        }

        [Test]
        public void AnAngleChangeAloneLeavesTheObjectWhereItStands()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(null, 70.0);
            var same = reshape.Plan(reshape.Station, 70.0);

            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsFalse(plan.ObjectMoves);
            Assert.AreEqual(0.0, plan.StationShiftMeters);
            CollectionAssert.AreEqual(Pose(piece), new[] { plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees, plan.PitchDegrees, plan.BankDegrees });
            Assert.IsFalse(same.ObjectMoves);
            Assert.AreEqual(plan.Port.Position.X, same.Port.Position.X, 1e-9);
            Assert.IsTrue(reshape.Plan(reshape.Station, null).IsUnchanged, "the placed station and angle are no change");
        }

        [Test]
        public void APieceWithoutASideRoadMovesItsMouthAloneInOneStep()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 90.0);
            var tile = summary.Tiles[0];
            foreach (var id in inserted.SideRoad.SplineIds)
                Assert.IsTrue(session.DeleteSpline(summary, tile, tile.Splines.Single(candidate => candidate.Id == id)).Succeeded);
            var piece = inserted.Piece;
            var placedPose = Pose(piece);
            var before = Snapshot(session);
            var reshape = Prepare(summary, piece);
            Assert.IsNull(reshape.SideEnd);

            var plan = reshape.Plan(reshape.Station - 3.0, null);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsNull(plan.Lead);
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers));
            Assert.AreEqual(1, result.Steps.Count);
            Assert.AreEqual(placedPose[1] - 3.0, piece.LocalY, 0.01, "the object moves 3 m back along the road heading north");
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
            AssertPose(placedPose, piece, 0.0, "undone");
        }

        // ---- Limits and refusals ----

        [Test]
        public void TheStationLimitsLeaveTheReserveAndAreFoundAgainForAnotherAngle()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);
            var length = reshape.Stored.Length;
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var limits = reshape.StationLimits();
            var time = watch.Elapsed.TotalMilliseconds;
            var layouts = reshape.LayoutCount;

            Assert.IsTrue(limits.PlacedStationLaysOut);
            Assert.AreEqual(60.0, limits.AngleDegrees, 1e-9);
            // The insertion left 8 m past either corner; the corners themselves need some of it (the layout keeps them off the piece's ends).
            Assert.Less(limits.MinimumStation, reshape.Station - 4.0);
            Assert.Greater(limits.MaximumStation, reshape.Station + 4.0);
            Assert.Greater(limits.MinimumStation, 0.0);
            Assert.Less(limits.MaximumStation, length);
            Assert.AreEqual(limits.MinimumStation, limits.Clamp(0.0), 1e-9);
            Assert.AreEqual(limits.MaximumStation, limits.Clamp(length), 1e-9);
            Assert.AreEqual(reshape.Station, limits.Clamp(reshape.Station), 1e-9);
            foreach (var direction in new[] { -1.0, 1.0 })
            {
                var limit = direction < 0.0 ? limits.MinimumStation : limits.MaximumStation;
                Assert.IsFalse(reshape.PlanPreview(limit, null).HasErrors, limit + " m");
                var beyond = limit + direction * 2.0 * OmsiRoadPieceReshape.StationLimitPrecision;
                var refused = reshape.PlanPreview(beyond, null);
                Assert.AreEqual(OmsiRoadPieceReshapeProblem.CannotLayOut, refused.ProblemKind, beyond + " m: " + refused.Problem);
                StringAssert.Contains("with the mouth at", refused.Problem);
                Assert.IsFalse(refused.ObjectMoves);
                Assert.AreEqual(piece.LocalY + (beyond - reshape.Station), refused.LocalY, 0.01, "a refused outline is still drawn where the object would stand");
            }
            Assert.AreSame(limits, reshape.StationLimits(), "worked out once");
            Assert.AreSame(limits, reshape.StationLimits(60.0), "the placed angle is the same angle");
            var other = reshape.StationLimits(70.0);
            Assert.AreNotSame(limits, other, "another angle has limits of its own");
            Assert.AreEqual(70.0, other.AngleDegrees, 1e-9);
            Assert.IsTrue(other.PlacedStationLaysOut);
            Assert.IsFalse(reshape.PlanPreview(other.MinimumStation, 70.0).HasErrors);
            Assert.IsFalse(reshape.PlanPreview(other.MaximumStation, 70.0).HasErrors);
            Assert.IsNull(reshape.StationLimits(10.0), "an angle outside 20° to 160° has no limits");
            Console.WriteLine("Station limits of a 60° piece (" + length.ToString("0.0") + " m, mouth at " + reshape.Station.ToString("0.00") + " m): " +
                              limits.MinimumStation.ToString("0.00") + "–" + limits.MaximumStation.ToString("0.00") + " m, " + layouts + " layouts in " +
                              time.ToString("0.0") + " ms");
        }

        [Test]
        public void AnAngleBeyondItsLimitsAtThePlacedStationHoldsTheStationHandle()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);
            var angleLimits = reshape.AngleLimits();
            Assert.Greater(angleLimits.MinimumDegrees, OmsiRoadPieceMouth.MinimumAngle, "a 60° piece does not reach 20°");

            var limits = reshape.StationLimits(OmsiRoadPieceMouth.MinimumAngle);

            Assert.IsFalse(limits.PlacedStationLaysOut);
            Assert.AreEqual(reshape.Station, limits.MinimumStation, 1e-9);
            Assert.AreEqual(reshape.Station, limits.MaximumStation, 1e-9);
        }

        [TestCase(0.0)]
        [TestCase(-3.0)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void AStationOutsideThePieceIsRefusedAndNothingChanges(double station)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);

            foreach (var asked in new[] { station, double.IsNaN(station) || double.IsInfinity(station) ? station : reshape.Stored.Length - station })
            {
                var preview = reshape.PlanPreview(asked, null);
                var plan = reshape.Plan(asked, null);
                var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

                Assert.AreEqual(OmsiRoadPieceReshapeProblem.StationOutOfRange, preview.ProblemKind, asked + " m");
                Assert.AreEqual(OmsiRoadPieceReshapeProblem.StationOutOfRange, plan.ProblemKind, asked + " m");
                Assert.AreEqual(OmsiRoadPieceEditing.Format(asked), plan.ProblemDetail);
                Assert.IsFalse(result.Succeeded);
                Assert.AreEqual(plan.Problem, result.Problem);
            }
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
        }

        [Test]
        public void AMouthMovedSoFarThatTheObjectWouldChangeItsTileIsRefusedAndNothingIsWritten()
        {
            // The main road runs north across the border of tiles 0 0 and 0 1; the mouth lies 1.5 m before the border.
            mainY = 198.5;
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "0", "1", "tile_0_1.map", "");
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 100.0, mainY, 200.0, 0.0), "");
            Write("tile_0_1.map", "[version]", "14", "");
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_1.map.terrain"), FlatTerrain());
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            Assert.AreEqual(0, TileOf(summary, piece).Y);
            Assert.AreEqual(298.5, piece.LocalY, 0.01);
            var before = Snapshot(session, "tile_0_1.map", "tile_0_1.map.terrain");
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);

            var across = reshape.Plan(reshape.Station + 3.0, null);
            var preview = reshape.PlanPreview(reshape.Station + 3.0, null);
            var result = session.ReshapeRoadPiece(summary, reshape, across, "Test");

            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange, across.ProblemKind, across.Problem);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange, preview.ProblemKind);
            Assert.AreEqual("0 1", across.ProblemDetail);
            Assert.IsFalse(across.ObjectMoves);
            Assert.AreEqual(301.5, across.LocalY, 0.01, "where the object would stand, beyond its tile");
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(across.Problem, result.Problem);
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
            // Back along the road it stays in its tile.
            var back = reshape.Plan(reshape.Station - 3.0, null);
            Assert.IsTrue(back.CanApply, back.Problem);
            Assert.IsTrue(session.ReshapeRoadPiece(summary, reshape, back, "Test").Succeeded);
            AssertPortsMet(summary, piece);
        }

        [Test]
        public void ATimetableTripOnTheSideRoadBlocksAMovedMouthAndNothingChanges()
        {
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, 60.0);
            const string track = @"TTData\Line1.ttr";
            session.Workspace.Save(track, Encoding.UTF8.GetBytes("-----------------------\r\nTime Table Track File\r\n-----------------------\r\n\r\n   0:\r\n[track_entry]\r\n" +
                                                                inserted.SideRoad.SplineIds[0] + "\r\n0\r\n0\r\n0\r\n12\r\n0\r\n\r\n"));
            var placedPose = Pose(inserted.Piece);
            var before = Snapshot(session, track);
            var folders = MadeFolders();
            var reshape = Prepare(summary, inserted.Piece);
            var plan = reshape.Plan(reshape.Station + 3.0, null);
            Assert.IsTrue(plan.CanApply, plan.Problem);

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsFalse(result.Succeeded);
            Assert.IsTrue(result.References.Any(reference => reference.Kind == "track entry"), string.Join("; ", result.References));
            AssertSame(before, session);
            Assert.AreEqual(folders, MadeFolders());
            AssertPose(placedPose, inserted.Piece, 0.0, "the object stays");
        }

        [Test]
        public void HowLongAStationPreviewAndAFullPlanTake()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            var reshape = Prepare(summary, piece);
            var shifts = new[] { -4.0, -2.5, -1.0, 1.0, 2.5, 4.0 };
            reshape.PlanPreview(reshape.Station + 0.5, null);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var shift in shifts)
                Assert.IsFalse(reshape.PlanPreview(reshape.Station + shift, null).HasErrors, shift + " m");
            var preview = watch.Elapsed.TotalMilliseconds / shifts.Length;
            watch.Restart();
            foreach (var shift in shifts)
                Assert.IsTrue(reshape.Plan(reshape.Station + shift, null).CanApply, shift + " m");
            var full = watch.Elapsed.TotalMilliseconds / shifts.Length;
            Console.WriteLine("Moving the mouth of a road piece: preview " + preview.ToString("0.0") + " ms, full plan " + full.ToString("0.0") + " ms");
        }

        // ---- Free marking points ----

        /// <summary>Where a free marking point of the placed piece lies in the world, as the piece's file has it.</summary>
        private OmsiMapPoint MarkingPointInWorld(OmsiMapSummary summary, OmsiObjectRecord piece, string key)
        {
            var definition = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            var point = definition.Markings.Points.Single(candidate => candidate.Key == key);
            var frame = OmsiRoadPieceMarkingFrame.Of(OmsiRoadPieceEditing.BuildStored(definition, ReadInstalled));
            Assert.IsTrue(frame.Place(point.Arm, point.Along, point.Across, out var x, out var y, out _));
            return OmsiRoadPieceReshape.PieceToWorld(new OmsiPiecePoint(0.0, 0.0, x, y, 0.0), TileOf(summary, piece), piece, summary.TileSizeMeters);
        }

        [Test]
        public void FreePointsOnTheMainRoadKeepTheirPlacePointsOnTheSideArmMoveWithTheMouthAndOnesNowInTheMouthAreReported()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            var tile = TileOf(summary, piece);
            var stored = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            var model = OmsiRoadPieceEditing.BuildStored(stored, ReadInstalled);
            var station = stored.Mouths[0].Station;
            var length = stored.Length;
            var down = model.Layout.Corners.Where(corner => !corner.Upstream).Max(corner => corner.MainStation);
            var edge = model.Layout.Frame.OriginT;
            Assert.Greater(edge, 0.0, "the mouth is on the right");
            var markings = new OmsiMarkingSet();
            // Arm 0 on the far lane near the piece's start, arm 1 on the far lane near its end, one on the side arm, and one on the mouth's side
            // beyond the carriageway's edge 1 m past the downstream corner, where the moved mouth will be.
            markings.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 0, Along = station - 3.0, Across = 1.0 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 1, Along = length - station - 3.0, Across = -1.0 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 2, Along = 4.0, Across = 0.5 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p3", Arm = 1, Along = down + 1.0 - station, Across = edge + 1.0 });
            markings.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1" });
            var withPoints = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, ReadInstalled);
            Assert.IsNull(withPoints.Problem, withPoints.Problem);
            Assert.IsTrue(session.RebuildRoadPiece(summary, tile, piece, withPoints.Model, "Test").Succeeded);
            var worldBefore = new[] { "p0", "p1", "p2", "p3" }.Select(key => MarkingPointInWorld(summary, piece, key)).ToArray();
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(reshape.Station + 4.0, null);

            Assert.IsTrue(plan.CanApply, plan.Problem);
            CollectionAssert.AreEqual(new[] { "p3" }, plan.DisplacedMarkingPoints);
            Assert.IsTrue(plan.Warnings.Any(warning => warning.StartsWith("Marking point p3 ") && warning.Contains("in the moved mouth")), string.Join("; ", plan.Warnings));
            var edited = plan.Edited.Markings;
            Assert.AreEqual(station - 3.0 + 4.0, edited.Points.Single(point => point.Key == "p0").Along, 1e-9, "arm 0 counts back from the mouth: 4 m more");
            Assert.AreEqual(length - station - 3.0 - 4.0, edited.Points.Single(point => point.Key == "p1").Along, 1e-9, "arm 1 counts on from the mouth: 4 m less");
            Assert.AreEqual(4.0, edited.Points.Single(point => point.Key == "p2").Along, 1e-9, "the side arm's point stays on the arm");
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));

            var written = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)).Markings;
            Assert.AreEqual(4, written.Points.Count, "no point is dropped");
            Assert.AreEqual(1, written.Lines.Count, "the line between the points stays");
            // On the main road the points stay where they were in the world (written to the millimetre); the side arm's moves with the mouth.
            AssertSamePoint(worldBefore[0], MarkingPointInWorld(summary, piece, "p0"), 2e-3, "p0");
            AssertSamePoint(worldBefore[1], MarkingPointInWorld(summary, piece, "p1"), 2e-3, "p1");
            AssertSamePoint(worldBefore[3], MarkingPointInWorld(summary, piece, "p3"), 2e-3, "p3");
            var sideAfter = MarkingPointInWorld(summary, piece, "p2");
            Assert.AreEqual(worldBefore[2].X, sideAfter.X, 0.01, "the main road runs north: the side arm's point keeps its east");
            Assert.AreEqual(worldBefore[2].Y + 4.0, sideAfter.Y, 0.01, "and moves 4 m north with the mouth");
        }

        [TestCase(75.0)]
        [TestCase(105.0)]
        public void FreePointsOnTheSideArmKeepTheirDistanceFromTheMainRoadWhenTheMouthTurns(double angle)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            var tile = TileOf(summary, piece);
            var stored = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            // A cycle crossing drawn by hand across the side road, 1 m and 3 m beyond the main carriageway's edge: at 90 degrees the side arm
            // leaves the edge square, so its along is the distance from the edge; across +-2.5 m, the side road's edges.
            var markings = new OmsiMarkingSet();
            markings.Points.Add(new OmsiMarkingPoint { Key = "p0", Arm = 2, Along = 1.0, Across = -2.5 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p1", Arm = 2, Along = 1.0, Across = 2.5 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p2", Arm = 2, Along = 3.0, Across = 2.5 });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p3", Arm = 2, Along = 3.0, Across = -2.5 });
            markings.Lines.Add(new OmsiMarkingLine { From = "p0", To = "p1", Style = OmsiMarkingStyle.CycleCrossing });
            var area = new OmsiMarkingArea { Fill = OmsiMarkingFill.Red };
            area.Corners.AddRange(new[] { "p0", "p1", "p2", "p3" });
            markings.Areas.Add(area);
            var withPoints = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, ReadInstalled);
            Assert.IsNull(withPoints.Problem, withPoints.Problem);
            Assert.IsTrue(session.RebuildRoadPiece(summary, tile, piece, withPoints.Model, "Test").Succeeded);
            var keys = new[] { "p0", "p1", "p2", "p3" };
            var before = keys.Select(key => MarkingPointInWorld(summary, piece, key)).ToArray();
            var reshape = Prepare(summary, piece);

            var plan = reshape.Plan(null, angle);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));

            var after = keys.Select(key => MarkingPointInWorld(summary, piece, key)).ToArray();
            // The main road runs north and the mouth is on its right: a point's east is its distance from the main road. Each keeps it, so the
            // crossing stays parallel to the main road instead of turning about the mouth point with the arm.
            for (var index = 0; index < keys.Length; index++)
                Assert.AreEqual(before[index].X, after[index].X, 2e-3, keys[index] + " keeps its distance from the main road");
            var written = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath)).Markings;
            foreach (var point in written.Points)
                Assert.AreEqual(markings.Points.Single(placed => placed.Key == point.Key).Across, point.Across, 1e-9, point.Key + " keeps its place across the side road");
        }

        // ---- The reserve past the corners when inserting (owner's decision 1b) ----

        private static double FirstCorner(OmsiRoadPieceInsertionPlan plan) => plan.Model.Layout.Corners.Min(corner => corner.MainStation);
        private static double LastCorner(OmsiRoadPieceInsertionPlan plan) => plan.Model.Layout.Corners.Max(corner => corner.MainStation);

        [TestCase(60.0)]
        [TestCase(90.0)]
        [TestCase(120.0)]
        public void WithRoomOnBothSidesTheInsertedPieceReachesEightMetresPastEitherCorner(double angle)
        {
            var session = OpenProject();
            var summary = session.Read();

            var plan = PlanInsertion(summary, angle, MouthAlong);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, FirstCorner(plan), 1e-6);
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, plan.Definition.Length - LastCorner(plan), 1e-6);
            Assert.AreEqual(plan.CutEnd - plan.CutStart, plan.Definition.Length, 1e-6);
        }

        [TestCase(5.0, 5.0)]
        [TestCase(2.3, 2.3)]
        [TestCase(12.0, 8.0)]
        public void WithLittleRoomBeforeTheMouthThePieceTakesWhatThereIsAndTheOtherSideItsOwn(double room, double reserve)
        {
            var session = OpenProject();
            var summary = session.Read();
            var free = PlanInsertion(summary, 90.0, MouthAlong);
            var upstreamReach = MouthAlong - (free.CutStart + FirstCorner(free));

            var plan = PlanInsertion(summary, 90.0, upstreamReach + room);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(Math.Max(0.0, room - reserve), plan.CutStart, 1e-6, "the piece starts where the road starts, or 8 m before the corner");
            Assert.AreEqual(reserve, FirstCorner(plan), 1e-6);
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, plan.Definition.Length - LastCorner(plan), 1e-6, "each side on its own");
            var inserted = Insert(session, summary, plan);
            // Where the piece starts at the road's start, its start stays open, as the road was; its end and port meet their roads.
            foreach (var check in OmsiJunctionCatalog.Check(summary, Ports(summary, inserted.Piece)))
            {
                if (check.Port.Index == 0 && plan.CutStart < 1e-6)
                    continue;
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
            }
        }

        [Test]
        public void TooLittleRoomForEvenTwoMetresStillRefusesAsBefore()
        {
            var session = OpenProject();
            var summary = session.Read();
            var free = PlanInsertion(summary, 90.0, MouthAlong);
            var upstreamReach = MouthAlong - (free.CutStart + FirstCorner(free));

            var plan = PlanInsertion(summary, 90.0, upstreamReach + 1.0);

            Assert.IsFalse(plan.CanInsert);
            Assert.IsTrue(plan.SplineTooShort, plan.Problem);
        }

        [Test]
        public void TheReserveNeverReachesIntoASplineThePieceWithTwoMetresWouldNotCut()
        {
            // A road of three seamless splines: a long one, a short one the mouth lies on, a long one. The corners need more road than the short
            // spline has, so the piece is planned on the seamless run and reaches across the joint after it; before the mouth the piece with 2 m
            // starts within the short spline, so the reserve stops at the joint before it and the first spline is not cut.
            var session = OpenProject();
            var probe = session.Read();
            var free = PlanInsertion(probe, 90.0, MouthAlong);
            var up = MouthAlong - (free.CutStart + FirstCorner(free));
            var downReach = free.CutStart + LastCorner(free) - MouthAlong;
            var shortLength = 3.0 + up + downReach - 2.0;
            Write("tile_0_0.map", "[version]", "14", "",
                Spline(MainId, 0, 11, 100.0, 40.0, 100.0, 0.0), "",
                Spline(11, MainId, 12, 100.0, 140.0, shortLength, 100.0), "",
                Spline(12, 11, 0, 100.0, 140.0 + shortLength, 100.0, 100.0 + shortLength), "");
            session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Joints.omproj"));
            var summary = session.Read();

            var plan = PlanInsertion(summary, 90.0, 3.0 + up, 11);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.IsTrue(plan.SpansJoints, "planned on the seamless run");
            Assert.AreEqual(MainId, plan.Segments[0].Id, "the run starts with the first spline");
            Assert.AreEqual(100.0, plan.CutStart, 1e-6, "the piece starts at the joint before the short spline");
            Assert.AreEqual(3.0, FirstCorner(plan), 1e-6, "3 m of reserve before the mouth: as far as the short spline reaches");
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, plan.Definition.Length - LastCorner(plan), 1e-6, "8 m after it, in the spline it reaches into anyway");
            var inserted = Insert(session, summary, plan);
            Assert.IsTrue(summary.Tiles[0].Splines.Any(spline => spline.Id == MainId && Math.Abs(spline.LengthMeters - 100.0) < 1e-6), "the first spline stays whole");
            AssertPortsMet(summary, inserted.Piece);
        }

        [TestCase(5.0, 5.0)]
        [TestCase(2.3, 2.3)]
        [TestCase(12.0, 8.0)]
        public void WithLittleRoomAfterTheMouthThePieceTakesWhatThereIsAndTheOtherSideItsOwn(double room, double reserve)
        {
            var session = OpenProject();
            var summary = session.Read();
            var free = PlanInsertion(summary, 90.0, MouthAlong);
            var downstreamReach = free.CutStart + LastCorner(free) - MouthAlong;
            const double length = 200.0;

            var plan = PlanInsertion(summary, 90.0, length - downstreamReach - room);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(Math.Min(length, length - room + reserve), plan.CutEnd, 1e-6, "the piece ends where the road ends, or 8 m after the corner");
            Assert.AreEqual(reserve, plan.Definition.Length - LastCorner(plan), 1e-6);
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, FirstCorner(plan), 1e-6, "each side on its own");
            var inserted = Insert(session, summary, plan);
            // Where the piece ends at the road's end, its end stays open, as the road was; its start and port meet their roads.
            foreach (var check in OmsiJunctionCatalog.Check(summary, Ports(summary, inserted.Piece)))
            {
                if (check.Port.Index == 1 && plan.CutEnd > length - 1e-6)
                    continue;
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
            }
        }

        [Test]
        public void AReserveWhoseTwoMetreCutFallsOnTheJointAfterTheMouthEndsAtThatJoint()
        {
            // Two seamless splines; the joint lies 2.3 m past the last corner, within the 0.5 m the cut of the piece with 2 m falls on it. That
            // piece ends at the joint, so the reserve does too, and the spline after it stays whole.
            var session = OpenProject();
            var probe = session.Read();
            var free = PlanInsertion(probe, 90.0, MouthAlong);
            var downstreamReach = free.CutStart + LastCorner(free) - MouthAlong;
            var joint = MouthAlong + downstreamReach + 2.3;
            Write("tile_0_0.map", "[version]", "14", "",
                Spline(MainId, 0, 11, 100.0, 40.0, joint, 0.0), "",
                Spline(11, MainId, 0, 100.0, 40.0 + joint, 100.0, joint), "");
            session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Joint.omproj"));
            var summary = session.Read();

            var plan = PlanInsertion(summary, 90.0, MouthAlong);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(joint, plan.CutEnd, 1e-6, "the piece ends at the joint");
            Assert.AreEqual(2.3, plan.Definition.Length - LastCorner(plan), 1e-6, "2.3 m of reserve after the mouth: as far as the spline reaches");
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, FirstCorner(plan), 1e-6);
            var inserted = Insert(session, summary, plan);
            Assert.IsTrue(summary.Tiles[0].Splines.Any(spline => spline.Id == 11 && Math.Abs(spline.LengthMeters - 100.0) < 1e-6), "the spline after the joint stays whole");
            AssertPortsMet(summary, inserted.Piece);
        }

        [Test]
        public void AReserveWhoseTwoMetreCutFallsOnTheJointBeforeTheMouthStartsAtThatJoint()
        {
            // As TheReserveNeverReachesIntoASplineThePieceWithTwoMetresWouldNotCut, but the joint before the mouth lies 2.3 m before the first
            // corner: the cut of the piece with 2 m falls on it, so the reserve stops there.
            var session = OpenProject();
            var probe = session.Read();
            var free = PlanInsertion(probe, 90.0, MouthAlong);
            var up = MouthAlong - (free.CutStart + FirstCorner(free));
            var downReach = free.CutStart + LastCorner(free) - MouthAlong;
            var shortLength = 2.3 + up + downReach - 2.0;
            Write("tile_0_0.map", "[version]", "14", "",
                Spline(MainId, 0, 11, 100.0, 40.0, 100.0, 0.0), "",
                Spline(11, MainId, 12, 100.0, 140.0, shortLength, 100.0), "",
                Spline(12, 11, 0, 100.0, 140.0 + shortLength, 100.0, 100.0 + shortLength), "");
            session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Joints.omproj"));
            var summary = session.Read();

            var plan = PlanInsertion(summary, 90.0, 2.3 + up, 11);

            Assert.IsTrue(plan.CanInsert, plan.Problem);
            Assert.AreEqual(100.0, plan.CutStart, 1e-6, "the piece starts at the joint before the short spline");
            Assert.AreEqual(2.3, FirstCorner(plan), 1e-6);
            var inserted = Insert(session, summary, plan);
            Assert.IsTrue(summary.Tiles[0].Splines.Any(spline => spline.Id == MainId && Math.Abs(spline.LengthMeters - 100.0) < 1e-6), "the first spline stays whole");
            AssertPortsMet(summary, inserted.Piece);
        }

        /// <summary>
        /// The shortest distance between the mouths of two junctions inserted one after the other on the same road (both at 90° to the right)
        /// at which the second can still be inserted, to <paramref name="precision"/>: the first is inserted at <paramref name="firstAlong"/>,
        /// the second planned (not inserted) on the road after it.
        /// </summary>
        private double ShortestSecondMouthDistance(OmsiMapSession session, OmsiMapSummary summary, double firstAlong, double precision)
        {
            Insert(session, summary, PlanInsertion(summary, 90.0, firstAlong));
            var mouthNorth = 40.0 + firstAlong;
            var after = summary.Tiles[0].Splines.Single(spline => string.Equals(spline.AssetPath, MainPath, StringComparison.OrdinalIgnoreCase) &&
                                                                  Math.Abs(spline.LocalX - 100.0) < 1e-6 && spline.LocalY > mouthNorth);
            bool Fits(double distance)
            {
                var along = mouthNorth + distance - after.LocalY;
                return along > 0.0 && along < after.LengthMeters && PlanInsertion(summary, 90.0, along, after.Id).CanInsert;
            }
            var bad = 0.0;
            var good = 1.0;
            while (!Fits(good))
            {
                bad = good;
                good += 1.0;
                Assert.Less(good, 60.0, "the second junction fits somewhere");
            }
            while (good - bad > precision)
            {
                var middle = (good + bad) / 2.0;
                if (Fits(middle))
                    good = middle;
                else
                    bad = middle;
            }
            return good;
        }

        [Test]
        public void TwoJunctionsInARowNeedTheReserveMoreRoadBetweenTheirMouthsThanWithTwoMetres()
        {
            // Reviewer's risk R1: the first piece now reaches 8 m past its last corner instead of 2 m, so a second junction just after it needs
            // that much more road between the mouths. Measured: with the reserve on a plain road, and with the first piece held to 2 m by a joint
            // 2 m past its last corner (as every piece was inserted before G2).
            const double firstAlong = 60.0;
            const double precision = 0.05;
            var session = OpenProject();
            var summary = session.Read();
            var free = PlanInsertion(summary, 90.0, firstAlong);
            var downstreamReach = free.CutStart + LastCorner(free) - firstAlong;
            var upstreamReach = firstAlong - (free.CutStart + FirstCorner(free));
            var withReserve = ShortestSecondMouthDistance(session, summary, firstAlong, precision);

            var joint = firstAlong + downstreamReach + OmsiRoadPieceInsertion.CornerMarginMeters;
            Write("tile_0_0.map", "[version]", "14", "",
                Spline(MainId, 0, 11, 100.0, 40.0, joint, 0.0), "",
                Spline(11, MainId, 0, 100.0, 40.0 + joint, 200.0 - joint, joint), "");
            var twoMetres = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "TwoMetres.omproj"));
            var twoSummary = twoMetres.Read();
            Assert.AreEqual(joint, PlanInsertion(twoSummary, 90.0, firstAlong).CutEnd, 1e-6, "the first piece ends 2 m past its last corner");
            var withTwoMetres = ShortestSecondMouthDistance(twoMetres, twoSummary, firstAlong, precision);

            Console.WriteLine("Two 90° junctions in a row: the corners reach " + downstreamReach.ToString("0.00") + " m after and " + upstreamReach.ToString("0.00") +
                              " m before the mouth; the second fits from " + withReserve.ToString("0.00") + " m between the mouths with the reserve, from " +
                              withTwoMetres.ToString("0.00") + " m with 2 m");
            // The second needs its corners plus 2 m of road after the first piece: the first piece's reach after its mouth plus that.
            Assert.AreEqual(downstreamReach + OmsiRoadPieceInsertion.ReserveMeters + upstreamReach + OmsiRoadPieceInsertion.CornerMarginMeters, withReserve,
                2.0 * precision + 1e-6);
            Assert.AreEqual(downstreamReach + 2.0 * OmsiRoadPieceInsertion.CornerMarginMeters + upstreamReach, withTwoMetres, 2.0 * precision + 1e-6);
            Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters - OmsiRoadPieceInsertion.CornerMarginMeters, withReserve - withTwoMetres, 2.0 * precision + 1e-6);
        }

        // ---- A piece standing outside its tile ----

        [Test]
        public void APieceStandingOutsideItsTileMovesWithinItsCellAndItsLimitsEndAtTheCellsBorder()
        {
            // The main road runs north 1 m west of tile 0 0's east edge; the mouth on the right puts the object's origin beyond that edge. The
            // insertion leaves a piece so in its tile when the tile of its origin is not part of the map (ADR 012); here that tile is needed for
            // the side road, so the piece is put back into tile 0 0 with its place kept, as such a piece stands. The mouth lies 4 m before the
            // cell's north border.
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 299.0, 200.0, 200.0, 0.0), "");
            Write("tile_1_0.map", "[version]", "14", "");
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_1_0.map.terrain"), FlatTerrain());
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, PlanInsertion(summary, 90.0, 96.0)).Piece;
            var east = TileOf(summary, inserted);
            Assert.AreEqual(1, east.X, "the origin lies in tile 1 0");
            var tile = summary.Tiles.Single(candidate => candidate.X == 0 && candidate.Y == 0);
            var moved = session.TransferObject(summary, east, inserted, tile, inserted.LocalX + 300.0, inserted.LocalY);
            Assert.IsTrue(moved.Succeeded, string.Join("; ", moved.Blockers));
            var piece = tile.Objects.Single(candidate => candidate.Id == inserted.Id);
            Assert.AreEqual(0, tile.X);
            Assert.AreEqual(0, tile.Y);
            Assert.Greater(piece.LocalX, 300.0, "the origin lies outside the tile");
            Assert.AreEqual(296.0, piece.LocalY, 0.01);
            var before = Snapshot(session, "tile_1_0.map");
            var reshape = Prepare(summary, piece);

            var limits = reshape.StationLimits();
            var within = reshape.Plan(reshape.Station - 3.0, null);
            var across = reshape.Plan(reshape.Station + 6.0, null);
            var atLimit = reshape.PlanPreview(limits.MaximumStation, null);
            var pastLimit = reshape.PlanPreview(limits.MaximumStation + 2.0 * OmsiRoadPieceReshape.StationLimitPrecision, null);

            Assert.IsTrue(within.CanApply, within.Problem);
            Assert.IsTrue(within.ObjectMoves);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange, across.ProblemKind, across.Problem);
            Assert.AreEqual("1 1", across.ProblemDetail, "the cell the origin would lie in");
            // The limits end at the cell's border, not at the reserve 8 m on: the handle stops there.
            Assert.Less(limits.MaximumStation, reshape.Station + 4.0);
            Assert.Greater(limits.MaximumStation, reshape.Station + 4.0 - 2.0 * OmsiRoadPieceReshape.StationLimitPrecision);
            Assert.IsFalse(atLimit.HasErrors, atLimit.Problem);
            Assert.Less(atLimit.LocalY, 300.0);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange, pastLimit.ProblemKind, pastLimit.Problem);
            Assert.Less(limits.MinimumStation, reshape.Station - 4.0, "back along the road the reserve limits it");
            var result = session.ReshapeRoadPiece(summary, reshape, within, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            Assert.AreSame(tile, TileOf(summary, piece));
            Assert.Greater(piece.LocalX, 300.0);
            Assert.AreEqual(293.0, piece.LocalY, 0.01);
            // Every connection point meets its road (the side road starts in tile 1 0, so only the map-wide check is made).
            foreach (var check in OmsiJunctionCatalog.Check(summary, Ports(summary, piece)))
            {
                Assert.AreEqual(OmsiJunctionPortState.Connected, check.State, check.Message);
                Assert.Less(check.DistanceMeters, 1e-3, check.Message);
            }
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void APieceStandingOutsideItsTileMayGoBackIntoItsTileButNotIntoAThirdCell()
        {
            // The main road runs north-east across tile 0 0's east edge; the mouth lies just before it and the piece's origin just beyond it, in cell
            // 1 0, while the piece stays in tile 0 0. Back along the road the origin returns into tile 0 0; on, it would reach cell 1 1 (y past 300).
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "1", "0", "tile_1_0.map", "");
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 265.0, 264.0, 200.0, 0.0, 45.0), "");
            Write("tile_1_0.map", "[version]", "14", "");
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_1_0.map.terrain"), FlatTerrain());
            var session = OpenProject();
            var summary = session.Read();
            var inserted = Insert(session, summary, PlanInsertion(summary, 90.0, 50.0)).Piece;
            var east = TileOf(summary, inserted);
            Assert.AreEqual(1, east.X, "the origin lies in tile 1 0");
            var tile = summary.Tiles.Single(candidate => candidate.X == 0 && candidate.Y == 0);
            var moved = session.TransferObject(summary, east, inserted, tile, inserted.LocalX + 300.0, inserted.LocalY);
            Assert.IsTrue(moved.Succeeded, string.Join("; ", moved.Blockers));
            var piece = tile.Objects.Single(candidate => candidate.Id == inserted.Id);
            Assert.Greater(piece.LocalX, 300.0, "the origin lies outside the tile");
            var before = Snapshot(session, "tile_1_0.map");
            var reshape = Prepare(summary, piece);

            var limits = reshape.StationLimits();
            var back = reshape.Plan(reshape.Station - 8.0, null);
            var far = reshape.Plan(reshape.Station + 8.0, null);
            var atMinimum = reshape.PlanPreview(limits.MinimumStation, null);

            Assert.IsTrue(back.CanApply, back.Problem);
            Assert.IsTrue(back.ObjectMoves);
            Assert.Less(back.LocalX, 300.0, "the origin is back in its own tile");
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange, far.ProblemKind, far.Problem);
            Assert.AreEqual("1 1", far.ProblemDetail, "the third cell the origin would lie in");
            // The limits reach over the border between the placed cell and the own tile, and end before the third cell.
            Assert.Less(limits.MinimumStation, reshape.Station - 6.0, "the lower limit lies beyond the tile's edge");
            Assert.Less(limits.MaximumStation, reshape.Station + 8.0);
            Assert.IsFalse(atMinimum.HasErrors, atMinimum.Problem);
            var result = session.ReshapeRoadPiece(summary, reshape, back, "Test");
            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            Assert.AreSame(tile, TileOf(summary, piece));
            Assert.Less(piece.LocalX, 300.0);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [Test]
        public void TheStationLimitsOfAPieceNearItsTilesBorderEndAtTheBorder()
        {
            // As AMouthMovedSoFarThatTheObjectWouldChangeItsTileIsRefusedAndNothingIsWritten: the mouth lies 1.5 m before the border.
            mainY = 198.5;
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "", "[map]", "0", "1", "tile_0_1.map", "");
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 100.0, mainY, 200.0, 0.0), "");
            Write("tile_0_1.map", "[version]", "14", "");
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_1.map.terrain"), FlatTerrain());
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            var reshape = Prepare(summary, piece);

            var limits = reshape.StationLimits();

            Assert.Less(limits.MaximumStation, reshape.Station + 1.5);
            Assert.Greater(limits.MaximumStation, reshape.Station + 1.5 - 2.0 * OmsiRoadPieceReshape.StationLimitPrecision);
            Assert.IsTrue(reshape.Plan(limits.MaximumStation, null).CanApply);
            Assert.AreEqual(OmsiRoadPieceReshapeProblem.TileChange,
                reshape.PlanPreview(limits.MaximumStation + 2.0 * OmsiRoadPieceReshape.StationLimitPrecision, null).ProblemKind);
        }

        // ---- Entry points and a failure while writing ----

        /// <summary>Gives the map one entry point on the piece (the tile's first object), <paramref name="east"/> and <paramref name="north"/> metres off its origin.</summary>
        private static void AddEntryPoint(OmsiMapSession session, OmsiObjectRecord piece, double east, double north)
        {
            var text = Encoding.Unicode.GetString(session.Workspace.ReadAllBytes("global.cfg")).TrimStart('\uFEFF');
            var entry = string.Join("\r\n", "[entrypoints]", "1", "0", piece.Id.ToString(CultureInfo.InvariantCulture), "0", Number(piece.LocalX + east),
                Number(piece.Height), Number(piece.LocalY + north), "0", "0", "0", "1", "0", "Depot", "", "");
            var at = text.IndexOf("[map]", StringComparison.Ordinal);
            Assert.GreaterOrEqual(at, 0);
            session.Workspace.Save("global.cfg", OmsiTextFile.Encode(text.Insert(at, entry), OmsiTextEncoding.Utf16LittleEndian));
        }

        /// <summary>The first entry point's east and north in its tile, as global.cfg has it.</summary>
        private static double[] EntryPoint(OmsiMapSession session)
        {
            var config = OmsiRecordFile.Parse(session.Workspace.ReadAllBytes("global.cfg"), OmsiGlobalConfigLayouts.Instance);
            var record = config.Records.Single(candidate => candidate.Name == "entrypoints");
            Assert.IsTrue(record.TryGetDouble(4, out var east));
            Assert.IsTrue(record.TryGetDouble(6, out var north));
            return new[] { east, north };
        }

        [Test]
        public void AnEntryPointOnTheMovedPieceFollowsItAndUndoAndRedoAreByteIdentical()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            AddEntryPoint(session, piece, 1.0, 1.0);
            var before = Snapshot(session);
            var entryBefore = EntryPoint(session);
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(reshape.Station + 4.0, null);
            Assert.IsTrue(plan.CanApply, plan.Problem);

            var result = session.ReshapeRoadPiece(summary, reshape, plan, "Test");

            Assert.IsTrue(result.Succeeded, result.Problem + string.Join("; ", result.Blockers) + string.Join("; ", result.References));
            var entryAfter = EntryPoint(session);
            Assert.AreEqual(entryBefore[0], entryAfter[0], 1e-3, "the road runs north: the entry point keeps its east");
            Assert.AreEqual(entryBefore[1] + 4.0, entryAfter[1], 1e-3, "and moves 4 m north with the piece");
            Assert.AreEqual(piece.LocalY + 1.0, entryAfter[1], 1e-3, "it keeps its place beside the object");
            var after = Snapshot(session);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
            Redo(session, summary, result.Steps);
            AssertSame(after, session);
            Undo(session, summary, result.Steps);
            AssertSame(before, session);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AFailureWhileMovingTheMouthTakesEveryStepBackWithTheObjectGlobalCfgAndTheNewFolder(bool afterTheSideRoad)
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 60.0).Piece;
            AddEntryPoint(session, piece, 1.0, -1.0);
            var placedPose = Pose(piece);
            var assetBefore = piece.AssetPath;
            var before = Snapshot(session);
            var folders = MadeFolders();
            var reshape = Prepare(summary, piece);
            var plan = reshape.Plan(reshape.Station + 4.0, null);
            Assert.IsTrue(plan.CanApply, plan.Problem);
            Assert.IsTrue(plan.ObjectMoves);
            Assert.IsNotNull(plan.Lead, "a side road is led to the new port");
            var reached = 0;
            var configWritten = false;
            session.ReshapeStepWritten = steps =>
            {
                reached = steps.Count;
                // The object's step moved the entry point in global.cfg; fail right after it, or after the side road was led too.
                configWritten |= !before["global.cfg"].SequenceEqual(session.Workspace.ReadAllBytes("global.cfg"));
                if (steps.Count == 1 ? !afterTheSideRoad : afterTheSideRoad)
                    throw new IOException("The disk is full.");
            };
            OmsiRollBackFailedException reported = null;
            session.RollBackFailed += failure => reported = failure;

            var thrown = Assert.Throws<IOException>(() => session.ReshapeRoadPiece(summary, reshape, plan, "Test"));

            Assert.AreEqual("The disk is full.", thrown.Message);
            Assert.That(reached, afterTheSideRoad ? Is.GreaterThanOrEqualTo(3) : Is.EqualTo(1));
            Assert.IsTrue(configWritten, "the step had moved the entry point before the failure");
            Assert.IsNull(reported);
            AssertSame(before, session);
            AssertPose(placedPose, piece, 0.0, "the object is back");
            Assert.AreEqual(assetBefore, piece.AssetPath);
            Assert.AreEqual(folders, MadeFolders(), "the new folder is removed again");
            Assert.IsFalse(reshape.IsSpent, "nothing was put in place");
            AssertPortsMet(summary, piece);
        }

        // ---- Marking points in the mouth left behind ----

        [Test]
        public void AFreePointInThePlacedMouthIsReportedOnTheKerbItLeavesBehind()
        {
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, 90.0).Piece;
            var tile = TileOf(summary, piece);
            var stored = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            var model = OmsiRoadPieceEditing.BuildStored(stored, ReadInstalled);
            var station = stored.Mouths[0].Station;
            var up = model.Layout.Corners.Where(corner => corner.Upstream).Min(corner => corner.MainStation);
            var edge = model.Layout.Frame.OriginT;
            var markings = new OmsiMarkingSet();
            // In the placed mouth beyond the carriageway's edge, 0.5 m past its upstream corner, on arm 0 (whose across runs the other way);
            // and one on the far lane, which stays on the road.
            markings.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 0, Along = station - (up + 0.5), Across = -(edge + 1.0) });
            markings.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 0, Along = station - (up + 0.5), Across = 1.0 });
            markings.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p11" });
            var withPoints = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, ReadInstalled);
            Assert.IsNull(withPoints.Problem, withPoints.Problem);
            Assert.IsTrue(session.RebuildRoadPiece(summary, tile, piece, withPoints.Model, "Test").Succeeded);
            var reshape = Prepare(summary, piece);
            Assert.AreEqual(2, reshape.Stored.Markings.Points.Count, "both points are in the piece's file");

            var plan = reshape.Plan(reshape.Station + 4.0, null);
            var preview = reshape.PlanPreview(reshape.Station + 4.0, null);
            var back = reshape.Plan(reshape.Station - 0.2, null);

            Assert.IsTrue(plan.CanApply, plan.Problem);
            CollectionAssert.AreEqual(new[] { "p10" }, plan.DisplacedMarkingPoints);
            Assert.IsTrue(plan.Warnings.Any(warning => warning.StartsWith("Marking point p10 ") && warning.Contains("where the mouth was")), string.Join("; ", plan.Warnings));
            CollectionAssert.AreEqual(new[] { "p10" }, preview.DisplacedMarkingPoints, "the preview says so too");
            // Moved back a little, the point lies in the moved mouth: reported as such, once.
            CollectionAssert.AreEqual(new[] { "p10" }, back.DisplacedMarkingPoints);
            Assert.IsTrue(back.Warnings.Any(warning => warning.StartsWith("Marking point p10 ") && warning.Contains("in the moved mouth")), string.Join("; ", back.Warnings));
        }

        // ---- What working out the limits costs ----

        // On a curve and on a gradient the room the corners leave does not change quite evenly: the guided search still finds the limits the
        // plain steps find. The main road starts at 150, 150 with this heading, radius and gradient; the mouth lies 70 m along it.
        [TestCase(37.0, 250.0, 0.0, 90.0)]
        [TestCase(300.0, -120.0, 4.0, 60.0)]
        [TestCase(300.0, 120.0, 0.0, 120.0)]
        public void OnACurveTheStationLimitsAreThoseOfPlainSteps(double heading, double radius, double gradient, double angle)
        {
            Write("tile_0_0.map", "[version]", "14", "", Spline(MainId, 0, 0, 150.0, 150.0, 140.0, 0.0, heading, radius, gradient), "");
            var session = OpenProject();
            var summary = session.Read();
            var piece = Insert(session, summary, PlanInsertion(summary, angle, 70.0), 50.0).Piece;
            var reshape = Prepare(summary, piece);

            var limits = reshape.StationLimits();
            var layouts = reshape.LayoutCount;
            var stepped = Prepare(summary, piece).SearchStationLimits(angle, 0.5);

            var label = radius + " m, " + gradient + " %, " + angle + "°";
            Assert.IsTrue(limits.PlacedStationLaysOut, label);
            Assert.AreEqual(stepped.MinimumStation, limits.MinimumStation, OmsiRoadPieceReshape.StationLimitPrecision + 1e-9, label);
            Assert.AreEqual(stepped.MaximumStation, limits.MaximumStation, OmsiRoadPieceReshape.StationLimitPrecision + 1e-9, label);
            Assert.IsFalse(reshape.PlanPreview(limits.MinimumStation, null).HasErrors, label);
            Assert.IsFalse(reshape.PlanPreview(limits.MaximumStation, null).HasErrors, label);
            Assert.IsTrue(reshape.PlanPreview(limits.MaximumStation + OmsiRoadPieceReshape.StationLimitPrecision + 1e-6, null).HasErrors, label);
            Assert.LessOrEqual(layouts, 12, label + ": a few layouts a side");
        }

        [Test]
        public void HowLongTheStationAndAngleLimitsTakeForAPieceWithTheReserve()
        {
            foreach (var angle in new[] { 60.0, 30.0 })
            {
                var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Limits" + angle + ".omproj"));
                var summary = session.Read();
                var plan = PlanInsertion(summary, angle, MouthAlong);
                Assert.IsTrue(plan.CanInsert, plan.Problem);
                Assert.AreEqual(OmsiRoadPieceInsertion.ReserveMeters, FirstCorner(plan), 1e-6, angle + "°: 8 m reserve");
                var piece = Insert(session, summary, plan).Piece;

                var forStation = Prepare(summary, piece);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var stations = forStation.StationLimits();
                var stationTime = watch.Elapsed.TotalMilliseconds;
                var forAngle = Prepare(summary, piece);
                watch.Restart();
                var angles = forAngle.AngleLimits();
                var angleTime = watch.Elapsed.TotalMilliseconds;

                Assert.IsTrue(stations.PlacedStationLaysOut);
                Assert.IsTrue(angles.PlacedAngleLaysOut);
                // The same limits as plain steps of half a metre and of 5° find, to within the precision.
                var stepped = Prepare(summary, piece).SearchStationLimits(angle, 0.5);
                Assert.AreEqual(stepped.MinimumStation, stations.MinimumStation, OmsiRoadPieceReshape.StationLimitPrecision + 1e-9, angle + "°");
                Assert.AreEqual(stepped.MaximumStation, stations.MaximumStation, OmsiRoadPieceReshape.StationLimitPrecision + 1e-9, angle + "°");
                var steppedAngles = Prepare(summary, piece).SearchLimits(OmsiRoadPieceReshape.AngleLimitSearchStep);
                Assert.AreEqual(steppedAngles.MinimumDegrees, angles.MinimumDegrees, OmsiRoadPieceReshape.AngleLimitPrecision + 1e-9, angle + "°");
                Assert.AreEqual(steppedAngles.MaximumDegrees, angles.MaximumDegrees, OmsiRoadPieceReshape.AngleLimitPrecision + 1e-9, angle + "°");
                // Each limit fits, one precision further does not.
                Assert.IsFalse(forStation.PlanPreview(stations.MinimumStation, null).HasErrors);
                Assert.IsTrue(forStation.PlanPreview(stations.MinimumStation - OmsiRoadPieceReshape.StationLimitPrecision - 1e-6, null).HasErrors);
                Assert.IsFalse(forStation.PlanPreview(stations.MaximumStation, null).HasErrors);
                Assert.IsTrue(forStation.PlanPreview(stations.MaximumStation + OmsiRoadPieceReshape.StationLimitPrecision + 1e-6, null).HasErrors);
                Console.WriteLine(angle + "° piece (" + forStation.Stored.Length.ToString("0.0") + " m): station limits " + stations.MinimumStation.ToString("0.00") +
                                  "–" + stations.MaximumStation.ToString("0.00") + " m around " + forStation.Station.ToString("0.00") + " m, " + forStation.LayoutCount +
                                  " layouts in " + stationTime.ToString("0.0") + " ms; angle limits " + angles.MinimumDegrees.ToString("0.0") + "–" +
                                  angles.MaximumDegrees.ToString("0.0") + "°, " + forAngle.LayoutCount + " layouts in " + angleTime.ToString("0.0") + " ms");
            }
        }
    }
}
