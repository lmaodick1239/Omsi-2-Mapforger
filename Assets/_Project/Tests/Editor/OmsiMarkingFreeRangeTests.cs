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
    /// The mouth of a road piece repeats only the marking-free part of the carriageway's texture (ADR 106, M1 step 5): the analysis finds
    /// the widest clean u-range, the mouth's texture coordinates stay inside it, and a texture without one falls back to plain asphalt.
    /// </summary>
    public sealed class OmsiMarkingFreeRangeTests
    {
        private const string LinedPath = @"Splines\Test\texture\Lined.bmp";
        private const string LinedMain = "walk 2.5 | drive 3.25 back tex=Lined.bmp | drive 3.25 tex=Lined.bmp | walk 2.5";
        private const int Width = 64;
        private const int Height = 16;

        /// <summary>A grey 24-bit BMP with white columns; <paramref name="dashed"/> columns are white only in the upper half.</summary>
        private static byte[] Texture(IEnumerable<int> solid, IEnumerable<int> dashed = null, byte grey = 60)
        {
            var solidSet = new HashSet<int>(solid);
            var dashedSet = new HashSet<int>(dashed ?? Enumerable.Empty<int>());
            var pixels = new byte[Width * Height * 3];
            for (var row = 0; row < Height; row++)
                for (var column = 0; column < Width; column++)
                {
                    // Some texture in the asphalt, as real ones have.
                    var value = grey + (row * 7 + column * 13) % 17;
                    if (solidSet.Contains(column) || dashedSet.Contains(column) && row < Height / 2)
                        value = 235;
                    var at = (row * Width + column) * 3;
                    pixels[at] = pixels[at + 1] = pixels[at + 2] = (byte)value;
                }
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Encoding.ASCII.GetBytes("BM"));
                writer.Write(54 + pixels.Length);
                writer.Write(0);
                writer.Write(54);
                writer.Write(40);
                writer.Write(Width);
                writer.Write(Height);
                writer.Write((short)1);
                writer.Write((short)24);
                writer.Write(0);
                writer.Write(pixels.Length);
                writer.Write(2835);
                writer.Write(2835);
                writer.Write(0);
                writer.Write(0);
                writer.Write(pixels);
                return stream.ToArray();
            }
        }

        private static readonly int[] EdgeLine = { 0, 1, 2 };
        private static readonly int[] CentreDashes = { 30, 31, 32, 33 };

        private static byte[] LinedTexture() => Texture(EdgeLine, CentreDashes);

        [Test]
        public void TheWidestCleanRangeAvoidsSolidAndDashedLines()
        {
            var marked = OmsiMarkingFreeRange.MarkedColumns("lined", LinedTexture());
            foreach (var column in EdgeLine.Concat(CentreDashes))
                Assert.IsTrue(marked[column], "column " + column);
            Assert.IsFalse(marked[10]);
            Assert.IsFalse(marked[50]);
            Assert.IsTrue(OmsiMarkingFreeRange.TryFind("lined", LinedTexture(), 0.005, 0.995, out var from, out var to));
            // Columns 35..62 are the widest run clear of both lines and their blurred edges.
            Assert.AreEqual(35.5 / Width, from, 1e-9);
            Assert.AreEqual(62.5 / Width, to, 1e-9);
        }

        [Test]
        public void AStripedTextureHasNoCleanRangeAndAPlainOneIsCleanAllOver()
        {
            var striped = Texture(Enumerable.Range(0, Width).Where(column => column % 4 == 0));
            Assert.IsFalse(OmsiMarkingFreeRange.TryFind("striped", striped, 0.0, 1.0, out _, out _));
            Assert.IsTrue(OmsiMarkingFreeRange.TryFind("plain", Texture(new int[0]), 0.005, 0.995, out var from, out var to));
            Assert.AreEqual(0.005, from, 1e-9);
            Assert.AreEqual(0.995, to, 1e-9);
            Assert.IsFalse(OmsiMarkingFreeRange.TryFind("not an image", new byte[] { 1, 2, 3, 4 }, 0.0, 1.0, out _, out _));
        }

        private static OmsiRoadPieceModel Piece(Func<string, byte[]> read)
        {
            var main = OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(LinedMain)).Sli, OmsiTextEncoding.Windows1252);
            var side = OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(OmsiRoadPieceLayoutTests.NarrowSide)).Sli, OmsiTextEncoding.Windows1252);
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            var spline = OmsiRoadPieceLayoutTests.Spline(100);
            spline.ChainOffset = 3.7;
            var model = OmsiRoadPieceGenerator.Build(definition, main, side, spline, null, "Test piece", null, read);
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        /// <summary>The u of every vertex of the mouth's triangles, found by their plan corners in <see cref="OmsiRoadPieceModel.MouthTriangles"/>.</summary>
        private static List<double> MouthUs(OmsiRoadPieceModel model, string texture)
        {
            string Key(double x0, double y0, double x1, double y1, double x2, double y2)
            {
                var corners = new[] { (x0, y0), (x1, y1), (x2, y2) }.Select(c => Math.Round(c.Item1, 4) + ";" + Math.Round(c.Item2, 4)).OrderBy(c => c, StringComparer.Ordinal);
                return string.Join("|", corners);
            }
            var mouth = new HashSet<string>(model.MouthTriangles.Select(t => Key(t[0], t[1], t[2], t[3], t[4], t[5])));
            var us = new List<double>();
            var found = 0;
            foreach (var mesh in model.Meshes.Where(mesh => string.Equals(mesh.Texture, texture, StringComparison.OrdinalIgnoreCase)))
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var v = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).ToArray();
                    var key = Key(mesh.Positions[v[0] * 3], mesh.Positions[v[0] * 3 + 2], mesh.Positions[v[1] * 3], mesh.Positions[v[1] * 3 + 2],
                        mesh.Positions[v[2] * 3], mesh.Positions[v[2] * 3 + 2]);
                    if (!mouth.Contains(key))
                        continue;
                    found++;
                    us.AddRange(v.Select(vertex => mesh.Uvs[vertex * 2]));
                }
            Assert.AreEqual(model.MouthTriangles.Count, found, "every mouth triangle is drawn in " + texture);
            return us;
        }

        [Test]
        public void TheMouthRepeatsOnlyTheCleanRangeOfTheCarriagewaysTexture()
        {
            var lined = LinedTexture();
            var model = Piece(path => string.Equals(path, LinedPath, StringComparison.OrdinalIgnoreCase) ? lined : null);
            Assert.Greater(model.MouthTriangles.Count, 10);
            var us = MouthUs(model, "Lined.bmp");
            const double from = 35.5 / Width, to = 62.5 / Width;
            foreach (var u in us)
            {
                Assert.GreaterOrEqual(u, from - 1e-6);
                Assert.LessOrEqual(u, to + 1e-6);
                var column = (int)Math.Floor((u - Math.Floor(u)) * Width);
                CollectionAssert.DoesNotContain(EdgeLine.Concat(CentreDashes).ToList(), column);
            }
            // The mouth is wider than the clean range, so it repeats: both ends of the range are used.
            Assert.Less(us.Min(), from + 1e-6);
            Assert.Greater(us.Max(), to - 1e-6);
            Assert.IsFalse(model.Warnings.Any(warning => warning.Contains("markings")), string.Join(Environment.NewLine, model.Warnings));
        }

        [Test]
        public void WithoutACleanRangeTheMouthIsPlainAsphaltWithAWarning()
        {
            var striped = Texture(Enumerable.Range(0, Width).Where(column => column % 4 == 0));
            var plain = Texture(new int[0]);
            var model = Piece(path => string.Equals(path, LinedPath, StringComparison.OrdinalIgnoreCase) ? striped
                : string.Equals(path, OmsiRoadTypeWriter.AsphaltTexture, StringComparison.OrdinalIgnoreCase) ? plain : null);
            Assert.IsTrue(model.Warnings.Any(warning => warning.Contains("no part without markings") && warning.Contains("str_asphdrk.bmp")),
                string.Join(Environment.NewLine, model.Warnings));
            MouthUs(model, "str_asphdrk.bmp");
            CollectionAssert.Contains(model.Generated.Textures, OmsiRoadTypeWriter.AsphaltTexture);

            var missing = Piece(path => string.Equals(path, LinedPath, StringComparison.OrdinalIgnoreCase) ? striped : null);
            Assert.IsTrue(missing.Warnings.Any(warning => warning.Contains("is missing")), string.Join(Environment.NewLine, missing.Warnings));
            MouthUs(missing, "Lined.bmp");
        }
    }
}
