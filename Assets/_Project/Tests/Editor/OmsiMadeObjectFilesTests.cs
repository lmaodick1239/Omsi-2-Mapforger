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
    /// Writing the folders of made objects faster with the same bytes (ADR 106, 15 December 2026): textures of a version made again are hard
    /// links of its former folder's files, never of the installation's; the folder name is the first free one as before; the object library
    /// lists only the editor's own folders again after a change.
    /// </summary>
    public sealed class OmsiMadeObjectFilesTests
    {
        private const string ProfilePath = @"Splines\Test\road.sli";

        // Two textures, one with a .dds and a .cfg, as a road profile has them.
        private const string Profile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-7\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-4\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n4\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n7\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n0\r\n-2\r\n0.1\r\n3.6\r\n1\r\n[path]\r\n0\r\n2\r\n0.1\r\n3.6\r\n0\r\n";

        private static readonly string[] TextureFiles = { "side.bmp", "asphalt.bmp", "asphalt.dds", "asphalt.bmp.cfg" };

        private string installation;
        private string textures;

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        [SetUp]
        public void CreateInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-made-files-" + Guid.NewGuid().ToString("N"));
            textures = Path.Combine(installation, "Splines", "Test", "texture");
            Directory.CreateDirectory(textures);
            File.WriteAllText(Path.Combine(installation, "Splines", "Test", "road.sli"), Profile);
            var random = new Random(11);
            foreach (var name in TextureFiles)
            {
                var bytes = new byte[name.EndsWith(".cfg", StringComparison.Ordinal) ? 40 : 20000];
                random.NextBytes(bytes);
                File.WriteAllBytes(Path.Combine(textures, name), bytes);
            }
        }

        [TearDown]
        public void RemoveInstallation()
        {
            // Junctions a test left go by themselves, never through to their targets.
            OmsiGeneratedObjectStore.ClaimingFolder = null;
            OmsiFolderTree.Delete(installation);
        }

        private OmsiGeneratedObject Piece()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), ProfilePath);
            return OmsiJunctionGenerator.StraightPiece(ProfilePath, profile, 12, "Test piece");
        }

        private string FolderOf(string assetPath)
        {
            return Path.GetDirectoryName(OmsiRelativePath.Resolve(installation, assetPath));
        }

        /// <summary>Every file of a folder by its path inside it, with its bytes.</summary>
        private static SortedDictionary<string, byte[]> Contents(string folder)
        {
            var result = new SortedDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                result[file.Substring(folder.Length)] = File.ReadAllBytes(file);
            return result;
        }

        private static void AssertSameContents(SortedDictionary<string, byte[]> expected, SortedDictionary<string, byte[]> actual)
        {
            CollectionAssert.AreEqual(expected.Keys.ToArray(), actual.Keys.ToArray());
            foreach (var pair in expected)
                CollectionAssert.AreEqual(pair.Value, actual[pair.Key], pair.Key);
        }

        /// <summary>No file of the folder is the installation's own file under a second name.</summary>
        private void AssertNoLinkToTheInstallation(string folder)
        {
            foreach (var file in Directory.GetFiles(Path.Combine(folder, "texture")))
                foreach (var source in TextureFiles)
                    Assert.IsFalse(OmsiHardLinks.SameFile(file, Path.Combine(textures, source)), file + " is a link of " + source);
        }

        [Test]
        public void AnObjectMadeAgainLinksTheTexturesOfItsFormerFolderWithTheSameBytes()
        {
            var piece = Piece();
            var first = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece);
            Assert.AreEqual(4, first.CopiedFiles);
            Assert.AreEqual(0, first.LinkedFiles);

            var second = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, first.AssetPath);
            var copied = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece);

            Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Test piece_2\Test piece_2.sco", second.AssetPath);
            Assert.AreEqual(IsWindows ? 4 : 0, second.LinkedFiles);
            Assert.AreEqual(4, second.LinkedFiles + second.CopiedFiles);
            // Linked or copied, the folder holds the same bytes, and the .sco kept in memory is the one on the disk.
            var linkedContents = Contents(FolderOf(second.AssetPath));
            AssertSameContents(Contents(FolderOf(copied.AssetPath)), RenameSco(linkedContents, "Test piece_2", "Test piece_3"));
            CollectionAssert.AreEqual(File.ReadAllBytes(OmsiRelativePath.Resolve(installation, second.AssetPath)), second.ScoBytes);
            foreach (var name in TextureFiles)
            {
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(textures, name)), linkedContents["\\texture\\" + name], name);
                if (IsWindows)
                    Assert.IsTrue(OmsiHardLinks.SameFile(Path.Combine(FolderOf(first.AssetPath), "texture", name), Path.Combine(FolderOf(second.AssetPath), "texture", name)));
            }
            AssertNoLinkToTheInstallation(FolderOf(first.AssetPath));
            AssertNoLinkToTheInstallation(FolderOf(second.AssetPath));

            // Deleting the former folder leaves the new one whole.
            OmsiGeneratedObjectStore.Remove(installation, first.AssetPath);
            foreach (var name in TextureFiles)
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(textures, name)), File.ReadAllBytes(Path.Combine(FolderOf(second.AssetPath), "texture", name)));
        }

        private static SortedDictionary<string, byte[]> RenameSco(SortedDictionary<string, byte[]> contents, string from, string to)
        {
            var result = new SortedDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in contents)
                result[pair.Key.Replace(from + ".sco", to + ".sco")] = pair.Value;
            return result;
        }

        [Test]
        public void ATextureThatChangedInTheInstallationIsCopiedAgain()
        {
            var piece = Piece();
            var first = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece);
            var side = Path.Combine(textures, "side.bmp");
            var formerSide = Path.Combine(FolderOf(first.AssetPath), "texture", "side.bmp");
            // Same length and time of last change, but other bytes at the end.
            var bytes = File.ReadAllBytes(side);
            bytes[bytes.Length - 10] ^= 0xFF;
            File.WriteAllBytes(side, bytes);
            File.SetLastWriteTimeUtc(side, File.GetLastWriteTimeUtc(formerSide));
            // Another length.
            var asphalt = Path.Combine(textures, "asphalt.bmp");
            File.WriteAllBytes(asphalt, File.ReadAllBytes(asphalt).Concat(new byte[] { 1 }).ToArray());

            var second = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, first.AssetPath);

            Assert.AreEqual(IsWindows ? 2 : 0, second.LinkedFiles);
            Assert.AreEqual(IsWindows ? 2 : 4, second.CopiedFiles);
            foreach (var name in TextureFiles)
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(textures, name)), File.ReadAllBytes(Path.Combine(FolderOf(second.AssetPath), "texture", name)), name);
            Assert.IsFalse(OmsiHardLinks.SameFile(formerSide, Path.Combine(FolderOf(second.AssetPath), "texture", "side.bmp")));
        }

        [Test]
        public void NothingOutsideTheEditorsFolderIsLinkedNorTheInstallationsFileItself()
        {
            var piece = Piece();
            // A former object outside Sceneryobjects\Mapforge with true copies of the textures: copied, not linked.
            var outside = Path.Combine(installation, "Sceneryobjects", "Other", "Thing");
            Directory.CreateDirectory(Path.Combine(outside, "texture"));
            foreach (var name in TextureFiles)
                File.Copy(Path.Combine(textures, name), Path.Combine(outside, "texture", name));
            File.WriteAllText(Path.Combine(outside, "Thing.sco"), "[mesh]\r\nmodel.x\r\n");

            var fromOutside = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, @"Sceneryobjects\Other\Thing\Thing.sco");
            var climbing = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, @"Sceneryobjects\Mapforge\..\Other\Thing\Thing.sco");

            Assert.AreEqual(0, fromOutside.LinkedFiles);
            Assert.AreEqual(4, fromOutside.CopiedFiles);
            Assert.AreEqual(0, climbing.LinkedFiles);
            AssertNoLinkToTheInstallation(FolderOf(fromOutside.AssetPath));

            // A former folder below Mapforge whose texture is the installation's very file (a link made by hand) is copied from, never linked again.
            if (!IsWindows)
                return;
            var handMade = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project", "By hand");
            Directory.CreateDirectory(Path.Combine(handMade, "texture"));
            foreach (var name in TextureFiles)
                Assert.IsTrue(CreateHardLink(Path.Combine(handMade, "texture", name), Path.Combine(textures, name), IntPtr.Zero), name);
            File.WriteAllText(Path.Combine(handMade, "By hand.sco"), "[mesh]\r\nmodel.x\r\n");

            var fromHandMade = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, @"Sceneryobjects\Mapforge\Project\By hand\By hand.sco");

            Assert.AreEqual(0, fromHandMade.LinkedFiles);
            Assert.AreEqual(4, fromHandMade.CopiedFiles);
            AssertNoLinkToTheInstallation(FolderOf(fromHandMade.AssetPath));
        }

        [Test]
        public void AFileTheEditorMakesIsWrittenAndNeverWritesIntoALinkedTexture()
        {
            var piece = Piece();
            var first = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece);
            // An own file of the same name as a linked texture replaces it in the new folder only.
            piece.Files[@"texture\side.bmp"] = new byte[] { 9, 9, 9 };

            var second = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, first.AssetPath);

            CollectionAssert.AreEqual(new byte[] { 9, 9, 9 }, File.ReadAllBytes(Path.Combine(FolderOf(second.AssetPath), "texture", "side.bmp")));
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(textures, "side.bmp")), File.ReadAllBytes(Path.Combine(FolderOf(first.AssetPath), "texture", "side.bmp")));
        }

        [Test]
        public void TheFolderNameIsTheFirstFreeNumberAsBefore()
        {
            var project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project");
            foreach (var name in new[] { "Road piece 7", "Road piece 7_2", "road PIECE 7_3", "Road piece 7_5", "Road piece 70", "Road piece 7_4x" })
                Directory.CreateDirectory(Path.Combine(project, name));
            // A file of a free name does not take it, as Directory.Exists said before.
            File.WriteAllText(Path.Combine(project, "Road piece 7_6"), string.Empty);

            Assert.AreEqual(OldFolderName(project, "Road piece 7"), OmsiGeneratedObjectStore.FreeFolderName(project, "Road piece 7"));
            Assert.AreEqual("Road piece 7_4", OmsiGeneratedObjectStore.FreeFolderName(project, "Road piece 7"));
            Assert.AreEqual("Junction", OmsiGeneratedObjectStore.FreeFolderName(project, "Junction"));
            Assert.AreEqual("Other", OmsiGeneratedObjectStore.FreeFolderName(Path.Combine(installation, "missing"), "Other"));

            var written = OmsiGeneratedObjectStore.Write(installation, "Project", "Road piece 7", Piece());
            Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Road piece 7_4\Road piece 7_4.sco", written);
            Assert.AreEqual(OldFolderName(project, "Road piece 7"), OmsiGeneratedObjectStore.FreeFolderName(project, "Road piece 7"));
        }

        [Test]
        public void AFolderNameRemovedOrDeletedAsUnusedIsNeverGivenAgainInTheSameRun()
        {
            var piece = Piece();
            var first = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Junction 3", piece);
            OmsiGeneratedObjectStore.Remove(installation, first.AssetPath);
            Assert.IsFalse(Directory.Exists(FolderOf(first.AssetPath)));

            // The same name again: caches by path must never see other contents under the removed folder's path.
            var second = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Junction 3", piece);
            Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Junction 3\Junction 3.sco", first.AssetPath);
            Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Junction 3_2\Junction 3_2.sco", second.AssetPath);

            // A folder deleted as unused is not given again either.
            var project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project");
            var scan = OmsiMadeObjects.Find(installation, "Project", null, null);
            Assert.AreEqual(1, scan.Unused.Count);
            CollectionAssert.AreEqual(new[] { "Junction 3_2" }, OmsiMadeObjects.DeleteUnused(scan, new List<string>()));
            Assert.AreEqual("Junction 3_3", OmsiGeneratedObjectStore.FreeFolderName(project, "Junction 3"));
            Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Junction 3_3\Junction 3_3.sco", OmsiGeneratedObjectStore.Write(installation, "Project", "Junction 3", piece));

            // Another project folder of the same names is not touched by them.
            Assert.AreEqual("Junction 3", OmsiGeneratedObjectStore.FreeFolderName(Path.Combine(installation, "Sceneryobjects", "Mapforge", "Other"), "Junction 3"));
        }

        [Test]
        public void AWriteThatFailsHalfWayRemovesItsFolderAndKeepsTheError()
        {
            var piece = Piece();
            // A file name the disk refuses makes the write fail after the folder, the model and the textures are there.
            piece.Files["texture\\bad?name.bmp"] = new byte[] { 1 };
            var project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project");

            var failure = Assert.Catch<Exception>(() => OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Broken", piece));

            Assert.IsFalse(Directory.Exists(Path.Combine(project, "Broken")), "the half-written folder is removed");
            Assert.IsTrue(Directory.Exists(project), "the project folder stays");
            CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(project), "nothing of the half-written object stays");
            Assert.IsFalse(failure.Data.Contains(OmsiGeneratedObjectStore.CleanupFailureKey), "removing the half-written folder did not fail");
            // Its name stays taken.
            Assert.AreEqual("Broken_2", OmsiGeneratedObjectStore.FreeFolderName(project, "Broken"));
        }

        [Test]
        public void AFolderMadeByAnotherProgramInBetweenIsNeverTakenNorRemoved()
        {
            var piece = Piece();
            var project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project");
            var foreign = Path.Combine(project, "Busy");
            var foreignFile = Path.Combine(foreign, "texture", "own.bmp");
            // Another editor window makes the folder of the name just found free, with a file in it, before this one makes it.
            OmsiGeneratedObjectStore.ClaimingFolder = folder =>
            {
                if (!string.Equals(Path.GetFileName(folder), "Busy", StringComparison.OrdinalIgnoreCase) || Directory.Exists(foreign))
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(foreignFile));
                File.WriteAllBytes(foreignFile, new byte[] { 4, 5, 6 });
            };
            try
            {
                // A write that fails: the half-written folder is its own, under the next name, and the other folder stays whole.
                piece.Files["texture\\bad?name.bmp"] = new byte[] { 1 };
                var failure = Assert.Catch<Exception>(() => OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Busy", piece));
                Assert.IsFalse(failure.Data.Contains(OmsiGeneratedObjectStore.CleanupFailureKey));
                Assert.IsFalse(Directory.Exists(Path.Combine(project, "Busy_2")), "the half-written folder of its own is removed");
                CollectionAssert.AreEqual(new byte[] { 4, 5, 6 }, File.ReadAllBytes(foreignFile));
                CollectionAssert.AreEqual(new[] { foreignFile }, Directory.GetFiles(foreign, "*", SearchOption.AllDirectories));

                // A write that works lands under a further name and leaves the other folder as it is.
                piece.Files.Remove("texture\\bad?name.bmp");
                var written = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Busy", piece);
                Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Busy_3\Busy_3.sco", written.AssetPath);
                CollectionAssert.AreEqual(new[] { foreignFile }, Directory.GetFiles(foreign, "*", SearchOption.AllDirectories));
            }
            finally
            {
                OmsiGeneratedObjectStore.ClaimingFolder = null;
            }

            // A file of the name taken in between is skipped the same way.
            OmsiGeneratedObjectStore.ClaimingFolder = folder =>
            {
                if (string.Equals(Path.GetFileName(folder), "Plain", StringComparison.OrdinalIgnoreCase) && !File.Exists(folder))
                    File.WriteAllText(folder, "not a folder");
            };
            try
            {
                Assert.AreEqual(@"Sceneryobjects\Mapforge\Project\Plain_2\Plain_2.sco", OmsiGeneratedObjectStore.Write(installation, "Project", "Plain", piece));
                Assert.AreEqual("not a folder", File.ReadAllText(Path.Combine(project, "Plain")));
            }
            finally
            {
                OmsiGeneratedObjectStore.ClaimingFolder = null;
            }
        }

        [Test]
        public void AFolderIsMadeOnlyWhenNothingOfItsNameIsThere()
        {
            var parent = Path.Combine(installation, "Claims");
            Directory.CreateDirectory(parent);
            var folder = Path.Combine(parent, "One");
            Assert.IsTrue(OmsiFolderTree.TryCreateNew(folder));
            Assert.IsTrue(Directory.Exists(folder));
            Assert.IsFalse(OmsiFolderTree.TryCreateNew(folder), "a folder that is there is not made again");
            File.WriteAllText(Path.Combine(parent, "Two"), string.Empty);
            Assert.IsFalse(OmsiFolderTree.TryCreateNew(Path.Combine(parent, "Two")), "a file of the name takes it");
            Assert.Catch<IOException>(() => OmsiFolderTree.TryCreateNew(Path.Combine(parent, "Missing", "Three")), "the parent must be there");
        }

        [Test]
        public void DeletingAnObjectFolderNeverGoesThroughAJunction()
        {
            if (!IsWindows)
                return;
            var piece = Piece();
            var project = Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project");
            // Folders outside the editor's folder with a file each, as the game's own folders would be.
            var outside = Path.Combine(installation, "Outside");
            var targets = new List<string>();
            for (var index = 0; index < 4; index++)
            {
                var target = Path.Combine(outside, "Target " + index);
                Directory.CreateDirectory(Path.Combine(target, "deep"));
                File.WriteAllBytes(Path.Combine(target, "deep", "keep.bmp"), new byte[] { (byte)index, 7, 7 });
                targets.Add(target);
            }

            // Remove: a junction inside the folder of an object loses only the link.
            var removed = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Removed", piece);
            MakeJunction(Path.Combine(FolderOf(removed.AssetPath), "texture", "linked"), targets[0]);
            OmsiGeneratedObjectStore.Remove(installation, removed.AssetPath);
            Assert.IsFalse(Directory.Exists(FolderOf(removed.AssetPath)));

            // Deleting unused folders: a junction inside one loses only the link and is not counted, a folder that is a junction is not
            // the editor's and stays with what it leads to.
            var unused = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Unused", piece);
            var ownBytes = Directory.GetFiles(FolderOf(unused.AssetPath), "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
            MakeJunction(Path.Combine(FolderOf(unused.AssetPath), "linked"), targets[1]);
            var linkedObject = MakeJunction(Path.Combine(project, "Linked object"), targets[2]);
            var scan = OmsiMadeObjects.Find(installation, "Project", null, null);
            CollectionAssert.AreEqual(new[] { "Unused" }, scan.Objects.Select(item => item.Name).ToArray());
            Assert.AreEqual(ownBytes, scan.Objects[0].Bytes, "nothing behind the junction is counted");
            OmsiMadeObjects.MeasureFreedBytes(scan);
            Assert.AreEqual(ownBytes, scan.Objects[0].FreedBytes);
            var problems = new List<string>();
            CollectionAssert.AreEqual(new[] { "Unused" }, OmsiMadeObjects.DeleteUnused(scan, problems));
            CollectionAssert.IsEmpty(problems);
            Assert.IsFalse(Directory.Exists(FolderOf(unused.AssetPath)));
            Assert.IsTrue(OmsiFolderTree.IsLink(linkedObject), "the folder that is a junction stays");

            // A folder that is itself a junction, and one whose target is gone, are taken away by themselves.
            var link = MakeJunction(Path.Combine(installation, "Link"), targets[3]);
            OmsiFolderTree.Delete(link);
            Assert.IsFalse(Directory.Exists(link));
            var gone = Path.Combine(outside, "Gone");
            Directory.CreateDirectory(gone);
            var dangling = MakeJunction(Path.Combine(installation, "Dangling"), gone);
            Directory.Delete(gone);
            OmsiFolderTree.Delete(dangling);
            Assert.IsFalse(Directory.Exists(dangling) || File.Exists(dangling), "the junction without a target is gone");

            for (var index = 0; index < targets.Count; index++)
                CollectionAssert.AreEqual(new byte[] { (byte)index, 7, 7 }, File.ReadAllBytes(Path.Combine(targets[index], "deep", "keep.bmp")), "target " + index);
            OmsiFolderTree.Delete(linkedObject);
        }

        [Test]
        public void TheFileIdentityIsReadWithTheNativeLayout()
        {
            Assert.AreEqual(52, OmsiHardLinks.InformationSize);
            if (!IsWindows)
                return;
            var file = Path.Combine(textures, "side.bmp");
            var copy = Path.Combine(textures, "side copy.bmp");
            File.Copy(file, copy);
            Assert.IsTrue(OmsiHardLinks.SameFile(file, file));
            Assert.IsTrue(OmsiHardLinks.SameFile(file, Path.Combine(textures, ".", "side.bmp")));
            Assert.IsFalse(OmsiHardLinks.SameFile(file, copy), "a copy with the same bytes is another file");
        }

        [Test]
        public void NothingIsLinkedThroughAJunctionOnTheWay()
        {
            if (!IsWindows)
                return;
            var piece = Piece();
            var store = Path.Combine(installation, "Sceneryobjects", "Mapforge");
            var junctions = new List<string>();
            try
            {
                // A former folder below Mapforge that is a junction to a folder elsewhere holding true copies of the textures.
                var elsewhere = Path.Combine(installation, "Elsewhere", "Linked");
                Directory.CreateDirectory(Path.Combine(elsewhere, "texture"));
                foreach (var name in TextureFiles)
                    File.Copy(Path.Combine(textures, name), Path.Combine(elsewhere, "texture", name));
                File.WriteAllText(Path.Combine(elsewhere, "Linked.sco"), "[mesh]\r\nmodel.x\r\n");
                Directory.CreateDirectory(Path.Combine(store, "Project"));
                junctions.Add(MakeJunction(Path.Combine(store, "Project", "Linked"), elsewhere));

                var throughFormer = OmsiGeneratedObjectStore.WriteObject(installation, "Project", "Test piece", piece, @"Sceneryobjects\Mapforge\Project\Linked\Linked.sco");
                Assert.AreEqual(0, throughFormer.LinkedFiles);
                Assert.AreEqual(4, throughFormer.CopiedFiles);

                // A project folder that is a junction: the former and the new folder both lie behind it.
                var joined = Path.Combine(installation, "Elsewhere", "Joined");
                Directory.CreateDirectory(joined);
                junctions.Add(MakeJunction(Path.Combine(store, "Joined"), joined));
                var first = OmsiGeneratedObjectStore.WriteObject(installation, "Joined", "Test piece", piece);
                var second = OmsiGeneratedObjectStore.WriteObject(installation, "Joined", "Test piece", piece, first.AssetPath);
                Assert.AreEqual(0, second.LinkedFiles);
                Assert.AreEqual(4, second.CopiedFiles);
                foreach (var name in TextureFiles)
                    Assert.IsFalse(OmsiHardLinks.SameFile(Path.Combine(FolderOf(first.AssetPath), "texture", name), Path.Combine(FolderOf(second.AssetPath), "texture", name)), name);
            }
            finally
            {
                // The junctions go by themselves first, so deleting the test's folder never follows them.
                foreach (var junction in junctions)
                    if (Directory.Exists(junction))
                        Directory.Delete(junction);
            }
        }

        /// <summary>A directory junction made with mklink /J, which needs no administrator rights.</summary>
        private static string MakeJunction(string link, string target)
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = System.Diagnostics.Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.AreEqual(0, process.ExitCode, "mklink /J failed: " + output);
            }
            Assert.IsTrue((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, link + " is a junction");
            return link;
        }

        /// <summary>The name as the store gave it before 15 December 2026: one Directory.Exists per number.</summary>
        private static string OldFolderName(string projectFolder, string name)
        {
            var folderName = name;
            for (var number = 2; Directory.Exists(Path.Combine(projectFolder, folderName)); number++)
                folderName = name + "_" + number;
            return folderName;
        }

        [Test]
        public void TheLibraryListsOnlyTheEditorsFoldersAgainAndMatchesAFullListing()
        {
            WriteSco(@"Sceneryobjects\Houses\House.sco", "[groups]\r\n1\r\nBuildings\r\n[mesh]\r\nhouse.o3d\r\n");
            WriteSco(@"Sceneryobjects\Mapforge\Project\Old\Old.sco", "[groups]\r\n1\r\nMapforge\r\n[splinehelper]\r\n");
            WriteSco(@"Sceneryobjects\Mapforge\Project\Kept\Kept.sco", "[groups]\r\n1\r\nMapforge\r\n");
            WriteSco(@"Splines\Mapforge\Project\Old road.sli", "[texture]\r\nx.bmp\r\n");
            var steam = new string[0];
            var first = OmsiInstallationCatalog.Scan(installation, steam);
            Assert.IsFalse(first.IsRefresh);

            // The editor makes and deletes objects and road types; a folder name freed by deleting is taken again with other contents.
            Directory.Delete(Path.Combine(installation, "Sceneryobjects", "Mapforge", "Project", "Old"), true);
            WriteSco(@"Sceneryobjects\Mapforge\Project\New\New.sco", "[groups]\r\n2\r\nMapforge\r\nRoads\r\n");
            WriteSco(@"Sceneryobjects\Mapforge\Project\Kept\Kept.sco", "[groups]\r\n1\r\nOther group\r\n[splinehelper]\r\n");
            File.SetLastWriteTimeUtc(OmsiRelativePath.Resolve(installation, @"Sceneryobjects\Mapforge\Project\Kept\Kept.sco"), DateTime.UtcNow.AddMinutes(1));
            WriteSco(@"Splines\Mapforge\Project\New road.sli", "[texture]\r\nx.bmp\r\n");

            var refreshed = OmsiInstallationCatalog.Refresh(first, installation, steam);
            var full = OmsiInstallationCatalog.Scan(installation, steam);

            Assert.IsTrue(refreshed.IsRefresh);
            Assert.AreSame(first.Origins, refreshed.Origins);
            Assert.AreEqual(2, refreshed.FilesRead, "only the new and the changed object are read");
            CollectionAssert.AreEqual(full.Objects, refreshed.Objects);
            CollectionAssert.AreEqual(full.SplineProfiles, refreshed.SplineProfiles);
            CollectionAssert.AreEquivalent(full.Groups.Keys, refreshed.Groups.Keys);
            foreach (var pair in full.Groups)
                CollectionAssert.AreEqual(pair.Value, refreshed.Groups[pair.Key], pair.Key);
            CollectionAssert.AreEquivalent(full.Categories, refreshed.Categories);

            // Other folders left out now: the whole installation is listed again.
            var excluded = OmsiInstallationCatalog.Refresh(refreshed, installation, steam, new[] { @"Sceneryobjects\Houses" });
            Assert.IsFalse(excluded.IsRefresh);
            CollectionAssert.DoesNotContain(excluded.Objects, @"Sceneryobjects\Houses\House.sco");
            Assert.IsFalse(OmsiInstallationCatalog.Refresh(null, installation, steam).IsRefresh);
        }

        private void WriteSco(string relative, string text)
        {
            var path = OmsiRelativePath.Resolve(installation, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes(text));
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
    }
}
