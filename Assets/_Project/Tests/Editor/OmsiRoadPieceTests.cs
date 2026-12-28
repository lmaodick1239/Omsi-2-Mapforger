using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiRoadPieceTests
    {
        private static OmsiRoadPieceDefinition Full()
        {
            var definition = new OmsiRoadPieceDefinition
            {
                ProfilePath = @"Splines\Mapforge\Test\main road.sli", SplineId = 1234567, StartStation = 10, EndStation = 58.2, Mirrored = true,
                Radius = -310, StartHeight = 12.4, EndHeight = 13.1, StartGradient = 1.2, EndGradient = 1.6, StartCant = -2.5, EndCant = -2.5,
                StartSkew = 0, EndSkew = 3, ChainOffset = 153.7
            };
            var mouth = new OmsiRoadPieceMouth
            {
                Station = 21.5, Side = OmsiRoadPieceSide.Left, AngleDegrees = 34, ProfilePath = @"Splines\Side.sli", Mirrored = false, ArmLength = 25
            };
            mouth.Upstream.Radius = 8;
            mouth.Upstream.Flare = 6;
            mouth.Downstream.Radius = 12;
            mouth.Downstream.Kind = OmsiRoadPieceCornerKind.Taper;
            mouth.UpstreamLayers.Overrides.SetBehaviour(3, OmsiLayerBehaviour.EndsAtCorner);
            mouth.UpstreamLayers.Overrides.SetBehaviour(4, OmsiLayerBehaviour.ContinuesAcross, 1.5);
            mouth.UpstreamLayers.Fingerprints[3] = "sidewalk@4.25";
            mouth.UpstreamLayers.Fingerprints[4] = "cycle@6.5";
            mouth.DownstreamLayers.Overrides.SetBehaviour(5, OmsiLayerBehaviour.FollowsCorner);
            definition.Mouths.Add(mouth);
            definition.MainKinds.Kinds[4] = OmsiLayerKind.CyclePath;
            definition.SideKinds.Kinds[2] = OmsiLayerKind.Sidewalk;
            definition.PathKeys.AddRange(new[] { "0.0.1.0", "0.0.1.1", "0.2.0.0" });
            return definition;
        }

        [Test]
        public void FullDefinitionRoundTripsExactly()
        {
            var text = Full().Write();
            StringAssert.StartsWith("MapWorks road piece: 1\r\n", text);
            StringAssert.Contains("MapWorks piece main: profile=\"Splines\\Mapforge\\Test\\main road.sli\" spline=1234567 s0=10 s1=58.2 mirrored=1 radius=-310", text);
            StringAssert.Contains("MapWorks piece mouth 0: at=21.5 side=left angle=34 profile=\"Splines\\Side.sli\" mirrored=0 length=25\r\n", text);
            StringAssert.Contains("MapWorks piece corner 0.down: radius=12 flare=0 kind=taper\r\n", text);
            StringAssert.Contains("MapWorks piece layers 0.up: 3=end 4=across:1.5 | 3=sidewalk@4.25 4=cycle@6.5\r\n", text);
            StringAssert.Contains("MapWorks piece layer kinds: main.4=cycle side.2=sidewalk\r\n", text);
            StringAssert.Contains("MapWorks path keys: 0.0.1.0 0.0.1.1 0.2.0.0\r\n", text);

            var read = OmsiRoadPieceDefinition.Parse("[mesh]\r\nmain.o3d\r\n\r\n" + text);
            Assert.That(read.Write(), Is.EqualTo(text));
            Assert.That(read.ProfilePath, Is.EqualTo(@"Splines\Mapforge\Test\main road.sli"));
            Assert.That(read.Length, Is.EqualTo(48.2).Within(1e-9));
            Assert.That(read.Mouths[0].Upstream.Flare, Is.EqualTo(6));
            Assert.That(read.Mouths[0].UpstreamLayers.Overrides.Setbacks[4], Is.EqualTo(1.5));
            Assert.That(read.PathIndexOf("0.2.0.0"), Is.EqualTo(2));
            Assert.That(read.IsReadOnly, Is.False);
            Assert.That(read.Validate(), Is.Empty);
        }

        [Test]
        public void WriteIntoReplacesOnlyItsOwnLines()
        {
            var sco = "[mesh]\r\nmain.o3d\r\n\r\nMapWorks road piece: 1\r\nMapWorks piece main: profile=\"a.sli\" s1=5\r\n\r\n[splinehelper]\r\n";
            var definition = OmsiRoadPieceDefinition.Parse(sco);
            var written = definition.WriteInto(sco);
            Assert.That(written, Does.StartWith("[mesh]\r\nmain.o3d\r\n\r\nMapWorks road piece: 1\r\nMapWorks piece main: profile=\"a.sli\""));
            Assert.That(written, Does.EndWith("\r\n\r\n[splinehelper]\r\n"));
            Assert.That(definition.WriteInto(written), Is.EqualTo(written));
        }

        [Test]
        public void MissingLinesKeepDefaults()
        {
            var read = OmsiRoadPieceDefinition.Parse("MapWorks road piece: 1\nMapWorks piece mouth 0: at=4\n");
            Assert.That(read.ProfilePath, Is.Null);
            Assert.That(read.Radius, Is.EqualTo(0));
            Assert.That(read.Mouths.Count, Is.EqualTo(1));
            var mouth = read.Mouths[0];
            Assert.That(mouth.Station, Is.EqualTo(4));
            Assert.That(mouth.AngleDegrees, Is.EqualTo(90));
            Assert.That(mouth.Side, Is.EqualTo(OmsiRoadPieceSide.Right));
            Assert.That(mouth.ArmLength, Is.Null);
            Assert.That(mouth.Upstream.Radius, Is.EqualTo(OmsiRoadPieceCorner.DefaultRadius));
            Assert.That(mouth.Upstream.Kind, Is.EqualTo(OmsiRoadPieceCornerKind.Kerb));
            Assert.That(mouth.UpstreamLayers.IsEmpty, Is.True);
            Assert.That(read.PathKeys, Is.Empty);
            Assert.That(OmsiRoadPieceDefinition.Parse("[mesh]\nx.o3d\n"), Is.Null);
        }

        [Test]
        public void UnknownLinesAndKeysArePreserved()
        {
            var text = Full().Write()
                .Replace("chain=153.7", "chain=153.7 future=\"x y\" zeta=3")
                .Replace("kind=taper", "kind=taper bulge=2")
                .Replace("length=25", "length=25 island=1")
                + "MapWorks piece lanes 0: plan=wide\r\n";
            var read = OmsiRoadPieceDefinition.Parse(text);
            Assert.That(read.MainUnknownTokens, Is.EqualTo(new[] { "future=\"x y\"", "zeta=3" }));
            Assert.That(read.UnknownLines, Is.EqualTo(new[] { "MapWorks piece lanes 0: plan=wide" }));
            Assert.That(read.Write(), Is.EqualTo(text));
        }

        [Test]
        public void HigherVersionIsReadOnlyAndKeptVerbatim()
        {
            var text = "MapWorks road piece: 2\r\nMapWorks piece main: profile=\"a.sli\" s1=bogus newstuff\r\nMapWorks piece mouth 0: whatever\r\n";
            var read = OmsiRoadPieceDefinition.Parse("[mesh]\r\nm.o3d\r\n" + text);
            Assert.That(read.IsReadOnly, Is.True);
            Assert.That(read.Version, Is.EqualTo(2));
            Assert.That(read.Write(), Is.EqualTo(text));
        }

        [Test]
        public void StaleFingerprintIsReported()
        {
            var sli = OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse("walk 3 | drive 3.25 back | drive 3.25 | bike 1.85 | walk 2.5")).Sli,
                OmsiTextEncoding.Windows1252);
            var layers = OmsiCrossSectionLayers.Classify(sli, @"Splines\Test\Road.sli");
            var cycle = layers.Layers.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            var walk = layers.Layers.Last(layer => layer.Kind == OmsiLayerKind.Sidewalk);

            var settings = new OmsiRoadPieceLayerSettings();
            settings.Set(cycle, OmsiLayerBehaviour.ContinuesAcross, 1.0);
            settings.Set(walk, OmsiLayerBehaviour.FollowsCorner);
            Assert.That(settings.Stale(layers), Is.Empty);

            settings.Fingerprints[cycle.Index] = "verge@" + OmsiNumberFormat.Format(System.Math.Round(cycle.Left, 2));
            settings.Overrides.SetBehaviour(63, OmsiLayerBehaviour.EndsAtCorner);
            Assert.That(settings.Stale(layers), Is.EqualTo(new[] { cycle.Index, 63 }));

            settings.Fingerprints[cycle.Index] = OmsiRoadPieceLayerSettings.FingerprintOf(cycle);
            settings.Fingerprints[walk.Index] = "sidewalk@" + OmsiNumberFormat.Format(System.Math.Round(walk.Left, 2) + 0.5);
            Assert.That(settings.Stale(layers), Is.EqualTo(new[] { walk.Index, 63 }));
        }

        [Test]
        public void KindOfTellsStarPieceAndForeign()
        {
            Assert.That(OmsiGeneratedObjects.KindOf("[friendlyname]\r\nX\r\n\r\nMapWorks road piece: 1\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.RoadPiece));
            Assert.That(OmsiGeneratedObjects.KindOf("[description]\r\nMapforge: a junction of 3 roads\r\nMapWorks arms: 0 main; 90; 180 main\r\n"),
                Is.EqualTo(OmsiGeneratedObjectKind.StarJunction));
            Assert.That(OmsiGeneratedObjects.KindOf("MapWorks arms: 0 main; 180 main\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.StarJunction));
            Assert.That(OmsiGeneratedObjects.KindOf("[mesh]\r\nhaus.o3d\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.Foreign));
            Assert.That(OmsiGeneratedObjects.KindOf(Encoding.ASCII.GetBytes("MapWorks road piece: 1\nMapWorks arms: 0\n")),
                Is.EqualTo(OmsiGeneratedObjectKind.RoadPiece));
            Assert.That(OmsiGeneratedObjects.KindOf((string)null), Is.EqualTo(OmsiGeneratedObjectKind.Foreign));
        }

        [Test]
        public void ValidationNamesAngleAndRadiusPrecisely()
        {
            var definition = Full();
            definition.Mouths[0].AngleDegrees = 15;
            definition.Mouths[0].Upstream.Radius = -2;
            definition.Mouths[0].Downstream.Kind = OmsiRoadPieceCornerKind.Kerb;
            definition.Mouths[0].Downstream.Radius = 0;
            var errors = definition.Validate();
            Assert.That(errors, Is.EqualTo(new[]
            {
                "Mouth 0: the angle of 15° lies outside 20° to 160°.",
                "Mouth 0, upstream corner: the radius of -2 m must not be negative.",
                "Mouth 0, downstream corner: a kerbed corner needs a radius above 0 m."
            }));
            definition.Mouths[0].AngleDegrees = 160.5;
            Assert.That(definition.Validate()[0], Is.EqualTo("Mouth 0: the angle of 160.5° lies outside 20° to 160°."));
            definition.Mouths[0].AngleDegrees = 20;
            definition.Mouths[0].Upstream.Radius = 0;
            definition.Mouths[0].Upstream.Kind = OmsiRoadPieceCornerKind.Flat;
            definition.Mouths[0].Downstream.Radius = 5;
            Assert.That(definition.Validate(), Is.Empty);
        }

        [Test]
        public void UnreadableValueNamesLineAndKey()
        {
            var exception = Assert.Throws<System.FormatException>(() =>
                OmsiRoadPieceDefinition.Parse("MapWorks road piece: 1\nMapWorks piece mouth 0: angle=steep\n"));
            Assert.That(exception.Message, Is.EqualTo("\"MapWorks piece mouth 0: angle=steep\": angle=steep cannot be read."));
        }

        private static string Helpers(string description)
        {
            return description + "\r\n\r\n[splinehelper]\r\nSplines\\a.sli\r\n0\r\n0\r\n-10\r\n180\r\n0\r\n0\r\n\r\n" +
                   "[splinehelper]\r\nSplines\\a.sli\r\n0\r\n0\r\n10\r\n0\r\n0\r\n0\r\n\r\n";
        }

        [Test]
        public void ARoadPieceIsNoStarJunction()
        {
            var star = Helpers("Made by OMSI MapWorks: a junction of 2 arms.");
            Assert.That(OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\P.sco", Encoding.UTF8.GetBytes(star), null), Is.Not.Null);
            var piece = Helpers("Made by OMSI MapWorks: a junction of 2 arms.\r\nMapWorks road piece: 1");
            Assert.That(OmsiGeneratedJunction.Parse(@"Sceneryobjects\Mapforge\P.sco", Encoding.UTF8.GetBytes(piece), null), Is.Null);
        }

        [Test]
        public void KindOfNeedsTheGeneratorsLines()
        {
            Assert.That(OmsiGeneratedObjects.KindOf("[description]\r\nCrossing: a junction of two roads\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.Foreign));
            Assert.That(OmsiGeneratedObjects.KindOf("[description]\r\nOld MapWorks arms: 0; 180\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.Foreign));
            Assert.That(OmsiGeneratedObjects.KindOf("Made by OMSI MapWorks: a junction of 3 arms.\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.StarJunction));
            Assert.That(OmsiGeneratedObjects.KindOf("Made by OMSI Map Editor (Mapforge): a junction of 4 arms.\r\n"), Is.EqualTo(OmsiGeneratedObjectKind.StarJunction));
            Assert.That(OmsiGeneratedObjects.KindOf("  MapWorks arms: 0 main; 180 main  \r\n"), Is.EqualTo(OmsiGeneratedObjectKind.StarJunction));
        }

        [Test]
        public void UnknownLinesKeepTheirBlanks()
        {
            var text = "MapWorks road piece: 1\r\n  MapWorks piece future: x=1   \r\n";
            var read = OmsiRoadPieceDefinition.Parse(text);
            Assert.That(read.UnknownLines, Is.EqualTo(new[] { "  MapWorks piece future: x=1   " }));
            StringAssert.EndsWith("\r\n  MapWorks piece future: x=1   \r\n", read.Write());
            var future = "\tMapWorks road piece: 3 \r\n MapWorks piece main: odd \r\n";
            Assert.That(OmsiRoadPieceDefinition.Parse(future).Write(), Is.EqualTo("\tMapWorks road piece: 3 \r\n MapWorks piece main: odd \r\n"));
        }

        [Test]
        public void WriteIntoKeepsLfAndMixedLineEndings()
        {
            var lf = "[mesh]\nm.x\n\nMapWorks road piece: 1\nMapWorks piece main: profile=\"a.sli\" s1=5\n[fixed]\n";
            var written = OmsiRoadPieceDefinition.Parse(lf).WriteInto(lf);
            Assert.That(written, Does.Not.Contain("\r"));
            Assert.That(written, Does.StartWith("[mesh]\nm.x\n\nMapWorks road piece: 1\nMapWorks piece main: profile=\"a.sli\""));
            Assert.That(written, Does.EndWith("\n[fixed]\n"));

            var mixed = "[mesh]\nm.x\r\nMapWorks road piece: 1\nMapWorks piece main: profile=\"a.sli\" s1=5\r\n[fixed]\n";
            var again = OmsiRoadPieceDefinition.Parse(mixed).WriteInto(mixed);
            Assert.That(again, Does.StartWith("[mesh]\nm.x\r\nMapWorks road piece: 1\r\nMapWorks piece main: "));
            Assert.That(again, Does.EndWith("\r\n[fixed]\n"));
            Assert.That(OmsiRoadPieceDefinition.Parse(again).WriteInto(again), Is.EqualTo(again));
        }

        [Test]
        public void KindsInALayersLineAreRefused()
        {
            var exception = Assert.Throws<System.FormatException>(() => OmsiRoadPieceDefinition.Parse(
                "MapWorks road piece: 1\nMapWorks piece mouth 0: at=4\nMapWorks piece layers 0.up: 3=cycle\n"));
            Assert.That(exception.Message, Is.EqualTo("\"MapWorks piece layers 0.up: 3=cycle\": kinds belong in 'MapWorks piece layer kinds:'."));
        }

        [Test]
        public void LayerIndexesStayBelowTheLimit()
        {
            Assert.That(OmsiLayerOverrides.IndexLimit, Is.EqualTo(64));
            var overrides = new OmsiLayerOverrides();
            overrides.SetBehaviour(63, OmsiLayerBehaviour.EndsAtCorner);
            var exception = Assert.Throws<System.ArgumentOutOfRangeException>(() => overrides.SetBehaviour(64, OmsiLayerBehaviour.EndsAtCorner));
            StringAssert.StartsWith("The layer index 64 lies outside 0 to 63.", exception.Message);
            Assert.Throws<System.ArgumentOutOfRangeException>(() => overrides.SetBehaviour(-1, OmsiLayerBehaviour.EndsAtCorner));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => overrides.SetKind(64, OmsiLayerKind.Verge));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => new OmsiRoadPieceLayerSettings().Overrides.SetBehaviour(99, OmsiLayerBehaviour.FollowsCorner));
            var parse = Assert.Throws<System.FormatException>(() => OmsiLayerOverrides.Parse("64=end"));
            Assert.That(parse.Message, Is.EqualTo("\"64=end\": the layer index lies outside 0 to 63."));
            Assert.Throws<System.FormatException>(() => OmsiRoadPieceDefinition.Parse("MapWorks road piece: 1\nMapWorks piece layer kinds: main.64=cycle\n"));
        }

        [Test]
        public void MouthNumbersHaveNoGapsAndCornersNeedTheirMouth()
        {
            var gap = Assert.Throws<System.FormatException>(() => OmsiRoadPieceDefinition.Parse(
                "MapWorks road piece: 1\nMapWorks piece mouth 0: at=4\nMapWorks piece mouth 2: at=9\n"));
            Assert.That(gap.Message, Is.EqualTo("The road piece has no line \"MapWorks piece mouth 1:\" but one for mouth 2; mouths are numbered without gaps."));
            var corner = Assert.Throws<System.FormatException>(() => OmsiRoadPieceDefinition.Parse(
                "MapWorks road piece: 1\nMapWorks piece corner 0.up: radius=4\n"));
            Assert.That(corner.Message, Is.EqualTo("\"MapWorks piece corner 0.up: radius=4\": the road piece has no line \"MapWorks piece mouth 0:\"."));
            Assert.Throws<System.FormatException>(() => OmsiRoadPieceDefinition.Parse(
                "MapWorks road piece: 1\nMapWorks piece mouth 0: at=4\nMapWorks piece layers 1.down: 2=end\n"));
            var late = OmsiRoadPieceDefinition.Parse("MapWorks road piece: 1\nMapWorks piece corner 0.up: radius=4\nMapWorks piece mouth 0: at=4\n");
            Assert.That(late.Mouths[0].Upstream.Radius, Is.EqualTo(4));
        }

        [Test]
        public void ValidationNeedsRoomForTheCornersAndNoOverlap()
        {
            var definition = Full();
            definition.Mouths[0].Station = 0;
            Assert.That(definition.Validate(), Is.EqualTo(new[] { "Mouth 0: it lies at 0 m, not inside the piece of 48.2 m." }));
            definition.Mouths[0].Station = 48.2;
            Assert.That(definition.Validate(), Is.EqualTo(new[] { "Mouth 0: it lies at 48.2 m, not inside the piece of 48.2 m." }));
            definition.Mouths[0].Station = 10;
            Assert.That(definition.Validate(), Is.Empty, "how far a corner reaches is the layout's exact check");
            definition.Mouths[0].Station = 40;
            Assert.That(definition.Validate(), Is.Empty);

            definition = Full();
            var second = new OmsiRoadPieceMouth { Station = 30, Side = OmsiRoadPieceSide.Left, ProfilePath = @"Splines\Side.sli" };
            second.Upstream.Radius = 2;
            second.Downstream.Radius = 2;
            definition.Mouths.Add(second);
            Assert.That(definition.Validate(), Is.EqualTo(new[] { "Mouth 0 and mouth 1 on the left overlap from 28 m to 32 m." }));
            second.Side = OmsiRoadPieceSide.Right;
            Assert.That(definition.Validate(), Is.Empty);

            definition.Mouths[0].UpstreamLayers.Overrides.SetBehaviour(4, OmsiLayerBehaviour.ContinuesAcross, -0.5);
            Assert.That(definition.Validate(), Is.EqualTo(new[] { "Mouth 0, upstream layers: the setback of -0.5 m for layer 4 must not be negative." }));
        }

        [Test]
        public void QuotedPathsRoundTripAndQuotesAreRefused()
        {
            var definition = Full();
            definition.ProfilePath = @"Splines\My Roads\a=b c\";
            definition.Mouths[0].ProfilePath = @"Splines\x y=z\";
            var text = definition.Write();
            StringAssert.Contains("profile=\"Splines\\My Roads\\a=b c\\\" spline=", text);
            var read = OmsiRoadPieceDefinition.Parse(text);
            Assert.That(read.ProfilePath, Is.EqualTo(@"Splines\My Roads\a=b c\"));
            Assert.That(read.Mouths[0].ProfilePath, Is.EqualTo(@"Splines\x y=z\"));
            Assert.That(read.SplineId, Is.EqualTo(1234567));
            Assert.That(read.Write(), Is.EqualTo(text));

            definition.ProfilePath = "Splines\\a\"b.sli";
            Assert.Throws<System.ArgumentException>(() => definition.Write());
        }

        [Test]
        public void AMirroredProfileKeepsOverridesAndFingerprints()
        {
            var sli = OmsiTextFile.Encode(OmsiRoadTypeWriter.Write(OmsiRoadType.Parse("walk 3 | drive 3.25 back | drive 3.25 | bike 1.85 | walk 2.5")).Sli,
                OmsiTextEncoding.Windows1252);
            var plain = OmsiCrossSectionLayers.Classify(sli, @"Splines\Test\Road.sli");
            var cycle = plain.Layers.First(layer => layer.Kind == OmsiLayerKind.CyclePath);
            var overrides = new OmsiLayerOverrides();
            overrides.SetKind(cycle.Index, OmsiLayerKind.Sidewalk);
            var mirrored = OmsiCrossSectionLayers.Classify(sli, @"Splines\Test\Road.sli", true, overrides);
            var turned = mirrored.ByIndex(cycle.Index);
            Assert.That(turned.Kind, Is.EqualTo(OmsiLayerKind.Sidewalk));
            Assert.That(turned.Side, Is.EqualTo(OmsiLayerSide.Left));

            var settings = new OmsiRoadPieceLayerSettings();
            settings.Set(turned, OmsiLayerBehaviour.ContinuesAcross, 0.5);
            Assert.That(settings.Fingerprints[cycle.Index],
                Is.EqualTo("sidewalk@" + OmsiNumberFormat.Format(System.Math.Round(-cycle.Right, 2, System.MidpointRounding.AwayFromZero))));
            Assert.That(settings.Stale(mirrored), Is.Empty);
            Assert.That(settings.Stale(OmsiCrossSectionLayers.Classify(sli, @"Splines\Test\Road.sli", false, overrides)), Is.EqualTo(new[] { cycle.Index }),
                "the same choice on the unmirrored profile sits elsewhere");
        }
    }
}
