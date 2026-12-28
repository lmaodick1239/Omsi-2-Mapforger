using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// The object of a road piece with one mouth (ADR 106, M1 step 5): its model joins the main spline exactly at both cuts and the
    /// side spline at the port, its surfaces are sound and face up, the mouth leaves room for layers crossing it, and its .sco carries
    /// the definition and connection points with real heights.
    /// </summary>
    public sealed partial class OmsiRoadPieceGeneratorTests
    {
        private const string MainPath = @"Splines\Test\Main.sli";
        private const string SidePath = @"Splines\Test\Side.sli";
        private const double Tolerance = 1e-3;

        private static byte[] Sli(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        private sealed class Case
        {
            public OmsiRoadPieceDefinition Definition;
            public string Main, Side;
            public byte[] MainBytes, SideBytes;
            public OmsiSplineRecord Spline, SideSpline;
            public OmsiRoadPieceModel Model;
            public OmsiSplineProfile MainProfile => OmsiSplineProfile.Parse(MainBytes ?? Sli(Main), MainPath);
            public OmsiSplineProfile SideProfile => OmsiSplineProfile.Parse(SideBytes ?? Sli(Side), SidePath);
        }

        private static Case Make(string main, string side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline, OmsiSplineRecord sideSpline = null)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(main), Sli(side), spline, sideSpline, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return new Case { Definition = definition, Main = main, Side = side, Spline = spline, SideSpline = sideSpline, Model = model };
        }

        private static OmsiSplineRecord Chained(OmsiSplineRecord spline, double chain)
        {
            spline.ChainOffset = chain;
            return spline;
        }

        private static Case A1(OmsiRoadPieceSide side = OmsiRoadPieceSide.Right)
        {
            return Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.NarrowSide, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, side, 60),
                Chained(OmsiRoadPieceLayoutTests.Spline(100), 37.3));
        }

        private static Case A2()
        {
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(0, 160, 60, OmsiRoadPieceSide.Right, 35),
                Chained(OmsiRoadPieceLayoutTests.Spline(200), 12.75));
        }

        private static Case A3(OmsiRoadPieceSide side)
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120, 150, 3, 5, 2.5, 1.5), 5.5);
            var main = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.Street);
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 80, 30, side, 80);
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            return Make(OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.SharedSurface, definition, spline);
        }

        private static IEnumerable<Case> Cases()
        {
            yield return A1();
            yield return A1(OmsiRoadPieceSide.Left);
            yield return A2();
            yield return A3(OmsiRoadPieceSide.Right);
            yield return A3(OmsiRoadPieceSide.Left);
        }

        /// <summary>A vertex of the model in the main spline's tile: x, y plan, h absolute height, u, v and its texture file.</summary>
        private struct Vertex
        {
            public double X, Y, H, U, V;
            public string Texture;
        }

        private static List<Vertex> ModelVertices(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            var result = new List<Vertex>();
            foreach (var mesh in model.Meshes)
                for (var index = 0; index < mesh.Positions.Count / 3; index++)
                {
                    frame.ToTile(mesh.Positions[index * 3], mesh.Positions[index * 3 + 2], out var x, out var y);
                    result.Add(new Vertex
                    {
                        X = x, Y = y, H = mesh.Positions[index * 3 + 1] + frame.OriginHeight, U = mesh.Uvs[index * 2], V = mesh.Uvs[index * 2 + 1], Texture = mesh.Texture
                    });
                }
            return result;
        }

        private static List<Vertex> SplineVertices(OmsiSplineRecord spline, OmsiSplineProfile profile)
        {
            var result = new List<Vertex>();
            foreach (var surface in OmsiSplineSurface.Build(spline, profile, true))
            {
                var texture = System.IO.Path.GetFileName(profile.Textures[surface.TextureIndex].Path);
                for (var index = 0; index < surface.VertexCount; index++)
                    result.Add(new Vertex
                    {
                        X = surface.Positions[index * 3], Y = surface.Positions[index * 3 + 2], H = surface.Positions[index * 3 + 1], U = surface.Uvs[index * 2],
                        V = surface.Uvs[index * 2 + 1], Texture = texture
                    });
            }
            return result;
        }

        private static double Fraction(double value) => value - Math.Floor(value);

        private static bool SameV(double a, double b)
        {
            var difference = Math.Abs(Fraction(a) - Fraction(b));
            return difference < Tolerance || Math.Abs(difference - 1.0) < Tolerance;
        }

        /// <summary>Every vertex of <paramref name="expected"/> has a vertex of <paramref name="actual"/> in the same place, height, texture, u and v.</summary>
        private static void AssertCovered(List<Vertex> expected, List<Vertex> actual, string what)
        {
            Assert.IsNotEmpty(expected, what + ": no vertices to compare");
            foreach (var want in expected)
            {
                var found = actual.Any(have => have.Texture == want.Texture && Math.Abs(have.X - want.X) < Tolerance && Math.Abs(have.Y - want.Y) < Tolerance &&
                                               Math.Abs(have.H - want.H) < Tolerance && Math.Abs(have.U - want.U) < Tolerance && SameV(have.V, want.V));
                if (found)
                    continue;
                var near = actual.Where(have => have.Texture == want.Texture).DefaultIfEmpty(actual[0]).OrderBy(have => (have.X - want.X) * (have.X - want.X) + (have.Y - want.Y) * (have.Y - want.Y)).First();
                Assert.Fail(what + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    ": no vertex at ({0:0.###}, {1:0.###}, h {2:0.###}, uv {3:0.###} {4:0.###}, {5}); nearest ({6:0.###}, {7:0.###}, h {8:0.###}, uv {9:0.###} {10:0.###}, {11})",
                    want.X, want.Y, want.H, want.U, want.V, want.Texture, near.X, near.Y, near.H, near.U, near.V, near.Texture));
            }
        }

        /// <summary>The vertices of a spline's surfaces on its cross-section at a distance (no skew in these cases).</summary>
        private static List<Vertex> AtDistance(List<Vertex> vertices, OmsiSplineRecord spline, double distance)
        {
            OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var centre, out var heading);
            // Along the spline's direction there: (sin, cos) in tile coordinates.
            return vertices.Where(vertex => Math.Abs((vertex.X - centre.X) * Math.Sin(heading) + (vertex.Y - centre.Y) * Math.Cos(heading)) < 1e-6).ToList();
        }

        [Test]
        public void BothEndsMatchTheRestOfTheSplineInPlaceHeightAndTextureCoordinates()
        {
            foreach (var piece in Cases())
                AssertSeams(piece);
        }

        /// <summary>Both cuts of the piece match the rest of its main spline in place, height, texture, u and v, both ways round.</summary>
        private static void AssertSeams(Case piece)
        {
            {
                var definition = piece.Definition;
                var profile = piece.MainProfile;
                var model = ModelVertices(piece.Model);
                var name = (piece.Main ?? "raw profile") + " (" + definition.Mouths[0].Side + (piece.Spline.IsMirrored ? ", mirrored" : "") + ")";
                // The rest of the spline before and after the piece, as cutting it out leaves it; a piece from the spline's start compares with the whole.
                var before = definition.StartStation > 0 ? OmsiRoadPieceGenerator.Section(piece.Spline, 0.0, definition.StartStation) : piece.Spline;
                var beforeAt = definition.StartStation > 0 ? before.LengthMeters : 0.0;
                var after = definition.EndStation < piece.Spline.LengthMeters
                    ? OmsiRoadPieceGenerator.Section(piece.Spline, definition.EndStation, piece.Spline.LengthMeters) : piece.Spline;
                var afterAt = definition.EndStation < piece.Spline.LengthMeters ? 0.0 : piece.Spline.LengthMeters;
                AssertCovered(AtDistance(SplineVertices(before, profile), before, beforeAt), AtDistance(model, before, beforeAt), name + " at s0");
                AssertCovered(AtDistance(SplineVertices(after, profile), after, afterAt), AtDistance(model, after, afterAt), name + " at s1");
                // And the other way round: nothing of the piece on its end lines that the spline does not draw there.
                AssertCovered(AtDistance(model, before, beforeAt), AtDistance(SplineVertices(before, profile), before, beforeAt), name + ": piece at s0");
                AssertCovered(AtDistance(model, after, afterAt), AtDistance(SplineVertices(after, profile), after, afterAt), name + ": piece at s1");
            }
        }

        [Test]
        public void TheSectionDrawsWhatTheWholeSplineDrawsThere()
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120, 150, 3, 5, 2.5, 1.5), 5.5);
            spline.IsSplineH = false;
            var section = OmsiRoadPieceGenerator.Section(spline, 20, 80);
            foreach (var distance in new[] { 0.0, 13.7, 60.0 })
            {
                OmsiMapGeometry.GetLocalFrameAt(spline, 20 + distance, out var whole, out var wholeHeading);
                OmsiMapGeometry.GetLocalFrameAt(section, distance, out var part, out var partHeading);
                Assert.AreEqual(whole.X, part.X, 1e-6);
                Assert.AreEqual(whole.Y, part.Y, 1e-6);
                Assert.AreEqual(wholeHeading, partHeading, 1e-9);
                foreach (var across in new[] { -4.0, 0.0, 6.5, 12.0 })
                    Assert.AreEqual(spline.SurfaceHeightAt(20 + distance, across, 10), section.SurfaceHeightAt(distance, across, 10), 1e-9);
            }
            Assert.AreEqual(25.5, section.ChainOffset.Value, 1e-12);
        }

        [Test]
        public void ThePortMatchesTheStartOfTheSideSpline()
        {
            foreach (var withHeight in new[] { false, true })
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
                var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100, 0, 2, 2, 1, 1), 3);
                var side = new OmsiSplineRecord
                {
                    Height = 10.8 + (withHeight ? 0.9 : 0.0), EndHeight = 12, GradientStartPercent = 4, GradientEndPercent = 2, CantStartPercent = -1.5,
                    CantEndPercent = 0, LengthMeters = 60, ChainOffset = 0
                };
                var first = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.Street, definition, spline, side);
                var arm = first.Model.Layout.Arm;
                side.LocalX = arm.PortTileX;
                side.LocalY = arm.PortTileY;
                side.HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
                var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.Street, definition, spline, side);
                Assert.AreEqual(arm.PortTileX, piece.Model.Layout.Arm.PortTileX, 1e-9);
                var expected = AtDistance(SplineVertices(side, piece.SideProfile), side, 0.0);
                var model = AtDistance(ModelVertices(piece.Model), side, 0.0);
                AssertCovered(expected, model, "port");
                // The connection point at the port lies on the side spline's start with its height and heading.
                var port = piece.Model.Connections[2];
                piece.Model.Layout.Frame.ToTile(port.X, port.Y, out var x, out var y);
                Assert.AreEqual(side.LocalX, x, 1e-6);
                Assert.AreEqual(side.LocalY, y, 1e-6);
                Assert.AreEqual(side.Height, port.Height + piece.Model.Layout.Frame.OriginHeight, 1e-6);
                var heading = piece.Model.Layout.Frame.OriginHeadingRadians * 180.0 / Math.PI + port.HeadingDegrees;
                Assert.AreEqual(0.0, Math.IEEERemainder(heading - side.HeadingDegrees, 360.0), 1e-6);
            }
        }

        [Test]
        public void TheModelParsesAndHasNoDegenerateOrDownwardTriangles()
        {
            foreach (var piece in Cases())
            {
                var model = piece.Model;
                var x = OmsiXMesh.Parse(Encoding.UTF8.GetBytes(model.Generated.Model));
                Assert.AreEqual(model.Meshes.Sum(mesh => mesh.Positions.Count / 3), x.Positions.Count);
                Assert.AreEqual(model.Meshes.Sum(mesh => mesh.Triangles.Count), x.TriangleIndices.Count);
                Assert.AreEqual(model.Meshes.Count, x.Materials.Count);
                foreach (var mesh in model.Meshes)
                    for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    {
                        double[] P(int vertex) => new[] { mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 1], mesh.Positions[vertex * 3 + 2] };
                        var a = P(mesh.Triangles[index]);
                        var b = P(mesh.Triangles[index + 1]);
                        var c = P(mesh.Triangles[index + 2]);
                        double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                        var area = 0.5 * Math.Sqrt(nx * nx + ny * ny + nz * nz);
                        Assert.Greater(area, 1e-6, piece.Main + " " + piece.Definition.Mouths[0].Side + " " + piece.Definition.Mouths[0].AngleDegrees + " " + mesh.Texture + ": degenerate triangle at " + string.Join(" / ", new[] { a, b, c }.Select(p => string.Join(" ", p.Select(q => q.ToString("0.####"))))));
                        // Faces lying flat face up (OMSI's normal (b - a) × (c - a)); upright faces may face either way.
                        var flat = Math.Abs(ny) / (2.0 * area);
                        if (flat > 0.5)
                            Assert.Greater(ny, 0.0, mesh.Texture + ": a flat face facing down");
                    }
            }
        }

        [Test]
        public void TheLaidOutSurfacesHaveNoEdgeLongerThanTwoMetres()
        {
            var piece = A3(OmsiRoadPieceSide.Right);
            var layout = piece.Model.Layout;
            var mouth = layout.MouthSurface.Points;
            double minX = mouth.Min(p => p.X), maxX = mouth.Max(p => p.X), minY = mouth.Min(p => p.Y), maxY = mouth.Max(p => p.Y);
            var checkedTriangles = 0;
            foreach (var mesh in piece.Model.Meshes)
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var corners = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).Select(v => new[] { mesh.Positions[v * 3], mesh.Positions[v * 3 + 2] }).ToList();
                    var cx = corners.Average(p => p[0]);
                    var cy = corners.Average(p => p[1]);
                    if (!Inside(mouth, cx, cy))
                        continue;
                    checkedTriangles++;
                    for (var k = 0; k < 3; k++)
                    {
                        var a = corners[k];
                        var b = corners[(k + 1) % 3];
                        Assert.LessOrEqual(Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), OmsiRoadPieceGenerator.MaximumEdge + 1e-6);
                    }
                }
            Assert.Greater(checkedTriangles, 10);
            Assert.Less(minX, maxX);
            Assert.Less(minY, maxY);
        }

        private static bool Inside(List<OmsiPiecePoint> ring, double x, double y)
        {
            var inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if ((ring[i].Y > y) != (ring[j].Y > y) && x < (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
                    inside = !inside;
            return inside;
        }

        private static double Distance(List<OmsiPiecePoint> ring, double x, double y)
        {
            var best = double.MaxValue;
            for (var index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                var square = dx * dx + dy * dy;
                var share = square < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / square));
                best = Math.Min(best, Math.Sqrt(Math.Pow(a.X + dx * share - x, 2) + Math.Pow(a.Y + dy * share - y, 2)));
            }
            return best;
        }

        [Test]
        public void TheMouthLeavesRoomForTheCyclePathCrossingIt()
        {
            foreach (var setback in new[] { 0.0, 1.5 })
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
                var layers = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.A1Main);
                var cycle = layers.RightSide.Single(layer => layer.Kind == OmsiLayerKind.CyclePath);
                if (setback > 0)
                {
                    definition.Mouths[0].UpstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, setback);
                    definition.Mouths[0].DownstreamLayers.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, setback);
                }
                var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.NarrowSide, definition, Chained(OmsiRoadPieceLayoutTests.Spline(100), 0));
                var layout = piece.Model.Layout;
                var across = layout.Shapes.Single(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && shape.Kind == OmsiLayerKind.CyclePath);
                // Both textures are the same asphalt here, so the mouth's own triangles are checked: none lies on the cycle path.
                var mouthArea = 0.0;
                foreach (var triangle in piece.Model.MouthTriangles)
                {
                    var cx = (triangle[0] + triangle[2] + triangle[4]) / 3.0;
                    var cy = (triangle[1] + triangle[3] + triangle[5]) / 3.0;
                    mouthArea += 0.5 * ((triangle[2] - triangle[0]) * (triangle[5] - triangle[1]) - (triangle[3] - triangle[1]) * (triangle[4] - triangle[0]));
                    Assert.IsFalse(Inside(across.Points, cx, cy) && Distance(across.Points, cx, cy) > 0.01, "the mouth overlaps the cycle path across it");
                    for (var corner = 0; corner < 3; corner++)
                        Assert.IsFalse(Inside(across.Points, triangle[corner * 2], triangle[corner * 2 + 1]) &&
                                       Distance(across.Points, triangle[corner * 2], triangle[corner * 2 + 1]) > 0.01, "a mouth point lies on the cycle path");
                }
                var outline = OmsiRoadPieceLayout.SignedArea(layout.MouthSurface.Points);
                var acrossInMouth = OmsiRoadPieceLayout.SignedArea(across.Points);
                Assert.Greater(mouthArea, 10.0);
                Assert.Less(mouthArea, outline - 0.5 * acrossInMouth, "the mouth gave up the cycle path's room");
                var gaps = layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.SetbackGap).ToList();
                Assert.AreEqual(setback > 0 ? 2 : 0, gaps.Count, "setback gaps");
                foreach (var gap in gaps)
                {
                    Assert.IsTrue(OmsiRoadPieceLayout.IsSimple(gap.Points), gap + " crosses itself");
                    Assert.Greater(OmsiRoadPieceLayout.SignedArea(gap.Points), 0.5, gap + " is closed with area");
                    // The gap is filled with the verge inside the cycle path.
                    Assert.AreEqual(OmsiLayerKind.Verge, gap.Kind);
                }
            }
        }

        [Test]
        public void EveryTextureComesFromTheProfilesAndIsCopied()
        {
            foreach (var piece in Cases())
            {
                var paths = piece.MainProfile.Textures.Concat(piece.SideProfile.Textures).Select(texture => texture.Path).ToList();
                foreach (var mesh in piece.Model.Meshes)
                    Assert.IsTrue(paths.Any(path => string.Equals(System.IO.Path.GetFileName(path), mesh.Texture, StringComparison.OrdinalIgnoreCase)), mesh.Texture);
                foreach (var texture in piece.Model.Generated.Textures)
                    Assert.Contains(texture, paths);
                Assert.AreEqual(piece.Model.Meshes.Count, piece.Model.Generated.Textures.Count);
            }
        }

        [Test]
        public void TheScoCarriesTheDefinitionAndConnectionPointsWithRealHeights()
        {
            var piece = A3(OmsiRoadPieceSide.Right);
            var sco = piece.Model.Generated.Sco;
            Assert.AreEqual(OmsiGeneratedObjectKind.RoadPiece, OmsiGeneratedObjects.KindOf(sco));
            var read = OmsiRoadPieceDefinition.Parse(sco);
            // The definition written is the one given with the keys of the paths made (M1 step 6); the one given is left as it was.
            Assert.AreEqual(piece.Model.Definition.Write(), read.Write());
            Assert.IsEmpty(piece.Definition.PathKeys);
            CollectionAssert.AreEqual(piece.Model.Paths.Keys, read.PathKeys);
            Assert.AreEqual(sco, read.WriteInto(sco), "writing the definition into its own .sco changes nothing");
            var scenery = OmsiSceneryObject.Parse(OmsiTextFile.Encode(sco, OmsiTextEncoding.Windows1252));
            Assert.AreEqual(3, scenery.SplineHelpers.Count);
            var frame = piece.Model.Layout.Frame;
            var spline = piece.Spline;
            for (var end = 0; end < 2; end++)
            {
                var helper = scenery.SplineHelpers[end];
                var distance = end == 0 ? piece.Definition.StartStation : piece.Definition.EndStation;
                Assert.AreEqual(MainPath, helper.SplinePath);
                frame.ToTile(helper.X, helper.Y, out var x, out var y);
                OmsiMapGeometry.GetLocalFrameAt(spline, distance, out var centre, out var heading);
                Assert.AreEqual(centre.X, x, 1e-5);
                Assert.AreEqual(centre.Y, y, 1e-5);
                Assert.AreEqual(spline.HeightAt(distance), helper.Height + frame.OriginHeight, 1e-5);
                var outward = heading * 180.0 / Math.PI + (end == 0 ? 180.0 : 0.0);
                Assert.AreEqual(0.0, Math.IEEERemainder(frame.OriginHeadingRadians * 180.0 / Math.PI + helper.HeadingDegrees - outward, 360.0), 1e-4);
            }
            // The main road climbs, so the ends are not at the origin's height.
            Assert.Greater(Math.Abs(scenery.SplineHelpers[1].Height - scenery.SplineHelpers[0].Height), 1.0);
            Assert.AreEqual(SidePath, scenery.SplineHelpers[2].SplinePath);
            StringAssert.Contains("[collision_mesh]", sco);
            Assert.AreEqual(piece.Model.Paths.Paths.Count, scenery.Paths.Count);
            Assert.Greater(scenery.Paths.Count, 0);
        }

        [Test]
        public void SideLayersWithoutAPartnerStartWithAClosedEndAndAWarning()
        {
            var piece = Make(OmsiRoadPieceLayoutTests.SharedSurface, OmsiRoadPieceLayoutTests.Street, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 90),
                Chained(OmsiRoadPieceLayoutTests.Spline(100), 0));
            var warnings = piece.Model.Warnings.Where(warning => warning.Contains("has no partner on the main road")).ToList();
            Assert.AreEqual(2, warnings.Count, string.Join(Environment.NewLine, piece.Model.Warnings));
            Assert.IsTrue(warnings.All(warning => warning.Contains("closed end")));
            // A face stands across each sidewalk at the arm's start: upright triangles there.
            var arm = piece.Model.Layout.Arm;
            var upright = 0;
            foreach (var mesh in piece.Model.Meshes)
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var vertices = Enumerable.Range(0, 3).Select(k => mesh.Triangles[index + k]).ToList();
                    var onStart = vertices.All(v => Math.Abs(mesh.Positions[v * 3] * arm.DirectionX + mesh.Positions[v * 3 + 2] * arm.DirectionY - arm.Start) < 1e-6);
                    var heights = vertices.Select(v => mesh.Positions[v * 3 + 1]).ToList();
                    if (onStart && heights.Max() - heights.Min() > 0.05)
                        upright++;
                }
            Assert.GreaterOrEqual(upright, 4);
        }

        [Test]
        public void TheSameInputGivesTheSameFiles()
        {
            var first = A2().Model.Generated;
            var second = A2().Model.Generated;
            Assert.AreEqual(first.Sco, second.Sco);
            Assert.AreEqual(first.Model, second.Model);
        }

        [Test]
        public void APieceThatCannotBeLaidOutGivesNoFiles()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.A1Main), Sli(OmsiRoadPieceLayoutTests.NarrowSide),
                OmsiRoadPieceLayoutTests.Spline(100), new OmsiSplineRecord { Height = 20, EndHeight = 20, LengthMeters = 50 });
            Assert.IsFalse(model.IsBuilt);
            Assert.IsNull(model.Generated);
            Assert.IsNotEmpty(model.Errors);
        }

        /// <summary>How far the piece's vertices near a cut lie past it along the road leaving there (positive outwards), within a width across.</summary>
        private static List<double> PastTheCut(OmsiRoadPieceModel model, double x, double y, double headingRadians, double halfWidth)
        {
            var result = new List<double>();
            double dx = Math.Sin(headingRadians), dy = Math.Cos(headingRadians);
            foreach (var vertex in ModelVertices(model))
            {
                var along = (vertex.X - x) * dx + (vertex.Y - y) * dy;
                var across = (vertex.X - x) * dy - (vertex.Y - y) * dx;
                if (Math.Abs(across) <= halfWidth && Math.Abs(along) < 1.0)
                    result.Add(along);
            }
            return result;
        }

        [Test]
        public void TheEndRowsReachJustUnderTheAdjoiningSplinesAndTheConnectionsStayAtTheEnds()
        {
            Assert.Greater(OmsiRoadPieceGenerator.EndOverlap, 0.0);
            Assert.LessOrEqual(OmsiRoadPieceGenerator.EndOverlap, 0.02);
            foreach (var piece in Cases())
            {
                var model = piece.Model;
                var frame = model.Layout.Frame;
                var name = piece.Main + " " + piece.Definition.Mouths[0].Side;
                foreach (var atStart in new[] { true, false })
                {
                    var distance = frame.StartDistance + (atStart ? 0.0 : frame.Length);
                    OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
                    var past = PastTheCut(model, end.X, end.Y, heading + (atStart ? Math.PI : 0.0), 15.0);
                    Assert.AreEqual(OmsiRoadPieceGenerator.EndOverlap, past.Max(), 1e-6, name + (atStart ? " start" : " end"));
                    // The connection point stays on the cut, with the road's height there.
                    var connection = model.Connections[atStart ? 0 : 1];
                    frame.ToTile(connection.X, connection.Y, out var cx, out var cy);
                    Assert.AreEqual(end.X, cx, 1e-6, name);
                    Assert.AreEqual(end.Y, cy, 1e-6, name);
                    Assert.AreEqual(piece.Spline.HeightAt(distance), connection.Height + frame.OriginHeight, 1e-6, name);
                }
                // The arm reaches the overlap past the port; the port's connection point stays on the port.
                var arm = model.Layout.Arm;
                var portPast = PastTheCut(model, arm.PortTileX, arm.PortTileY, arm.PortHeadingRadians, 3.0);
                Assert.AreEqual(OmsiRoadPieceGenerator.EndOverlap, portPast.Max(), 1e-6, name + " port");
                var port = model.Connections[2];
                Assert.AreEqual(arm.Port.X, port.X, 1e-9);
                Assert.AreEqual(arm.Port.Y, port.Y, 1e-9);
                Assert.AreEqual(arm.Port.H, port.Height, 1e-9);
                Assert.AreEqual(3, model.Connections.Count);
            }
        }

        [Test]
        public void TheOverlapSinksTowardsItsFarEdge()
        {
            var piece = A1();
            var frame = piece.Model.Layout.Frame;
            var distance = frame.StartDistance + frame.Length;
            OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
            double dx = Math.Sin(heading), dy = Math.Cos(heading);
            var vertices = ModelVertices(piece.Model);
            var far = vertices.Where(vertex => Math.Abs((vertex.X - end.X) * dx + (vertex.Y - end.Y) * dy - OmsiRoadPieceGenerator.EndOverlap) < 1e-6).ToList();
            Assert.IsNotEmpty(far);
            foreach (var vertex in far)
            {
                // The vertex on the cut straight behind it, with the same texture and u.
                var near = vertices.Where(other => other.Texture == vertex.Texture && Math.Abs(other.U - vertex.U) < 1e-9 &&
                                                   Math.Abs((other.X - end.X) * dx + (other.Y - end.Y) * dy) < 1e-6 &&
                                                   Math.Abs((other.X - vertex.X) * dy - (other.Y - vertex.Y) * dx) < 1e-6).ToList();
                Assert.IsNotEmpty(near);
                var climb = piece.Spline.GradientAtPercent(distance) / 100.0 * OmsiRoadPieceGenerator.EndOverlap;
                Assert.IsTrue(near.Any(other => Math.Abs(vertex.H - (other.H + climb - OmsiRoadPieceGenerator.EndOverlapDrop)) < 1e-4), "the overlap does not sink");
            }
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void OnASlopedMainRoadThePortIsLevelAcrossAndItsLipReachesUnderTheSideRoad(OmsiRoadPieceSide mouthSide)
        {
            // As the road builder inserts a piece: no side spline yet, the main road climbing 2 %, the mouth at 75°. The side spline it
            // then lays from the port has no cant, so the port must be level across, or a step opens on its low side (Grundorf, seam 3).
            var piece = Make(OmsiRoadPieceLayoutTests.A1Main, OmsiRoadPieceLayoutTests.WideSide, OmsiRoadPieceLayoutTests.Piece(10, 90, 40, mouthSide, 75),
                OmsiRoadPieceLayoutTests.Spline(100, 0.0, 2.0, 2.0));
            var arm = piece.Model.Layout.Arm;
            Assert.AreEqual(0.0, arm.PortCantPercent, 1e-9);
            var sideSpline = new OmsiSplineRecord
            {
                LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI, Height = arm.PortHeight,
                EndHeight = arm.PortHeight + 0.4 * arm.PortGradientPercent, GradientStartPercent = arm.PortGradientPercent,
                GradientEndPercent = arm.PortGradientPercent, LengthMeters = 40
            };
            double dx = Math.Sin(arm.PortHeadingRadians), dy = Math.Cos(arm.PortHeadingRadians);
            // The side spline's own first row, across the port: every point with its height.
            var start = new List<double[]>();
            foreach (var surface in OmsiSplineSurface.Build(sideSpline, piece.SideProfile, true, false, false))
                for (var index = 0; index < surface.VertexCount; index++)
                {
                    double x = surface.Positions[index * 3], h = surface.Positions[index * 3 + 1], y = surface.Positions[index * 3 + 2];
                    if (Math.Abs((x - arm.PortTileX) * dx + (y - arm.PortTileY) * dy) < 1e-6)
                        start.Add(new[] { (x - arm.PortTileX) * dy - (y - arm.PortTileY) * dx, h });
                }
            Assert.IsNotEmpty(start);
            var climb = arm.PortGradientPercent / 100.0 * OmsiRoadPieceGenerator.EndOverlap;
            var port = 0;
            var lip = 0;
            foreach (var vertex in ModelVertices(piece.Model))
            {
                var along = (vertex.X - arm.PortTileX) * dx + (vertex.Y - arm.PortTileY) * dy;
                var across = (vertex.X - arm.PortTileX) * dy - (vertex.Y - arm.PortTileY) * dx;
                if (Math.Abs(along) < 1e-6)
                {
                    port++;
                    Assert.IsTrue(start.Any(point => Math.Abs(point[0] - across) < 1e-4 && Math.Abs(point[1] - vertex.H) < 1e-4),
                        "the port does not meet the side spline at " + across.ToString("0.###") + ", " + vertex.H.ToString("0.####"));
                }
                else if (Math.Abs(along - OmsiRoadPieceGenerator.EndOverlap) < 1e-6)
                {
                    lip++;
                    Assert.IsTrue(start.Any(point => Math.Abs(point[0] - across) < 1e-4 &&
                                                     Math.Abs(point[1] + climb - OmsiRoadPieceGenerator.EndOverlapDrop - vertex.H) < 1e-4),
                        "the lip does not lie just under the side spline at " + across.ToString("0.###") + ", " + vertex.H.ToString("0.####"));
                }
            }
            Assert.Greater(port, 0);
            Assert.Greater(lip, 0);
        }

        [Test]
        public void OnlyUpFacingStripsGetAnEndLip()
        {
            var flat = new OmsiProfileStrip();
            flat.Points.Add(new OmsiProfilePoint { X = 3.0, Height = 0.15 });
            flat.Points.Add(new OmsiProfilePoint { X = 5.5, Height = 0.17 });
            var face = new OmsiProfileStrip();
            face.Points.Add(new OmsiProfilePoint { X = 5.5, Height = 0.17 });
            face.Points.Add(new OmsiProfilePoint { X = 5.52, Height = -0.3 });
            Assert.IsTrue(OmsiRoadPieceGenerator.LipsOver(flat));
            Assert.IsFalse(OmsiRoadPieceGenerator.LipsOver(face));

            // No side face in the lip of a real piece: no triangle edge along its far edge is steep.
            var piece = A1();
            var frame = piece.Model.Layout.Frame;
            var distance = frame.StartDistance + frame.Length;
            OmsiMapGeometry.GetLocalFrameAt(piece.Spline, distance, out var end, out var heading);
            double dx = Math.Sin(heading), dy = Math.Cos(heading);
            var edges = 0;
            foreach (var mesh in piece.Model.Meshes)
            {
                bool Far(int vertex, out double lateral, out double height)
                {
                    frame.ToTile(mesh.Positions[vertex * 3], mesh.Positions[vertex * 3 + 2], out var x, out var y);
                    lateral = (x - end.X) * dy - (y - end.Y) * dx;
                    height = mesh.Positions[vertex * 3 + 1];
                    return Math.Abs((x - end.X) * dx + (y - end.Y) * dy - OmsiRoadPieceGenerator.EndOverlap) < 1e-6;
                }
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        if (!Far(mesh.Triangles[index + corner], out var lateralA, out var heightA) ||
                            !Far(mesh.Triangles[index + (corner + 1) % 3], out var lateralB, out var heightB))
                            continue;
                        edges++;
                        Assert.LessOrEqual(Math.Abs(heightA - heightB), Math.Abs(lateralA - lateralB) + 1e-6,
                                           "a steep face in the end lip at " + lateralA.ToString("0.###"));
                    }
            }
            Assert.Greater(edges, 0);
        }

        private static OmsiObjectRecord Placed(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            return new OmsiObjectRecord
            {
                AssetPath = "piece.sco", LocalX = frame.OriginTileX, LocalY = frame.OriginTileY, Height = frame.OriginHeight,
                HeadingDegrees = frame.OriginHeadingRadians * 180.0 / Math.PI
            };
        }

        /// <summary>The main road before and after the piece and the side road from its port (turned by <paramref name="sideTurnDegrees"/>), as the map joins them.</summary>
        private static List<OmsiSplineRecord> JoinedSplines(Case piece, double sideTurnDegrees)
        {
            var definition = piece.Definition;
            var before = OmsiRoadPieceGenerator.Section(piece.Spline, 0.0, definition.StartStation);
            var after = OmsiRoadPieceGenerator.Section(piece.Spline, definition.EndStation, piece.Spline.LengthMeters);
            var arm = piece.Model.Layout.Arm;
            var side = new OmsiSplineRecord
            {
                LocalX = arm.PortTileX, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI + sideTurnDegrees,
                Height = arm.PortHeight, EndHeight = arm.PortHeight, LengthMeters = 40
            };
            return new List<OmsiSplineRecord> { before, after, side };
        }

        private static string Describe(List<OmsiRoadPiecePortMismatch> ports)
        {
            return string.Join(", ", ports.Select(port => port.ConnectionIndex + ": off " + port.OffsetMeters + " m, turned " + port.TurnDegrees + "°, up " + port.HeightMeters + " m"));
        }

        [Test]
        public void ACleanPieceMeetsAllItsRoads()
        {
            foreach (var piece in new[] { A1(), A1(OmsiRoadPieceSide.Left), A3(OmsiRoadPieceSide.Right), A3(OmsiRoadPieceSide.Left) })
            {
                var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), JoinedSplines(piece, 0.0));
                Assert.IsEmpty(ports, piece.Main + " " + piece.Definition.Mouths[0].Side + ": " + Describe(ports));
            }
        }

        [Test]
        public void ASideRoadTurnedAfterBuildingIsReported()
        {
            var piece = A1();
            var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), JoinedSplines(piece, 1.98));
            Assert.AreEqual(1, ports.Count, Describe(ports));
            Assert.IsTrue(ports[0].IsPort);
            Assert.AreEqual(1.98, ports[0].TurnDegrees, 1e-6);
            Assert.Less(ports[0].OffsetMeters, 1e-6);
            // A few centimetres off is reported too.
            var shifted = JoinedSplines(piece, 0.0);
            shifted[2].LocalX += 0.05;
            var moved = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), shifted);
            Assert.AreEqual(1, moved.Count, Describe(moved));
            Assert.AreEqual(0.05, moved[0].OffsetMeters, 1e-6);
            // A road ending farther away than the search reach is not joined, so not reported.
            var far = JoinedSplines(piece, 0.0);
            far[2].LocalX += 1.0;
            Assert.IsEmpty(OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), far));
        }

        [Test]
        public void AnUnrelatedSplineEndNearAPortIsNotReported()
        {
            var piece = A1();
            var splines = JoinedSplines(piece, 0.0);
            var arm = piece.Model.Layout.Arm;
            // A parallel track starting 0.2 m beside the port, nearer than nothing but leaving at a different heading.
            splines.Insert(0, new OmsiSplineRecord
            {
                LocalX = arm.PortTileX + 0.2, LocalY = arm.PortTileY, HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI + 35.0,
                Height = arm.PortHeight, EndHeight = arm.PortHeight, LengthMeters = 30
            });
            var ports = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), splines);
            Assert.IsEmpty(ports, Describe(ports));
            // Without the real side road, the unrelated end is the only candidate and is reported.
            splines.RemoveAt(splines.Count - 1);
            var alone = OmsiRoadPieceEditing.CheckPorts(piece.Model, Placed(piece.Model), splines);
            Assert.AreEqual(1, alone.Count, Describe(alone));
            Assert.AreEqual(0.2, alone[0].OffsetMeters, 1e-6);
        }

        // ---- Crossing (Gehwegüberfahrt, M1.9) ----

        /// <summary>A street with a parking verge between carriageway and kerb, as the Debstedter Straße in Bremenhaven.</summary>
        internal const string VergeStreet = "walk 2 | drive 3.5 back | drive 3.5 | parking 2.5 | walk 2";

        /// <summary>
        /// The verge street with its sidewalk on the mouth's side running across a shared-surface side road (Driftweg); <paramref name="main"/>
        /// replaces its profile, <paramref name="radius"/> both corners' radius; without <paramref name="across"/> the sidewalk does what it
        /// does by default (no crossing).
        /// </summary>
        private static Case Driveway(OmsiRoadPieceSide side, double angle = 90, double? radius = null, byte[] main = null, double station = 40, bool across = true,
            double start = 20, double end = 80, bool mirrored = false, double mainRadius = 0)
        {
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(Math.Max(120.0, end + 20.0), mainRadius, 2, 2), 3.25);
            spline.IsMirrored = mirrored;
            var mainBytes = main ?? Sli(VergeStreet);
            var layers = OmsiCrossSectionLayers.Classify(mainBytes, MainPath, mirrored);
            var definition = OmsiRoadPieceLayoutTests.Piece(start, end, station, side, angle);
            if (radius.HasValue)
            {
                definition.Mouths[0].Upstream.Radius = radius.Value;
                definition.Mouths[0].Downstream.Radius = radius.Value;
            }
            var sidewalk = (side == OmsiRoadPieceSide.Right ? layers.RightSide : layers.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            if (across)
            {
                definition.Mouths[0].UpstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
                definition.Mouths[0].DownstreamLayers.Set(sidewalk, OmsiLayerBehaviour.ContinuesAcross);
            }
            var model = OmsiRoadPieceGenerator.Build(definition, mainBytes, Sli(OmsiRoadPieceLayoutTests.SharedSurface), spline, null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return new Case
            {
                Definition = definition, Main = main == null ? VergeStreet : null, MainBytes = main, Side = OmsiRoadPieceLayoutTests.SharedSurface, Spline = spline,
                Model = model
            };
        }

        /// <summary>The verge street's profile text with some of its points changed (each must be there).</summary>
        private static byte[] VergeStreetWith(params string[] changes)
        {
            var text = OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(VergeStreet)).Sli;
            for (var index = 0; index + 1 < changes.Length; index += 2)
            {
                Assert.IsTrue(text.Contains(changes[index]), "the profile holds no \"" + changes[index] + "\"");
                text = text.Replace(changes[index], changes[index + 1]);
            }
            return OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252);
        }

        /// <summary>Every vertex of the model is a finite number and every triangle has an area.</summary>
        private static void AssertSoundMeshes(OmsiRoadPieceModel model, string what)
        {
            foreach (var mesh in model.Meshes)
            {
                var p = mesh.Positions;
                Assert.IsTrue(p.All(value => !double.IsNaN(value) && !double.IsInfinity(value)), what + ", " + mesh.Texture + ": a position is not a number");
                Assert.IsTrue(mesh.Uvs.All(value => !double.IsNaN(value) && !double.IsInfinity(value)), what + ", " + mesh.Texture + ": a uv is not a number");
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    int a = mesh.Triangles[index] * 3, b = mesh.Triangles[index + 1] * 3, c = mesh.Triangles[index + 2] * 3;
                    double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
                    double vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                    double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
                    var area = 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz);
                    Assert.Greater(area, 1e-9, what + ", " + mesh.Texture + ": triangle " + index / 3 + " has no area at " + p[a].ToString("0.000") + ", " +
                                               p[a + 2].ToString("0.000"));
                }
            }
        }

        /// <summary>A vertical face: two vertices of a triangle at one plan position; its station, t, height and texture.</summary>
        private struct Face
        {
            public double S, T, Height;
            public string Texture;
        }

        private static List<Face> VerticalFaces(OmsiRoadPieceModel model)
        {
            var frame = model.Layout.Frame;
            var faces = new List<Face>();
            foreach (var mesh in model.Meshes)
            {
                var p = mesh.Positions;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var a = mesh.Triangles[index + corner];
                        var b = mesh.Triangles[index + (corner + 1) % 3];
                        if (Math.Abs(p[a * 3] - p[b * 3]) > 1e-6 || Math.Abs(p[a * 3 + 2] - p[b * 3 + 2]) > 1e-6)
                            continue;
                        var height = Math.Abs(p[a * 3 + 1] - p[b * 3 + 1]);
                        if (height < 1e-4)
                            continue;
                        frame.ToCurve(p[a * 3], p[a * 3 + 2], out var s, out var t);
                        faces.Add(new Face { S = s, T = t, Height = height, Texture = mesh.Texture });
                    }
            }
            return faces;
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void ASidewalkAcrossTheMouthKeepsItsKerbLoweredWithTransitions(OmsiRoadPieceSide side)
        {
            var piece = Driveway(side);
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var main = OmsiRoadPieceLayoutTests.Layers(VergeStreet);
            var mouthSide = side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide;
            var kerb = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Kerb);
            var sidewalk = mouthSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing, "the sidewalk behind the verge is a crossing");
            Assert.AreEqual(sidewalk.Index, crossing.LayerIndex);
            Assert.AreEqual(kerb.Index, crossing.KerbIndex);
            Assert.IsFalse(piece.Model.Warnings.Any(warning => warning.Contains("kerb ends")), string.Join("\n", piece.Model.Warnings));
            Assert.Greater(crossing.LoweredTo - crossing.LoweredFrom, 3.0);
            Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.LoweredFrom - crossing.TransitionFrom, 1e-6);
            Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.TransitionTo - crossing.LoweredTo, 1e-6);
            // The layout's kerb runs on unbroken: before, across and after the mouth, at full height outside the transitions and lowered
            // to 3 cm over the carriageway between the corners.
            var kerbShapes = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == kerb.Index).ToList();
            CollectionAssert.AreEquivalent(new[] { OmsiRoadPieceShapePart.BeforeMouth, OmsiRoadPieceShapePart.AcrossMouth, OmsiRoadPieceShapePart.AfterMouth },
                kerbShapes.Select(shape => shape.Part));
            foreach (var point in kerbShapes.SelectMany(shape => shape.Points))
            {
                var road = frame.SurfaceHeight(point.S, point.T) + layout.MainRoadHeight;
                if (point.S >= crossing.LoweredFrom - 1e-6 && point.S <= crossing.LoweredTo + 1e-6)
                    Assert.AreEqual(road + OmsiRoadPieceCrossing.LoweredRise, point.H, 1e-6, "lowered at s " + point.S);
                else if (point.S <= crossing.TransitionFrom || point.S >= crossing.TransitionTo)
                    Assert.AreEqual(road + kerb.Height - layout.MainRoadHeight, point.H, 1e-6, "full height at s " + point.S);
            }
            // The model's kerb face runs from the start of one transition to the end of the other without a gap, in the kerb's texture,
            // as tall as the kerb at the transitions' outer ends and 3 cm between the corners.
            var faces = VerticalFaces(piece.Model);
            var kerbFaces = faces.Where(face => Math.Abs(face.T - kerb.Left) < 1e-3).OrderBy(face => face.S).ToList();
            Assert.IsNotEmpty(kerbFaces);
            Assert.AreEqual(1, kerbFaces.Select(face => face.Texture).Distinct().Count());
            Assert.AreEqual(crossing.TransitionFrom, kerbFaces.First().S, 1e-3);
            Assert.AreEqual(crossing.TransitionTo, kerbFaces.Last().S, 1e-3);
            for (var index = 1; index < kerbFaces.Count; index++)
                Assert.Less(kerbFaces[index].S - kerbFaces[index - 1].S, 1.5, "a gap in the kerb at s " + kerbFaces[index - 1].S);
            Assert.AreEqual(kerb.Height - layout.MainRoadHeight, kerbFaces.First().Height, 1e-3);
            Assert.AreEqual(kerb.Height - layout.MainRoadHeight, kerbFaces.Last().Height, 1e-3);
            foreach (var face in kerbFaces.Where(face => face.S >= crossing.LoweredFrom - 1e-6 && face.S <= crossing.LoweredTo + 1e-6))
                Assert.AreEqual(OmsiRoadPieceCrossing.LoweredRise, face.Height, 1e-3, "lowered face at s " + face.S);
            // Across the mouth nothing stands up higher than the lowered kerb: no wall at the sidewalk's edges, none towards the side road.
            var sigma = side == OmsiRoadPieceSide.Right ? 1.0 : -1.0;
            foreach (var face in faces.Where(face => face.S > crossing.LoweredFrom + 1e-3 && face.S < crossing.LoweredTo - 1e-3 && sigma * face.T > sigma * kerb.Left - 1e-3))
                Assert.LessOrEqual(face.Height, OmsiRoadPieceCrossing.LoweredRise + 1e-3, "a face of " + face.Height + " m at s " + face.S + ", t " + face.T);
            // Beyond the sidewalk the mouth ramps down to its own level at 1 in 10.
            Assert.AreEqual((sidewalk.Height - layout.BaseHeight) / OmsiRoadPieceLayout.RampGradient, crossing.OuterRampWidth, 1e-6);
            AssertSoundMeshes(piece.Model, side.ToString());
        }

        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void TurnsOverACrossingFollowItsSurface(OmsiRoadPieceSide side)
        {
            var piece = Driveway(side);
            AssertTurnsFollowTheCrossing(piece);
            AssertSoundMeshes(piece.Model, side.ToString());
            // The turns' arcs are cut where they run up the ramp onto the sidewalk's level, as pieces with keys of their own.
            Assert.IsTrue(piece.Model.Paths.Keys.Any(key => key.Contains(">") && key.EndsWith(".c2", StringComparison.Ordinal)), string.Join(" ", piece.Model.Paths.Keys));
        }

        /// <summary>The turns lie on the mouth's surface over the crossing, its ramps and the mouth beyond.</summary>
        private static void AssertTurnsFollowTheCrossing(Case piece)
        {
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var crossing = layout.Crossing;
            var sigma = crossing.Sigma;
            var checkedPoints = 0;
            for (var index = 0; index < piece.Model.Paths.Paths.Count; index++)
            {
                var key = piece.Model.Paths.Keys[index];
                if (!key.Contains(">"))
                    continue;
                var path = piece.Model.Paths.Paths[index];
                var record = new OmsiSplineRecord
                {
                    LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, RadiusMeters = path.RadiusMeters, LengthMeters = path.LengthMeters,
                    Height = path.Height, GradientStartPercent = path.GradientStart * 100.0, GradientEndPercent = path.GradientEnd * 100.0
                };
                for (var step = 0; step <= 10; step++)
                {
                    var along = path.LengthMeters * step / 10.0;
                    OmsiMapGeometry.GetLocalFrameAt(record, along, out var point, out _);
                    frame.ToCurve(point.X, point.Y, out var s, out var t);
                    // Over the crossing, the ramps beside it and the mouth beyond (the main carriageway keeps its own lanes' heights).
                    if (sigma * t < sigma * crossing.InnerT + 0.05 || sigma * t > sigma * crossing.OuterT + crossing.OuterRampWidth + 1.0)
                        continue;
                    // Up to the 3 cm lip of the lowered kerb, which the path rolls over in its first decimetres.
                    var lip = sigma * t < sigma * crossing.InnerT + 0.3 ? OmsiRoadPieceCrossing.LoweredRise : 0.0;
                    Assert.AreEqual(layout.SurfaceAt(point.X, point.Y), record.HeightAt(along), 0.02 + lip, key + " at " + along.ToString("0.00") + " m (t " + t.ToString("0.00") + ")");
                    checkedPoints++;
                }
            }
            Assert.Greater(checkedPoints, 20);
        }

        // ---- Crossing: review of M1.9 ----

        /// <summary>
        /// With a tight corner the ramp down beyond the sidewalk would reach past where the corners end: the arm then starts past the
        /// ramp, so mouth and arm meet at one height and the turns end where the side road's lanes begin.
        /// </summary>
        [TestCase(OmsiRoadPieceSide.Right, 3.0)]
        [TestCase(OmsiRoadPieceSide.Right, 4.0)]
        [TestCase(OmsiRoadPieceSide.Right, 5.0)]
        public void ATightCornerKeepsTheRampDownFromACrossingOutOfTheArm(OmsiRoadPieceSide side, double radius)
        {
            var piece = Driveway(side, radius: radius);
            var model = piece.Model;
            var layout = model.Layout;
            var frame = layout.Frame;
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing);
            Assert.Greater(crossing.OuterRampWidth, 1.0);
            var arm = layout.Arm;
            // Along the arm's start the crossing adds nothing: the mouth lies where the arm does.
            for (var step = 0; step <= 10; step++)
            {
                var offset = -3.0 + 6.0 * step / 10.0;
                double x = arm.DirectionX * arm.Start + arm.DirectionY * offset, y = arm.DirectionY * arm.Start - arm.DirectionX * offset;
                frame.ToCurve(x, y, out var s, out var t);
                Assert.AreEqual(0.0, crossing.Above(s, t), 1e-9, "at the arm's start, offset " + offset);
                Assert.AreEqual(layout.HeightAt(x, y, layout.BaseHeight, layout.SideRoadHeight), layout.SurfaceAt(x, y), 1e-9);
            }
            // The mouth's outline and the arm's carriageway share their points on the arm's start at one height.
            double Distance(OmsiPiecePoint point) => point.X * arm.DirectionX + point.Y * arm.DirectionY;
            var mouthEdge = layout.MouthSurface.Points.Where(point => Math.Abs(Distance(point) - arm.Start) < 1e-4).ToList();
            Assert.IsNotEmpty(mouthEdge);
            var armRoad = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.ArmLayer && shape.Kind == OmsiLayerKind.Carriageway)
                .SelectMany(shape => shape.Points).ToList();
            foreach (var point in mouthEdge)
                foreach (var other in armRoad.Where(other => Math.Abs(other.X - point.X) < 1e-4 && Math.Abs(other.Y - point.Y) < 1e-4))
                    Assert.AreEqual(point.H, other.H, 1e-6, "a step between mouth and arm at " + point.X.ToString("0.00") + ", " + point.Y.ToString("0.00"));
            // Each turn ends where a lane of the arm starts, at its height.
            var paths = model.Paths;
            var armLanes = paths.Keys.Where(key => key.StartsWith("0.2.", StringComparison.Ordinal) && !key.Contains(">")).Select(key => paths[key]).ToList();
            var ends = 0;
            foreach (var key in paths.Keys.Where(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)))
            {
                var path = paths[key];
                var record = new OmsiSplineRecord
                {
                    LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, RadiusMeters = path.RadiusMeters, LengthMeters = path.LengthMeters,
                    Height = path.Height, GradientStartPercent = path.GradientStart * 100.0, GradientEndPercent = path.GradientEnd * 100.0
                };
                foreach (var along in new[] { 0.0, path.LengthMeters })
                {
                    OmsiMapGeometry.GetLocalFrameAt(record, along, out var point, out _);
                    if (Math.Abs(point.X * arm.DirectionX + point.Y * arm.DirectionY - arm.Start) > 1e-3)
                        continue;
                    var lane = armLanes.Single(other => Math.Abs(other.X - point.X) < 1e-3 && Math.Abs(other.Y - point.Y) < 1e-3 ||
                                                         Math.Abs(EndX(other) - point.X) < 1e-3 && Math.Abs(EndY(other) - point.Y) < 1e-3);
                    var laneHeight = Math.Abs(lane.X - point.X) < 1e-3 && Math.Abs(lane.Y - point.Y) < 1e-3 ? lane.Height : EndHeight(lane);
                    Assert.AreEqual(laneHeight, record.HeightAt(along), 1e-4, key + " at the arm's start");
                    ends++;
                }
            }
            Assert.Greater(ends, 1);
            AssertTurnsFollowTheCrossing(piece);
            AssertSoundMeshes(model, side + " radius " + radius);
            // The ramp reaches past the corners, so the arm starts later than they end.
            Assert.Greater(arm.Start, layout.Corners.Max(corner => corner.ArmDistance) + 0.1);
        }

        /// <summary>
        /// A crossing behind a parking verge in a bend, the mouth on the outside and on the inside: the mouth's carriageway is cut where the
        /// layers run across it along the curve, as those layers' own edges do, so no lens of the mouth is left without a surface on one
        /// side of a layer and none lies twice on the other.
        /// </summary>
        [TestCase(150.0)]
        [TestCase(-150.0)]
        public void TheMouthMeetsTheLayersAcrossItAlongTheBend(double mainRadius)
        {
            var model = Driveway(OmsiRoadPieceSide.Right, mainRadius: mainRadius).Model;
            var layout = model.Layout;
            var frame = layout.Frame;
            Assert.IsNotNull(layout.Crossing, "the sidewalk behind the verge is a crossing");
            AssertSoundMeshes(model, "radius " + mainRadius);
            // The flat triangles of everything built, sorted into cells of a metre in plan.
            var cells = new Dictionary<long, List<double[]>>();
            long Cell(int i, int j) => (long)i * 100000L + j;
            foreach (var mesh in model.Meshes)
            {
                var p = mesh.Positions;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    int a = mesh.Triangles[index] * 3, b = mesh.Triangles[index + 1] * 3, c = mesh.Triangles[index + 2] * 3;
                    var triangle = new[] { p[a], p[a + 2], p[b], p[b + 2], p[c], p[c + 2] };
                    if (Math.Abs((triangle[2] - triangle[0]) * (triangle[5] - triangle[1]) - (triangle[3] - triangle[1]) * (triangle[4] - triangle[0])) < 1e-9)
                        continue;
                    var minX = (int)Math.Floor(Math.Min(triangle[0], Math.Min(triangle[2], triangle[4])));
                    var maxX = (int)Math.Floor(Math.Max(triangle[0], Math.Max(triangle[2], triangle[4])));
                    var minY = (int)Math.Floor(Math.Min(triangle[1], Math.Min(triangle[3], triangle[5])));
                    var maxY = (int)Math.Floor(Math.Max(triangle[1], Math.Max(triangle[3], triangle[5])));
                    for (var i = minX; i <= maxX; i++)
                        for (var j = minY; j <= maxY; j++)
                        {
                            if (!cells.TryGetValue(Cell(i, j), out var list))
                                cells[Cell(i, j)] = list = new List<double[]>();
                            list.Add(triangle);
                        }
                }
            }
            // How far inside each triangle around a point the point lies (negative: outside), the deepest first.
            List<double> Depths(double x, double y)
            {
                var depths = new List<double>();
                if (!cells.TryGetValue(Cell((int)Math.Floor(x), (int)Math.Floor(y)), out var list))
                    return depths;
                foreach (var triangle in list)
                {
                    var depth = double.MaxValue;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        double ax = triangle[corner * 2], ay = triangle[corner * 2 + 1];
                        double bx = triangle[(corner + 1) % 3 * 2], by = triangle[(corner + 1) % 3 * 2 + 1];
                        double cx = triangle[(corner + 2) % 3 * 2], cy = triangle[(corner + 2) % 3 * 2 + 1];
                        var length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                        var sideOfPoint = ((bx - ax) * (y - ay) - (by - ay) * (x - ax)) / length;
                        var sideOfCorner = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                        depth = Math.Min(depth, sideOfCorner > 0.0 ? sideOfPoint : -sideOfPoint);
                    }
                    depths.Add(depth);
                }
                depths.Sort((one, other) => other.CompareTo(one));
                return depths;
            }
            // The mouth's outline in plan: rastered points lie inside it, more than 3 cm from its edge.
            var outline = layout.MouthSurface.Points;
            bool InsideOutline(double x, double y)
            {
                var inside = false;
                for (int index = 0, previous = outline.Count - 1; index < outline.Count; previous = index++)
                {
                    OmsiPiecePoint a = outline[index], b = outline[previous];
                    double dx = b.X - a.X, dy = b.Y - a.Y, square = dx * dx + dy * dy;
                    var share = square < 1e-12 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((x - a.X) * dx + (y - a.Y) * dy) / square));
                    if (Math.Pow(a.X + dx * share - x, 2) + Math.Pow(a.Y + dy * share - y, 2) < 0.03 * 0.03)
                        return false;
                    if (a.Y > y != b.Y > y && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
                return inside;
            }
            var lowS = outline.Min(point => point.S);
            var highS = outline.Max(point => point.S);
            // Around every line where a layer across the mouth begins or ends: there the mouth is cut.
            var cuts = new SortedSet<double>();
            foreach (var shape in layout.Shapes.Where(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth && !shape.IsLine))
            {
                cuts.Add(shape.Points.Min(point => point.T));
                cuts.Add(shape.Points.Max(point => point.T));
            }
            Assert.IsNotEmpty(cuts);
            int rastered = 0, holes = 0, twice = 0;
            var widestHole = 0.0;
            foreach (var cut in cuts)
                for (var s = lowS; s <= highS; s += 0.1)
                    for (var t = cut - 0.3; t <= cut + 0.3; t += 0.01)
                    {
                        frame.ToLocal(s, t, out var x, out var y);
                        if (!InsideOutline(x, y))
                            continue;
                        rastered++;
                        var depths = Depths(x, y);
                        // Nothing within 5 mm: a hole, as wide as the way across to the nearest surface.
                        if (depths.Count == 0 || depths[0] < -0.005)
                        {
                            holes++;
                            var reach = 0.005;
                            while (reach < 1.0 && !new[] { -1.0, 1.0 }.Any(sign =>
                                   {
                                       frame.ToLocal(s, t + sign * reach, out var nearX, out var nearY);
                                       var near = Depths(nearX, nearY);
                                       return near.Count > 0 && near[0] >= 0.0;
                                   }))
                                reach += 0.005;
                            widestHole = Math.Max(widestHole, reach);
                        }
                        // Two surfaces, each more than 5 mm around the point: they overlap.
                        if (depths.Count > 1 && depths[1] > 0.005)
                            twice++;
                    }
            Assert.Greater(rastered, 1000);
            Assert.AreEqual(0, holes, holes + " of " + rastered + " points have no surface within 5 mm, up to " + widestHole.ToString("0.000") +
                                      " m from the nearest, " + twice + " under two surfaces; radius " + mainRadius);
            Assert.AreEqual(0, twice, twice + " of " + rastered + " points lie under two surfaces; radius " + mainRadius);
        }

        private static OmsiSplineRecord Record(OmsiJunctionPath path)
        {
            return new OmsiSplineRecord
            {
                LocalX = path.X, LocalY = path.Y, HeadingDegrees = path.HeadingDegrees, RadiusMeters = path.RadiusMeters, LengthMeters = path.LengthMeters,
                Height = path.Height, GradientStartPercent = path.GradientStart * 100.0, GradientEndPercent = path.GradientEnd * 100.0
            };
        }

        private static double EndX(OmsiJunctionPath path)
        {
            OmsiMapGeometry.GetLocalFrameAt(Record(path), path.LengthMeters, out var point, out _);
            return point.X;
        }

        private static double EndY(OmsiJunctionPath path)
        {
            OmsiMapGeometry.GetLocalFrameAt(Record(path), path.LengthMeters, out var point, out _);
            return point.Y;
        }

        private static double EndHeight(OmsiJunctionPath path) => Record(path).HeightAt(path.LengthMeters);

        /// <summary>
        /// A sidewalk sloping 2 % up away from the kerb (falling towards the road) or down away from it, its kerb's top at its inner edge, on a
        /// spline as drawn and mirrored: the mouth beyond starts at its outer edge's height, not its mean, and the lowered kerb's top and the
        /// sidewalk's inner edge lie 3 cm above the carriageway between the corners whatever the slope, also where the inner edge does not lie
        /// at the layer's nominal height (0.25 m, the road type's).
        /// </summary>
        [TestCase(OmsiRoadPieceSide.Right, 0.25, 0.29, false)]
        [TestCase(OmsiRoadPieceSide.Left, 0.25, 0.29, false)]
        [TestCase(OmsiRoadPieceSide.Right, 0.21, 0.29, false)]
        [TestCase(OmsiRoadPieceSide.Left, 0.21, 0.29, false)]
        [TestCase(OmsiRoadPieceSide.Right, 0.21, 0.29, true)]
        [TestCase(OmsiRoadPieceSide.Left, 0.21, 0.29, true)]
        [TestCase(OmsiRoadPieceSide.Right, 0.29, 0.25, false)]
        [TestCase(OmsiRoadPieceSide.Left, 0.29, 0.21, true)]
        public void ASlopedSidewalkAcrossTheMouthMeetsTheMouthBeyondItWithoutAStep(OmsiRoadPieceSide side, double innerHeight, double outerHeight, bool mirrored)
        {
            // The verge street's sidewalks run from 0.250 at the kerb's top (4.765 m out) to their outer edge at 6.750 m; a mirrored spline shows
            // the profile's left side on its right.
            const double width = 1.985;
            var sign = (side == OmsiRoadPieceSide.Right) != mirrored ? string.Empty : "-";
            string Height(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
            var main = VergeStreetWith("[profilepnt]\r\n" + sign + "6.750\r\n0.250", "[profilepnt]\r\n" + sign + "6.750\r\n" + Height(outerHeight),
                "[profilepnt]\r\n" + sign + "4.765\r\n0.250", "[profilepnt]\r\n" + sign + "4.765\r\n" + Height(innerHeight));
            var piece = Driveway(side, main: main, mirrored: mirrored);
            var what = side + ", " + Height(innerHeight) + " to " + Height(outerHeight) + (mirrored ? ", mirrored" : string.Empty);
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing, what + ": " + string.Join("\n", piece.Model.Warnings));
            // A sidewalk whose outer edge lies below the mouth's base level has nothing to ramp down from.
            var outerRise = Math.Max(0.0, outerHeight - layout.BaseHeight);
            Assert.AreEqual(outerRise, crossing.OuterRise, 1e-6, what);
            Assert.AreEqual(outerRise / OmsiRoadPieceLayout.RampGradient, crossing.OuterRampWidth, 1e-6, what);
            // Across the lowered stretch every vertex on the sidewalk's outer edge, the sidewalk's and the mouth's, lies at the edge's height;
            // every vertex on the kerb's line lies on the carriageway (the face's foot, the mouth in front) or 3 cm above it (the face's top
            // and the sidewalk's inner edge).
            var textures = new HashSet<string>();
            var lowered = 0;
            foreach (var mesh in piece.Model.Meshes)
                for (var index = 0; index < mesh.Positions.Count / 3; index++)
                {
                    double x = mesh.Positions[index * 3], h = mesh.Positions[index * 3 + 1], y = mesh.Positions[index * 3 + 2];
                    frame.ToCurve(x, y, out var s, out var t);
                    if (s < crossing.LoweredFrom + 1e-4 || s > crossing.LoweredTo - 1e-4)
                        continue;
                    if (Math.Abs(t - crossing.OuterT) < 1e-4 && outerRise > 0.0)
                    {
                        Assert.AreEqual(frame.SurfaceHeight(s, t) + outerHeight, h, 1e-4, what + ": " + mesh.Texture + " at s " + s.ToString("0.00"));
                        textures.Add(mesh.Texture);
                    }
                    else if (Math.Abs(t - crossing.InnerT) < 1e-4)
                    {
                        var road = frame.SurfaceHeight(s, t) + layout.MainRoadHeight;
                        if (Math.Abs(h - road) < 1e-4)
                            continue;
                        Assert.AreEqual(road + OmsiRoadPieceCrossing.LoweredRise, h, 1e-4, what + ": " + mesh.Texture + " on the kerb's line at s " + s.ToString("0.00"));
                        lowered++;
                    }
                }
            if (outerRise > 0.0)
                Assert.AreEqual(2, textures.Count, what + ": both the sidewalk and the mouth have their edge there: " + string.Join(", ", textures));
            Assert.Greater(lowered, 4, what + ": the kerb's top and the sidewalk's inner edge lie on the kerb's line");
            var faces = VerticalFaces(piece.Model).Where(face => Math.Abs(face.T - crossing.InnerT) < 1e-3 && face.S > crossing.LoweredFrom + 1e-3 &&
                                                                 face.S < crossing.LoweredTo - 1e-3).ToList();
            Assert.IsNotEmpty(faces, what);
            foreach (var face in faces)
                Assert.AreEqual(OmsiRoadPieceCrossing.LoweredRise, face.Height, 1e-4, what + ": the lowered kerb's face at s " + face.S.ToString("0.00"));
            // The surface the turns follow: 3 cm above the carriageway at the kerb, up in a straight line to the sidewalk's slope where the
            // ramp ends, on its slope beyond and at the outer edge's height just beyond that.
            var sigma = crossing.Sigma;
            var middle = (crossing.LoweredFrom + crossing.LoweredTo) * 0.5;
            var innerU = sigma * crossing.InnerT;
            double Profile(double u) => innerHeight + (outerHeight - innerHeight) * (u - innerU) / width;
            var rampEnd = innerU + crossing.RampWidth;
            foreach (var u in new[] { innerU + 1e-5, innerU + crossing.RampWidth * 0.5, rampEnd, rampEnd + 0.2, sigma * crossing.OuterT - 0.5,
                         sigma * crossing.OuterT - 1e-5, sigma * crossing.OuterT + 1e-5 })
            {
                frame.ToLocal(middle, sigma * u, out var x, out var y);
                double expected;
                if (u > sigma * crossing.OuterT)
                {
                    if (outerRise <= 0.0)
                        continue;
                    expected = outerHeight;
                }
                else if (u >= rampEnd)
                    expected = Profile(u);
                else
                {
                    var low = layout.MainRoadHeight + OmsiRoadPieceCrossing.LoweredRise;
                    expected = low + (Profile(rampEnd) - low) * (u - innerU) / crossing.RampWidth;
                }
                Assert.AreEqual(frame.SurfaceHeight(middle, sigma * u) + expected, layout.SurfaceAt(x, y), 2e-3, what + ", u " + u.ToString("0.000"));
            }
            AssertTurnsFollowTheCrossing(piece);
            AssertSoundMeshes(piece.Model, what);
        }

        /// <summary>
        /// On the inside of a tight bend a wide verge puts the sidewalk's kerb line so far out that it meets the downstream corner only past
        /// the piece's end: there is no crossing then, one warning says so, and the kerb does not run across the mouth lowered.
        /// </summary>
        [Test]
        public void ACrossingWhoseKerbMeetsACornerOutsideThePieceIsLeftOutWithOneWarning()
        {
            const string wideVerge = "walk 2 | drive 3.5 back | drive 3.5 | parking 3.5 | walk 2";
            var piece = Driveway(OmsiRoadPieceSide.Right, 45, 1.0, Sli(wideVerge), 40, start: 30, end: 80, mainRadius: 40);
            var model = piece.Model;
            var layout = model.Layout;
            Assert.IsNull(layout.Crossing, string.Join("\n", model.Warnings));
            var sidewalk = OmsiRoadPieceLayoutTests.Layers(wideVerge).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk);
            var kerb = OmsiRoadPieceLayoutTests.Layers(wideVerge).RightSide.Single(layer => layer.Kind == OmsiLayerKind.Kerb);
            var all = string.Join("\n", model.Warnings);
            // One warning for the sidewalk and its kerb together: neither the layer nor the kerb says again that it meets the corner outside the
            // piece. (The parking verge between them meets it outside the piece as well; that is its own layer and keeps its own warning.)
            var misses = model.Warnings.Where(warning => (warning.Contains("outside the piece") || warning.Contains("does not meet")) &&
                                                         (warning.StartsWith("Layer " + sidewalk.Index + " (") || warning.StartsWith("Layer " + kerb.Index + " ("))).ToList();
            Assert.AreEqual(1, misses.Count, all);
            StringAssert.Contains("meets the side road's downstream corner outside the piece: it is left out across the mouth, and its kerb is not lowered there " +
                                  "and is left out where it meets that corner outside the piece too", misses[0]);
            Assert.AreEqual(1, model.Warnings.Count(warning => warning.Contains("(parking) meets the side road outside the piece")), all);
            // The sidewalk is left out across the mouth, as the warning says.
            Assert.IsFalse(layout.Shapes.Any(shape => shape.LayerIndex == sidewalk.Index && shape.Part == OmsiRoadPieceShapePart.AcrossMouth));
            var kerbShapes = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == kerb.Index).ToList();
            Assert.IsNotEmpty(kerbShapes);
            Assert.IsFalse(kerbShapes.Any(shape => shape.Part == OmsiRoadPieceShapePart.AcrossMouth || shape.Lowered),
                "the kerb runs across the mouth: " + string.Join(", ", kerbShapes.Select(shape => shape.Part)));
            // ... and, meeting the downstream corner outside the piece too, it is left out after the mouth, as the warning says.
            Assert.IsFalse(kerbShapes.Any(shape => shape.Part == OmsiRoadPieceShapePart.AfterMouth),
                "the kerb is drawn after the mouth: " + string.Join(", ", kerbShapes.Select(shape => shape.Part)));
            AssertSoundMeshes(model, "outside the piece");
        }

        /// <summary>
        /// A parking verge 3 cm above the carriageway: outside the corners the kerb's face runs down to the verge and ends where its top
        /// reaches it, between them down to the mouth at the carriageway's level; no triangle without area anywhere.
        /// </summary>
        [Test]
        public void AKerbBehindARaisedVergeLeavesNoEmptyFaces()
        {
            var main = VergeStreetWith(
                "[profilepnt]\r\n2.250\r\n0.100\r\n0.005", "[profilepnt]\r\n2.250\r\n0.130\r\n0.005",
                "[profilepnt]\r\n4.750\r\n0.100\r\n0.418", "[profilepnt]\r\n4.750\r\n0.130\r\n0.418",
                "[profilepnt]\r\n4.750\r\n0.100\r\n0.995", "[profilepnt]\r\n4.750\r\n0.130\r\n0.995");
            var piece = Driveway(OmsiRoadPieceSide.Right, main: main);
            var layout = piece.Model.Layout;
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing, string.Join("\n", piece.Model.Warnings));
            AssertSoundMeshes(piece.Model, "raised verge");
            var kerbFaces = VerticalFaces(piece.Model).Where(face => Math.Abs(face.T - crossing.InnerT) < 0.02).ToList();
            Assert.IsNotEmpty(kerbFaces);
            foreach (var face in kerbFaces.Where(face => face.S > crossing.LoweredFrom + 1e-3 && face.S < crossing.LoweredTo - 1e-3))
                Assert.AreEqual(OmsiRoadPieceCrossing.LoweredRise, face.Height, 1e-3, "down to the mouth at s " + face.S.ToString("0.00"));
            foreach (var face in kerbFaces.Where(face => face.S < crossing.TransitionFrom - 1e-3 || face.S > crossing.TransitionTo + 1e-3))
                Assert.AreEqual(0.12, face.Height, 1e-3, "down to the verge at s " + face.S.ToString("0.00"));
        }

        /// <summary>
        /// At an acute mouth the sidewalk's inner edge lies on the kerb's top all through the transitions: both bend where the lowering
        /// does, so no gap opens between them.
        /// </summary>
        [TestCase(OmsiRoadPieceSide.Right, 30.0)]
        [TestCase(OmsiRoadPieceSide.Left, 150.0)]
        [TestCase(OmsiRoadPieceSide.Right, 150.0)]
        [TestCase(OmsiRoadPieceSide.Left, 30.0)]
        public void AnAcuteMouthKeepsTheSidewalkOnItsKerbThroughTheTransitions(OmsiRoadPieceSide side, double angle)
        {
            var piece = Driveway(side, angle, station: 80, end: 180);
            var layout = piece.Model.Layout;
            var frame = layout.Frame;
            var crossing = layout.Crossing;
            Assert.IsNotNull(crossing, string.Join("\n", piece.Model.Warnings));
            var sigma = crossing.Sigma;
            // On the kerb's line: the sidewalk's edges (their triangles lie beyond the line) and the kerb face's top (the highest vertex of the
            // upright triangles at each point, joined in order along the line).
            var sidewalk = new List<double[]>();
            var tops = new SortedDictionary<double, double>();
            foreach (var mesh in piece.Model.Meshes)
            {
                var p = mesh.Positions;
                for (var index = 0; index < mesh.Triangles.Count; index += 3)
                {
                    var upright = false;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        int a = mesh.Triangles[index + corner], b = mesh.Triangles[index + (corner + 1) % 3];
                        upright |= Math.Abs(p[a * 3] - p[b * 3]) < 1e-9 && Math.Abs(p[a * 3 + 2] - p[b * 3 + 2]) < 1e-9;
                    }
                    for (var corner = 0; corner < 3; corner++)
                    {
                        int a = mesh.Triangles[index + corner], b = mesh.Triangles[index + (corner + 1) % 3], c = mesh.Triangles[index + (corner + 2) % 3];
                        frame.ToCurve(p[a * 3], p[a * 3 + 2], out var sa, out var ta);
                        if (upright && Math.Abs(ta - crossing.InnerT) < 1e-4)
                        {
                            var key = Math.Round(sa, 5);
                            tops[key] = tops.TryGetValue(key, out var known) ? Math.Max(known, p[a * 3 + 1]) : p[a * 3 + 1];
                        }
                        frame.ToCurve(p[b * 3], p[b * 3 + 2], out var sb, out var tb);
                        frame.ToCurve(p[c * 3], p[c * 3 + 2], out _, out var tc);
                        if (upright || Math.Abs(ta - crossing.InnerT) > 1e-4 || Math.Abs(tb - crossing.InnerT) > 1e-4 || Math.Abs(sa - sb) < 1e-4)
                            continue;
                        if (sigma * (tc - crossing.InnerT) > 1e-4)
                            sidewalk.Add(new[] { Math.Min(sa, sb), sa < sb ? p[a * 3 + 1] : p[b * 3 + 1], Math.Max(sa, sb), sa < sb ? p[b * 3 + 1] : p[a * 3 + 1] });
                    }
                }
            }
            var kerbTop = new List<double[]>();
            var line = tops.ToList();
            for (var index = 1; index < line.Count; index++)
                kerbTop.Add(new[] { line[index - 1].Key, line[index - 1].Value, line[index].Key, line[index].Value });
            Assert.IsNotEmpty(sidewalk);
            Assert.IsNotEmpty(kerbTop);
            IEnumerable<double> At(List<double[]> edges, double s)
            {
                foreach (var edge in edges)
                    if (s >= edge[0] - 1e-9 && s <= edge[2] + 1e-9)
                        yield return edge[1] + (edge[3] - edge[1]) * (s - edge[0]) / (edge[2] - edge[0]);
            }
            // Within the transitions and the lowered stretch (outside them the spline draws the kerb), every edge of the sidewalk there; both
            // lie exactly as low as the crossing says (the main road is straight with an even gradient, so the surface is linear in s).
            var compared = 0;
            for (var s = crossing.TransitionFrom + 0.01; s < crossing.TransitionTo - 0.01; s += 0.05)
            {
                var expected = frame.SurfaceHeight(s, crossing.InnerT) + 0.25 + crossing.Drop(s, crossing.InnerT);
                var top = At(kerbTop, s).ToList();
                Assert.AreEqual(1, top.Count, "one kerb top at s " + s.ToString("0.00"));
                Assert.AreEqual(expected, top[0], 1e-4, "the kerb's top at s " + s.ToString("0.00"));
                foreach (var walk in At(sidewalk, s))
                {
                    Assert.AreEqual(top[0], walk, 1e-4, "a gap between kerb and sidewalk at s " + s.ToString("0.00"));
                    compared++;
                }
            }
            Assert.Greater(compared, 20);
            AssertSoundMeshes(piece.Model, side + " " + angle);
        }

        /// <summary>
        /// A sharp corner (0.5 m) right at the piece's start leaves less than a transition's length before the kerb meets it: the kerb rises
        /// over what is left, with a warning; a mouth a little further in needs none.
        /// </summary>
        [TestCase(3.75, true)]
        [TestCase(5.0, false)]
        public void ATransitionCutByThePiecesStartIsWarnedOf(double station, bool cut)
        {
            var piece = Driveway(OmsiRoadPieceSide.Right, radius: 0.5, station: station);
            var crossing = piece.Model.Layout.Crossing;
            Assert.IsNotNull(crossing);
            var warnings = piece.Model.Warnings.Where(warning => warning.Contains("transition")).ToList();
            Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.TransitionTo - crossing.LoweredTo, 1e-6);
            if (!cut)
            {
                Assert.AreEqual(OmsiRoadPieceCrossing.TransitionLength, crossing.LoweredFrom - crossing.TransitionFrom, 1e-6);
                Assert.IsEmpty(warnings, string.Join("\n", piece.Model.Warnings));
                return;
            }
            Assert.Less(crossing.LoweredFrom, OmsiRoadPieceCrossing.TransitionLength);
            Assert.AreEqual(0.0, crossing.TransitionFrom, 1e-9);
            Assert.AreEqual(1, warnings.Count, string.Join("\n", piece.Model.Warnings));
            StringAssert.Contains("before the mouth", warnings[0]);
            StringAssert.Contains("piece's start", warnings[0]);
            StringAssert.Contains(OmsiNumberFormat.Format(Math.Round(crossing.LoweredFrom, 2)) + " m", warnings[0]);
            // The kerb's face still runs from the piece's start, full height there, down to the lowered stretch.
            var kerbFaces = VerticalFaces(piece.Model).Where(face => Math.Abs(face.T - crossing.InnerT) < 1e-3).OrderBy(face => face.S).ToList();
            Assert.AreEqual(0.0, kerbFaces.First().S, 1e-3);
            Assert.AreEqual(0.15, kerbFaces.First().Height, 1e-3);
            AssertSoundMeshes(piece.Model, "cut transition");
        }

        /// <summary>
        /// Without a sidewalk across the mouth there is no crossing, and mouth, kerb and paths lie as they did before crossings (M1.9):
        /// the mouth at its base level blending into the side road, the kerb at its own height, turns in two arcs at the arm's heights.
        /// </summary>
        [TestCase(OmsiRoadPieceSide.Right)]
        [TestCase(OmsiRoadPieceSide.Left)]
        public void WithoutASidewalkAcrossTheMouthNothingChanges(OmsiRoadPieceSide side)
        {
            var piece = Driveway(side, across: false);
            var model = piece.Model;
            var layout = model.Layout;
            var frame = layout.Frame;
            Assert.IsNull(layout.Crossing);
            Assert.AreEqual(layout.MainRoadHeight, layout.BaseHeight, 1e-9);
            Assert.AreEqual(layout.Corners.Max(corner => corner.ArmDistance), layout.Arm.Start, 1e-9, "the arm starts where the corners end");
            foreach (var point in layout.MouthSurface.Points)
            {
                Assert.AreEqual(layout.HeightAt(point.X, point.Y, layout.BaseHeight, layout.SideRoadHeight), point.H, 1e-9);
                Assert.AreEqual(point.H, layout.SurfaceAt(point.X, point.Y), 1e-9);
            }
            var main = OmsiRoadPieceLayoutTests.Layers(VergeStreet);
            var kerb = (side == OmsiRoadPieceSide.Right ? main.RightSide : main.LeftSide).Single(layer => layer.Kind == OmsiLayerKind.Kerb);
            var kerbShapes = layout.Shapes.Where(shape => shape.Role == OmsiRoadPieceShapeRole.MainLayer && shape.LayerIndex == kerb.Index &&
                                                          shape.Part != OmsiRoadPieceShapePart.RoundCorner).ToList();
            Assert.IsNotEmpty(kerbShapes);
            foreach (var point in kerbShapes.SelectMany(shape => shape.Points))
                Assert.AreEqual(frame.SurfaceHeight(point.S, point.T) + kerb.Height, point.H, 1e-9);
            var paths = model.Paths;
            var turns = paths.Keys.Where(key => key.Contains(">") && !key.StartsWith("f", StringComparison.Ordinal)).ToList();
            Assert.IsNotEmpty(turns);
            Assert.IsFalse(paths.Keys.Any(key => key.Contains(".c")), string.Join(" ", paths.Keys));
            foreach (var key in turns)
                Assert.IsTrue(key.EndsWith(".0", StringComparison.Ordinal) || key.EndsWith(".1", StringComparison.Ordinal), key);
            var arm = layout.Arm;
            foreach (var key in turns)
            {
                var path = paths[key];
                var record = Record(path);
                foreach (var along in new[] { 0.0, path.LengthMeters })
                {
                    OmsiMapGeometry.GetLocalFrameAt(record, along, out var point, out _);
                    frame.ToCurve(point.X, point.Y, out var s, out var t);
                    var onArm = Math.Abs(point.X * arm.DirectionX + point.Y * arm.DirectionY - arm.Start) < 1e-3;
                    var mainLane = piece.MainProfile.Lanes.Where(lane => lane.Kind == 0).OrderBy(lane => Math.Abs(lane.X - t)).First();
                    var sideLane = piece.SideProfile.Lanes.Where(lane => lane.Kind == 0).First();
                    var expected = onArm
                        ? layout.HeightAt(point.X, point.Y, layout.BaseHeight + sideLane.Height - layout.SideRoadHeight, sideLane.Height)
                        : frame.SurfaceHeight(s, t) + mainLane.Height;
                    Assert.AreEqual(expected, record.HeightAt(along), 1e-4, key + (onArm ? " on the arm" : " on the main road"));
                }
            }
            AssertSoundMeshes(model, side.ToString());
        }
    }
}
