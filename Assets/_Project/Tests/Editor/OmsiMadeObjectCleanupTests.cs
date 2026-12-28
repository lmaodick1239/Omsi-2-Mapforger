using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The offer to delete old made objects after an export (ADR 036, addendum of 15 December 2026): what counts as unused, what
    /// deleting gives back with hard links, and that nothing is deleted before the person agrees.
    /// </summary>
    public sealed class OmsiMadeObjectCleanupTests
    {
        private string installation;
        private string project;

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        [SetUp]
        public void CreateInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-cleanup-" + Guid.NewGuid().ToString("N"));
            project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Test");
            Directory.CreateDirectory(project);
            Directory.CreateDirectory(Path.Combine(installation, "maps"));
        }

        [TearDown]
        public void RemoveInstallation()
        {
            if (Directory.Exists(installation))
                Directory.Delete(installation, true);
        }

        private string Made(string name, int bytes = 1000)
        {
            var folder = Path.Combine(project, name);
            Directory.CreateDirectory(Path.Combine(folder, "texture"));
            File.WriteAllBytes(Path.Combine(folder, "model.x"), new byte[bytes]);
            return folder;
        }

        private static string AssetOf(string name)
        {
            return @"Sceneryobjects\Mapforge\Test\" + name + @"\" + name + ".sco";
        }

        private static void TileNaming(string folder, params string[] names)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "tile_0_0.map"), string.Concat(names.Select(name => "[object]\r\n0\r\n" + AssetOf(name) + "\r\n")));
        }

        private OmsiMadeObjectCleanup Prepare(string workspace, IEnumerable<string> keep, IEnumerable<string> extra)
        {
            return OmsiMadeObjectCleanup.Prepare(installation, "Test", workspace, keep, extra);
        }

        [Test]
        public void EveryWayAFolderCanBeNamedKeepsItAndOnlyTheNamelessOneIsOffered()
        {
            foreach (var name in new[] { "In map", "In chrono", "In workspace", "In export", "Other project", "Undo", "Unused" })
                Made(name);
            TileNaming(Path.Combine(installation, "maps", "Town"), "In map");
            TileNaming(Path.Combine(installation, "maps", "Town", "Chrono", "Works"), "In chrono");
            var workspace = Path.Combine(installation, "Projects", "Test.workspace");
            TileNaming(workspace, "In workspace");
            // An export outside the installation's maps folder, and the workspace of another project of the same name.
            var export = Path.Combine(installation, "Elsewhere", "Town (Mapforge)");
            TileNaming(export, "In export");
            var otherWorkspace = Path.Combine(installation, "Projects", "Test copy.workspace");
            TileNaming(otherWorkspace, "Other project");

            var offer = Prepare(workspace, new[] { AssetOf("Undo") }, new[] { export, otherWorkspace });

            Assert.IsNotNull(offer);
            CollectionAssert.AreEqual(new[] { "Unused" }, offer.Scan.Unused.Select(item => item.Name));
            Assert.AreEqual(7, offer.Scan.Objects.Count);
            Assert.IsFalse(offer.Done);
            // Without the extra folders the export and the other project's folder would be offered: they count only when asked about.
            var without = Prepare(workspace, new[] { AssetOf("Undo") }, null);
            CollectionAssert.AreEquivalent(new[] { "In export", "Other project", "Unused" }, without.Scan.Unused.Select(item => item.Name));
        }

        [Test]
        public void ANameThatOnlyStartsLikeAnotherFolderDoesNotKeepIt()
        {
            Made("Piece 1");
            Made("Piece 10");
            TileNaming(Path.Combine(installation, "maps", "Town"), "Piece 10");

            var offer = Prepare(null, null, null);

            CollectionAssert.AreEqual(new[] { "Piece 1" }, offer.Scan.Unused.Select(item => item.Name));
        }

        [Test]
        public void NothingIsOfferedWhenEverythingIsNamedOrAMapCannotBeRead()
        {
            Made("Used");
            TileNaming(Path.Combine(installation, "maps", "Town"), "Used");
            Assert.IsNull(Prepare(null, null, null));
            Assert.IsNull(OmsiMadeObjectCleanup.Prepare(installation, "NoSuchProject", null, null, null));

            if (!IsWindows)
                return;
            // A tile file that cannot be read may name anything: nothing counts as unused then.
            Made("Unused");
            using (new FileStream(Path.Combine(installation, "maps", "Town", "tile_0_0.map"), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.IsNull(Prepare(null, null, null));
        }

        [Test]
        public void PreparingDeletesNothingAndDeletingNeedsTheOfferAndWorksOnce()
        {
            Made("Unused A");
            Made("Unused B");
            var offer = Prepare(null, null, null);

            Assert.IsTrue(Directory.Exists(Path.Combine(project, "Unused A")));
            Assert.IsTrue(Directory.Exists(Path.Combine(project, "Unused B")));
            Assert.IsFalse(offer.Done);

            var problems = new List<string>();
            CollectionAssert.AreEquivalent(new[] { "Unused A", "Unused B" }, offer.Delete(problems));
            CollectionAssert.IsEmpty(problems);
            Assert.IsTrue(offer.Done);
            Assert.IsFalse(Directory.Exists(Path.Combine(project, "Unused A")));
            Assert.Throws<InvalidOperationException>(() => offer.Delete(problems));
        }

        [Test]
        public void ANamedFolderSurvivesDeletingTheRest()
        {
            Made("Kept");
            Made("Unused");
            TileNaming(Path.Combine(installation, "maps", "Town"), "Kept");

            Prepare(null, null, null).Delete(new List<string>());

            Assert.IsTrue(Directory.Exists(Path.Combine(project, "Kept")));
            Assert.IsFalse(Directory.Exists(Path.Combine(project, "Unused")));
        }

        [Test]
        public void FoldersWithoutLinksFreeTheirWholeSize()
        {
            Made("Unused A", 5000);
            Made("Unused B", 7000);

            var scan = Prepare(null, null, null).Scan;

            Assert.AreEqual(12000, scan.UnusedBytes);
            Assert.AreEqual(12000, scan.UnusedFreedBytes);
        }

        [Test]
        public void ALinkedFileFreesSpaceOnlyWhenEveryNameOfItIsDeleted()
        {
            if (!IsWindows)
                Assert.Ignore("Hard links of files are counted on Windows only.");
            var kept = Made("Kept", 100);
            File.WriteAllBytes(Path.Combine(kept, "texture", "shared.bmp"), new byte[4000]);
            TileNaming(Path.Combine(installation, "maps", "Town"), "Kept");

            // A: shares one file with the kept folder and one with B, and has a file of its own.
            var a = Made("Unused A", 300);
            var b = Made("Unused B", 500);
            Link(Path.Combine(kept, "texture", "shared.bmp"), Path.Combine(a, "texture", "shared.bmp"));
            File.WriteAllBytes(Path.Combine(a, "texture", "pair.bmp"), new byte[2000]);
            Link(Path.Combine(a, "texture", "pair.bmp"), Path.Combine(b, "texture", "pair.bmp"));
            // C: a file with another name outside the project: it stays on the disk.
            var c = Made("Unused C", 700);
            var outside = Path.Combine(installation, "Splines", "road.bmp");
            Directory.CreateDirectory(Path.GetDirectoryName(outside));
            File.WriteAllBytes(outside, new byte[9000]);
            Link(outside, Path.Combine(c, "texture", "road.bmp"));

            var scan = Prepare(null, null, null).Scan;

            Assert.AreEqual(6300 + 2500 + 9700, scan.UnusedBytes, "sizes add up before links are looked at");
            // Not counted: shared.bmp (the kept folder keeps it) and road.bmp (another name outside); pair.bmp once, in A or B.
            Assert.AreEqual(300 + 2000 + 500 + 700, scan.UnusedFreedBytes);
            Assert.AreEqual(700, scan.Unused.Single(item => item.Name == "Unused C").FreedBytes);
            Assert.AreEqual(300 + 2000 + 500, scan.Unused.Where(item => item.Name != "Unused C").Sum(item => item.FreedBytes));
        }

        [Test]
        public void AFolderNamedAgainAfterTheScanIsKeptWhenDeleteIsPressedAndTheRestGoes()
        {
            Made("Piece 1");
            Made("Piece 10");
            var offer = Prepare(null, null, null);
            CollectionAssert.AreEquivalent(new[] { "Piece 1", "Piece 10" }, offer.Scan.Unused.Select(item => item.Name));

            // While the scan ran, a step built the junction in its former shape again: the tile file it would write back names that
            // version, in another case and with forward slashes. The same rule as the scan applies, so "Piece 1" is not kept by it.
            var tileText = "[object]\r\n0\r\n" + AssetOf("Piece 10").Replace('\\', '/').ToUpperInvariant() + "\r\n";
            var kept = offer.KeepAlso(new[] { "Sceneryobjects\\Other\\tree.sco", tileText });

            CollectionAssert.AreEqual(new[] { "Piece 10" }, kept);
            CollectionAssert.AreEqual(new[] { "Piece 1" }, offer.Scan.Unused.Select(item => item.Name));
            Assert.AreEqual(1000, offer.Scan.UnusedFreedBytes, "what deleting gives back is worked out again");
            var problems = new List<string>();
            CollectionAssert.AreEqual(new[] { "Piece 1" }, offer.Delete(problems));
            CollectionAssert.IsEmpty(problems);
            Assert.IsTrue(Directory.Exists(Path.Combine(project, "Piece 10")));
            Assert.IsFalse(Directory.Exists(Path.Combine(project, "Piece 1")));
            Assert.Throws<InvalidOperationException>(() => offer.KeepAlso(null));
        }

        [Test]
        public void KeepingNothingNewLeavesTheOfferAsItWas()
        {
            Made("Unused");
            var offer = Prepare(null, null, null);

            CollectionAssert.IsEmpty(offer.KeepAlso(null));
            CollectionAssert.IsEmpty(offer.KeepAlso(new[] { string.Empty, null, "Sceneryobjects\\Mapforge\\Other\\Unused\\Unused.sco" }));
            CollectionAssert.AreEqual(new[] { "Unused" }, offer.Scan.Unused.Select(item => item.Name));
        }

        [Test]
        public void AnUnreadableTileFileIsGivenAsTheReasonWhenNothingIsOffered()
        {
            if (!IsWindows)
                Assert.Ignore("A file held open blocks reading on Windows only.");
            Made("Unused");
            var town = Path.Combine(installation, "maps", "Town");
            TileNaming(town);

            using (new FileStream(Path.Combine(town, "tile_0_0.map"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.IsNull(OmsiMadeObjectCleanup.Prepare(installation, "Test", null, null, null, out var scan));
                Assert.IsNotNull(scan);
                StringAssert.Contains("tile_0_0.map", scan.Unreadable);
                Assert.IsTrue(scan.Objects.TrueForAll(item => item.Used));
            }

            Assert.IsNotNull(OmsiMadeObjectCleanup.Prepare(installation, "Test", null, null, null, out var again));
            Assert.IsNull(again.Unreadable);
            // Nothing offered because everything is named is no unreadable file.
            TileNaming(town, "Unused");
            Assert.IsNull(OmsiMadeObjectCleanup.Prepare(installation, "Test", null, null, null, out var named));
            Assert.IsNull(named.Unreadable);
            Assert.AreEqual(1, named.Objects.Count);
        }

        [Test]
        public void AFolderThatCannotBeDeletedIsNamedAndTheOthersAreDeleted()
        {
            if (!IsWindows)
                Assert.Ignore("A file held open blocks deleting on Windows only.");
            var held = Made("Held");
            Made("Free");
            var offer = Prepare(null, null, null);
            var problems = new List<string>();
            List<string> deleted;

            using (new FileStream(Path.Combine(held, "model.x"), FileMode.Open, FileAccess.Read, FileShare.None))
                deleted = offer.Delete(problems);

            CollectionAssert.AreEqual(new[] { "Free" }, deleted);
            Assert.AreEqual(1, problems.Count);
            StringAssert.StartsWith("Held: ", problems[0]);
            Assert.IsTrue(offer.Done);
            Assert.IsTrue(File.Exists(Path.Combine(held, "model.x")));
            Assert.IsFalse(Directory.Exists(Path.Combine(project, "Free")));
            Assert.Throws<InvalidOperationException>(() => offer.Delete(problems));
        }

        [Test]
        public void EveryKindOfStepGivesTheObjectFilesAndTileFilesItCouldBringBack()
        {
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Copy, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0)
            {
                AssetBefore = "before.sco",
                AssetAfter = "after.sco",
                ReplacedRecord = new OmsiObjectRecord { AssetPath = "replaced.sco" },
                ElementBefore = new OmsiAttachedObjectRecord { AssetPath = "element before.sco" },
                ElementAfter = new OmsiObjectRecord { AssetPath = "element after.sco" }
            };
            change.MovedAttachedObjects.Add(new OmsiAttachedObjectRecord { AssetPath = "moved.sco" });
            change.RemovedAttachedObjects.Add(new OmsiAttachedObjectRecord { AssetPath = "removed.sco" });
            change.AddedAttachedObjects.Add(new OmsiAttachedObjectRecord { AssetPath = "added.sco" });
            change.Files.Add(State("tile_0_0.map", "object tile before", "object tile after"));
            change.Files.Add(State("global.cfg", "not a tile", "not a tile either"));
            CollectionAssert.AreEquivalent(new[] { "object.sco", "before.sco", "after.sco", "replaced.sco", "element before.sco", "element after.sco",
                "moved.sco", "removed.sco", "added.sco" }, change.AssetPaths());
            CollectionAssert.AreEqual(new[] { "object tile before", "object tile after" }, change.TileTexts());

            var spline = new OmsiSplineChange(OmsiSplineChangeKind.Deletion);
            spline.ListSwaps.Add(new OmsiSplineListSwap
            {
                RowsBefore = new List<OmsiSplineAttachmentRecord> { new OmsiSplineAttachmentRecord { AssetPath = "row before.sco" } },
                RowsAfter = new List<OmsiSplineAttachmentRecord>()
            });
            spline.Files.Add(State(@"Chrono\Works\tile_0_0.map", null, "variant tile after"));
            CollectionAssert.AreEqual(new[] { "row before.sco" }, spline.AssetPaths());
            CollectionAssert.AreEqual(new[] { "variant tile after" }, spline.TileTexts());

            var rows = new OmsiAttachmentChange();
            rows.Added.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineAttachmentRecord>(null, new OmsiSplineAttachmentRecord { AssetPath = "row added.sco" }));
            rows.Removed.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineAttachmentRecord>(null, new OmsiSplineAttachmentRecord { AssetPath = "row removed.sco" }));
            rows.Files.Add(State("tile_1_0.map", "rows before", null));
            CollectionAssert.AreEqual(new[] { "row added.sco", "row removed.sco" }, rows.AssetPaths());
            CollectionAssert.AreEqual(new[] { "rows before" }, rows.TileTexts());

            var attached = new OmsiAttachedObjectChange();
            attached.Added.Add(new KeyValuePair<OmsiTileSummary, OmsiAttachedObjectRecord>(null, new OmsiAttachedObjectRecord { AssetPath = "hung.sco" }));
            attached.Removed.Add(new KeyValuePair<OmsiTileSummary, OmsiAttachedObjectRecord>(null, new OmsiAttachedObjectRecord { AssetPath = "taken off.sco" }));
            attached.Files.Add(State("tile_0_1.map", "attached before", "attached after"));
            CollectionAssert.AreEqual(new[] { "hung.sco", "taken off.sco" }, attached.AssetPaths());
            CollectionAssert.AreEqual(new[] { "attached before", "attached after" }, attached.TileTexts());

            var terrain = new OmsiTerrainChange();
            terrain.Files.Add(State("tile_0_0.map", "terrain tile before", "terrain tile after"));
            terrain.Files.Add(State("tile_0_0.map.terrain", "heights", "heights"));
            CollectionAssert.AreEqual(new[] { "terrain tile before", "terrain tile after" }, terrain.TileTexts());

            var tile = new OmsiTileChange(true, 0, 0);
            tile.Files.Add(State("tile_2_0.map", null, "new tile"));
            CollectionAssert.AreEqual(new[] { "new tile" }, tile.TileTexts());
            var revert = new OmsiTileRevertChange("tile_0_0.map", 0, 0);
            revert.Files.Add(State("tile_0_0.map", "edited tile", "original tile"));
            CollectionAssert.AreEqual(new[] { "edited tile", "original tile" }, revert.TileTexts());

            var roadType = new OmsiRoadTypeChange(Path.Combine(installation, "road.sli"), @"Splines\Mapforge\road.sli", Encoding.UTF8.GetBytes("profile before"), null);
            CollectionAssert.AreEqual(new[] { "profile before" }, roadType.Texts());
        }

        [Test]
        public void TheFilesOfAStepAreTakenWhenAskedAndDecodedWhenRead()
        {
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            change.Files.Add(State("tile_0_0.map", "before", "after"));

            var texts = change.TileTexts();
            change.Files.Clear();

            CollectionAssert.AreEqual(new[] { "before", "after" }, texts, "the step's files as they were when asked");
            CollectionAssert.IsEmpty(change.TileTexts());
        }

        [Test]
        public void AStateWithoutTheWordIsNeitherGivenNorDecodedForTheKeepList()
        {
            var plain = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            plain.Files.Add(State("tile_0_0.map", "[object]\r\nSceneryobjects\\Other\\tree.sco\r\n", null));
            var named = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            named.Files.Add(State("tile_1_0.map", null, "[object]\r\nSCENERYOBJECTS\\MAPFORGE\\TEST\\PIECE 1\\PIECE 1.SCO\r\n"));

            var texts = OmsiStateTexts.NamingMadeObjects(new[] { plain.TileTexts(), named.TileTexts() }).ToList();

            CollectionAssert.AreEqual(new[] { "[object]\r\nSCENERYOBJECTS\\MAPFORGE\\TEST\\PIECE 1\\PIECE 1.SCO\r\n" }, texts);
            CollectionAssert.AreEqual(new[] { "[object]\r\nSceneryobjects\\Other\\tree.sco\r\n" }, plain.TileTexts(), "the step's own texts stay whole");
        }

        [Test]
        public void TheWordIsFoundInAnyCaseAndPlaceButOnlyWhole()
        {
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(Encoding.ASCII.GetBytes("mapforge")));
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(Encoding.ASCII.GetBytes("x\\MaPfOrGe\\y")));
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(Encoding.ASCII.GetBytes("mapformapforge")), "after a near miss");
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("Straße\\Mapforge")).ToArray()));
            // "Grün\MAPFORGE" in Windows-1252: the ü is one byte above 0x7F.
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(new byte[] { 0x47, 0x72, 0xFC, 0x6E, 0x5C }.Concat(Encoding.ASCII.GetBytes("MAPFORGE")).ToArray()));
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(Encoding.ASCII.GetBytes("mapforg")));
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(Encoding.ASCII.GetBytes("map forge")));
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(new byte[0]));
            // Bytes that differ from a letter by the case bit alone are no letter: "-" (0x2D) is not "M" (0x4D) nor "m" (0x6D).
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(new byte[] { 0x0D, 0x01, 0x10, 0x06, 0x0F, 0x12, 0x07, 0x05 }));
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(new byte[] { 0xCD, 0xC1, 0xD0, 0xC6, 0xCF, 0xD2, 0xC7, 0xC5 }));
        }

        [Test]
        public void AUtf16StateIsSearchedByItsCodeUnits()
        {
            // The OMSI editor writes maps in UTF-16; their bytes hold no "mapforge" in ASCII.
            var text = "[object]\r\nGrün ā\\Sceneryobjects\\mApFoRgE\\Test\\Piece 1\\Piece 1.sco\r\n";
            var little = OmsiTextFile.Encode(text, OmsiTextEncoding.Utf16LittleEndian);
            var big = OmsiTextFile.Encode(text, OmsiTextEncoding.Utf16BigEndian);
            var plainLittle = OmsiTextFile.Encode("[object]\r\nSceneryobjects\\Other\\tree.sco", OmsiTextEncoding.Utf16LittleEndian);
            var plainBig = OmsiTextFile.Encode("[object]\r\nSceneryobjects\\Other\\tree.sco", OmsiTextEncoding.Utf16BigEndian);
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(little.Skip(2).ToArray()), "read as single bytes, the word is not there");
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(little));
            Assert.IsTrue(OmsiStateTexts.MayNameMadeObject(big));
            // A code unit above 0xFF whose low byte is a letter is no letter: U+016D is not "m".
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(OmsiTextFile.Encode("ŭapforge", OmsiTextEncoding.Utf16LittleEndian)));
            Assert.IsFalse(OmsiStateTexts.MayNameMadeObject(new byte[] { 0xFF, 0xFE, 0x6D }), "an odd byte at the end");

            var change = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            change.Files.Add(new OmsiObjectChange.FileState { RelativePath = "tile_0_0.map", Before = little, After = plainLittle });
            change.Files.Add(new OmsiObjectChange.FileState { RelativePath = "tile_1_0.map", Before = plainBig, After = big });

            CollectionAssert.AreEqual(new[] { text, text }, OmsiStateTexts.NamingMadeObjects(new[] { change.TileTexts() }));
        }

        [Test]
        public void AStateHeldByTwoStepsIsGivenOnceAndOtherPartsPassAsTheyAre()
        {
            var shared = Encoding.UTF8.GetBytes("Sceneryobjects\\Mapforge\\Test\\Piece 1\\Piece 1.sco");
            var copy = (byte[])shared.Clone();
            var first = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            first.Files.Add(new OmsiObjectChange.FileState { RelativePath = "tile_0_0.map", Before = shared, After = shared });
            var second = new OmsiSplineChange(OmsiSplineChangeKind.Deletion);
            second.Files.Add(new OmsiObjectChange.FileState { RelativePath = "tile_0_0.map", Before = shared, After = copy });
            var paths = new List<string> { "tree.sco", "tree.sco" };

            var texts = OmsiStateTexts.NamingMadeObjects(new IEnumerable<string>[] { first.TileTexts(), paths, second.TileTexts(), null }).ToList();

            // The same array once; an equal array of its own is a state of its own; plain paths are not looked at.
            CollectionAssert.AreEqual(new[] { "Sceneryobjects\\Mapforge\\Test\\Piece 1\\Piece 1.sco", "tree.sco", "tree.sco",
                "Sceneryobjects\\Mapforge\\Test\\Piece 1\\Piece 1.sco" }, texts);
            CollectionAssert.IsEmpty(OmsiStateTexts.NamingMadeObjects(null));
        }

        [Test]
        public void TheKeepListOfStepsKeepsAFolderOnlyThroughAStateNamingIt()
        {
            Made("Piece 1");
            Made("Piece 2");
            var offer = Prepare(null, null, null);
            var plain = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            plain.Files.Add(State("tile_0_0.map", "[object]\r\nSceneryobjects\\Other\\tree.sco\r\n", null));
            var named = new OmsiObjectChange(OmsiObjectChangeKind.Placement, null, new OmsiObjectRecord { AssetPath = "object.sco" }, 0);
            named.Files.Add(State("tile_0_0.map", null, "[object]\r\n" + AssetOf("Piece 2").ToUpperInvariant() + "\r\n"));

            var kept = OmsiMadeObjects.MarkUsed(offer.Scan, OmsiStateTexts.NamingMadeObjects(new[] { plain.TileTexts(), named.TileTexts() }), "steps");

            CollectionAssert.AreEqual(new[] { "Piece 2" }, kept);
            CollectionAssert.AreEqual(new[] { "Piece 1" }, offer.Scan.Unused.Select(item => item.Name));
        }

        private static OmsiObjectChange.FileState State(string relativePath, string before, string after)
        {
            return new OmsiObjectChange.FileState
            {
                RelativePath = relativePath,
                Before = before == null ? null : Encoding.UTF8.GetBytes(before),
                After = after == null ? null : Encoding.UTF8.GetBytes(after)
            };
        }

        private static void Link(string existing, string name)
        {
            Assert.IsTrue(CreateHardLink(name, existing, IntPtr.Zero), "linking " + name);
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
    }
}
