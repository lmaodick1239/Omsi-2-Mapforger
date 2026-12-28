using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiCrossSectionLayersTests
    {
        private const string ProfilePath = @"Splines\Test\Road.sli";

        private static byte[] Built(string description)
        {
            return OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse(description)).Sli, OmsiTextEncoding.Windows1252);
        }

        /// <summary>A foreign .sli: textures, strips as (texture, points x/height), and paths (kind, x, width).</summary>
        private static byte[] Foreign(string[] textures, IEnumerable<KeyValuePair<int, double[]>> strips, IEnumerable<double[]> paths, string alphaTexture = null)
        {
            var text = new StringBuilder();
            foreach (var texture in textures)
            {
                text.Append("[texture]\r\n").Append(texture).Append("\r\n\r\n");
                if (texture == alphaTexture)
                    text.Append("[matl_alpha]\r\n2\r\n\r\n");
            }
            foreach (var strip in strips)
            {
                text.Append("[profile]\r\n").Append(strip.Key).Append("\r\n\r\n");
                for (var index = 0; index + 1 < strip.Value.Length; index += 2)
                    text.Append("[profilepnt]\r\n").Append(Number(strip.Value[index])).Append("\r\n").Append(Number(strip.Value[index + 1])).Append("\r\n0\r\n0.2\r\n\r\n");
            }
            foreach (var path in paths)
                text.Append("[path]\r\n").Append((int)path[0]).Append("\r\n").Append(Number(path[1])).Append("\r\n").Append(Number(path[2])).Append("\r\n")
                    .Append(Number(path[3])).Append("\r\n").Append((int)path[4]).Append("\r\n\r\n");
            return OmsiTextFile.Encode(text.ToString(), OmsiTextEncoding.Windows1252);
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static KeyValuePair<int, double[]> Strip(int texture, params double[] points)
        {
            return new KeyValuePair<int, double[]>(texture, points);
        }

        /// <summary>A base-game-like street: grass, sidewalk, kerb, two lanes, kerb, sidewalk; pedestrians on the right sidewalk only.</summary>
        private static byte[] BaseGameStreet()
        {
            return Foreign(
                new[] { "str_asphdrk.bmp", "str_side1.bmp", "str_gras.bmp" },
                new[]
                {
                    Strip(2, -8.0, 0.25, -6.0, 0.25),
                    Strip(1, -6.0, 0.25, -3.5, 0.25, -3.5, 0.1),
                    Strip(0, -3.5, 0.1, 3.5, 0.1),
                    Strip(1, 3.5, 0.1, 3.5, 0.25, 6.0, 0.25)
                },
                new[] { new[] { 0, -1.75, 0.1, 3.0, 1 }, new[] { 0, 1.75, 0.1, 3.0, 0 }, new[] { 1, 4.75, 0.25, 1.5, 2 } });
        }

        [Test]
        public void ARoadBuilderProfileGivesTheExactKindsAndTheOwnersDefaults()
        {
            var layers = OmsiCrossSectionLayers.Classify(
                Built("walk 3 | drive 3.25 back | drive 3.25 | shoulder 1.5 | bike 1.85 | walk 2.5 | shoulder 1 row=\"Sceneryobjects\\Test\\Hedge_long.sco\""), ProfilePath);

            Assert.AreEqual(OmsiLayerSource.RoadType, layers.Source);
            Assert.IsTrue(layers.Layers.All(layer => layer.Source == OmsiLayerSource.RoadType && layer.Confidence == OmsiLayerConfidence.High));
            Assert.AreEqual(new[] { OmsiLayerKind.Carriageway }, layers.Layers.Where(layer => layer.Side == OmsiLayerSide.Centre).Select(layer => layer.Kind).ToArray());
            var road = layers.Layers.Single(layer => layer.Kind == OmsiLayerKind.Carriageway);
            const double leftEdge = -16.35 / 2.0;
            Assert.AreEqual(leftEdge + 3.0, road.Left, 1e-6, "lanes of the carriageway make one layer");
            Assert.AreEqual(leftEdge + 9.5, road.Right, 1e-6);

            Assert.AreEqual(new[] { OmsiLayerKind.Verge, OmsiLayerKind.CyclePath, OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk, OmsiLayerKind.Kerb, OmsiLayerKind.Hedge },
                layers.RightSide.Select(layer => layer.Kind).ToArray());
            Assert.AreEqual(new[] { OmsiLayerBehaviour.EndsAtCorner, OmsiLayerBehaviour.ContinuesAcross, OmsiLayerBehaviour.FollowsCorner, OmsiLayerBehaviour.FollowsCorner, OmsiLayerBehaviour.FollowsCorner, OmsiLayerBehaviour.EndsAtCorner },
                layers.RightSide.Select(layer => layer.Behaviour).ToArray());
            Assert.AreEqual(new[] { OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk }, layers.LeftSide.Select(layer => layer.Kind).ToArray());
            Assert.AreEqual(OmsiLayerBehaviour.FollowsCorner, layers.LeftSide[1].Behaviour);
            Assert.AreEqual(leftEdge, layers.LeftSide[1].Left, 1e-6);
            Assert.AreEqual(OmsiRoadTypeWriter.RaisedHeight, layers.LeftSide[1].Height, 1e-6);
            Assert.AreEqual(OmsiRoadTypeWriter.RoadHeight, road.Height, 1e-6);
            Assert.IsTrue(layers.Layers.All(layer => layer.Warning == null), layers.Describe());
            Assert.IsTrue(layers.RightSide[1].TextureIndex >= 0, "the cycle path finds its strip");
            CollectionAssert.AreEqual(Enumerable.Range(0, layers.Layers.Count).ToArray(), layers.Layers.Select(layer => layer.Index).ToArray());
        }

        [Test]
        public void ABaseGameProfileIsInferredFromHeightsPathsAndTextures()
        {
            var layers = OmsiCrossSectionLayers.Classify(BaseGameStreet(), @"Splines\Base\Street.sli");

            Assert.AreEqual(OmsiLayerSource.Inferred, layers.Source);
            var road = layers.Layers.Single(layer => layer.Side == OmsiLayerSide.Centre);
            Assert.AreEqual(OmsiLayerKind.Carriageway, road.Kind);
            Assert.AreEqual(OmsiLayerConfidence.High, road.Confidence);
            Assert.AreEqual(-3.5, road.Left, 1e-6);
            Assert.AreEqual(3.5, road.Right, 1e-6);

            Assert.AreEqual(new[] { OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk }, layers.RightSide.Select(layer => layer.Kind).ToArray(), layers.Describe());
            Assert.AreEqual(OmsiLayerConfidence.High, layers.RightSide[1].Confidence, "pedestrians walk on it");
            Assert.AreEqual(new[] { OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk, OmsiLayerKind.Verge }, layers.LeftSide.Select(layer => layer.Kind).ToArray(), layers.Describe());
            Assert.AreEqual(OmsiLayerConfidence.Medium, layers.LeftSide[1].Confidence, "raised beside the road, named side");
            Assert.AreEqual(OmsiLayerConfidence.Medium, layers.LeftSide[2].Confidence, "named grass");
            Assert.AreEqual(OmsiLayerBehaviour.EndsAtCorner, layers.LeftSide[2].Behaviour);
            Assert.AreEqual(0.15, layers.RightSide[0].Height - road.Height, 1e-6);
        }

        [Test]
        public void AnUnnamedBandFarOutIsUncertainAndEndsAtTheCorner()
        {
            var bytes = Foreign(
                new[] { "a.bmp", "b.bmp", "c.bmp" },
                new[] { Strip(0, -3, 0.1, 3, 0.1, 3, 0.25, 5, 0.25), Strip(1, 5, 0.25, 6.5, 0.25), Strip(2, 6.5, 0.6, 8, 0.6) },
                new[] { new[] { 0, 1.5, 0.1, 3, 0 }, new[] { 0, -1.5, 0.1, 3, 1 } });
            var layers = OmsiCrossSectionLayers.Classify(bytes, ProfilePath);

            Assert.AreEqual(OmsiLayerKind.Sidewalk, layers.RightSide[1].Kind, layers.Describe());
            Assert.AreEqual(OmsiLayerConfidence.Medium, layers.RightSide[1].Confidence);
            var far = layers.RightSide.Last();
            Assert.AreEqual(OmsiLayerConfidence.Low, far.Confidence, layers.Describe());
            Assert.AreEqual(OmsiLayerBehaviour.EndsAtCorner, far.Behaviour);
            Assert.IsNotNull(far.Warning);
        }

        [Test]
        public void ASharedSurfaceWithoutKerbIsOneCarriageway()
        {
            var bytes = Foreign(
                new[] { "pflaster_shared.bmp" },
                new[] { Strip(0, -5, 0.1, 0, 0.1), Strip(0, 0, 0.1, 5, 0.1) },
                new[] { new[] { 0, -1.5, 0.1, 3, 1 }, new[] { 0, 1.5, 0.1, 3, 0 }, new[] { 1, 4, 0.1, 1.5, 2 } });
            var layers = OmsiCrossSectionLayers.Classify(bytes, ProfilePath);

            Assert.AreEqual(1, layers.Layers.Count, layers.Describe());
            Assert.AreEqual(OmsiLayerKind.Carriageway, layers.Layers[0].Kind);
            Assert.AreEqual(-5.0, layers.Layers[0].Left, 1e-6);
            Assert.AreEqual(5.0, layers.Layers[0].Right, 1e-6);
            Assert.IsEmpty(layers.LeftSide);
            Assert.IsEmpty(layers.RightSide);
        }

        [Test]
        public void TheUsersChoiceWinsAndReadsBack()
        {
            var plain = OmsiCrossSectionLayers.Classify(BaseGameStreet(), ProfilePath);
            var sidewalk = plain.RightSide[1];
            var verge = plain.LeftSide[2];

            var overrides = OmsiLayerOverrides.Parse(sidewalk.Index + "=cycle " + verge.Index + "=across:1.5");
            var layers = OmsiCrossSectionLayers.Classify(BaseGameStreet(), ProfilePath, false, overrides);

            var chosen = layers.ByIndex(sidewalk.Index);
            Assert.AreEqual(OmsiLayerKind.CyclePath, chosen.Kind);
            Assert.AreEqual(OmsiLayerSource.User, chosen.Source);
            Assert.AreEqual(OmsiLayerBehaviour.ContinuesAcross, chosen.Behaviour, "the default of the chosen kind");
            var across = layers.ByIndex(verge.Index);
            Assert.AreEqual(OmsiLayerKind.Verge, across.Kind);
            Assert.AreEqual(OmsiLayerBehaviour.ContinuesAcross, across.Behaviour);
            Assert.AreEqual(1.5, across.Setback, 1e-9);
            Assert.IsTrue(across.BehaviourByUser);

            Assert.AreEqual(overrides.ToString(), OmsiLayerOverrides.Parse(overrides.ToString()).ToString());
            Assert.AreEqual(verge.Index < sidewalk.Index ? verge.Index + "=across:1.5 " + sidewalk.Index + "=cycle" : sidewalk.Index + "=cycle " + verge.Index + "=across:1.5",
                overrides.ToString());
            Assert.Throws<FormatException>(() => OmsiLayerOverrides.Parse("2=train"));
            Assert.Throws<FormatException>(() => OmsiLayerOverrides.Parse("x=cycle"));
            Assert.Throws<FormatException>(() => OmsiLayerOverrides.Parse("2=end:3"));

            var missing = OmsiCrossSectionLayers.Classify(BaseGameStreet(), ProfilePath, false, OmsiLayerOverrides.Parse("40=sidewalk"));
            Assert.AreEqual(1, missing.Warnings.Count);
        }

        [Test]
        public void AMirroredSplineSwapsTheSidesAndKeepsTheIndexes()
        {
            var bytes = Built("walk 3 | drive 3.25 back | drive 3.25 | bike 1.85 | walk 2.5");
            var plain = OmsiCrossSectionLayers.Classify(bytes, ProfilePath);
            var mirrored = OmsiCrossSectionLayers.Classify(bytes, ProfilePath, true, OmsiLayerOverrides.Parse(plain.RightSide[0].Index + "=verge"));

            Assert.IsTrue(mirrored.Mirrored);
            Assert.AreEqual(plain.Layers.Count, mirrored.Layers.Count);
            Assert.AreEqual(new[] { OmsiLayerKind.Verge, OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk }, mirrored.LeftSide.Select(layer => layer.Kind).ToArray(), mirrored.Describe());
            Assert.AreEqual(plain.LeftSide.Select(layer => layer.Kind).ToArray(), mirrored.RightSide.Select(layer => layer.Kind).ToArray());
            var cycle = mirrored.LeftSide[0];
            Assert.AreEqual(plain.RightSide[0].Index, cycle.Index);
            Assert.AreEqual(-plain.RightSide[0].Right, cycle.Left, 1e-6);
            Assert.AreEqual(-plain.RightSide[0].Left, cycle.Right, 1e-6);
            for (var index = 1; index < mirrored.Layers.Count; index++)
                Assert.LessOrEqual(mirrored.Layers[index - 1].Left, mirrored.Layers[index].Left + 1e-6);
        }

        [Test]
        public void AnAsymmetricProfileWithoutSidewalkOnOneSide()
        {
            var bytes = Foreign(
                new[] { "str_asphdrk.bmp", "str_side1.bmp", "wiese.bmp" },
                new[] { Strip(2, -6, 0.1, -3, 0.1), Strip(0, -3, 0.1, 3, 0.1, 3, 0.25), Strip(1, 3, 0.25, 6, 0.25) },
                new[] { new[] { 0, -1.5, 0.1, 3, 1 }, new[] { 0, 1.5, 0.1, 3, 0 } });
            var layers = OmsiCrossSectionLayers.Classify(bytes, ProfilePath);

            Assert.AreEqual(new[] { OmsiLayerKind.Verge }, layers.LeftSide.Select(layer => layer.Kind).ToArray(), layers.Describe());
            Assert.AreEqual(new[] { OmsiLayerKind.Kerb, OmsiLayerKind.Sidewalk }, layers.RightSide.Select(layer => layer.Kind).ToArray());
            Assert.AreEqual(3.0, layers.Layers.Single(layer => layer.Kind == OmsiLayerKind.Carriageway).Right, 1e-6);
        }

        [Test]
        public void ADualRoadHasAMedianInTheCentre()
        {
            var bytes = Foreign(
                new[] { "str_asphdrk.bmp", "str_gruenstreifen.bmp" },
                new[] { Strip(0, -7, 0.1, -1, 0.1, -1, 0.25), Strip(1, -1, 0.25, 1, 0.25), Strip(0, 1, 0.25, 1, 0.1, 7, 0.1) },
                new[] { new[] { 0, -4, 0.1, 3, 1 }, new[] { 0, 4, 0.1, 3, 0 } });
            var layers = OmsiCrossSectionLayers.Classify(bytes, ProfilePath);

            Assert.AreEqual(new[] { OmsiLayerKind.Carriageway, OmsiLayerKind.Kerb, OmsiLayerKind.Median, OmsiLayerKind.Kerb, OmsiLayerKind.Carriageway },
                layers.Layers.Select(layer => layer.Kind).ToArray(), layers.Describe());
            Assert.IsTrue(layers.Layers.All(layer => layer.Side == OmsiLayerSide.Centre));
        }

        [Test]
        public void ARowOfWallsIsUprightAndWarns()
        {
            var layers = OmsiCrossSectionLayers.Classify(
                Built("walk 3 | drive 3.25 back | drive 3.25 | walk 2.5 | shoulder 1 row=\"Sceneryobjects\\Test\\Garden_wall.sco\""), ProfilePath);
            var outer = layers.RightSide.Last();
            Assert.AreEqual(OmsiLayerKind.Upright, outer.Kind, layers.Describe());
            Assert.AreEqual(OmsiLayerBehaviour.EndsAtCorner, outer.Behaviour);
            Assert.IsNotNull(outer.Warning);

            var fence = OmsiCrossSectionLayers.Classify(
                Built("walk 3 | drive 3.25 back | drive 3.25 | walk 2.5 | shoulder 1 row=\"Sceneryobjects\\Test\\Zaun_long.sco\""), ProfilePath);
            Assert.AreEqual(OmsiLayerKind.Upright, fence.RightSide.Last().Kind);
        }

        [Test]
        public void ARoadTypeOfAnotherWidthFallsBackToInference()
        {
            var bytes = Built("walk 3 | drive 3.25 back | drive 3.25 | walk 2.5");
            var profile = OmsiSplineProfile.Parse(bytes, ProfilePath);
            var wider = OmsiRoadType.Parse("walk 3 | drive 3.5 back | drive 3.5 | walk 2.5");
            var layers = OmsiCrossSectionLayers.Classify(profile, wider);
            Assert.AreEqual(OmsiLayerSource.Inferred, layers.Source);
            Assert.AreEqual(1, layers.Warnings.Count, layers.Describe());
            StringAssert.StartsWith("The road type in the profile is 12.5 m wide, its strips ", layers.Warnings[0]);
            StringAssert.EndsWith("; the layers are inferred.", layers.Warnings[0]);
            Assert.IsTrue(layers.Layers.All(layer => layer.Source == OmsiLayerSource.Inferred));
        }
    }
}
