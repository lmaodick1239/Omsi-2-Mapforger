using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>Rewriting the road types of a project from their own description (ADR 101, addendum): Editor.OMSI side.</summary>
    public sealed class OmsiRoadTypeRewriteTests
    {
        private const string TwoLanes = "walk 3 | drive 3.25 back | drive 3.25 | walk 3";
        private string installation;

        [SetUp]
        public void MakeInstallation()
        {
            installation = Path.Combine(Path.GetTempPath(), "mapforge-roadrewrite-" + Guid.NewGuid().ToString("N"));
            var marcel = Path.Combine(installation, "Splines", "Marcel", "texture");
            Directory.CreateDirectory(marcel);
            foreach (var texture in new[] { "str_asphdrk.bmp", "str_side1.bmp", "str_gruenstreifen.bmp" })
                File.WriteAllBytes(Path.Combine(marcel, texture), new byte[] { 1 });
        }

        [TearDown]
        public void DeleteInstallation()
        {
            if (Directory.Exists(installation))
                Directory.Delete(installation, true);
        }

        /// <summary>The file as the writer made it before the kerbs were sloped: the pavement top starts at the kerb line itself.</summary>
        private void MakeOld(string assetPath)
        {
            var file = Path.Combine(installation, assetPath);
            var text = OmsiTextFile.Decode(File.ReadAllBytes(file));
            var old = string.Join("\r\n", text.Split(new[] { "\r\n" }, StringSplitOptions.None).Select(line => line == "3.265" ? "3.25" : line == "-3.265" ? "-3.25" : line));
            Assert.AreNotEqual(text, old, "the writer's kerb batter is no longer the 3.265 these tests expect");
            File.WriteAllBytes(file, OmsiTextFile.Encode(old, OmsiTextEncoding.Windows1252));
        }

        [Test]
        public void OnlyTheProjectsRoadTypesWithTheDescriptionAreFound()
        {
            var mine = OmsiRoadTypeStore.Write(installation, "Test", "B road", OmsiRoadType.Parse(TwoLanes));
            var first = OmsiRoadTypeStore.Write(installation, "Test", "A road", OmsiRoadType.Parse(TwoLanes));
            OmsiRoadTypeStore.Write(installation, "Elsewhere", "Town road", OmsiRoadType.Parse(TwoLanes));
            // A profile somebody put into the folder by hand, and one beside the textures.
            File.WriteAllText(Path.Combine(installation, "Splines", "Mapforge", "Test", "Hand made.sli"), "[texture]\r\na.bmp\r\n");

            var found = OmsiRoadTypeStore.ProjectRoadTypes(installation, "Test");

            CollectionAssert.AreEqual(new[] { first, mine }, found);
            Assert.IsEmpty(OmsiRoadTypeStore.ProjectRoadTypes(installation, "Nothing yet"));
        }

        [Test]
        public void AnOldFileIsWrittenAnewWithSlopedKerbsAndUndoRestoresItByteForByte()
        {
            var path = OmsiRoadTypeStore.Write(installation, "Test", "Town road", OmsiRoadType.Parse(TwoLanes));
            MakeOld(path);
            var file = Path.Combine(installation, path);
            var old = File.ReadAllBytes(file);
            var description = OmsiRoadTypeStore.Read(old).Describe();

            var rewrite = OmsiRoadTypeStore.PrepareRewrite(installation, path);

            Assert.IsFalse(rewrite.IsUnchanged);
            CollectionAssert.AreEqual(old, File.ReadAllBytes(file), "preparing writes no .sli");
            var change = rewrite.Apply();
            var now = File.ReadAllBytes(file);
            CollectionAssert.AreNotEqual(old, now);
            var lines = OmsiTextFile.Decode(now).Split(new[] { "\r\n" }, StringSplitOptions.None);
            CollectionAssert.Contains(lines, "3.265");
            Assert.AreEqual(description, OmsiRoadTypeStore.Read(now).Describe());
            FileAssert.DoesNotExist(file + ".tmp");
            // The path stays, so the roads that name it show the new file.
            Assert.AreEqual(path, change.AssetPath);

            change.Undo();
            CollectionAssert.AreEqual(old, File.ReadAllBytes(file));
            change.Redo();
            CollectionAssert.AreEqual(now, File.ReadAllBytes(file));
        }

        [Test]
        public void ACurrentFileIsUnchangedAndNotWritten()
        {
            var path = OmsiRoadTypeStore.Write(installation, "Test", "Town road", OmsiRoadType.Parse(TwoLanes));
            var file = Path.Combine(installation, path);
            var before = File.ReadAllBytes(file);
            var stamp = File.GetLastWriteTimeUtc(file);

            var rewrite = OmsiRoadTypeStore.PrepareRewrite(installation, path);

            Assert.IsTrue(rewrite.IsUnchanged);
            Assert.Throws<InvalidOperationException>(() => rewrite.Apply());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(file));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(file));
        }

        [Test]
        public void RoadTypesOfOthersAreNeverRewritten()
        {
            // Not under the builder's folder.
            Assert.Throws<ArgumentException>(() => OmsiRoadTypeStore.PrepareRewrite(installation, @"Splines\Marcel\str_2spur.sli"));
            // Under it, but without the description line: the person's own profile stays as it is.
            var folder = Path.Combine(installation, "Splines", "Mapforge", "Test");
            Directory.CreateDirectory(folder);
            var foreign = Path.Combine(folder, "Hand made.sli");
            File.WriteAllText(foreign, "[texture]\r\na.bmp\r\n");
            Assert.IsEmpty(OmsiRoadTypeStore.ProjectRoadTypes(installation, "Test"));
            Assert.Throws<InvalidDataException>(() => OmsiRoadTypeStore.PrepareRewrite(installation, @"Splines\Mapforge\Test\Hand made.sli"));
            Assert.AreEqual("[texture]\r\na.bmp\r\n", File.ReadAllText(foreign));
        }

        [Test]
        public void ARoadTypeWhoseTextureIsMissingFailsAndLeavesItsFile()
        {
            var path = OmsiRoadTypeStore.Write(installation, "Test", "Town road", OmsiRoadType.Parse(TwoLanes));
            MakeOld(path);
            var file = Path.Combine(installation, path);
            var old = File.ReadAllBytes(file);
            File.Delete(Path.Combine(installation, "Splines", "Marcel", "texture", "str_side1.bmp"));

            Assert.Throws<FileNotFoundException>(() => OmsiRoadTypeStore.PrepareRewrite(installation, path));

            CollectionAssert.AreEqual(old, File.ReadAllBytes(file));
        }

        [Test]
        public void TheReportDescribesTheResult()
        {
            var report = new OmsiRoadTypeRewriteReport { RoadsUpdated = 7 };
            report.Rewritten.Add("a");
            report.Rewritten.Add("b");
            report.Unchanged.Add("c");

            Assert.AreEqual("Rewrote 2 road types, 7 roads updated; 1 unchanged, 0 failed", report.Describe());
        }
    }
}
