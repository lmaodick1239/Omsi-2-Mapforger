using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// Road pieces (ADR 106, M1 steps 4–5) at their edges: same-named textures from different folders, absurd sizes, scale-by-length
    /// textures, one profile for both roads, layers with crossfall, mirrored splines and a large profile.
    /// </summary>
    public sealed partial class OmsiRoadPieceGeneratorTests
    {
        private const string OtherSidePath = @"Splines\Other\Side.sli";

        /// <summary>Six lanes with a median, cycle paths and sidewalks, as on Spandau's main roads.</summary>
        private const string SixLanes = "walk 3 | bike 2 | shoulder 1 | drive 3.5 back | drive 3.5 back | drive 3.5 back | median 3 | drive 3.5 | drive 3.5 | " +
                                        "drive 3.5 | shoulder 1 | bike 2 | walk 3";

        private const string FourLanes = "walk 2.5 | drive 3.25 back | drive 3.25 back | median 2 | drive 3.25 | drive 3.25 | walk 2.5";

        private static string SliText(string description)
        {
            return OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli;
        }

        private static byte[] Encoded(string text)
        {
            return OmsiTextFile.Encode(text, OmsiTextEncoding.Windows1252);
        }

        private static string Replaced(string text, string from, string to)
        {
            Assert.IsTrue(text.Contains(from), "the profile holds no \"" + from + "\"");
            return text.Replace(from, to);
        }

        private static Case MakeRaw(byte[] main, byte[] side, OmsiRoadPieceDefinition definition, OmsiSplineRecord spline, OmsiSplineRecord sideSpline = null)
        {
            var model = OmsiRoadPieceGenerator.Build(definition, main, side, spline, sideSpline, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return new Case { Definition = definition, MainBytes = main, SideBytes = side, Spline = spline, SideSpline = sideSpline, Model = model };
        }

        // ---- Textures of the same name ----

        private static OmsiRoadPieceModel TwoFolderPiece()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(0, 160, 60, OmsiRoadPieceSide.Right, 35);
            definition.Mouths[0].ProfilePath = OtherSidePath;
            var mainSli = Sli(OmsiRoadPieceLayoutTests.Street);
            var sideSli = Sli(OmsiRoadPieceLayoutTests.WideSide);
            var mainProfile = OmsiSplineProfile.Parse(mainSli, MainPath);
            var sideProfile = OmsiSplineProfile.Parse(sideSli, OtherSidePath);
            var mainLayers = OmsiCrossSectionLayers.Classify(mainProfile, OmsiRoadTypeStore.Read(mainSli), false, definition.MainKinds);
            var sideLayers = OmsiCrossSectionLayers.Classify(sideProfile, OmsiRoadTypeStore.Read(sideSli), false, definition.SideKinds);
            var model = OmsiRoadPieceGenerator.Build(definition, mainProfile, mainLayers, sideProfile, sideLayers, Chained(OmsiRoadPieceLayoutTests.Spline(200), 12.75),
                null, "Test piece");
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            return model;
        }

        [Test]
        public void TexturesOfTheSameNameFromDifferentFoldersGetTheirOwnNames()
        {
            var model = TwoFolderPiece();
            var generated = model.Generated;
            const string mainAsphalt = @"Splines\Test\texture\str_asphdrk.bmp";
            const string sideAsphalt = @"Splines\Other\texture\str_asphdrk.bmp";
            Assert.Contains(mainAsphalt, generated.Textures);
            Assert.Contains(sideAsphalt, generated.Textures);
            Assert.IsFalse(generated.TextureNames.ContainsKey(mainAsphalt), "the first keeps its name");
            Assert.AreEqual("str_asphdrk_2.bmp", generated.TextureNames[sideAsphalt]);
            // Every texture has a name of its own, stems included (its .dds shares the stem).
            var names = generated.Textures.Select(path => generated.TextureNames.TryGetValue(path, out var own) ? own : Path.GetFileName(path)).ToList();
            Assert.AreEqual(names.Count, names.Select(name => Path.GetFileNameWithoutExtension(name).ToLowerInvariant()).Distinct().Count(), string.Join(", ", names));
            // The model's materials name the files as they are copied.
            foreach (var mesh in model.Meshes)
                Assert.Contains(mesh.Texture, names);
            Assert.IsTrue(model.Meshes.Any(mesh => mesh.Texture == "str_asphdrk_2.bmp"));
            Assert.IsTrue(model.Meshes.Any(mesh => mesh.Texture == "str_asphdrk.bmp"));
            StringAssert.Contains("\"str_asphdrk_2.bmp\"", generated.Model);
        }

        [Test]
        public void TheStoreCopiesSameNamedTexturesAndTheirCompanionsUnderTheirOwnNames()
        {
            var generated = TwoFolderPiece().Generated;
            var root = Path.Combine(Path.GetTempPath(), "MapWorksPieceTextures_" + Guid.NewGuid().ToString("N"));
            try
            {
                void Put(string relative, string content)
                {
                    var path = Path.Combine(root, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, content);
                }
                Put(@"Splines\Test\texture\str_asphdrk.bmp", "main bmp");
                Put(@"Splines\Test\texture\str_asphdrk.bmp.cfg", "main cfg");
                Put(@"Splines\Other\texture\str_asphdrk.bmp", "side bmp");
                Put(@"Splines\Other\texture\str_asphdrk.dds", "side dds");
                Put(@"Splines\Other\texture\str_asphdrk.bmp.cfg", "side cfg");
                Put(@"Splines\Other\texture\str_asphdrk.bmp.surf", "side surf");
                var written = OmsiGeneratedObjectStore.Write(root, "Project", "Piece", generated);
                var textures = Path.Combine(root, Path.GetDirectoryName(written), "texture");
                string Content(string name) => File.ReadAllText(Path.Combine(textures, name));
                Assert.AreEqual("main bmp", Content("str_asphdrk.bmp"));
                Assert.AreEqual("main cfg", Content("str_asphdrk.bmp.cfg"));
                Assert.AreEqual("side bmp", Content("str_asphdrk_2.bmp"));
                Assert.AreEqual("side dds", Content("str_asphdrk_2.dds"));
                Assert.AreEqual("side cfg", Content("str_asphdrk_2.bmp.cfg"));
                Assert.AreEqual("side surf", Content("str_asphdrk_2.bmp.surf"));
                Assert.IsFalse(File.Exists(Path.Combine(textures, "str_asphdrk.dds")), "the side's .dds must not take the main texture's name");
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        // ---- Absurd input ----

        [Test]
        public void InfiniteAndAbsurdSizesAreRefusedWithSentencesAndNeverThrow()
        {
            var cases = new List<KeyValuePair<string, Action<OmsiRoadPieceDefinition>>>
            {
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("must not be negative", d => d.Mouths[0].Upstream.Radius = double.NaN),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("is more than 500 m", d => d.Mouths[0].Upstream.Radius = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("is more than 500 m", d => d.Mouths[0].Downstream.Radius = 1e7),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("is longer than the piece of 80 m", d => d.Mouths[0].Upstream.Flare = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("is longer than the piece of 80 m", d => d.Mouths[0].Downstream.Flare = 80.5),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("at most 500 m", d => d.Mouths[0].ArmLength = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("at most 500 m", d => d.Mouths[0].ArmLength = 1e9),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("at most 500 m", d => d.Mouths[0].ArmLength = double.NaN),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("is more than 500 m", d => d.Mouths[0].UpstreamLayers.Overrides.Setbacks[3] = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("both must be finite numbers", d => d.EndStation = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("both must be finite numbers", d => d.StartStation = double.NegativeInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("more than 500 m", d => d.EndStation = 1e6),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("not inside the piece", d => d.Mouths[0].Station = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("lies outside", d => d.Mouths[0].AngleDegrees = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("must be 0 m (straight)", d => d.Radius = double.NaN),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("must be 0 m (straight)", d => d.Radius = 1e-9),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("must be finite numbers", d => d.StartHeight = double.PositiveInfinity),
                new KeyValuePair<string, Action<OmsiRoadPieceDefinition>>("must be finite numbers", d => d.ChainOffset = double.NaN)
            };
            foreach (var pair in cases)
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
                pair.Value(definition);
                var errors = definition.Validate();
                Assert.IsTrue(errors.Any(error => error.Contains(pair.Key)), pair.Key + ": " + string.Join(" | ", errors));
                var layout = OmsiRoadPieceLayout.Build(definition, OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.A1Main),
                    OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.NarrowSide), OmsiRoadPieceLayoutTests.Spline(100));
                Assert.IsFalse(layout.IsBuilt, pair.Key);
                var model = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.A1Main), Sli(OmsiRoadPieceLayoutTests.NarrowSide),
                    OmsiRoadPieceLayoutTests.Spline(100));
                Assert.IsFalse(model.IsBuilt, pair.Key);
                Assert.IsNull(model.Generated);
            }
        }

        [Test]
        public void ASplineOfInfiniteLengthIsRefusedNotThrown()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            foreach (var spline in new[] { OmsiRoadPieceLayoutTests.Spline(double.PositiveInfinity), OmsiRoadPieceLayoutTests.Spline(double.NaN),
                         OmsiRoadPieceLayoutTests.Spline(100, double.NaN) })
            {
                var layout = OmsiRoadPieceLayout.Build(definition, OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.A1Main),
                    OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.NarrowSide), spline);
                Assert.IsFalse(layout.IsBuilt);
                StringAssert.Contains("not a finite number", string.Join(" ", layout.Errors));
            }
        }

        [Test]
        public void TheLargestAllowedSizesFinishQuickly()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(0, 500, 250, OmsiRoadPieceSide.Right, 20);
            definition.Mouths[0].Upstream.Radius = 500;
            definition.Mouths[0].Upstream.Flare = 500;
            definition.Mouths[0].Downstream.Radius = 500;
            definition.Mouths[0].Downstream.Flare = 500;
            definition.Mouths[0].ArmLength = 500;
            Assert.IsEmpty(definition.Validate());
            var watch = Stopwatch.StartNew();
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(OmsiRoadPieceLayoutTests.A1Main), Sli(OmsiRoadPieceLayoutTests.NarrowSide),
                OmsiRoadPieceLayoutTests.Spline(500));
            watch.Stop();
            Console.WriteLine("Largest allowed piece: " + watch.ElapsedMilliseconds + " ms, built " + model.IsBuilt + ", " +
                              string.Join(" | ", model.Errors.Concat(model.Warnings)));
            Assert.Less(watch.Elapsed.TotalSeconds, 30.0);
        }

        [Test]
        public void StepCountsAreBounded()
        {
            Assert.AreEqual(0, OmsiRoadPieceLayout.StepCount(double.NaN));
            Assert.AreEqual(0, OmsiRoadPieceLayout.StepCount(-3));
            Assert.AreEqual(OmsiRoadPieceLayout.MaximumSteps, OmsiRoadPieceLayout.StepCount(double.PositiveInfinity));
            Assert.AreEqual(OmsiRoadPieceLayout.MaximumSteps, OmsiRoadPieceLayout.StepCount(1e30));
            Assert.AreEqual(3, OmsiRoadPieceLayout.StepCount(2.3));
        }

        // ---- Scale-by-length textures ----

        private static string ScaledByLength(string description)
        {
            return Replaced(SliText(description), "[texture]\r\nstr_asphdrk.bmp\r\n", "[texture]\r\nstr_asphdrk.bmp\r\n\r\n[scaletexbylength]\r\n");
        }

        [Test]
        public void AScaleByLengthTextureKeepsTheWholeSplinesScaleInSectionsAndAtTheSeams()
        {
            var main = Encoded(ScaledByLength(OmsiRoadPieceLayoutTests.Street));
            var profile = OmsiSplineProfile.Parse(main, MainPath);
            Assert.IsTrue(profile.Textures.Any(texture => texture.ScaleByLength));
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(120), 5);
            // A section continues the whole spline's v: where one section ends the next begins with the same v.
            var first = OmsiRoadPieceGenerator.Section(spline, 0, 20);
            var second = OmsiRoadPieceGenerator.Section(spline, 20, 80);
            AssertCovered(AtDistance(SplineVertices(first, profile), first, 20), AtDistance(SplineVertices(second, profile), second, 0), "section seam");
            var last = OmsiRoadPieceGenerator.Section(spline, 80, 120);
            AssertCovered(AtDistance(SplineVertices(spline, profile), spline, 120), AtDistance(SplineVertices(last, profile), last, 40), "section end");
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                AssertSeams(MakeRaw(main, Sli(OmsiRoadPieceLayoutTests.NarrowSide), OmsiRoadPieceLayoutTests.Piece(20, 80, 30, side, 70), spline));
        }

        [Test]
        public void TheArmLaysAScaleByLengthTextureOnUpToTheSideSpline()
        {
            var sideBytes = Encoded(ScaledByLength(OmsiRoadPieceLayoutTests.Street));
            var sideProfile = OmsiSplineProfile.Parse(sideBytes, SidePath);
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100), 3);
            var sideSpline = new OmsiSplineRecord { Height = 10, EndHeight = 10, LengthMeters = 60, ChainOffset = 0 };
            var first = MakeRaw(Sli(OmsiRoadPieceLayoutTests.A1Main), sideBytes, definition, spline, sideSpline);
            var arm = first.Model.Layout.Arm;
            sideSpline.LocalX = arm.PortTileX;
            sideSpline.LocalY = arm.PortTileY;
            sideSpline.HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
            var piece = MakeRaw(Sli(OmsiRoadPieceLayoutTests.A1Main), sideBytes, definition, spline, sideSpline);
            AssertCovered(AtDistance(SplineVertices(sideSpline, sideProfile), sideSpline, 0.0), AtDistance(ModelVertices(piece.Model), sideSpline, 0.0), "port");
            // At the arm's start the texture lies as far back as the arm is long, at the side spline's scale.
            var asphalt = sideProfile.Textures.FindIndex(texture => texture.ScaleByLength);
            var vPerMeter = sideProfile.Strips.First(strip => strip.TextureIndex == asphalt).Points[0].VPerMeter;
            var expected = (arm.Start - arm.Length) / sideSpline.LengthMeters * vPerMeter;
            var mesh = piece.Model.Meshes.Single(candidate => candidate.Texture == "str_asphdrk.bmp");
            var found = false;
            for (var index = 0; index < mesh.Positions.Count / 3; index++)
            {
                double x = mesh.Positions[index * 3], y = mesh.Positions[index * 3 + 2];
                if (Math.Abs(x * arm.DirectionX + y * arm.DirectionY - arm.Start) < 1e-6 && Math.Abs(mesh.Uvs[index * 2 + 1] - expected) < 1e-6)
                    found = true;
            }
            Assert.IsTrue(found, "no arm vertex at its start with v " + expected);
        }

        // ---- One profile for both roads ----

        [Test]
        public void OneProfileForBothRoadsBuildsAsTwoCopiesDo()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, OmsiRoadPieceSide.Right, 60);
            var probe = OmsiRoadPieceLayoutTests.Layers(OmsiRoadPieceLayoutTests.Street);
            definition.MainKinds.SetKind(probe.LeftSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk).Index, OmsiLayerKind.Verge);
            definition.SideKinds.SetKind(probe.RightSide.Single(layer => layer.Kind == OmsiLayerKind.Sidewalk).Index, OmsiLayerKind.Verge);
            var bytes = Sli(OmsiRoadPieceLayoutTests.Street);
            var roadType = OmsiRoadTypeStore.Read(bytes);
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100), 3);
            OmsiRoadPieceModel BuildWith(OmsiSplineProfile main, OmsiSplineProfile side)
            {
                var model = OmsiRoadPieceGenerator.Build(definition, main, OmsiCrossSectionLayers.Classify(main, roadType, false, definition.MainKinds), side,
                    OmsiCrossSectionLayers.Classify(side, roadType, false, definition.SideKinds), spline, null, "Test piece");
                Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
                return model;
            }
            var shared = OmsiSplineProfile.Parse(bytes, MainPath);
            var once = BuildWith(shared, shared);
            var twice = BuildWith(OmsiSplineProfile.Parse(bytes, MainPath), OmsiSplineProfile.Parse(bytes, MainPath));
            Assert.AreEqual(twice.Generated.Model, once.Generated.Model);
            Assert.AreEqual(twice.Generated.Sco, once.Generated.Sco);
        }

        // ---- Crossfall ----

        [Test]
        public void ACrownedCarriagewayAndSlopedSidewalksMeetTheSplineAtBothCuts()
        {
            var text = SliText(OmsiRoadPieceLayoutTests.Street);
            text = Replaced(text, "[profilepnt]\r\n0.000\r\n0.100", "[profilepnt]\r\n0.000\r\n0.180");
            text = Replaced(text, "[profilepnt]\r\n5.750\r\n0.250", "[profilepnt]\r\n5.750\r\n0.290");
            text = Replaced(text, "[profilepnt]\r\n-5.750\r\n0.250", "[profilepnt]\r\n-5.750\r\n0.290");
            var main = Encoded(text);
            var profile = OmsiSplineProfile.Parse(main, MainPath);
            Assert.IsTrue(profile.Strips.Any(strip => strip.Points.Any(point => Math.Abs(point.Height - 0.18) < 1e-9)), "the crown is in the profile");
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
                foreach (var spline in new[] { OmsiRoadPieceLayoutTests.Spline(100), OmsiRoadPieceLayoutTests.Spline(100, 150, 3, 5, 2.5, 1.5) })
                {
                    var piece = MakeRaw(main, Sli(OmsiRoadPieceLayoutTests.NarrowSide), OmsiRoadPieceLayoutTests.Piece(10, 90, 40, side, 60), Chained(spline, 2));
                    AssertSeams(piece);
                    AssertNoCracks(piece.Model, side.ToString());
                }
        }

        /// <summary>
        /// Where the spline-drawn part of a layer meets its laid-out part, both lie at one height: no two vertices of one texture share a
        /// plan point at heights a few centimetres apart (kerb faces stand a kerb's height apart and are left alone).
        /// </summary>
        private static void AssertNoCracks(OmsiRoadPieceModel model, string what)
        {
            foreach (var mesh in model.Meshes)
            {
                var byPoint = new Dictionary<string, List<double>>();
                for (var index = 0; index < mesh.Positions.Count / 3; index++)
                {
                    var key = Math.Round(mesh.Positions[index * 3], 4).ToString("R") + "|" + Math.Round(mesh.Positions[index * 3 + 2], 4).ToString("R");
                    if (!byPoint.TryGetValue(key, out var heights))
                        byPoint.Add(key, heights = new List<double>());
                    heights.Add(mesh.Positions[index * 3 + 1]);
                }
                foreach (var pair in byPoint)
                    foreach (var a in pair.Value)
                        foreach (var b in pair.Value)
                        {
                            var difference = Math.Abs(a - b);
                            Assert.IsFalse(difference > 1e-4 && difference < 0.05, what + ", " + mesh.Texture + ": a crack of " + difference.ToString("0.####") +
                                                                                   " m at " + pair.Key);
                        }
            }
        }

        // ---- Mirrored splines ----

        [Test]
        public void AMirroredMainSplineMeetsTheRestAtBothCuts()
        {
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
            {
                var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100, -200, 2, 1, 1.5, 0.5), 37.3);
                spline.IsMirrored = true;
                var piece = MakeRaw(Sli(OmsiRoadPieceLayoutTests.A1Main), Sli(OmsiRoadPieceLayoutTests.NarrowSide), OmsiRoadPieceLayoutTests.Piece(10, 90, 40, side, 60),
                    spline);
                piece.Main = OmsiRoadPieceLayoutTests.A1Main;
                AssertSeams(piece);
            }
        }

        [Test]
        public void AMirroredMouthMatchesAMirroredSideSplineAtThePort()
        {
            const string asymmetric = "walk 2 | drive 3.5 back | drive 3.5 | bike 1.5";
            var sideBytes = Sli(asymmetric);
            var sideProfile = OmsiSplineProfile.Parse(sideBytes, SidePath);
            foreach (var side in new[] { OmsiRoadPieceSide.Right, OmsiRoadPieceSide.Left })
            {
                var definition = OmsiRoadPieceLayoutTests.Piece(10, 90, 40, side, 60);
                definition.Mouths[0].Mirrored = true;
                var spline = Chained(OmsiRoadPieceLayoutTests.Spline(100, 0, 2, 2, 1, 1), 3);
                var sideSpline = new OmsiSplineRecord
                {
                    Height = 10.8, EndHeight = 12, GradientStartPercent = 4, GradientEndPercent = 2, CantStartPercent = -1.5, CantEndPercent = 0, LengthMeters = 60,
                    ChainOffset = 0, IsMirrored = true
                };
                var first = MakeRaw(Sli(OmsiRoadPieceLayoutTests.A1Main), sideBytes, definition, spline, sideSpline);
                var arm = first.Model.Layout.Arm;
                sideSpline.LocalX = arm.PortTileX;
                sideSpline.LocalY = arm.PortTileY;
                sideSpline.HeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
                var piece = MakeRaw(Sli(OmsiRoadPieceLayoutTests.A1Main), sideBytes, definition, spline, sideSpline);
                var expected = AtDistance(SplineVertices(sideSpline, sideProfile), sideSpline, 0.0);
                AssertCovered(expected, AtDistance(ModelVertices(piece.Model), sideSpline, 0.0), side + " mirrored port");
                // The u of the spline's edges runs the mirrored way: the walk lies on the spline's left as it is drawn mirrored.
                var port = piece.Model.Connections[2];
                var heading = piece.Model.Layout.Frame.OriginHeadingRadians * 180.0 / Math.PI + port.HeadingDegrees;
                Assert.AreEqual(0.0, Math.IEEERemainder(heading - sideSpline.HeadingDegrees, 360.0), 1e-6, side + ": splinehelper heading");
                StringAssert.Contains("MapWorks piece mouth 0:", piece.Model.Generated.Sco);
                Assert.IsTrue(OmsiRoadPieceDefinition.Parse(piece.Model.Generated.Sco).Mouths[0].Mirrored);
            }
        }

        // ---- Size ----

        [Test]
        public void ALargeProfileBuildsInReasonableTime()
        {
            var definition = OmsiRoadPieceLayoutTests.Piece(20, 180, 100, OmsiRoadPieceSide.Right, 70);
            var spline = Chained(OmsiRoadPieceLayoutTests.Spline(220, -800, 1, 2, 1, 1), 41);
            var watch = Stopwatch.StartNew();
            var model = OmsiRoadPieceGenerator.Build(definition, Sli(SixLanes), Sli(FourLanes), spline, null, "Test piece");
            watch.Stop();
            Assert.IsTrue(model.IsBuilt, string.Join(Environment.NewLine, model.Errors));
            var triangles = model.Meshes.Sum(mesh => mesh.Triangles.Count / 3);
            Console.WriteLine("Six-lane piece with median: " + watch.ElapsedMilliseconds + " ms, " + triangles + " triangles, " + model.Meshes.Count + " meshes");
            Assert.Less(watch.Elapsed.TotalSeconds, 10.0);
            AssertSeams(new Case { Definition = definition, Main = SixLanes, Side = FourLanes, Spline = spline, Model = model });
        }
    }
}
