using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Worn road markings (<see cref="OmsiMarkingWear"/>): the textures of the markings at star junctions and road pieces wear in patches
    /// towards the asphalt after a seed of their own, the same each time the object is made again, tiling without a seam, with texture
    /// coordinates that follow the ground.
    /// </summary>
    public sealed class OmsiMarkingWearTests
    {
        private const string ProfilePath = @"Splines\Test\road.sli";

        // An 8 m carriageway at 0.1 m with a lane each way and pavements beyond, as in OmsiMarkingStylesTests.
        private const string Profile =
            "[texture]\r\nside.bmp\r\n[texture]\r\nasphalt.bmp\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-7\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n-4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n-4\r\n0.1\r\n1\r\n0.2\r\n" +
            "[profile]\r\n1\r\n[profilepnt]\r\n-4\r\n0.1\r\n0\r\n0.1\r\n[profilepnt]\r\n4\r\n0.1\r\n1\r\n0.1\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.1\r\n0\r\n0.2\r\n[profilepnt]\r\n4\r\n0.25\r\n1\r\n0.2\r\n" +
            "[profile]\r\n0\r\n[profilepnt]\r\n4\r\n0.25\r\n0\r\n0.2\r\n[profilepnt]\r\n7\r\n0.25\r\n1\r\n0.2\r\n" +
            "[path]\r\n1\r\n-5.5\r\n0.25\r\n1\r\n2\r\n[path]\r\n0\r\n-2\r\n0.1\r\n3.6\r\n1\r\n[path]\r\n0\r\n2\r\n0.1\r\n3.6\r\n0\r\n[path]\r\n1\r\n5.5\r\n0.25\r\n1\r\n2\r\n";

        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const string Street = "walk 2.5 | drive 3.25 back | drive 3.25 | walk 2.5";
        private const string NarrowSide = "drive 2.75 back | drive 2.75";

        private static List<OmsiJunctionArm> Tee()
        {
            var profile = OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), ProfilePath);
            return new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm { HeadingDegrees = heading, ProfilePath = ProfilePath, Profile = profile }).ToList();
        }

        private static List<OmsiMarkingLine> Lines()
        {
            return new List<OmsiMarkingLine>
            {
                new OmsiMarkingLine { From = "1.0.1", To = "2.0.1", Style = OmsiMarkingStyle.LaneLine },
                new OmsiMarkingLine { From = "0.1.0", To = "0.1.1", Style = OmsiMarkingStyle.StopLine, Curvature = 0 },
                new OmsiMarkingLine { From = "0.0.0", To = "1.0.0", Style = OmsiMarkingStyle.YellowBoundary, Curvature = 0.25 }
            };
        }

        private static OmsiGeneratedJunction ReadBack(OmsiGeneratedObject made)
        {
            return OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Worn\Worn.sco", OmsiTextFile.Encode(made.Sco, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
        }

        // ---- The texture ----

        [Test]
        public void TheSameSeedGivesTheSameTextureByteForByte()
        {
            var first = OmsiMarkingWear.Bitmap(240, 240, 235, 12345u);
            var second = OmsiMarkingWear.Bitmap(240, 240, 235, 12345u);

            CollectionAssert.AreEqual(first, second);
            // The seed comes from text the same way on every runtime: FNV-1a and a fixed mix, no GetHashCode.
            Assert.AreEqual(OmsiMarkingWear.Seed("Mapforge Junction a x b"), OmsiMarkingWear.Seed("Mapforge Junction a x b"));
            Assert.AreNotEqual(OmsiMarkingWear.Seed("Mapforge Junction a x b"), OmsiMarkingWear.Seed("Mapforge Junction a x c"));
            Assert.AreNotEqual(OmsiMarkingWear.Seed("ab", "c"), OmsiMarkingWear.Seed("a", "bc"));
        }

        [Test]
        public void OtherSeedsWearInOtherPlaces()
        {
            var first = OmsiMarkingWear.Bitmap(240, 240, 235, 1u);
            var second = OmsiMarkingWear.Bitmap(240, 240, 235, 2u);

            Assert.AreEqual(first.Length, second.Length);
            var differing = 0;
            for (var index = 54; index < first.Length; index += 3)
                if (first[index] != second[index])
                    differing++;
            // Not a shifted copy or a few pixels: most of the texture differs.
            Assert.Greater(differing, OmsiMarkingWear.Size * OmsiMarkingWear.Size / 2);
            // White and yellow of one object take seeds of their own.
            Assert.AreNotEqual(OmsiMarkingWear.SeedOf(7u, OmsiJunctionMarkings.WhiteTexture), OmsiMarkingWear.SeedOf(7u, OmsiJunctionMarkings.YellowTexture));
        }

        [Test]
        public void TheTextureIsABitmapOmsiReads()
        {
            var bytes = OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.YellowTexture, 99u);

            Assert.AreEqual(54 + OmsiMarkingWear.Size * OmsiMarkingWear.Size * 3, bytes.Length);
            Assert.AreEqual((byte)'B', bytes[0]);
            Assert.AreEqual((byte)'M', bytes[1]);
            Assert.AreEqual(bytes.Length, BitConverter.ToInt32(bytes, 2));
            Assert.AreEqual(24, BitConverter.ToInt16(bytes, 28));
            Assert.IsTrue(OmsiImageReader.TryDecode(bytes, out var image));
            Assert.AreEqual(OmsiMarkingWear.Size, image.Width);
            Assert.AreEqual(OmsiMarkingWear.Size, image.Height);
            Assert.LessOrEqual(OmsiMarkingWear.Size, 1024, "textures stay within 1,024 pixels");
            // The plain picture is unchanged for the road builder's own markings.
            Assert.AreEqual(54 + 8 * 8 * 3, OmsiJunctionMarkings.PlainBitmap(240, 240, 235).Length);
        }

        [Test]
        public void TheTextureTilesWithoutASeam()
        {
            foreach (var seed in new[] { 1u, 77u, 4000000000u })
            {
                // The pattern repeats every Size pixels each way.
                for (var index = 0; index < OmsiMarkingWear.Size; index += 17)
                {
                    Assert.AreEqual(OmsiMarkingWear.Amount(seed, index, 5), OmsiMarkingWear.Amount(seed, index + OmsiMarkingWear.Size, 5));
                    Assert.AreEqual(OmsiMarkingWear.Amount(seed, 5, index), OmsiMarkingWear.Amount(seed, 5, index - OmsiMarkingWear.Size));
                }
                // Across the edge the patches change no more than between any two neighbours inside.
                var inside = 0.0;
                var seam = 0.0;
                for (var row = 0; row < OmsiMarkingWear.Size; row++)
                {
                    for (var column = 0; column + 1 < OmsiMarkingWear.Size; column++)
                    {
                        inside = Math.Max(inside, Math.Abs(OmsiMarkingWear.Patch(seed, column + 1, row) - OmsiMarkingWear.Patch(seed, column, row)));
                        inside = Math.Max(inside, Math.Abs(OmsiMarkingWear.Patch(seed, row, column + 1) - OmsiMarkingWear.Patch(seed, row, column)));
                    }
                    seam = Math.Max(seam, Math.Abs(OmsiMarkingWear.Patch(seed, 0, row) - OmsiMarkingWear.Patch(seed, OmsiMarkingWear.Size - 1, row)));
                    seam = Math.Max(seam, Math.Abs(OmsiMarkingWear.Patch(seed, row, 0) - OmsiMarkingWear.Patch(seed, row, OmsiMarkingWear.Size - 1)));
                }
                Assert.LessOrEqual(seam, inside + 1e-12, "seed " + seed);
                // No hard step from whole to worn between two pixels: the patches ease in over at least two (12.5 cm on the ground at
                // 128 pixels; at 256 pixels a step stayed below 0.5, about as steep in metres).
                Assert.Less(inside, 0.75, "smooth patches, seed " + seed);
            }
        }

        [Test]
        public void ThePaintKeepsItsColourOnAverageAndWearsOnlyTowardsTheAsphalt()
        {
            var colours = new[] { new byte[] { 240, 240, 235 }, new byte[] { 245, 190, 30 }, new byte[] { 170, 60, 50 } };
            foreach (var seed in new[] { 3u, 2024u, 31337u })
                foreach (var colour in colours)
                {
                    var bytes = OmsiMarkingWear.Bitmap(colour[0], colour[1], colour[2], seed);
                    var sums = new double[3];
                    var worn = 0;
                    var whole = 0;
                    for (var index = 54; index < bytes.Length; index += 3)
                    {
                        // Blue, green, red: each between the paint and the asphalt.
                        for (var channel = 0; channel < 3; channel++)
                        {
                            var paint = colour[2 - channel];
                            var value = bytes[index + channel];
                            Assert.LessOrEqual(value, Math.Max(paint, OmsiMarkingWear.AsphaltGrey));
                            Assert.GreaterOrEqual(value, Math.Min(paint, OmsiMarkingWear.AsphaltGrey));
                            sums[channel] += value;
                        }
                        var red = bytes[index + 2];
                        var share = colour[0] == OmsiMarkingWear.AsphaltGrey ? 0.0 : (colour[0] - red) / (double)(colour[0] - OmsiMarkingWear.AsphaltGrey);
                        if (share > 0.25)
                            worn++;
                        if (share < 0.1)
                            whole++;
                    }
                    var pixels = OmsiMarkingWear.Size * OmsiMarkingWear.Size;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var paint = colour[2 - channel];
                        var mean = sums[channel] / pixels;
                        // On average the paint moves less than a fifth of the way to the asphalt: the marking stays clearly its colour.
                        Assert.Less(Math.Abs(paint - mean), Math.Abs(paint - OmsiMarkingWear.AsphaltGrey) * 0.2 + 0.5, "seed " + seed + ", channel " + channel);
                    }
                    // Most paint is whole; some lies in worn patches.
                    Assert.Greater(whole, pixels / 2, "seed " + seed);
                    Assert.Greater(worn, pixels / 50, "seed " + seed);
                }
            for (var x = 0; x < OmsiMarkingWear.Size; x += 5)
                for (var y = 0; y < OmsiMarkingWear.Size; y += 7)
                {
                    var amount = OmsiMarkingWear.Amount(12u, x, y);
                    Assert.GreaterOrEqual(amount, 0.0);
                    Assert.LessOrEqual(amount, OmsiMarkingWear.Strength + OmsiMarkingWear.GrainStrength);
                }
        }

        [Test]
        public void TheSeedLineIsWrittenAndReadBackWithTheNoisesVersion()
        {
            // The line: the prefix, the version of the noise and the seed.
            Assert.AreEqual(1, OmsiMarkingWear.NoiseVersion);
            Assert.AreEqual("MapWorks marking wear: 1 4294967295", OmsiMarkingWear.WriteLine(uint.MaxValue));
            Assert.AreEqual(4294967295u, OmsiMarkingWear.ReadLine("x\r\nMapWorks marking wear: 1 4294967295\r\n"));
            Assert.AreEqual(0u, OmsiMarkingWear.ReadLine("MapWorks marking wear: 1 0"));
            Assert.IsTrue(OmsiMarkingWear.TryReadLine(OmsiMarkingWear.WriteLine(77u), out var version, out var seed));
            Assert.AreEqual(OmsiMarkingWear.NoiseVersion, version);
            Assert.AreEqual(77u, seed);

            // Another version gives its seed, which the junction keeps; it is worn and written again in this version.
            Assert.IsTrue(OmsiMarkingWear.TryReadLine("MapWorks marking wear: 7 123", out version, out seed));
            Assert.AreEqual(7, version);
            Assert.AreEqual(123u, OmsiMarkingWear.ReadLine("MapWorks marking wear: 7 123"));

            // Without both numbers, or with a sign, a fraction or more words, there is no seed: the junction takes one from its name and arms.
            foreach (var line in new[]
                     {
                         "MapWorks marking wear: 4294967295", "MapWorks marking wear: 0 5", "MapWorks marking wear: -1 5", "MapWorks marking wear: 1 -3",
                         "MapWorks marking wear: 1 4294967296", "MapWorks marking wear: 1 2.5", "MapWorks marking wear: 1 lots",
                         "MapWorks marking wear: 1 2 3", "MapWorks marking wear:", "MapWorks markings: 1.0.1-2.0.1 laneline auto", string.Empty, null
                     })
            {
                Assert.IsNull(OmsiMarkingWear.ReadLine(line), line);
                Assert.IsFalse(OmsiMarkingWear.TryReadLine(line, out _, out _), line);
            }
        }

        // ---- Texture coordinates ----

        [Test]
        public void MarkingsTakeTheirTextureCoordinatesFromTheGround()
        {
            var mesh = new OmsiGeneratedMesh { Texture = OmsiJunctionMarkings.WhiteTexture };
            mesh.Positions.AddRange(new[] { 0.0, 0.1, 0.0, 4.0, 0.3, -2.0, -12.0, 5.0, 24.0 });
            mesh.Uvs.AddRange(new[] { 1.0, 0.0, 0.0, 0.0, 0.0, 0.0 });

            OmsiMarkingWear.MapUvs(mesh);

            CollectionAssert.AreEqual(new[] { 0.0, 0.0, 0.5, -0.25, -1.5, 3.0 }, mesh.Uvs);
            // Positions and heights stay as they were.
            CollectionAssert.AreEqual(new[] { 0.0, 0.1, 0.0, 4.0, 0.3, -2.0, -12.0, 5.0, 24.0 }, mesh.Positions);
        }

        [Test]
        public void EveryMarkingOfAJunctionLiesOnTheGroundsScale()
        {
            var layout = OmsiJunctionLayout.Build(Tee(), null);
            var meshes = new List<OmsiGeneratedMesh>(layout.Meshes);
            var set = new OmsiMarkingSet();
            set.Lines.AddRange(Lines());
            OmsiJunctionMarkings.AddMeshes(new OmsiJunctionMarkingFrame(layout), set, meshes);
            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Worn", Lines());

            // The model's texture coordinates of the marking vertices are their ground position over the repeat; the carriageway's are untouched.
            var coordinates = made.Model.Substring(made.Model.IndexOf("MeshTextureCoords {", StringComparison.Ordinal));
            var marking = meshes.First(mesh => mesh.Texture == OmsiJunctionMarkings.WhiteTexture);
            var first = 0;
            foreach (var mesh in meshes)
            {
                if (ReferenceEquals(mesh, marking))
                    break;
                first += mesh.Positions.Count / 3;
            }
            var rows = coordinates.Split('\n').Skip(2).ToList();
            for (var vertex = 0; vertex < marking.Positions.Count / 3; vertex++)
            {
                var parts = rows[first + vertex].Split(';');
                Assert.AreEqual(marking.Positions[vertex * 3] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
                Assert.AreEqual(marking.Positions[vertex * 3 + 2] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
            }
        }

        // ---- Star junctions ----

        [Test]
        public void AJunctionMadeAgainFromItsFileWearsAlikeByteForByte()
        {
            var made = OmsiJunctionGenerator.Junction(Tee(), null, "Mapforge Worn", Lines());
            var again = OmsiJunctionGenerator.Junction(Tee(), null, "Mapforge Worn", Lines());

            Assert.AreEqual(made.Model, again.Model);
            Assert.AreEqual(made.Sco, again.Sco);
            CollectionAssert.AreEquivalent(made.Files.Keys, again.Files.Keys);
            foreach (var key in made.Files.Keys)
                CollectionAssert.AreEqual(made.Files[key], again.Files[key], key);

            // Made again from its file with other markings, it keeps its seed and so its textures.
            var back = ReadBack(made);
            Assert.AreEqual(OmsiMarkingWear.ReadLine(made.Sco), back.Wear);
            var other = Lines();
            other.RemoveAt(0);
            var remade = OmsiJunctionGenerator.Junction(back.Arms, null, "Mapforge Worn", other, wearSeed: back.Wear);
            StringAssert.Contains(OmsiMarkingWear.WriteLine(back.Wear.Value), remade.Sco);
            CollectionAssert.AreEqual(made.Files[@"texture\" + OmsiJunctionMarkings.WhiteTexture], remade.Files[@"texture\" + OmsiJunctionMarkings.WhiteTexture]);
            CollectionAssert.AreEqual(made.Files[@"texture\" + OmsiJunctionMarkings.YellowTexture], remade.Files[@"texture\" + OmsiJunctionMarkings.YellowTexture]);
        }

        [Test]
        public void JunctionsMadeSideBySideWearDifferently()
        {
            var here = OmsiJunctionGenerator.Junction(Tee(), null, "Mapforge Junction", Lines(), wearSeed: OmsiMarkingWear.SeedAt(0, 0, 17, 40.0));
            var there = OmsiJunctionGenerator.Junction(Tee(), null, "Mapforge Junction", Lines(), wearSeed: OmsiMarkingWear.SeedAt(0, 0, 18, 40.0));
            var white = @"texture\" + OmsiJunctionMarkings.WhiteTexture;

            CollectionAssert.AreNotEqual(here.Files[white], there.Files[white]);
            // Only the textures and the seed line differ: the same model.
            Assert.AreEqual(here.Model, there.Model);
            StringAssert.Contains(OmsiMarkingWear.WriteLine(OmsiMarkingWear.SeedAt(0, 0, 17, 40.0)), here.Sco);
            // A junction made before the markings wore has no seed line; it is made again with a seed from its name and arms.
            var before = here.Sco.Replace(OmsiMarkingWear.WriteLine(OmsiMarkingWear.SeedAt(0, 0, 17, 40.0)) + "\r\n", string.Empty);
            Assert.IsNull(OmsiMarkingWear.ReadLine(before));
            var old = OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Old\Old.sco", OmsiTextFile.Encode(before, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Encoding.ASCII.GetBytes(Profile), path));
            Assert.IsNull(old.Wear);
            var first = OmsiJunctionGenerator.Junction(old.Arms, null, "Mapforge Old", Lines(), wearSeed: old.Wear);
            var second = OmsiJunctionGenerator.Junction(old.Arms, null, "Mapforge Old", Lines(), wearSeed: old.Wear);
            CollectionAssert.AreEqual(first.Files[white], second.Files[white]);
            Assert.IsNotNull(OmsiMarkingWear.ReadLine(first.Sco));
        }

        // ---- The road builder's lines at star junctions ----

        private const string LinedPath = @"Splines\Test\Lined.sli";

        // A road builder's road with an edge line on each side, in the texture the markings are named after (OmsiRoadTypeWriter.WhiteTexture).
        private const string Lined = "walk right=solid | drive back | drive right=solid | walk";

        /// <summary>
        /// A T junction of the road builder's road with a zebra crossing on its side arm: the arm runs on in the road's profile to the
        /// crossing, edge lines and all, and the crossing's bars are a marking of the junction's own in the same texture name.
        /// </summary>
        private static List<OmsiJunctionArm> LinedTee()
        {
            var profile = OmsiSplineProfile.Parse(Sli(Lined), LinedPath);
            return new[] { 90.0, 270.0, 0.0 }.Select(heading => new OmsiJunctionArm
            {
                HeadingDegrees = heading, ProfilePath = LinedPath, Profile = profile, Main = heading != 0.0, Crossing = heading == 0.0 ? new OmsiCrossing() : null
            }).ToList();
        }

        private static List<string> TextureCoordinateRows(string model)
        {
            var coordinates = model.Substring(model.IndexOf("MeshTextureCoords {", StringComparison.Ordinal));
            return coordinates.Split('\n').Skip(2).Where(row => row.Contains(";")).Select(row => row.TrimEnd(';', ',')).ToList();
        }

        [Test]
        public void TheRoadBuildersLinesAtAStarJunctionAreAsBeforeTheWear()
        {
            var layout = OmsiJunctionLayout.Build(LinedTee(), null);
            var lines = layout.Meshes.Where(mesh => mesh.Texture == OmsiRoadTypeWriter.WhiteTexture && !mesh.IsMarking).ToList();
            var bars = layout.Meshes.Where(mesh => mesh.IsMarking).ToList();
            Assert.AreEqual(1, lines.Count, "the edge lines up to the crossing");
            Assert.AreEqual(1, bars.Count, "the zebra crossing");
            Assert.AreEqual(OmsiJunctionMarkings.WhiteTexture, bars[0].Texture);

            // The SHA-256 of model.x of the layout's meshes but the zebra crossing's (the last of the eight), as revision 9d7a4e8 (before the
            // wear) wrote them: checked by compiling "git archive 9d7a4e8", building this layout there and hashing OmsiXWriter.Write of the
            // meshes without that last one (9d7a4e8 has no IsMarking flag).
            Assert.AreEqual("c1c8a79ffa45fc980e7b64f085f110ea6c1aeba8ae4f567c82a7c536d892a33f",
                Sha256(OmsiXWriter.Write(layout.Meshes.Where(mesh => !mesh.IsMarking).ToList())));

            // In the junction the lines keep their name, their texture coordinates and the plain white picture 9d7a4e8 wrote for them.
            var made = OmsiJunctionGenerator.Junction(LinedTee(), null, "Mapforge Lined");
            var white = @"texture\" + OmsiJunctionMarkings.WhiteTexture;
            Assert.AreEqual("b4fe35b92f75406f5d7a5516a26e7790af32948be4510dba83097b4f4167e917", Sha256(made.Files[white]));
            CollectionAssert.AreEqual(OmsiJunctionMarkings.PlainBitmap(240, 240, 235), made.Files[white]);
            var layoutRows = TextureCoordinateRows(OmsiXWriter.Write(layout.Meshes));
            var rows = TextureCoordinateRows(made.Model);
            Assert.AreEqual(layoutRows.Count, rows.Count);
            var at = 0;
            foreach (var mesh in layout.Meshes)
            {
                var count = mesh.Positions.Count / 3;
                if (!mesh.IsMarking)
                    CollectionAssert.AreEqual(layoutRows.GetRange(at, count), rows.GetRange(at, count), mesh.Texture);
                at += count;
            }
            // Only the bars take another name, with a worn texture of their own.
            CollectionAssert.AreEquivalent(new[] { white, @"texture\MapWorks_marking_white_2.bmp" }, made.Files.Keys);
            StringAssert.Contains("TextureFilename {\"MapWorks_marking_white_2.bmp\";}", made.Model);
            StringAssert.Contains("TextureFilename {\"" + OmsiJunctionMarkings.WhiteTexture + "\";}", made.Model);
        }

        [Test]
        public void OnlyTheJunctionsOwnMarkingsWearBesideTheRoadBuildersLines()
        {
            var layout = OmsiJunctionLayout.Build(LinedTee(), null);
            var meshes = new List<OmsiGeneratedMesh>(layout.Meshes);
            var set = new OmsiMarkingSet();
            set.Lines.AddRange(Lines());
            OmsiJunctionMarkings.AddMeshes(new OmsiJunctionMarkingFrame(layout), set, meshes);
            var white = @"texture\" + OmsiJunctionMarkings.WhiteTexture;
            var wornWhite = @"texture\MapWorks_marking_white_2.bmp";

            var made = OmsiJunctionGenerator.Junction(LinedTee(), null, "Mapforge Lined", Lines(), wearSeed: 4711u);

            // Vertex by vertex in the model's order: the profile's strips as the layout has them, the markings on the ground's scale.
            var layoutRows = TextureCoordinateRows(OmsiXWriter.Write(meshes));
            var rows = TextureCoordinateRows(made.Model);
            Assert.AreEqual(layoutRows.Count, rows.Count);
            var at = 0;
            var marked = 0;
            foreach (var mesh in meshes)
            {
                for (var vertex = 0; vertex < mesh.Positions.Count / 3; vertex++, at++)
                {
                    if (!mesh.IsMarking)
                    {
                        Assert.AreEqual(layoutRows[at], rows[at], mesh.Texture + ", vertex " + vertex);
                        continue;
                    }
                    marked++;
                    var parts = rows[at].Split(';');
                    Assert.AreEqual(mesh.Positions[vertex * 3] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
                    Assert.AreEqual(mesh.Positions[vertex * 3 + 2] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
                }
            }
            Assert.Greater(marked, 0);

            // The lines keep their plain picture; the bars and the white markings share the worn one after the junction's seed and their
            // own name, and the yellow, whose name no profile has, keeps its name.
            CollectionAssert.AreEquivalent(new[] { white, wornWhite, @"texture\" + OmsiJunctionMarkings.YellowTexture }, made.Files.Keys);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.PlainBitmap(240, 240, 235), made.Files[white]);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.WhiteTexture, 4711u), made.Files[wornWhite]);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.YellowTexture, 4711u),
                made.Files[@"texture\" + OmsiJunctionMarkings.YellowTexture]);
            // Without the road builder's lines the white markings keep the name and wear alike.
            var plainRoad = OmsiJunctionGenerator.Junction(Tee(), null, "Mapforge Lined", Lines(), wearSeed: 4711u);
            CollectionAssert.AreEqual(made.Files[wornWhite], plainRoad.Files[white]);
        }

        [Test]
        public void AStarJunctionWithTheRoadBuildersLinesIsMadeAgainAlike()
        {
            // A junction made with the wear, read back from its .sco and made again, is as the first (the seed line carries it). The
            // rebuild of a .sco that revision 9d7a4e8 wrote, without a seed line, is the next test.
            var made = OmsiJunctionGenerator.Junction(LinedTee(), null, "Mapforge Lined", Lines(), wearSeed: 99u);
            var back = OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Lined\Lined.sco", OmsiTextFile.Encode(made.Sco, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Sli(Lined), path));
            Assert.AreEqual(99u, back.Wear);
            var again = OmsiJunctionGenerator.Junction(back.Arms, null, "Mapforge Lined", back.Markings, wearSeed: back.Wear);

            Assert.AreEqual(made.Model, again.Model);
            Assert.AreEqual(made.Sco, again.Sco);
            CollectionAssert.AreEquivalent(made.Files.Keys, again.Files.Keys);
            foreach (var key in made.Files.Keys)
                CollectionAssert.AreEqual(made.Files[key], again.Files[key], key);
        }

        [Test]
        public void AStarJunctionMadeByMainWithTheRoadBuildersLinesIsMadeAgainWornAndAlike()
        {
            // The .sco as revision 9d7a4e8 (main, before the wear) wrote it: the current one without its wear line. Its SHA-256 is that of
            // the file 9d7a4e8 wrote for these arms and lines (the profile "Lined", the lines of Lines(), the name "Mapforge Lined"),
            // compiled from "git archive 9d7a4e8" and written with the same filter.
            var now = OmsiJunctionGenerator.Junction(LinedTee(), null, "Mapforge Lined", Lines());
            var oldSco = string.Join("\n", now.Sco.Split('\n').Where(line => !line.StartsWith(OmsiMarkingWear.LinePrefix, StringComparison.Ordinal)));
            Assert.AreEqual("9d7658410289f270f7b4701168e5b8f00afc5eb89554299e442098b7db7dd38e", Sha256(oldSco));
            Assert.IsNull(OmsiMarkingWear.ReadLine(oldSco));

            // Made again as the editor does: read from the file, without a seed, with the name the editor gives it.
            var white = @"texture\" + OmsiJunctionMarkings.WhiteTexture;
            var wornWhite = @"texture\MapWorks_marking_white_2.bmp";
            var back = OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Lined\Lined.sco", OmsiTextFile.Encode(oldSco, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Sli(Lined), path));
            Assert.IsNull(back.Wear);
            Assert.AreEqual(3, back.Arms.Count);
            Assert.AreEqual(3, back.Markings.Count);
            var first = OmsiJunctionGenerator.Junction(back.Arms, null, "Mapforge Lined", back.Markings, back.Areas, back.Arrows, wearSeed: back.Wear);

            // The seed from the name and arms, written as a line of version 1: the one a junction made now has.
            var seed = OmsiMarkingWear.ReadLine(now.Sco);
            Assert.IsNotNull(seed);
            Assert.AreEqual(seed, OmsiMarkingWear.ReadLine(first.Sco));
            StringAssert.Contains("MapWorks marking wear: 1 " + seed.Value + "\r\n", first.Sco);
            Assert.IsTrue(OmsiMarkingWear.TryReadLine(OmsiMarkingWear.WriteLine(seed.Value), out var version, out _));
            Assert.AreEqual(1, version);

            // The markings take the worn picture of 49,206 bytes; the road builder's strips keep their plain picture and name.
            CollectionAssert.AreEquivalent(new[] { white, wornWhite, @"texture\" + OmsiJunctionMarkings.YellowTexture }, first.Files.Keys);
            Assert.AreEqual(49206, first.Files[wornWhite].Length);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.MarkingBitmap(OmsiJunctionMarkings.WhiteTexture, seed.Value), first.Files[wornWhite]);
            CollectionAssert.AreEqual(OmsiJunctionMarkings.PlainBitmap(240, 240, 235), first.Files[white]);
            Assert.AreEqual(54 + 8 * 8 * 3, first.Files[white].Length);
            StringAssert.Contains("TextureFilename {\"MapWorks_marking_white_2.bmp\";}", first.Model);
            StringAssert.Contains("TextureFilename {\"" + OmsiJunctionMarkings.WhiteTexture + "\";}", first.Model);

            // Texture coordinates: the profile's strips as the layout (and so 9d7a4e8) has them, the markings from the ground.
            var layout = OmsiJunctionLayout.Build(back.Arms, null);
            var meshes = new List<OmsiGeneratedMesh>(layout.Meshes);
            OmsiJunctionMarkings.AddMeshes(new OmsiJunctionMarkingFrame(layout), back.MarkingSet(), meshes);
            var layoutRows = TextureCoordinateRows(OmsiXWriter.Write(meshes));
            var rows = TextureCoordinateRows(first.Model);
            Assert.AreEqual(layoutRows.Count, rows.Count);
            var at = 0;
            var marked = 0;
            var stripped = 0;
            foreach (var mesh in meshes)
            {
                for (var vertex = 0; vertex < mesh.Positions.Count / 3; vertex++, at++)
                {
                    if (!mesh.IsMarking)
                    {
                        stripped++;
                        Assert.AreEqual(layoutRows[at], rows[at], mesh.Texture + ", vertex " + vertex);
                        continue;
                    }
                    marked++;
                    var parts = rows[at].Split(';');
                    Assert.AreEqual(mesh.Positions[vertex * 3] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
                    Assert.AreEqual(mesh.Positions[vertex * 3 + 2] / OmsiMarkingWear.RepeatMeters, double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), 1e-5);
                }
            }
            Assert.Greater(marked, 0);
            Assert.Greater(stripped, 0);

            // Made again from the new .sco, it is the same byte for byte.
            var again = OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\Test\Lined\Lined.sco", OmsiTextFile.Encode(first.Sco, OmsiTextEncoding.Windows1252),
                path => OmsiSplineProfile.Parse(Sli(Lined), path));
            Assert.AreEqual(seed, again.Wear);
            var second = OmsiJunctionGenerator.Junction(again.Arms, null, "Mapforge Lined", again.Markings, again.Areas, again.Arrows, wearSeed: again.Wear);
            Assert.AreEqual(first.Model, second.Model);
            Assert.AreEqual(first.Sco, second.Sco);
            CollectionAssert.AreEquivalent(first.Files.Keys, second.Files.Keys);
            foreach (var key in first.Files.Keys)
                CollectionAssert.AreEqual(first.Files[key], second.Files[key], key);
        }

        private static string Sha256(string text)
        {
            return Sha256(Encoding.UTF8.GetBytes(text));
        }

        private static string Sha256(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }

        // ---- Road pieces ----

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private static OmsiSplineRecord Spline(double length)
        {
            return new OmsiSplineRecord { Id = 41, LocalX = 120, LocalY = 80, HeadingDegrees = 30, Height = 10, EndHeight = 10, LengthMeters = length };
        }

        /// <summary>A piece cut from spline 41 from <paramref name="start"/> to <paramref name="end"/> with a stop line across its side road.</summary>
        private static OmsiRoadPieceDefinition Piece(double start, double end)
        {
            var definition = new OmsiRoadPieceDefinition { ProfilePath = MainPath, SplineId = 41, StartStation = start, EndStation = end };
            definition.Mouths.Add(new OmsiRoadPieceMouth { Station = 40, Side = OmsiRoadPieceSide.Right, AngleDegrees = 90, ProfilePath = SidePath });
            var set = definition.Markings;
            set.Points.Add(new OmsiMarkingPoint { Key = "p10", Arm = 1, Along = 8.0, Across = -2.5 });
            set.Points.Add(new OmsiMarkingPoint { Key = "p11", Arm = 1, Along = 8.0, Across = 2.5 });
            set.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p11", Style = OmsiMarkingStyle.StopLine });
            return definition;
        }

        private static byte[] Read(string path)
        {
            if (string.Equals(path, MainPath, StringComparison.OrdinalIgnoreCase))
                return Sli(Street);
            return string.Equals(path, SidePath, StringComparison.OrdinalIgnoreCase) ? Sli(NarrowSide) : null;
        }

        private static OmsiRoadPieceModel Build(OmsiRoadPieceDefinition definition)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(Street), Sli(NarrowSide), Spline(200), null, "Test piece", null, Read);
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        private static byte[] WhiteOf(OmsiRoadPieceModel model)
        {
            return model.Generated.Files.Single(pair => pair.Key.StartsWith(@"texture\MapWorks_marking_white", StringComparison.OrdinalIgnoreCase)).Value;
        }

        [Test]
        public void ARoadPieceMadeAgainWithOtherMarkingsWearsAlike()
        {
            var made = Build(Piece(10, 90));
            var again = Build(Piece(10, 90));
            Assert.AreEqual(made.Generated.Model, again.Generated.Model);
            CollectionAssert.AreEqual(WhiteOf(made), WhiteOf(again));

            // Read back from its file and made again with another line: its stations are 0 for the build, but it wears as when it was made.
            var stored = OmsiRoadPieceEditing.Read(OmsiTextFile.Encode(made.Generated.Sco, OmsiTextEncoding.Windows1252));
            var markings = stored.Markings.Copy();
            markings.Lines.Add(new OmsiMarkingLine { From = "p10", To = "p11", Style = OmsiMarkingStyle.GiveWayLine });
            var edit = OmsiRoadPieceEditing.PlanMarkings(stored, markings, null, Read);
            Assert.IsNull(edit.Problem, edit.Problem);
            CollectionAssert.AreEqual(WhiteOf(made), WhiteOf(edit.Model));
            // As the piece is when built as stored, too.
            CollectionAssert.AreEqual(WhiteOf(made), WhiteOf(OmsiRoadPieceEditing.BuildStored(stored, Read)));
        }

        [Test]
        public void ARoadPiecesSeedGoesOnlyByItsSplineAndStations()
        {
            var piece = Piece(10, 90);
            var seed = OmsiMarkingWear.SeedOf(piece);

            // Another profile or mouth, markings or kinds: the same seed.
            var other = Piece(10, 90);
            other.ProfilePath = @"Splines\Test\Other.sli";
            other.Mouths[0].Station = 55;
            other.Mouths[0].Side = OmsiRoadPieceSide.Left;
            other.Mouths[0].AngleDegrees = 60;
            other.Mouths[0].ProfilePath = MainPath;
            other.Markings.Lines.Clear();
            Assert.AreEqual(seed, OmsiMarkingWear.SeedOf(other));
            other.Mouths.Clear();
            Assert.AreEqual(seed, OmsiMarkingWear.SeedOf(other));

            // Another spline or other stations: another seed.
            var elsewhere = Piece(10, 90);
            elsewhere.SplineId = 42;
            Assert.AreNotEqual(seed, OmsiMarkingWear.SeedOf(elsewhere));
            Assert.AreNotEqual(seed, OmsiMarkingWear.SeedOf(Piece(10, 91)));
            Assert.AreNotEqual(seed, OmsiMarkingWear.SeedOf(Piece(11, 90)));
            elsewhere.SplineId = null;
            Assert.AreNotEqual(seed, OmsiMarkingWear.SeedOf(elsewhere));
        }

        [Test]
        public void RoadPiecesAlongARoadWearDifferently()
        {
            var first = Build(Piece(10, 90));
            var further = Build(Piece(110, 190));

            CollectionAssert.AreNotEqual(WhiteOf(first), WhiteOf(further));
            Assert.AreNotEqual(OmsiMarkingWear.SeedOf(Piece(10, 90)), OmsiMarkingWear.SeedOf(Piece(110, 190)));
            // The seed counts the stations as the file writes them.
            var written = OmsiRoadPieceDefinition.Parse(first.Generated.Sco);
            Assert.AreEqual(OmsiMarkingWear.SeedOf(Piece(10, 90)), OmsiMarkingWear.SeedOf(written));
            // The markings' texture coordinates follow the ground; their positions are those of the piece's frame.
            var mesh = first.Meshes.Last();
            Assert.AreEqual(mesh.Positions[0] / OmsiMarkingWear.RepeatMeters, mesh.Uvs[0], 1e-6);
            Assert.AreEqual(mesh.Positions[2] / OmsiMarkingWear.RepeatMeters, mesh.Uvs[1], 1e-6);
        }
    }
}
