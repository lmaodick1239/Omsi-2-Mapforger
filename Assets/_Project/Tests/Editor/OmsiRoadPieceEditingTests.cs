using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Changing a placed road piece (ADR 106, M1 step 8): the piece is made again from its own definition, without the spline it was cut
    /// from, and keeps the port its side road is joined to.
    /// </summary>
    public sealed class OmsiRoadPieceEditingTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const int MainId = 10;

        private string root;
        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            root = Path.Combine(Path.GetTempPath(), "mapforge-editing-" + Guid.NewGuid().ToString("N"));
            mapFolder = Path.Combine(root, "maps", "Editville");
            Directory.CreateDirectory(mapFolder);
            Write("global.cfg", "[NextIDCode]", "100", "", "[map]", "0", "0", "tile_0_0.map", "");
            Write("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", MainPath, MainId.ToString(), "0", "0", "100", "2", "40", "0", "200", "0", "0", "0", "0", "0", "0", "0", "37.5", "");
            var terrain = new byte[4 + OmsiTerrain.Resolution * OmsiTerrain.Resolution * 4];
            Buffer.BlockCopy(BitConverter.GetBytes(60), 0, terrain, 0, 4);
            for (var index = 0; index < OmsiTerrain.Resolution * OmsiTerrain.Resolution; index++)
                Buffer.BlockCopy(BitConverter.GetBytes(1.9f), 0, terrain, 4 + index * 4, 4);
            File.WriteAllBytes(Path.Combine(mapFolder, "tile_0_0.map.terrain"), terrain);
            var splines = Path.Combine(root, "Splines", "Test");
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

        private byte[] ReadInstalled(string relative)
        {
            var path = OmsiRelativePath.Resolve(root, relative);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        private OmsiRoadPieceInsertionPlan PlanEast(OmsiMapSummary summary, double angleTowardsY = 140.0)
        {
            var tile = summary.Tiles[0];
            var spline = tile.Splines.Single(candidate => candidate.Id == MainId);
            return OmsiRoadPieceInsertion.Plan(summary, tile, spline, 100.0, 160.0, angleTowardsY, 2.0, SidePath, ReadInstalled, "Test piece");
        }

        [Test]
        public void ReadingTakesTheDefinitionOfAPieceAndNothingOfAnythingElse()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());

            var definition = OmsiRoadPieceEditing.Read(OmsiTextFile.Encode(plan.Model.Generated.Sco, OmsiTextEncoding.Windows1252));

            Assert.IsNotNull(definition);
            Assert.AreEqual(plan.Definition.Mouths[0].Station, definition.Mouths[0].Station, 1e-9);
            Assert.IsNull(OmsiRoadPieceEditing.Read(null));
            Assert.IsNull(OmsiRoadPieceEditing.Read(System.Text.Encoding.ASCII.GetBytes("[mesh]\r\nfoo.x\r\n")));
        }

        [Test]
        public void MakingAPieceAgainWithoutAChangeDrawsTheSameModelAndKeepsEveryPathKey()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());
            var stored = OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco);

            var edit = OmsiRoadPieceEditing.Plan(stored, definition => { }, ReadInstalled);

            Assert.IsTrue(edit.CanApply, edit.Problem);
            Assert.AreEqual(plan.Model.Generated.Model, edit.Model.Generated.Model, "the section reproduces the mesh the spline gave");
            CollectionAssert.AreEqual(plan.Model.Paths.Keys, edit.Model.Paths.Keys);
            Assert.AreEqual(0.0, edit.PortShiftMeters, 1e-6);
            // The file keeps the range of the spline the piece was cut from.
            var written = OmsiRoadPieceDefinition.Parse(edit.Model.Generated.Sco);
            Assert.AreEqual(stored.StartStation, written.StartStation, 1e-9);
            Assert.AreEqual(stored.EndStation, written.EndStation, 1e-9);
            Assert.AreEqual(stored.SplineId, written.SplineId);
        }

        [Test]
        public void TheLanesOfTheArmAlwaysHaveThePartsZeroToTwoWhateverTheRampIs()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());
            var stored = OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco);
            var arm = plan.Model.Paths.Keys.Where(key => key.StartsWith("0.2.", StringComparison.Ordinal) && key.IndexOf('>') < 0).ToList();
            Assert.IsNotEmpty(arm);
            Assert.That(arm.Select(key => key.Substring(key.LastIndexOf('.') + 1)).Distinct().OrderBy(part => part), Is.EqualTo(new[] { "0", "1", "2" }));
            // A wider flare moves where the ramp starts (the arm is pinned, so a longer reach may be refused): when it is built, nothing is lost.
            var edit = OmsiRoadPieceEditing.Plan(stored, definition => definition.Mouths[0].Upstream.Radius = 7.0, ReadInstalled);
            if (edit.CanApply)
                CollectionAssert.AreEquivalent(arm, edit.Model.Paths.Keys.Where(key => key.StartsWith("0.2.", StringComparison.Ordinal) && key.IndexOf('>') < 0).ToList());
        }

        [Test]
        public void ChangingACornerKeepsThePortAndTheArmAndPinsItsLength()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());
            var stored = OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco);
            Assert.IsFalse(stored.Mouths[0].ArmLength.HasValue);

            var edit = OmsiRoadPieceEditing.Plan(stored, definition =>
            {
                definition.Mouths[0].Upstream.Radius = 4.0;
                definition.Mouths[0].Downstream.Kind = OmsiRoadPieceCornerKind.Flat;
            }, ReadInstalled);

            Assert.IsTrue(edit.CanApply, edit.Problem);
            Assert.IsFalse(edit.PortMoved);
            var written = OmsiRoadPieceDefinition.Parse(edit.Model.Generated.Sco);
            Assert.AreEqual(4.0, written.Mouths[0].Upstream.Radius, 1e-9);
            Assert.AreEqual(OmsiRoadPieceCornerKind.Flat, written.Mouths[0].Downstream.Kind);
            Assert.AreEqual(plan.Model.Layout.Arm.Length, written.Mouths[0].ArmLength.Value, 1e-6, "the arm keeps its length");
            Assert.IsNull(stored.Mouths[0].ArmLength, "the stored definition is not changed");
        }

        [Test]
        public void ACornerThatNeedsALongerArmIsRefusedWithTheReason()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());
            var stored = OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco);

            var edit = OmsiRoadPieceEditing.Plan(stored, definition => definition.Mouths[0].Upstream.Flare = 30.0, ReadInstalled);

            Assert.IsFalse(edit.CanApply);
            Assert.IsNotNull(edit.Problem);
            Assert.IsNull(plan.Problem);
        }

        [Test]
        public void ANewAngleMovesThePortAndIsRefused()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var plan = PlanEast(session.Read());
            var stored = OmsiRoadPieceDefinition.Parse(plan.Model.Generated.Sco);

            var edit = OmsiRoadPieceEditing.Plan(stored, definition => definition.Mouths[0].AngleDegrees = 60.0, ReadInstalled);

            Assert.IsFalse(edit.CanApply);
            Assert.IsTrue(edit.PortMoved || edit.Problem != null);
        }

        [Test]
        public void ThePieceChangedInTheMapStaysConnectedAndUndoRestoresEveryFile()
        {
            var session = OmsiMapSession.OpenProject(Path.Combine(mapFolder, "global.cfg"), Path.Combine(root, "Projects", "Editing.omproj"));
            var summary = session.Read();
            var plan = PlanEast(summary);
            var inserted = session.InsertRoadPiece(summary, plan, "Test", new OmsiRoadRequest { EndX = 160.0, EndY = 140.0, EndHeight = 2.0, HeightMode = OmsiRoadHeightMode.Manual });
            Assert.IsTrue(inserted.Succeeded, inserted.Problem);
            var tile = summary.Tiles[0];
            var piece = inserted.Piece;
            var stored = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            var before = new Dictionary<string, byte[]>
            {
                ["global.cfg"] = session.Workspace.ReadAllBytes("global.cfg"), ["tile_0_0.map"] = session.Workspace.ReadAllBytes("tile_0_0.map")
            };

            var edit = OmsiRoadPieceEditing.Plan(stored, definition => definition.Mouths[0].Upstream.Radius = 3.0, ReadInstalled);
            Assert.IsTrue(edit.CanApply, edit.Problem);
            var rebuilt = session.RebuildRoadPiece(summary, tile, piece, edit.Model, "Test");

            Assert.IsTrue(rebuilt.Succeeded, string.Join("; ", rebuilt.Blockers));
            var now = OmsiRoadPieceEditing.Read(ReadInstalled(piece.AssetPath));
            Assert.AreEqual(3.0, now.Mouths[0].Upstream.Radius, 1e-9);
            session.Undo(summary, rebuilt.Change);
            foreach (var pair in before)
                CollectionAssert.AreEqual(pair.Value, session.Workspace.ReadAllBytes(pair.Key), pair.Key);
        }
    }
}
