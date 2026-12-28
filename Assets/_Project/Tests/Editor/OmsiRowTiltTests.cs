using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiRowTiltTests
    {
        private string folder;

        [SetUp]
        public void CreateMap()
        {
            folder = Path.Combine(Path.GetTempPath(), "mapforge-tilt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "global.cfg"), OmsiTextFile.Encode("[map]\r\n0\r\n0\r\ntile_0_0.map\r\n", OmsiTextEncoding.Utf16LittleEndian));
            // One spline, 20 m north at height 30, rising 10 % from start to end and leaning 5 % (the right side lower); two rows on it: one with the
            // tilt flag 4 m to its right, one without, and one with the flag 11 m to its right, beyond the 10 m the cant acts over.
            File.WriteAllBytes(Path.Combine(folder, "tile_0_0.map"), OmsiTextFile.Encode(string.Join("\r\n",
                "[version]", "14", "",
                "[spline]", "0", "road.sli", "10", "0", "0", "100", "30", "100", "0", "20", "0", "10", "10", "5", "5", "0", "0", "0", "",
                "[splineAttachement]", "0", "post.sco", "3", "0", "4", "0", "5", "90", "0", "0", "10", "10", "1", "0", "",
                "[splineAttachement]", "0", "post.sco", "4", "0", "4", "0", "5", "90", "0", "0", "10", "10", "0", "0", "",
                "[splineAttachement]", "0", "post.sco", "5", "0", "11", "0", "5", "90", "0", "0", "10", "10", "1", "0", "") + "\r\n",
                OmsiTextEncoding.Utf16LittleEndian));
        }

        [TearDown]
        public void DeleteMap()
        {
            Directory.Delete(folder, true);
        }

        [Test]
        public void TheTiltFlagIsReadFromTheRecord()
        {
            var tile = OmsiMapReader.Read(Path.Combine(folder, "global.cfg")).Tiles[0];
            CollectionAssert.AreEqual(new[] { true, false, true }, tile.SplineAttachments.Select(row => row.Tilt).ToArray());
        }

        [Test]
        public void ObjectsWithTheFlagLieInTheRoadAndOthersStandUpright()
        {
            var summary = OmsiMapReader.Read(Path.Combine(folder, "global.cfg"));
            var tile = summary.Tiles[0];
            var layout = new OmsiSplineAttachmentLayout(summary);

            var tilted = layout.Place(tile, tile.SplineAttachments[0]).First();
            // The road rises 10 %, so the front lifts by atan(0.1); OMSI's pitch is negative then. The cant of 5 % lowers the right side, bank is negative.
            Assert.AreEqual(-Math.Atan(0.10) * 180.0 / Math.PI, tilted.PitchDegrees, 1e-6);
            Assert.AreEqual(-Math.Atan(0.05) * 180.0 / Math.PI, tilted.BankDegrees, 1e-6);
            // The row's own 90 degrees turn the object inside the road's frame; the frame itself runs north.
            Assert.AreEqual(90.0, tilted.TurnDegrees, 1e-9);
            Assert.AreEqual(90.0, tilted.HeadingDegrees, 1e-9);

            var upright = layout.Place(tile, tile.SplineAttachments[1]).First();
            Assert.AreEqual(0.0, upright.PitchDegrees);
            Assert.AreEqual(0.0, upright.BankDegrees);
            Assert.AreEqual(0.0, upright.TurnDegrees);
            Assert.AreEqual(90.0, upright.HeadingDegrees, 1e-9);

            // Beyond the width the cant acts over the object follows the gradient only.
            var outside = layout.Place(tile, tile.SplineAttachments[2]).First();
            Assert.AreEqual(tilted.PitchDegrees, outside.PitchDegrees, 1e-6);
            Assert.AreEqual(0.0, outside.BankDegrees);
        }

        [Test]
        public void ARowWrittenWithTheFlagKeepsItAndOneChangedBackLosesIt()
        {
            var request = new OmsiAttachmentRowRequest { AssetPath = "post.sco", LateralOffset = 4.0, Interval = 10.0, Tilt = true };
            var part = new OmsiAttachmentRowPart { SplineIndex = 0, StartDistance = 5.0, LateralOffset = 4.0, HeadingDegrees = 0.0, Range = 10.0, Count = 2 };
            var record = OmsiAttachmentRows.Record(part, request);
            Assert.IsTrue(record.Tilt);

            var tile = OmsiRecordFile.Parse(OmsiTextFile.Encode("[version]\r\n14\r\n\r\n", OmsiTextEncoding.Utf16LittleEndian), OmsiTileRecordLayouts.Instance);
            var view = OmsiTileEditing.AppendSplineAttachment(tile, new OmsiIdAllocator(20, new int[0]), record);
            Assert.AreEqual(1, view.TiltFlag);
            var again = OmsiRecordFile.Parse(tile.ToBytes(), OmsiTileRecordLayouts.Instance);
            Assert.AreEqual(1, OmsiTileRecords.Of<OmsiSplineAttachmentView>(again).Single().TiltFlag);

            var plain = new OmsiAttachmentRowRequest { AssetPath = "post.sco", LateralOffset = 4.0, Interval = 10.0, Tilt = false };
            Assert.IsFalse(OmsiAttachmentRows.Same(request, plain), "Switching the flag is a change of the row.");
            Assert.IsFalse(OmsiAttachmentRows.Record(part, plain).Tilt);
        }
        /// <summary>
        /// A map with three splines and rows on each: 0 a plain spline whose gradient changes from 0 to 6 %, 1 a [spline_h] rising 4 m over 80 m
        /// with gradients of 2 and -2 % (so not along their integral), 2 a level spline leaning 5 % with rows 2 m right and 12 m left of it.
        /// </summary>
        private OmsiMapSummary SurfaceMap()
        {
            var map = Path.Combine(folder, "surface");
            Directory.CreateDirectory(map);
            File.WriteAllBytes(Path.Combine(map, "global.cfg"), OmsiTextFile.Encode("[map]\r\n0\r\n0\r\ntile_0_0.map\r\n", OmsiTextEncoding.Utf16LittleEndian));
            File.WriteAllBytes(Path.Combine(map, "tile_0_0.map"), OmsiTextFile.Encode(string.Join("\r\n",
                "[version]", "14", "",
                "[spline]", "0", "road.sli", "20", "0", "0", "100", "10", "0", "0", "100", "0", "0", "6", "0", "0", "0", "0", "0", "",
                "[spline_h]", "0", "road.sli", "21", "0", "0", "150", "5", "0", "0", "80", "0", "2", "-2", "4", "0", "0", "0", "0", "0", "",
                "[spline]", "0", "road.sli", "22", "0", "0", "200", "10", "0", "0", "40", "0", "0", "0", "5", "5", "0", "0", "0", "",
                "[splineAttachement]", "0", "post.sco", "30", "0", "0", "0", "10", "0", "0", "0", "20", "80", "0", "0", "",
                "[splineAttachement]", "0", "post.sco", "31", "1", "0", "0.5", "10", "0", "0", "0", "20", "60", "1", "0", "",
                "[splineAttachement]", "0", "post.sco", "32", "2", "2", "0", "10", "0", "0", "0", "10", "20", "1", "0", "",
                "[splineAttachement]", "0", "post.sco", "33", "2", "-12", "0", "10", "0", "0", "0", "10", "20", "1", "0", "") + "\r\n",
                OmsiTextEncoding.Utf16LittleEndian));
            return OmsiMapReader.Read(Path.Combine(map, "global.cfg"));
        }

        [Test]
        public void RowsFollowAChangingGradient()
        {
            var summary = SurfaceMap();
            var tile = summary.Tiles[0];
            var spline = tile.Splines[0];
            var posts = new OmsiSplineAttachmentLayout(summary).Place(tile, tile.SplineAttachments[0]);
            Assert.AreEqual(5, posts.Count);
            foreach (var post in posts)
                Assert.AreEqual(spline.HeightAt(post.AlongSpline), post.Height, 1e-9, "at " + post.AlongSpline);
            // Halfway the curve is 0.75 m up; a straight line between the ends (10 and 13 m) would say 1.5 m.
            Assert.AreEqual(50.0, posts[2].AlongSpline, 1e-9);
            Assert.AreEqual(10.75, posts[2].Height, 1e-9);
            Assert.AreEqual(13.0, spline.EndHeight, 1e-9);
        }

        [Test]
        public void RowsOnASplineHFollowItsCubicAndPitchWithItsSlope()
        {
            var summary = SurfaceMap();
            var tile = summary.Tiles[0];
            var spline = tile.Splines[1];
            Assert.IsTrue(spline.IsSplineH);
            var posts = new OmsiSplineAttachmentLayout(summary).Place(tile, tile.SplineAttachments[1]);
            Assert.AreEqual(4, posts.Count);
            foreach (var post in posts)
            {
                Assert.AreEqual(spline.HeightAt(post.AlongSpline) + 0.5, post.Height, 1e-9, "at " + post.AlongSpline);
                Assert.AreEqual(-Math.Atan(spline.GradientAtPercent(post.AlongSpline) / 100.0) * 180.0 / Math.PI, post.PitchDegrees, 1e-9);
            }
            // At the start the road climbs 2 %, the stored gradient; the height is the cubic's, not the integral of the gradients.
            Assert.AreEqual(30.0, posts[1].AlongSpline, 1e-9);
            Assert.Greater(Math.Abs(posts[1].Height - (5.5 + 30 * (2 - 30 / 40.0) / 100.0)), 1.0);
        }

        [Test]
        public void TheCantLiftsOrLowersObjectsBesideTheSplineWithinTheHalfCantWidth()
        {
            var summary = SurfaceMap();
            var tile = summary.Tiles[0];
            var layout = new OmsiSplineAttachmentLayout(summary);
            // 2 m right with 5 % cant: 10 cm lower, and banked with the road.
            var right = layout.Place(tile, tile.SplineAttachments[2]);
            Assert.IsTrue(right.Count > 0);
            Assert.IsTrue(right.All(post => Math.Abs(post.Height - 9.9) < 1e-9));
            Assert.AreEqual(-Math.Atan(0.05) * 180.0 / Math.PI, right[0].BankDegrees, 1e-9);
            // 12 m left: the cant acts over 10 m only, so 50 cm higher, and upright across.
            var left = layout.Place(tile, tile.SplineAttachments[3]);
            Assert.IsTrue(left.All(post => Math.Abs(post.Height - 10.5) < 1e-9));
            Assert.AreEqual(0.0, left[0].BankDegrees);

            // With the spline type's own half cant width of 1 m, 2 m right lies beyond it: 5 cm lower and not banked.
            var narrow = new OmsiSplineAttachmentLayout(summary, spline => 1.0).Place(tile, tile.SplineAttachments[2]);
            Assert.IsTrue(narrow.All(post => Math.Abs(post.Height - 9.95) < 1e-9));
            Assert.AreEqual(0.0, narrow[0].BankDegrees);
            // A type without a known width keeps OMSI's default.
            var unknown = new OmsiSplineAttachmentLayout(summary, spline => null).Place(tile, tile.SplineAttachments[2]);
            Assert.AreEqual(9.9, unknown[0].Height, 1e-9);
        }
    }
}
